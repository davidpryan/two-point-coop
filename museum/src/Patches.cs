using System;
using HarmonyLib;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    // Harmony on Il2CppInterop: prefix/postfix only; patch concrete, non-generic methods.
    // Every target here is from the interop TPS.Game.dll of build 12.1.249096 (museum/hooks/candidates-12.1.249096.txt).

    /// <summary>Per-frame pump: GameApp is the game's long-lived MonoBehaviour (TPS.Core.App), alive from boot to quit.</summary>
    [HarmonyPatch(typeof(GameApp), nameof(GameApp.Update))]
    static class Pump_GameAppUpdate
    {
        static void Postfix()
        {
            CoopPlugin.LatePatchTick();
            var r = Runner.Instance;
            if (r != null) r.Tick();
            Testing.Bot.Tick();
        }
    }

    [HarmonyPatch(typeof(GameTime), nameof(GameTime.Init))]
    static class Track_GameTimeInit
    {
        static void Postfix(GameTime __instance) { MuseumBridge.Time = __instance; CoopPlugin.Say("[coop] GameTime ready"); }
    }

    [HarmonyPatch(typeof(GameTime), nameof(GameTime.Destroy))]
    static class Track_GameTimeDestroy
    {
        static void Prefix(GameTime __instance)
        {
            GuestSync.PurgeForLevelExit("level unload");   // catch-all for exits that skip SwitchGameModeToFrontEnd (in-place loads)
            if (MuseumBridge.Time != null && MuseumBridge.Time.Pointer == __instance.Pointer) MuseumBridge.Time = null;
        }
    }

    // ---- client gates: pause and speed become requests to the host (the host runs natively)

    static class Gate
    {
        public static bool Block(ActionKind kind, params string[] kv)
        {
            var b = MuseumBridge.Instance;
            return b != null && b.Gate(kind, kv);
        }
        public static string S(int v) { return v.ToString(System.Globalization.CultureInfo.InvariantCulture); }
    }

    [HarmonyPatch(typeof(GameTime), nameof(GameTime.TogglePause))]
    static class Gate_TogglePause
    {
        static bool Prefix(GameTime __instance) { return !Gate.Block(ActionKind.SetPause, "paused", __instance.IsPausedByUser ? "0" : "1"); }
    }

    [HarmonyPatch(typeof(GameTime), nameof(GameTime.IncreaseTimeScale))]
    static class Gate_IncreaseTimeScale
    {
        static bool Prefix(GameTime __instance)
        {
            if (__instance.IsPausedByUser) return !Gate.Block(ActionKind.SetPause, "paused", "0");
            if (!__instance.CanIncreaseTimeScale()) return true;
            return !Gate.Block(ActionKind.SetSpeed, "index", Gate.S(__instance.TimeScaleIndex + 1), "unpause", "1");
        }
    }

    [HarmonyPatch(typeof(GameTime), nameof(GameTime.DecreaseTimeScale))]
    static class Gate_DecreaseTimeScale
    {
        static bool Prefix(GameTime __instance)
        {
            if (!__instance.CanDecreaseTimeScale()) return true;
            return !Gate.Block(ActionKind.SetSpeed, "index", Gate.S(__instance.TimeScaleIndex - 1), "unpause", "1");
        }
    }

    [HarmonyPatch(typeof(TicketPriceManager), nameof(TicketPriceManager.SetTicketPrice))]
    static class Gate_SetTicketPrice
    {
        static bool Prefix(TicketPriceManager __instance, int price)
        {
            if (price == __instance.TicketPrice) return true;
            return !Gate.Block(ActionKind.SetPrice, "price", Gate.S(price));
        }
    }
}
