using System;
using System.Collections.Generic;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>Apply handler for one action. Host: validate and perform it through the game's own code (any player's request).
    /// Client: replay=true, the host already accepted it. Return false with a reason to refuse; a refusal must change nothing.
    /// Runs with MuseumBridge.Applying = true, so intercepts let the game calls through.</summary>
    public delegate bool ActionHandler(PlayerAction a, bool replay, out string refuse);

    /// <summary>Where each feature file registers its handlers. A feature file is a static class with a
    /// <c>public static void Register()</c> that calls <see cref="On"/> / <see cref="OnOp"/>; add it to
    /// <see cref="RegisterAll"/>. Museum-only actions use ActionKind.GameSpecific with Args["op"].</summary>
    public static class ActionRegistry
    {
        static readonly Dictionary<ActionKind, ActionHandler> _byKind = new Dictionary<ActionKind, ActionHandler>();
        static readonly Dictionary<string, ActionHandler> _byOp = new Dictionary<string, ActionHandler>(StringComparer.Ordinal);

        public static void On(ActionKind kind, ActionHandler h) { _byKind[kind] = h; }
        public static void OnOp(string op, ActionHandler h) { _byOp[op] = h; }

        public static bool TryGet(PlayerAction a, out ActionHandler h)
        {
            if (a.Kind == ActionKind.GameSpecific) return _byOp.TryGetValue(a.Get("op"), out h);
            return _byKind.TryGetValue(a.Kind, out h);
        }

        /// <summary>Called once from CoopPlugin.Load. Each line is one feature file; keep them independent.</summary>
        public static void RegisterAll()
        {
            Try("TimeAndPrice", TimeAndPrice.Register);
            Try("Items", Items.Register);
            Try("Building", Building.Register);
            Try("Decor", Decor.Register);
            Try("Staff", StaffSync.Register);
            Try("StaffExtras", StaffExtras.Register);
            Try("Perks", Perks.Register);
            Try("Economy", Economy.Register);
            Try("Research", Research.Register);
            Try("Expeditions", Expeditions.Register);
            Try("MuseumSystems", MuseumSystems.Register);
            Try("Pricing", Pricing.Register);
            Try("Queues", Queues.Register);
            Try("ItemsExtra", ItemsExtra.Register);
            Try("Rides", Rides.Register);
            Try("Renovations", Renovations.Register);
            Try("Construction", Construction.Register);
            Try("Guests", GuestSync.Register);
            Try("UiActions", UiActions.Register);
            Try("SimSync", SimSync.Register);
            Try("CharDrop", CharDrop.Register); Try("HandlerSync", HandlerSync.Register);
            Try("HandlerSync2", HandlerSync2.Register);
            Try("InventorySell", InventorySell.Register);
            Try("HandlerSync3", HandlerSync3.Register);
            Try("Raids", Raids.Register);
            Try("Awards", Awards.Register);
            // feature files add themselves here
        }

        static void Try(string name, Action reg)
        {
            try { reg(); }
            catch (Exception ex) { CoopPlugin.Error("register " + name, ex); }
        }

        /// <summary>Build a GameSpecific request.</summary>
        public static PlayerAction Op(string op)
        {
            var a = new PlayerAction { Kind = ActionKind.GameSpecific };
            a.Args["op"] = op;
            return a;
        }
    }
}
