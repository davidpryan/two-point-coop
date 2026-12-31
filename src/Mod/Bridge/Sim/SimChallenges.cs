using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Mod.Probes;
using CoopRole = TwoPointCoop.Core.Coop.Role;
using TwoPointCoop.Core;
using UnityEngine;
using NetEntityState = TwoPointCoop.Core.Net.EntityState;

namespace TwoPointCoop.Mod.Bridge
{
    // Challenges and visitors, second wave (docs/BRIDGE.md, "Sim outcomes"). [IL] only.
    //   * Scheduled challenges (ChallengeSchedule.Play: the random VIP visits, epidemics, emergencies, disasters of a level) used to reach
    //     clients only as a log line: the host now sends the schedule, the config it picked and its UnityEngine.Random state ("challenge"
    //     decision, subject "sched"), and the client creates the same challenge on the same schedule (challenge constructors roll with
    //     UnityEngine.Random, e.g. an emergency's patient count). CreateNewChallenge carries the seed too.
    //   * Epidemic infection: any status effect whose modifiers include CharacterModifierInfected (the initial infected set rolled in
    //     ChallengeEpidemic.OnChallengeStarted and the contagion through CharacterModifierInteractWithOther) is the host's: a client never
    //     adds it itself, the host sends "infect" (character NetId, effect, on/off).
    //   * Challenge counters: an active epidemic's infected/cured/vaccines/escaped and an emergency's patients remaining/collected, death
    //     clock and scene deaths are copied from the host once a second when they change ("chstate", FieldBlob of the private fields).
    //     Also horde waves (wave, countdown, cures, streak, spawns left, construction progress, FinanceManager.IncomeMultiplier) and the
    //     special/earthquake patient counters; a horde wave starts and ends only from the host's "horde" decision (below).
    //   * VIP / inspection visitor: the host numbers the visitor its ChallengeVIP spawned ("vip"); the client binds its own VIP of the same
    //     challenge to that NetId and takes the host's name. Visitors with a NetId ride in the entity frames (position) and their removal
    //     is the host's despawn.
    //   * Room limbo: while the host edits a room's blueprint the room is out of its world and closed; clients close their copy too
    //     ("rlimbo") and put it back to the host's open state when the edit ends. Client actions on it are refused by the edit lock.

    internal static class SimMoreDomains
    {
        public const string Infect = "infect", ChallengeState = "chstate", Vip = "vip", Limbo = "rlimbo", AmbulancePatients = "ambpat",
            MonthStats = "mstats";
    }

    public sealed partial class GameBridge
    {
        bool ApplyMoreSimDecision(string domain, string subject, byte[] payload)
        {
            switch (domain)
            {
                case SimMoreDomains.Infect: ApplyInfectDecision(payload); return true;
                case SimMoreDomains.ChallengeState: ApplyChallengeStateDecision(payload); return true;
                case SimMoreDomains.Vip: ApplyVipDecision(payload); return true;
                case SimMoreDomains.Limbo: ApplyLimboDecision(payload); return true;
                case SimMoreDomains.AmbulancePatients: ApplyAmbulancePatientsDecision(payload); return true;   // SimEmergency.cs
                case SimMoreDomains.MonthStats: ApplyStatsDecision(subject, payload); return true;   // SimStats.cs
                case PestDomain: return ApplyPestDecision(subject, payload);   // SimPests.cs
                case SubGoalDomain: ApplySubGoalDecision(payload); return true;   // SimSubGoals.cs
                case SimRollDomains.Racoon: case SimRollDomains.AlienFlash: case SimRollDomains.Hygiene: return ApplyHostRollDecision(domain, subject, payload);   // SimHostRolls.cs
                default: return ApplyFollowupDecision(domain, subject, payload);   // SimSpawnFollowups.cs
            }
        }

        void SimMoreReset()
        {
            Sim.Routes.Clear(); Sim.Sent.Clear(); Sim.Loads.Clear(); Sim.PendingStats.Clear(); Sim.PendingVip.Clear();
            Sim.LimboRoom = 0; Sim.LimboHere.Clear(); Sim.NextChState = 0f; Sim.NextStats = 0f;
            SimEpidemic.Cache.Clear();
            SubGoalReset();   // SimSubGoals.cs
            HostRollsReset();   // SimHostRolls.cs
            Follow.Clear(); SimHorde.Destroying.Clear();   // SimSpawnFollowups.cs, horde waves below
        }

