using System;
using HarmonyLib;
using TPS.Game;

namespace TpmCoop
{
    /// <summary>Crime raids are host-only generation.
    ///
    /// <c>CrimeManager.StartActiveRaid(CrimeRaidDefinition, Nullable&lt;CrimeRaid.SaveData&gt;)</c> is where every raid starts
    /// [riprefs: OnUpdate's raid timer, StartRandomRaid (ArrayUtils.RandomItem), StartRaid, CustomLoad, TwitchEvent_CrimeEpidemic,
    /// RewardCrime_StartRaid]: it makes the CrimeRaid and raises CrimeEvent/RaidStarted. Each copy ran its own timer and random
    /// pick, so a client could be in a different raid, or in one when the host was not. <c>EndCurrentRaid</c> ends it.
    /// Now both are HostOnly: a client's own calls are skipped, the host's are replayed under its seed (crime.raid: raid
    /// definition ID, looked up in CrimeManager.Config.Levels[*].Raids; crime.raidend). The load path (poolSave set) runs as is
    /// on every copy and is not emitted. Criminals themselves are guests, which come from the host already. Not live-tested.</summary>
    public static class Raids
    {
        public static void Register()
        {
            HostOnly.On("crime.raid", (sub, r) =>
            {
                int id = r.I();
                var m = CrimeManager.Instance;
                var def = m == null ? null : Find(m, id);
                if (def == null) { CoopPlugin.Say("[coop] crime raid " + id + " not found here, skipped"); return; }
                m.StartActiveRaid(def, new Il2CppSystem.Nullable<CrimeRaid.SaveData>());
            });
            HostOnly.On("crime.raidend", (sub, r) => { var m = CrimeManager.Instance; if (m != null) m.EndCurrentRaid(); });
        }

        static CrimeRaidDefinition Find(CrimeManager m, int id)
        {
            try
            {
                var cfg = m.Config;
                if (cfg == null || cfg.Levels == null) return null;
                foreach (var lv in cfg.Levels)
                {
                    if (lv == null || lv.Raids == null) continue;
                    foreach (var rd in lv.Raids) if (rd != null && rd.ID == id) return rd;
                }
            }
            catch (Exception ex) { CoopPlugin.Error("crime raid lookup", ex); }
            return null;
        }
    }

    [HarmonyPatch(typeof(CrimeManager), nameof(CrimeManager.StartActiveRaid))]
    static class Raid_Start
    {
        static bool Prefix(Il2CppSystem.Nullable<CrimeRaid.SaveData> poolSave, out HostOnly.St __state)
        {
            bool loading = false;
            try { loading = poolSave != null && poolSave.HasValue; } catch (Exception) { }
            if (loading) { __state = default(HostOnly.St); return true; }   // restoring a save: every copy runs it as is
            return HostOnly.Pre(out __state);
        }
        static void Postfix(CrimeRaidDefinition raidDef, HostOnly.St __state)
        {
            if (raidDef == null) __state.Emit = false;
            HostOnly.Post(__state, "crime.raid", "", new Sys.W().I(raidDef == null ? 0 : raidDef.ID));
        }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }

    [HarmonyPatch(typeof(CrimeManager), nameof(CrimeManager.EndCurrentRaid))]
    static class Raid_End
    {
        static bool Prefix(out HostOnly.St __state) { return HostOnly.Pre(out __state); }
        static void Postfix(HostOnly.St __state) { HostOnly.Post(__state, "crime.raidend", ""); }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }
}
