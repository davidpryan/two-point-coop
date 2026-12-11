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
                default: return false;
            }
        }

        void SimMoreReset()
        {
            Sim.Routes.Clear(); Sim.Sent.Clear(); Sim.Loads.Clear(); Sim.PendingStats.Clear(); Sim.PendingVip.Clear();
            Sim.LimboRoom = 0; Sim.LimboHere.Clear(); Sim.NextChState = 0f; Sim.NextStats = 0f;
            SimEpidemic.Cache.Clear();
        }

        void SimMoreTick(float now)
        {
            try
            {
                if (Role == CoopRole.Host && SimGate.HostReports)
                {
                    SimLimboWatch();
                    if (now >= Sim.NextChState) { Sim.NextChState = now + 1f; SimChallengeStateTick(); }
                    if (now >= Sim.NextStats) { Sim.NextStats = now + 15f; SimStatsTick(); }   // SimStats.cs
                }
                else if (Role == CoopRole.Client) SimLoadsTick(now);   // SimEmergency.cs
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
            Decide("challenge", "sched", new W().S(cfg).S(sched).Bytes(TakeChallengeSeed()).ToArray());
            Log.Write("BRIDGE challenge: schedule " + sched + " started " + cfg + " (sent)");
        }

        /// <summary>Client: create the host's scheduled challenge on the same schedule, with the host's random state.</summary>
        internal void ApplySchedulePlay(string cfgName, string sched, byte[] seed)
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
        }

        void SimChallengeStateTick()
        {
            var live = new HashSet<string>();
            foreach (var kv in MirroredChallenges())
            {
                live.Add(kv.Key);
                string blob = FieldBlob.Encode(kv.Value, kv.Value is ChallengeEpidemic ? EpidemicFields : EmergencyFields);
                if (Sim.Sent.Changed("ch:" + kv.Key, blob)) SimGate.HostEmit(SimMoreDomains.ChallengeState, kv.Value.GetType().Name, new W().S(kv.Key).S(blob).ToArray());
            }
            var keep = new HashSet<string>(live.Select(k => "ch:" + k));
            foreach (string k in new[] { "stats:cur", "stats:year", "stats:cum" }) keep.Add(k);
            Sim.Sent.Keep(keep);
        }

        // chstate: key, FieldBlob
        void ApplyChallengeStateDecision(byte[] payload)
        {
            var r = new R(payload);
            string key = r.S(), blob = r.S();
            Challenge c = MirroredChallenges().Where(kv => kv.Key == key).Select(kv => kv.Value).FirstOrDefault();
            if (c == null) { Sim.Counters.Skipped(SimMoreDomains.ChallengeState); return; }
            int n = FieldBlob.Apply(c, blob);
            if (n == 0) return;
            var ep = c as ChallengeEpidemic;
            if (ep != null) { var sg = Refl.Get(ep, "_subGoal") as SubGoalEpidemic; if (sg != null) sg.UpdateProgress(); }
            Sim.Counters.Applied(SimMoreDomains.ChallengeState);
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
}
