using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Probes;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    // Small player actions that had no chokepoint: item repair/upgrade buttons, "who can use this room", staff resignation,
    // renames, the robo-janitor kit. Plus the targeted menu closing after a replay. docs/BRIDGE.md, REVIEW-bridge.md.

    public sealed partial class GameBridge
    {
        // ---- menus: close only what shows a changed object ----------------------------------------------------------------

        /// <summary>The game objects an action is about (room and its items, item, staff, ...), resolved before it runs: a sold item or
        /// deleted room is gone from the id table afterwards.</summary>
        List<object> MenuTargets(PlayerAction a)
        {
            var l = new List<object>();
            try
            {
                switch (a.Kind)
                {
                    case ActionKind.DeleteRoom: case ActionKind.EditRoom: case ActionKind.BuildRoom: case ActionKind.SellItem: case ActionKind.MoveItem: case ActionKind.FireStaff:
                    case ActionKind.SellPlot: case ActionKind.StaffResign: case ActionKind.RoboJanitor: break;
                    default: return l;
                }
                Entity e;
                foreach (string k in new[] { "room", "item", "staff" })
                {
                    int id = Inv.I(a.Get(k));
                    if (id > 0 && Ids.TryGet(id, out e) && e != null)
                    {
                        l.Add(e);
                        var room = e as Room;
                        if (room != null && room.FloorPlan != null) l.AddRange(room.FloorPlan.Items.Cast<object>());
                    }
                }
                if (a.Kind == ActionKind.EditRoom || a.Kind == ActionKind.BuildRoom)
                    foreach (int sid in SellIdsOf(a.Args)) if (Ids.TryGet(sid, out e) && e != null) l.Add(e);   // S25-E3: items the edit's accept sells
                if (a.Kind == ActionKind.SellPlot)
                {
                    int idx = Inv.I(a.Get("plot"), -1); var plots = Game.WorldState.HospitalPlots;
                    if (idx >= 0 && idx < plots.Count) l.Add(plots[idx]);
                }
            }
            catch (Exception ex) { Log.Error("MenuTargets", ex); }
            return l;
        }

        /// <summary>ZooTogether lesson: after a replay, selection menus may point at objects we just changed. Close the menus bound to
        /// those objects only (they used to be all closed whenever any player's action arrived).</summary>
        void ClearUiState(PlayerAction a, List<object> affected)
        {
            if (affected == null || affected.Count == 0) return;
            try
            {
                foreach (SelectMenuBase m in UnityEngine.Object.FindObjectsOfType<SelectMenuBase>())
                    if (MenuShows(m, affected)) m.CloseMenu();
                if (a.Kind == ActionKind.FireStaff || a.Kind == ActionKind.StaffResign) Game.Level.CameraLogic.TrackObject(null);
            }
            catch (Exception ex) { Log.Error("ClearUiState", ex); }
        }

        static bool MenuShows(object menu, List<object> affected)
        {
            for (Type t = menu.GetType(); t != null && t != typeof(UnityEngine.MonoBehaviour); t = t.BaseType)
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.FieldType.IsPrimitive || f.FieldType == typeof(string) || !(typeof(Entity).IsAssignableFrom(f.FieldType) || f.FieldType == typeof(HospitalPlot) || f.FieldType == typeof(object))) continue;
                    object v; try { v = f.GetValue(menu); } catch (Exception) { continue; }
                    if (v == null) continue;
                    foreach (object o in affected) if (ReferenceEquals(o, v)) return true;
                }
            return false;
        }

        // ---- item repair / upgrade ---------------------------------------------------------------------------------------------

        bool ApplyItemMaintenance(PlayerAction a, out string refuse)
        {
            refuse = null;
            RoomItem item = Find<RoomItem>(a.Get("item"));
            if (item == null || item.HasBeenDestroyed()) { refuse = "unknown item " + a.Get("item"); return false; }
            var be = Game.Level.BuildEvents;
            // state checks (a request can arrive stale): the host refuses, a client replay skips what no longer applies
            string op0 = a.Get("op"); var maint = item.GetComponent<RoomItemMaintenanceComponent>();
            string stale = null;
            if (item.FloorPlan is BlueprintFloorPlan) stale = "item is in a blueprint";
            // The maintenance component is added lazily (StaffWorkScheduler.CreateMaintenanceJob, also by the repair request itself), so
            // a machine nobody has serviced yet has none: what the game's repair button checks is MaintenanceLevel (SelectMenuRoomItem).
            else if (op0 == "repair" && (item.MaintenanceLevel == null || item.IgnoredByJanitors())) stale = "item cannot be repaired";
            else if (op0 == "cancelRepair" && (maint == null || maint.Job == null || !maint.Job.HighPriority)) stale = "no priority repair to cancel";
            else if (op0 == "cancelUpgrade" && item.GetComponent<RoomItemUpgradeComponent>() == null) stale = "no upgrade to cancel";
            if (stale != null) { if (Role == Core.Coop.Role.Host) { refuse = stale; return false; } return true; }
            switch (op0)
            {
                case "repair": be.OnRoomItemRequestRepair.InvokeSafe(item); break;
                case "cancelRepair": be.OnRoomItemCancelRepair.InvokeSafe(item); break;
                case "upgrade":
                    if (Role != Core.Coop.Role.Client)
                    {
                        var up = item.Definition.GetNextUpgrade(item.UpgradeLevel);
                        if (up == null) { refuse = "no upgrade available"; return false; }
                        if (item.GetComponent<RoomItemUpgradeComponent>() != null) { refuse = "already upgrading"; return false; }
                        if (!Game.Level.Metagame.HasUnlocked(up)) { refuse = "upgrade not unlocked"; return false; }
                        if (!Game.FinanceManager.CanAfford(up.Cost)) { refuse = "cannot afford the upgrade"; return false; }
                    }
                    be.OnRoomItemRequestUpgrade.InvokeSafe(item); break;
                case "cancelUpgrade": be.OnRoomItemCancelUpgrade.InvokeSafe(item); break;
                default: refuse = "unknown item operation " + a.Get("op"); return false;
            }
            return true;
        }

        // ---- who can use a room (staff / patient / sex groups, the toggles on the room menu) -------------------------------------

        bool ApplyWhoCanUse(PlayerAction a, out string refuse)
        {
            refuse = null;
            Room room = Find<Room>(a.Get("room"));
            if (room == null || room.WhoCanUse == null) { refuse = "unknown room " + a.Get("room"); return false; }
            int g = Inv.I(a.Get("group")), m = Inv.I(a.Get("member"));
            var def = room.WhoCanUse.Definition;
            if (def == null || g < 0 || g >= def.Length || m < 0 || m >= def[g].Members.Length) { refuse = "bad group/member"; return false; }
            if (room.WhoCanUse.IsMember(g, m) != (a.Get("value") == "1")) room.WhoCanUse.ToggleMember(g, m);
            return true;
        }

        // ---- staff resignation (the "quit" half of the staff count) ----------------------------------------------------------------

        bool ApplyStaffResign(PlayerAction a, out string refuse)
        {
            refuse = null;
            Staff s = Find<Staff>(a.Get("staff"));
            if (s == null) { refuse = "unknown staff " + a.Get("staff"); return false; }
            if (s.CurrentMode == Staff.Mode.Resigned || s.CurrentMode == Staff.Mode.Fired) return true;
            s.Resign();
            return true;
        }

        // ---- guest trainers --------------------------------------------------------------------------------------------------------

        /// <summary>The guest trainer a TrainStaff names by definition ("guest"): taken from THIS copy's GuestTrainers pool for the course. On the
        /// host that pool decides what is available (assigned/arriving/spawned guests are excluded by the game's own rules); a client takes the
        /// same definition from its own pool, so the same guest is booked on every copy. The trainer's look and name are per copy (the game builds
        /// the pool from a random JobApplicant); who it is, and that it is booked, is the host's. On the host the result also gets a NetId.</summary>
        Staff ResolveGuestTrainer(PlayerAction a, QualificationDefinition course)
        {
            if (course == null || Game.Level == null) return null;
            string def = a.Get("guest");
            foreach (GuestTrainer g in Game.Level.GuestTrainers.GetTrainers(course))
                if (Defs.Name(g.Definition) == def)
                {
                    if (Role == Core.Coop.Role.Host)
                    {
                        a.Args["trainer"] = Inv.S(Ids.Assign(g));
                        CharacterName hn = g.CharacterName;   // the name the host's pool rolled: every copy shows the same guest
                        a.Args["gfirst"] = hn.FirstName.Term ?? ""; a.Args["glast"] = hn.LastName.Term ?? "";
                    }
                    else
                    {
                        int id = Inv.I(a.Get("trainer")); if (id > 0) Ids.Bind(id, g);
                        if (a.Get("gfirst").Length > 0)
                        {
                            try { Refl.Set(g, "_name", new CharacterName { FirstName = new LocalisedString(a.Get("gfirst")), LastName = new LocalisedString(a.Get("glast")) }); }
                            catch (Exception ex) { Log.Error("guest trainer name", ex); }
                        }
                    }
                    return g;
                }
            Log.Write("BRIDGE guest trainer " + def + " is not in this copy's pool for " + Defs.Name(course));
            return null;
        }

        // ---- renames --------------------------------------------------------------------------------------------------------------

        bool ApplyRename(PlayerAction a, out string refuse)
        {
            refuse = null;
            string name = a.Get("name");
            if (a.Get("what") == "room")
            {
                Room r = Find<Room>(a.Get("id"));
                if (r == null) { refuse = "unknown room " + a.Get("id"); return false; }
                r.SetUserSpecifiedName(name); return true;
            }
            Character c = Find<Character>(a.Get("id"));
            if (c == null)
            {
                // O64 (R60-5): a patient this copy released after parking and the host's frames have not brought back yet keeps the
                // name it comes back with (Sim.Returning, ForceIdentity): take the new name there instead of losing it.
                ReturningPatient back;
                if (Role == Core.Coop.Role.Client && Sim.Returning.TryGetValue(Inv.I(a.Get("id")), out back) && back != null)
                { back.User = name ?? ""; Log.Write("BRIDGE rename replay: patient " + a.Get("id") + " is on its way back from the host's frames; the name goes with it"); return true; }
                // a client replays what the host already did: the character (a fired staff member still walking out there) already
                // left this copy, and a name on nobody is no divergence (PC run 368: a resync). S58-1.
                if (Role == Core.Coop.Role.Client && CoopText.GoneCharacterReplayIsHarmless(a.Kind, a.Args)) { Log.Write("BRIDGE rename replay: character " + a.Get("id") + " already gone here"); return true; }
                refuse = "unknown character " + a.Get("id"); return false;
            }
            c.SetUserSpecifiedName(name);
            return true;
        }

        // ---- robo-janitor kit --------------------------------------------------------------------------------------------------------

        bool ApplyRoboJanitor(PlayerAction a, out string refuse)
        {
            refuse = null;
            RoomItem item = Find<RoomItem>(a.Get("item"));
            var comp = item == null ? null : item.GetComponent<RoomItemRoboKitComponent>();
            var def = Defs.Find<RoboJanitorDefinition>(a.Get("def"));
            if (comp == null || def == null) { refuse = "unknown robo-janitor kit or definition"; return false; }
            string op = a.Get("op");
            if (op == "select")
            {
                // request (client) or no-op (host replay): the host's own Tick spawns it and raises the "spawn" result
                if (Role != Core.Coop.Role.Client)
                {
                    if (!comp.SpawnAllowed(def)) { refuse = "cannot spawn that robo-janitor (limit or money)"; return false; }
                    Refl.Set(comp, "_selectedJanitor", def);
                    comp.SelectJanitor(def);
                }
                return true;
            }
            // op == spawn, the host's result: spawn the same staff here and bind its id
            if (Role == Core.Coop.Role.Client)
            {
                var cm = Game.Level.CharacterManager;
                var before = new HashSet<Staff>(cm.StaffMembers);
                Refl.Set(comp, "_selectedJanitor", def);
                Refl.Call(comp, "SpawnJanitor");
                Staff made = cm.StaffMembers.FirstOrDefault(s => !before.Contains(s));
                int id = Inv.I(a.Get("staff"));
                if (made != null && id > 0) Ids.Bind(id, made);
                Ids.Remove(item);
            }
            return true;
        }
    }

    [HarmonyPatch] static class Bridge_ItemRepairButton
    {
        static MethodBase TargetMethod() { return P.Find(typeof(SelectMenuRoomItem), "RepairButton"); }
        static bool Prefix(object __instance)
        {
            try
            {
                if (!GameBridge.Active) return true;
                var item = Refl.Get(__instance, "_roomItem") as RoomItem; if (item == null) return true;
                var job = item.GetComponent<RoomItemMaintenanceComponent>() == null ? null : item.GetComponent<RoomItemMaintenanceComponent>().Job;
                return SmallGate.Item(__instance, item, job == null || !job.HighPriority ? "repair" : "cancelRepair");
            }
            catch (Exception ex) { Log.Error("Bridge_ItemRepairButton", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_ItemUpgradeButton
    {
        static MethodBase TargetMethod() { return P.Find(typeof(SelectMenuRoomItem), "UpgradeButton"); }
        static bool Prefix(object __instance)
        {
            try
            {
                if (!GameBridge.Active) return true;
                var item = Refl.Get(__instance, "_roomItem") as RoomItem; if (item == null) return true;
                return SmallGate.Item(__instance, item, item.GetComponent<RoomItemUpgradeComponent>() != null ? "cancelUpgrade" : "upgrade");
            }
            catch (Exception ex) { Log.Error("Bridge_ItemUpgradeButton", ex); return true; }
        }
    }

    static class SmallGate
    {
        public static bool Item(object menu, RoomItem item, string op)
        {
            int id = GameBridge.Instance.Nid(item); if (id == 0) return !GameBridge.IsClient;
            bool block = GameBridge.Gate(ActionKind.ItemMaintenance, Intercepts.Args("item", Intercepts.S(id), "op", op));
            if (block) { var m = menu as SelectMenuBase; if (m != null) m.CloseMenu(); }
            return !block;
        }
    }

    /// <summary>The room menu's "who can use" icons. The room is found by its WhoCanUse object. Client: blocked, the icon keeps its colour until
    /// the host's replay writes the toggle.</summary>
    [HarmonyPatch] static class Bridge_WhoCanUseToggle
    {
        static MethodBase TargetMethod() { return P.Find(typeof(WhoCanUseRoom), "ToggleMember"); }
        static bool Prefix(WhoCanUseRoom __instance, int groupIndex, int memberIndex, ref bool __result)
        {
            try
            {
                if (!GameBridge.Active || Game.WorldState == null) return true;
                Room room = GameBridge.SyncedRooms(Game.WorldState, Game.Level).FirstOrDefault(r => ReferenceEquals(r.WhoCanUse, __instance));
                if (room == null) return true;
                int rid = GameBridge.Instance.Nid(room); if (rid == 0) return !GameBridge.IsClient;
                bool now = __instance.IsMember(groupIndex, memberIndex);
                bool block = GameBridge.Gate(ActionKind.RoomWhoCanUse, Intercepts.Args("room", Intercepts.S(rid), "group", Intercepts.S(groupIndex), "member", Intercepts.S(memberIndex), "value", now ? "0" : "1"));
                if (block) __result = now;
                return !block;
            }
            catch (Exception ex) { Log.Error("Bridge_WhoCanUseToggle", ex); return true; }
        }
    }

    // Staff.Resign is host-decided by Bridge_SimResign (src/Mod/Bridge/Sim/SimStaff.cs, "resign" decision). The StaffResign action
    // kind and ApplyStaffResign stay for compatibility but nothing raises them.

    /// <summary>Character.SetUserSpecifiedName (staff and patient rename in the inspector) and Room.SetUserSpecifiedName.</summary>
    [HarmonyPatch] static class Bridge_RenameCharacter
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Character), "SetUserSpecifiedName"); }
        static bool Prefix(Character __instance, string userSpecifiedName)
        {
            try
            {
                if (!GameBridge.Active || !GameBridge.Instance.InLevel) return true;
                int id = GameBridge.Instance.Nid(__instance);
                if (id == 0) { if (GameBridge.IsClient) Log.Write("rename ignored: this character has no NetId yet, so the host cannot be asked"); return !GameBridge.IsClient; }
                return !GameBridge.Gate(ActionKind.RenameCharacter, Intercepts.Args("what", "character", "id", Intercepts.S(id), "name", userSpecifiedName ?? ""));
            }
            catch (Exception ex) { Log.Error("Bridge_RenameCharacter", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_RenameRoom
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Room), "SetUserSpecifiedName"); }
        static bool Prefix(Room __instance, string userSpecifiedName)
        {
            try
            {
                if (!GameBridge.Active || !GameBridge.Instance.InLevel) return true;
                int id = GameBridge.Instance.Nid(__instance); if (id == 0) return !GameBridge.IsClient;
                return !GameBridge.Gate(ActionKind.RenameCharacter, Intercepts.Args("what", "room", "id", Intercepts.S(id), "name", userSpecifiedName ?? ""));
            }
            catch (Exception ex) { Log.Error("Bridge_RenameRoom", ex); return true; }
        }
    }

    /// <summary>Robo-janitor kit: the menu's choice (SelectJanitor) is a request; the spawn itself (RoomItemRoboKitComponent.SpawnJanitor, from
    /// Tick, also for kits the level pre-places) is the host's: a client never spawns one by itself, the host raises a "spawn" result
    /// (kit, definition, new staff NetId) and the clients replay it. The keyless applicant it creates is never a HireStaff.</summary>
    [HarmonyPatch] static class Bridge_RoboSelect
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomItemRoboKitComponent), "SelectJanitor"); }
        static bool Prefix(RoomItemRoboKitComponent __instance, RoboJanitorDefinition definition)
        {
            try
            {
                if (!GameBridge.IsClient || !GameBridge.Active) return true;
                var item = __instance.GetOwner<RoomItem>(); int id = GameBridge.Instance.Nid(item);
                if (id == 0 || definition == null) return false;
                GameBridge.Gate(ActionKind.RoboJanitor, Intercepts.Args("op", "select", "item", Intercepts.S(id), "def", Defs.Name(definition)));
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_RoboSelect", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_RoboSpawn
    {
        sealed class St { public RoomItem Kit; public int KitId; public string Def; public HashSet<Staff> Before; }
        static MethodBase TargetMethod() { return P.Find(typeof(RoomItemRoboKitComponent), "SpawnJanitor"); }
        static bool Prefix(RoomItemRoboKitComponent __instance, out object __state)
        {
            __state = null;
            try
            {
                if (!GameBridge.Active) return true;
                if (GameBridge.IsClient) return false;   // only the host's spawn exists
                var kit = __instance.GetOwner<RoomItem>();
                var sel = Refl.Get(__instance, "_selectedJanitor") as RoboJanitorDefinition;
                __state = new St { Kit = kit, KitId = GameBridge.Instance.Nid(kit), Def = Defs.Name(sel), Before = new HashSet<Staff>(Game.Level.CharacterManager.StaffMembers) };
            }
            catch (Exception ex) { Log.Error("Bridge_RoboSpawn.Prefix", ex); }
            return true;
        }
        static void Postfix(object __state)
        {
            try
            {
                var st = __state as St; if (st == null || st.KitId == 0) return;
                var b = GameBridge.Instance;
                Staff made = Game.Level.CharacterManager.StaffMembers.FirstOrDefault(s => !st.Before.Contains(s));
                if (made == null) return;
                b.Raise(ActionKind.RoboJanitor, Intercepts.Args("op", "spawn", "item", Intercepts.S(st.KitId), "def", st.Def, "staff", Intercepts.S(b.Nid(made))), null, true);
                b.Ids.Remove(st.Kit);
            }
            catch (Exception ex) { Log.Error("Bridge_RoboSpawn.Postfix", ex); }
        }
    }
}
