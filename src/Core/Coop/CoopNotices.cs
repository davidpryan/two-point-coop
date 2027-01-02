using System;
using System.Collections.Generic;
using System.Text;

namespace TwoPointCoop.Core.Coop
{
    public enum ToastKind { Info, Good, Warn, Error }

    public sealed class Toast
    {
        public string Text; public ToastKind Kind; public double Born; public float Alpha;
        /// <summary>Seconds it stays up (ToastQueue.LifeOf).</summary>
        public double Life = 6;
    }

    /// <summary>Short-lived on-screen notices (joined, left, refused, resync). Game-free: the overlay asks for the visible
    /// ones each frame and draws them. The same text again within <see cref="DedupeSeconds"/> only refreshes the first one;
    /// later, while the first is still up, it takes its place. Long texts and errors stay up longer.</summary>
    public sealed class ToastQueue
    {
        readonly List<Toast> _items = new List<Toast>();
        public double Lifetime = 6, FadeSeconds = 1;
        public double DedupeSeconds = 2;
        public int MaxVisible = 5;
        /// <summary>Longest time any toast stays up; the least for a warning and for an error.</summary>
        public double MaxLifetime = 20, WarnSeconds = 8, ErrorSeconds = 10;

        /// <summary>How long a text stays up: Lifetime for a short one, time to read a longer one (about 15 characters a second past
        /// the first 40), more for warnings and errors.</summary>
        public double LifeOf(string text, ToastKind kind)
        {
            double life = Lifetime;
            if (kind == ToastKind.Warn) life = Math.Max(life, WarnSeconds);
            else if (kind == ToastKind.Error) life = Math.Max(life, ErrorSeconds);
            life += Math.Max(0, (text ?? "").Length - 40) / 15.0;
            return Math.Max(Lifetime, Math.Min(MaxLifetime, life));
        }

        /// <summary>False when it was a repeat of a live toast.</summary>
        public bool Add(string text, ToastKind kind, double now)
        {
            if (string.IsNullOrEmpty(text)) return false;
            // warnings and errors are written lowercase after a prefix ("the host ended ..."): shown as sentences. Info and good toasts
            // often start with a player's name ("ann joined", "host invited you"), which keeps its own case.
            if (kind == ToastKind.Warn || kind == ToastKind.Error) text = char.ToUpperInvariant(text[0]) + text.Substring(1);
            foreach (var t in _items) if (t.Text == text && now - t.Born < DedupeSeconds) { t.Born = now; return false; }
            _items.RemoveAll(t => t.Text == text);
            _items.Add(new Toast { Text = text, Kind = kind, Born = now, Life = LifeOf(text, kind) });
            while (_items.Count > 20) _items.RemoveAt(0);
            return true;
        }

        /// <summary>Toasts still alive at <paramref name="now"/>, oldest first, at most MaxVisible (the newest ones); Alpha fades out over the last FadeSeconds.</summary>
        public List<Toast> Visible(double now)
        {
            _items.RemoveAll(t => now - t.Born >= t.Life);
            var res = new List<Toast>();
            int start = Math.Max(0, _items.Count - MaxVisible);
            for (int i = start; i < _items.Count; i++)
            {
                var t = _items[i];
                double left = t.Life - (now - t.Born);
                t.Alpha = left >= FadeSeconds ? 1f : (float)Math.Max(0, left / FadeSeconds);
                res.Add(t);
            }
            return res;
        }

        public void Clear() { _items.Clear(); }
        public int Count { get { return _items.Count; } }
    }

    /// <summary>Text for the co-op window's player list and the toasts. Pure functions.</summary>
    public static class CoopText
    {
        public static string PlayerState(PlayerInfo p) { return p.Loading ? "loading" + (p.LoadPercent < 0 ? "" : p.LoadPercent < 100 ? " " + p.LoadPercent + "%" : " (opening it)") : p.Status == 2 ? "OUT OF SYNC" : p.Status == 1 ? "syncing" : "active"; }

