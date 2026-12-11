using System;
using HarmonyLib;
using System.Reflection;
using TH20;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Probes;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Bridge
{
    // Kudosh purchases (docs/LIFECYCLE.md, "Kudosh purchases"). The kudosh and the unlock list are the host's (CareerMirror carries both
    // to clients, in memory). A client's Metagame.UnlockItem(spendSilver:true) (rooms/items ribbon, room and staff customisation menus) used to
    // spend its mirrored kudosh locally and the next mirror refilled it: a free unlock on that copy only. Now it is a KudoshUnlock request:
    // the host checks, spends its own kudosh through the same game call and unlocks; the mirror then brings the unlock and the lower
    // kudosh back. The host's own purchases need nothing: the mirror sends them when they change. Everything is [IL]: never run in game.
    public sealed partial class GameBridge
    {
        bool ApplyKudoshUnlock(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (Role == CoopRole.Client) return true;   // the host's confirmation: the unlock and the kudosh arrive with the career mirror
            var app = Game.App; Metagame mg = app == null ? null : app.Metagame;
            if (mg == null) { refuse = "no metagame on the host"; return false; }
            string key = a.Get("token");
            var u = key.Length == 0 ? null : ResolveToken(key) as ISilverUnlockable;
            bool owned = false; int cost = 0;
            if (u != null)
            {
                foreach (ISilverUnlockToken t in mg.SilverUnlockables) if (TokenName(t) == key) { owned = true; break; }
                cost = u.SilverCost();
            }
            refuse = CareerState.KudoshRefusal(u != null, owned, cost, mg.TotalSilver());
            if (refuse != null) return false;
            mg.UnlockItem(u, true, false);
            Log.Write("BRIDGE kudosh: player " + a.Player + " bought " + key + " for " + cost + "; host kudosh now " + mg.TotalSilver());
            return true;
        }

        /// <summary>Client: the key of a purchase the player attempted, or null when it is not one to send.</summary>
        internal static string KudoshKey(Metagame mg, ISilverUnlockable u)
        {
            if (Instance == null || Instance.Role != CoopRole.Client || mg == null || u == null) return null;
            if (!ReferenceEquals(mg, Instance._hostMetagame)) return null;   // only the metagame the host's level was loaded into
            return TokenName(u.SilverUnlockToken);
        }
    }

    /// <summary>Client: a purchase with kudosh becomes a request. Not under the apply flag (the host's confirmation never reaches here: it is a no-op).</summary>
    [HarmonyPatch] static class Bridge_KudoshUnlock
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Metagame), "UnlockItem"); }
        static bool Prefix(Metagame __instance, ISilverUnlockable silverUnlockable, bool spendSilver)
        {
            try
            {
                if (!spendSilver || !GameBridge.Active) return true;
                string key = GameBridge.KudoshKey(__instance, silverUnlockable);
                if (key == null) return true;
                return !GameBridge.Gate(ActionKind.KudoshUnlock, Intercepts.Args("token", key));
            }
            catch (Exception ex) { Log.Error("Bridge_KudoshUnlock", ex); return true; }
        }
    }
}