        void SimMoreTick(float now)
        {
            try
            {
                if (Role == CoopRole.Host && SimGate.HostReports)
                {
                    SimLimboWatch();
                    if (now >= Sim.NextChState) { Sim.NextChState = now + 1f; SimChallengeStateTick(); }
                    if (Sim.NextStats == 0f) Sim.NextStats = now + 2.5f;   // S33-5: first pass 2.5 s after a reset, off the 10 s item/research ticks
                    if (now >= Sim.NextStats) { Sim.NextStats = now + 15f; SimStatsTick(); }   // SimStats.cs
                }
                else if (Role == CoopRole.Client) SimLoadsTick(now);   // SimEmergency.cs
                SubGoalTick(now);   // SimSubGoals.cs: objective sub-goal counters (host sends, client re-applies)
                SimFollowTick(now);   // SimSpawnFollowups.cs: time tunnel era (host), waiting spawn follow-ups (client)
                HostRollsTick(now);   // SimHostRolls.cs: alien flashes / hygiene effects that waited for their character (client)
            }
            catch (Exception ex) { Log.Error("SimMoreTick", ex); }
        }

        // ---- scheduled challenges ------------------------------------------------------------------------------------------

        /// <summary>Host: UnityEngine.Random state captured just before a challenge is created (ChallengeSchedule.Play, CreateNewChallenge).</summary>
        internal static byte[] PendingChallengeSeed;
        internal static byte[] TakeChallengeSeed() { byte[] s = PendingChallengeSeed; PendingChallengeSeed = null; return s ?? new byte[0]; }

        static Dictionary<string, ChallengeSchedule> Schedules()
        {
            var cm = Game.Level == null ? null : Game.Level.ChallengeManager;
            return cm == null ? null : Refl.Get(cm, "_schedules") as Dictionary<string, ChallengeSchedule>;
        }

        /// <summary>Host: a schedule started a challenge. Payload: config name, schedule name, random state.</summary>
        internal void EmitSchedulePlay(ChallengeSchedule s, Challenge c)
        {
            var all = Schedules();
            string sched = all == null ? null : all.Where(kv => ReferenceEquals(kv.Value, s)).Select(kv => kv.Key).FirstOrDefault();
            string cfg = Defs.Name(Refl.Get(c, "_definition"));
            if (string.IsNullOrEmpty(sched) || cfg == "") { Log.Write("BRIDGE challenge: scheduled " + c.GetType().Name + " not sent (schedule or config has no name)"); return; }
            string tag = ChallengeInstanceTag(c);
            Decide("challenge", "sched", new W().S(cfg).S(sched).Bytes(TakeChallengeSeed()).S(tag).ToArray());
            Log.Write("BRIDGE challenge: schedule " + sched + " started " + cfg + (tag.Length > 0 ? " as " + tag : "") + " (sent)");
        }

        // ---- several live challenges of one config ----------------------------------------------------------------------

        // Every challenge of a config had the key "c<config>". With two live at once (PC run 260, coop-events: four VIP inspections),
        // the host's end, VIP and answers for one went to whichever the client found first: the client ended the wrong visit, bound
        // two host VIPs to one visitor (net 198 left behind, "missing=1") and kept one objective more than the host (slow.objectives
        // 5 vs 4, a resync). A challenge started while another of its config is live is tagged now: UniqueReference (empty for
        // challenges, saved with the level, never used by the game for them: Challenge.ShouldAddToExpiredObjectivesList is false)
        // = "coop#<n>", chosen by the host and sent with the challenge decision; ObjKey becomes "c<config>#n<n>".

        const string InstanceRefPrefix = "coop#";

        /// <summary>The instance part of a challenge's key ("n3"), or null for an untagged one.</summary>
        static string ChallengeInstance(Challenge c)
        {
            string r = c == null ? null : c.UniqueReference;
            return r != null && r.StartsWith(InstanceRefPrefix, StringComparison.Ordinal) && r.Length > InstanceRefPrefix.Length ? "n" + r.Substring(InstanceRefPrefix.Length) : null;
        }

        /// <summary>Host: tag a challenge that was just created when another live challenge has its config. Returns the tag ("" = none).</summary>
        internal string ChallengeInstanceTag(Challenge c)
        {
            var lsm = Game.Level == null ? null : Game.Level.LevelScriptManager;
            if (ChallengeInstance(c) != null) return c.UniqueReference;
            if (c == null || lsm == null || c is ChallengeAmbulanceEmergency) return "";
            string cfg = Defs.Name(Refl.Get(c, "_definition"));
            if (cfg == "") return "";
            bool other = false; int top = Sim.ChallengeSeq;
            foreach (LevelObjective o in lsm.ActiveObjectives)
            {
                var oc = o as Challenge;
                if (oc == null || ReferenceEquals(oc, c)) continue;
                string inst = ChallengeInstance(oc); int n;
                if (inst != null && int.TryParse(inst.Substring(1), out n) && n > top) top = n;   // tags loaded from a save
                if (oc.State != Objective.ObjectiveState.Finished && Defs.Name(Refl.Get(oc, "_definition")) == cfg) other = true;
            }
            if (!other) return "";
            Sim.ChallengeSeq = top + 1;
            string tag = InstanceRefPrefix + Inv.S(Sim.ChallengeSeq);
            SetChallengeInstance(c, tag);
            return tag;
        }

