using System;
using System.Collections.Generic;
using HarmonyLib;
using TPS.Game;
using TPS.Game.UI;
using TwoPointCoop.Core.Coop;
using EM = TPS.Core.Entities.EntityManager;
using Entity = Unity.Entities.Entity;

namespace TpmCoop
{
    /// <summary>Menu actions whose game code the call graph could not see: the handler writes ECS data or object fields inline (no
    /// managed call to hook), or calls through generic or virtual methods. Each was read from the handler's machine code with
    /// tools/annot (build 12.1.249096), which names every call, generic instance, metadata use and field offset.
    ///
    /// Actions (GameSpecific op, args):
    ///   item.maint: item, on        Inspector{Item,Exhibit,ExhibitRide,Wildlife,AngryBird}.OnToggleMaintenancePriority adds or
    ///                               removes the tag component ECPlayerRequestMaintenance on the item and shows status icon 8
    ///                               (ItemMaintenanceRequested), or hides it [asm: HasComponent/AddComponentData/RemoveComponent
    ///                               &lt;ECPlayerRequestMaintenance&gt;, StatusIconManager.Show/HideStatusIcon(emitter, 8)].
    ///   item.collect: item, on      Inspector{Item,Exhibit,ExhibitRide}.OnToggleDonationCollect flips ECDonationStand.CollectRequested
    ///                               and shows or hides icon 42 (DonationCollectRequested) [asm: TryGetComponentData/SetComponentData
    ///                               &lt;ECDonationStand&gt;].
    ///   Both are toggles: each copy runs its own, and the state after it is sent (the full repair pattern in UiActions.cs).
    ///   job.assign: owner, def, ord, staff    Widget{StaffInRoom,StaffPerformanceStage,FullMaintenance,StaffAtItem}.AssignStaffToJob
    ///                               (the "pick a staff member for this job" slot): ends the job's other staff's actions, sets the
    ///                               drop links (staff.JobDrop = job, job.StaffDrop = staff) and StaffUtils.ForceToWork [asm].
    ///   job.unassign: owner, def, ord          the same widgets' UnassignJob: unassigns the staff member (UnassignStaff, clears
    ///                               Job/JobDrop/StaffDrop, EndCurrentAction(false)) and StaffUtils.ForceOnBreak [asm].
    ///   Jobs have no level ids (GameIds.cs): a job is (owner host id, StaffJobDefinition id, index among that owner's jobs of
    ///   that definition, by job id).
    ///   lecture.topic: room, sub, theme        LectureTopicMenu.OnSelectClicked writes ECLectureTalk (ExhibitSubcategoryID,
    ///                               ExhibitThemeID) on the room and raises Room/SelectLectureTopic [asm].
    ///   tour.pause: item, on        InspectorMenuTour.OnTogglePause flips Tour.IsPaused [asm: TourManager.TryGetTour&lt;Tour&gt;,
    ///                               byte at Tour+0x2B = &lt;IsPaused&gt;k__BackingField].
    ///   vet.send: animal, room, w   InspectorMenuAnimal.OnVetRoom: for a wildlife animal (_animalType 2) TerrariumUtils.RemoveAnimal(
    ///                               animal, ECWildlifeAnimal.WildlifeExhibitParent, true), then raises
    ///                               WildlifeAnimal/SendAnimalToVetRoom (Animal, Room) [asm].
    ///   dice.spin: item             WidgetExhibitDice.OnClickSpin -> ECPExhibitDice.Spin(ref Entity) [IL call]. The result is
    ///                               still rolled on each copy (ESExhibitDice.OnUpdate -> SetDiceResult): see GAPS.md.
    /// Reveal thief (host-only guests) is in HandlerSync2.cs.</summary>
    public static class HandlerSync
    {
        public const int IconMaintRequested = 8, IconCollectRequested = 42;

        public static void Register()
        {
            ActionRegistry.OnOp("item.maint", Sys.H(ApplyMaint));
            ActionRegistry.OnOp("item.collect", Sys.H(ApplyCollect));
            ActionRegistry.OnOp("job.assign", Sys.H(ApplyAssign));
            ActionRegistry.OnOp("job.unassign", Sys.H(ApplyUnassign));
            ActionRegistry.OnOp("lecture.topic", Sys.H(ApplyLecture));
            ActionRegistry.OnOp("tour.pause", Sys.H(ApplyTourPause));
            ActionRegistry.OnOp("vet.send", Sys.H(ApplyVet));
            ActionRegistry.OnOp("dice.spin", Sys.H(ApplyDice));
            ActionRegistry.OnOp("stage.emotion", Sys.H(ApplyStageEmotion));
            ActionRegistry.OnOp("stage.perf", Sys.H(ApplyStagePerf));
        }

