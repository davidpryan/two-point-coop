using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Mod.Probes;
using CoopRole = TwoPointCoop.Core.Coop.Role;
using TwoPointCoop.Core;

namespace TwoPointCoop.Mod.Bridge
{
    // Progress outcomes (docs/BRIDGE.md, "Sim outcomes"): research completion, objective/level-goal completion, challenge ends
    // (VIP visits, epidemics, emergencies, disasters...) with their reward, and stars. [IL] only.

    public sealed partial class GameBridge
    {
        // ---- research --------------------------------------------------------------------------------------------------

        void ApplyResearchDecision(byte[] payload)
        {
            string def = new R(payload).S();
            var rm = Game.Level.ResearchManager;
            ResearchProjectDefinition d = Defs.Find<ResearchProjectDefinition>(def);
            ResearchProject p = d == null ? null : rm.GetProject(d);
            if (p == null) { Sim.Counters.Skipped(SimDomains.Research); Log.Write("BRIDGE sim: research " + def + " is not a project here"); return; }
            // already done here: a second CompleteResearchProject gives the rewards twice. Not when only the career mirror completed it
            // (its metagame message came before this decision; SetComplete gave no rewards), R60.
            if (!d.Repeatable && p.IsComplete() && !ResearchMirroredHere(d)) { Sim.Counters.Skipped(SimDomains.Research); return; }
            p.SetComplete();
            ResearchGate.Deciding = p;   // the only completion a client lets through (Bridge_SimResearchComplete)
            try { rm.CompleteResearchProject(p); }
            finally { ResearchGate.Deciding = null; }
            if (d.Repeatable) p.ResearchedPoints = 0f;
            else ResearchDecidedHere(d);   // S54-1: the career mirror never takes it back
            Sim.Counters.Applied(SimDomains.Research);
            Log.Write("BRIDGE sim: research " + def + " completed (host)");
        }

        // ---- objectives and challenges ---------------------------------------------------------------------------------

        /// <summary>The key that names this objective on every copy, or null when it is not a level objective we can name.</summary>
        internal string ObjKey(Objective o)
        {
            var lo = o as LevelObjective;
            if (lo == null || lo is OnlineChallengeObjective) return null;
            var sc = o as StaffChallenge;
            var c = o as Challenge;
            string ck;
            // a challenge's key is its config, fixed for its life; cached because a client's emergency/epidemic calls FinishChallenge
            // (blocked, keyed) every frame while its completion condition holds, until the host's end arrives
            if (c != null && Sim.ChallengeKeys.TryGetValue(c, out ck)) return ck;
            string cfg = c == null ? null : Defs.Name(Refl.Get(c, "_definition"));
            if (c != null)
            {
                ck = ObjectiveKey.Make(false, 0, true, cfg, o.UniqueReference, Defs.Name(o.Definition));
                // two emergencies of one config can be live at once: the ChallengeManager suffix (set in the constructor, the same on
                // every copy since clients create challenges from the host's decisions in its order) tells them apart
                var em = c as ChallengeAmbulanceEmergency;
                if (em != null) ck = ObjectiveKey.WithInstance(ck, EmergencySuffix(em));
                // two live challenges of any other config (a forced start next to a scheduled one, PC run 260: four VIP inspections at
                // once): the host tags the newer one in its UniqueReference (saved, so a resync keeps it) and sends the tag with the
                // challenge decision (ChallengeInstanceTag, SimChallenges.cs)
                else ck = ObjectiveKey.WithInstance(ck, ChallengeInstance(c));
                // a finished challenge is not cached (S23-G2): its key is recomputed the same from its config and saved tag, and the
                // cache would otherwise keep every challenge of the session
                if (c.State != Objective.ObjectiveState.Finished && !(bool)Refl.Call(c, "IsComplete")) Sim.ChallengeKeys[c] = ck;
                return ck;
            }
            // A resignation threat (StaffChallengeResignation) is a plain LevelObjective with a Staff, not a StaffChallenge, so it was
            // keyed by its definition alone ("dStaffChallenge_Resignation"): with two staff members threatening to quit, the host's
            // "Failed" for one finished the other's threat on the client, which then resigned the wrong staff member (PC run 232,
            // -Net bad-link: doctor 168 resigned on the client only, "people.staff: host=28 here=27", a resync). Key it by its staff.
            var rs = o as StaffChallengeResignation;
            if (rs != null && rs.Staff != null) { int rid = Ids.IdOf(rs.Staff); if (rid > 0) return "r" + Inv.S(rid) + ":" + Defs.Name(o.Definition); }
            // IdOf, not Nid: a staff challenge also ends when its staff member was fired or resigned (Abandon on OnCharacterDestroyed),
            // and Nid would give that gone character a brand-new NetId the clients never heard of (and keep it numbered for good)
            return ObjectiveKey.Make(sc != null, sc == null || sc.Staff == null ? 0 : Ids.IdOf(sc.Staff), c != null, cfg, o.UniqueReference, Defs.Name(o.Definition));
        }