        public static string Ping(PlayerInfo p)
        {
            if (p.Index == 0) return "host";
            return p.PingMs < 0 ? "-" : p.PingMs + " ms" + (p.PingMs >= VerySlowMs ? " (very slow)" : p.PingMs >= SlowMs ? " (slow)" : "");
        }
        /// <summary>From here on a player notices the wait before the host answers, and from the second one everything they do lags.</summary>
        public const int SlowMs = 250, VerySlowMs = 600;

        /// <summary>"2  Alice (you)  34 ms  loading"</summary>
        public static string Row(PlayerInfo p, int localIndex)
        {
            var sb = new StringBuilder();
            sb.Append(p.Index + 1).Append("  ").Append(string.IsNullOrEmpty(p.Name) ? "Player " + (p.Index + 1) : p.Name);
            if (p.Index == localIndex) sb.Append(" (you)");
            sb.Append("   ").Append(Ping(p)).Append("   ").Append(PlayerState(p));
            string doing = PresenceText.Shown(p);
            if (doing.Length > 0) sb.Append("   ").Append(doing);
            return sb.ToString();
        }

        /// <summary>Stable colour for a player index (RGB 0..1), same on every copy so everyone sees the same colour per player.</summary>
        public static float[] PlayerColor(int index) { return Colors[((index % 4) + 4) % 4]; }   // asked every drawn frame: shared, not to be changed
        static readonly float[][] Colors =
        {
            new[] { 0.25f, 0.85f, 0.35f },   // host: green
            new[] { 1.00f, 0.35f, 0.30f },   // red
            new[] { 0.30f, 0.60f, 1.00f },   // blue
            new[] { 1.00f, 0.80f, 0.20f },   // yellow
        };

        /// <summary>Another player's name or text for a label that would read "&lt;color=...&gt;" as markup: the brackets become look-alikes.</summary>
        public static string NoMarkup(string s) { return string.IsNullOrEmpty(s) ? "" : s.Replace('<', '\u2039').Replace('>', '\u203a'); }

        /// <summary>The host's feed line for a refused request of another player: "isn't allowed to ... " for a permission, else RefusalLine.</summary>
        public static string FeedRefusal(PlayerAction a, string why, string label = null)
        {
            why = why ?? "";
            return why.StartsWith(Permissions.NotAllowed, StringComparison.Ordinal)
                ? "isn't allowed to " + why.Substring(Permissions.NotAllowed.Length) + " (" + (label ?? Label(a)) + " refused)"   // the host's own screen: not "you"
                : RefusalLine(a, why, label);
        }

        /// <param name="label">the game's own words for the action ("start an expedition"); null = made from its kind</param>
        public static string RefusedText(PlayerAction a, string reason, string label = null)
        {
            string what = label ?? Label(a);
            if (string.IsNullOrEmpty(reason)) reason = "refused by the host";
            // a permission refusal (the host switched that off for you) reads differently from a request that could not be done
            if (IsPermissionRefusal(reason)) return "Not allowed (" + what + "): " + reason;
            if (reason.StartsWith("not in step", StringComparison.Ordinal)) reason = "your game was catching up with the host; try again";
            return "The host couldn't do that (" + what + "): " + PlainReason(reason);
        }

