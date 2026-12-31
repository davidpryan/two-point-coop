extern alias unitycore;
using System;
using HarmonyLib;
using TPS.Core.Entities;
using TPS.Game;
using TPS.Game.UI;
using TwoPointCoop.Core.Coop;
using Entity = Unity.Entities.Entity;

namespace TpmCoop
{
    /// <summary>Player actions the first passes missed, found by tracing every menu handler through the game's call graph
    /// (Il2CppInterop's MethodXrefScanCache.db, build 12.1.249096). Each one is reached from a menu button and changes level state,
    /// and none of it went through an intercepted method.
    ///
    /// Many of the game methods below are also called by the simulation (load, clone, track editing, item events). Those calls must
    /// stay local, so the game method is only gated while the player's own menu handler is on the stack (<see cref="UiScope"/>).
    ///
    /// Actions (GameSpecific op, args):
    ///   plot.start: area (FloorAreaPlotInstance id), up, chk      InspectorMenuPlot.OnBuy -> FloorAreaPlotInstance.StartBuilding [IL calls]
    ///   cafe.menu: room, slot, food                               InspectorPageRoomCafe.OnSlotFoodOptionDefinitionSelected writes the slot
    ///                                                             itself, then CafeUtils.UpdateAllFoodStallItemsForSlotDefinitionChange [IL calls]
    ///   room.open: room, open                                     InspectorMenuRoom/Wildlife.OnOpenClosed -> RoomInstance.Open/Close
    ///   ride.open: item, open, force                              InspectorMenuExhibitRide.OnToggleRideClosed -> ECExhibitRide.Open/CloseRide
    ///   ride.reset: item, edit                                    InspectorMenuExhibitRide.OnResetTrackRide -> TrackRideUtils.ResetTrackRide
    ///   item.fullrepair: item, on                                 Inspector*.OnToggleFullRepair -> ECMaintenanceTier.ToggleFullRepair
    ///   exhibit.temp: item, t                                     InspectorPageExhibitTemperatureControl -> ECExhibitTemperatureControl.Set
    ///   room.spirit: room, theme                                  spirit room page -> SpiritRoomThemesUnlockTracker.SetThemeForRoom
    ///   wild.theme: item, theme, terr                             wildlife page -> HabitatUtils.SetHabitatTheme / TerrariumUtils.SetTerrariumTheme
    ///   gear.equip: item, staff / gear.unequip: item              InspectorMenuExhibit.TryEquipExhibitGear / InspectorPageExhibitOverview.OnUnequip
    ///   room.perm: room, perm, on                                 WidgetPermissions toggle -> RoomSettings.SetPermission
    ///   analysis.cancel: item                                     WidgetExhibitDeconstruct.OnCancelButtonClicked -> AnalysisRoomManager.RemoveExhibit
    ///   rename.char: who, name                                    Inspector{Staff,Guest,Animal,AngryBird}.OnRenameFinished -> CharacterName
    ///   rename.exhibit: item, name                                Inspector{Exhibit,ExhibitRide,Wildlife}.OnRenameFinished -> ECExhibitName
    ///   rename.room: room, name                                   Inspector{Room,Building}.OnRenameFinished -> RoomInstance.DisplayName [guess:
    ///                                                             no xrefs; DisplayName is what CursorModeRoomBuild.CompleteBuildInternal names a room]
    ///   adopt.dismiss: def, seed                                  AnimalAdoptionMenu_Item.OnClickDismiss -> AnimalAdoptionManager.RemoveAnimal
    ///   visitor.request: def                                      objective "start visit" button -> VisitorManager.Start (client asks the host)
    /// Staff job assignment from the staff inspector and training cancel from the training menu reuse staff.jobs / staff.traincancel.</summary>
    public static class UiActions
    {
        public static void Register()
        {
            ActionRegistry.OnOp("plot.start", Sys.H(ApplyPlot));
            ActionRegistry.OnOp("cafe.menu", Sys.H(ApplyCafe));
            ActionRegistry.OnOp("room.open", Sys.H(ApplyRoomOpen));
            ActionRegistry.OnOp("ride.open", Sys.H(ApplyRideOpen));
            ActionRegistry.OnOp("ride.reset", Sys.H(ApplyRideReset));
            ActionRegistry.OnOp("item.fullrepair", Sys.H(ApplyFullRepair));
            ActionRegistry.OnOp("exhibit.temp", Sys.H(ApplyTemp));
            ActionRegistry.OnOp("room.spirit", Sys.H(ApplySpirit));
            ActionRegistry.OnOp("wild.theme", Sys.H(ApplyWildTheme));
            ActionRegistry.OnOp("gear.equip", Sys.H(ApplyGearEquip));
            ActionRegistry.OnOp("gear.unequip", Sys.H(ApplyGearUnequip));
            ActionRegistry.OnOp("room.perm", Sys.H(ApplyPerm));
            ActionRegistry.OnOp("analysis.cancel", Sys.H(ApplyAnalysisCancel));
            ActionRegistry.OnOp("rename.char", Sys.H(ApplyRenameChar));
            ActionRegistry.OnOp("rename.exhibit", Sys.H(ApplyRenameExhibit));
            ActionRegistry.OnOp("rename.room", Sys.H(ApplyRenameRoom));   // batch 34a
            ActionRegistry.OnOp("adopt.dismiss", Sys.H(ApplyAdoptDismiss));
            ActionRegistry.OnOp("visitor.request", ApplyVisitorRequest);
        }