        internal LevelObjective FindObjective(string key)
        {
            var lsm = Game.Level == null ? null : Game.Level.LevelScriptManager;
            if (lsm == null || key == null) return null;
            // A finished challenge that waits for its debrief answer stays in ActiveObjectives under the same key ("c<config>") as a
            // newer one of that config: the live one wins, or the host's end of the new one was skipped here as "already complete".
            LevelObjective done = null, baseLive = null, baseDone = null;
            int baseLiveCount = 0;
            string wantedBase = ObjectiveKey.Base(key);
            bool plainKey = wantedBase == key;
            foreach (LevelObjective o in lsm.ActiveObjectives.Concat(lsm.StaffChallenges.Cast<LevelObjective>()).ToArray())
            {
                string k = ObjKey(o);
                if (k != key)
                {
                    // an instance part that differs here (an emergency suffix; an instance tag one side lacks): fall back to the
                    // config when that is unambiguous. Both ways: "c<config>#n3" here for the host's plain "c<config>" and back.
                    // But never a plain host key onto a candidate carrying a host instance tag ("#n<k>"): that tagged challenge is
                    // another visit of the config, and the host's untagged one simply has no exact match here (S21-P1, S23-R1).
                    if (k != null && ObjectiveKey.Base(k) == wantedBase && !(plainKey && HostTagged(k)))
                    {
                        if (o.State != Objective.ObjectiveState.Finished) { baseLive = o; baseLiveCount++; }
                        else if (baseDone == null) baseDone = o;
                    }
                    continue;
                }
                if (o.State != Objective.ObjectiveState.Finished) return o;
                if (done == null) done = o;
            }
            if (done != null) return done;
            if (baseLiveCount == 1) { Log.Write("BRIDGE sim: " + key + " matched by its config only (" + ObjKey(baseLive) + " here)"); return baseLive; }
            return baseLiveCount == 0 ? baseDone : null;
        }

        /// <summary>The key carries a host instance tag ("c&lt;config&gt;#n&lt;digits&gt;", ChallengeInstance), not an emergency suffix.</summary>
        static bool HostTagged(string k)
        {
            int h = k.LastIndexOf('#');
            return h > 0 && h + 2 < k.Length && k[h + 1] == 'n' && char.IsDigit(k[h + 2]);
        }

        static string EmergencySuffix(ChallengeAmbulanceEmergency em)
        {
            string id = em == null ? null : em.EmergencyID;
            if (string.IsNullOrEmpty(id)) return null;
            int us = id.LastIndexOf('_');
            return us >= 0 ? id.Substring(us + 1) : id;
        }

        // objective: key, completion type
        void ApplyObjectiveDecision(byte[] payload)
        {
            var r = new R(payload);
            string key = r.S(); int ct = r.I();
            try { ApplyObjectiveEnd(key, ct); }
            finally { EndResearchPickScope(key); }   // the host's reward picks for this end are used now or never (SimSpawnFollowups.cs)
        }

        void ApplyObjectiveEnd(string key, int ct)
        {
            LevelObjective o = FindObjective(key);
            if (o == null || o.State == Objective.ObjectiveState.Finished) { Sim.Counters.Skipped(SimDomains.Objective); if (o == null) Log.Write("BRIDGE sim: objective " + key + " is not active here"); return; }
            o.Finish((Objective.CompletionType)ct);
            Sim.Counters.Applied(SimDomains.Objective);
            Log.Write("BRIDGE sim: objective " + key + " finished (host: " + (Objective.CompletionType)ct + ")");
        }

        // chend: key, completion type, score
        void ApplyChallengeEndDecision(byte[] payload)
        {
            var r = new R(payload);
            string key = r.S(); int ct = r.I(), score = r.I();
            try { ApplyChallengeEnd(key, ct, score); }
            finally { EndResearchPickScope(key); }   // the host's reward picks for this end are used now or never (SimSpawnFollowups.cs)
        }

