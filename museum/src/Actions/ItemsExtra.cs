extern alias unitycore;
using System;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TPS.Core;
using TPS.Game;
using TPS.Game.UI;
using GameEvent = TPS.Game.GameEvent;
using TwoPointCoop.Core.Coop;
using Color = unitycore::UnityEngine.Color;
using V3 = unitycore::UnityEngine.Vector3;

namespace TpmCoop
{
    /// <summary>Item extras: tint colours, customisation swatches, upgrades and procedural (drawn) items.
    ///
    /// Actions (GameSpecific ops; item = GameItemInstance.ID):
    ///  * op=tint item has=0|1 c=r,g,b,a prop=&lt;ETintColorProperty&gt;   inspector colour-picker closures -> GameItemInstance.SetTintColors [asm]
    ///  * op=cust item cust=&lt;ItemCustomisation.ID, 0 = none&gt;            GameItemInstance.SetCustomisation(ItemCustomisation) [IL]
    ///  * op=upgrade item / op=upgrade.cancel item                       GameEvent/Item/RequestUpgrade, CancelUpgrade raised
    ///    through GameEvents (FinanceManager and StaffWorkSchedule listen) [IL names; guess: those two listeners are what the
    ///    request does]
    ///  * op=upgrade.done old new lvl                                     host's UpgradeComplete; clients call
    ///    GameItemInstance.Upgrade(lvl, false) and re-key the result to the host's id [guess]
    ///  * op=proc item def a=x,y,z b=x,y,z rot                           procedural item (walls, fences drawn as lines):
    ///    CursorModePlaceProceduralItem.CreateGameItem + GameItemProceduralBuilder.SetEndPoints + ProcessAndBroadcastItemPlacement
    ///    [IL names; guess: that is the cursor's commit]
    /// Placing an item also carries its tint and swatch (Items.Describe calls <see cref="DescribeLook"/>), because a player can
    /// pick both on the cursor before placing.
    ///
    /// Only placed items count (HasBeenPurchased and AddedToWorld): cursor and blueprint items are local previews.
    /// Upgrade work is done by staff (ECS AI, not synced), so clients never queue the upgrade job themselves
    /// (StaffWorkSchedule.AddUpgradeJob is skipped on a client); the host's completion is replayed instead.</summary>
    public static class ItemsExtra
    {
        internal static string EchoKey(string op, long localItemId) { return op + ":" + localItemId.ToString(System.Globalization.CultureInfo.InvariantCulture); }

        public static void Register()
        {
            ActionRegistry.OnOp("tint", ApplyTint);
            ActionRegistry.OnOp("cust", ApplyCust);
            ActionRegistry.OnOp("upgrade", ApplyUpgrade);
            ActionRegistry.OnOp("upgrade.cancel", ApplyUpgrade);
            ActionRegistry.OnOp("upgrade.done", ApplyUpgradeDone);
            ActionRegistry.OnOp("proc", ApplyProc);
        }

        internal static bool Placed(GameItemInstance it)
        {
            try { return it != null && it.HasBeenPurchased && it.AddedToWorld && !Items.InRoomBuild(); }
            catch (Exception) { return false; }
        }

        // ---- look (tint + swatch)

        public static void DescribeTint(Il2CppSystem.Nullable<ECItemTintColors> t, PlayerAction a)
        {
            bool has = t != null && t.HasValue;
            a.Args["has"] = has ? "1" : "0";
            if (!has) return;
            var v = t.Value;
            a.Args["c"] = BuildNet.F(v.Color.r) + "," + BuildNet.F(v.Color.g) + "," + BuildNet.F(v.Color.b) + "," + BuildNet.F(v.Color.a);
            a.Args["prop"] = BuildNet.S((int)v.Property);
        }

        static Il2CppSystem.Nullable<ECItemTintColors> TintFrom(PlayerAction a, string prefix = "")
        {
            if (a.Get(prefix + "has") != "1") return new Il2CppSystem.Nullable<ECItemTintColors>();
            var p = a.Get(prefix + "c").Split(',');
            var v = new ECItemTintColors();
            v.Color = new Color(p.Length > 0 ? BuildNet.Fl(p[0]) : 1f, p.Length > 1 ? BuildNet.Fl(p[1]) : 1f, p.Length > 2 ? BuildNet.Fl(p[2]) : 1f, p.Length > 3 ? BuildNet.Fl(p[3]) : 1f);
            v.Property = (ETintColorProperty)BuildNet.I(a.Get(prefix + "prop"));
            return new Il2CppSystem.Nullable<ECItemTintColors>(v);
        }