        // ---- helpers

        internal static bool Ent(PlayerAction a, string key, out Entity e) { return GameIds.TryEntity(Sys.L(a.Get(key)), out e); }

        /// <summary>The entity exists and has component T. Run AG/AH: the client exited silently (-36863, no dump) a second
        /// after gaps-sweep sent ride/habitat/analysis ops for a plain exhibit: the game's static helpers (ECExhibitRide.
        /// CloseRide, HabitatUtils.SetHabitatTheme, AnalysisRoomManager.RemoveExhibit, ...) assume the component is there.</summary>
        internal static bool Has<T>(Entity e) where T : new()
        {
            try { return EntityManager.Exists(e) && EntityManager.HasComponent<T>(e); }
            catch (Exception) { return false; }
        }

        /// <summary>Batch 29a: how many elements entity <paramref name="e"/>'s dynamic buffer of <typeparamref name="T"/> has room for
        /// (its capacity), or -1 when it has none or its header looks wrong. A slot index from a peer is checked against it before game
        /// code writes into the buffer: release builds do not bounds-check buffer writes, and an index past the capacity writes outside
        /// the buffer's memory (the capacity, not the length, so a game method that fills a slot past the length still works). Header
        /// layout as in HandlerSync2.Header (length at 8, capacity at 0xC).</summary>
        internal static unsafe int BufRoom<T>(Entity e) where T : unmanaged
        {
            try
            {
                if (!EntityManager.Exists(e) || !EntityManager.HasComponent<T>(e)) return -1;
                var buf = EntityManager.GetBuffer<T>(e);
                Unity.Entities.BufferHeader* h = buf.m_Buffer;
                if (h == null) return -1;
                int len = System.Runtime.InteropServices.Marshal.ReadInt32((IntPtr)h, 8);
                int cap = System.Runtime.InteropServices.Marshal.ReadInt32((IntPtr)h, 0xC);
                return len >= 0 && cap >= 0 && len <= cap && cap < 4096 ? cap : -1;
            }
            catch (Exception) { return -1; }
        }

        /// <summary>Batch 29a: a cafe slot index from a peer is inside the room's slot buffer (or, when its header cannot be read, under 64).</summary>
        /// <summary>The buffer's length (header offset 8), or -1 (batch 34a: the bot's cafe.menu digest key reads only filled slots).</summary>
        internal static unsafe int BufLen<T>(Entity e) where T : unmanaged
        {
            try
            {
                if (!EntityManager.Exists(e) || !EntityManager.HasComponent<T>(e)) return -1;
                var buf = EntityManager.GetBuffer<T>(e);
                Unity.Entities.BufferHeader* h = buf.m_Buffer;
                if (h == null) return -1;
                int len = System.Runtime.InteropServices.Marshal.ReadInt32((IntPtr)h, 8);
                int cap = System.Runtime.InteropServices.Marshal.ReadInt32((IntPtr)h, 0xC);
                return len >= 0 && len <= cap && cap < 4096 ? len : -1;
            }
            catch (Exception) { return -1; }
        }

        internal static bool CafeSlotOk(Entity room, int slot, out string refuse)
        {
            refuse = null;
            int cap = BufRoom<EDBCafeFoodOptionSlot>(room);
            if (slot >= 0 && slot < (cap >= 0 ? cap : 64)) return true;
            refuse = "no cafe slot " + slot;
            Sys.Bad(refuse + " (buffer room " + cap + ")");
            return false;
        }

        internal static string IdOf(Entity e) { return Sys.S(GameIds.HostIdOfEntity(e)); }

        /// <summary>Prefix body for a gated game method: true = let the game run. Only gates inside a player's menu handler.</summary>
        internal static bool Gate(out bool nest, string op, params string[] kv)
        {
            nest = false;
            if (UiScope.Depth == 0) return true;
            return Sys.RunOp(out nest, op, kv);
        }

        // ---- handlers

        static bool ApplyPlot(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var plot = GameIds.Get<FloorAreaPlotInstance>(Sys.L(a.Get("area")));
            if (plot == null) { refuse = "no such plot"; return false; }
            // run U: both players started the same plot ("both-plot"); the second StartBuilding on a plot already being built put a
            // second set of its construction scenery (block piles, bins, trees) into the host's museum: 116 items the client
            // never had ("short ... Item_Editor_Scenery_A_LS_Item_Construction_Blocks_Pile_V1 1/2")
            bool started = false;
            try { started = plot.IsBeingBuilt || plot.IsBuilt || !plot.IsUnbuilt; } catch (Exception) { }
            if (started)
            {
                if (replay) { CoopPlugin.Say("[coop] plot " + a.Get("area") + " is already being built here; start skipped"); return true; }
                refuse = "that plot is already being built"; return false;
            }
            using (GameIds.Pin(a)) plot.StartBuilding(Sys.B(a.Get("up")), Sys.B(a.Get("chk")));
            return true;
        }