        void ApplyChallengeEnd(string key, int ct, int score)
        {
            var c = FindObjective(key) as Challenge;
            if (c == null || (bool)Refl.Call(c, "IsComplete")) { Sim.Counters.Skipped(SimDomains.ChallengeEnd); if (c == null) Log.Write("BRIDGE sim: challenge " + key + " is not active here"); return; }
            Refl.SetProp(c, "CompletionResult", (Objective.CompletionType)ct);
            HostChallengeScore = score; HostChallengeResult = (Objective.CompletionType)ct; HostChallengeEnding = c;
            try { Refl.Call(c, "FinishChallenge"); }
            finally { HostChallengeScore = null; HostChallengeResult = null; HostChallengeEnding = null; }
            Sim.Counters.Applied(SimDomains.ChallengeEnd);
            Log.Write("BRIDGE sim: challenge " + key + " ended (host: " + (Objective.CompletionType)ct + ", score " + score + ")");
        }

        // ---- year-end awards ---------------------------------------------------------------------------------------------

        /// <summary>Host: when the game year changes, evaluate every award once (DidWinAward is a pure query over last year's records) and
        /// send the results, so a client's yearly review and awards tab show the host's awards, not ones from its own statistics.</summary>
        void SimHostYearWatch()
        {
            var tm = Game.TimelineManager; var am = Game.Level == null ? null : Game.Level.HospitalAwardsManager;
            if (tm == null || am == null || !SimGate.HostReports) return;
            int y = tm.TotalGameYearsPassed;
            if (Sim.LastYear == y) return;
            bool first = Sim.LastYear < 0;
            Sim.LastYear = y;
            if (first || y == 0) return;
            var w = new W().I(y);
            var keys = am.AwardsConfig.AwardData.Keys.ToList();
            w.I(keys.Count);
            foreach (HospitalAwardsManager.AwardType t in keys)
            {
                Staff best; bool won = false;
                try { won = am.DidWinAward(t, out best, true); } catch (Exception ex) { best = null; Log.Error("award " + t, ex); }
                w.I((int)t).B(won).I(best == null ? 0 : Nid(best));
            }
            SimGate.HostEmit(SimDomains.Awards, "year", w.ToArray());
        }

        // awards: year, n, (type, won, staff NetId)*n
        void ApplyAwardsDecision(byte[] payload)
        {
            var r = new R(payload);
            int y = r.I(), n = r.I();
            Sim.Awards.Clear(); Sim.AwardsYear = y; Sim.AwardsLevel = LevelId;
            for (int i = 0; i < n; i++) { int t = r.I(); bool won = r.B(); int s = r.I(); Sim.Awards[t] = new KeyValuePair<bool, int>(won, s); }
            Sim.Counters.Applied(SimDomains.Awards);
            Log.Write("BRIDGE sim: the host's awards for year " + y + ": " + Sim.Awards.Count(kv => kv.Value.Key) + " won of " + n);
        }

        /// <summary>Client: the year of the host's award results for this level, -1 when none (kept across a resync of the same level).</summary>
        internal int HostAwardsYear { get { return Sim.AwardsYear >= 0 && Sim.AwardsLevel == LevelId ? Sim.AwardsYear : -1; } }

        /// <summary>Client: the host's result for an award this year, or false when it has not arrived.</summary>
        internal bool HostAward(HospitalAwardsManager.AwardType t, out bool won, out Staff best)
        {
            won = false; best = null;
            var tm = Game.TimelineManager;
            KeyValuePair<bool, int> v;
            if (tm == null || HostAwardsYear != tm.TotalGameYearsPassed || !Sim.Awards.TryGetValue((int)t, out v)) return false;
            won = v.Key; best = v.Value > 0 ? Find<Staff>(v.Value) : null;
            return true;
        }

        // ---- stars -----------------------------------------------------------------------------------------------------