        /// <summary>True when this replay is our own action coming back: the game already ran it here.</summary>
        internal static bool Own(PlayerAction a, bool replay)
        {
            var b = MuseumBridge.Instance;
            return replay && b != null && a.Player == b.LocalPlayer;
        }

        // ---- performance stage

        internal static PerformanceStage StageOf(long item)
        {
            var m = PerformanceStageManager.Instance;
            PerformanceStage st;
            if (m == null || !m.TryGetPerformance(new GameItemInstanceID(item), out st)) return null;
            return st;
        }

        static bool ApplyStageEmotion(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var st = StageOf(Sys.L(a.Get("item")));
            if (st == null) { refuse = "no such performance stage"; return false; }
            var set = st._disabledEmotions;
            if (set == null) return true;
            var id = new EmotionDefinitionID(Sys.L(a.Get("emo")));
            bool on = Sys.B(a.Get("on"));
            if (set.Contains(id) != on) return true;   // already in that state
            // WidgetPerformanceStageEmotionPermissions' toggle [asm 0x2863dc0]: the disabled set, the EmotionsUpdated callback with
            // its count, and the stage's staff member is unassigned
            if (on) set.Remove(id); else set.Add(id);
            try { var cb = st.EmotionsUpdated; if (cb != null) cb.Invoke(set.Count); } catch (Exception ex) { CoopPlugin.Error("stage emotions callback", ex); }
            var staff = st._staff;
            if (staff.ID != 0) st.UnassignStaff(staff);
            return true;
        }

        internal static void SendStageEmotion(WidgetPerformanceStageEmotionPermissions.__c__DisplayClass15_0 c)
        {
            if (!Sys.Active || c == null) return;
            try
            {
                var w = c.__4__this;
                var st = w != null ? w._performance : null;
                var set = st != null ? st._disabledEmotions : null;
                long item = st != null && st.PerformanceItem != null ? GameIds.HostId(st.PerformanceItem) : 0;
                if (item == 0 || set == null) return;
                var id = c.emotion;
                Sys.Op("stage.emotion", "item", Sys.S(item), "emo", Sys.S(id.ID), "on", Sys.S(!set.Contains(id)));
            }
            catch (Exception ex) { CoopPlugin.Error("stage emotion intercept", ex); }
        }

        static bool ApplyStagePerf(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (Own(a, replay)) return true;
            var st = StageOf(Sys.L(a.Get("item")));
            var def = Sys.Def<PerformanceTypeDefinition>(Sys.L(a.Get("def")));
            if (st == null || def == null) { refuse = "no such performance stage or performance"; return false; }
            // WidgetPerformanceStageSelection.ChangePerformance [asm 0x2865290]: CurrentPerformanceSelected = the definition's
            // PerformanceIdentifier, then its PerformanceUpdated callback (the stage's PerformanceUpdated: traits and knowledge)
            st.CurrentPerformanceSelected = def.PerformanceIdentifier;
            st.PerformanceUpdated(def);
            return true;
        }

        internal static void SendStagePerf(WidgetPerformanceStageSelection w)
        {
            if (!Sys.Active || w == null) return;
            try
            {
                var st = w._performance;
                var list = w._performances;
                int i = w._listIterator;
                long item = st != null && st.PerformanceItem != null ? GameIds.HostId(st.PerformanceItem) : 0;
                if (item == 0 || list == null || i < 0 || i >= list.Count || list[i] == null) return;
                Sys.Op("stage.perf", "item", Sys.S(item), "def", Sys.S(GameIds.DefId(list[i])));
            }
            catch (Exception ex) { CoopPlugin.Error("stage performance intercept", ex); }
        }

        // ---- item toggles

        internal static bool MaintRequested(Entity e)
        {
            return EM.HasComponent<ECPlayerRequestMaintenance>(e);
        }

