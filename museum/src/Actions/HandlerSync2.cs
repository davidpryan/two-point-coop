using System;
using HarmonyLib;
using TPS.Game;
using TPS.Game.UI;
using TwoPointCoop.Core.Coop;
using EM = TPS.Core.Entities.EntityManager;
using Entity = Unity.Entities.Entity;

namespace TpmCoop
{
    /// <summary>Second machine-code sweep (batch 6): menu handlers that write ECS data or raise game events inline.
    ///   temple.act: item          WidgetExhibitTemple.OnClickActivate [asm 0x284dd90]: if Metagame devotion &gt;= ECPTemple.DevotionCost,
    ///                              ECTemple {DisableTime = GameTime.time + ECPTemple.Lifetime, Enabled = true}, ModifyDevotion(-cost),
    ///                              RaiseImmediate Item/TempleActiveStatusChanged {TempleEntity, ActiveStatus = true}. A client asks the
    ///                              host, which spends its own devotion (host's career wins); every copy then sets the component and
    ///                              raises the event. A native host click is sent once the component shows it worked.
    ///   item.archetype: item, arch WidgetSelectGuestArchetype closure _Set_b__1 [asm 0x2875970]: SetComponentData&lt;ECSelectGuestArchetype&gt;.
    ///   animal.remove: animal, t  InspectorMenuAnimal._Awake_b__32_0 [asm 0x29af160], the remove-animal confirm: by _animalType raises
    ///                              Fish/Remove (0), HabitatAnimal/Remove (1) or TerrariumAnimal/RemoveFromTerrarium (2). Host runs it.
    ///   guest.reveal: guest       InspectorMenuGuest.OnRevealThief [asm 0x29cf610]: for each member of _guest.Group.Members, ECGuest.HasBeenRevealed
    ///                              = true, Modifiers.AddStatusEffectWithDuration(LevelState.Config.StatusEffectRevealThief, null, -1), and
    ///                              if ECGuest.CriminalSetup.OriginalResolveValue != 0 raise Guest/PlayerRevealCriminal. Guests are the
    ///                              host's, so a client's click is run there; copies that have the guest repeat it.</summary>
    public static class HandlerSync2
    {
        public static void Register()
        {
            ActionRegistry.OnOp("temple.act", Sys.H(ApplyTemple));
            ActionRegistry.OnOp("item.archetype", Sys.H(ApplyArchetype));
            ActionRegistry.OnOp("animal.remove", Sys.H(ApplyAnimalRemove));
            ActionRegistry.OnOp("guest.reveal", Sys.H(ApplyReveal));
        }

        // ---- temple

        static bool ApplyTemple(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var item = GameIds.Item(Sys.L(a.Get("item")));
            ECPTemple p = null;
            if (item == null || item.Definition == null || !item.Definition.GetComponent<ECPTemple>(out p) || p == null) { refuse = "no such temple"; return false; }
            var e = item.Entity;
            ECTemple t;
            if (!EM.TryGetComponentData<ECTemple>(e, out t)) { refuse = "not a temple"; return false; }
            if (!replay)
            {
                // host, asked by a client: the host's career pays
                var mg = Metagame.Instance;
                if (t.Enabled) { refuse = "temple already active"; return false; }
                if (mg == null || !mg.CanAffordDevotion(p.DevotionCost)) { refuse = "not enough devotion"; return false; }
                mg.ModifyDevotion(-p.DevotionCost);
            }
            else if (t.Enabled) return true;   // already on here (our own echo or a repeat)
            t.Enabled = true;
            t.DisableTime = GameTime.time + p.Lifetime;
            EM.SetComponentData<ECTemple>(e, t);
            var ev = new TPS.Game.GameEvent.Item.TempleActiveStatusChanged();
            ev.TempleEntity = e;
            ev.ActiveStatus = true;
            TPS.Core.GameEvents.Instance.RaiseImmediate(ref ev);
            return true;
        }

        static bool TempleOn(GameItemInstance item)
        {
            ECTemple t;
            return item != null && EM.TryGetComponentData<ECTemple>(item.Entity, out t) && t.Enabled;
        }

        /// <summary>Prefix: a client sends the request and skips its own run; the host runs natively and remembers the state before.</summary>
        internal static bool GateTemple(WidgetExhibitTemple w, out bool before)
        {
            before = true;
            if (!Sys.Active || w == null) return true;
            try
            {
                var item = w._templeItem;
                long id = item != null ? GameIds.HostId(item) : 0;
                if (id == 0) return true;
                if (Runner.IsHost) { before = TempleOn(item); return true; }
                return !Sys.Op("temple.act", "item", Sys.S(id));
            }
            catch (Exception ex) { CoopPlugin.Error("temple intercept", ex); return true; }
        }

        internal static void SendTemple(WidgetExhibitTemple w, bool before)
        {
            if (before || !Sys.Active || !Runner.IsHost || w == null) return;
            try
            {
                var item = w._templeItem;
                long id = item != null ? GameIds.HostId(item) : 0;
                if (id != 0 && TempleOn(item)) Sys.Op("temple.act", "item", Sys.S(id));
            }
            catch (Exception ex) { CoopPlugin.Error("temple send", ex); }
        }

        // ---- guest archetype selector

        static bool ApplyArchetype(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var item = GameIds.Item(Sys.L(a.Get("item")));
            if (item == null || item.Definition == null) { refuse = "no such item"; return false; }
            var s = new ECSelectGuestArchetype();   // one field; only SetComponentData of this type is in the game's code
            s.Archetype = new GuestArchetypeDefinitionID(Sys.L(a.Get("arch")));
            EM.SetComponentData<ECSelectGuestArchetype>(item.Entity, s);
            return true;
        }