        // star: index, level id
        void ApplyStarDecision(byte[] payload)
        {
            var r = new R(payload);
            int idx = r.I(); string level = r.S();
            var mg = Game.Level.Metagame;
            if (mg == null || Game.Level.Config == null || Game.Level.Config.UniqueId != level) { Sim.Counters.Skipped(SimDomains.Star); return; }
            object recsObj = Refl.Get(mg, "_hospitalRecordsByLevelID");
            var recs = recsObj as Dictionary<string, MetagameHospitalRecord>;
            MetagameHospitalRecord rec = null;
            if (recs != null) recs.TryGetValue(level, out rec);
            if (rec == null) { Sim.Counters.Skipped(SimDomains.Star); Log.Write("BRIDGE sim: star " + idx + " for " + level + ": this metagame has no record of the level"); return; }
            if (rec.HasStarBeenAwarded(idx)) { Sim.Counters.Skipped(SimDomains.Star); return; }
            mg.AwardStar((MetagameHospitalRecord.StarIndex)idx, Game.Level.Config, false);
            Sim.Counters.Applied(SimDomains.Star);
            Log.Write("BRIDGE sim: star " + idx + " awarded (host)");
        }
    }

    /// <summary>Client research gate (S29-R1). SimGate.ClientBlocks is false during any replay, so an objective reward replay
    /// (ApplyObjectiveDecision -> Finish -> GiveAllRewards -> AddPoints) ran vanilla and could complete a project locally.</summary>
    internal static class ResearchGate
    {
        /// <summary>The project ApplyResearchDecision is completing (null outside it).</summary>
        public static ResearchProject Deciding;
        public static bool ClientInLevel { get { var b = GameBridge.Instance; return b != null && b.Role == CoopRole.Client && b.InLevel; } }
    }

    // ---- patches -------------------------------------------------------------------------------------------------------