        /// <summary>Items.Describe: the cursor item's swatch and tint travel with a placement (args cust, thas/tc/tprop).</summary>
        public static void DescribeLook(GameItemInstance it, PlayerAction a)
        {
            try
            {
                var c = it.Customisation;
                if (c != null) a.Args["cust"] = BuildNet.S(c.ID);
                var t = it.TintColors;
                if (t != null && t.HasValue)
                {
                    var tmp = new PlayerAction();
                    DescribeTint(t, tmp);
                    a.Args["thas"] = "1"; a.Args["tc"] = tmp.Get("c"); a.Args["tprop"] = tmp.Get("prop");
                }
            }
            catch (Exception ex) { CoopPlugin.Error("describe look", ex); }
        }

        /// <summary>After a placement replay or a host apply: give the item the swatch and tint of the action.</summary>
        public static void ApplyLook(GameItemInstance it, PlayerAction a)
        {
            if (it == null) return;
            try
            {
                long cid = BuildNet.L(a.Get("cust"));
                if (cid != 0 && (it.Customisation == null || it.Customisation.ID != cid))
                {
                    var c = BuildNet.Def<ItemCustomisation>(cid);
                    if (c != null) it.SetCustomisation(c);
                }
                if (a.Get("thas") == "1") it.SetTintColors(TintFrom(a, "t"));
            }
            catch (Exception ex) { CoopPlugin.Error("apply look", ex); }
        }

        static bool ApplyTint(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            var it = BuildNet.Item(BuildNet.L(a.Get("item")));
            if (it == null) { if (replay) return true; refuse = "no item " + a.Get("item"); return false; }
            it.SetTintColors(TintFrom(a));
            return true;
        }

        static bool ApplyCust(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            var it = BuildNet.Item(BuildNet.L(a.Get("item")));
            if (it == null) { if (replay) return true; refuse = "no item " + a.Get("item"); return false; }
            long cid = BuildNet.L(a.Get("cust"));
            ItemCustomisation c = null;
            if (cid != 0)
            {
                c = BuildNet.Def<ItemCustomisation>(cid);
                if (c == null) { if (replay) return true; refuse = "unknown customisation " + cid; return false; }
            }
            it.SetCustomisation(c);
            return true;
        }

        // ---- upgrades

        static bool ApplyUpgrade(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            var it = BuildNet.Item(BuildNet.L(a.Get("item")));
            if (it == null) { if (replay) return true; refuse = "no item " + a.Get("item"); return false; }
            bool cancel = a.Get("op") == "upgrade.cancel";
            if (cancel)
            {
                var e = new GameEvent.Item.CancelUpgrade();
                e.Item = it;
                Echo.Expect(ItemsExtra.EchoKey("upgrade.cancel", it.ID));   // Raise is deferred: its listener runs after Applying (Sys.Echo)
                GameEvents.Instance.Raise(ref e);
                return true;
            }
            if (!replay)
            {
                long cost = 0;
                try { var up = it.Definition == null ? null : it.Definition.GetNextUpgrade(it.UpgradeLevel); if (up == null) { refuse = "that item has no further upgrade"; return false; } cost = up.Cost; }
                catch (Exception) { }
                if (!Funds.Check(cost, "the upgrade", out refuse)) return false;
            }
            var r = new GameEvent.Item.RequestUpgrade();
            r.Item = it;
            Echo.Expect(ItemsExtra.EchoKey("upgrade", it.ID));   // Raise is deferred: its listener runs after Applying (Sys.Echo)
            GameEvents.Instance.Raise(ref r);
            return true;
        }

        static bool ApplyUpgradeDone(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            if (!replay) { refuse = "upgrades are finished by the host's staff"; return false; }
            long oldId = BuildNet.L(a.Get("old")), newId = BuildNet.L(a.Get("new"));
            int lvl = BuildNet.I(a.Get("lvl"));
            var done = BuildNet.Item(newId);
            if (done != null && done.UpgradeLevel >= lvl) return true;
            var old = BuildNet.Item(oldId);
            if (old == null) { CoopPlugin.Say("[coop] upgrade: item " + oldId + " not here, skipped"); return true; }
            V3 wp = old.WorldPosition;
            long before = GameIds.Next;
            using (GameIds.Pin(a)) old.Upgrade(lvl, false);
            // in place, or replaced by a new item (UpgradeComplete has Old and New) [guess]: make sure the host's new id names it
            GameItemInstance made = null;
            if (TPS.Core.Entities.ManagedEntity.Exists(old) && old.AddedToWorld) made = old;
            else
            {
                foreach (var it in BuildNet.All<GameItemInstance>())
                    if (it.ID >= before && (it.WorldPosition - wp).sqrMagnitude < 0.01f && (made == null || it.ID < made.ID)) made = it;
            }
            if (made != null && newId != 0 && made.ID != newId && BuildNet.Local(newId) != made.ID)
            {
                if (!GameIds.Rebind(made, newId)) BuildNet.Map(newId, made.ID);
            }
            return true;
        }