        static bool ApplyCafe(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            Entity room;
            if (!Ent(a, "room", out room) || !Has<EDBCafeFoodOptionSlot>(room)) { refuse = "not a cafe"; return false; }
            int slot = Sys.I(a.Get("slot"));
            if (!CafeSlotOk(room, slot, out refuse)) return false;   // batch 29a
            var food = Sys.Def<CafeFoodOptionDefinition>(Sys.L(a.Get("food")));   // null = the slot was emptied
            CafeUtils.SetFoodOptionDefinitionInSlot(room, slot, food);
            CafeUtils.UpdateAllFoodStallItemsForSlotDefinitionChange(room, slot, Sys.B(a.Get("b")));
            return true;
        }

        static bool ApplyRoomOpen(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var r = GameIds.Room(Sys.L(a.Get("room")));
            if (r == null) { refuse = "no such room"; return false; }
            // run AB: the host died a few seconds after a delete, in the delayed Room/Close of the same room: a close for a room
            // that is being sold (or whose entity is gone) is refused
            bool live = false; try { live = r.IsRegistered && TPS.Core.Entities.EntityManager.Exists(r.Entity); } catch (Exception) { }
            if (!live) { refuse = "that room is being removed"; return false; }
            Testing.Bot.Trace("[coop] room.open " + r.ID + " open=" + a.Get("open") + " (entity " + r.Entity.Index + ":" + r.Entity.Version + ")");
            if (Sys.B(a.Get("open"))) r.Open(); else { r.Close(); ClosedAt[r.ID] = BuildNet.Frame; }
            return true;
        }

        /// <summary>Room id -> BuildNet.Frame of our last Close. Room.Close raises a delayed GameEvent.Room.Close that
        /// BuildLogic.OnRoomClose handles on the next GameSystems.Update.</summary>
        internal static readonly System.Collections.Generic.Dictionary<long, int> ClosedAt = new System.Collections.Generic.Dictionary<long, int>();

        /// <summary>True while a Close we applied to this room may still have its delayed event pending.</summary>
        internal static bool CloseMayBePending(long roomId)
        {
            int f;
            return ClosedAt.TryGetValue(roomId, out f) && BuildNet.Frame - f < 3;
        }

        static bool ApplyRideOpen(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            Entity e;
            if (!Ent(a, "item", out e) || !Has<ECExhibitRide>(e)) { refuse = "not a ride"; return false; }
            bool force = Sys.B(a.Get("force"));
            if (Sys.B(a.Get("open"))) ECExhibitRide.OpenRide(e, force); else ECExhibitRide.CloseRide(e, force);
            return true;
        }

        static bool ApplyRideReset(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            Entity e;
            if (!Ent(a, "item", out e) || !Has<ECTrackRide>(e)) { refuse = "not a track ride"; return false; }
            TrackRideUtils.ResetTrackRide(e, Sys.B(a.Get("edit")));
            return true;
        }

        static bool ApplyFullRepair(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            Entity e;
            if (!Ent(a, "item", out e)) { refuse = "no such item"; return false; }
            ECMaintenanceTier.SetFullRepairActive(e, Sys.B(a.Get("on")));   // the state, not a toggle: every copy ends the same
            return true;
        }

        static bool ApplyTemp(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            Entity e;
            if (!Ent(a, "item", out e) || !Has<ECExhibitTemperatureControl>(e)) { refuse = "no temperature control"; return false; }
            int t = Sys.I(a.Get("t"));
            if (!Sys.Ok<EExhibitTemperature>(t)) { refuse = "bad temperature " + a.Get("t"); Sys.Bad(refuse); return false; }   // batch 29a: an ECS value
            ECExhibitTemperatureControl.Set(e, (EExhibitTemperature)t);
            return true;
        }

        static bool ApplySpirit(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var r = GameIds.Room(Sys.L(a.Get("room")));
            var t = SpiritRoomThemesUnlockTracker.Instance;
            if (r == null || t == null || !Has<ECSpiritRoom>(r.Entity)) { refuse = "not a spirit room"; return false; }
            t.SetThemeForRoom(r, new SpiritRoomThemeDefinitionID(Sys.L(a.Get("theme"))));
            return true;
        }

        static bool ApplyWildTheme(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            Entity e;
            if (!Ent(a, "item", out e)) { refuse = "no such habitat"; return false; }
            bool terr = Sys.B(a.Get("terr"));
            if (terr ? !Has<ECTerrarium>(e) : !Has<ECHabitat>(e)) { refuse = terr ? "not a terrarium" : "not a habitat"; return false; }
            var id = new WildlifeThemeDefinitionID(Sys.L(a.Get("theme")));
            if (terr) TerrariumUtils.SetTerrariumTheme(e, id); else HabitatUtils.SetHabitatTheme(e, id);
            return true;
        }

        static bool ApplyGearEquip(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var item = GameIds.Item(Sys.L(a.Get("item")));
            var s = GameIds.Staff(Sys.L(a.Get("staff")));
            if (item == null || s == null) { refuse = "no such exhibit or staff member"; return false; }
            // run AK1: the client exited silently (-36863) right after replaying gear.equip/gear.unequip for a plain exhibit
            if (!Has<ECExhibitGear>(item.Entity)) { refuse = "that exhibit has no gear"; return false; }
            ExhibitUtils.EquipExhibitGear(item, s);
            return true;
        }

        static bool ApplyGearUnequip(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var item = GameIds.Item(Sys.L(a.Get("item")));
            if (item == null) { refuse = "no such exhibit"; return false; }
            if (!Has<ECExhibitGear>(item.Entity)) { refuse = "that exhibit has no gear"; return false; }
            ExhibitUtils.UnequipExhibitGear(item);
            return true;
        }

