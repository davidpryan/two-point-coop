using System;
using HarmonyLib;
using TPS.Core;
using TPS.Game;
using TPS.Game.UI;
using TwoPointCoop.Core.Coop;
using EM = TPS.Core.Entities.EntityManager;

namespace TpmCoop
{
    /// <summary>More menu handlers that write game state inline (third sweep). Each is a RunOp: a client asks, the host runs the
    /// game's own handler, and every copy then applies the same change.
    ///
    ///   enh.type: item, def. Picking an enhancer's type (InspectorPageEnhancerItemOverview.AssignEnhancerType, for enhancer
    ///   items) or a temple's type (WidgetExhibitTemple.AssignEnhancerType) [asm 0x29a7670 / 0x284d570]: both read
    ///   ECEnhancerObject from the item's entity, set TypeDefinition = def id and StatusEffect = def.StatusEffectID, write it back,
    ///   update the chooser widget and Raise Item/EnhancerTypeChanged {ItemEntity}. Apply does the same writes and raises the
    ///   event (EnhancerAmbientSpeakerManager listens). Get/Set/TryGetComponentData&lt;ECEnhancerObject&gt; are in the game
    ///   [annot usages]. Not live-tested.</summary>
    public static class HandlerSync3
    {
        public static void Register()
        {
            ActionRegistry.OnOp("enh.type", Sys.H(ApplyEnhancerType));
        }

        static bool ApplyEnhancerType(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var it = GameIds.Item(Sys.L(a.Get("item")));
            if (it == null) { if (replay) return true; refuse = "that enhancer is gone"; return false; }
            var def = GameIds.Def<EnhancerTypeDefinition>(Sys.L(a.Get("def")));
            if (def == null) { refuse = "unknown enhancer type " + a.Get("def"); return false; }
            var e = it.Entity;
            ECEnhancerObject x;
            if (!EM.TryGetComponentData<ECEnhancerObject>(e, out x)) { refuse = "that item is not an enhancer"; return false; }
            x.TypeDefinition = new EnhancerTypeDefinitionID(def.ID);
            x.StatusEffect = def.StatusEffectID;
            EM.SetComponentData(e, x);
            var ev = new TPS.Game.GameEvent.Item.EnhancerTypeChanged();
            ev.ItemEntity = e;
            GameEvents.Instance.Raise(ref ev);
            return true;
        }

        internal static bool GateEnhancerType(GameItemInstance item, EnhancerTypeDefinition def, out bool nest)
        {
            nest = false;
            if (!Sys.Active || item == null || def == null) return true;
            try
            {
                long id = GameIds.HostId(item);
                if (id == 0) return true;
                return Sys.RunOp(out nest, "enh.type", "item", Sys.S(id), "def", Sys.S(def.ID));
            }
            catch (Exception ex) { CoopPlugin.Error("enhancer type intercept", ex); return true; }
        }
    }

    [HarmonyPatch(typeof(InspectorPageEnhancerItemOverview), nameof(InspectorPageEnhancerItemOverview.AssignEnhancerType))]
    static class Hs3_EnhancerType
    {
        static bool Prefix(InspectorPageEnhancerItemOverview __instance, EnhancerTypeDefinition enhancerTypeDef, out bool __state)
        { return HandlerSync3.GateEnhancerType(__instance._itemInstance, enhancerTypeDef, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(WidgetExhibitTemple), nameof(WidgetExhibitTemple.AssignEnhancerType))]
    static class Hs3_TempleType
    {
        static bool Prefix(WidgetExhibitTemple __instance, EnhancerTypeDefinition enhancerTypeDef, out bool __state)
        { return HandlerSync3.GateEnhancerType(__instance._templeItem, enhancerTypeDef, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }
}