        // ---- procedural items

        internal static void DescribeProc(GameItemInstance it, PlayerAction a)
        {
            a.Args["def"] = BuildNet.S(BuildNet.DefId(it.Definition));
            a.Args["area"] = BuildNet.S(BuildNet.Id(it.FloorArea));
            a.Args["rot"] = BuildNet.F(it.LocalRotation);
            a.Args["wp"] = BuildNet.V(it.WorldPosition);
            var pb = it.ProceduralBuilder;
            if (pb != null) { a.Args["a"] = BuildNet.V(pb.PositionA); a.Args["b"] = BuildNet.V(pb.PositionB); }
            DescribeLook(it, a);
        }

        static bool ApplyProc(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            long hostId = BuildNet.L(a.Get("item"));
            var it = hostId != 0 ? BuildNet.Item(hostId) : null;
            V3 pa = BuildNet.V(a.Get("a")), pb = BuildNet.V(a.Get("b"));
            if (it == null)
            {
                if (!replay && hostId != 0) { refuse = "no item " + hostId; return false; }
                var def = BuildNet.Def<GameItemDefinition>(BuildNet.L(a.Get("def")));
                if (def == null) { refuse = "unknown item definition " + a.Get("def"); return false; }
                if (!replay && !Funds.Check(def.Cost, "that item", out refuse)) return false;
                using (GameIds.Pin(a)) it = CursorModePlaceProceduralItem.CreateGameItem(def, pa, false);
                if (it == null) { refuse = "the game could not create the item"; return false; }
                if (replay && hostId != 0 && it.ID != hostId && !GameIds.Rebind(it, hostId)) BuildNet.Map(hostId, it.ID);
                if (replay) BuildNet.Bind(hostId, it);
            }
            bool bought = it.HasBeenPurchased;
            try
            {
                var b = it.ProceduralBuilder;
                if (b == null) { it.CreateProceduralBuilder(); b = it.ProceduralBuilder; }
                if (b != null) { b.SetEndPoints(pa, pb); b.Regenerate(); }
            }
            catch (Exception ex) { CoopPlugin.Error("proc: end points", ex); }
            try
            {
                var nav = new Il2CppReferenceArray<Il2CppSystem.Collections.Generic.List<unitycore::UnityEngine.GameObject>>(1);
                nav[0] = new Il2CppSystem.Collections.Generic.List<unitycore::UnityEngine.GameObject>();
                CursorModePlaceProceduralItem.ProcessAndBroadcastItemPlacement(it, nav, 0);
            }
            catch (Exception ex)
            {
                CoopPlugin.Error("proc: commit (falling back to add + Item/Place)", ex);
                try { if (!it.AddedToWorld) it.AddToWorld(); if (!it.IsRegistered) it.Register(); Items.RaisePlace(it, null, new V3(0, 0, 0), 0f); }
                catch (Exception ex2) { CoopPlugin.Error("proc: fallback", ex2); }
            }
            try { var pbf = it.ProceduralBuilder; if (pbf != null) pbf.FinalizeProceduralMesh(); } catch (Exception) { }
            if (!it.HasBeenPurchased)
            {
                if (!replay && !bought) BuildNet.Charge(it.Cost, FinanceManager.BudgetType.ItemsBuildExpense);
                it.HasBeenPurchased = true;
            }
            ApplyLook(it, a);
            if (!replay)
            {
                a.Args["item"] = BuildNet.S(it.ID);
                a.Args[GameIds.ArgKey] = BuildNet.S(it.ID);
                DescribeProc(it, a);
            }
            return true;
        }

        internal static int ProcCancelPending;
    }

    // ---- intercepts: tint, swatch