        /// <summary>Give a challenge its instance tag (host: just tagged; client: the host's tag from the challenge decision).</summary>
        internal void SetChallengeInstance(Challenge c, string tag)
        {
            if (c == null || string.IsNullOrEmpty(tag) || !tag.StartsWith(InstanceRefPrefix, StringComparison.Ordinal)) return;
            c.UniqueReference = tag;
            Sim.ChallengeKeys.Remove(c);   // a key cached before the tag (during its creation) is stale
            Log.Write("BRIDGE challenge: " + Defs.Name(Refl.Get(c, "_definition")) + " is " + ObjKey(c) + " (another of its config is live)");
        }

        /// <summary>The challenge ChallengeManager.CreateNewChallenge just added (the last of its active list).</summary>
        internal static Challenge NewestManagedChallenge()
        {
            var cm = Game.Level == null ? null : Game.Level.ChallengeManager;
            var list = cm == null ? null : Refl.Get(cm, "_activeChallengeList") as List<Challenge>;
            return list == null || list.Count == 0 ? null : list[list.Count - 1];
        }

        /// <summary>Client: create the host's scheduled challenge on the same schedule, with the host's random state.</summary>
        internal void ApplySchedulePlay(string cfgName, string sched, byte[] seed, string tag = null)
        {
            var all = Schedules(); ChallengeSchedule s;
            var cfg = Defs.Find<ChallengeConfig>(cfgName);
            if (all == null || !all.TryGetValue(sched, out s) || cfg == null) { Log.Write("BRIDGE challenge: schedule " + sched + " / config " + cfgName + " unknown here"); return; }
            var old = Refl.Get(s, "_activeChallenge") as Challenge;
            if (old != null && !(bool)Refl.Call(old, "IsComplete")) Log.Write("BRIDGE challenge: schedule " + sched + " still had " + old.GetType().Name + " here (replaced by the host's)");
            object prev = RandSeed.Set(seed);
            Challenge c;
            try { c = cfg.CreateChallenge(Game.Level); }
            finally { RandSeed.Restore(prev); }
            if (c == null) return;
            SetChallengeInstance(c, tag);
            Refl.Set(s, "_activeChallenge", c);
            Game.Level.LevelScriptManager.AddObjective(c);
            Log.Write("BRIDGE challenge: schedule " + sched + " started " + cfgName + " (host" + (prev != null ? ", seeded" : "") + ")");
        }

        // ---- epidemic infection -------------------------------------------------------------------------------------------

        // infect: character NetId, status effect definition, on
        internal void EmitInfect(Character c, CharacterStatusEffectDefinition fx, bool on)
        {
            int id = Ids.IdOf(c);
            if (id == 0) return;   // a character the host does not number (visitor): its infection stays local
            SimGate.HostEmit(SimMoreDomains.Infect, on ? "on" : "off", new W().I(id).S(Defs.Name(fx)).B(on).ToArray());
        }

        void ApplyInfectDecision(byte[] payload)
        {
            var r = new R(payload);
            int id = r.I(); string def = r.S(); bool on = r.B();
            Character c = Find<Character>(id);
            var fx = Defs.Find<CharacterStatusEffectDefinition>(def);
            var mc = c == null ? null : c.ModifiersComponent;
            if (mc == null || fx == null) { Sim.Counters.Skipped(SimMoreDomains.Infect); return; }
            bool has = mc.StatusEffects.ContainsKey(fx);
            if (has == on) { Sim.Counters.Skipped(SimMoreDomains.Infect); return; }
            SimEpidemic.Applying = true;
            try { if (on) mc.AddStatusEffect(fx); else mc.RemoveStatusEffect(fx); }
            finally { SimEpidemic.Applying = false; }
            Sim.Counters.Applied(SimMoreDomains.Infect);
            if (Sim.Counters.Count(SimMoreDomains.Infect, 1) <= 10) Log.Write("BRIDGE sim: net=" + id + (on ? " infected" : " no longer infected") + " (host)");
        }

        // ---- challenge counters -------------------------------------------------------------------------------------------

        // _finished too: a client's own UpdateChallenge sets it as soon as its local counters say "over" (at the start its infections
        // have not arrived: 0 infected), and while it is set RemoveInfection stops counting cures/vaccinations here
        static readonly string[] EpidemicFields = { "_numberInfected", "_numberCured", "_numberOfVaccines", "_numberLeftHospitalInfected", "_finished" };
        static readonly string[] EmergencyFields = { "_patientsInitialSpawn", "_patientsRemaining", "_patientsPlayerCollected", "_patientsRivalsCollected", "_cured", "_failed",
            "_deathsAtHospital", "_deathsAtScene", "_wouldBeDeadPatients", "_ticksBeforeFirstDeath", "_deathFreePeriodEnded", "_deathClockDuration",
            "_deathClockElapsed", "_deathClockElapsedTotal", "_playerHasDispatched" };