    /// <summary>Client research points: this copy's own sim still adds them (the bar moves), but never past just under the total:
    /// the completion is the host's (research decision).</summary>
    [HarmonyPatch] static class Bridge_SimResearchPoints
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ResearchProject), "AddPoints"); }
        static bool Prefix(ResearchProject __instance, float points, ref bool __result)
        {
            try
            {
                if (!ResearchGate.ClientInLevel || __instance.IsComplete()) return true;
                if (GameBridge.Applying)
                {
                    // a replay (objective / chend reward, S29-R1): the host's points arrive with the research progress mirror ("rpts");
                    // adding them here too could complete the project, or put the reward on a repeatable project the host's earlier
                    // "research" decision just restarted (the host's completion goes out before the reward's objective decision)
                    SimGate.Blocked(SimDomains.Research, "points " + Defs.Name(__instance.Definition));
                    __result = false;
                    return false;
                }
                float before = __instance.ResearchedPoints;
                bool held;
                float after = ResearchHold.Add(before, points, __instance.Definition.ResearchPoints, out held);
                __instance.ResearchedPoints = after;
                var h = __instance.OnPointsAdded;
                // the game invokes it with InvokeSafe; a throwing subscriber must not send us to the catch below, which would let the
                // original add the same points again (and complete the project locally)
                if (h != null && after > before) { try { h(after - before, __instance); } catch (Exception ex) { Log.Error("research OnPointsAdded", ex); } }
                __result = false;
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimResearchPoints", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_SimResearchComplete
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ResearchManager), "CompleteResearchProject"); }
        static bool Prefix(ResearchProject project)
        {
            try
            {
                // a client completes a project only inside the host's research decision, never during another replay (S29-R1)
                if (!ResearchGate.ClientInLevel || project == null || ReferenceEquals(project, ResearchGate.Deciding)) return true;
                SimGate.Blocked(SimDomains.Research, Defs.Name(project.Definition));
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimResearchComplete", ex); return true; }
        }
        static void Postfix(ResearchProject project)
        {
            try
            {
                if (!SimGate.HostReports || project == null) return;
                string def = Defs.Name(project.Definition);
                if (def != "") SimGate.HostEmit(SimDomains.Research, def, new W().S(def).ToArray());
            }
            catch (Exception ex) { Log.Error("Bridge_SimResearchComplete", ex); }
        }
    }

    /// <summary>Every objective ends here (level goals, staff challenges, plot challenges, a challenge's final step). Client: a level
    /// objective's end is blocked; host: reported with the completion type.</summary>
    [HarmonyPatch] static class Bridge_SimObjectiveFinish
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Objective), "Finish"); }
        static bool Prefix(Objective __instance, Objective.CompletionType completionType, out bool __state)
        {
            __state = true;
            try
            {
                if (SimGate.HostReports) { __state = __instance.State == Objective.ObjectiveState.Finished; return true; }
                if (!SimGate.ClientBlocks) return true;
                string key = GameBridge.Instance.ObjKey(__instance);
                if (key == null) return true;
                SimGate.Blocked(SimDomains.Objective, key + " " + completionType);
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimObjectiveFinish", ex); return true; }
        }
        static void Postfix(Objective __instance, Objective.CompletionType completionType, bool __state)
        {
            try
            {
                if (__state || !SimGate.HostReports) return;
                // A challenge's FinishChallenge calls Finish itself (OnChallengeFinished): that end travels as "chend", which a client
                // replays through FinishChallenge (reward by the host's score, advisor, debrief). An "objective" decision for it would be
                // sent first (this postfix runs inside FinishChallenge) and the client would Finish it directly, so its chend was skipped.
                if (__instance is Challenge && Bridge_SimFinishChallenge.Finishing.Contains((Challenge)__instance)) return;
                string key = GameBridge.Instance.ObjKey(__instance);
                if (key != null) SimGate.HostEmit(SimDomains.Objective, key, new W().S(key).I((int)completionType).ToArray());
            }
            catch (Exception ex) { Log.Error("Bridge_SimObjectiveFinish post", ex); }
        }
    }

    /// <summary>A challenge's end (time up, VIP left, epidemic contained, emergency over, abandoned, invalid): the result and the score
    /// that picks the reward are the host's.</summary>
    [HarmonyPatch] static class Bridge_SimFinishChallenge
    {
        /// <summary>Host: challenges inside their own FinishChallenge (their inner Objective.Finish is not sent as "objective").</summary>
        internal static readonly HashSet<Challenge> Finishing = new HashSet<Challenge>();
        /// <summary>S28-C1: host, the challenge whose FinishChallenge is about to look its reward up, and the score that lookup got.
        /// OnChallengeFinished can change CompletionResult afterwards (an epidemic declined or dismissed: Abandoned, score 3, becomes
        /// Failed, which CalculateChallengeScore then rates 0 = success), so the score is recorded at the lookup, not recomputed.</summary>
        internal static Challenge RewardLookup;
        internal static readonly Dictionary<Challenge, int> RewardScores = new Dictionary<Challenge, int>();
        static MethodBase TargetMethod() { return P.Find(typeof(Challenge), "FinishChallenge"); }
        static bool Prefix(Challenge __instance, out bool __state)
        {
            __state = true;
            try
            {
                if (SimGate.HostReports) { __state = (bool)Refl.Call(__instance, "IsComplete"); Finishing.Add(__instance); if (!__state) RewardLookup = __instance; return true; }
                if (!SimGate.ClientBlocks) return true;
                string key = GameBridge.Instance.ObjKey(__instance);
                if (key == null) return true;
                SimGate.Blocked(SimDomains.ChallengeEnd, key);
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimFinishChallenge", ex); return true; }
        }
        static void Postfix(Challenge __instance, bool __state)
        {
            Finishing.Remove(__instance);
            if (ReferenceEquals(RewardLookup, __instance)) RewardLookup = null;
            int recorded; bool haveRecorded = RewardScores.TryGetValue(__instance, out recorded);
            RewardScores.Remove(__instance);
            // S23-G2: drop the cached key once the challenge really finished (not on a client's blocked per-frame call)
            try { if (__instance != null && (__instance.State == Objective.ObjectiveState.Finished || (bool)Refl.Call(__instance, "IsComplete"))) GameBridge.Instance.Sim.ChallengeKeys.Remove(__instance); }
            catch (Exception ex) { Log.Error("challenge key drop", ex); }
            try
            {
                if (__state || !SimGate.HostReports) return;
                string key = GameBridge.Instance.ObjKey(__instance);
                if (key == null) return;
                int score = recorded;
                if (!haveRecorded)
                    try { score = (int)Refl.Call(__instance, "CalculateChallengeScore"); } catch (Exception ex) { Log.Error("challenge score", ex); }
                SimGate.HostEmit(SimDomains.ChallengeEnd, key, new W().S(key).I((int)__instance.CompletionResult).I(score).ToArray());
            }
            catch (Exception ex) { Log.Error("Bridge_SimFinishChallenge post", ex); }
        }
    }

    /// <summary>Client replay of a challenge end: the reward is picked with the host's score. Host: inside FinishChallenge, records the
    /// score the reward lookup received (S28-C1), which "chend" then carries.</summary>
    [HarmonyPatch] static class Bridge_SimChallengeReward
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeReward), "FindRewardForScore"); }
        static void Prefix(ref int score)
        {
            var c = Bridge_SimFinishChallenge.RewardLookup;
            if (c != null && SimGate.HostReports) { Bridge_SimFinishChallenge.RewardScores[c] = score; Bridge_SimFinishChallenge.RewardLookup = null; return; }
            var h = GameBridge.HostChallengeScore; if (h.HasValue && GameBridge.Applying) score = h.Value;
        }
    }

    /// <summary>Client replay of a challenge end: VIP visits, epidemics, earthquake and special-patient challenges re-derive
    /// CompletionResult inside their OnChallengeFinished override from this copy's own CalculateChallengeScore (the VIP's appraisal on
    /// this copy, which is gone once this copy's VIP has left: score 0, "failed"; the epidemic's counters, mirrored only once a second),
    /// so a visit the host passed was reported failed here (tannoy, objective result, OnChallengeCompleted). Every override ends with
    /// base.OnChallengeFinished(), which plays the tannoy and calls Finish(CompletionResult): the host's result is put back there.</summary>
    [HarmonyPatch] static class Bridge_SimChallengeResult
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Challenge), "OnChallengeFinished"); }
        static void Prefix(Challenge __instance)
        {
            try
            {
                var h = GameBridge.HostChallengeResult;
                if (!h.HasValue || !GameBridge.Applying || !ReferenceEquals(__instance, GameBridge.HostChallengeEnding) || __instance.CompletionResult == h.Value) return;
                Refl.SetProp(__instance, "CompletionResult", h.Value);
            }
            catch (Exception ex) { Log.Error("Bridge_SimChallengeResult", ex); }
        }
    }

    /// <summary>Client replay of a VIP visit's end (S31-B1): ChallengeVIP.OnChallengeFinished re-derives success from this copy's own
    /// CalculateChallengeScore (its VIP's appraisal, or 0 once its VIP has left) and fires OnChallengeVIPCompleted with that result
    /// (VIP-satisfied counter, "sub-goal complete") before Bridge_SimChallengeResult puts the host's result back in the base call. During
    /// the host's "chend" replay of this challenge the score is the host's (the reward score "chend" carries, S28-C1).</summary>
    [HarmonyPatch] static class Bridge_SimVipScore
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeVIP), "CalculateChallengeScore"); }
        static bool Prefix(ChallengeVIP __instance, ref int __result)
        {
            try
            {
                var h = GameBridge.HostChallengeScore;
                if (!h.HasValue || !GameBridge.Applying || !ReferenceEquals(__instance, GameBridge.HostChallengeEnding)) return true;
                __result = h.Value;
                Log.Write("BRIDGE sim: VIP challenge score " + h.Value + " (host's) used in this end's replay");
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimVipScore", ex); return true; }
        }
    }

    /// <summary>Award results (yearly review, awards tab): a client uses the host's results for this year once they arrived.</summary>
    [HarmonyPatch] static class Bridge_SimDidWinAward
    {
        static MethodBase TargetMethod() { return P.Find(typeof(HospitalAwardsManager), "DidWinAward"); }
        static bool Prefix(HospitalAwardsManager.AwardType awardType, ref Staff highestScorer, bool useLastYearsRecords, ref bool __result)
        {
            try
            {
                if (!useLastYearsRecords || !SimGate.ClientBlocks) return true;
                bool won; Staff best;
                if (!GameBridge.Instance.HostAward(awardType, out won, out best)) { SimGate.Blocked(SimDomains.Awards, awardType + " evaluated locally: the host's results have not arrived"); return true; }
                highestScorer = best; __result = won;
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimDidWinAward", ex); return true; }
        }
    }

    /// <summary>Stars (level goals' rewards, the level script's AwardGold). Client: blocked unless replayed; host: reported.</summary>
    [HarmonyPatch] static class Bridge_SimAwardStar
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Metagame), "AwardStar"); }
        static bool Prefix(MetagameHospitalRecord.StarIndex index, bool debug)
        {
            if (debug || !SimGate.ClientBlocks) return true;
            SimGate.Blocked(SimDomains.Star, index.ToString());
            return false;
        }
        static void Postfix(MetagameHospitalRecord.StarIndex index, LevelConfig levelConfig, bool debug)
        {
            try
            {
                if (debug || !SimGate.HostReports || levelConfig == null) return;
                if (Game.Level == null || !ReferenceEquals(Game.Level.Config, levelConfig)) return;
                SimGate.HostEmit(SimDomains.Star, "s" + (int)index, new W().I((int)index).S(levelConfig.UniqueId ?? "").ToArray());
            }
            catch (Exception ex) { Log.Error("Bridge_SimAwardStar", ex); }
        }
    }
}
