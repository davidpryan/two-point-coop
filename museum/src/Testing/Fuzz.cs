using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop.Testing
{
    /// <summary>"fuzz [seconds=120] [every=1.5] [seed=1] [actions=a,b,...]": random two-player play. Every `every` seconds this copy
    /// takes one random valid action (button paths where the bot has one, else a synced request like "act") without waiting for
    /// its result, so both copies act over each other. The scenario then lets things settle and compares digests: any
    /// combination that leaves the copies apart, resyncs or throws shows up there. Each action is logged as a TRACE line
    /// "fuzz &lt;n&gt; &lt;action&gt; &lt;args&gt;" so a failing run can be replayed by hand. The seed is mixed with the role, so the two copies
    /// make different choices but the same seed repeats the same run.
    /// Action names are the synced action names (coverage_map.py FUZZ_COVERS lists the same set).</summary>
    internal static class Fuzz
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static readonly string[] All =
        {
            "SetSpeed", "SetPause", "SetPrice", "HireStaff", "SellItem", "PlaceItem", "MoveItem", "TakeLoan", "RepayLoan",
            "SetSalary", "staff.payrise", "staff.break", "FireStaff", "room.open", "plot.start",
        };

        // rarer: things that remove or cost a lot
        static int Weight(string a)
        {
            switch (a)
            {
                case "FireStaff": case "plot.start": case "TakeLoan": case "RepayLoan": case "SellItem": return 1;
                case "PlaceItem": case "MoveItem": return 4;
                default: return 2;
            }
        }

        sealed class St { public Random Rng; public double Next, End; public int N; public string[] Pool; public Dictionary<string, int> Done = new Dictionary<string, int>(); public int Skipped; }

        public static StepResult Run(StepCtx c)
        {
            if (Runner.FatalError != null) return StepResult.Fail("co-op stopped: " + Runner.FatalError);
            var b = MuseumBridge.Instance;
            if (b == null || !b.InLevel || MuseumBridge.Time == null) { c.Note = "not in a museum"; return StepResult.Pending; }
            var s = Runner.Session;
            if (Bot.Role != "solo" && s == null) return StepResult.Fail("fuzz needs the co-op session (role=" + Bot.Role + ")");
            var st = c.Get<St>("fuzz");
            if (st == null)
            {
                int seed = (int)c.Line.OptNum("seed", 1) * 7919 + (Bot.Role == "host" ? 1 : Bot.Role == "client" ? 2 + Bot.Name.GetHashCode() % 97 : 0);
                string list = c.Line.Opt("actions", "");
                var pool = new List<string>();
                foreach (var a in list.Length > 0 ? list.Split(',') : All)
                    for (int w = Weight(a); w > 0; w--) pool.Add(a);
                st = new St { Rng = new Random(seed), Next = c.Elapsed, End = c.Elapsed + c.Line.OptNum("seconds", 120), Pool = pool.ToArray() };
                c.State["fuzz"] = st;
            }
            if (c.Elapsed >= st.End)
                return StepResult.Pass(st.N + " action(s): " + string.Join(" ", st.Done.OrderBy(kv => kv.Key).Select(kv => kv.Key + "=" + kv.Value).ToArray())
                    + (st.Skipped > 0 ? "; " + st.Skipped + " had nothing to act on" : ""));
            if (c.Elapsed < st.Next) return StepResult.Pending;
            st.Next = c.Elapsed + c.Line.OptNum("every", 1.5);
            string pick = st.Pool[st.Rng.Next(st.Pool.Length)];
            string what;
            try { what = Do(pick, st.Rng); }
            catch (Exception ex) { what = null; Bot.Out("FUZZ " + pick + " threw: " + ex.Message); }
            if (what == null) { st.Skipped++; return StepResult.Pending; }
            st.N++;
            int n; st.Done.TryGetValue(pick, out n); st.Done[pick] = n + 1;
            Bot.Trace("fuzz " + st.N + " " + pick + " " + what);
            c.Note = st.N + " action(s), last " + pick;
            return StepResult.Pending;
        }

        /// <summary>One action. Returns what it did, or null when there was nothing to act on.</summary>
        static string Do(string a, Random r)
        {
            var t = MuseumBridge.Time;
            switch (a)
            {
                case "SetSpeed":
                    if (t.IsPausedByUser) return null;
                    if (r.Next(2) == 0 && t.CanIncreaseTimeScale()) { t.IncreaseTimeScale(); return "+"; }
                    if (t.TimeScaleIndex > 1) { t.DecreaseTimeScale(); return "-"; }
                    return null;
                case "SetPause": t.TogglePause(); return "toggle";
                case "SetPrice":
                {
                    var tp = TicketPriceManager.Instance;
                    if (tp == null) return null;
                    int p = 5 + r.Next(36);
                    tp.SetTicketPrice(p);
                    return p.ToString(Inv);
                }
                case "HireStaff":
                {
                    var m = JobApplicantManager.Instance;
                    if (m == null || m.Pools == null) return null;
                    for (int i = 0; i < m.Pools.Count; i++)
                    {
                        var l = m.Pools[i].Applicants;
                        if (l == null || l.Count == 0) continue;
                        var cv = StaffExtras.FindUi<TPS.Game.UI.HireMenuCVUI>();
                        if (cv == null) return null;
                        var ap = l[r.Next(l.Count)];
                        cv.OpenMenu(ap);
                        cv.OnHire();
                        try { cv.CloseMenu(null); } catch (Exception) { }
                        return "pool " + i;
                    }
                    return null;
                }
                case "SellItem":
                {
                    var first = Steps.PlacedItem(false);
                    var all = GameIds.All<GameItemInstance>().Where(it => it != null && it.FloorArea != null && it.AddedToWorld && it.CanBeSold
                        && (first == null || it.Pointer != first.Pointer)).ToList();   // keep the template item for PlaceItem
                    if (all.Count == 0) return null;
                    var pick = all[r.Next(all.Count)];
                    BuildLogic.SellItem(pick, true, false, false, true);
                    return "item " + GameIds.HostId(pick);
                }
                case "PlaceItem":
                    return Submit(ActionKind.PlaceItem, "def", "$itemdef", "area", "$itemarea", "lp", "$itemlp+" + (2 + r.Next(11)), "rot", (90 * r.Next(4)).ToString(Inv), "var", "-1");
                case "MoveItem":
                {
                    var nw = Steps.PlacedItem(true);
                    var first = Steps.PlacedItem(false);
                    if (nw == null || first == null || nw.Pointer == first.Pointer) return null;
                    return Submit(ActionKind.MoveItem, "item", "$newest", "def", BuildNet.DefId(nw.Definition).ToString(Inv), "area", "$itemarea",
                        "lp", "$itemlp+" + (2 + r.Next(11)), "rot", (90 * r.Next(4)).ToString(Inv));
                }
                case "TakeLoan": return Submit(ActionKind.TakeLoan, "offer", "0");
                case "RepayLoan": return Submit(ActionKind.RepayLoan, "offer", "0");
                case "SetSalary": return Submit(ActionKind.SetSalary, "staff", r.Next(2) == 0 ? "$staff" : "$staff2", "salary", (800 + 100 * r.Next(20)).ToString(Inv), "silent", "1");
                case "staff.payrise": return SubmitOp(a, "staff", r.Next(2) == 0 ? "$staff" : "$staff2");
                case "staff.break": return SubmitOp(a, "staff", r.Next(2) == 0 ? "$staff" : "$staff2", "on", r.Next(2).ToString(Inv));
                case "FireStaff":
                {
                    var sm = StaffManager.Instance;
                    if (sm == null || sm.Staff == null || sm.Staff.Count < 3) return null;   // keep a few for the staff actions
                    return Submit(ActionKind.FireStaff, "staff", "$staff2");
                }
                case "room.open": return SubmitOp(a, "room", "$room", "open", r.Next(2).ToString(Inv));
                case "plot.start": return SubmitOp(a, "area", "$plot", "up", "0", "chk", "1");
            }
            return null;
        }

        static string SubmitOp(string op, params string[] kv)
        {
            var all = new string[kv.Length + 2];
            all[0] = "op"; all[1] = op;
            Array.Copy(kv, 0, all, 2, kv.Length);
            return Submit(ActionKind.GameSpecific, all);
        }

        /// <summary>Like the "act" step: a request on a client, applied here and broadcast on the host. Null when a $value has
        /// nothing to resolve to.</summary>
        static string Submit(ActionKind kind, params string[] kv)
        {
            var s = Runner.Session;
            if (s == null) return null;
            var a = new PlayerAction { Kind = kind };
            for (int i = 0; i + 1 < kv.Length; i += 2)
            {
                string v = Steps.Resolve(kv[i + 1]);
                if (v == null) return null;
                a.Args[kv[i]] = v;
            }
            if (Bot.Role == "client") { var b = MuseumBridge.Instance; if (b != null) a.Player = b.LocalPlayer; }
            s.Submit(a);
            return string.Join(",", a.Args.Select(x => x.Key + "=" + x.Value).ToArray());
        }
    }
}