        /// <summary>The challenges whose counters are mirrored, by key (epidemic: its objective key; emergency: "e" + EmergencyKey).</summary>
        IEnumerable<KeyValuePair<string, Challenge>> MirroredChallenges()
        {
            var cm = Game.Level == null ? null : Game.Level.ChallengeManager;
            if (cm == null) yield break;
            foreach (ChallengeEpidemic ep in cm.GetActiveChallengesOfType<ChallengeEpidemic>())
            {
                string k = ObjKey(ep);
                if (k != null) yield return new KeyValuePair<string, Challenge>(k, ep);
            }
            foreach (ChallengeAmbulanceEmergency em in cm.GetActiveChallengesOfType<ChallengeAmbulanceEmergency>())
            {
                string k = EmergencyKey(em);
                if (k != null) yield return new KeyValuePair<string, Challenge>("e" + k, em);
            }
            // level challenges whose patients come from arrival callbacks (pspawn): horde waves, special and earthquake patients. They
            // are level objectives (not always in the ChallengeManager's lists): found among the live ActiveObjectives, by ObjKey.
            var lsm = Game.Level.LevelScriptManager;
            if (lsm == null) yield break;
            foreach (LevelObjective o in lsm.ActiveObjectives.ToArray())
            {
                var c = o as Challenge;
                if (c == null || o.State == Objective.ObjectiveState.Finished || !(IsHorde(c) || c is ChallengeSpecialPatient || c is ChallengeEarthquakePatients)) continue;
                string k = ObjKey(c);
                if (k != null) yield return new KeyValuePair<string, Challenge>(k, c);
            }
        }

        // ChallengeHorde (ChallengeHorde.cs:11-33; the auto-properties' backing fields) and ChallengeWaveObjectivesHorde
        // (ChallengeWaveObjectivesHorde.cs:13-39; it has no Cured/CureStreak). _patients is not sent: the pspawn follow-ups fill it.
        internal static readonly string[] HordeFields = { "<WaveIndex>k__BackingField", "<Countdown>k__BackingField", "<Cured>k__BackingField",
            "<CureStreak>k__BackingField", "_numToSpawn", "_constructionProgress" };
        internal static readonly string[] WaveHordeFields = { "<WaveNum>k__BackingField", "<WaveIndex>k__BackingField", "<Countdown>k__BackingField",
            "_numToSpawn", "_numSpawnedPending", "_constructionProgress", "_wavePatientIllnessedRequired", "_wavePatientIllnessedRemaining" };
        // ChallengeSpecialPatient.cs:19-23, ChallengeEarthquakePatients.cs:19-23
        static readonly string[] SpecialPatientFields = { "_numRemaining", "_numCured", "_numFailed" };

        static string[] CounterFields(Challenge c)
        {
            if (c is ChallengeEpidemic) return EpidemicFields;
            if (c is ChallengeAmbulanceEmergency) return EmergencyFields;
            if (c is ChallengeHorde) return HordeFields;
            if (c is ChallengeWaveObjectivesHorde) return WaveHordeFields;
            if (c is ChallengeSpecialPatient || c is ChallengeEarthquakePatients) return SpecialPatientFields;
            return null;
        }

        static bool IsHorde(Challenge c) { return c is ChallengeHorde || c is ChallengeWaveObjectivesHorde; }

        /// <summary>FinanceManager.IncomeMultiplier (public setter, private getter: its backing field). Horde waves and cure streaks set it
        /// (ChallengeHordeConfig.BeginStreak/EndStreak, ChallengeWaveObjectivesHordeConfig.StartWave).</summary>
        static float IncomeMultiplier()
        {
            var fm = Game.Level == null ? null : Game.Level.FinanceManager;
            return fm == null ? 0f : (float)Refl.Get(fm, "<IncomeMultiplier>k__BackingField");
        }

        void SimChallengeStateTick()
        {
            var live = new HashSet<string>();
            foreach (var kv in MirroredChallenges())
            {
                live.Add(kv.Key);
                string blob = FieldBlob.Encode(kv.Value, CounterFields(kv.Value));
                bool horde = IsHorde(kv.Value);
                float income = horde ? IncomeMultiplier() : 0f;
                if (!Sim.Sent.Changed("ch:" + kv.Key, horde ? blob + "|" + income.ToString("R", System.Globalization.CultureInfo.InvariantCulture) : blob)) continue;
                var w = new W().S(kv.Key).S(blob);
                if (horde) w.F(income);   // older clients stop reading after the blob
                SimGate.HostEmit(SimMoreDomains.ChallengeState, kv.Value.GetType().Name, w.ToArray());
            }
            var keep = new HashSet<string>(live.Select(k => "ch:" + k));
            foreach (string k in new[] { "stats:cur", "stats:year", "stats:cum" }) keep.Add(k);
            Sim.Sent.Keep(keep);
        }