    /// <summary>Tint changes from the inspectors' colour pickers. GameItemInstance.SetTintColors is no longer hooked: its
    /// Nullable&lt;ECItemTintColors&gt; parameter breaks the native trampoline (live PC test). Its callers outside loads and the
    /// placement cursor are the eight inspector closures below (riprefs), which take the colours by value and call
    /// item.SetTintColors(colours). The cursor's own tint travels with the placement (Items.Describe).</summary>
    static class TintGate
    {
        internal static bool Pre(GameItemInstance it, ECItemTintColors c, out bool report)
        {
            report = false;
            try
            {
                if (it == null || !ItemsExtra.Placed(it)) return true;
                if (BuildNet.HostCapture) { report = true; return true; }
                if (!BuildNet.ClientGate) return true;
                var a = BuildNet.Op("tint");
                a.Args["item"] = BuildNet.S(it.ID);
                ItemsExtra.DescribeTint(new Il2CppSystem.Nullable<ECItemTintColors>(c), a);
                return !BuildNet.Request(a);
            }
            catch (Exception ex) { CoopPlugin.Error("tint gate", ex); return true; }
        }

        internal static void Post(GameItemInstance it, ECItemTintColors c, bool report)
        {
            if (!report || it == null) return;
            try
            {
                var a = BuildNet.Op("tint");
                a.Args["item"] = BuildNet.S(it.ID);
                ItemsExtra.DescribeTint(new Il2CppSystem.Nullable<ECItemTintColors>(c), a);
                BuildNet.Report(a);
            }
            catch (Exception ex) { CoopPlugin.Error("tint report", ex); }
        }
    }

    [HarmonyPatch(typeof(InspectorMenuEnhancerItem), nameof(InspectorMenuEnhancerItem._OnShowColorPickerMenu_b__35_0))]
    static class ItemX_Tint_EnhancerItem
    {
        static bool Prefix(InspectorMenuEnhancerItem __instance, ECItemTintColors newColors, out bool __state) { return TintGate.Pre(__instance.Item, newColors, out __state); }
        static void Postfix(InspectorMenuEnhancerItem __instance, ECItemTintColors newColors, bool __state) { TintGate.Post(__instance.Item, newColors, __state); }
    }

    [HarmonyPatch(typeof(InspectorMenuExhibit), nameof(InspectorMenuExhibit._OnShowColorPickerMenu_b__77_0))]
    static class ItemX_Tint_Exhibit
    {
        static bool Prefix(InspectorMenuExhibit __instance, ECItemTintColors newColors, out bool __state) { return TintGate.Pre(__instance._item, newColors, out __state); }
        static void Postfix(InspectorMenuExhibit __instance, ECItemTintColors newColors, bool __state) { TintGate.Post(__instance._item, newColors, __state); }
    }

    [HarmonyPatch(typeof(InspectorMenuExhibitRide), nameof(InspectorMenuExhibitRide._OnShowColorPickerMenu_b__86_0))]
    static class ItemX_Tint_ExhibitRide
    {
        static bool Prefix(InspectorMenuExhibitRide __instance, ECItemTintColors newColors, out bool __state) { return TintGate.Pre(__instance._item, newColors, out __state); }
        static void Postfix(InspectorMenuExhibitRide __instance, ECItemTintColors newColors, bool __state) { TintGate.Post(__instance._item, newColors, __state); }
    }

    [HarmonyPatch(typeof(InspectorMenuItem), nameof(InspectorMenuItem._OnShowColorPickerMenu_b__73_0))]
    static class ItemX_Tint_Item
    {
        static bool Prefix(InspectorMenuItem __instance, ECItemTintColors newColors, out bool __state) { return TintGate.Pre(__instance.Item, newColors, out __state); }
        static void Postfix(InspectorMenuItem __instance, ECItemTintColors newColors, bool __state) { TintGate.Post(__instance.Item, newColors, __state); }
    }

    [HarmonyPatch(typeof(InspectorMenuPerformanceStage), nameof(InspectorMenuPerformanceStage._OnShowColorPickerMenu_b__38_0))]
    static class ItemX_Tint_PerformanceStage
    {
        static bool Prefix(InspectorMenuPerformanceStage __instance, ECItemTintColors newColors, out bool __state) { return TintGate.Pre(__instance.Item, newColors, out __state); }
        static void Postfix(InspectorMenuPerformanceStage __instance, ECItemTintColors newColors, bool __state) { TintGate.Post(__instance.Item, newColors, __state); }
    }

