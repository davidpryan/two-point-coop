using System;
using System.Collections.Generic;
using System.Globalization;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Bridge;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>Client side of the bot: tracks the requests this copy sent to the host (the bridge's LocalAction events) and the
    /// host's verdict (CoopSession.ActionAccepted / ActionRefused), so a step that asked for something can wait for "applied" or
    /// "refused" and report it. Matching is by the PlayerAction object, which the session carries unchanged.</summary>
    public static class Requests
    {
        /// <summary>A refusal that means another player got there first (the target is gone, taken, edited or leaving), as opposed to
        /// one about the request itself (an invalid spot, no money): the latter is not a lost race (PC run 226: "Invalid start location(s)").</summary>
        static bool RaceLost(string why)
        {
            string w = why ?? "";
            return w.StartsWith("unknown ", StringComparison.Ordinal) || w.Contains("leaving") || w.Contains("is editing") || w.Contains("is moving")
                || w.Contains("already") || w.Contains("no longer") || w.Contains("lost") || w.Contains("in use");
        }

        sealed class Rec { public PlayerAction A; public string State = "pending"; public string Why = ""; }

        static readonly List<Rec> _recs = new List<Rec>();
        static readonly Dictionary<PlayerAction, Rec> _by = new Dictionary<PlayerAction, Rec>();
        static CoopSession _session;
        static GameBridge _bridge;

        public static int Mark { get { return _recs.Count; } }

        /// <summary>True when nothing this copy sent or receives is still in flight: always on the host; on a client, it is in step
        /// (no buffered host steps to replay) and none of its last requests waits for a verdict. Steps.Waiting skips a wait=1 step
        /// at once only when this holds, so a target that a replay is about to create is still waited for.</summary>
        public static bool Settled
        {
            get
            {
                if (!GameBridge.ClientLive) return true;
                var s = _session;
                if (s == null || !s.InStep) return false;
                for (int i = _recs.Count - 1, k = 0; i >= 0 && k < 50; i--, k++) if (_recs[i].State == "pending") return false;
                return true;
            }
        }

        /// <summary>The newest request of that kind with Args[arg]==value sent since <paramref name="mark"/>: "none", "pending", "applied" or
        /// "refused" (why = the host's reason). For requests the bridge raises by itself some frames after a step acted (the edit lock).</summary>
        public static string Verdict(int mark, ActionKind kind, string arg, string value, out string why)
        {
            why = "";
            for (int i = _recs.Count - 1; i >= mark; i--)
            {
                var r = _recs[i];
                if (r.A.Kind != kind || r.A.Get(arg) != value) continue;
                why = r.Why; return r.State;
            }
            return "none";
        }

        /// <summary>Clicks this client did not send because the staff member is already leaving here (GameBridge.LeavingNotSent):
        /// the _recs index at that moment and the reason. Await counts one since its mark as a refusal (PC run on 0.14.77, coop-pairs
        /// FAIL 52: set-salary on a Nurse the host had just fired read "no request reached the bridge").</summary>
        static readonly List<KeyValuePair<int, string>> _notSent = new List<KeyValuePair<int, string>>();
        static bool _notSentHooked;

        public static void Attach(CoopSession s, GameBridge b)
        {
            if (!_notSentHooked) { _notSentHooked = true; GameBridge.LeavingNotSent += (k, why) => _notSent.Add(new KeyValuePair<int, string>(_recs.Count, k + ": " + why)); }
            if (_bridge != null) _bridge.LocalAction -= OnLocal;
            _session = s; _bridge = b;
            if (b != null) b.LocalAction += OnLocal;
            s.ActionAccepted += a => Get(a).State = "applied";
            s.ActionRefused += (a, why) => { Rec r = Get(a); r.State = "refused"; r.Why = why ?? ""; };
        }

        static void OnLocal(PlayerAction a) { Get(a); }

        static Rec Get(PlayerAction a)
        {
            Rec r;
            if (!_by.TryGetValue(a, out r)) { r = new Rec { A = a }; _by[a] = r; _recs.Add(r); }
            return r;
        }

        /// <summary>Waits for every request sent since <paramref name="mark"/>. Pass = all applied (or, with expect=refused on the
        /// step line, refused). Fail = refused when it should not be, applied when a refusal was expected, or no request was sent.
        /// <paramref name="effectKey"/>: also wait until that digest key reached <paramref name="effectTarget"/> (the host's replay).</summary>
        public static StepResult Await(StepCtx c, int mark, string what, bool allowNone, string effectKey, double effectTarget)
        {
            bool wantRefusal = string.Equals(c.Line.Opt("expect"), "refused", StringComparison.OrdinalIgnoreCase);
            bool either = string.Equals(c.Line.Opt("expect"), "either", StringComparison.OrdinalIgnoreCase);   // a race several players may win or lose
            int n = 0, applied = 0, refused = 0; string why = "";
            string kinds = "";
            for (int i = mark; i < _recs.Count; i++)
            {
                n++; kinds += (kinds.Length > 0 ? "," : "") + _recs[i].A.Kind;
                if (_recs[i].State == "applied") applied++;
                else if (_recs[i].State == "refused") { refused++; why = _recs[i].Why; }
            }
            if (n == 0)
            {
                string ns = _notSent.Count > 0 && _notSent[_notSent.Count - 1].Key >= mark ? _notSent[_notSent.Count - 1].Value : null;
                if (ns != null)
                {
                    if (wantRefusal || either) return StepResult.Pass(what + ": not sent, refused here (" + (either ? "lost the race" : "as expected") + ") (" + ns + ")");
                    return StepResult.Fail(what + ": not sent: " + ns);
                }
                if (allowNone && !wantRefusal) return StepResult.Pass(what + " (no request needed: already in that state)");
                return StepResult.Fail(what + ": no request reached the bridge (the action did not go through the intercept)");
            }
            c.Note = n + " request(s) [" + kinds + "]: " + applied + " applied, " + refused + " refused, " + (n - applied - refused) + " waiting for the host";
            if (refused > 0)
            {
                // a refusal that carries an exception is a host bug, never a lost race (PC run: StaffOutfit NREs counted as passes)
                if (why != null && why.IndexOf("Exception", StringComparison.Ordinal) >= 0) return StepResult.Fail(what + ": the host threw: " + why);
                return wantRefusal || either ? StepResult.Pass(what + ": refused by the host" + (either ? (RaceLost(why) ? " (lost the race)" : " (refused for another reason)") : " as expected") + " (" + why + ")") : StepResult.Fail(what + ": the host refused: " + why);
            }
            if (applied + refused < n) return StepResult.Pending;
            if (wantRefusal) return StepResult.Fail(what + ": expected a refusal but the host applied it");
            var s = _session;
            if (s == null || !s.InStep) { c.Note = "applied by the host; waiting for this copy to be in step"; return StepResult.Pending; }
            double have;
            if (effectKey != null && Digest.TryGet(effectKey, out have) && have < effectTarget)
            { c.Note = "applied by the host; waiting for " + effectKey + " >= " + effectTarget.ToString("0", CultureInfo.InvariantCulture) + " here (have " + have.ToString("0", CultureInfo.InvariantCulture) + ")"; return StepResult.Pending; }
            return StepResult.Pass(what + ": " + n + " request(s) applied by the host after " + c.Elapsed.ToString("0.0", CultureInfo.InvariantCulture) + " s");
        }
    }
}
