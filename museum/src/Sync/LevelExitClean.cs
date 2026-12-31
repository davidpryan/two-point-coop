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
            try { BuildNet.NewLevel("level exit"); } catch (Exception ex) { CoopPlugin.Error("level exit: deferred work", ex); }   // Batch 26b
            try
            {
                var dir = ManagedEntityDirectory._lookupLevel;
                if (dir == null) return;
                var keys = new List<long>();
                var ptrs = new HashSet<IntPtr>();
                // Live 2026-12-15 (L2, museum-all): a host-range guest (Guest_1615, a replayed host guest) was left too and the
                // client died the same way, so on a co-op client every guest still registered here is a leftover.
                bool client = Runner.IsClient;
                int hostRange = 0; string firstHost = null;
                foreach (var kv in dir)
                {
                    if (kv.Key < GameIds.ClientLocalBase && !client) continue;
                    var e = kv.Value;
                    if (e == null || e.TryCast<GuestInstance>() == null) continue;
                    keys.Add(kv.Key); ptrs.Add(e.Pointer);
                    if (kv.Key < GameIds.ClientLocalBase) { hostRange++; if (firstHost == null) firstHost = kv.Key.ToString(); }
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
                CoopPlugin.Say("[coop] level exit: dropped " + keys.Count + " leftover guest(s) from the id directory (" + hostRange + " in the host's range"
                    + (firstHost != null ? ", e.g. " + firstHost : "") + "; " + ents + " entity link(s))");
            }
            catch (Exception ex) { CoopPlugin.Error("level exit clean", ex); }
        }
    }

    /// <summary>Diagnostics (round 19f): where the client's client-range guests come from. Logs the first 15 with the managed stack
    /// (our replays and fallbacks show up by name; a bare stack means native game code made it) and the replay/factory flags.</summary>
    [HarmonyPatch(typeof(ManagedEntityDirectory), nameof(ManagedEntityDirectory.AddReference))]
    static class Ids_ClientGuestOrigin
    {
        static int _n;
        static void Postfix(ManagedEntity reference)
        {
            if (_n >= 15 || reference == null) return;
            try
            {
                long id = reference.ID;
                if (id < GameIds.ClientLocalBase) return;
                if (reference.TryCast<GuestInstance>() == null) return;
                _n++;
                var st = new System.Diagnostics.StackTrace(1, false).ToString().Replace("\r", "").Split('\n');
                var keep = new List<string>();
                foreach (var f in st) { var t = f.Trim(); if (t.Length == 0) continue; keep.Add(t.Replace("at ", "")); if (keep.Count >= 10) break; }
                CoopPlugin.Say("[coop] ids: client guest " + id + " registered (applying " + MuseumBridge.Applying + ", factory " + GuestSync.Factory
                    + ", block " + GuestSync.BlockClientSpawns + "): " + string.Join(" < ", keep.ToArray()));
            }
            catch (Exception) { }
        }
    }
}