        static bool ApplyPerm(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var r = GameIds.Room(Sys.L(a.Get("room")));
            RoomSettings st = null;
            try { if (r != null) st = r.Settings; } catch (Exception) { }
            if (st == null) { refuse = "no such room"; return false; }
            var perm = Sys.Def<RoomPermission>(Sys.L(a.Get("perm")));
            if (perm == null) { refuse = "unknown permission"; return false; }
            st.SetPermission(perm, Sys.B(a.Get("on")));
            return true;
        }

        static bool ApplyAnalysisCancel(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            Entity e;
            var m = AnalysisRoomManager.Instance;
            if (m == null || !Ent(a, "item", out e)) { refuse = "no such exhibit"; return false; }
            if (!Has<ECExhibitAnalysis>(e)) { refuse = "that exhibit is not being analysed"; return false; }
            m.RemoveExhibit(e, true, false);
            return true;
        }

        static bool ApplyRenameChar(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var c = GameIds.Character(Sys.L(a.Get("who")));
            if (c == null) { refuse = "no such character"; return false; }
            // CharacterName is a struct field: change a copy and write it back [IL: CharacterInstance.CharacterName get/set]
            var n = c.CharacterName;
            n.SetUserSpecifiedName(a.Get("name"));
            c.CharacterName = n;
            return true;
        }

        /// <summary>Longest name a client may ask for (batch 34a; the game's own text field limits its UI, not the wire).</summary>
        internal const int MaxNameLength = 64;

        /// <summary>batch 34a: room and building renames (InspectorMenuRoom / InspectorMenuBuilding.OnRenameFinished). Written to
        /// RoomInstance.DisplayName, never through FloorAreaInstance.SetName (shares native code with about a hundred setters).</summary>
        static bool ApplyRenameRoom(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var r = GameIds.Room(Sys.L(a.Get("room")));
            if (r == null) { refuse = "no such room"; return false; }
            string name = a.Get("name") ?? "";
            if (!replay && (name.Trim().Length == 0 || name.Length > MaxNameLength)) { refuse = "that name is empty or too long"; return false; }
            bool live = false; try { live = r.IsRegistered; } catch (Exception) { }
            if (!live) { refuse = "that room is being removed"; return false; }
            r.DisplayName = name;
            return true;
        }

        static bool ApplyRenameExhibit(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            Entity e;
            if (!Ent(a, "item", out e)) { refuse = "no such exhibit"; return false; }
            // the inspector's own path: TryGetComponentClass<ECExhibitName> then AddComponentClass [IL calls]
            ECExhibitName n;
            if (EntityManager.TryGetComponentClass<ECExhibitName>(e, out n) && n != null) { n.Name = a.Get("name"); n.IsGameAssignedName = false; }
            else
            {
                n = new ECExhibitName();
                n.Name = a.Get("name");
                n.IsGameAssignedName = false;
                EntityManager.AddComponentClass<ECExhibitName>(e, n);
            }
            return true;
        }

        static bool ApplyAdoptDismiss(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var m = AnimalAdoptionManager.Instance;
            var ad = FindAdoption(Sys.L(a.Get("def")), Sys.I(a.Get("seed")));
            if (m == null) { refuse = "no animal adoption here"; return false; }
            if (ad == null) return true;   // offers live in each player's career (Metagame.AnimalAdoptions): nothing to remove here
            m.RemoveAnimal(ad);
            return true;
        }

        /// <summary>The adoption offer with this animal and seed in this copy's career list, or null.</summary>
        internal static AnimalAdoptionManager.AnimalAdoption FindAdoption(long def, int seed)
        {
            try
            {
                var mg = Metagame.Instance;
                var list = mg != null ? mg.AnimalAdoptions : null;
                if (list == null) return null;
                for (int i = 0; i < list.Count; i++)
                {
                    var x = list[i];
                    if (x != null && x.DefinitionID.ID == def && x.Seed == seed) return x;
                }
            }
            catch (Exception ex) { CoopPlugin.Error("find adoption", ex); }
            return null;
        }

        static bool ApplyVisitorRequest(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (replay || !Runner.IsHost) return true;   // the host's own Start is broadcast as decision visitor.start
            var m = VisitorManager.Instance;
            if (m == null) { refuse = "no visitors here"; return false; }
            m.Start(new VisitorDefinitionID(Sys.L(a.Get("def"))));
            return true;
        }
    }

    /// <summary>Depth of player menu handlers on the stack. Raised in a prefix, lowered in a finalizer (runs even if the handler
    /// throws); never raised while our own Apply runs, so replays stay ungated.</summary>
    public static class UiScope
    {
        public static int Depth;
        public static void Enter(out bool st) { st = Sys.Active; if (st) Depth++; }
        public static void Exit(bool st) { if (st && Depth > 0) Depth--; }
    }

    // ==================================================================== menu handler scopes

