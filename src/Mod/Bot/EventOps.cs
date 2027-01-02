using System;
using System.Collections.Generic;
using System.Linq;
using TH20;
using TwoPointCoop.Mod.Bridge;
using UnityEngine;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>Forced events and the player answers to them (coop-events): pests on demand and a shot at one, challenge notice and
    /// debrief answers, a staff member resigning, kudosh on demand and a kudosh purchase. Each runs the game's own method, so a
    /// client's goes through the same intercept a click would (a request to the host).</summary>
    internal static class EventOps
    {
        /// <summary>spawn-pest [n] [room=&lt;Type&gt;] (host): MonoBeastManager.SpawnBeastInner at a built room's centre, as the console's
        /// SpawnMonoBeast does; the mod's postfix sends each one to the clients ("pest" decision).</summary>
        public static StepResult SpawnPest(StepLine s)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            if (GameBridge.ClientLive) return StepResult.Skip("host-side step");
            var m = l.MonoBeastManager; if (m == null) return StepResult.Fail("this level has no pest manager");
            Room r = ActionOps.FindBuiltRoom(l, s.Opt("room", ""), 0);
            if (r == null) return StepResult.Fail("no built room" + (s.Opt("room", "").Length > 0 ? " of type " + s.Opt("room", "") : "") + " to put a pest in");
            int n = Math.Max(1, (int)s.OptNum("n", 0) > 0 ? (int)s.OptNum("n", 0) : ParseInt(s.Arg(0), 1));
            int before = m.Beasts.Count;
            Vector3 c = r.FloorPlan.WorldBounds.Center.ToWorldPosition();
            for (int i = 0; i < n; i++) m.SpawnBeastInner(c + new Vector3(0.3f * i, 0f, 0f), 0f, r);
            return StepResult.Pass("pests " + before + " -> " + m.Beasts.Count + " in " + r.Definition._type);
        }

        /// <summary>shoot-pest: the first live pest. Client: the request a click sends (DlcAction op=pest, the pest's key); host: the
        /// same shot the host applies for a client (the native click reads this copy's cursor, which a bot cannot aim).</summary>
        public static StepResult ShootPest(StepLine s)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            var m = l.MonoBeastManager; if (m == null) return StepResult.Fail("this level has no pest manager");
            if (m.Beasts.Count == 0) return Steps.Waiting(s, "no pest to shoot");
            var b = GameBridge.Instance;
            MonoBeast pick = m.Beasts.FirstOrDefault(x => x != null && b != null && b.Pests.IdOf(x) != 0) ?? m.Beasts.FirstOrDefault(x => x != null);
            if (pick == null) return StepResult.Fail("no pest to shoot");
            int key = b == null ? 0 : b.Pests.IdOf(pick);
            if (GameBridge.ClientLive)
            {
                GameBridge.Gate(TwoPointCoop.Core.Coop.ActionKind.DlcAction, Intercepts.Args("op", "pest", "pest", Inv.S(key), "eid", Inv.S(key != 0 ? 0 : pick.ID)));
                return StepResult.Pass("asked to shoot pest key " + key + " (" + m.Beasts.Count + " live)");
            }
            if (b == null || !GameBridge.Active) return StepResult.Skip("solo: no co-op shot path");
            b.BotShootPest(m, pick);
            return StepResult.Pass("shot pest key " + key + "; " + m.Beasts.Count + " live");
        }

        /// <summary>challenge-answer [resp=0] [stage=notice|debrief] [like=&lt;name&gt;]: the first active challenge waiting for that answer
        /// gets it through the game's handler (0 = accept on a notice). A client's answer is a ChallengeResponse request.</summary>
        public static StepResult ChallengeAnswer(StepLine s)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            string stage = s.Opt("stage", "notice"), like = s.Opt("like", "");
            string field = stage == "debrief" ? "_challengeDebriefNotice" : "_challengeNotice";
            string method = stage == "debrief" ? "HandleChallengeDebriefResponse" : "HandleChallengeNoticeResponse";
            int resp = (int)s.OptNum("resp", 0);
            var waiting = ExtraOps.ActiveChallenges(l).Where(ch => Refl.Get(ch, field) != null).ToList();
            Challenge pick = waiting.FirstOrDefault(ch => like.Length == 0 || Label(ch).IndexOf(like, StringComparison.OrdinalIgnoreCase) >= 0);
            if (pick == null)
                return Steps.Waiting(s, "no active challenge waiting for a " + stage + " answer" + (like.Length > 0 ? " like '" + like + "'" : "") + " (" +
                    ExtraOps.ActiveChallenges(l).Count() + " active, " + waiting.Count + " waiting)");
            Refl.Call(pick, method, resp);
            return StepResult.Pass("answered " + stage + " " + resp + " to " + Label(pick));
        }

        static string Label(Challenge ch) { try { return Defs.Name(Refl.Get(ch, "_definition")) + " " + ch.GetType().Name; } catch (Exception) { return ch.GetType().Name; } }

        /// <summary>resign [StaffType] (host): Staff.Resign on the first such staff member; the mod's "resign" decision tells the clients.</summary>
        public static StepResult Resign(StepLine s)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            if (GameBridge.ClientLive) return StepResult.Skip("host-side step (a resignation is the host's decision)");
            Staff st = ActionOps.FindStaff(l, s.Arg(0, "any"), (int)s.OptNum("staff-n", 0));
            if (st == null) return StepResult.Fail("no staff member of type '" + s.Arg(0, "any") + "'");
            int before = l.CharacterManager.StaffMembers.Count;
            st.Resign();
            return StepResult.Pass(st.Definition._type + " resigned; staff " + before + " -> " + l.CharacterManager.StaffMembers.Count);
        }

        /// <summary>ready-promotion [StaffType] (host): Staff.Debug_MarkForPromotion (the game's ReadyForPromotion, what enough
        /// experience does) on the first such staff member below the top rank (4; ReadyForPromotion does nothing there), hiring
        /// one first if there is none, so a promote step has someone to promote. Fails if nobody ends up ready (the auto-promote
        /// policy promotes at once). Readiness is a host decision ("BRIDGE sim: staff ... ready for promotion (host)" on a
        /// client), so a client's own call does nothing.</summary>
        public static StepResult ReadyPromotion(StepCtx c)
        {
            StepLine s = c.Line;
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            if (GameBridge.ClientLive) return StepResult.Skip("host-side step (readiness for promotion is the host's decision)");
            List<Staff> all = ActionOps.StaffOf(l, s.Arg(0, "any")).ToList();
            Staff st = all.FirstOrDefault(x => x.IsReadyForPromotion);
            if (st != null) return StepResult.Pass(st.Definition._type + " is already ready for promotion");
            st = all.Where(x => x.Rank < TopRank).Skip((int)s.OptNum("staff-n", 0)).FirstOrDefault();
            if (st == null) return HireForPromotion(c, l);
            st.Debug_MarkForPromotion();
            string msg = st.Definition._type + " rank " + st.Rank + ": ready for promotion " + st.IsReadyForPromotion;
            return st.IsReadyForPromotion ? StepResult.Pass(msg) : StepResult.Fail(msg + " (promoted at once by the auto-promote policy?)");
        }

        const int TopRank = 4;   // [IL] Staff.ReadyForPromotion: only Rank < 4

        /// <summary>Hires an applicant below the top rank; a later poll marks the new staff member.</summary>
        static StepResult HireForPromotion(StepCtx c, Level l)
        {
            StaffDefinition.Type type;
            try { type = (StaffDefinition.Type)Enum.Parse(typeof(StaffDefinition.Type), Ops.MapStaff(c.Line.Arg(0, "Doctor")), true); }
            catch (Exception) { return StepResult.Fail("no staff member below the top rank, and '" + c.Line.Arg(0) + "' is not a staff type to hire"); }
            JobApplicantPool pool = l.JobApplicantManager.GetJobApplicantPool(type);
            JobApplicant app = pool.Applicants.FirstOrDefault(a => a.Rank < TopRank);
            c.Note = "no " + type + " below the top rank; waiting to hire one (the clock must run)";
            if (app == null)
            {
                if (pool.Applicants.Count > 0 && pool.Applicants.Count >= pool.MaximumSize()) pool.RemoveApplicant(pool.Applicants[0]);
                Ops.NudgeApplicant(pool);
                return StepResult.Pending;
            }
            if (c.State.ContainsKey("hired")) return StepResult.Pending;
            Room room = Ops.HospitalRoom(l);
            if (room == null) return StepResult.Fail("no room to drop a new hire into");
            if (!l.FinanceManager.CanAfford(app.RecruitmentFee)) return StepResult.Fail("cannot afford fee " + app.RecruitmentFee);
            Ops.SpawnHire(l, pool, app, room);
            c.State["hired"] = true;
            return StepResult.Pending;
        }

        /// <summary>plot-challenge: the plot menu's "start challenge" button (SelectMenuHospitalPlot.StartChallengePressed) on the first plot
        /// whose challenge is available (HospitalPlot definition BuildObjective, Available, not active, under MaxPlotChallenges), through
        /// the same gate (a client's is a PlotChallenge request). Career levels only: a sandbox's plots have no challenges.</summary>
        public static StepResult PlotChallenge(StepLine s)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            int active = l.WorldState.HospitalPlots.Count(p => p.ChallengeActive);
            HospitalPlot pick = null;
            foreach (HospitalPlot p in l.WorldState.HospitalPlots)
            {
                var od = p.Definition == null || p.Definition.BuildObjective == null ? null : p.Definition.BuildObjective.Instance;
                if (od == null || p.ChallengeActive || !p.Definition.Available(l) || l.LevelScriptManager.IsObjectiveActive(od)) continue;
                pick = p; break;
            }
            if (pick == null && !l.WorldState.HospitalPlots.Any(p => p.Definition != null && p.Definition.BuildObjective != null && p.Definition.BuildObjective.Instance != null))
                return StepResult.Skip("this level has no plot challenges (" + Ops.PlotSummary(l) + ")");
            if (pick == null) return Steps.Waiting(s, "no plot challenge available (" + l.WorldState.HospitalPlots.Count + " plots, " + active + " challenges running)");
            if (active >= GameAlgorithms.Config.MaxPlotChallenges) return StepResult.Skip(active + " plot challenges already running (the game's limit)");
            int i = l.WorldState.HospitalPlots.IndexOf(pick);
            bool sent;
            try
            {
                sent = Bridge_PlotChallenge.Gate(pick);
                if (!sent) pick.StartChallenge();
            }
            finally { GameBridge.ObjectiveNameOverride = null; }
            return StepResult.Pass((sent ? "asked to start" : "started") + " the challenge of plot " + i);
        }

        /// <summary>close-level-message: close this copy's open level-script message (welcome / story popup that holds the level script)
        /// with its default choice, as the player's click does. On a client that is a request: the host closes its copy and the "lsmsg"
        /// decision lets the client's script go on (src/Mod/Bridge/LevelMessages.cs). Waits up to wait= for one to be open.</summary>
        public static StepResult CloseLevelMessage(StepLine s)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            NotificationMessage m = GameBridge.OpenLevelMessage();
            if (m == null) return Steps.Waiting(s, "no level-script message is open here");
            string key = GameBridge.LevelMessageKeyOf(m);
            int choice = 0; try { choice = m.Definition.DefaultChoice; } catch (Exception) { }
            l.Notifications.Remove(m);
            m.Delegate(choice);
            return StepResult.Pass((GameBridge.IsClient ? "closed here and asked the host to close " : "closed ") + key);
        }

        /// <summary>drift-objective: test sabotage. Creates a hidden objective on this copy only, as a level script that ran ahead or
        /// behind for good would leave it; the "slow.objectives" digest key must then resync the client once the difference lasts
        /// SlowKeySeconds (src/Mod/Bridge/SlowDigest.cs). Uses the first objective definition not already running here.</summary>
        public static StepResult DriftObjective(StepLine s)
        {
            Level l = Game.Level; if (l == null || l.LevelScriptManager == null) return StepResult.Fail("not in a level");
            ObjectiveDefinition pick = null;
            foreach (object o in Defs.All(typeof(ObjectiveDefinition)))
            {
                var od = o as ObjectiveDefinition;
                if (od != null && !l.LevelScriptManager.IsObjectiveActive(od)) { pick = od; break; }
            }
            if (pick == null) return StepResult.Skip("no objective definition to use");
            string name = "BotDrift_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            GameBridge.ApplyDepth++;   // this copy only: nothing is sent
            try { l.LevelScriptManager.CreateObjective(name, pick, false, true, false, true, false); }
            finally { GameBridge.ApplyDepth--; }
            return StepResult.Pass("created hidden objective " + name + " (" + Defs.Name(pick) + ") on this copy only");
        }

        /// <summary>award-kudosh &lt;n&gt; (host): Metagame.AwardSilver; the host state carries kudosh to the clients.</summary>
        public static StepResult AwardKudosh(StepLine s)
        {
            Level l = Game.Level; if (l == null || l.Metagame == null) return StepResult.Fail("not in a level");
            if (GameBridge.ClientLive) return StepResult.Skip("host-side step");
            int before = l.Metagame.TotalSilver();
            int n = ParseInt(s.Arg(0), 10);
            if (s.Opt("to", "") == "cheapest")
            {
                // leave exactly enough for the cheapest locked item: two players buying at once can't both succeed
                int cheapest = int.MaxValue;
                foreach (object o in Defs.All(typeof(RoomItemDefinition)))
                {
                    var u = o as ISilverUnlockable;
                    if (u == null) continue;
                    try { if (u.SilverUnlockToken == null || u.SilverCost() <= 0 || l.Metagame.HasUnlocked(u)) continue; cheapest = Math.Min(cheapest, u.SilverCost()); } catch (Exception) { }
                }
                if (cheapest == int.MaxValue) return StepResult.Skip("nothing locked behind kudosh here");
                n = cheapest - before;
            }
            l.Metagame.AwardSilver(n);
            return StepResult.Pass("kudosh " + before + " -> " + l.Metagame.TotalSilver());
        }

        /// <summary>kudosh-unlock [like=&lt;item&gt;]: Metagame.UnlockItem(spendSilver) on the cheapest locked item this copy can afford (a
        /// client's purchase is a KudoshUnlock request). Skips when nothing is locked (a sandbox that unlocks everything).</summary>
        public static StepResult KudoshUnlock(StepLine s)
        {
            Level l = Game.Level; var mg = l == null ? null : l.Metagame;
            if (mg == null) return StepResult.Fail("not in a level");
            string like = s.Opt("like", "");
            var locked = new List<ISilverUnlockable>();
            foreach (object o in Defs.All(typeof(RoomItemDefinition)))
            {
                var u = o as ISilverUnlockable; var d = o as RoomItemDefinition;
                if (u == null || d == null) continue;
                try { if (u.SilverUnlockToken == null || u.SilverCost() <= 0 || mg.HasUnlocked(u)) continue; } catch (Exception) { continue; }
                if (like.Length > 0 && Defs.Name(d).IndexOf(like, StringComparison.OrdinalIgnoreCase) < 0) continue;
                locked.Add(u);
            }
            if (locked.Count == 0) return StepResult.Skip("nothing locked behind kudosh here" + (like.Length > 0 ? " like '" + like + "'" : ""));
            var pick = locked.Where(u => mg.CanAffordSilver(u)).OrderBy(u => u.SilverCost()).FirstOrDefault();
            // expect=either: two players racing for the last affordable item; the other one's purchase may arrive first (PC run, -Net bad-link)
            if (pick == null && string.Equals(s.Opt("expect"), "either", StringComparison.OrdinalIgnoreCase))
                return StepResult.Skip("nothing affordable with " + mg.TotalSilver() + " kudosh (the other player bought first)");
            if (pick == null) return StepResult.Fail(locked.Count + " locked items, none affordable with " + mg.TotalSilver() + " kudosh (cheapest " + locked.Min(u => u.SilverCost()) + "); award-kudosh first");
            int before = mg.TotalSilver();
            mg.UnlockItem(pick, true, false);
            return StepResult.Pass("bought " + Defs.Name(pick) + " for " + pick.SilverCost() + "; kudosh here " + before + " -> " + mg.TotalSilver());
        }

        /// <summary>Bot text keys "pests" (live pests; positions differ by design) and "kudosh".</summary>
        public static bool TryDigest(string key, out string text)
        {
            text = null;
            Level l = Game.Level; if (l == null) return false;
            switch (key.ToLowerInvariant())
            {
                case "pests": if (l.MonoBeastManager == null) return false; text = l.MonoBeastManager.Beasts.Count.ToString(); return true;
                case "kudosh": if (l.Metagame == null) return false; text = l.Metagame.TotalSilver().ToString(); return true;
                default: return false;
            }
        }

        static int ParseInt(string t, int dflt) { int v; return int.TryParse(t, out v) ? v : dflt; }
    }
}