        internal static bool CollectRequested(Entity e, out bool on)
        {
            ECDonationStand d;
            on = false;
            if (!EM.TryGetComponentData<ECDonationStand>(e, out d)) return false;
            on = d.CollectRequested;
            return true;
        }

        static void Icon(Entity e, int icon, bool show)
        {
            try
            {
                var m = StatusIconManager.Instance;
                if (m == null) return;
                if (show) m.ShowStatusIcon(e, (EStatusIcon)icon); else m.HideStatusIcon(e, (EStatusIcon)icon);
            }
            catch (Exception ex) { CoopPlugin.Error("status icon", ex); }
        }

        static bool ApplyMaint(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            Entity e;
            if (!UiActions.Ent(a, "item", out e)) { refuse = "no such item"; return false; }
            bool on = Sys.B(a.Get("on"));
            if (MaintRequested(e) == on) return true;
            if (on) EM.AddComponentData<ECPlayerRequestMaintenance>(e, default(ECPlayerRequestMaintenance));
            else EM.RemoveComponent<ECPlayerRequestMaintenance>(e);
            Icon(e, IconMaintRequested, on);
            return true;
        }

        static bool ApplyCollect(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            Entity e;
            if (!UiActions.Ent(a, "item", out e)) { refuse = "no such item"; return false; }
            ECDonationStand d;
            if (!EM.TryGetComponentData<ECDonationStand>(e, out d)) { refuse = "not a donation box"; return false; }
            bool on = Sys.B(a.Get("on"));
            if (d.CollectRequested == on) return true;
            d.CollectRequested = on;
            EM.SetComponentData<ECDonationStand>(e, d);
            Icon(e, IconCollectRequested, on);
            return true;
        }

        /// <summary>The item an inspector shows: each menu keeps it in its own field [asm offsets: Item.Item 0x288, Exhibit._item
        /// 0x2C8, ExhibitRide._item 0x320, Wildlife._item 0x270, AngryBird/Ghost InspectedEntity].</summary>
        internal static Entity ItemOf(InspectorMenu m)
        {
            TPS.Core.Entities.ManagedEntity me = null;
            var it = m.TryCast<InspectorMenuItem>();
            if (it != null) me = it.Item;
            else
            {
                var ex = m.TryCast<InspectorMenuExhibit>();
                if (ex != null) me = ex._item;
                else
                {
                    var r = m.TryCast<InspectorMenuExhibitRide>();
                    if (r != null) me = r._item;
                    else
                    {
                        var w = m.TryCast<InspectorMenuWildlife>();
                        me = w != null ? (TPS.Core.Entities.ManagedEntity)w._item : m.InspectedEntity;
                    }
                }
            }
            return me != null ? me.Entity : default(Entity);
        }

        internal static void SendMaint(InspectorMenu m)
        {
            if (!Sys.Active || m == null) return;
            try
            {
                var e = ItemOf(m);
                long id = GameIds.HostIdOfEntity(e);
                if (id == 0) return;
                Sys.Op("item.maint", "item", Sys.S(id), "on", Sys.S(MaintRequested(e)));
            }
            catch (Exception ex) { CoopPlugin.Error("maintenance priority intercept", ex); }
        }

        internal static void SendCollect(InspectorMenu m)
        {
            if (!Sys.Active || m == null) return;
            try
            {
                var e = ItemOf(m);
                long id = GameIds.HostIdOfEntity(e);
                bool on;
                if (id == 0 || !CollectRequested(e, out on)) return;
                Sys.Op("item.collect", "item", Sys.S(id), "on", Sys.S(on));
            }
            catch (Exception ex) { CoopPlugin.Error("donation collect intercept", ex); }
        }

        // ---- staff jobs

        /// <summary>The jobs <paramref name="owner"/> has with this definition, oldest (lowest job id) first.</summary>
        static List<StaffJobInstance> JobsOf(Entity owner, long def)
        {
            var list = new List<StaffJobInstance>();
            var ws = StaffWorkSchedule.Instance;
            if (ws == null) return list;
            Il2CppSystem.Collections.Generic.HashSet<StaffJobInstance> set = null;
            var by = ws.JobsByEntity;
            if (by == null || !by.TryGetValue(owner, out set) || set == null) return list;
            foreach (var j in set)
                if (j != null && GameIds.DefId(j.Definition) == def) list.Add(j);
            list.Sort((x, y) => x.ID.CompareTo(y.ID));
            return list;
        }

