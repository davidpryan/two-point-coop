using System;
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
    // Item outcomes (docs/BRIDGE.md, "Sim outcomes"): machine fire, explosion and wreckage are host decisions keyed by item NetId; the
    // wreckage item takes the host's NetId. Item condition (RoomItem.MaintenanceLevel: breakdown, repair, fire and earthquake damage)
    // is mirrored from the host every 10 s for the items that moved, and the whole set about every 60 s. Items RoomItemAlgorithms.SpawnItem makes (litter, vomit, props,
    // ectoplasm, debris, splats) stay local: the janitors and animations of each copy clean them, and they are not worth the bandwidth
    // or the NetIds. The digest counts only priced items whose definition never came out of SpawnItem (ItemRules.CountsInDigest,
    // SimSpawned.cs). [IL] only.

    internal static class SimItems
    {
        /// <summary>Items the condition mirror follows: everything but transient clutter, decided from the definition (ItemRules in
        /// src/Core/ItemCond.cs). Not HasBeenPurchased, which a save load sets on every item.</summary>
        public static bool Persistent(RoomItem it)
        {
            var def = it == null ? null : it.Definition;
            if (def == null) return false;
            return ItemRules.Persistent(def.MaintenanceDescription.ToString(), def.SpawnLimitCategory.NotNull());
        }

        /// <summary>Items the digest counts (world.items, world.hospital-items, the bot's items keys): not clutter, priced, and not a
        /// definition SpawnItem produces (SimSpawned.cs). Decided from the definition only, so the same on every copy and after a load.</summary>
        public static bool Counted(RoomItem it)
        {
            var def = it == null ? null : it.Definition;
            if (def == null) return false;
            if (SimSpawned.Has(def)) return false;
            // Sweep 11 (performance): the rest depends on the definition's saved fields only (RoomItemDefinition._maintenanceDescription,
            // _spawnLimitCategory, _cost: set by deserialisation, RoomItemDefinition.cs:115/303/370), so it is kept per definition instead of
            // an enum ToString per item twice a second. UGC definitions (cost from the workshop database) are asked every time.
            bool exact = def.GetType() == typeof(RoomItemDefinition), v;
            if (exact && DefCounted.TryGetValue(def, out v)) return v;
            v = ItemRules.CountsInDigest(def.MaintenanceDescription.ToString(), def.SpawnLimitCategory.NotNull(), def.GetCost(0), false);
            if (exact) DefCounted[def] = v;
            return v;
        }

        static readonly Dictionary<IRoomItemDefinition, bool> DefCounted = new Dictionary<IRoomItemDefinition, bool>();

        public static int CountPersistent(FloorPlan fp)
        {
            if (fp == null) return 0;
            int n = 0;
            foreach (RoomItem it in fp.Items) if (Counted(it)) n++;
            return n;
        }

        /// <summary>The condition mirror is writing an attribute: the callbacks it triggers (fire, explosion) are the host's decisions.</summary>
        public static bool Mirroring;
        public static bool Blocks { get { return Mirroring || SimGate.ClientBlocks; } }

        /// <summary>Wreckage capture: the item SpawnItem returned while a SwitchToWreckage is running (host and client).</summary>
        public static bool Capturing;
        public static RoomItem Captured;

        public static RoomItem ItemOf(RoomItemFlammableComponent c) { return Refl.Get(c, "_roomItem") as RoomItem; }
    }

    public sealed partial class GameBridge
    {
        readonly ItemCondBook _condBook = new ItemCondBook();
        float _nextCond;
        int _condTick;

        /// <summary>Host, every frame (SimTick): the condition of the items that moved since the last send. Every 6th send (about 60 s)
        /// carries the whole set, condition and every upgrade level above 0, so a client that drifted or missed one (an item it did not
        /// have yet, or one on a blueprint floor plan then) is corrected (sweep 28, S28-I1/I2).</summary>
        internal void SimItemsTick(float now)
        {
            if (now < _nextCond || Game.WorldState == null) return;
            _nextCond = now + 10f;
            try
            {
                bool full = ++_condTick % 6 == 0;
                var alive = new HashSet<int>();
                var changed = new List<KeyValuePair<int, int>>();
                var upgrades = new List<KeyValuePair<int, int>>();
                var seen = new HashSet<int>();   // every item id UpgradeChanged looked at (S23-G3)
                foreach (Room r in SyncedRooms(Game.WorldState, Game.Level))
                {
                    if (r.FloorPlan == null) continue;
                    foreach (RoomItem it in r.FloorPlan.Items)
                    {
                        UpgradeChanged(it, upgrades, seen, full);
                        var m = it.MaintenanceLevel;
                        if (m == null || !SimItems.Persistent(it)) continue;
                        int id = Ids.IdOf(it);
                        if (id == 0) continue;
                        alive.Add(id);
                        float v = m.Value();
                        if (_condBook.Changed(id, v) || full) changed.Add(new KeyValuePair<int, int>(id, ItemCondBook.Encode(v)));
                    }
                }
                _condBook.Keep(alive);
                if (_upgSent.Count > 0) { var drop = new List<int>(); foreach (int k in _upgSent.Keys) if (!seen.Contains(k)) drop.Add(k); foreach (int k in drop) _upgSent.Remove(k); }   // sold or deleted items (S23-G3)
                for (int i = 0; i < changed.Count || (i == 0 && upgrades.Count > 0); i += 200)
                {
                    var w = new W(); int n = Math.Min(200, changed.Count - i);
                    w.I(n);
                    for (int k = 0; k < n; k++) w.I(changed[i + k].Key).I(changed[i + k].Value);
                    if (i == 0) WriteUpgrades(w, upgrades);
                    SimGate.HostEmit(SimDomains.ItemCond, "c", w.ToArray());
                }
            }
            catch (Exception ex) { Log.Error("SimItemsTick", ex); }
        }

        // icond: count, then (item NetId, quantised condition)
        void ApplyItemCondDecision(byte[] payload)
        {
            var r = new R(payload);
            int n = r.I(), applied = 0;
            for (int i = 0; i < n; i++)
            {
                int id = r.I(); float host = ItemCondBook.Decode(r.I());
                RoomItem it = Find<RoomItem>(id);
                var m = it == null ? null : it.MaintenanceLevel;
                if (m == null || it.FloorPlan is BlueprintFloorPlan) continue;
                // only an item that can explode is held under 100 (the explode decision); any other follows the host's breakdown (S28-I3)
                bool capped = it.GetComponent<RoomItemFlammableComponent>() != null;
                float d = ItemCondBook.Delta(m.Value(), host, capped);
                if (d == 0f) continue;
                if (!capped && host >= 100f) d += 1f;   // clamped at 100 by AttributeFloat: lands exactly on the Equals(100) breakdown
                SimItems.Mirroring = true;
                try { m.Modify(d, 1f); applied++; }
                finally { SimItems.Mirroring = false; }
            }
            if (r.More) applied += ApplyUpgrades(r);
            if (applied > 0) Sim.Counters.Applied(SimDomains.ItemCond);
        }

        // ---- R5: item upgrade level (RoomItem.UpgradeLevel) ------------------------------------------------------------------
        // The upgrade request is ItemMaintenance (src/Mod/Bridge/Edit/SmallActions.cs), but the handyman's work completes on each copy
        // (RoomItemUpgradeComponent.UpgradeItem -> RoomItem.Upgrade, RoomItemUpgradeComponent.cs:51-62, RoomItem.cs:1518). Now the host's
        // level rides on "icond" as a trailing section (count, then item NetId, level; older peers stop reading before it). A client's own
        // upgrade progress stops just short of completion (Bridge_SimUpgradeHold); the host's level completes it through the game's own
        // steps: RoomItem.Upgrade (modifiers, visual, OnRoomItemUpgradeComplete: the scheduler drops the job, sub-goals count), the
        // upgrade effect, and the end of the upgrade component. The host sends an upgrade on the next frame (UpgradeNow), not 10 s later.

        readonly Dictionary<int, int> _upgSent = new Dictionary<int, int>();

        internal void UpgradeNow() { _nextCond = 0f; }

        void UpgradeChanged(RoomItem it, List<KeyValuePair<int, int>> upgrades, HashSet<int> seen, bool full)
        {
            int id = Ids.IdOf(it); if (id == 0) return;
            seen.Add(id);
            int lvl = it.UpgradeLevel, sent;
            bool known = _upgSent.TryGetValue(id, out sent);
            if (known ? sent == lvl && !(full && lvl > 0) : lvl == 0) return;
            _upgSent[id] = lvl;
            upgrades.Add(new KeyValuePair<int, int>(id, lvl));
        }

        static void WriteUpgrades(W w, List<KeyValuePair<int, int>> upgrades)
        {
            if (upgrades.Count == 0) return;
            w.I(upgrades.Count);
            foreach (var kv in upgrades) w.I(kv.Key).I(kv.Value);
        }

        readonly HashSet<long> _upgMissLogged = new HashSet<long>();

        int ApplyUpgrades(R r)
        {
            int n = r.I(), applied = 0;
            for (int i = 0; i < n; i++)
            {
                int id = r.I(), lvl = r.I();
                RoomItem it = Find<RoomItem>(id);
                if (it == null || it.FloorPlan is BlueprintFloorPlan)
                {
                    // the periodic full send (every ~60 s) tries again; logged once per item and level
                    if (_upgMissLogged.Add(id * 64L + lvl)) Log.Write("BRIDGE sim: upgrade of item net=" + id + " to level " + lvl + " skipped: item " + (it == null ? "unknown here" : "on a blueprint floor plan") + " (retried with the next full send)");
                    continue;
                }
                if (it.UpgradeLevel == lvl) continue;
                if (it.UpgradeLevel > lvl) { Log.Write("BRIDGE sim: item net=" + id + " is upgrade level " + it.UpgradeLevel + " here, " + lvl + " on the host"); continue; }
                var comp = it.GetComponent<RoomItemUpgradeComponent>();
                Staff staff = comp != null && comp.Job != null ? comp.Job.GetStaff() : null;
                for (int k = 0; k < 8 && it.UpgradeLevel < lvl; k++) it.Upgrade(staff);
                if (comp != null)
                {
                    try { Refl.Call(comp, "TriggerUpgradeEffect"); } catch (Exception ex) { Log.Error("upgrade effect", ex); }
                    comp.Destroy();
                }
                applied++;
                Log.Write("BRIDGE sim: item net=" + id + " upgraded to level " + it.UpgradeLevel + " (host)");
            }
            return applied;
        }

        RoomItemFlammableComponent FlammableOf(int id)
        {
            RoomItem it = Find<RoomItem>(id);
            return it == null ? null : it.GetComponent<RoomItemFlammableComponent>();
        }

        // ifire: item NetId, on
        void ApplyItemFireDecision(byte[] payload)
        {
            var r = new R(payload);
            int id = r.I(); bool on = r.B();
            var c = FlammableOf(id);
            if (c == null || c.IsOnFire == on) { Sim.Counters.Skipped(SimDomains.ItemFire); return; }
            Refl.Call(c, on ? "StartFire" : "StopFire");
            Sim.Counters.Applied(SimDomains.ItemFire);
            Log.Write("BRIDGE sim: item net=" + id + (on ? " on fire" : " fire out") + " (host)");
        }

        // iexpl: item NetId
        void ApplyItemExplodeDecision(byte[] payload)
        {
            int id = new R(payload).I();
            var c = FlammableOf(id);
            if (c == null) { Sim.Counters.Skipped(SimDomains.ItemExplode); return; }
            Refl.Call(c, "Explode");
            Sim.Counters.Applied(SimDomains.ItemExplode);
            Log.Write("BRIDGE sim: item net=" + id + " exploded (host)");
        }

        // iwreck: item NetId, wreckage item NetId (0 = none spawned)
        void ApplyItemWreckDecision(byte[] payload)
        {
            var r = new R(payload);
            int id = r.I(), wid = r.I();
            RoomItem it = Find<RoomItem>(id);
            var c = it == null ? null : it.GetComponent<RoomItemFlammableComponent>();
            if (c == null) { Sim.Counters.Skipped(SimDomains.ItemWreck); Log.Write("BRIDGE sim: wreckage for item net=" + id + ": item unknown here"); return; }
            SimItems.Capturing = true; SimItems.Captured = null;
            bool threw = false;
            try { Refl.Call(c, "SwitchToWreckage"); }
            catch (Exception ex) { threw = true; Log.Error("wreckage net=" + wid + " for item net=" + id, ex); }
            finally
            {
                // even when SwitchToWreckage threw part way, the old item's NetId goes and the wreckage (if it was spawned) takes the
                // host's, so the copies keep numbering the same items (S28-I4)
                SimItems.Capturing = false;
                var w = SimItems.Captured; SimItems.Captured = null;
                Ids.Remove(it);
                if (w != null && wid > 0) Ids.Bind(wid, w);
                else if (wid > 0) Log.Write("BRIDGE sim: wreckage net=" + wid + " was not spawned here");
            }
            Sim.Counters.Applied(SimDomains.ItemWreck);
            Log.Write("BRIDGE sim: item net=" + id + " became wreckage net=" + wid + " (host)" + (threw ? " after an error" : ""));
        }
    }

    /// <summary>Common shape of the four flammable-component chokepoints. Client: blocked (unless the host's decision is being applied);
    /// host: reported by the postfix.</summary>
    static class ItemFlow
    {
        public static bool Blocked(RoomItemFlammableComponent c, string domain, bool only = true)
        {
            if (!SimItems.Blocks || !only) return false;
            var it = SimItems.ItemOf(c);
            if (it == null || GameBridge.Instance.Ids.IdOf(it) == 0) return false;   // an item the host never numbered (local only): runs as vanilla
            SimGate.Blocked(domain, "item net=" + GameBridge.Instance.Ids.IdOf(it));
            return true;
        }

        public static int HostId(RoomItemFlammableComponent c)
        {
            if (!SimGate.HostReports) return 0;
            var it = SimItems.ItemOf(c);
            return it == null || it.FloorPlan is BlueprintFloorPlan ? 0 : GameBridge.Instance.Ids.IdOf(it);
        }
    }

    [HarmonyPatch] static class Bridge_SimItemStartFire
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomItemFlammableComponent), "StartFire"); }
        static bool Prefix(RoomItemFlammableComponent __instance, out bool __state)
        {
            __state = false;
            try { if (ItemFlow.Blocked(__instance, SimDomains.ItemFire)) return false; __state = __instance.IsOnFire; }
            catch (Exception ex) { Log.Error("Bridge_SimItemStartFire", ex); }
            return true;
        }
        static void Postfix(RoomItemFlammableComponent __instance, bool __state)
        {
            try
            {
                int id = ItemFlow.HostId(__instance);
                if (id != 0 && !__state && __instance.IsOnFire) SimGate.HostEmit(SimDomains.ItemFire, "i", new W().I(id).B(true).ToArray());
            }
            catch (Exception ex) { Log.Error("Bridge_SimItemStartFire post", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_SimItemStopFire
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomItemFlammableComponent), "StopFire"); }
        static bool Prefix(RoomItemFlammableComponent __instance, out bool __state)
        {
            // StopFire also runs once per item when its maintenance callbacks are bound (checkCallback): only a fire that is on matters
            __state = false;
            try { __state = __instance.IsOnFire; if (__state && ItemFlow.Blocked(__instance, SimDomains.ItemFire)) return false; }
            catch (Exception ex) { Log.Error("Bridge_SimItemStopFire", ex); }
            return true;
        }
        static void Postfix(RoomItemFlammableComponent __instance, bool __state)
        {
            try
            {
                int id = ItemFlow.HostId(__instance);
                if (id != 0 && __state && !__instance.IsOnFire) SimGate.HostEmit(SimDomains.ItemFire, "i", new W().I(id).B(false).ToArray());
            }
            catch (Exception ex) { Log.Error("Bridge_SimItemStopFire post", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_SimItemExplode
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomItemFlammableComponent), "Explode"); }
        static bool Prefix(RoomItemFlammableComponent __instance)
        {
            try { if (ItemFlow.Blocked(__instance, SimDomains.ItemExplode)) return false; }
            catch (Exception ex) { Log.Error("Bridge_SimItemExplode", ex); }
            return true;
        }
        static void Postfix(RoomItemFlammableComponent __instance)
        {
            try
            {
                int id = ItemFlow.HostId(__instance);
                if (id != 0) SimGate.HostEmit(SimDomains.ItemExplode, "i", new W().I(id).ToArray());
            }
            catch (Exception ex) { Log.Error("Bridge_SimItemExplode post", ex); }
        }
    }

    /// <summary>The explosion's timer ends: the machine is replaced by its wreckage item. Host: reports the old item and the wreckage's
    /// new NetId (what SpawnItem returned). Client: blocked; the decision runs the same method and binds the host's NetId.</summary>
    [HarmonyPatch] static class Bridge_SimItemWreck
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomItemFlammableComponent), "SwitchToWreckage"); }
        struct St { public int Id; public bool Host; }
        static bool Prefix(RoomItemFlammableComponent __instance, out St __state)
        {
            __state = new St();
            try
            {
                if (ItemFlow.Blocked(__instance, SimDomains.ItemWreck)) return false;
                __state.Id = ItemFlow.HostId(__instance);
                if (__state.Id != 0) { __state.Host = true; SimItems.Capturing = true; SimItems.Captured = null; }
            }
            catch (Exception ex) { Log.Error("Bridge_SimItemWreck", ex); }
            return true;
        }
        // SwitchToWreckage threw (S20-S1 showed this path can): the Postfix never ran, and Capturing stayed on for the whole process,
        // so SimSpawned.Learn was skipped from then on (sweep 21, S21-L3). A void finalizer does not swallow the exception.
        static void Finalizer() { SimItems.Capturing = false; }
        static void Postfix(RoomItemFlammableComponent __instance, St __state)
        {
            try
            {
                if (!__state.Host) return;
                SimItems.Capturing = false;
                var w = SimItems.Captured; SimItems.Captured = null;
                var b = GameBridge.Instance;
                int wid = w == null ? 0 : b.Nid(w);
                var old = SimItems.ItemOf(__instance);
                SimGate.HostEmit(SimDomains.ItemWreck, "i", new W().I(__state.Id).I(wid).ToArray());
                if (old != null) b.Ids.Remove(old);
            }
            catch (Exception ex) { Log.Error("Bridge_SimItemWreck post", ex); }
        }
    }

    /// <summary>Remembers what SpawnItem returned while a SwitchToWreckage runs (the wreckage item).</summary>
    [HarmonyPatch] static class Bridge_SimSpawnItemCapture
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomItemAlgorithms), "SpawnItem"); }
        static void Postfix(RoomItem __result) { if (SimItems.Capturing && __result != null) SimItems.Captured = __result; }
    }
    /// <summary>R5. Client: the handyman's upgrade work stops just short of completion (the host's level in "icond" completes it).
    /// Host: an upgrade is sent with the next frame's item mirror.</summary>
    [HarmonyPatch] static class Bridge_SimUpgradeHold
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomItemUpgradeComponent), "UpgradeItem"); }
        static bool Prefix(RoomItemUpgradeComponent __instance, RoomItem item, Staff staff)
        {
            try
            {
                var b = GameBridge.Instance;
                if (b == null || b.Role != CoopRole.Client || !b.InLevel || item == null || staff == null || b.Ids.IdOf(item) == 0) return true;
                // the step this frame would add (RoomItemUpgradeComponent.cs:53-55): when it would complete, hold instead
                var next = item.Definition.GetNextUpgrade(item.UpgradeLevel);
                float points = next != null ? next.Points : 1f;
                float step = points > 0f ? staff.GetUpgradeItemMultiplier(item.OwningRoom) / points * UnityEngine.Time.deltaTime : 1f;
                if (__instance.Progress + step < 1f) return true;
                if (__instance.Progress < 0.999f) __instance.Progress = 0.999f;
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimUpgradeHold", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_SimUpgradeSend
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomItem), "Upgrade"); }
        static void Postfix() { try { if (SimGate.HostReports) GameBridge.Instance.UpgradeNow(); } catch (Exception ex) { Log.Error("Bridge_SimUpgradeSend", ex); } }
    }
}