        // chstate: key, FieldBlob; horde waves also the host's FinanceManager.IncomeMultiplier
        void ApplyChallengeStateDecision(byte[] payload)
        {
            var r = new R(payload);
            string key = r.S(), blob = r.S();
            Challenge c = MirroredChallenges().Where(kv => kv.Key == key).Select(kv => kv.Value).FirstOrDefault();
            if (c == null) { Sim.Counters.Skipped(SimMoreDomains.ChallengeState); return; }
            if (IsHorde(c)) { ApplyHordeState(c, blob, r.More ? r.F() : 0f); return; }
            int n = FieldBlob.Apply(c, blob);
            if (n == 0) return;
            var ep = c as ChallengeEpidemic;
            if (ep != null) { var sg = Refl.Get(ep, "_subGoal") as SubGoalEpidemic; if (sg != null) sg.UpdateProgress(); }
            Sim.Counters.Applied(SimMoreDomains.ChallengeState);
        }

        // ---- horde waves (DLC levels: ChallengeHorde, ChallengeWaveObjectivesHorde) -----------------------------------------------

        // A wave ends only in RemovePatient when the wave's _patients is empty (ChallengeHorde.cs:170, ChallengeWaveObjectivesHorde.cs:263),
        // so on a client (whose _patients only the pspawn follow-ups fill, and whose patient ends are the host's) it ended at other
        // times or never: the countdown, the next wave, construction progress (RoomItemConstructionSequenceComponent.Refresh,
        // ChallengeHorde.cs:141 / ChallengeWaveObjectivesHorde.cs:159) and the income multiplier stayed behind. Now a client never
        // starts or ends a wave itself (Bridge_SimHordeWave): the host sends each StartWave/EndWave ("horde": key, which, the counters
        // just before, its UnityEngine.Random state) and the client runs the same method from the same counters (advisor messages,
        // audio, the wave objective of ChallengeWaveObjectivesHorde, construction refresh, IncomeMultiplier). The counters themselves
        // follow chstate once a second. EndWave inside Destroy (ChallengeHorde.cs:52) runs on every copy and is not sent.

        /// <summary>Client (under the apply flag): the host's horde counters; construction refreshed when its progress moved.</summary>
        void ApplyHordeState(Challenge c, string blob, float income)
        {
            int before = ConstructionProgress(c);
            int n = FieldBlob.Apply(c, blob);
            int after = ConstructionProgress(c);
            if (after != before)
            {
                RefreshConstruction(c, after);
                Log.Write("BRIDGE sim: horde construction progress " + before + " -> " + after + " (host)");
            }
            var fm = Game.Level.FinanceManager;
            if (income > 0f && fm != null && Math.Abs(IncomeMultiplier() - income) > 0.0001f) { fm.IncomeMultiplier = income; n++; }
            if (n > 0) Sim.Counters.Applied(SimMoreDomains.ChallengeState);
        }

        static int ConstructionProgress(object horde) { return (int)Refl.Get(horde, "_constructionProgress"); }

        /// <summary>What EndWave does after its progress++ (ChallengeHorde.cs:141, ChallengeWaveObjectivesHorde.cs:160).</summary>
        static void RefreshConstruction(object horde, int progress)
        {
            var seq = Refl.TryGet<RoomItemConstructionSequenceComponent>(horde, "_constructionSequence");
            if (seq != null) seq.Refresh(progress, false);
        }

        /// <summary>Host: a horde wave started or ended (not inside Destroy).</summary>
        internal void EmitHordeWave(Challenge c, string which, string pre, byte[] seed)
        {
            string key = ObjKey(c);
            if (key == null) return;
            SimGate.HostEmit(SimFollowDomains.Horde, which, new W().S(key).S(which).S(pre).Bytes(seed ?? new byte[0]).ToArray());
            Log.Write("BRIDGE sim: horde " + key + " " + which + " wave (sent)");
        }

        // horde: challenge key, "start"/"end", counters FieldBlob before the call, random state
        void ApplyHordeDecision(byte[] payload)
        {
            var r = new R(payload);
            string key = r.S(), which = r.S(), pre = r.S(); byte[] seed = r.Bytes();
            var c = FindObjective(key) as Challenge;
            if (c == null || !IsHorde(c) || c.State == Objective.ObjectiveState.Finished) { Sim.Counters.Skipped(SimFollowDomains.Horde); Log.Write("BRIDGE sim: horde " + key + " is not active here (" + which + " wave skipped)"); return; }
            int before = ConstructionProgress(c);
            FieldBlob.Apply(c, pre);
            if (ConstructionProgress(c) != before) RefreshConstruction(c, ConstructionProgress(c));
            object prev = RandSeed.Set(seed);
            SimHorde.Applying = true;
            try { Refl.Call(c, which == "start" ? "StartWave" : "EndWave"); }
            finally { SimHorde.Applying = false; RandSeed.Restore(prev); }
            Sim.Counters.Applied(SimFollowDomains.Horde);
            Log.Write("BRIDGE sim: horde " + key + " " + which + " wave (host)");
        }

        // ---- VIP / inspection visitors -------------------------------------------------------------------------------------

