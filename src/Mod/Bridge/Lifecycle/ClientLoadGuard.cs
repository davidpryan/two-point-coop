using System;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Probes;
using UnityEngine;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Bridge
{
    // Loads on a client (docs/LIFECYCLE.md, "Loads on a client"; REVIEW R2 and "Restart level"). A client in a session (or one the join
    // flow is moving into the host's hospital) must not load a save, quick-load, restart the level, pick another hospital on the
    // world map or start a game from the main menu: the session would carry on against another hospital (host state written into it,
    // every replay failing) and Replay() would wipe this player's career record of the level. Each entry point is refused with a toast;
    // the mod's own join flow (JoinFlow.cs: StartJoinLoad's App.LoadLevel, StartMode's OpeningScreen buttons) runs inside OwnLoad.
    // The host is left alone: its loads and restarts are the level-change flow (LifecycleHost.cs). After the session ended, a former
    // client that still shows the host's hospital (HostDataLoaded) is refused restarts and map launches/closes too (RefuseRestart);
    // the main menu and save loads stay open. Everything here is [IL].
    //
    // Entry points (decompile, TH20/):
    //   App.Load(SaveFileHeader)        App.cs:1184   load menus (PauseMenu.cs:81/87, OptionsMenu via MetagameButtonsMenu.cs:227, MetagameSandboxButtons.cs:74)
    //   App.QuickLoad()                 App.cs:1152   quick-load key (App.cs:642), pause menu (PauseMenu.cs:51)
    //   MetagameHospitalRecord.Replay   :324          pause menu "Restart level" (PauseMenu.cs:59), SelectedHospitalMenu.RestartLevel (:739)
    //   App.FadeOut(.., GameMode.RestartLevel)        PauseMenu.cs:60 (the 1 s white fade before the restart)
    //   GameMode(Sandbox).RestartLevel  GameMode.cs:306, GameModeSandbox.cs:43 (LoadMetagame(ignoreSave) first)
    //   SelectedHospitalMenu.RestartLevel :728, SandboxMenu.RestartLevel :938 (ResetShares/IssueShares/Replay before LaunchHospital)
    //   MetagameStatePlayer.LaunchHospital :42, SandboxStatePlayer.LaunchHospital :33   another hospital from the world map
    //   MetagameMap.Close(next, ...)    MetagameMap.cs:230   backstop for map closes that end in LoadLevel (bankrupt reload too)
    //   OpeningScreen.OnContinuePressed/OnNewCareerPressed/OnSaveSlotsPressed/OnSandboxPressed   OpeningScreen.cs:440-475
    //   App.LoadLevel                   App.cs:844    backstop for everything else (debug skip states, level override)
    // HospitalFailState's reload (HospitalFailState.cs:89) is already skipped on a client (Life_ForeclosureLetter).
    public sealed partial class GameBridge
    {
        /// <summary>&gt;0 while the mod itself loads (the join flow): the client load guard lets it through.</summary>
        internal static int OwnLoadDepth;

        /// <summary>How many loads/restarts the guard refused in this game process (the test bot's quickload step checks it).</summary>
        internal static int LoadRefusals;

        /// <summary>A load the player started must be refused now (client role, or a join in progress), outside the mod's own loads.</summary>
        internal static bool ClientLoadsBlocked
        {
            get
            {
                var b = Instance;
                if (b == null) return false;
                return LoadGuard.Blocks(b.Role == CoopRole.Client, b._join != null, OwnLoadDepth);
            }
        }

        /// <summary>After the session ended a former client still shows the host's hospital (HostDataLoaded; saves stay blocked). A restart
        /// or another hospital from the map would Replay() the record and play on in the host's metagame, never saved: refused until
        /// the player returns to the main menu (the co-op banner's button, QuitToMenuDontSave, is not guarded). Save loads and the
        /// App.LoadLevel backstop stay open: a load replaces the host's data, which is the way out.</summary>
        internal static bool AfterSessionBlocked
        {
            get { var b = Instance; return b != null && LoadGuard.BlocksAfterSession(b.Role != CoopRole.Solo, b.HostDataLoaded, OwnLoadDepth); }
        }

        /// <summary>A restart or a map launch: refused in a session (RefuseClientLoad) and while the host's hospital is still loaded after it.</summary>
        internal static bool RefuseRestart(string what)
        {
            if (RefuseClientLoad(what)) return true;
            if (!AfterSessionBlocked) return false;
            LoadRefusals++;
            Log.Write("BRIDGE client load guard: refused " + what + " (the host's hospital is still loaded after the session; return to the main menu first)");
            try { CoopUi.Toast(LoadGuard.HostHospitalLoaded, ToastKind.Warn); } catch (Exception) { }
            return true;
        }

        /// <summary>Refuse with the co-op toast and one log line per entry point (the toast queue folds repeats).</summary>
        internal static bool RefuseClientLoad(string what)
        {
            if (!ClientLoadsBlocked) return false;
            LoadRefusals++;
            Log.Write("BRIDGE client load guard: refused " + what + " (this copy is in a co-op session; leave it first)");
            try { CoopUi.Toast(LoadGuard.LeaveFirst, ToastKind.Warn); } catch (Exception) { }
            return true;
        }

        /// <summary>The level the client's map would go back to is the one loaded now.</summary>
        static bool IsLoadedLevel(LevelConfig cfg)
        {
            var app = Game.App;
            return cfg != null && app != null && app.Level != null && app.Level.Config == cfg;
        }

        internal static bool RefuseCareerLaunch(LevelConfig cfg, bool restart)
        {
            if ((!ClientLoadsBlocked && !AfterSessionBlocked) || LoadGuard.MapLaunchAllowed(IsLoadedLevel(cfg), restart, false)) return false;
            return RefuseRestart("world map: " + (restart ? "restart " : "start ") + (cfg == null ? "?" : cfg.UniqueId));
        }

        internal static bool RefuseSandboxLaunch(SandboxSettings s, bool restart, bool newGame)
        {
            if (!ClientLoadsBlocked && !AfterSessionBlocked) return false;
            bool same = s != null && ReferenceEquals(s, SandboxSaveManager.CurrentSettings) && Game.App != null && Game.App.Level != null;   // the game's own test (SandboxMenu.IsPlayingDifferentLevel)
            if (LoadGuard.MapLaunchAllowed(same, restart, newGame)) return false;
            return RefuseRestart("sandbox map: " + (newGame ? "new game" : restart ? "restart" : "another sandbox"));
        }

        internal static bool RefuseMapClose(MetagameMap map, LevelConfig next, bool ignoreSave, bool forceLevelLoad)
        {
            if (!ClientLoadsBlocked && !AfterSessionBlocked) return false;
            Level lvl = map == null ? null : map.Level;
            bool bankrupt = false;
            try { bankrupt = lvl != null && lvl.FinanceManager != null && lvl.FinanceManager.IsBankrupt; } catch (Exception) { }
            bool loads = LoadGuard.MapCloseLoads(lvl != null, bankrupt, next != null, lvl != null && lvl.Config == next, ignoreSave, forceLevelLoad);
            if (!loads) return false;
            return RefuseRestart("world map close into a load" + (bankrupt ? " (bankrupt hospital: the host's foreclosure decides)" : ""));
        }
    }

    [HarmonyPatch] static class Guard_AppLoad
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "Load", new[] { typeof(SaveFileHeader) }); }
        static bool Prefix() { return !GameBridge.RefuseClientLoad("App.Load (load a save)"); }
    }

    [HarmonyPatch] static class Guard_QuickLoad
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "QuickLoad"); }
        static bool Prefix() { return !GameBridge.RefuseClientLoad("App.QuickLoad"); }
    }

    /// <summary>Backstop: every level load funnels through App.LoadLevel (App.cs:844).</summary>
    [HarmonyPatch] static class Guard_LoadLevel
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "LoadLevel"); }
        static bool Prefix() { return !GameBridge.RefuseClientLoad("App.LoadLevel"); }
    }

    /// <summary>Pause menu "Restart level" (PauseMenu.cs:59) and SelectedHospitalMenu.RestartLevel (:739): Replay() resets the career
    /// record of the level (stars of the replay, date, a new playthrough id). Refused before it touches this player's record.</summary>
    [HarmonyPatch] static class Guard_HospitalReplay
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MetagameHospitalRecord), "Replay"); }
        static bool Prefix() { return !GameBridge.RefuseRestart("restart level (MetagameHospitalRecord.Replay)"); }
    }

    /// <summary>The pause menu's restart fades to white for 1 s and then calls GameMode.RestartLevel (PauseMenu.cs:60). Refusing only the
    /// restart would leave the screen white, so the fade itself is skipped when its callback is the restart.</summary>
    [HarmonyPatch] static class Guard_RestartFade
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "FadeOut"); }   // FadeOut(float, Color, Action), the only overload (App.cs:855)
        static bool Prefix(Action callbackFinished)
        {
            try
            {
                if (callbackFinished == null || !(callbackFinished.Target is GameMode) || callbackFinished.Method.Name != "RestartLevel") return true;
                return !GameBridge.RefuseRestart("restart level (fade)");
            }
            catch (Exception ex) { Log.Error("Guard_RestartFade", ex); return true; }
        }
    }

    [HarmonyPatch] static class Guard_RestartLevel
    {
        static MethodBase TargetMethod() { return P.Find(typeof(GameMode), "RestartLevel"); }
        static bool Prefix() { return !GameBridge.RefuseRestart("GameMode.RestartLevel"); }
    }

    /// <summary>The sandbox override loads a fresh metagame before the base restart (GameModeSandbox.cs:43).</summary>
    [HarmonyPatch] static class Guard_RestartSandbox
    {
        static MethodBase TargetMethod() { return P.Find(typeof(GameModeSandbox), "RestartLevel"); }
        static bool Prefix() { return !GameBridge.RefuseRestart("GameModeSandbox.RestartLevel"); }
    }

    /// <summary>World map "restart hospital": shares and Replay() run before LaunchHospital (SelectedHospitalMenu.cs:728-742).</summary>
    [HarmonyPatch] static class Guard_MapRestartCareer
    {
        static MethodBase TargetMethod() { return P.Find(typeof(SelectedHospitalMenu), "RestartLevel"); }
        static bool Prefix() { return !GameBridge.RefuseRestart("world map: restart hospital"); }
    }

    [HarmonyPatch] static class Guard_MapRestartSandbox
    {
        static MethodBase TargetMethod() { return P.Find(typeof(SandboxMenu), "RestartLevel"); }
        static bool Prefix() { return !GameBridge.RefuseRestart("sandbox map: restart"); }
    }

    /// <summary>A client (or a copy still showing the host's hospital after the session) applying changed settings to the loaded sandbox
    /// from the town map: SandboxMenu.ApplyAndSaveSettings (SandboxMenu.cs:827) would save them into this player's sandbox saves and
    /// run SandboxSettings.Apply(level, playingLevel: true) (SandboxSettings.cs:119), changing illnesses, patient arrival rate, income
    /// multiplier, temperature, applicants and unlocks on this copy only. The host's own change resyncs every client (Life_SandboxApplied).
    /// Editing another (not loaded) sandbox stays allowed.</summary>
    [HarmonyPatch] static class Guard_ClientSandboxApply
    {
        static MethodBase TargetMethod() { return P.Find(typeof(SandboxMenu), "ApplyAndSaveSettings"); }
        static bool Prefix(SandboxMenu __instance, ref bool __result)
        {
            try
            {
                var s = Refl.Get(__instance, "_settings") as SandboxSettings;
                bool loaded = s != null && ReferenceEquals(s, SandboxSaveManager.CurrentSettings) && Game.App != null && Game.App.Level != null;
                if (!LoadGuard.BlocksSandboxApply(GameBridge.SavesBlocked, loaded)) return true;
                GameBridge.LoadRefusals++;
                // S34-B4: the menu edited these settings in place; put the host's back so the refused edits neither linger nor get saved later
                bool restored = false;
                try { restored = GameBridge.RestoreHostSandboxSettings(s); if (restored) Refl.Call(__instance, "RefreshSettings"); }
                catch (Exception ex) { Log.Error("Guard_ClientSandboxApply restore", ex); }
                Log.Write("BRIDGE client load guard: refused sandbox settings for the host's sandbox (only the host changes them)" + (restored ? "; the host's settings are back" : "; the host's settings could not be restored"));
                try { CoopUi.Toast(LoadGuard.HostOwnsSandbox, ToastKind.Warn); } catch (Exception) { }
                __result = false;
                return false;
            }
            catch (Exception ex) { Log.Error("Guard_ClientSandboxApply", ex); return true; }
        }
    }

    /// <summary>Another hospital from the career map. Going back into the loaded (host's) hospital stays allowed: MetagameStateInHospital
    /// then only closes the map (MetagameStateInHospital.cs:46).</summary>
    [HarmonyPatch] static class Guard_LaunchCareer
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MetagameStatePlayer), "LaunchHospital"); }
        static bool Prefix(LevelConfig levelConfig, bool restartLevel) { return !GameBridge.RefuseCareerLaunch(levelConfig, restartLevel); }
    }

    /// <summary>Another sandbox (or a new one) from the sandbox map: SandboxStateInHospital.Enter would set the current settings, restart the
    /// game mode or load a fresh metagame (SandboxStateInHospital.cs:28-70). Going back into the loaded sandbox stays allowed.</summary>
    [HarmonyPatch] static class Guard_LaunchSandbox
    {
        static MethodBase TargetMethod() { return P.Find(typeof(SandboxStatePlayer), "LaunchHospital"); }
        static bool Prefix(SandboxSettings settings, bool restartLevel, bool newGame) { return !GameBridge.RefuseSandboxLaunch(settings, restartLevel, newGame); }
    }

    /// <summary>Backstop on the map: a close that would end in App.LoadLevel is refused before the fade starts (the map stays open).</summary>
    [HarmonyPatch] static class Guard_MapClose
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MetagameMap), "Close"); }
        static bool Prefix(MetagameMap __instance, LevelConfig nextLevelConfig, bool ignoreSave, bool forceLevelLoad)
        {
            try { return !GameBridge.RefuseMapClose(__instance, nextLevelConfig, ignoreSave, forceLevelLoad); }
            catch (Exception ex) { Log.Error("Guard_MapClose", ex); return true; }
        }
    }

    // The main menu's buttons (a client can be at the main menu while the join flow switches game mode; the flow presses them itself
    // inside OwnLoad).
    [HarmonyPatch] static class Guard_MenuContinue
    {
        static MethodBase TargetMethod() { return P.Find(typeof(OpeningScreen), "OnContinuePressed"); }
        static bool Prefix() { return !GameBridge.RefuseClientLoad("main menu: continue"); }
    }

    [HarmonyPatch] static class Guard_MenuNewCareer
    {
        static MethodBase TargetMethod() { return P.Find(typeof(OpeningScreen), "OnNewCareerPressed"); }
        static bool Prefix() { return !GameBridge.RefuseClientLoad("main menu: new career"); }
    }

    [HarmonyPatch] static class Guard_MenuSaveSlots
    {
        static MethodBase TargetMethod() { return P.Find(typeof(OpeningScreen), "OnSaveSlotsPressed"); }
        static bool Prefix() { return !GameBridge.RefuseClientLoad("main menu: save slots"); }
    }

    [HarmonyPatch] static class Guard_MenuSandbox
    {
        static MethodBase TargetMethod() { return P.Find(typeof(OpeningScreen), "OnSandboxPressed"); }
        static bool Prefix() { return !GameBridge.RefuseClientLoad("main menu: sandbox"); }
    }

    // ---- online challenges (OnlineChallengeSetupMenu.cs:210-235, OnlineChallengeView.cs:413-423 -> LevelScriptManager.SetActiveOnlineChallenge :149)

    /// <summary>Starting an online challenge: refused on a client and on a host while hosting (LoadGuard.OnlineChallengeRefusal says why).
    /// The prefix sits on the button handler: it fills the rivals and calls SetActiveOnlineChallenge, then OnlineChallengeObjective.Start.</summary>
    [HarmonyPatch] static class Guard_OnlineChallengePlay
    {
        static MethodBase TargetMethod() { return P.Find(typeof(OnlineChallengeSetupMenu), "OnPlayPressed"); }
        static bool Prefix() { return !GameBridge.RefuseOnlineChallenge(true); }
    }

    /// <summary>Abandoning (or clearing a finished) online challenge: refused on a client (a challenge that came with the host's save is the
    /// host's); allowed on the host.</summary>
    [HarmonyPatch] static class Guard_OnlineChallengeAbandon
    {
        static MethodBase TargetMethod() { return P.Find(typeof(OnlineChallengeView), "OnAbandonPressed"); }
        static bool Prefix() { return !GameBridge.RefuseOnlineChallenge(false); }
    }

    public sealed partial class GameBridge
    {
        internal static bool RefuseOnlineChallenge(bool starting)
        {
            var b = Instance;
            if (b == null || ApplyDepth > 0) return false;
            string why = LoadGuard.OnlineChallengeRefusal(b.Role == CoopRole.Client, b.Role == CoopRole.Host, starting);
            if (why == null) return false;
            Log.Write("BRIDGE online challenge: " + (starting ? "start" : "abandon") + " refused (" + b.Role + " in a co-op session)");
            try { CoopUi.Toast(why, ToastKind.Warn); } catch (Exception) { }
            return true;
        }
    }
}