        internal static void SendArchetype(WidgetSelectGuestArchetype.__c__DisplayClass3_0 c, GuestArchetypeDefinition def)
        {
            if (!Sys.Active || c == null) return;
            try
            {
                var item = c.item;
                long id = item != null ? GameIds.HostId(item) : 0;
                if (id == 0) return;
                Sys.Op("item.archetype", "item", Sys.S(id), "arch", Sys.S(def != null ? GameIds.DefId(def) : 0L));
            }
            catch (Exception ex) { CoopPlugin.Error("archetype intercept", ex); }
        }

        // ---- remove animal (fish / habitat / terrarium)

        static bool ApplyAnimalRemove(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            Entity animal;
            if (!UiActions.Ent(a, "animal", out animal)) { refuse = "no such animal"; return false; }
            RaiseRemove(animal, (int)Sys.L(a.Get("t")));
            return true;
        }

        static void RaiseRemove(Entity animal, int type)
        {
            var g = TPS.Core.GameEvents.Instance;
            switch (type)
            {
                case 0: { var e = new TPS.Game.GameEvent.Fish.Remove(); e.FishEntity = animal; g.Raise(ref e); break; }
                case 1: { var e = new TPS.Game.GameEvent.HabitatAnimal.Remove(); e.AnimalEntity = animal; g.Raise(ref e); break; }
                case 2: { var e = new TPS.Game.GameEvent.TerrariumAnimal.RemoveFromTerrarium(); e.TerrariumAnimal = animal; g.Raise(ref e); break; }
            }
        }

        // ---- reveal thief (guest inspector)

        static bool ApplyReveal(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var guest = GameIds.Get<GuestInstance>(Sys.L(a.Get("guest")));
            if (guest == null)
            {
                if (replay) return true;   // a client without this guest
                refuse = "no such guest"; return false;
            }
            var group = guest.Group;
            var members = group != null ? group.Members : null;
            if (members == null) { refuse = "guest has no group"; return false; }
            var ls = LevelState.Instance;
            var fx = ls != null && ls.Config != null ? ls.Config.StatusEffectRevealThief : default(CharacterStatusEffectBaseDefinitionID);
            for (int i = 0; i < members.Count; i++)
            {
                var m = members[i];
                var c = m != null ? m.Character : null;
                if (c == null) continue;
                ECGuest g;
                if (!EM.TryGetComponentData<ECGuest>(c.Entity, out g)) continue;
                g.HasBeenRevealed = true;
                EM.SetComponentData<ECGuest>(c.Entity, g);
                if (c.Modifiers != null) c.Modifiers.AddStatusEffectWithDuration(fx, null, -1f);
                if (g.CriminalSetup.OriginalResolveValue != 0f)
                {
                    var ev = new TPS.Game.GameEvent.Guest.PlayerRevealCriminal();
                    TPS.Core.GameEvents.Instance.Raise(ref ev);
                }
            }
            return true;
        }

        internal static bool GateReveal(InspectorMenuGuest m, out bool nest)
        {
            nest = false;
            if (!Sys.Active || m == null) return true;
            try
            {
                var g = m._guest;
                long id = g != null ? GameIds.HostId(g) : 0;
                if (id == 0) return true;
                return Sys.RunOp(out nest, "guest.reveal", "guest", Sys.S(id));
            }
            catch (Exception ex) { CoopPlugin.Error("reveal thief intercept", ex); return true; }
        }

        internal static bool GateAnimalRemove(InspectorMenuAnimal m, out bool nest)
        {
            nest = false;
            if (!Sys.Active || m == null) return true;
            try
            {
                long id = GameIds.HostIdOfEntity(m._animalEntity);
                int t = (int)m._animalType;
                if (id == 0 || t < 0 || t > 2) return true;
                return Sys.RunOp(out nest, "animal.remove", "animal", Sys.S(id), "t", Sys.S(t));
            }
            catch (Exception ex) { CoopPlugin.Error("animal remove intercept", ex); return true; }
        }
    }

    // ==================================================================== patches

    [HarmonyPatch(typeof(InspectorMenuGuest), nameof(InspectorMenuGuest.OnRevealThief))]
    static class Hs2_RevealThief
    {
        static bool Prefix(InspectorMenuGuest __instance, out bool __state) { return HandlerSync2.GateReveal(__instance, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(WidgetExhibitTemple), nameof(WidgetExhibitTemple.OnClickActivate))]
    static class Hs2_Temple
    {
        static bool Prefix(WidgetExhibitTemple __instance, out bool __state) { return HandlerSync2.GateTemple(__instance, out __state); }
        static void Postfix(WidgetExhibitTemple __instance, bool __state) { HandlerSync2.SendTemple(__instance, __state); }
    }

    [HarmonyPatch(typeof(WidgetSelectGuestArchetype.__c__DisplayClass3_0), nameof(WidgetSelectGuestArchetype.__c__DisplayClass3_0._Set_b__1))]
    static class Hs2_Archetype { static void Postfix(WidgetSelectGuestArchetype.__c__DisplayClass3_0 __instance, GuestArchetypeDefinition archetype) { HandlerSync2.SendArchetype(__instance, archetype); } }

    [HarmonyPatch(typeof(InspectorMenuAnimal), nameof(InspectorMenuAnimal._Awake_b__32_0))]
    static class Hs2_AnimalRemove
    {
        static bool Prefix(InspectorMenuAnimal __instance, out bool __state) { return HandlerSync2.GateAnimalRemove(__instance, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }
}