        // vip: challenge key, visitor NetId, first, last, user name
        internal void EmitVip(ChallengeVIP ch, Visitor v)
        {
            string key = ObjKey(ch);
            int id = Nid(v);
            if (key == null || id == 0) return;
            CharacterName n = v.CharacterName;
            SimGate.HostEmit(SimMoreDomains.Vip, key, new W().S(key).I(id).S(n.FirstName.Term ?? "").S(n.LastName.Term ?? "").S(n.GetUserSpecifiedName() ?? "").ToArray());
            Log.Write("BRIDGE sim: VIP " + v.Name + " net=" + id + " arrived for " + key + " (sent)");
        }

        /// <summary>S28-C3: host, a snapshot was made (join or resync): the copy that loads it has a VIP/inspector already on its visit
        /// that no "vip" decision will ever name (EmitVip runs only at OnVisitorSpawned), so it stayed unbound (no position, no host
        /// despawn). The host tick re-sends "vip" for every live visit after the snapshot, as "ispawn" does (SimSpawned.Dirty).
        /// Copies that already bound it ignore it (BindVip: same NetId).</summary>
        internal static bool VipResend;

        internal void SimVipResendTick()
        {
            if (!VipResend || !SimGate.HostReports) return;
            VipResend = false;
            try
            {
                var lsm = Game.Level == null ? null : Game.Level.LevelScriptManager;
                if (lsm == null) return;
                foreach (LevelObjective o in lsm.ActiveObjectives.ToArray())
                {
                    var ch = o as ChallengeVIP;
                    if (ch != null && ch.VIP != null && Ids.IdOf(ch.VIP) != 0) EmitVip(ch, ch.VIP);
                }
            }
            catch (Exception ex) { Log.Error("SimVipResendTick", ex); }
        }

        void ApplyVipDecision(byte[] payload)
        {
            string key = new R(payload).S();
            var ch = FindObjective(key) as ChallengeVIP;
            if (ch != null && ch.VIP != null) { BindVip(ch, ch.VIP, payload); return; }
            Sim.PendingVip[key] = payload;   // our VIP has not arrived yet (or the challenge is not here): bind when it does
            Log.Write("BRIDGE sim: the host's VIP for " + key + " is waiting for this copy's VIP to arrive");
        }

        /// <summary>Client: this copy's ChallengeVIP spawned its visitor; bind it if the host's arrived first.</summary>
        internal void ClientVipSpawned(ChallengeVIP ch, Visitor v)
        {
            string key = ObjKey(ch); byte[] p;
            if (key == null || !Sim.PendingVip.TryGetValue(key, out p)) return;
            Sim.PendingVip.Remove(key);
            BindVip(ch, v, p);
        }

        void BindVip(ChallengeVIP ch, Visitor v, byte[] payload)
        {
            var r = new R(payload);
            string key = r.S(); int id = r.I(); string first = r.S(), last = r.S(), user = r.S();
            if (Ids.IdOf(v) == id) return;
            Ids.Bind(id, v);
            ApplyDepth++;
            try
            {
                var name = new CharacterName { FirstName = new LocalisedString(first), LastName = new LocalisedString(last) };
                if (!string.IsNullOrEmpty(user)) name.SetUserSpecifiedName(user);
                Refl.Set(v, "_name", name);
                Refl.SetProp(ch, "VIPName", v.Name);
            }
            catch (Exception ex) { Log.Error("BindVip", ex); }
            finally { ApplyDepth--; }
            Sim.Counters.Applied(SimMoreDomains.Vip);
            Log.Write("BRIDGE sim: VIP for " + key + " is net=" + id + " (" + v.Name + "; its look and tour stay this copy's, position follows the host)");
        }

        /// <summary>Host: visitors the host numbered (VIPs) in the entity frame.</summary>
        internal void SimVisitorEntities(CharacterManager cm, List<NetEntityState> list)
        {
            foreach (Visitor v in cm.Visitors)
            {
                int id = Ids.IdOf(v); if (id == 0) continue;
                var e = new NetEntityState(id, "visitor");
                Vector3 p = v.Position; e.X = p.x; e.Y = p.y; e.Z = p.z;
                e.Moving = true;
                e.Props["def"] = Defs.Name(v.Definition);
                list.Add(e);
            }
        }

        // ---- room limbo (host blueprint edit) ---------------------------------------------------------------------------------

        /// <summary>Host, every frame: the room whose blueprint the host is editing (out of the host's world, closed).</summary>
        void SimLimboWatch()
        {
            var bl = Game.Level == null ? null : Game.Level.BuildingLogic;
            Room r = bl != null && bl.CurrentState == BuildingLogic.State.EditRoomBlueprint ? EditSync.EditedRoom(bl) : null;
            int rid = r == null ? 0 : Nid(r);
            if (rid == Sim.LimboRoom) return;
            if (Sim.LimboRoom != 0)
            {
                Room old = Find<Room>(Sim.LimboRoom);
                SimGate.HostEmit(SimMoreDomains.Limbo, "off", new W().I(Sim.LimboRoom).B(false).B(old != null && old.IsOpen).ToArray());
            }
            if (rid != 0) SimGate.HostEmit(SimMoreDomains.Limbo, "on", new W().I(rid).B(true).B(false).ToArray());
            Sim.LimboRoom = rid;
        }

