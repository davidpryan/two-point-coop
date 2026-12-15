using System;
using System.Collections.Generic;
using HarmonyLib;
using TPS.Core.Entities;
using TPS.Game;

namespace TpmCoop
{
    /// <summary>Before the game checks on level exit that every level object was unregistered
    /// (ManagedEntityDirectory.VerifyOnLevelExit), drops this client's own leftover guests from the directory.
    ///
    /// Live 2026-12-14 (round 15): B rejoined and reloaded the host's museum; during the unload the game logged
    /// "ManagedEntityDirectory._lookupLevel isn't empty. 27 remain, including Guest_1099511630643" (and the same for
    /// _lookupEntityLevel), and 0.3 s later the process quit (0xFFFF7001). The ids are in the client range (GameIds.ClientLocalBase):
    /// guests the client's own systems made whose spawn GuestSpawn.RefuseSpawn refused (the host owns guests). Never spawned, they
    /// are not in CharacterManager's lists, so the unload never destroys them. Removing them from the two lookups is data only (no
    /// native destroy of half-torn-down ECS state). Solo games never use the client id range, so this does nothing there.</summary>
    [HarmonyPatch(typeof(ManagedEntityDirectory), nameof(ManagedEntityDirectory.VerifyOnLevelExit))]
    static class Ids_LevelExitClean
    {
        static void Prefix()
        {
            try
            {
                var dir = ManagedEntityDirectory._lookupLevel;
                if (dir == null) return;
                var keys = new List<long>();
                var ptrs = new HashSet<IntPtr>();
                foreach (var kv in dir)
                {
                    if (kv.Key < GameIds.ClientLocalBase) continue;
                    var e = kv.Value;
                    if (e == null || e.TryCast<GuestInstance>() == null) continue;
                    keys.Add(kv.Key); ptrs.Add(e.Pointer);
                }
                if (keys.Count == 0) return;
                foreach (var k in keys) dir.Remove(k);
                int ents = 0;
                var byEnt = ManagedEntityDirectory._lookupEntityLevel;
                if (byEnt != null)
                {
                    var ek = new List<Unity.Entities.Entity>();
                    foreach (var kv in byEnt) if (kv.Value != null && ptrs.Contains(kv.Value.Pointer)) ek.Add(kv.Key);
                    foreach (var k in ek) byEnt.Remove(k);
                    ents = ek.Count;
                }
                CoopPlugin.Say("[coop] level exit: dropped " + keys.Count + " leftover client guest(s) from the id directory (" + ents + " entity link(s))");
            }
            catch (Exception ex) { CoopPlugin.Error("level exit clean", ex); }
        }
    }
}