        internal static bool JobKey(StaffJobInstance job, out string[] kv)
        {
            kv = null;
            if (job == null) return false;
            Entity owner = job.Owner;
            long oid = GameIds.HostIdOfEntity(owner);
            long def = GameIds.DefId(job.Definition);
            if (oid == 0 || def == 0) return false;
            var jobs = JobsOf(owner, def);
            int ord = -1;
            for (int i = 0; i < jobs.Count; i++) if (jobs[i].Pointer == job.Pointer) { ord = i; break; }
            if (ord < 0) return false;
            kv = new[] { "owner", Sys.S(oid), "def", Sys.S(def), "ord", Sys.S(ord) };
            return true;
        }

        static StaffJobInstance FindJob(PlayerAction a)
        {
            Entity owner;
            if (!UiActions.Ent(a, "owner", out owner)) return null;
            var jobs = JobsOf(owner, Sys.L(a.Get("def")));
            int ord = Sys.I(a.Get("ord"), -1);
            return ord >= 0 && ord < jobs.Count ? jobs[ord] : null;
        }

        static bool Same(StaffInstance x, StaffInstance y) { return x != null && y != null && x.Pointer == y.Pointer; }

        /// <summary>The widgets' AssignStaffToJob, without the widget's own list and refresh [asm, WidgetStaffInRoom 0x287d8d0].</summary>
        internal static void AssignDrop(StaffJobInstance job, StaffInstance staff)
        {
            var cur = job.Staff;
            if (cur != null && !Same(cur, staff)) cur.EndCurrentAction(false);
            var drop = job.StaffDrop;
            if (drop != null && !Same(drop, staff)) drop.EndCurrentAction(false);
            var old = staff.JobDrop;
            if (old != null) { old.StaffDrop = null; staff.JobDrop = null; }
            if (staff.Job != null) staff.EndCurrentAction(false);
            staff.JobDrop = job;
            job.StaffDrop = staff;
            StaffUtils.ForceToWork(staff);
        }

        /// <summary>The widgets' UnassignJob, without the widget's own list and the staff picker [asm, WidgetStaffInRoom 0x287d3e0].</summary>
        internal static void Unassign(StaffJobInstance job)
        {
            var s = job.StaffDrop ?? job.Staff ?? job.GetStaffAssignedToSubJob();
            if (s != null)
            {
                var j = s.Job;
                if (j != null)
                {
                    if (j.Staff != null) j.UnassignStaff(j.Staff);
                    j.StaffDrop = null;
                }
                s.Job = null;
                s.JobDrop = null;
                s.EndCurrentAction(false);
                StaffUtils.ForceOnBreak(s);
            }
            var d = job.StaffDrop;
            if (d != null && !Same(d, s)) { d.Job = null; d.JobDrop = null; d.EndCurrentAction(false); }
            if (job.Staff != null) job.UnassignStaff(job.Staff);
            job.StaffDrop = null;
        }

        static bool ApplyAssign(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var job = FindJob(a);
            var s = GameIds.Staff(Sys.L(a.Get("staff")));
            if (job == null || s == null) { refuse = "no such job or staff member"; return false; }
            AssignDrop(job, s);
            return true;
        }

        static bool ApplyUnassign(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var job = FindJob(a);
            if (job == null) { refuse = "no such job"; return false; }
            Unassign(job);
            return true;
        }

        internal static bool GateAssign(StaffInstance staff, StaffJobInstance job, out bool nest)
        {
            nest = false;
            if (!Sys.Active || staff == null) return true;
            string[] kv;
            long sid = GameIds.HostId(staff);
            if (sid == 0 || !JobKey(job, out kv)) return true;
            var all = new string[kv.Length + 2];
            Array.Copy(kv, all, kv.Length);
            all[kv.Length] = "staff"; all[kv.Length + 1] = Sys.S(sid);
            return Sys.RunOp(out nest, "job.assign", all);
        }

        internal static bool GateUnassign(StaffJobInstance job, out bool nest)
        {
            nest = false;
            if (!Sys.Active) return true;
            string[] kv;
            if (!JobKey(job, out kv)) return true;
            return Sys.RunOp(out nest, "job.unassign", kv);
        }

        // ---- lecture topic, tour pause, vet room, dice

