using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CoopRole = TwoPointCoop.Core.Coop.Role;
using CoopSession = TwoPointCoop.Core.Coop.CoopSession;
using Wire = TwoPointCoop.Core.Coop.Wire;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>Scenario-level messages between the two copies over the co-op session (CoopSession.SendScenario): sync barriers
    /// ("barrier &lt;name&gt;") and on-demand digest compares ("expect-same-digest"). Attached by CoopRunner when the session is created,
    /// so a message that arrives before the step runs is not lost.</summary>
    public static class Sync
    {
        static CoopSession _session;
        static readonly Dictionary<string, HashSet<int>> _peerArrived = new Dictionary<string, HashSet<int>>();   // barrier -> player indexes seen there
        static readonly HashSet<string> _mine = new HashSet<string>();                                            // barriers this copy has reached
        public static long ReplyId = -1, ReplySeq = -1;
        public static Dictionary<string, string> ReplyValues = new Dictionary<string, string>();
        static long _nextId;

        public static void Attach(CoopSession s)
        {
            _session = s;
            s.ScenarioMessage += OnMessage;
        }

        static void OnMessage(int from, Dictionary<string, string> v)
        {
            string kind = Wire.Get(v, "k");
            switch (kind)
            {
                case "barrier":
                {
                    string name = Wire.Get(v, "name");
                    HashSet<int> set;
                    if (!_peerArrived.TryGetValue(name, out set)) _peerArrived[name] = set = new HashSet<int>();
                    set.Add(from);
                    // answer so the peer sees us even if our first arrival went out while it was not listening (replies are not answered again)
                    if (_mine.Contains(name) && Wire.Get(v, "re") != "1") SendBarrier(name, true);
                    break;
                }
                case "digreq":
                    if (_session != null && _session.Role == CoopRole.Host) AnswerDigest(v);
                    break;
                case "digres":
                    ReplyId = Wire.GetLong(v, "id"); ReplySeq = Wire.GetLong(v, "seq");
                    ReplyValues = v.Where(kv => kv.Key.StartsWith("v.", StringComparison.Ordinal)).ToDictionary(kv => kv.Key.Substring(2), kv => kv.Value);
                    break;
            }
        }

        // ---- barrier

        static bool SendBarrier(string name, bool reply)
        {
            var s = _session;
            return s != null && s.SendScenario(new Dictionary<string, string> { { "k", "barrier" }, { "name", name }, { "re", reply ? "1" : "0" } });
        }

        /// <summary>Barrier step poll: announces this copy at the barrier (repeated once a second) and passes when the peer(s) are there too.</summary>
        public static StepResult Barrier(StepCtx c)
        {
            if (Settings.Role == Role.Solo) return StepResult.Skip("role=solo");
            string fatal = Net.CoopRunner.FatalError;
            if (fatal != null) return StepResult.Fail("co-op session stopped: " + fatal);
            var s = _session;
            if (s == null) return StepResult.Pending;
            string name = c.Line.Arg(0);
            if (name.Length == 0) return StepResult.Fail("usage: barrier <name> [timeout=<s>]");
            if (c.First) _mine.Add(name);
            if (c.First || c.Elapsed - c.Get<float>("sent", -10f) >= 1f) { c.State["sent"] = c.Elapsed; SendBarrier(name, false); }
            HashSet<int> set;
            _peerArrived.TryGetValue(name, out set);
            int have = set == null ? 0 : set.Count;
            int need = Settings.Role == Role.Host ? Math.Max(1, s.ActivePlayers.Count) : 1;
            c.Note = "barrier '" + name + "': " + have + "/" + need + " peer(s) there; " + Net.CoopRunner.Phase;
            return have >= need ? StepResult.Pass("barrier '" + name + "' reached by " + (have + 1) + " copies after " + c.Elapsed.ToString("0.0", CultureInfo.InvariantCulture) + " s") : StepResult.Pending;
        }

        // ---- digest compare

        static void AnswerDigest(Dictionary<string, string> v)
        {
            var r = new Dictionary<string, string> { { "k", "digres" }, { "id", Wire.Get(v, "id") }, { "seq", Wire.S(_session.Seq) } };
            foreach (string key in Wire.Get(v, "keys").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                double d;
                if (Digest.TryGet(key.Trim(), out d)) r["v." + key.Trim()] = d.ToString("R", CultureInfo.InvariantCulture);
            }
            _session.SendScenario(r);
        }

        static bool StreamKey(string k) { k = k.ToLowerInvariant(); return k == "rooms" || k == "items" || k == "hospital-items" || k == "staff"; }

        /// <summary>Client: asks the host for its values (every 0.25 s until they match). The host answers with its stream number and the
        /// values read in the same frame; keys that follow the ordered stream (rooms, items, staff) are only compared once this copy has
        /// applied exactly that number (so there is no waiting for a coincidence), host-mirrored ones (balance, day, speed) are compared
        /// as they arrive and retried while the mirror catches up.</summary>
        public static StepResult SameDigest(StepCtx c)
        {
            var s = _session;
            if (s == null) return StepResult.Fail("no co-op session");
            if (Settings.Role == Role.Host) return StepResult.Skip("checked on the client");
            string[] keys = c.Line.Opt("keys", "balance,rooms,items,staff").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (c.First) { c.State["id"] = ++_nextId; c.State["tries"] = 0; c.State["next"] = 0f; }
            long id = c.Get<long>("id");
            if (!Ops.InLevel() || !s.InStep) { c.Note = "client not in step (" + s.State + "); " + Net.CoopRunner.Phase; c.State["next"] = c.Elapsed + 0.25f; return StepResult.Pending; }
            if (ReplyId == id)
            {
                bool streamOk = s.Seq == ReplySeq;
                var diffs = new List<string>();
                int compared = 0;
                foreach (string k in keys)
                {
                    string hv; double mine;
                    if (!ReplyValues.TryGetValue(k, out hv)) { diffs.Add(k + ": host has no value"); continue; }
                    if (StreamKey(k) && !streamOk) { diffs.Add(k + ": client at #" + s.Seq + ", host reply at #" + ReplySeq); continue; }
                    if (!Digest.TryGet(k, out mine)) { diffs.Add(k + ": unknown here"); continue; }
                    compared++;
                    double h = double.Parse(hv, CultureInfo.InvariantCulture);
                    if (Math.Abs(h - mine) > 0.0001) diffs.Add(k + ": host=" + hv + " here=" + mine.ToString("R", CultureInfo.InvariantCulture));
                }
                if (diffs.Count == 0) return StepResult.Pass("matches host at #" + ReplySeq + " (" + string.Join(",", keys) + ") after " + c.Get<int>("tries") + " ask(s), " + c.Elapsed.ToString("0.0", CultureInfo.InvariantCulture) + " s");
                c.Note = "no match yet: " + string.Join("; ", diffs.ToArray());
                ReplyId = -1;   // asked again below
                c.State["next"] = c.Elapsed + 0.25f; c.State["asked"] = false;
            }
            if (c.Elapsed >= c.Get<float>("next") && !c.Get<bool>("asked"))
            {
                c.State["asked"] = true; c.State["tries"] = c.Get<int>("tries") + 1;
                s.SendScenario(new Dictionary<string, string> { { "k", "digreq" }, { "id", Wire.S(id) }, { "keys", string.Join(",", keys) } });
                c.State["retry"] = c.Elapsed + 2f;   // a lost request is asked again
            }
            else if (c.Get<bool>("asked") && ReplyId != id && c.Elapsed >= c.Get<float>("retry")) c.State["asked"] = false;
            return StepResult.Pending;
        }
    }
}