        /// <summary>A refusal that only means "already done" (a second fire of a staff member who is leaving): neither a toast nor a feed line.</summary>
        public static bool IsSilentRefusal(PlayerAction a, string reason)
        {
            return a != null && a.Kind == ActionKind.FireStaff && reason != null && reason.IndexOf("already leaving", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>The staff ids a fire, break or training action names, for the "already leaving" check every copy makes before it
        /// runs or sends one (GameBridge.Gate); empty for any other kind. S39-F1.</summary>
        public static List<string> LeavingCheckIds(ActionKind kind, IDictionary<string, string> args)
        {
            var ids = new List<string>();
            // SetSalary and StaffJobs too (PC run on 0.14.76, coop-random-long: the host's own bot raised the salary of a janitor already
            // walking out; the client had already removed them, so "replay of SetSalary failed here: unknown staff 298" forced a resync)
            // RenameCharacter too (PC run 368 on 0.14.92, coop-random-long: the host's bot renamed a janitor B had fired, still walking
            // out on the host but already gone on B: "replay of RenameCharacter failed: unknown character 234", a resync). S58-1.
            string v;
            if (kind == ActionKind.RenameCharacter)
            {
                if (args != null && args.TryGetValue("what", out v) && v == "character" && args.TryGetValue("id", out v) && !string.IsNullOrEmpty(v)) ids.Add(v);
                return ids;
            }
            if (kind != ActionKind.TrainStaff && kind != ActionKind.StaffBreak && kind != ActionKind.FireStaff
                && kind != ActionKind.SetSalary && kind != ActionKind.StaffJobs) return ids;
            if (args == null) return ids;
            if (args.TryGetValue("staff", out v) && !string.IsNullOrEmpty(v)) ids.Add(v);
            if (args.TryGetValue("trainer", out v) && !string.IsNullOrEmpty(v)) ids.Add(v);
            if (args.TryGetValue("trainees", out v) && v != null) ids.AddRange(v.Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries));
            return ids;
        }

        /// <summary>Client replay of a host-done action whose only target, a character, is gone from this copy (a fired staff member who
        /// finished walking out here first, a patient who left): a name or an outfit on nobody changes nothing a digest or a player
        /// can see, so the replay is taken as done instead of forcing a resync. Only the per-character cosmetic kinds; a room rename
        /// or a per-type outfit still needs its target. S58-1.</summary>
        public static bool GoneCharacterReplayIsHarmless(ActionKind kind, IDictionary<string, string> args)
        {
            if (args == null) return false;
            string v;
            if (kind == ActionKind.RenameCharacter) return args.TryGetValue("what", out v) && v == "character";
            if (kind == ActionKind.StaffOutfit) return !args.ContainsKey("type") && args.TryGetValue("staff", out v) && !string.IsNullOrEmpty(v);
            return false;
        }

        public static bool IsPermissionRefusal(string reason)
        {
            return reason != null && reason.StartsWith("the host has not allowed", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Feed text for a refused request: "had an edit lock request refused" / "couldn't move the Bench there". Raw reasons stay in the log.</summary>
        public static string RefusalLine(PlayerAction a, string why, string label = null)
        {
            string w = (why ?? "").Trim();
            if (w.StartsWith("invalid placement", StringComparison.OrdinalIgnoreCase))
            {
                string nm = a.Get("nm"); string it = string.IsNullOrEmpty(nm) ? "the item" : "the " + nm;
                string verb = a.Kind == ActionKind.MoveItem ? "move" : "place";
                if (a.Kind == ActionKind.PlaceItem && !string.IsNullOrEmpty(nm)) it = ActivityText.AOrAn(nm);
                return "couldn't " + verb + " " + it + " there";
            }
            if (w.StartsWith("no upgrade to cancel", StringComparison.OrdinalIgnoreCase)) return "couldn't cancel that upgrade: there is none in progress";
            string k = label ?? Label(a);
            return "had " + ActivityText.AOrAn(k) + " request refused: " + PlainReason(w);
        }

        /// <summary>A request's name for players: "build room", and for the DLC catch-all its feature ("shoot pest"), never "dlc action".</summary>
        public static string Label(PlayerAction a)
        {
            if (a == null) return "action";
            if (a.Kind == ActionKind.DlcAction)
                switch (a.Get("op"))
                {
                    case "pest": return "shoot pest";
                    case "elec": return "electricity";
                    case "amb": return "ambulance";
                    default: return "DLC feature";
                }
            return Nice(a.Kind.ToString());
        }

        /// <summary>"$12,500" (the game's money style); the raw number stays in the log.</summary>
        public static string Money(long v)
        {
            return (v < 0 ? "-$" : "$") + Math.Abs(v).ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        }

        static readonly System.Text.RegularExpressions.Regex AffordRx = new System.Text.RegularExpressions.Regex(@"cannot afford (-?\d+)(?!\d)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        static readonly System.Text.RegularExpressions.Regex TileRx = new System.Text.RegularExpressions.Regex(@"\s*\(tile -?\d+,\s*-?\d+\)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>Player-facing form of a host refusal reason: no tile coordinates, money like the game, plain words for internal phrases.</summary>
        public static string PlainReason(string why)
        {
            if (string.IsNullOrEmpty(why)) return why;
            // an exception text from the host's apply ("StaffOutfit failed: NullReferenceException: ...") is for the log, not players
            if (why.IndexOf("Exception", StringComparison.Ordinal) >= 0) return "something went wrong on the host's side (it is in the host's log)";
            if (why.StartsWith("invalid placement", StringComparison.OrdinalIgnoreCase)) return "it can't go there";
            if (why.StartsWith("no upgrade to cancel", StringComparison.OrdinalIgnoreCase)) return "there is no upgrade in progress to cancel";
            string r = TileRx.Replace(why, "");
            r = AffordRx.Replace(r, m => { long v; return long.TryParse(m.Groups[1].Value, out v) ? "can't afford " + Money(v) : m.Value; });
            r = r.Replace("cannot afford", "can't afford");
            var map = new[] {
                "no priority repair to cancel", "there is no priority repair to cancel",
                "item cannot be repaired", "that item can't be repaired",
                "item is in a blueprint", "that item is still a blueprint",
                "no upgrade available", "there is no upgrade for that item",
                "upgrade not unlocked", "that upgrade isn't unlocked yet",
                "already upgrading", "it is already being upgraded",
                "bad group/member", "that option no longer exists",
                "plot not bought", "that plot hasn't been bought",
                "staff limit reached", "you have as many staff as you can have",
                "staff member is gone", "that staff member has left",
                "staff is not ready for promotion", "that staff member isn't ready for promotion",
                "no active campaign", "there is no campaign running",
                "loan offer not available", "that loan isn't available",
                "no such active loan", "that loan isn't active",
                "plot already bought", "that plot is already bought",
                "no trainees", "nobody to train",
            };
            for (int i = 0; i < map.Length; i += 2)
                if (r.StartsWith(map[i], StringComparison.OrdinalIgnoreCase)) return map[i + 1] + r.Substring(map[i].Length);
            if (r.StartsWith("unknown ", StringComparison.OrdinalIgnoreCase)) return "that no longer exists";
            return r;
        }

        /// <summary>"BuildRoom" -> "build room"</summary>
        public static string Nice(string pascal)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < pascal.Length; i++)
            {
                char c = pascal[i];
                if (char.IsUpper(c) && i > 0) sb.Append(' ');
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }
    }

    /// <summary>Spots other players joining or leaving by comparing successive player lists (a client only ever sees the list).</summary>
    public sealed class RosterWatcher
    {
        readonly Dictionary<int, string> _known = new Dictionary<int, string>();
        bool _primed;

        /// <summary>Returns toast texts for changes since the last call. The first call only records the list (no "joined" for players already there, except when <paramref name="announceFirst"/>).</summary>
        public List<KeyValuePair<string, ToastKind>> Observe(IList<PlayerInfo> players, int localIndex, bool announceFirst = false)
        {
            var res = new List<KeyValuePair<string, ToastKind>>();
            // A client (index > 0) can see a list without the host for a moment while (re)joining. Priming on it
            // would announce "<host> joined" when the full list lands, so wait for a list with someone else in it.
            if (!_primed && !announceFirst && localIndex > 0)
            {
                bool others = false;
                foreach (var p in players) if (p.Index != localIndex) { others = true; break; }
                if (!others) return res;
            }
            var now = new Dictionary<int, string>();
            foreach (var p in players) now[p.Index] = string.IsNullOrEmpty(p.Name) ? "Player " + (p.Index + 1) : p.Name;
            foreach (var kv in now)
                if (!_known.ContainsKey(kv.Key) && kv.Key != localIndex && (_primed || announceFirst))
                    res.Add(new KeyValuePair<string, ToastKind>(kv.Value + " joined", ToastKind.Good));
            foreach (var kv in _known)
                if (!now.ContainsKey(kv.Key) && kv.Key != localIndex)
                    res.Add(new KeyValuePair<string, ToastKind>(kv.Value + " left", ToastKind.Warn));
            _known.Clear();
            foreach (var kv in now) _known[kv.Key] = kv.Value;
            _primed = true;
            return res;
        }

        public void Reset() { _known.Clear(); _primed = false; }
    }
}
