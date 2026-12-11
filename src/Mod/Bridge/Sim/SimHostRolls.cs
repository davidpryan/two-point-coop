using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Core;
using TwoPointCoop.Mod.Probes;
using UnityEngine;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Bridge
{
    // Host rolls that used to stay local (docs/GAPS-REVIEW.md N9). [IL] only: built from the decompile, never run in the game.
    //
    //   * Raccoon raids (ChallengeRacoonAttack). The bins to raid are picked in the constructor (FindBinsToAttack, RandomItem) and one is
    //     raided per random interval (UpdateChallenge -> AttackNextBin, UnityEngine.Random.Range). Client: AttackNextBin is blocked.
    //     Host: an AttackNextBin postfix sends "racoon" (challenge ObjKey, the raided bin's NetId, the host's remaining bins); the client
    //     takes the host's remaining list (RaccoonBins.Merge), puts the raided bin last and runs its own AttackNextBin, which pops it.
    //     The raid ends only from the host (chend, SimProgress.cs); the litter a raccoon leaves stays local clutter (SimSpawned).
    //   * Alien flash appearances (AlienComponent.SetAlienAppearancePending, from the daily countdown ProcessAlienAppearanceDaily).
    //     Client: the pending flash is blocked. Host: a postfix sends "alienfx" (patient NetId, the host's next countdown); the client
    //     starts the same flash and takes the countdown. The flash's own timers are cosmetic and stay local.
    //   * Low-hygiene status effects (LowHygieneComponent.ChooseRandomStatusEffect: a GlobalRandomInstance chance, then a RandomItem of
    //     CharacterManager.LowHygieneStatusEffects). Client: the roll never runs and a local removal (hygiene back over the threshold,
    //     DisableStatusEffect) is blocked; hygiene itself is per copy. Host: "hyg" on (character NetId, effect) when the roll adds one
    //     and off when DisableStatusEffect removes it. The component's Destroy still removes the effect on every copy.
    //   Events for a character the client does not have yet wait in a RollQueue (src/Core/HostRolls.cs) for up to 60 s.

    internal static class SimRollDomains
    {
        public const string Racoon = "racoon", AlienFlash = "alienfx", Hygiene = "hyg";
    }

    public sealed partial class GameBridge
    {
        readonly RollQueue _rollQueue = new RollQueue();
        /// <summary>Client: inside the component's own Destroy (its removal of the effect is allowed).</summary>
        internal static int HygieneDestroying;

        internal void HostRollsReset() { _rollQueue.Clear(); HygieneDestroying = 0; }

        bool ApplyHostRollDecision(string domain, string subject, byte[] payload)
        {
            switch (domain)
            {
                case SimRollDomains.Racoon: ApplyRacoonDecision(payload); return true;
                case SimRollDomains.AlienFlash:
                case SimRollDomains.Hygiene:
                {
                    int id = new R(payload).I();
                    byte[] tagged = Tag(domain == SimRollDomains.Hygiene ? (byte)1 : (byte)2, payload);
                    if (Find<Character>(id) == null) { _rollQueue.Add(id, tagged, Time.realtimeSinceStartup); return true; }
                    RunRollEvent(tagged);
                    return true;
                }
            }
            return false;
        }

        static byte[] Tag(byte kind, byte[] payload) { var b = new byte[payload.Length + 1]; b[0] = kind; Buffer.BlockCopy(payload, 0, b, 1, payload.Length); return b; }

        /// <summary>Client, every tick: events that waited for their character.</summary>
        void HostRollsTick(float now)
        {
            if (Role != CoopRole.Client || _rollQueue.Count == 0) return;
            foreach (var kv in _rollQueue.Take(id => Find<Character>(id) != null, now))
            {
                ApplyDepth++;
                try { RunRollEvent(kv.Value); }
                catch (Exception ex) { Log.Error("HostRollsTick", ex); }
                finally { ApplyDepth--; }
            }
        }

        void RunRollEvent(byte[] tagged)
        {
            byte[] p = new byte[tagged.Length - 1]; Buffer.BlockCopy(tagged, 1, p, 0, p.Length);
            if (tagged[0] == 1) ApplyHygiene(p); else ApplyAlienFlash(p);
        }

        // ---- raccoon raids -------------------------------------------------------------------------------------------------

        static readonly FieldInfo BinsField = AccessTools.Field(typeof(ChallengeRacoonAttack), "_binsToAttack");
        static readonly FieldInfo RacoonsField = AccessTools.Field(typeof(ChallengeRacoonAttack), "_racoons");

        // racoon: challenge key, raided bin NetId, remaining bin NetIds (count + ids)
        internal void EmitRacoonAttack(ChallengeRacoonAttack c, RoomItem bin)
        {
            string key = ObjKey(c); if (key == null || bin == null) return;
            var left = BinsField.GetValue(c) as List<RoomItem> ?? new List<RoomItem>();
            var w = new W().S(key).I(Nid(bin)).I(left.Count);
            foreach (RoomItem it in left) w.I(Nid(it));
            SimGate.HostEmit(SimRollDomains.Racoon, key, w.ToArray());
        }

        void ApplyRacoonDecision(byte[] payload)
        {
            var r = new R(payload);
            string key = r.S(); int binId = r.I(), n = r.I();
            var hostLeft = new List<int>(n);
            for (int i = 0; i < n; i++) hostLeft.Add(r.I());
            var c = FindObjective(key) as ChallengeRacoonAttack;
            if (c == null) { Sim.Counters.Skipped(SimRollDomains.Racoon); Log.Write("BRIDGE sim: raccoon raid " + key + " is not active here"); return; }
            var list = BinsField.GetValue(c) as List<RoomItem>;
            if (list == null) { Sim.Counters.Skipped(SimRollDomains.Racoon); return; }
            list.Clear();
            foreach (int id in RaccoonBins.Merge(binId, hostLeft, id => Find<RoomItem>(id) != null)) list.Add(Find<RoomItem>(id));
            RoomItem bin = Find<RoomItem>(binId);
            if (bin == null) { Sim.Counters.Skipped(SimRollDomains.Racoon); Log.Write("BRIDGE sim: raccoon bin net=" + binId + " is not here"); return; }
            list.Add(bin);   // AttackNextBin pops the last one
            ApplyDepth++;
            try { Refl.Call(c, "AttackNextBin"); }
            finally { ApplyDepth--; }
            Sim.Counters.Applied(SimRollDomains.Racoon);
        }

        // ---- alien flashes --------------------------------------------------------------------------------------------------

        // alienfx: patient NetId, the host's days to the next flash
        internal void EmitAlienFlash(AlienComponent ac)
        {
            Patient p = null;
            if (ac == null || !ac.GetAlienPatient(ref p) || p == null) return;
            int id = Ids.IdOf(p); if (id == 0) return;
            SimGate.HostEmit(SimRollDomains.AlienFlash, "flash", new W().I(id).I((int)Refl.Get(ac, "_daysToNextAlienAppearance")).ToArray());
        }

        void ApplyAlienFlash(byte[] payload)
        {
            var r = new R(payload);
            int id = r.I(), days = r.I();
            var ac = Find<Character>(id)?.GetComponent<AlienComponent>();
            if (ac == null) { Sim.Counters.Skipped(SimRollDomains.AlienFlash); return; }
            ApplyDepth++;
            try { Refl.Call(ac, "SetAlienAppearancePending", true); }
            finally { ApplyDepth--; }
            Refl.Set(ac, "_daysToNextAlienAppearance", days);   // after: the call rolls its own
            Sim.Counters.Applied(SimRollDomains.AlienFlash);
        }

        // ---- low-hygiene status effects ---------------------------------------------------------------------------------------

        static readonly FieldInfo HygieneFx = AccessTools.Field(typeof(LowHygieneComponent), "_statusEffect");
        static readonly FieldInfo HygieneChar = AccessTools.Field(typeof(LowHygieneComponent), "_character");

        // hyg: character NetId, effect definition, on
        internal void EmitHygiene(LowHygieneComponent h, bool on)
        {
            var c = HygieneChar.GetValue(h) as Character;
            var fx = HygieneFx.GetValue(h) as CharacterStatusEffectDefinition;
            int id = c == null ? 0 : Ids.IdOf(c);
            if (id == 0 || fx == null) return;   // a character the host does not number (visitor): stays local
            SimGate.HostEmit(SimRollDomains.Hygiene, on ? "on" : "off", new W().I(id).S(Defs.Name(fx)).B(on).ToArray());
        }

        void ApplyHygiene(byte[] payload)
        {
            var r = new R(payload);
            int id = r.I(); string def = r.S(); bool on = r.B();
            Character c = Find<Character>(id);
            var fx = Defs.Find<CharacterStatusEffectDefinition>(def);
            var mc = c == null ? null : c.ModifiersComponent;
            var h = c == null ? null : c.GetComponent<LowHygieneComponent>();
            if (mc == null || fx == null) { Sim.Counters.Skipped(SimRollDomains.Hygiene); return; }
            if (on) { mc.AddStatusEffect(fx); if (h != null) HygieneFx.SetValue(h, fx); }
            else mc.RemoveStatusEffect(fx);
            Sim.Counters.Applied(SimRollDomains.Hygiene);
        }

        // ---- bot digest (src/Mod/Bot/Digest.cs) -------------------------------------------------------------------------------

        /// <summary>"racoons": per active raid, its NetId-less key and "raccoons now/bins left".</summary>
        internal static string RacoonDigest()
        {
            var b = Instance; var l = Game.Level; if (b == null || l == null || l.ChallengeManager == null) return "";
            var parts = new List<string>();
            foreach (var c in AllChallenges(l).OfType<ChallengeRacoonAttack>())
            {
                var bins = BinsField.GetValue(c) as System.Collections.IList; var rs = RacoonsField.GetValue(c) as System.Collections.IList;
                parts.Add((rs == null ? 0 : rs.Count) + "/" + (bins == null ? 0 : bins.Count));
            }
            parts.Sort(StringComparer.Ordinal);
            return string.Join(";", parts.ToArray());
        }

        static IEnumerable<Challenge> AllChallenges(Level l)
        {
            var list = Refl.Get(l.ChallengeManager, "_activeChallengeList") as System.Collections.IEnumerable;
            if (list == null) yield break;
            foreach (object o in list) { var c = o as Challenge; if (c != null) yield return c; }
        }

        /// <summary>"aliens": NetId:days to the next flash of every numbered alien.</summary>
        internal static string AlienDigest()
        {
            var b = Instance; var l = Game.Level; if (b == null || l == null) return "";
            var am = l.CharacterManager == null ? null : l.CharacterManager.GetAliensManager();
            if (am == null) return "";
            return RollDigest.Line(am.Aliens.Where(p => p != null).Select(p =>
            {
                var ac = p.GetComponent<AlienComponent>();
                return new KeyValuePair<int, string>(b.Ids.IdOf(p), ac == null ? "-" : Inv.S((int)Refl.Get(ac, "_daysToNextAlienAppearance")));
            }));
        }

        /// <summary>"hygiene": NetId:effect of every numbered character with a low-hygiene effect active.</summary>
        internal static string HygieneDigest()
        {
            var b = Instance; var l = Game.Level; if (b == null || l == null || l.CharacterManager == null) return "";
            var fxs = new HashSet<CharacterStatusEffectDefinition>(l.CharacterManager.LowHygieneStatusEffects ?? new List<CharacterStatusEffectDefinition>());
            if (fxs.Count == 0) return "";
            var pairs = new List<KeyValuePair<int, string>>();
            foreach (Character c in l.CharacterManager.AllCharacters)
            {
                var mc = c == null ? null : c.ModifiersComponent; if (mc == null) continue;
                foreach (var fx in mc.StatusEffects.Keys) if (fxs.Contains(fx)) pairs.Add(new KeyValuePair<int, string>(b.Ids.IdOf(c), Defs.Name(fx)));
            }
            return RollDigest.Line(pairs);
        }
    }

    // ---- patches -------------------------------------------------------------------------------------------------------

    /// <summary>A raccoon raids the next bin: the host's pick and timing.</summary>
    [HarmonyPatch] static class Bridge_RacoonAttack
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeRacoonAttack), "AttackNextBin"); }
        static bool Prefix(ChallengeRacoonAttack __instance, out RoomItem __state)
        {
            __state = null;
            if (SimGate.ClientBlocks) { SimGate.Blocked(SimRollDomains.Racoon, "raid"); return false; }
            try { var l = AccessTools.Field(typeof(ChallengeRacoonAttack), "_binsToAttack").GetValue(__instance) as List<RoomItem>; if (l != null && l.Count > 0) __state = l[l.Count - 1]; }
            catch (Exception ex) { Log.Error("Bridge_RacoonAttack", ex); }
            return true;
        }
        static void Postfix(ChallengeRacoonAttack __instance, RoomItem __state)
        {
            try { if (__state != null && SimGate.HostReports) GameBridge.Instance.EmitRacoonAttack(__instance, __state); }
            catch (Exception ex) { Log.Error("Bridge_RacoonAttack post", ex); }
        }
    }

    /// <summary>An alien's flash appearance: started by the host's countdown.</summary>
    [HarmonyPatch] static class Bridge_AlienFlash
    {
        static MethodBase TargetMethod() { return P.Find(typeof(AlienComponent), "SetAlienAppearancePending"); }
        static bool Prefix(bool bSet)
        {
            if (!bSet || !SimGate.ClientBlocks) return true;
            SimGate.Blocked(SimRollDomains.AlienFlash, "flash");
            return false;
        }
        static void Postfix(AlienComponent __instance, bool bSet)
        {
            try { if (bSet && SimGate.HostReports) GameBridge.Instance.EmitAlienFlash(__instance); }
            catch (Exception ex) { Log.Error("Bridge_AlienFlash post", ex); }
        }
    }

    /// <summary>The low-hygiene roll: the host's.</summary>
    [HarmonyPatch] static class Bridge_HygieneRoll
    {
        static MethodBase TargetMethod() { return P.Find(typeof(LowHygieneComponent), "ChooseRandomStatusEffect"); }
        static bool Prefix(ref bool __result)
        {
            if (!SimGate.ClientBlocks) return true;
            __result = false;   // keeps ticking; harmless, the roll never runs here
            return false;
        }
        static void Postfix(LowHygieneComponent __instance, bool __result)
        {
            try { if (__result && SimGate.HostReports) GameBridge.Instance.EmitHygiene(__instance, true); }
            catch (Exception ex) { Log.Error("Bridge_HygieneRoll post", ex); }
        }
    }

    /// <summary>Hygiene back over the threshold: the host's removal. The component's Destroy removes it on every copy.</summary>
    [HarmonyPatch] static class Bridge_HygieneOff
    {
        static MethodBase TargetMethod() { return P.Find(typeof(LowHygieneComponent), "DisableStatusEffect"); }
        static bool Prefix(LowHygieneComponent __instance, out bool __state)
        {
            __state = false;
            try
            {
                if (SimGate.ClientBlocks && GameBridge.HygieneDestroying == 0)
                {
                    __instance.SetComponentTickEnabled(false);   // what the original does first; the removal is the host's
                    return false;
                }
                __state = SimGate.HostReports && GameBridge.HygieneDestroying == 0;
                if (__state)
                {
                    var c = AccessTools.Field(typeof(LowHygieneComponent), "_character").GetValue(__instance) as Character;
                    var fx = AccessTools.Field(typeof(LowHygieneComponent), "_statusEffect").GetValue(__instance) as CharacterStatusEffectDefinition;
                    __state = c != null && fx != null && c.ModifiersComponent != null && c.ModifiersComponent.StatusEffects.ContainsKey(fx);
                }
            }
            catch (Exception ex) { Log.Error("Bridge_HygieneOff", ex); }
            return true;
        }
        static void Postfix(LowHygieneComponent __instance, bool __state)
        {
            try { if (__state) GameBridge.Instance.EmitHygiene(__instance, false); }
            catch (Exception ex) { Log.Error("Bridge_HygieneOff post", ex); }
        }
    }

    /// <summary>The component's Destroy (the character is going): its own removal runs on every copy and is not reported.</summary>
    [HarmonyPatch] static class Bridge_HygieneDestroy
    {
        static MethodBase TargetMethod() { return P.Find(typeof(LowHygieneComponent), "Destroy"); }
        static void Prefix() { GameBridge.HygieneDestroying++; }
        static Exception Finalizer(Exception __exception) { if (GameBridge.HygieneDestroying > 0) GameBridge.HygieneDestroying--; return __exception; }
    }
}
