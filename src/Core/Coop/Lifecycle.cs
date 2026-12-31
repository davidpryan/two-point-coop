using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// Game-free parts of the session lifecycle (docs/LIFECYCLE.md): watching the host's level come and go, the client's calendar
// catch-up rule, and the host's career progress as a value that can be sent and applied. No game or Unity types here; the
// game side is src/Mod/Bridge/Lifecycle/.
namespace TwoPointCoop.Core.Coop
{
    /// <summary>Optional second interface of a bridge: the host's metagame (career/sandbox progress) as bytes. The session
    /// sends it to clients when it changes; the client bridge applies it to its in-memory metagame only.</summary>
    public interface ILifecycleBridge
    {
        /// <summary>Host: the current progress, or null when there is none to send (no metagame loaded).</summary>
        byte[] ReadMeta();
        /// <summary>Client: take the host's progress for this session (in memory; never saved).</summary>
        void ApplyMeta(byte[] meta);
    }

    /// <summary>
    /// Watches the host's level once per frame and says when it left and when a level is up again. Inputs are a token that
    /// identifies the loaded level object (0 = none loaded) and the game's loading / quitting flags. A level counts as
    /// "stable" only when it is loaded and neither flag is set; going from stable to anything else is Left, and a stable
    /// level appearing again is Entered (Same = the very same level object, e.g. a map overlay that never unloaded it).
    /// </summary>
    public sealed class LevelWatch
    {
        [Flags] public enum Change { None = 0, Left = 1, Entered = 2 }

        public long Current { get; private set; }
        long _lastLeft;
        bool _seen;

        /// <summary>Why the last Left happened: "loading", "quitting" or "none" (level gone, nothing loading: map or menu).</summary>
        public string LeftBecause { get; private set; }
        /// <summary>For Entered: true when it is the same level object that was current before the Left.</summary>
        public bool Same { get; private set; }

        public LevelWatch() { LeftBecause = ""; }

        public Change Observe(long token, bool loading, bool quitting)
        {
            bool stable = token != 0 && !loading && !quitting;
            var ch = Change.None;
            if (Current != 0 && !(stable && token == Current))
            {
                _lastLeft = Current; Current = 0; ch |= Change.Left;
                LeftBecause = quitting ? "quitting" : loading ? "loading" : "none";
            }
            if (Current == 0 && stable)
            {
                Same = _lastLeft == token;
                Current = token;
                if (_seen || (ch & Change.Left) != 0) ch |= Change.Entered;
                _seen = true;
            }
            return ch;
        }

        /// <summary>The first call that sees a stable level only records it (a host that starts hosting is not "entering"). When
        /// hosting starts with no stable level (main menu, map, a load in progress) the first level that comes up IS Entered: the bridge
        /// has told the session "away" meanwhile, and only an Entered brings it back (without it the host refused every joiner
        /// with "the host is changing level" until its next level change).</summary>
        public void Start(long token, bool loading, bool quitting) { Observe(token, loading, quitting); _seen = true; }
    }

    public enum ClockAction { None, Advance, SetElapsed, Jump, Hold, HoldAndResync }

    public struct ClockPlan
    {
        public ClockAction Action;
        /// <summary>Advance: game seconds to run the client's timeline forward (its own daily/monthly logic fires). SetElapsed: the host's
        /// seconds into the day. Hold / HoldAndResync: the client's lead in game seconds (its calendar waits that long).</summary>
        public double Seconds;
        public override string ToString() { return Action + (Action == ClockAction.None ? "" : " " + Seconds.ToString("0.##")); }
    }

    /// <summary>
    /// What a client does about its calendar when the host's HostState arrives (docs/REVIEW-bridge.md M7). Writing the host's date
    /// into the client skipped every midnight the client's own timeline had not reached (a client-only pause: its menu, its map,
    /// a frame hitch), so daily/monthly logic never ran there. Now: behind the host, run the client's own timeline forward
    /// (TimelineManager.Update, firing OnTimelineUpdated for each day); ahead of the host inside the same day, set the seconds
    /// back (no day boundary, nothing fires); ahead across a midnight, hold the calendar until the host catches up. The calendar
    /// never goes back across a midnight: TimelineManager would cross those midnights again and fire the day, month-end (stats,
    /// salaries) and year-end (OnYearCompleted, awards) logic twice (Sweep 22, S22-C1). Only a client absurdly far behind jumps
    /// forward (nothing runs twice); one absurdly far ahead holds and asks for a resync (the host's save replaces its state).
    /// </summary>
    public static class ClockSync
    {
        /// <summary>Default for maxHoldDays: a lead longer than this is not one the host will catch up with soon (copies that went
        /// their own way): hold anyway and ask for a resync.</summary>
        public const double MaxHoldDays = 120;

