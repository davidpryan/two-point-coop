using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Mod.Probes;
using CoopRole = TwoPointCoop.Core.Coop.Role;
using TwoPointCoop.Core;

namespace TwoPointCoop.Mod.Bridge
{
    // Items the sim makes on each copy (docs/BRIDGE.md, "Transient items"). Every RoomItemAlgorithms.SpawnItem caller but machine
    // wreckage is local sim: CharacterAnimationEvents SpawnRoomItem/SpawnRandomItem (vomit, litter and the props characters use and drop
    // in animations, destroyed again by the animation's DestroyInteractionObject), GhostComponent ectoplasm, JobGhost capture items,
    // ChallengeEarthquake debris, ChallengeRacoonAttack litter, MonoBeastManager splats, RoomItemFlammableComponent explosion debris.
    // They appear and vanish at different times on each copy, so the digest must not count them. Most have no build price (the main
    // rule); this set is the fallback for any priced one: each copy remembers every definition SpawnItem was asked for, and the host
    // sends its set ("ispawn") whenever it grows and after every snapshot, so a client that loaded such items from the host's save
    // excludes them as the host does. Wreckage (a host decision, the same on every copy) is not learned. On a client only the host's
    // set counts (Has), never this copy's own learning. [IL] only.

    internal static class SimSpawned
    {
        public const string Domain = "ispawn";
        static readonly SpawnedDefs Book = new SpawnedDefs();
        static readonly HashSet<IRoomItemDefinition> Known = new HashSet<IRoomItemDefinition>();
        /// <summary>Host: the set changed or a snapshot was made; the host tick sends it.</summary>
        internal static bool Dirty;

        // Client: the host's set only, kept apart from what this copy learned itself (review of PR #54). A client used to count with
        // its own learned definitions plus the host's, so a definition only its sim had spawned (or one learned in an earlier solo
        // game) dropped placed items of that type the host still counted. Only the host's set decides on a client; its own learning
        // is still logged and used again once this copy hosts or plays alone.
        static readonly SpawnedDefs HostBook = new SpawnedDefs();
        static readonly HashSet<IRoomItemDefinition> HostKnown = new HashSet<IRoomItemDefinition>();

        public static bool Has(IRoomItemDefinition def)
        {
            if (def == null) return false;
            var b = GameBridge.Instance;
            return b != null && b.Role == CoopRole.Client ? HostKnown.Contains(def) : Known.Contains(def);
        }

        /// <summary>SpawnItem is about to make an item of this definition (every copy, every caller but wreckage).</summary>
        internal static void Learn(RoomItemDefinition def)
        {
            if (def == null || !Known.Add(def)) return;
            string name = Defs.Name(def);
            Book.Add(name);
            Dirty = true;
            int cost = 0; try { cost = def.GetCost(0); } catch (Exception) { }
            Log.Write("BRIDGE digest: item definition " + (name.Length > 0 ? name : "(no key)") + " comes from the sim (SpawnItem, " + def.MaintenanceDescription
                + ", cost " + cost + "); not counted" + (cost > 0 ? " (priced: excluded by the learned set)" : ""));
        }

        /// <summary>A client's session ended: the next host sends its own set.</summary>
        internal static void ForgetHost() { HostBook.Clear(); HostKnown.Clear(); }

        /// <summary>Client: the host's set (Has uses only this on a client).</summary>
        internal static int Merge(string packed)
        {
            int n = 0;
            foreach (string name in HostBook.Merge(packed))
            {
                var def = Defs.Find<RoomItemDefinition>(name);
                if (def != null && HostKnown.Add(def)) n++;
            }
            if (n > 0) Log.Write("BRIDGE digest: " + n + " sim item definition(s) from the host not counted (" + HostBook.Count + " from the host)");
            return n;
        }

        internal static string Pack() { return Book.Pack(); }
        internal static int Count { get { return Book.Count; } }
    }

    public sealed partial class GameBridge
    {
        /// <summary>Host, every frame: send the learned set when it grew or a snapshot was made.</summary>
        internal void SimSpawnedTick()
        {
            if (!SimSpawned.Dirty || !SimGate.HostReports) return;
            SimSpawned.Dirty = false;
            if (SimSpawned.Count > 0) SimGate.HostEmit(SimSpawned.Domain, "s", new W().S(SimSpawned.Pack()).ToArray());
        }

        // ispawn: the host's definition keys, one per line
        void ApplySpawnedDecision(byte[] payload)
        {
            SimSpawned.Merge(new R(payload).S());
            Sim.Counters.Applied(SimSpawned.Domain);
        }
    }

    /// <summary>RoomItemAlgorithms.SpawnItem (every copy): remember the definition, unless it is a machine's wreckage.</summary>
    [HarmonyPatch] static class Bridge_SimSpawnItemLearn
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomItemAlgorithms), "SpawnItem"); }
        static void Prefix(RoomItemDefinition definition)
        {
            try { if (!SimItems.Capturing && !SimWreck.Running) SimSpawned.Learn(definition); }
            catch (Exception ex) { Log.Error("Bridge_SimSpawnItemLearn", ex); }
        }
    }
}

namespace TwoPointCoop.Mod.Bridge
{
    /// <summary>RoomItemFlammableComponent.SwitchToWreckage is running (any copy, numbered or not): its SpawnItem is the wreckage.</summary>
    internal static class SimWreck { internal static int Depth; internal static bool Running { get { return Depth > 0; } } }

    [HarmonyPatch] static class Bridge_SimWreckDepth
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomItemFlammableComponent), "SwitchToWreckage"); }
        static void Prefix() { SimWreck.Depth++; }
        static void Finalizer() { if (SimWreck.Depth > 0) SimWreck.Depth--; }
    }
}