        static bool ApplyLecture(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            Entity room;
            if (Own(a, replay)) return true;
            if (!UiActions.Ent(a, "room", out room)) { refuse = "no such lecture room"; return false; }
            ECLectureTalk t;
            if (!EM.TryGetComponentData<ECLectureTalk>(room, out t)) { refuse = "not a lecture room"; return false; }
            long sub = Sys.L(a.Get("sub"));
            t.ExhibitSubcategoryID = new ExhibitSubcategoryID(sub);
            t.ExhibitThemeID = new ExhibitThemeID(Sys.L(a.Get("theme")));
            EM.SetComponentData<ECLectureTalk>(room, t);
            var e = new TPS.Game.GameEvent.Room.SelectLectureTopic();
            e.Topic = Sys.Def<ExhibitSubcategory>(sub);
            GameEv.Raise(e);
            return true;
        }

        internal static void SendLecture(LectureTopicMenu m)
        {
            if (!Sys.Active || m == null) return;
            try
            {
                Entity room = m._roomEntity;
                long id = GameIds.HostIdOfEntity(room);
                ECLectureTalk t;
                if (id == 0 || !EM.TryGetComponentData<ECLectureTalk>(room, out t)) return;
                Sys.Op("lecture.topic", "room", Sys.S(id), "sub", Sys.S(t.ExhibitSubcategoryID.ID), "theme", Sys.S(t.ExhibitThemeID.ID));
            }
            catch (Exception ex) { CoopPlugin.Error("lecture topic intercept", ex); }
        }

        internal static Tour TourOf(long item)
        {
            var tm = TourManager.Instance;
            Tour t;
            if (tm == null || !tm.TryGetGuideTour(new GameItemInstanceID(item), out t)) return null;
            return t;
        }

        static bool ApplyTourPause(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var t = TourOf(Sys.L(a.Get("item")));
            if (t == null) { refuse = "no such tour"; return false; }
            t.IsPaused = Sys.B(a.Get("on"));
            return true;
        }

        internal static void SendTourPause(InspectorMenuTour m)
        {
            if (!Sys.Active || m == null) return;
            try
            {
                var item = m.InspectedEntity;
                long id = item != null ? GameIds.HostId(item) : 0;
                var t = id != 0 ? TourOf(id) : null;
                if (t == null) return;
                Sys.Op("tour.pause", "item", Sys.S(id), "on", Sys.S(t.IsPaused));
            }
            catch (Exception ex) { CoopPlugin.Error("tour pause intercept", ex); }
        }

        static bool ApplyVet(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            Entity animal;
            var room = GameIds.Room(Sys.L(a.Get("room")));
            if (!UiActions.Ent(a, "animal", out animal) || room == null) { refuse = "no such animal or vet room"; return false; }
            if (Sys.B(a.Get("w")))
            {
                ECWildlifeAnimal w;
                if (EM.TryGetComponentData<ECWildlifeAnimal>(animal, out w)) TerrariumUtils.RemoveAnimal(animal, w.WildlifeExhibitParent, true);
            }
            var e = new TPS.Game.GameEvent.WildlifeAnimal.SendAnimalToVetRoom();
            e.Animal = animal;
            e.Room = room;
            GameEv.Raise(e);
            return true;
        }

        internal static bool GateVet(InspectorMenuAnimal m, out bool nest)
        {
            nest = false;
            if (!Sys.Active || m == null) return true;
            try
            {
                RoomInstance room;
                if (!m.TryGetVetRoomWithMachine(out room) || room == null) return true;   // the game does nothing either
                long a = GameIds.HostIdOfEntity(m._animalEntity), r = GameIds.HostId(room);
                if (a == 0 || r == 0) return true;
                return Sys.RunOp(out nest, "vet.send", "animal", Sys.S(a), "room", Sys.S(r), "w", Sys.S((int)m._animalType == 2));
            }
            catch (Exception ex) { CoopPlugin.Error("vet room intercept", ex); return true; }
        }

        static bool ApplyDice(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            Entity e;
            var item = GameIds.Item(Sys.L(a.Get("item")));
            ECPExhibitDice d = null;
            if (item == null || item.Definition == null || !item.Definition.GetComponent<ECPExhibitDice>(out d) || d == null) { refuse = "no such dice"; return false; }
            e = item.Entity;
            d.Spin(ref e);   // the widget's own path: item definition -> GetComponent<ECPExhibitDice> -> Spin [asm]
            return true;
        }
    }

