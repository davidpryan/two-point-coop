using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TwoPointCoop.Core.Net;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>Topic names and encoders for the Game messages the co-op session sends. See docs/SESSION.md.</summary>
    public static class Wire
    {
        public const string JoinInfo = "join.info", ActReq = "act.req", ActAns = "act.ans", ActDone = "act.done", HostStateTopic = "hs",
            Decision = "dec", Dig = "dig", DigRes = "dig.res", DigReq = "dig.req", Scn = "scn", Cursor = "cur", Players = "players", Ready = "ready",
            // appended: lifecycle notices (host away / back / saving) and the host's metagame progress
            Life = "lc", Meta = "meta",
            // appended (W7): text chat (client -> host: text; host -> everyone: from, name, text)
            Chat = "chat",
            // appended: a ping marker (client -> host: x y z; host -> everyone: from, name, x y z)
            Ping = "ping",
            // appended: "report a desync" (client -> host: id; host -> everyone: id, from, name)
            Report = "rep";

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static byte[] Encode(string topic, Dictionary<string, string> values)
        {
            return Protocol.Encode(new Message { Type = MsgType.Game, Text = topic, Values = values ?? new Dictionary<string, string>() });
        }

        public static string B64(byte[] b) { return b == null ? "" : Convert.ToBase64String(b); }
        public static byte[] FromB64(string s) { return string.IsNullOrEmpty(s) ? null : Convert.FromBase64String(s); }
        /// <summary>FromB64 for text from a peer: false (and null) when it is not base64, instead of a FormatException.</summary>
        public static bool TryFromB64(string s, out byte[] b)
        {
            b = null;
            if (string.IsNullOrEmpty(s)) return true;
            try { b = Convert.FromBase64String(s); return true; }
            catch (FormatException) { return false; }
        }

        public static string Get(Dictionary<string, string> v, string k, string dflt = "") { string s; return v != null && v.TryGetValue(k, out s) && s != null ? s : dflt; }
        public static long GetLong(Dictionary<string, string> v, string k, long dflt = 0) { long n; return long.TryParse(Get(v, k), NumberStyles.Integer, Inv, out n) ? n : dflt; }
        /// <summary>A room id from another player: a positive number in digits, else 0 (none).</summary>
        public static long GetRoom(Dictionary<string, string> v, string k) { string s = Get(v, k); long n; return s.Length > 0 && s.Length <= 19 && long.TryParse(s, NumberStyles.None, Inv, out n) ? n : 0; }
        public static float GetFloat(Dictionary<string, string> v, string k) { float n; return float.TryParse(Get(v, k), NumberStyles.Float, Inv, out n) ? n : 0f; }
        public static string S(long n) { return n.ToString(Inv); }
        public static string S(float n) { return n.ToString("R", Inv); }

        public static void WriteAction(PlayerAction a, Dictionary<string, string> v)
        {
            v["p"] = S(a.Player); v["rid"] = S(a.RequestId); v["kind"] = a.Kind.ToString();
            foreach (var kv in a.Args) v["a." + kv.Key] = kv.Value ?? "";
            if (a.Blob != null) v["blob"] = B64(a.Blob);
        }

        public static PlayerAction ReadAction(Dictionary<string, string> v)
        {
            ActionKind kind;
            string ks = Get(v, "kind");
            // a name only: Enum.TryParse also takes any number ("999"), which is no action at all
            if (ks.Length == 0 || char.IsDigit(ks[0]) || ks[0] == '-' || !Enum.TryParse(ks, out kind) || !Enum.IsDefined(typeof(ActionKind), kind)) return null;
            // a blob that is not base64 (a broken or modded peer): no action, so the host refuses it with an answer (Sweep 21 S21-F1)
            byte[] blob = null;
            if (v.ContainsKey("blob") && !TryFromB64(v["blob"], out blob)) return null;
            var a = new PlayerAction { Player = (int)GetLong(v, "p"), RequestId = GetLong(v, "rid"), Kind = kind };
            foreach (var kv in v) if (kv.Key.StartsWith("a.", StringComparison.Ordinal)) a.Args[kv.Key.Substring(2)] = kv.Value;
            if (v.ContainsKey("blob")) a.Blob = blob;
            return a;
        }

        public static Dictionary<string, string> WriteState(HostState s)
        {
            var v = new Dictionary<string, string>
            {
                { "ep", S(s.Epoch) }, { "lv", s.LevelId ?? "" }, { "bal", S(s.Balance) }, { "y", S(s.Year) }, { "m", S(s.Month) }, { "d", S(s.Day) },
                { "sp", S(s.SpeedIndex) }, { "pa", s.Paused ? "1" : "0" }, { "rep", S(s.Reputation) },
            };
            if (s.Extra != null) foreach (var kv in s.Extra) v["x." + kv.Key] = kv.Value ?? "";
            return v;
        }

        public static HostState ReadState(Dictionary<string, string> v)
        {
            var s = new HostState
            {
                Epoch = GetLong(v, "ep"), LevelId = Get(v, "lv"), Balance = GetLong(v, "bal"), Year = (int)GetLong(v, "y"), Month = (int)GetLong(v, "m"), Day = (int)GetLong(v, "d"),
                SpeedIndex = (int)GetLong(v, "sp"), Paused = Get(v, "pa") == "1", Reputation = (int)GetLong(v, "rep"),
            };
            foreach (var kv in v) if (kv.Key.StartsWith("x.", StringComparison.Ordinal)) s.Extra[kv.Key.Substring(2)] = kv.Value;
            return s;
        }

        public static string Fingerprint(Dictionary<string, string> v)
        {
            return string.Join("\u0001", v.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value).ToArray());
        }

        /// <summary>DLC ids for the handshake: trimmed, blanks dropped, duplicates removed, sorted. The real game reports one blank name and one duplicate.</summary>
        public static List<string> CleanDlc(IEnumerable<string> dlc)
        {
            if (dlc == null) return new List<string>();
            return dlc.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
        }
    }
}
