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

    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.GetFileInfoFromSaveName))]
    static class Snap_GetFileInfoFromSaveName
    {
        static void Prefix(ref string saveName)
        {
            var n = Snapshot.SaveAsName;
            if (n == null) return;
            Snapshot.RedirectHits++;
            saveName = n;
        }
    }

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

    // On demand ("join"): applied when a client starts loading the host's save, never on a host or solo copy. These three take a
    // LevelID struct by value, and live run 3 (2026-12-11) died natively right after Join_GetSaveForLevel's first call while a
    // sandbox loaded, three times [guess: Il2CppInterop's detour mishandles small by-value structs; museum/tools/patchcheck lists
    // them as STRUCTARG]. If a joining client dies at the same point, replace these with a hook further up.
    [OnDemandPatch("join")]
    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.GetSaveForLevel), new Type[] { typeof(LevelID), typeof(bool) })]
    static class Join_GetSaveForLevel
    {
        static bool Prefix(LevelID levelID, ref SaveFileHeader __result) { return !JoinHeader.Answer(levelID.ID, ref __result); }
    }

    [OnDemandPatch("join")]
    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.GetSaveForLevel), new Type[] { typeof(int), typeof(LevelID), typeof(bool) })]
    static class Join_GetSaveForLevelSlot
    {
        static bool Prefix(LevelID levelID, ref SaveFileHeader __result) { return !JoinHeader.Answer(levelID.ID, ref __result); }
    }

    [OnDemandPatch("join")]
    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.GetSaveHeaderForLevelID))]
    static class Join_GetSaveHeaderForLevelID
    {
        static bool Prefix(LevelID levelID, ref SaveFileHeader __result) { return !JoinHeader.Answer(levelID.ID, ref __result); }
    }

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

    static class JoinHeader
    {
        public static bool Answer(int levelId, ref SaveFileHeader result)
        {
            if (JoinFlow.RedirectFile == null || JoinFlow.RedirectHeader == null || levelId != JoinFlow.RedirectLevel) return false;
            result = JoinFlow.RedirectHeader;
            return true;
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