    // ==================================================================== patches

    [HarmonyPatch(typeof(InspectorMenuItem), nameof(InspectorMenuItem.OnToggleMaintenancePriority))]
    static class Hs_MaintItem
    {
        static bool Prefix(out bool __state) { __state = ClientRequests.Denied("item.maint"); return !__state; }   // batch 41c
        static void Postfix(InspectorMenuItem __instance, bool __state) { if (!__state) HandlerSync.SendMaint(__instance); }
    }

    [HarmonyPatch(typeof(InspectorMenuExhibit), nameof(InspectorMenuExhibit.OnToggleMaintenancePriority))]
    static class Hs_MaintExhibit
    {
        static bool Prefix(out bool __state) { __state = ClientRequests.Denied("item.maint"); return !__state; }   // batch 41c
        static void Postfix(InspectorMenuExhibit __instance, bool __state) { if (!__state) HandlerSync.SendMaint(__instance); }
    }

    [HarmonyPatch(typeof(InspectorMenuExhibitRide), nameof(InspectorMenuExhibitRide.OnToggleMaintenancePriority))]
    static class Hs_MaintRide
    {
        static bool Prefix(out bool __state) { __state = ClientRequests.Denied("item.maint"); return !__state; }   // batch 41c
        static void Postfix(InspectorMenuExhibitRide __instance, bool __state) { if (!__state) HandlerSync.SendMaint(__instance); }
    }

    [HarmonyPatch(typeof(InspectorMenuWildlife), nameof(InspectorMenuWildlife.OnToggleMaintenancePriority))]
    static class Hs_MaintWild
    {
        static bool Prefix(out bool __state) { __state = ClientRequests.Denied("item.maint"); return !__state; }   // batch 41c
        static void Postfix(InspectorMenuWildlife __instance, bool __state) { if (!__state) HandlerSync.SendMaint(__instance); }
    }

    /// <summary>Folded with InspectorMenuGhost.OnToggleMaintenancePriority (same code): both read InspectedEntity.</summary>
    [HarmonyPatch(typeof(InspectorMenuAngryBird), nameof(InspectorMenuAngryBird.OnToggleMaintenancePriority))]
    static class Hs_MaintBird
    {
        static bool Prefix(out bool __state) { __state = ClientRequests.Denied("item.maint"); return !__state; }   // batch 41c
        static void Postfix(InspectorMenu __instance, bool __state) { if (!__state) HandlerSync.SendMaint(__instance); }
    }

    [HarmonyPatch(typeof(InspectorMenuItem), nameof(InspectorMenuItem.OnToggleDonationCollect))]
    static class Hs_CollectItem
    {
        static bool Prefix(out bool __state) { __state = ClientRequests.Denied("item.collect"); return !__state; }   // batch 41c
        static void Postfix(InspectorMenuItem __instance, bool __state) { if (!__state) HandlerSync.SendCollect(__instance); }
    }

    [HarmonyPatch(typeof(InspectorMenuExhibit), nameof(InspectorMenuExhibit.OnToggleDonationCollect))]
    static class Hs_CollectExhibit
    {
        static bool Prefix(out bool __state) { __state = ClientRequests.Denied("item.collect"); return !__state; }   // batch 41c
        static void Postfix(InspectorMenuExhibit __instance, bool __state) { if (!__state) HandlerSync.SendCollect(__instance); }
    }

    [HarmonyPatch(typeof(InspectorMenuExhibitRide), nameof(InspectorMenuExhibitRide.OnToggleDonationCollect))]
    static class Hs_CollectRide
    {
        static bool Prefix(out bool __state) { __state = ClientRequests.Denied("item.collect"); return !__state; }   // batch 41c
        static void Postfix(InspectorMenuExhibitRide __instance, bool __state) { if (!__state) HandlerSync.SendCollect(__instance); }
    }

