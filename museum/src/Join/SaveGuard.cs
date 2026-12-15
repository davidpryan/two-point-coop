using System;
using HarmonyLib;
using TPS.Core;
using TPS.Game;
using TPS.Game.Save;

namespace TpmCoop
{
    // Save redirects and save blocking for join/resync (see JoinFlow and Snapshot). Every class here is patched on its own
    // (Plugin.PatchEach), so a target missing in a future game build only loses that one patch.

    static class SaveGuardLog
    {
        static int _n;
        public static bool Block(string what)
        {
            if (!JoinFlow.SavesBlocked) return false;
            if (_n++ < 30) CoopPlugin.Say("[coop] save blocked (" + what + "): the host's museum or a join is loaded here");
            return true;
        }
    }

    // ---- host snapshot: while a snapshot save runs, every level-file lookup uses our save name ("coopsnap-host"), so the game
    // writes its own kind of file, in its own folder, under that name, never over the player's level file. Live rounds 10-12:
    // handing the game our own PlatformFileInfo for a folder outside its save root never got written (0 bytes); the game's
    // retries then went to the real slot file once the redirect was gone.

    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.GetLevelFileInfo))]
    static class Snap_GetLevelFileInfo
    {
        static void Prefix(ref string sanitisedSaveName)
        {
            var n = Snapshot.SaveAsName;
            if (n == null) return;
            Snapshot.RedirectHits++;
            sanitisedSaveName = n;
        }
    }

    // GetFileInfoFromSaveName is not renamed: in the game code its only caller is GetLevelFileInfo (already renamed above), and
    // renaming it too would also catch any other save kind that might reach it.

    // ---- client join: the level load reads the host's file

    [HarmonyPatch(typeof(LevelManager), nameof(LevelManager.LoadSaveData))]
    static class Join_LoadSaveData
    {
        static bool Prefix(LevelConfig levelConfig, ref LevelSaveDataAndHeader __result)
        {
            var f = JoinFlow.RedirectFile;
            if (f == null || levelConfig == null) return true;
            int id; try { id = levelConfig.LevelID.ID; } catch (Exception) { return true; }
            if (id != JoinFlow.RedirectLevel) return true;
            var stats = new LoadPerformanceStats();
            __result = GameApp.Instance.SaveSystem.LoadLevelImplementation(f, ref stats, false);
            CoopPlugin.Say("[coop] join: level " + id + " restored from the host's save" + (__result == null ? " (FAILED: no data)" : ""));
            return __result == null;   // nothing read: let the game try its own way (it will then load this copy's save or a new game)
        }
    }

    // No hooks on SaveSystem.GetSaveForLevel(LevelID, bool), GetSaveForLevel(int, LevelID, bool) or GetSaveHeaderForLevelID(LevelID).
    // They take a LevelID struct by value; live run 3 (2026-12-11) died natively (-36863) right after the first call of one, and
    // rounds 15 to 17 the client died the same way each time it left the host's museum: they were applied on demand at the
    // join, the join itself never reached them (Join_LoadSaveData answers first), and the first callers after that were
    // GameApp.PromptSaveProgress and the main menu's FrontendV2UI.RefreshCareerAndSandboxPanels, right after "scene changed to
    // Main". The join needs none of them: the career-map load asks DoesLevelSaveFileExist (int, below) and LoadSaveData (above),
    // and the in-place load is handed the host's header directly (QuickLoadRoutine).

    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.DoesLevelSaveFileExist))]
    static class Join_DoesLevelSaveFileExist
    {
        static bool Prefix(int levelID, ref bool __result)
        {
            if (JoinFlow.RedirectFile == null || levelID != JoinFlow.RedirectLevel) return true;
            __result = true;
            return false;
        }
    }

    // ---- client: nothing is saved while the host's museum (or a join) is loaded

    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.AutoSave))]
    static class Block_AutoSave { static bool Prefix() { return !SaveGuardLog.Block("autosave"); } }

    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.SaveImplementation))]
    static class Block_SaveImplementation { static bool Prefix() { return !SaveGuardLog.Block("save"); } }

    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.SaveMetagame))]
    static class Block_SaveMetagame { static bool Prefix() { return !SaveGuardLog.Block("career save"); } }

    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.SaveSandboxSettings))]
    static class Block_SaveSandbox { static bool Prefix() { return !SaveGuardLog.Block("sandbox settings"); } }

    // No hook on SaveSystem.SaveRepairedLevel(ref LevelSaveData, ref SaveFileHeader): live 2026-12-11 the host died in its
    // trampoline when the join snapshot called it (a ref IL2CPP struct holding references). Its write goes through the
    // file-name hooks (Snap_*) to the scratch file, and a client's own saves are blocked at SaveImplementation and AutoSave.

    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.SaveLevelSaveFileBinaryData))]
    static class Block_SaveLevelBinary
    {
        static bool Prefix(ref bool __result) { if (!SaveGuardLog.Block("level file")) return true; __result = false; return false; }
    }

    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.SaveCareerSaveFileBinaryData))]
    static class Block_SaveCareerBinary
    {
        static bool Prefix(ref bool __result) { if (!SaveGuardLog.Block("career file")) return true; __result = false; return false; }
    }

    [HarmonyPatch(typeof(LevelManager), nameof(LevelManager.QuickSave))]
    static class Block_QuickSave { static bool Prefix() { return !SaveGuardLog.Block("quicksave"); } }

    [HarmonyPatch(typeof(LevelManager), nameof(LevelManager.RequestSave), new Type[0])]
    static class Block_RequestSave { static bool Prefix() { return !SaveGuardLog.Block("save request"); } }
}