        /// <summary>The same-day tolerance in game seconds: the given one, but never more than half a day. The game's day is 4 s
        /// (GameAlgorithmsConfig.SecondsPerDay), so the 2 s default is exactly half a day there; it is not made tighter because a
        /// HostState is up to ~0.5 s of real time old when applied, which is 1 game s at 2x and 2 game s at the bot's 4x: a smaller
        /// tolerance would set a client's seconds back on nearly every state. Inside one day nothing fires either way.</summary>
        public static double Tolerance(double secondsPerDay, double tolerance = 2.0)
        {
            double spd = secondsPerDay <= 0 ? 1 : secondsPerDay;
            return Math.Max(0, Math.Min(tolerance, spd * 0.5));
        }

        public static ClockPlan Plan(long hostDays, double hostElapsed, long myDays, double myElapsed, double secondsPerDay, double tolerance = 2.0, double maxAdvanceDays = 120, double maxHoldDays = MaxHoldDays)
        {
            double spd = secondsPerDay <= 0 ? 1 : secondsPerDay;
            double host = hostDays * spd + hostElapsed, mine = myDays * spd + myElapsed, diff = host - mine;
            double tol = Tolerance(spd, tolerance);
            var p = new ClockPlan();
            // Same day: a small difference is noise. On different days the calendars must meet even when the gap is under the
            // tolerance (a day can be only a few seconds long): a client paused one moment before the host's midnight showed the
            // previous day for as long as the pause lasted.
            if (hostDays == myDays)
            {
                if (Math.Abs(diff) <= tol) return p;
                if (diff > 0) { p.Action = ClockAction.Advance; p.Seconds = diff; }
                else { p.Action = ClockAction.SetElapsed; p.Seconds = hostElapsed; }
                return p;
            }
            if (diff > 0)
            {
                if (diff <= maxAdvanceDays * spd) { p.Action = ClockAction.Advance; p.Seconds = diff; }
                else { p.Action = ClockAction.Jump; }   // forward only: midnights are skipped, none runs twice
                return p;
            }
            // Ahead across a midnight: setting the date back would run every midnight in between again (daily logic, month and year
            // end), so the client holds its calendar (the rest of its sim runs) for the lead and lets the host catch up. Without the
            // hold the client kept its lead for good and drifted further ahead whenever the host's frames were slower (seen as +2 days
            // on a PC). A lead of days comes from a client that ran on while the host was frozen and its messages were late; it used
            // to jump back past 1.5 days (S22-C1).
            p.Seconds = -diff;
            p.Action = -diff <= maxHoldDays * spd ? ClockAction.Hold : ClockAction.HoldAndResync;
            return p;
        }

        /// <summary>Hosts that send no day totals (fallback): copy the host's date only when it is later than this copy's, or the
        /// same day with the seconds apart by more than the tolerance (no midnight is crossed either way). A host date earlier
        /// than this copy's is left alone, never written back. Dates are (year, month 0-11, day 0-30).</summary>
        public static bool FallbackJump(int hostYear, int hostMonth, int hostDay, double hostElapsed, int myYear, int myMonth, int myDay, double myElapsed, double secondsPerDay, double tolerance = 2.0)
        {
            long h = ((long)hostYear * 12 + hostMonth) * 32 + hostDay, m = ((long)myYear * 12 + myMonth) * 32 + myDay;
            if (h != m) return h > m;
            return Math.Abs(hostElapsed - myElapsed) > Tolerance(secondsPerDay, tolerance);
        }
    }

    /// <summary>Host side of a client's SetSpeed request (Sweep 22, S22-C3): a client may ask for the game's release speeds only
    /// (GameTime.ReleaseMaxTimeScaleIndex; the dev speeds up to 64x come from IncreaseTimeScale(useDevSpeeds) or the index setter),
    /// or for the speed the host already runs at (the test bot fast-forwards the host at a dev speed; a client's unpause carries
    /// that index back). The host's own requests (player 0) are not limited here.</summary>
    public static class SpeedRule
    {
        public static int Allowed(int requested, int player, int current, int releaseMax, int scaleCount)
        {
            int top = Math.Max(0, scaleCount - 1);
            int v = Math.Max(0, Math.Min(top, requested));
            if (player == 0) return v;
            int cap = Math.Max(Math.Max(0, Math.Min(top, releaseMax)), Math.Max(0, Math.Min(top, current)));
            return Math.Min(v, cap);
        }
    }

    /// <summary>One hospital's career record, as far as the map shows it.</summary>
    public sealed class HospitalMark
    {
        public string Id = "";
        public bool Visible, Unlocked, Playable, HasPlayed, RemixBadge;
        public bool Star1, Star2, Star3;
        public override bool Equals(object o)
        {
            var b = o as HospitalMark;
            return b != null && b.Id == Id && b.Visible == Visible && b.Unlocked == Unlocked && b.Playable == Playable && b.HasPlayed == HasPlayed && b.RemixBadge == RemixBadge && b.Star1 == Star1 && b.Star2 == Star2 && b.Star3 == Star3;
        }
        public override int GetHashCode() { return Id.GetHashCode(); }
    }