    [HarmonyPatch(typeof(WidgetStaffInRoom), nameof(WidgetStaffInRoom.AssignStaffToJob))]
    static class Hs_AssignRoom
    {
        static bool Prefix(StaffInstance staff, StaffJobInstance job, out bool __state) { return HandlerSync.GateAssign(staff, job, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(WidgetStaffPerformanceStage), nameof(WidgetStaffPerformanceStage.AssignStaffToJob))]
    static class Hs_AssignStage
    {
        static bool Prefix(StaffInstance staff, StaffJobInstance job, out bool __state) { return HandlerSync.GateAssign(staff, job, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(WidgetFullMaintenance), nameof(WidgetFullMaintenance.AssignStaffToJob))]
    static class Hs_AssignFullMaint
    {
        static bool Prefix(StaffInstance staff, StaffJobInstance job, out bool __state) { return HandlerSync.GateAssign(staff, job, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(WidgetStaffAtItem), nameof(WidgetStaffAtItem.AssignStaffToJob))]
    static class Hs_AssignAtItem
    {
        static bool Prefix(StaffInstance staff, StaffJobInstance job, out bool __state) { return HandlerSync.GateAssign(staff, job, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(WidgetStaffInRoom), nameof(WidgetStaffInRoom.UnassignJob))]
    static class Hs_UnassignRoom
    {
        static bool Prefix(StaffJobInstance job, out bool __state) { return HandlerSync.GateUnassign(job, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(WidgetStaffPerformanceStage), nameof(WidgetStaffPerformanceStage.UnassignJob))]
    static class Hs_UnassignStage
    {
        static bool Prefix(StaffJobInstance job, out bool __state) { return HandlerSync.GateUnassign(job, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(WidgetFullMaintenance), nameof(WidgetFullMaintenance.UnassignJob))]
    static class Hs_UnassignFullMaint
    {
        static bool Prefix(StaffJobInstance job, out bool __state) { return HandlerSync.GateUnassign(job, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(WidgetStaffAtItem), nameof(WidgetStaffAtItem.UnassignJob))]
    static class Hs_UnassignAtItem
    {
        static bool Prefix(StaffJobInstance job, out bool __state) { return HandlerSync.GateUnassign(job, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(LectureTopicMenu), nameof(LectureTopicMenu.OnSelectClicked))]
    static class Hs_Lecture
    {
        static bool Prefix(out bool __state) { __state = ClientRequests.Denied("lecture.topic"); return !__state; }   // batch 41c
        static void Postfix(LectureTopicMenu __instance, bool __state) { if (!__state) HandlerSync.SendLecture(__instance); }
    }

    [HarmonyPatch(typeof(InspectorMenuTour), nameof(InspectorMenuTour.OnTogglePause))]
    static class Hs_TourPause
    {
        static bool Prefix(out bool __state) { __state = ClientRequests.Denied("tour.pause"); return !__state; }   // batch 41c
        static void Postfix(InspectorMenuTour __instance, bool __state) { if (!__state) HandlerSync.SendTourPause(__instance); }
    }

    [HarmonyPatch(typeof(InspectorMenuAnimal), nameof(InspectorMenuAnimal.OnVetRoom))]
    static class Hs_Vet
    {
        static bool Prefix(InspectorMenuAnimal __instance, out bool __state) { return HandlerSync.GateVet(__instance, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(WidgetExhibitDice), nameof(WidgetExhibitDice.OnClickSpin))]
    static class Hs_DiceScope { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(ECPExhibitDice), nameof(ECPExhibitDice.Spin))]
    static class Hs_DiceGate
    {
        static bool Prefix(ref Entity entity, out bool __state) { return UiActions.Gate(out __state, "dice.spin", "item", UiActions.IdOf(entity)); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(WidgetPerformanceStageEmotionPermissions.__c__DisplayClass15_0), nameof(WidgetPerformanceStageEmotionPermissions.__c__DisplayClass15_0._UpdateEmotionsAvailable_b__0))]
    static class Hs_StageEmotion
    {
        static bool Prefix(out bool __state) { __state = ClientRequests.Denied("stage.emotion"); return !__state; }   // batch 41c
        static void Postfix(WidgetPerformanceStageEmotionPermissions.__c__DisplayClass15_0 __instance, bool __state) { if (!__state) HandlerSync.SendStageEmotion(__instance); }
    }

    [HarmonyPatch(typeof(WidgetPerformanceStageSelection), nameof(WidgetPerformanceStageSelection.ChangePerformance))]
    static class Hs_StagePerf
    {
        static bool Prefix(out bool __state) { __state = ClientRequests.Denied("stage.perf"); return !__state; }   // batch 41c
        static void Postfix(WidgetPerformanceStageSelection __instance, bool __state) { if (!__state) HandlerSync.SendStagePerf(__instance); }
    }
}
