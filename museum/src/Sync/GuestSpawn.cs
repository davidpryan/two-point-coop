extern alias unitycore;
using System;
using HarmonyLib;
using TPS.Core.Entities;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using V3 = unitycore::UnityEngine.Vector3;
using Q = unitycore::UnityEngine.Quaternion;

namespace TpmCoop
{
    /// <summary>
    /// Who may create guests (option A): the host. [IL: GuestsManager methods, build 12.1.249096]
    ///
    /// * <c>GuestsManager.SpawnGuest()</c> (no arguments; the arrival timer in OnUpdate [guess]) is skipped on a client.
    /// * <c>GuestsManager.TryCreateGroup(def, scheduleArrival, ignoreSpawnLimit, out group)</c> is the managed point where a guest
    ///   group (a ManagedEntity) and [guess] its GuestInstances are made. Host: it runs natively and is reported on the decision
    ///   stream as "guest.group" (seeded like HostOnly, plus the id counter before the call). Client: its own calls are skipped
    ///   (false, null group); the decision replays the call with the host's UnityEngine.Random state and inside GameIds.Pin, so the
    ///   group and its guests get the host's ids and the client's own puppet logic (Guests.cs) finds them by id. When the call is
    ///   nested in another host-only generator (VIP, inspection, objective) only the outer call is reported (HostOnly depth).
    /// * <c>GuestsManager.SpawnGuest(GuestInstance, Vector3, Quaternion, bool)</c> and <c>SpawnGuestAdvanced</c> put an existing
    ///   guest into the world. On a client they are refused for a guest with a client-range id (GameIds.ClientLocalBase and up):
    ///   such a guest came from a local path the host never saw (an item interaction or objective that spawns guests, a group
    ///   created at arrival time). It stays unspawned and Guests.cs removes it as a stray; the host's own copy reaches the client
    ///   by id or as a fallback. Host-range guests (the join save, replayed groups) spawn normally, also at their arrival later.
    /// </summary>
    public static class GuestSpawn
    {
        public const string Domain = "guest.group";

        public struct GroupSt { public HostOnly.St H; public long Nid; }

        public static void Register()
        {
            DecisionHub.On(Domain, (subject, occ, payload) => HostOnly.Replay(payload, r =>
            {
                if (!GuestSync.Cfg.Sync) return;   // this client keeps its own guests (guest_sync=0)
                long defId = r.L(); bool schedule = r.B(); bool ignoreLimit = r.B(); long nid = r.L();
                var gm = GuestsManager.Instance;
                var def = Sys.Def<GuestGroupDefinition>(defId);
                if (gm == null || def == null) { CoopPlugin.Say("[coop] guests: group " + defId + " not found here"); return; }
                // HostOnly.Replay already pins the id counter to the host's (its seed record carries it; nid here is the same value)
                if (!GameIds.Pinned)
                {
                    // the pin was refused: the host's id is already taken here, i.e. this copy already has that group (the join save
                    // or an earlier replay). Making it again would give a duplicate with client-range ids that never spawns and that
                    // the level teardown cannot destroy (round 19g: the client died leaving the museum).
                    CoopPlugin.Say("[coop] guests: replayed group " + defId + " skipped: host id " + nid + " already exists here");
                    return;
                }
                GuestGroup group;
                bool ok = gm.TryCreateGroup(def, schedule, ignoreLimit, out group);
                if (!ok) CoopPlugin.Say("[coop] guests: replayed group " + defId + " was refused here (the host's guests come as fallbacks)");
            }));
        }

        /// <summary>A client must not put this guest into the world (see the class summary).</summary>
        public static bool RefuseSpawn(GuestInstance g)
        {
            if (GuestSync.Factory > 0 || !GuestSync.BlockClientSpawns || !GameIds.InClientRange || !GuestSync.Cfg.Refuse) return false;
            if (MuseumBridge.Applying) return false;
            long id = GameIds.Id(g);
            if (id < GameIds.ClientLocalBase) return false;
            if (_refused++ < 10) CoopPlugin.Say("[coop] guests: local guest " + id + " not spawned (the host owns guests)");
            return true;
        }
        static int _refused;
    }

    [HarmonyPatch(typeof(GuestsManager), nameof(GuestsManager.SpawnGuest), new Type[0])]
    static class Guests_SpawnTimer
    {
        static bool Prefix() { return !GuestSync.BlockClientSpawns; }
    }

    [HarmonyPatch(typeof(GuestsManager), nameof(GuestsManager.TryCreateGroup))]
    static class Guests_TryCreateGroup
    {
        static bool Prefix(ref GuestGroup group, ref bool __result, out GuestSpawn.GroupSt __state)
        {
            __state = default(GuestSpawn.GroupSt);
            if (GuestSync.BlockClientSpawns) { group = null; __result = false; return false; }
            if (!GuestSync.Cfg.Sync || Runner.IsClient) return true;   // client: only replays get here; host: sync off
            HostOnly.Pre(out __state.H);   // host: always true
            __state.Nid = GameIds.Next;
            return true;
        }

        static void Postfix(GuestSpawn.GroupSt __state, GuestGroupDefinition groupDefinition, bool scheduleArrival, bool ignoreSpawnLimit, bool __result)
        {
            if (!__state.H.Counted) return;
            if (!__result) __state.H.Emit = false;
            long def = Sys.DefId(groupDefinition);
            HostOnly.Post(__state.H, GuestSpawn.Domain, Sys.S(def), new Sys.W().L(def).B(scheduleArrival).B(ignoreSpawnLimit).L(__state.Nid));
        }

        static void Finalizer(GuestSpawn.GroupSt __state) { HostOnly.End(__state.H); }
    }

    [HarmonyPatch(typeof(GuestsManager), nameof(GuestsManager.SpawnGuest), new[] { typeof(GuestInstance), typeof(V3), typeof(Q), typeof(bool) })]
    static class Guests_SpawnInstance
    {
        static bool Prefix(GuestInstance guest) { return !GuestSpawn.RefuseSpawn(guest); }
    }

    [HarmonyPatch(typeof(GuestsManager), nameof(GuestsManager.SpawnGuestAdvanced))]
    static class Guests_SpawnAdvanced
    {
        static bool Prefix(GuestInstance guestInstance) { return !GuestSpawn.RefuseSpawn(guestInstance); }
    }
}