        // rlimbo: room NetId, on, host's open state when it ends
        void ApplyLimboDecision(byte[] payload)
        {
            var r = new R(payload);
            int id = r.I(); bool on = r.B(), open = r.B();
            Room room = Find<Room>(id);
            if (room == null) { Sim.LimboHere.Remove(id); Sim.Counters.Skipped(SimMoreDomains.Limbo); return; }
            try
            {
                if (on)
                {
                    Sim.LimboHere[id] = room.IsOpen;
                    if (room.IsOpen) room.Close();
                    Log.Write("BRIDGE sim: the host is editing room net=" + id + "'s blueprint: closed here until it is done");
                }
                else
                {
                    Sim.LimboHere.Remove(id);
                    if (open != room.IsOpen) { if (open) room.Open(); else room.Close(); }
                    Log.Write("BRIDGE sim: the host finished editing room net=" + id + " (open " + open + ")");
                }
                Sim.Counters.Applied(SimMoreDomains.Limbo);
            }
            catch (Exception ex) { Log.Error("ApplyLimboDecision", ex); }
        }
    }

    /// <summary>Epidemic infection status effects (any CharacterStatusEffectDefinition with a CharacterModifierInfected).</summary>
    internal static class SimEpidemic
    {
        public static bool Applying;
        public static readonly Dictionary<CharacterStatusEffectDefinition, bool> Cache = new Dictionary<CharacterStatusEffectDefinition, bool>();
        public static readonly FieldInfo CharacterField = AccessTools.Field(typeof(CharacterModifiersComponent), "_character");

        public static bool IsInfection(CharacterStatusEffectDefinition fx)
        {
            if (fx == null) return false;
            bool v;
            if (Cache.TryGetValue(fx, out v)) return v;
            v = fx.Modifiers != null && fx.Modifiers.Any(m => m is CharacterModifierInfected);
            Cache[fx] = v;
            return v;
        }

        public static Character Owner(CharacterModifiersComponent mc) { return CharacterField == null ? null : CharacterField.GetValue(mc) as Character; }
    }

