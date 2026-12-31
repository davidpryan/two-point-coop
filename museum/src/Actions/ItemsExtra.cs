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
using EM = TPS.Core.Entities.EntityManager;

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
            int prop = BuildNet.I(a.Get(prefix + "prop"));
            if (!Sys.Ok<ETintColorProperty>(prop)) { Sys.Bad("tint property " + prop); return new Il2CppSystem.Nullable<ECItemTintColors>(); }   // batch 29a
            v.Property = (ETintColorProperty)prop;
            return new Il2CppSystem.Nullable<ECItemTintColors>(v);
        }

        /// <summary>Items.Describe: the cursor item's swatch and tint travel with a placement (args cust, thas/tc/tprop).</summary>
        public static void DescribeLook(GameItemInstance it, PlayerAction a)
        {
            try
            {
                var c = it.Customisation;
                if (c != null) a.Args["cust"] = BuildNet.S(c.ID);
                Il2CppSystem.Nullable<ECItemTintColors> t = null;
                try { t = it.TintColors; } catch (NullReferenceException) { }   // no tint: the interop's Nullable getter throws on a null result (live 2026-12-14)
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
                // run AL1: only an item that is being upgraded (its handlers read the upgrade's state)
                if (!UiActions.Has<ECItemUpgrade>(it.Entity) && !UpgradeAskedRecently(it)) { if (replay) return true; refuse = "that item is not being upgraded"; return false; }
                if (!replay)
                {
                    // Batch 30a: CancelUpgrade is queued too, so a second cancel in the same frame still sees ECItemUpgrade
                    if (Recent(_upgradeCancelled, it)) { CoopPlugin.Say("[coop] upgrade.cancel of item " + a.Get("item") + " refused: a cancel was just approved"); refuse = "that item is not being upgraded"; return false; }
                    _upgradeCancelled[BuildNet.Id(it)] = Sys.Now;
                }
                _upgradeAsked.Remove(BuildNet.Id(it));
                var e = new GameEvent.Item.CancelUpgrade();
                e.Item = it;
                GameEv.Raise(e);
                return true;
            }
            if (!replay)
            {
                // two players pressing upgrade on the same item: the second request would raise RequestUpgrade again (charged twice)
                if (UiActions.Has<ECItemUpgrade>(it.Entity)) { refuse = "that item is already being upgraded"; return false; }
                // Batch 30a: RequestUpgrade is queued (GameEv.Raise), so ECItemUpgrade is not there yet when the other player's request
                // is handled in the same frame (both press upgrade right after a barrier, conflicts)
                if (UpgradeAskedRecently(it)) { CoopPlugin.Say("[coop] upgrade of item " + a.Get("item") + " refused: an upgrade was just requested"); refuse = "that item is already being upgraded"; return false; }
                long cost = 0;
                try { var up = it.Definition == null ? null : it.Definition.GetNextUpgrade(it.UpgradeLevel); if (up == null) { refuse = "that item has no further upgrade"; return false; } cost = up.Cost; }
                catch (Exception) { }
                if (!Funds.Check(cost, "the upgrade", out refuse)) return false;
            }
            // marked on replays too: a cancel replayed in the same frame as its upgrade must not be skipped as "not being upgraded"
            _upgradeAsked[BuildNet.Id(it)] = Sys.Now; _upgradeCancelled.Remove(BuildNet.Id(it));
            var r = new GameEvent.Item.RequestUpgrade();
            r.Item = it;
            GameEv.Raise(r);
            return true;
        }

        /// <summary>Host: item (host id) -> when its upgrade was last approved. Covers the frames before the queued RequestUpgrade
        /// adds ECItemUpgrade; a cancel clears it.</summary>
        static readonly System.Collections.Generic.Dictionary<long, float> _upgradeAsked = new System.Collections.Generic.Dictionary<long, float>();
        static readonly System.Collections.Generic.Dictionary<long, float> _upgradeCancelled = new System.Collections.Generic.Dictionary<long, float>();

        /// <summary>Batch 33a: level load. Item ids repeat across levels and a cancel mark was only removed by a later upgrade.</summary>
        internal static void ResetLevel() { _upgradeAsked.Clear(); _upgradeCancelled.Clear(); }

        static bool UpgradeAskedRecently(GameItemInstance it) { return Recent(_upgradeAsked, it); }

        /// <summary>The host cancelled this upgrade in its own inspector: the approval no longer stands in for ECItemUpgrade, or a client's
        /// cancel already on its way raised CancelUpgrade on an item without one (run AL1's kind of native death).</summary>
        internal static void HostCancelled(long id) { _upgradeAsked.Remove(id); _upgradeCancelled[id] = Sys.Now; }

        static bool Recent(System.Collections.Generic.Dictionary<long, float> marks, GameItemInstance it)
        {
            float t; long id = BuildNet.Id(it);
            if (!marks.TryGetValue(id, out t)) return false;
            if (Sys.Now - t < 3f) return true;
            marks.Remove(id);
            return false;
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
                // Map, not GameIds.Rebind: an item's ECS entity keeps its old id (ECManagedEntityRef), so a re-keyed item would no
                // longer be found from its entity (Rebind's own contract)
                BuildNet.Map(newId, made.ID);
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
            if (!replay)
            {
                // batch 40a: the game builds the drawn piece segment by segment between the end points; the cursor stays on a plot
                float len = (pb - pa).magnitude;
                if (len > 4096f) { refuse = "that wall is too long"; CoopPlugin.Say("[coop] proc refused: end points " + len.ToString("0") + " units apart"); return false; }
                if (len > 512f) Geom.Warn("proc: end points " + len.ToString("0") + " units apart");
            }
            bool existed = it != null;
            if (it == null)
            {
                if (!replay && hostId != 0) { refuse = "no item " + hostId; return false; }
                var def = BuildNet.Def<GameItemDefinition>(BuildNet.L(a.Get("def")));
                if (def == null) { refuse = "unknown item definition " + a.Get("def"); return false; }
                bool procDef = false; try { procDef = def.IsProcedural; } catch (Exception) { }
                if (!procDef) { refuse = def.name + " is not a drawn item"; return false; }
                if (!replay && !Funds.Check(def.Cost, "that item", out refuse)) return false;
                using (GameIds.Pin(a)) it = CursorModePlaceProceduralItem.CreateGameItem(def, pa, false);
                if (it == null) { refuse = "the game could not create the item"; return false; }
                if (replay) BuildNet.Bind(hostId, it);   // maps a different id (no Rebind: the item's ECS entity keeps its id)
            }
            bool bought = it.HasBeenPurchased;
            // a repeat of a replay (the same drawn item, already placed here with the same end points) must not raise
            // Item/Place a second time
            bool repeat = false;
            if (replay && existed)
            {
                try
                {
                    var b0 = it.ProceduralBuilder;
                    repeat = it.AddedToWorld && it.IsRegistered && b0 != null
                        && (b0.PositionA - pa).sqrMagnitude < 1e-4f && (b0.PositionB - pb).sqrMagnitude < 1e-4f;
                }
                catch (Exception) { repeat = false; }
            }
            if (repeat) { ApplyLook(it, a); return true; }
            try
            {
                var b = it.ProceduralBuilder;
                if (b == null) { it.CreateProceduralBuilder(); b = it.ProceduralBuilder; }
                if (b != null) { b.SetEndPoints(pa, pb); b.Regenerate(); }
            }
            catch (Exception ex) { CoopPlugin.Error("proc: end points", ex); }
            // Run AX: the host died natively (0xC0000005) in the cursor's ProcessAndBroadcastItemPlacement for a client's drawn
            // item: that commit expects its own cursor mode's state, which a remote apply does not have. Use the plain add +
            // Item/Place path (what the commit's exception fallback did) for every apply.
            try { if (!it.AddedToWorld) it.AddToWorld(); if (!it.IsRegistered) it.Register(); Items.RaisePlace(it, null, new V3(0, 0, 0), 0f); }
            catch (Exception ex2) { CoopPlugin.Error("proc: place", ex2); }
            try { var pbf = it.ProceduralBuilder; if (pbf != null) pbf.FinalizeProceduralMesh(); } catch (Exception) { }
            if (!it.HasBeenPurchased)
            {
                if (!replay && !bought) BuildNet.Charge(it.Cost, FinanceManager.BudgetType.ItemsBuildExpense);
                it.HasBeenPurchased = true;
            }
            ApplyLook(it, a);
            if (!replay)
            {
                a.Args["item"] = GameIds.Str(it);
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
                a.Args["item"] = GameIds.Str(it);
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
                a.Args["item"] = GameIds.Str(it);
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
                a.Args["item"] = GameIds.Str(__instance);
                a.Args["cust"] = BuildNet.S(customisation == null ? 0 : customisation.ID);
                return !BuildNet.Request(a);
            }
            catch (Exception ex) { CoopPlugin.Error("ItemX_Cust", ex); return true; }
        }

        static void Postfix(GameItemInstance __instance, ItemCustomisation customisation, bool __state)
        {
            if (!__state) return;
            var a = BuildNet.Op("cust");
            a.Args["item"] = GameIds.Str(__instance);
            a.Args["cust"] = BuildNet.S(customisation == null ? 0 : customisation.ID);
            BuildNet.Report(a);
        }
    }

    // ---- intercepts: upgrades

    /// <summary>The three inspectors' upgrade toggle raises RequestUpgrade, or CancelUpgrade when the item already has an
    /// ECItemUpgrade [asm 0x29e2980], through RaiseImmediate; the listeners (FinanceManager.OnItemRequestUpgrade/OnItemCancelUpgrade)
    /// take ref-struct events, which break a native hook. Client: the toggle becomes a request and is skipped. Host: reported.</summary>
    static class UpgradeToggle
    {
        internal static bool Pre(GameItemInstance it, out long state)
        {
            state = 0;
            try
            {
                if (it == null) return true;
                bool cancel = EM.HasComponent<ECItemUpgrade>(it.Entity);
                if (BuildNet.HostCapture) { state = cancel ? -it.ID : it.ID; return true; }
                if (!BuildNet.ClientGate) return true;
                var a = BuildNet.Op(cancel ? "upgrade.cancel" : "upgrade");
                a.Args["item"] = GameIds.Str(it);
                return !BuildNet.Request(a);
            }
            catch (Exception ex) { CoopPlugin.Error("upgrade toggle", ex); return true; }
        }

        internal static void Post(long state)
        {
            if (state == 0) return;
            if (state < 0) ItemsExtra.HostCancelled(-state);
            var a = BuildNet.Op(state < 0 ? "upgrade.cancel" : "upgrade");
            a.Args["item"] = BuildNet.S(Math.Abs(state));
            BuildNet.Report(a);
        }
    }

    [HarmonyPatch(typeof(InspectorMenuItem), nameof(InspectorMenuItem.OnToggleUpgrade))]
    static class ItemX_UpgradeToggleItem
    {
        static bool Prefix(InspectorMenuItem __instance, out long __state) { return UpgradeToggle.Pre(__instance.Item, out __state); }
        static void Postfix(long __state) { UpgradeToggle.Post(__state); }
    }

    [HarmonyPatch(typeof(InspectorMenuExhibit), nameof(InspectorMenuExhibit.OnToggleUpgrade))]
    static class ItemX_UpgradeToggleExhibit
    {
        static bool Prefix(InspectorMenuExhibit __instance, out long __state) { return UpgradeToggle.Pre(__instance._item, out __state); }
        static void Postfix(long __state) { UpgradeToggle.Post(__state); }
    }

    [HarmonyPatch(typeof(InspectorMenuExhibitRide), nameof(InspectorMenuExhibitRide.OnToggleUpgrade))]
    static class ItemX_ToggleUpgradeRide
    {
        static bool Prefix(InspectorMenuExhibitRide __instance, out long __state) { return UpgradeToggle.Pre(__instance._item, out __state); }
        static void Postfix(long __state) { UpgradeToggle.Post(__state); }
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

    /// <summary>A finished upgrade: GameItemInstance.Upgrade raises UpgradeComplete (Old, New) [asm 0x3189a30]; the listeners take
    /// ref-struct events, which break a native hook, so the host reports from Upgrade itself. Upgrade may replace the item: the new
    /// one is found as ApplyUpgradeDone finds it (same place, id from the counter).</summary>
    [HarmonyPatch(typeof(GameItemInstance), nameof(GameItemInstance.Upgrade))]
    static class ItemX_UpgradeDone
    {
        public sealed class St { public long OldId, Before; public V3 Pos; }
        static void Prefix(GameItemInstance __instance, bool fromSave, out St __state)
        {
            __state = null;
            try
            {
                if (fromSave || !BuildNet.HostCapture) return;
                __state = new St { OldId = BuildNet.Id(__instance), Before = GameIds.Next, Pos = __instance.WorldPosition };
            }
            catch (Exception ex) { CoopPlugin.Error("ItemX_UpgradeDone", ex); }
        }
        static void Postfix(GameItemInstance __instance, int upgradeLevel, St __state)
        {
            if (__state == null) return;
            try
            {
                GameItemInstance made = null;
                if (TPS.Core.Entities.ManagedEntity.Exists(__instance) && __instance.AddedToWorld) made = __instance;
                else
                    foreach (var it in BuildNet.All<GameItemInstance>())
                        if (it.ID >= __state.Before && (it.WorldPosition - __state.Pos).sqrMagnitude < 0.01f && (made == null || it.ID < made.ID)) made = it;
                long newId = made != null ? BuildNet.Id(made) : __state.OldId;
                var a = BuildNet.Op("upgrade.done");
                a.Args["old"] = BuildNet.S(__state.OldId);
                a.Args["new"] = BuildNet.S(newId);
                a.Args["lvl"] = BuildNet.S(made != null ? made.UpgradeLevel : upgradeLevel);
                if (newId != __state.OldId) a.Args[GameIds.ArgKey] = BuildNet.S(newId);   // a replacement item: replay draws the host's id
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
                if (existing) a.Args["item"] = GameIds.Str(itemInstance);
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
                a.Args["item"] = GameIds.Str(__state);
                a.Args[GameIds.ArgKey] = BuildNet.S(__state.ID);
                ItemsExtra.DescribeProc(__state, a);
                BuildNet.Report(a);
            }
            catch (Exception ex) { CoopPlugin.Error("ItemX_ProcCommit.Postfix", ex); }
        }
    }
}