    [HarmonyPatch(typeof(InspectorMenuPlot), nameof(InspectorMenuPlot.OnBuy))]
    static class Ui_PlotBuy { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(InspectorMenuRoom), nameof(InspectorMenuRoom.OnOpenClosed))]
    static class Ui_RoomOpen { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(InspectorMenuWildlife), nameof(InspectorMenuWildlife.OnOpenClosed))]
    static class Ui_WildOpen { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(InspectorMenuExhibitRide), nameof(InspectorMenuExhibitRide.OnToggleRideClosed))]
    static class Ui_RideOpen { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(InspectorMenuExhibitRide), nameof(InspectorMenuExhibitRide.OnResetTrackRide))]
    static class Ui_RideReset { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(InspectorMenuExhibit), nameof(InspectorMenuExhibit.OnToggleFullRepair))]
    static class Ui_RepairExhibit { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(InspectorMenuExhibitRide), nameof(InspectorMenuExhibitRide.OnToggleFullRepair))]
    static class Ui_RepairRide { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(InspectorMenuItem), nameof(InspectorMenuItem.OnToggleFullRepair))]
    static class Ui_RepairItem { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(InspectorPageExhibitTemperatureControl), nameof(InspectorPageExhibitTemperatureControl.SetTemperature))]
    static class Ui_Temp { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(InspectorPageExhibitTemperatureControl), nameof(InspectorPageExhibitTemperatureControl._Awake_b__7_0))]
    static class Ui_Temp0 { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(InspectorPageExhibitTemperatureControl), nameof(InspectorPageExhibitTemperatureControl._Awake_b__7_1))]
    static class Ui_Temp1 { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(InspectorPageExhibitTemperatureControl), nameof(InspectorPageExhibitTemperatureControl._Awake_b__7_2))]
    static class Ui_Temp2 { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(InspectorPageRoomSpiritRoomOverview.__c__DisplayClass15_0), nameof(InspectorPageRoomSpiritRoomOverview.__c__DisplayClass15_0._Open_b__7))]
    static class Ui_Spirit { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(InspectorPageWildlifeOverview.__c__DisplayClass21_0), nameof(InspectorPageWildlifeOverview.__c__DisplayClass21_0._Open_b__9))]
    static class Ui_WildTheme { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(InspectorMenuExhibit), nameof(InspectorMenuExhibit.TryEquipExhibitGear))]
    static class Ui_GearEquip { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(InspectorPageExhibitOverview), nameof(InspectorPageExhibitOverview.OnUnequip))]
    static class Ui_GearUnequip { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(WidgetPermissions.__c__DisplayClass8_0), nameof(WidgetPermissions.__c__DisplayClass8_0._Set_b__0))]
    static class Ui_Perm { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(WidgetExhibitDeconstruct), nameof(WidgetExhibitDeconstruct.OnCancelButtonClicked))]
    static class Ui_AnalysisCancel { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(AnimalAdoptionMenu_Item), nameof(AnimalAdoptionMenu_Item.OnClickDismiss))]
    static class Ui_AdoptDismiss { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(ObjectiveSubgoalStartVisitUI.__c__DisplayClass2_0), nameof(ObjectiveSubgoalStartVisitUI.__c__DisplayClass2_0._Setup_b__0))]
    static class Ui_StartVisit { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(InspectorPageRoomCafe), nameof(InspectorPageRoomCafe.OnSlotFoodOptionDefinitionSelected))]
    static class Ui_Cafe { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(TrainingMenu_QualificationInspector.__c__DisplayClass46_0), nameof(TrainingMenu_QualificationInspector.__c__DisplayClass46_0._OnStopClicked_b__0))]
    static class Ui_TrainStop { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    // ==================================================================== gated game methods

    [HarmonyPatch(typeof(FloorAreaPlotInstance), nameof(FloorAreaPlotInstance.StartBuilding))]
    static class Ui_PlotStart
    {
        static bool Prefix(FloorAreaPlotInstance __instance, bool builtUp, bool bCheckGroupedPlots, out bool __state)
        {
            __state = false;
            long id = GameIds.HostId(__instance);
            if (id == 0) return true;
            return UiActions.Gate(out __state, "plot.start", "area", Sys.S(id), "up", Sys.S(builtUp), "chk", Sys.S(bCheckGroupedPlots));
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    /// <summary>The cafe page has already written the slot when it calls this: send the slot's new food (both roles), and let the
    /// game update this copy's stalls. The host's replay writes the same value everywhere.</summary>
    [HarmonyPatch(typeof(CafeUtils), nameof(CafeUtils.UpdateAllFoodStallItemsForSlotDefinitionChange))]
    static class Ui_CafeUpdate
    {
        static void Postfix(Entity roomEntity, int slotIndex, bool __2)
        {
            if (UiScope.Depth == 0 || !Sys.Active) return;
            try
            {
                long room = GameIds.HostIdOfEntity(roomEntity);
                if (room == 0) return;
                CafeFoodOptionDefinition d;
                long food = CafeUtils.TryGetFoodOptionDefinitionInSlot(roomEntity, slotIndex, out d) ? GameIds.DefId(d) : 0;
                Sys.Op("cafe.menu", "room", Sys.S(room), "slot", Sys.S(slotIndex), "food", Sys.S(food), "b", Sys.S(__2));
            }
            catch (Exception ex) { CoopPlugin.Error("cafe menu intercept", ex); }
        }
    }

    [HarmonyPatch(typeof(RoomInstance), nameof(RoomInstance.Open))]
    static class Ui_RoomOpenGate
    {
        static bool Prefix(RoomInstance __instance, out bool __state) { return UiActions.Gate(out __state, "room.open", "room", GameIds.Str(__instance), "open", "1"); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(RoomInstance), nameof(RoomInstance.Close))]
    static class Ui_RoomCloseGate
    {
        static bool Prefix(RoomInstance __instance, out bool __state) { return UiActions.Gate(out __state, "room.open", "room", GameIds.Str(__instance), "open", "0"); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(ECExhibitRide), nameof(ECExhibitRide.OpenRide))]
    static class Ui_RideOpenGate
    {
        static bool Prefix(Entity entity, bool bForce, out bool __state) { return UiActions.Gate(out __state, "ride.open", "item", UiActions.IdOf(entity), "open", "1", "force", Sys.S(bForce)); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(ECExhibitRide), nameof(ECExhibitRide.CloseRide))]
    static class Ui_RideCloseGate
    {
        static bool Prefix(Entity entity, bool bForce, out bool __state) { return UiActions.Gate(out __state, "ride.open", "item", UiActions.IdOf(entity), "open", "0", "force", Sys.S(bForce)); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(TrackRideUtils), nameof(TrackRideUtils.ResetTrackRide))]
    static class Ui_RideResetGate
    {
        static bool Prefix(Entity trackRideEntity, bool editModeReset, out bool __state) { return UiActions.Gate(out __state, "ride.reset", "item", UiActions.IdOf(trackRideEntity), "edit", Sys.S(editModeReset)); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    /// <summary>A toggle: each copy runs its own, and the resulting state is sent (SetFullRepairActive on replay), so a client's
    /// local toggle and the host's replay agree.</summary>
    [HarmonyPatch(typeof(ECMaintenanceTier), nameof(ECMaintenanceTier.ToggleFullRepair))]
    static class Ui_FullRepair
    {
        static void Postfix(Entity entity, bool __result)
        {
            if (UiScope.Depth == 0 || !Sys.Active) return;
            try { Sys.Op("item.fullrepair", "item", UiActions.IdOf(entity), "on", Sys.S(__result)); }
            catch (Exception ex) { CoopPlugin.Error("full repair intercept", ex); }
        }
    }

    [HarmonyPatch(typeof(ECExhibitTemperatureControl), nameof(ECExhibitTemperatureControl.Set))]
    static class Ui_TempGate
    {
        static bool Prefix(Entity entity, EExhibitTemperature temperature, out bool __state) { return UiActions.Gate(out __state, "exhibit.temp", "item", UiActions.IdOf(entity), "t", Sys.S((int)temperature)); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(SpiritRoomThemesUnlockTracker), nameof(SpiritRoomThemesUnlockTracker.SetThemeForRoom), new[] { typeof(RoomInstance), typeof(SpiritRoomThemeDefinitionID) })]
    static class Ui_SpiritGate
    {
        static bool Prefix(RoomInstance spiritRoom, SpiritRoomThemeDefinitionID themeDefID, out bool __state)
        {
            __state = false;
            if (spiritRoom == null) return true;
            return UiActions.Gate(out __state, "room.spirit", "room", GameIds.Str(spiritRoom), "theme", Sys.S(themeDefID.ID));
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(HabitatUtils), nameof(HabitatUtils.SetHabitatTheme))]
    static class Ui_HabitatGate
    {
        static bool Prefix(Entity entity, WildlifeThemeDefinitionID themeID, out bool __state) { return UiActions.Gate(out __state, "wild.theme", "item", UiActions.IdOf(entity), "theme", Sys.S(themeID.ID), "terr", "0"); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(TerrariumUtils), nameof(TerrariumUtils.SetTerrariumTheme))]
    static class Ui_TerrariumGate
    {
        static bool Prefix(Entity entity, WildlifeThemeDefinitionID themeID, out bool __state) { return UiActions.Gate(out __state, "wild.theme", "item", UiActions.IdOf(entity), "theme", Sys.S(themeID.ID), "terr", "1"); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(ExhibitUtils), nameof(ExhibitUtils.EquipExhibitGear))]
    static class Ui_GearEquipGate
    {
        static bool Prefix(GameItemInstance item, StaffInstance staffInstance, out bool __state)
        {
            __state = false;
            if (item == null || staffInstance == null) return true;
            return UiActions.Gate(out __state, "gear.equip", "item", GameIds.Str(item), "staff", GameIds.Str(staffInstance));
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(ExhibitUtils), nameof(ExhibitUtils.UnequipExhibitGear))]
    static class Ui_GearUnequipGate
    {
        static bool Prefix(GameItemInstance item, out bool __state)
        {
            __state = false;
            if (item == null) return true;
            return UiActions.Gate(out __state, "gear.unequip", "item", GameIds.Str(item));
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    /// <summary>RoomSettings does not know its room: find the room whose Settings is this object.</summary>
    [HarmonyPatch(typeof(RoomSettings), nameof(RoomSettings.SetPermission))]
    static class Ui_PermGate
    {
        static bool Prefix(RoomSettings __instance, RoomPermission permission, bool enabled, out bool __state)
        {
            __state = false;
            if (UiScope.Depth == 0 || permission == null) return true;
            long room = 0;
            try
            {
                foreach (var r in GameIds.All<RoomInstance>())
                {
                    RoomSettings s = null;
                    try { s = r.Settings; } catch (Exception) { }
                    if (s != null && s.Pointer == __instance.Pointer) { room = GameIds.HostId(r); break; }
                }
            }
            catch (Exception ex) { CoopPlugin.Error("permission room lookup", ex); }
            if (room == 0) return true;
            return UiActions.Gate(out __state, "room.perm", "room", Sys.S(room), "perm", Sys.S(Sys.DefId(permission)), "on", Sys.S(enabled));
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(AnalysisRoomManager), nameof(AnalysisRoomManager.RemoveExhibit))]
    static class Ui_AnalysisCancelGate
    {
        static bool Prefix(Entity exhibitEntity, out bool __state) { return UiActions.Gate(out __state, "analysis.cancel", "item", UiActions.IdOf(exhibitEntity)); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(AnimalAdoptionManager), nameof(AnimalAdoptionManager.RemoveAnimal))]
    static class Ui_AdoptDismissGate
    {
        static bool Prefix(AnimalAdoptionManager.AnimalAdoption adoption, out bool __state)
        {
            __state = false;
            if (adoption == null) return true;
            return UiActions.Gate(out __state, "adopt.dismiss", "def", Sys.S(adoption.DefinitionID.ID), "seed", Sys.S(adoption.Seed));
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    /// <summary>Training cancel from the training menu (the staff inspector's own button is Staff_TrainCancel).</summary>
    [HarmonyPatch(typeof(StaffUtils), nameof(StaffUtils.StopTraining))]
    static class Ui_TrainStopGate
    {
        static bool Prefix(StaffInstance staff, out bool __state)
        {
            __state = false;
            if (staff == null) return true;
            return UiActions.Gate(out __state, "staff.traincancel", "staff", GameIds.Str(staff));
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    /// <summary>Job assignment toggles (staff inspector page and the job grid) all end here [IL calls]; it is the only raiser of
    /// JobExclusionChanged [asm]. The full set is sent after the change (idempotent).</summary>
    [HarmonyPatch(typeof(StaffUtils), nameof(StaffUtils.ModifyStaffJobAssignment))]
    static class Ui_JobAssignment
    {
        static void Postfix(StaffInstance staff)
        {
            if (staff == null || !Sys.Active) return;
            try
            {
                Sys.Op("staff.jobs", "staff", GameIds.Str(staff), "ex", StaffSync.JobsCsv(staff));
            }
            catch (Exception ex) { CoopPlugin.Error("job assignment intercept", ex); }
        }
    }

    // ==================================================================== renames

    static class Rename
    {
        /// <summary>Prefix body: true = let the inspector rename (solo, host, or nothing to send).</summary>
        internal static bool Character(ManagedEntity who, string name)
        {
            if (!Sys.Active || who == null || name == null) return true;
            var c = who.TryCast<CharacterInstance>();
            if (c == null) return true;
            return !Sys.Op("rename.char", "who", GameIds.Str(c), "name", name);
        }

        internal static bool Room(RoomInstance room, string name)
        {
            if (!Sys.Active || room == null || name == null) return true;
            return !Sys.Op("rename.room", "room", GameIds.Str(room), "name", name);
        }

        internal static bool Exhibit(GameItemInstance item, string name)
        {
            if (!Sys.Active || item == null || name == null) return true;
            return !Sys.Op("rename.exhibit", "item", GameIds.Str(item), "name", name);
        }
    }

    [HarmonyPatch(typeof(InspectorMenuStaff), nameof(InspectorMenuStaff.OnRenameFinished))]
    static class Ui_RenameStaff { static bool Prefix(InspectorMenuStaff __instance, string newName) { try { return Rename.Character(__instance._staff, newName); } catch (Exception ex) { CoopPlugin.Error("rename staff", ex); return true; } } }

    [HarmonyPatch(typeof(InspectorMenuGuest), nameof(InspectorMenuGuest.OnRenameFinished))]
    static class Ui_RenameGuest { static bool Prefix(InspectorMenuGuest __instance, string newName) { try { return Rename.Character(__instance._guest, newName); } catch (Exception ex) { CoopPlugin.Error("rename guest", ex); return true; } } }

    /// <summary>InspectorMenuAngryBird.OnRenameFinished shares its native code with InspectorMenuGhost's (identical-code folding), so
    /// this prefix also runs for ghost renames: read the base class's InspectedEntity, valid for both.</summary>
    [HarmonyPatch(typeof(InspectorMenuAngryBird), nameof(InspectorMenuAngryBird.OnRenameFinished))]
    static class Ui_RenameBird { static bool Prefix(InspectorMenu __instance, string newName) { try { return Rename.Character(__instance.InspectedEntity, newName); } catch (Exception ex) { CoopPlugin.Error("rename character", ex); return true; } } }

    [HarmonyPatch(typeof(InspectorMenuAnimal), nameof(InspectorMenuAnimal.OnRenameFinished))]
    static class Ui_RenameAnimal { static bool Prefix(InspectorMenuAnimal __instance, string newName) { try { return Rename.Character(__instance.InspectedEntity, newName); } catch (Exception ex) { CoopPlugin.Error("rename animal", ex); return true; } } }

    [HarmonyPatch(typeof(InspectorMenuExhibit), nameof(InspectorMenuExhibit.OnRenameFinished))]
    static class Ui_RenameExhibit { static bool Prefix(InspectorMenuExhibit __instance, string newName) { try { return Rename.Exhibit(__instance._item, newName); } catch (Exception ex) { CoopPlugin.Error("rename exhibit", ex); return true; } } }

    [HarmonyPatch(typeof(InspectorMenuExhibitRide), nameof(InspectorMenuExhibitRide.OnRenameFinished))]
    static class Ui_RenameRide { static bool Prefix(InspectorMenuExhibitRide __instance, string newName) { try { return Rename.Exhibit(__instance._item, newName); } catch (Exception ex) { CoopPlugin.Error("rename ride", ex); return true; } } }

    /// <summary>batch 34a: room and building names (each OnRenameFinished has its own native address in the xref dump).</summary>
    [HarmonyPatch(typeof(InspectorMenuRoom), nameof(InspectorMenuRoom.OnRenameFinished))]
    static class Ui_RenameRoom { static bool Prefix(InspectorMenuRoom __instance, string newName) { try { return Rename.Room(__instance._room, newName); } catch (Exception ex) { CoopPlugin.Error("rename room", ex); return true; } } }

    [HarmonyPatch(typeof(InspectorMenuBuilding), nameof(InspectorMenuBuilding.OnRenameFinished))]
    static class Ui_RenameBuilding { static bool Prefix(InspectorMenuBuilding __instance, string newName) { try { return Rename.Room(__instance._room, newName); } catch (Exception ex) { CoopPlugin.Error("rename building", ex); return true; } } }

    [HarmonyPatch(typeof(InspectorMenuWildlife), nameof(InspectorMenuWildlife.OnRenameFinished))]
    static class Ui_RenameWild { static bool Prefix(InspectorMenuWildlife __instance, string newName) { try { return Rename.Exhibit(__instance._item, newName); } catch (Exception ex) { CoopPlugin.Error("rename habitat", ex); return true; } } }
}

namespace TpmCoop
{
    /// <summary>The objective's "start visit" button on a client: VisitorManager.Start is host-only (Sys_VisitorStart blocks it on
    /// clients), so without this the button did nothing. The client asks; the host starts it and its decision reaches everyone.</summary>
    [HarmonyLib.HarmonyPatch(typeof(TPS.Game.VisitorManager), nameof(TPS.Game.VisitorManager.Start))]
    [HarmonyLib.HarmonyPriority(HarmonyLib.Priority.First)]
    static class Ui_VisitorRequest
    {
        static void Prefix(TPS.Game.VisitorDefinitionID visitorDefinitionID)
        {
            if (UiScope.Depth == 0 || !Runner.IsClient || !Sys.Active) return;
            try { Sys.Op("visitor.request", "def", Sys.S(visitorDefinitionID.ID)); }
            catch (System.Exception ex) { CoopPlugin.Error("visitor request", ex); }
        }
    }
}

namespace TpmCoop
{
    /// <summary>Hand tool: the player picks up a staff member, guest or animal and drops it (CursorModePlaceCharacter). The drop
    /// raises GameEvent/Character/Dropped, which the analysis room, vet room, aquarium, terrarium and staff job code listen to
    /// [IL: their OnCharacterDropped listeners]. Nothing of it reached the other copies.
    ///
    /// op char.drop: who, x, y, z, zone. The dropping player's copy keeps its own drop (the hand cursor cannot be cancelled
    /// halfway); every other copy warps the character there and raises Dropped [guess: the listeners read the character's
    /// position, not cursor state]. A staff zone chosen by the drop is assigned too. Hires placed from the applicant list are
    /// sent as op hire.place (HirePlace).</summary>
    public static class CharDrop
    {
        public static void Register() { ActionRegistry.OnOp("char.drop", Sys.H(Apply)); }

        static bool Apply(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var b = MuseumBridge.Instance;
            if (b != null && a.Player == b.LocalPlayer) return true;   // our own drop already happened here
            var c = GameIds.Character(Sys.L(a.Get("who")));
            if (c == null) { refuse = "no such character"; return false; }
            c.Warp(new unitycore::UnityEngine.Vector3(Sys.F(a.Get("x")), Sys.F(a.Get("y")), Sys.F(a.Get("z"))));
            int zone = Sys.I(a.Get("zone"), -1);
            var s = c.TryCast<TPS.Game.StaffInstance>();
            if (s != null && zone > 0) s.AssignZoneID(zone, true);
            var e = new TPS.Game.GameEvent.Character.Dropped();
            e.Character = c;
            GameEv.Raise(e);
            return true;
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(TPS.Game.CursorModePlaceCharacter), nameof(TPS.Game.CursorModePlaceCharacter.PlaceInWorld))]
    static class Ui_CharDrop
    {
        static void Postfix(TPS.Game.CursorModePlaceCharacter __instance, bool placeInOriginal)
        {
            if (!Sys.Active) return;
            try
            {
                if (__instance.JobApplicant != null) { HirePlace.Placed(__instance); return; }   // a new hire: every copy hires and drops it
                if (placeInOriginal) return;
                var c = __instance.Character;
                if (c == null) return;
                long id = GameIds.HostId(c);
                if (id == 0) return;
                var p = c.Position;
                int zone = -1;
                try { zone = __instance._dropStaffZoneID; } catch (System.Exception) { }
                Sys.Op("char.drop", "who", Sys.S(id), "x", Sys.S(p.x), "y", Sys.S(p.y), "z", Sys.S(p.z), "zone", Sys.S(zone));
            }
            catch (System.Exception ex) { CoopPlugin.Error("character drop intercept", ex); }
        }
    }
}