    /// <summary>Infection added (initial infected set, contagion). Client: blocked unless the host's infect decision is applying it; host: a new
    /// infection of a numbered character is reported.</summary>
    [HarmonyPatch] static class Bridge_SimInfectAdd
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterModifiersComponent), "AddStatusEffect"); }
        static bool Prefix(CharacterModifiersComponent __instance, CharacterStatusEffectDefinition statusEffect, out bool __state)
        {
            __state = false;
            try
            {
                if (!SimEpidemic.IsInfection(statusEffect)) return true;
                var b = GameBridge.Instance;   // also inside other replays (a challenge answer can start the epidemic): only our infect decision may add it
                if (b != null && b.Role == CoopRole.Client && b.InLevel && !SimEpidemic.Applying)
                {
                    SimGate.Blocked(SimMoreDomains.Infect, Defs.Name(statusEffect));
                    return false;
                }
                __state = !__instance.StatusEffects.ContainsKey(statusEffect);
            }
            catch (Exception ex) { Log.Error("Bridge_SimInfectAdd", ex); }
            return true;
        }
        static void Postfix(CharacterModifiersComponent __instance, CharacterStatusEffectDefinition statusEffect, bool __state)
        {
            try
            {
                if (!__state || !SimGate.HostReports || !__instance.StatusEffects.ContainsKey(statusEffect)) return;
                var c = SimEpidemic.Owner(__instance);
                if (c != null) GameBridge.Instance.EmitInfect(c, statusEffect, true);
            }
            catch (Exception ex) { Log.Error("Bridge_SimInfectAdd post", ex); }
        }
    }

    /// <summary>Infection removed (vaccination, the epidemic's end, a cure). Runs on every copy (those paths are replayed); the host reports it
    /// so a removal no client path repeats still reaches them.</summary>
    [HarmonyPatch] static class Bridge_SimInfectRemove
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterModifiersComponent), "RemoveStatusEffect"); }
        static void Prefix(CharacterModifiersComponent __instance, CharacterStatusEffectDefinition statusEffect, out bool __state)
        {
            __state = false;
            try { __state = SimEpidemic.IsInfection(statusEffect) && __instance.StatusEffects.ContainsKey(statusEffect); }
            catch (Exception ex) { Log.Error("Bridge_SimInfectRemove", ex); }
        }
        static void Postfix(CharacterModifiersComponent __instance, CharacterStatusEffectDefinition statusEffect, bool __state)
        {
            try
            {
                if (!__state || !SimGate.HostReports || __instance.StatusEffects.ContainsKey(statusEffect)) return;
                var c = SimEpidemic.Owner(__instance);
                if (c != null) GameBridge.Instance.EmitInfect(c, statusEffect, false);
            }
            catch (Exception ex) { Log.Error("Bridge_SimInfectRemove post", ex); }
        }
    }

    /// <summary>The VIP (or inspector) a ChallengeVIP spawned. Host: numbered and reported. Client: bound to the host's NetId when that arrived first.</summary>
    [HarmonyPatch] static class Bridge_SimVipSpawned
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeVIP), "OnVisitorSpawned"); }
        static void Postfix(ChallengeVIP __instance, Visitor visitor)
        {
            try
            {
                var b = GameBridge.Instance;
                if (visitor == null || b == null) return;
                if (SimGate.HostReports) b.EmitVip(__instance, visitor);
                else if (b.Role == CoopRole.Client && b.InLevel) b.ClientVipSpawned(__instance, visitor);
            }
            catch (Exception ex) { Log.Error("Bridge_SimVipSpawned", ex); }
        }
    }

    /// <summary>Horde waves: a client starts and ends them only from the host's "horde" decision (SimHorde.Applying) or inside the
    /// challenge's own Destroy (every copy). Host: reports each one with the counters before it and its random state.</summary>
    internal static class SimHorde
    {
        public static bool Applying;
        /// <summary>Hordes inside their Destroy (its EndWave is local on every copy, not sent).</summary>
        public static readonly HashSet<Challenge> Destroying = new HashSet<Challenge>();

        internal sealed class Call { public string Pre; public byte[] Seed; }

        public static bool Before(Challenge c, string which, out Call state)
        {
            state = null;
            try
            {
                if (Destroying.Contains(c)) return true;
                var b = GameBridge.Instance;
                if (SimGate.HostReports)
                {
                    string[] f = c is ChallengeHorde ? GameBridge.HordeFields : GameBridge.WaveHordeFields;
                    state = new Call { Pre = FieldBlob.Encode(c, f), Seed = RandSeed.Capture() };
                    return true;
                }
                if (b != null && b.Role == CoopRole.Client && b.InLevel && !Applying)
                {
                    SimGate.Blocked(SimFollowDomains.Horde, which + " wave");
                    return false;
                }
            }
            catch (Exception ex) { Log.Error("SimHorde " + which, ex); }
            return true;
        }

        public static void After(Challenge c, string which, Call state)
        {
            try { if (state != null && SimGate.HostReports) GameBridge.Instance.EmitHordeWave(c, which, state.Pre, state.Seed); }
            catch (Exception ex) { Log.Error("SimHorde " + which + " post", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_SimHordeStart
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeHorde), "StartWave"); }
        static bool Prefix(ChallengeHorde __instance, out SimHorde.Call __state) { return SimHorde.Before(__instance, "start", out __state); }
        static void Postfix(ChallengeHorde __instance, SimHorde.Call __state) { SimHorde.After(__instance, "start", __state); }
    }

    [HarmonyPatch] static class Bridge_SimHordeEnd
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeHorde), "EndWave"); }
        static bool Prefix(ChallengeHorde __instance, out SimHorde.Call __state) { return SimHorde.Before(__instance, "end", out __state); }
        static void Postfix(ChallengeHorde __instance, SimHorde.Call __state) { SimHorde.After(__instance, "end", __state); }
    }

    [HarmonyPatch] static class Bridge_SimWaveHordeStart
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeWaveObjectivesHorde), "StartWave"); }
        static bool Prefix(ChallengeWaveObjectivesHorde __instance, out SimHorde.Call __state) { return SimHorde.Before(__instance, "start", out __state); }
        static void Postfix(ChallengeWaveObjectivesHorde __instance, SimHorde.Call __state) { SimHorde.After(__instance, "start", __state); }
    }

    [HarmonyPatch] static class Bridge_SimWaveHordeEnd
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeWaveObjectivesHorde), "EndWave"); }
        static bool Prefix(ChallengeWaveObjectivesHorde __instance, out SimHorde.Call __state) { return SimHorde.Before(__instance, "end", out __state); }
        static void Postfix(ChallengeWaveObjectivesHorde __instance, SimHorde.Call __state) { SimHorde.After(__instance, "end", __state); }
    }

    /// <summary>The scope of a horde's Destroy (its EndWave runs on every copy, unsent). Closed in the finalizer.</summary>
    [HarmonyPatch] static class Bridge_SimHordeDestroy
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeHorde), "Destroy"); }
        static void Prefix(ChallengeHorde __instance) { SimHorde.Destroying.Add(__instance); }
        static void Finalizer(ChallengeHorde __instance) { SimHorde.Destroying.Remove(__instance); }
    }

    [HarmonyPatch] static class Bridge_SimWaveHordeDestroy
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeWaveObjectivesHorde), "Destroy"); }
        static void Prefix(ChallengeWaveObjectivesHorde __instance) { SimHorde.Destroying.Add(__instance); }
        static void Finalizer(ChallengeWaveObjectivesHorde __instance) { SimHorde.Destroying.Remove(__instance); }
    }
}