    [HarmonyPatch(typeof(InspectorMenuEntertainerTour), nameof(InspectorMenuEntertainerTour._OnShowColorPickerMenu_b__45_0))]
    static class ItemX_Tint_EntertainerTour
    {
        static bool Prefix(InspectorMenuEntertainerTour __instance, ECItemTintColors newColors, out bool __state) { return TintGate.Pre(__instance.Item, newColors, out __state); }
        static void Postfix(InspectorMenuEntertainerTour __instance, ECItemTintColors newColors, bool __state) { TintGate.Post(__instance.Item, newColors, __state); }
    }

    [HarmonyPatch(typeof(InspectorMenuTour), nameof(InspectorMenuTour._OnShowColorPickerMenu_b__42_0))]
    static class ItemX_Tint_Tour
    {
        static bool Prefix(InspectorMenuTour __instance, ECItemTintColors newColors, out bool __state) { return TintGate.Pre(__instance.Item, newColors, out __state); }
        static void Postfix(InspectorMenuTour __instance, ECItemTintColors newColors, bool __state) { TintGate.Post(__instance.Item, newColors, __state); }
    }

    [HarmonyPatch(typeof(InspectorMenuWildlife), nameof(InspectorMenuWildlife._OnShowColorPickerMenu_b__45_0))]
    static class ItemX_Tint_Wildlife
    {
        static bool Prefix(InspectorMenuWildlife __instance, ECItemTintColors newColors, out bool __state) { return TintGate.Pre(__instance._item, newColors, out __state); }
        static void Postfix(InspectorMenuWildlife __instance, ECItemTintColors newColors, bool __state) { TintGate.Post(__instance._item, newColors, __state); }
    }

    [HarmonyPatch(typeof(GameItemInstance), nameof(GameItemInstance.SetCustomisation))]
    static class ItemX_Cust
    {
        static bool Prefix(GameItemInstance __instance, ItemCustomisation customisation, out bool __state)
        {
            __state = false;
            try
            {
                if (!ItemsExtra.Placed(__instance)) return true;
                if (BuildNet.HostCapture) { __state = true; return true; }
                if (!BuildNet.ClientGate) return true;
                var a = BuildNet.Op("cust");
                a.Args["item"] = BuildNet.S(__instance.ID);
                a.Args["cust"] = BuildNet.S(customisation == null ? 0 : customisation.ID);
                return !BuildNet.Request(a);
            }
            catch (Exception ex) { CoopPlugin.Error("ItemX_Cust", ex); return true; }
        }

        static void Postfix(GameItemInstance __instance, ItemCustomisation customisation, bool __state)
        {
            if (!__state) return;
            var a = BuildNet.Op("cust");
            a.Args["item"] = BuildNet.S(__instance.ID);
            a.Args["cust"] = BuildNet.S(customisation == null ? 0 : customisation.ID);
            BuildNet.Report(a);
        }
    }

    // ---- intercepts: upgrades

    /// <summary>The upgrade request's money side. Client: becomes a request, nothing is charged here. Host: reported.</summary>
    [HarmonyPatch(typeof(FinanceManager), nameof(FinanceManager.OnItemRequestUpgrade))]
    static class ItemX_RequestUpgrade
    {
        static bool Prefix(ref GameEvent.Item.RequestUpgrade e, out long __state)
        {
            __state = 0;
            try
            {
                var it = e == null ? null : e.Item;
                if (it == null) return true;
                if (Echo.Take(ItemsExtra.EchoKey("upgrade", it.ID))) return true;   // our own replay's event: run, do not capture
                if (BuildNet.HostCapture) { __state = it.ID; return true; }
                if (!BuildNet.ClientGate) return true;
                var a = BuildNet.Op("upgrade");
                a.Args["item"] = BuildNet.S(it.ID);
                return !BuildNet.Request(a);
            }
            catch (Exception ex) { CoopPlugin.Error("ItemX_RequestUpgrade", ex); return true; }
        }

        static void Postfix(long __state)
        {
            if (__state == 0) return;
            var a = BuildNet.Op("upgrade");
            a.Args["item"] = BuildNet.S(__state);
            BuildNet.Report(a);
        }
    }

    [HarmonyPatch(typeof(FinanceManager), nameof(FinanceManager.OnItemCancelUpgrade))]
    static class ItemX_CancelUpgrade
    {
        static bool Prefix(ref GameEvent.Item.CancelUpgrade e, out long __state)
        {
            __state = 0;
            try
            {
                var it = e == null ? null : e.Item;
                if (it == null) return true;
                if (Echo.Take(ItemsExtra.EchoKey("upgrade.cancel", it.ID))) return true;   // our own replay's event: run, do not capture
                if (BuildNet.HostCapture) { __state = it.ID; return true; }
                if (!BuildNet.ClientGate) return true;
                var a = BuildNet.Op("upgrade.cancel");
                a.Args["item"] = BuildNet.S(it.ID);
                return !BuildNet.Request(a);
            }
            catch (Exception ex) { CoopPlugin.Error("ItemX_CancelUpgrade", ex); return true; }
        }