    /// <summary>
    /// The host's metagame progress that a client mirrors for the session: kudosh, what is unlocked (rooms, items, upgrades,
    /// customisation: "Type|asset name"), completed and available research (definition names), and each hospital's visible /
    /// unlocked / playable / played flags and stars. Names are the keys of BridgeUtil.Defs, so they mean the same on every copy.
    /// </summary>
    public sealed class CareerState
    {
        const int Magic = 0x31525243;   // "CRR1"

        public bool Sandbox;
        public int Silver, SilverCumulative;
        public List<string> Unlocks = new List<string>(), Research = new List<string>(), Available = new List<string>();
        public List<HospitalMark> Hospitals = new List<HospitalMark>();

        public byte[] Encode()
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(Magic); w.Write(Sandbox); w.Write(Silver); w.Write(SilverCumulative);
            WriteList(w, Unlocks); WriteList(w, Research); WriteList(w, Available);
            w.Write(Hospitals.Count);
            foreach (var h in Hospitals)
            {
                w.Write(h.Id);
                int f = (h.Visible ? 1 : 0) | (h.Unlocked ? 2 : 0) | (h.Playable ? 4 : 0) | (h.HasPlayed ? 8 : 0) | (h.RemixBadge ? 16 : 0) | (h.Star1 ? 32 : 0) | (h.Star2 ? 64 : 0) | (h.Star3 ? 128 : 0);
                w.Write((byte)f);
            }
            w.Flush();
            return ms.ToArray();
        }

        public static CareerState Decode(byte[] b)
        {
            if (b == null || b.Length < 8) return null;
            try
            {
                var r = new TwoPointCoop.Core.Net.SafeReader(new MemoryStream(b));
                if (r.ReadInt32() != Magic) return null;
                var s = new CareerState { Sandbox = r.ReadBoolean(), Silver = r.ReadInt32(), SilverCumulative = r.ReadInt32() };
                s.Unlocks = ReadList(r); s.Research = ReadList(r); s.Available = ReadList(r);
                int n = r.ReadInt32();
                if (n < 0 || n > 10000) return null;
                for (int i = 0; i < n; i++)
                {
                    var h = new HospitalMark { Id = r.ReadString() };
                    int f = r.ReadByte();
                    h.Visible = (f & 1) != 0; h.Unlocked = (f & 2) != 0; h.Playable = (f & 4) != 0; h.HasPlayed = (f & 8) != 0; h.RemixBadge = (f & 16) != 0;
                    h.Star1 = (f & 32) != 0; h.Star2 = (f & 64) != 0; h.Star3 = (f & 128) != 0;
                    s.Hospitals.Add(h);
                }
                return s;
            }
            catch (Exception) { return null; }
        }

        static void WriteList(BinaryWriter w, List<string> l) { w.Write(l.Count); foreach (var s in l) w.Write(s ?? ""); }
        static List<string> ReadList(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > 100000) throw new InvalidDataException("list too long");
            var l = new List<string>(n);
            for (int i = 0; i < n; i++) l.Add(r.ReadString());
            return l;
        }

        /// <summary>Entries of <paramref name="want"/> that <paramref name="have"/> lacks, in order.</summary>
        public static List<string> Missing(IEnumerable<string> want, IEnumerable<string> have)
        {
            var set = new HashSet<string>(have, StringComparer.Ordinal);
            return want.Where(x => !set.Contains(x)).ToList();
        }

        /// <summary>Hospitals whose record differs from the host's (or that this side does not list).</summary>
        public static List<HospitalMark> Different(IEnumerable<HospitalMark> host, IEnumerable<HospitalMark> mine)
        {
            var m = new Dictionary<string, HospitalMark>(StringComparer.Ordinal);
            foreach (var h in mine) m[h.Id] = h;
            var res = new List<HospitalMark>();
            foreach (var h in host) { HospitalMark x; if (!m.TryGetValue(h.Id, out x) || !x.Equals(h)) res.Add(h); }
            return res;
        }

        /// <summary>Host: may a client's kudosh purchase go through? Null = yes, otherwise the refusal reason.</summary>
        public static string KudoshRefusal(bool known, bool owned, int cost, int silver)
        {
            if (!known) return "unknown kudosh item";
            if (owned) return "already unlocked";
            if (cost < 0) return "bad price";
            if (silver < cost) return "not enough kudosh (" + silver + " of " + cost + ")";
            return null;
        }

        /// <summary>A short line for logs.</summary>
        public string Summary()
        {
            int stars = Hospitals.Sum(h => (h.Star1 ? 1 : 0) + (h.Star2 ? 1 : 0) + (h.Star3 ? 1 : 0));
            return (Sandbox ? "sandbox" : "career") + " kudosh " + Silver + ", " + Unlocks.Count + " unlocks, " + Research.Count + " researched, " + Hospitals.Count(h => h.Playable) + "/" + Hospitals.Count + " hospitals playable, " + stars + " stars";
        }
    }
}