        static void Postfix(long __state)
        {
            if (__state == 0) return;
            var a = BuildNet.Op("upgrade.cancel");
            a.Args["item"] = BuildNet.S(__state);
            BuildNet.Report(a);
        }
    }

    /// <summary>Clients never queue upgrade work for their own (unsynced) staff: the host's staff do it and the result is
    /// replayed (op=upgrade.done).</summary>
    [HarmonyPatch(typeof(StaffWorkSchedule), nameof(StaffWorkSchedule.AddUpgradeJob))]
    static class ItemX_NoClientUpgradeJob
    {
        static bool Prefix()
        {
            try { return !(Runner.IsClient && Runner.Session != null && MuseumBridge.Instance != null && MuseumBridge.Instance.InLevel); }
            catch (Exception) { return true; }
        }
    }

    // DonationsTracker, not StaffWorkSchedule: StaffWorkSchedule.OnUpgradeComplete shares native code with OnCancelUpgrade
    // (museum/tools/patchcheck), so the postfix would read a Cancel event as UpgradeComplete. [guess: DonationsTracker is subscribed in every level]
    [HarmonyPatch(typeof(DonationsTracker), nameof(DonationsTracker.OnUpgradeComplete))]
    static class ItemX_UpgradeDone
    {
        static void Postfix(ref GameEvent.Item.UpgradeComplete e)
        {
            try
            {
                if (!BuildNet.HostCapture || e == null) return;
                var a = BuildNet.Op("upgrade.done");
                long oldId = BuildNet.Id(e.OldItem), newId = BuildNet.Id(e.NewItem ?? e.OldItem);
                a.Args["old"] = BuildNet.S(oldId);
                a.Args["new"] = BuildNet.S(newId);
                a.Args["lvl"] = BuildNet.S(e.NewItem != null ? e.NewItem.UpgradeLevel : e.OldItem != null ? e.OldItem.UpgradeLevel : 0);
                if (newId != oldId) a.Args[GameIds.ArgKey] = BuildNet.S(newId);   // a replacement item: replay draws the host's id
                BuildNet.Report(a);
            }
            catch (Exception ex) { CoopPlugin.Error("ItemX_UpgradeDone", ex); }
        }
    }

    // ---- intercepts: procedural items

    /// <summary>The procedural cursor's commit (new, moved or re-drawn item; once per item, perimeter mode commits several).
    /// Client: request and drop the local placement. Host: report.</summary>
    [HarmonyPatch(typeof(CursorModePlaceProceduralItem), nameof(CursorModePlaceProceduralItem.ProcessAndBroadcastItemPlacement))]
    static class ItemX_ProcCommit
    {
        static bool Prefix(GameItemInstance itemInstance, out GameItemInstance __state)
        {
            __state = null;
            try
            {
                if (itemInstance == null || Items.InRoomBuild()) return true;
                if (BuildNet.HostCapture) { __state = itemInstance; return true; }
                if (!BuildNet.ClientGate) return true;
                var a = BuildNet.Op("proc");
                bool existing = itemInstance.HasBeenPurchased;
                if (existing) a.Args["item"] = BuildNet.S(itemInstance.ID);
                ItemsExtra.DescribeProc(itemInstance, a);
                if (!BuildNet.Request(a)) return true;
                if (ItemsExtra.ProcCancelPending++ == 0)
                    BuildNet.Later(() => { ItemsExtra.ProcCancelPending = 0; try { BuildLogic.CancelPlacement(); } catch (Exception ex) { CoopPlugin.Error("proc: cancel", ex); } });
                return false;
            }
            catch (Exception ex) { CoopPlugin.Error("ItemX_ProcCommit", ex); return true; }
        }

        static void Postfix(GameItemInstance __state)
        {
            if (__state == null) return;
            try
            {
                var a = BuildNet.Op("proc");
                a.Args["item"] = BuildNet.S(__state.ID);
                a.Args[GameIds.ArgKey] = BuildNet.S(__state.ID);
                ItemsExtra.DescribeProc(__state, a);
                BuildNet.Report(a);
            }
            catch (Exception ex) { CoopPlugin.Error("ItemX_ProcCommit.Postfix", ex); }
        }
    }
}
