using System;
using System.IO;
using System.Threading;
using TPS.Core;
using TPS.Game;
using TPS.Game.Save;

namespace TpmCoop
{
    /// <summary>
    /// Join and resync payload: our small header + the game's own level save file.
    ///
    /// Host (<see cref="HostSave"/>), synchronous because CoopSession.StartLoad needs the bytes at once:
    ///   LevelSaveDataCreator.CreateSaveData(level, ref data)       the game's own level -> save data
    ///   new SaveFileHeader(ref data); header.SetFilePath(scratch)  the game's own header for it
    ///   SaveSystem.SaveRepairedLevel(ref data, ref header)          serialise + write ONE level file (no metagame, no profile)
    /// and while it runs SaveSystem.GetLevelFileInfo / GetFileInfoFromSaveName answer with our scratch file
    /// (SaveGuard.cs), so nothing is written into the player's slot folders. [IL names; guess: SaveRepairedLevel writes
    /// synchronously to the header's / GetLevelFileInfo's path. If the file is not there afterwards the join is refused
    /// with a log line naming what happened.]
    ///
    /// Scratch folder: BepInEx\coop-scratch next to the game (per copy, so two copies on one PC never share it).
    ///
    /// Layout: int magic "TPM1", int format, string game version, int level id, string level name, bool sandbox,
    /// long NextLevelID, int length + bytes of the save file.
    /// </summary>
    public static class Snapshot
    {
        const int Magic = 0x314D5054;   // "TPM1"
        const int Format = 1;
        public const string HostName = "coopsnap-host";
        public const string ClientName = "coopsnap";

        /// <summary>Set while HostSave runs, and after it for as long as the game's save system is still busy with that save: the
        /// file the game must write instead of a slot file. Clearing it while a write is still pending could send that write to the
        /// player's real slot, so it stays until the scratch file exists or the save system is idle (<see cref="HoldTick"/>, at most
        /// <see cref="HoldSeconds"/>). Side effect while held: another save the game starts in that window also lands in the scratch
        /// folder (a lost save, never an overwritten slot).</summary>
        public static IPlatformFileInfo SaveRedirect;

        const float HoldSeconds = 60f;
        static float _holdSince = -1f;
        static string _holdPath;
        static bool _holdTick;

        /// <summary>Per frame while a redirect is held past HostSave: release it once the file is written or the save system is idle.</summary>
        static void HoldTick()
        {
            if (_holdSince < 0f) return;
            bool busy = false;
            try { var app = GameApp.Instance; busy = app != null && (app.SaveSystem.IsSaveInProgress || app.SaveSystem.IsSavePending); } catch (Exception) { }
            float age = Sys.Now - _holdSince;
            bool written = _holdPath != null && File.Exists(_holdPath);
            if (!busy || age > HoldSeconds || age < 0f)
            {
                CoopPlugin.Say("[coop] snapshot: save redirect released after " + age.ToString("0.0") + " s" + (written ? " (the late file arrived; the next join or resync uses a fresh save)" : busy ? " (still busy: gave up waiting)" : ""));
                SaveRedirect = null; _holdSince = -1f; _holdPath = null;
            }
        }

        /// <summary>After an error in HostSave: drop the redirect unless a pending write still needs it.</summary>
        public static void AbortRedirect() { if (_holdSince < 0f) SaveRedirect = null; }

        static void Hold(string path)
        {
            if (!_holdTick) { _holdTick = true; Sys.OnTick(HoldTick); }
            _holdSince = Sys.Now; _holdPath = path;
        }

        public static string ScratchDir()
        {
            string d = Path.Combine(BepInEx.Paths.BepInExRootPath, "coop-scratch");
            Directory.CreateDirectory(d);
            return d;
        }

        public static string Ext()
        {
            try { string e = SaveSystem.FileExtensionWithDot; if (!string.IsNullOrEmpty(e)) return e; } catch (Exception) { }
            return ".sav";
        }

        /// <summary>A game file object for a path outside the save folders (PlatformFileInfo, as the game's own file manager makes).</summary>
        public static IPlatformFileInfo FileInfo(string dir, string fileName)
        {
            var ss = GameApp.Instance.SaveSystem;
            var pdir = new PlatformDirectoryInfo(dir, ss._platformFileManager, true);
            var f = new PlatformFileInfo(pdir, fileName);
            return new IPlatformFileInfo(f.Pointer);
        }

        public sealed class Parsed
        {
            public string GameVersion = "";
            public int LevelId;
            public string LevelName = "";
            public bool Sandbox;
            public long NextId;
            public byte[] File;
        }

        /// <summary>A museum save is hundreds of KB; anything under this is an unfinished or failed write (never load it: live round 10
        /// the client died natively on a 0-byte save).</summary>
        const int MinSaveBytes = 4096;

        public static byte[] HostSave()
        {
            var app = GameApp.Instance;
            var lm = LevelManager.Instance;
            if (app == null || lm == null || lm.Level == null) { CoopPlugin.Say("[coop] snapshot: no level"); return null; }
            PatchTrace.Note("snapshot 1 start");
            var ss = app.SaveSystem;
            string dir = ScratchDir();
            string fileName = HostName + Ext();
            string path = Path.Combine(dir, fileName);
            if (_holdSince >= 0f) { CoopPlugin.Say("[coop] snapshot: the previous snapshot's save is still being written; try again in a moment"); return null; }
            foreach (var f in Directory.GetFiles(dir, HostName + "*")) { try { File.Delete(f); } catch (Exception) { } }
            Level level = lm.Level;
            int levelId = 0; string levelName = ""; bool sandbox = false;
            try { levelId = lm.LevelConfig.LevelID.ID; levelName = lm.LevelConfig.DebugName; sandbox = level.IsSandboxLevel; } catch (Exception) { }

            PatchTrace.Note("snapshot 2 FileInfo");
            IPlatformFileInfo fi = FileInfo(dir, fileName);
            var data = new LevelSaveData();
            PatchTrace.Note("snapshot 3 CreateSaveData");
            LevelSaveDataCreator.CreateSaveData(level, ref data);
            PatchTrace.Note("snapshot 4 SaveFileHeader");
            var header = new SaveFileHeader(ref data);
            try { header.SetFilePath(fi, HostName); } catch (Exception ex) { CoopPlugin.Say("[coop] snapshot: SetFilePath: " + ex.Message); }
            SaveResult res = SaveResult.Success;
            SaveRedirect = fi;
            bool release = true;
            try
            {
                PatchTrace.Note("snapshot 5 SaveRepairedLevel");
                res = ss.SaveRepairedLevel(ref data, ref header);
                PatchTrace.Note("snapshot 6 SaveRepairedLevel returned " + res);
                // [guess] SaveRepairedLevel writes synchronously. If the write went to a worker instead, wait a little on this (main)
                // thread: IGameBridge.SaveSnapshot must return the bytes at once. Short polls only (at most ~0.5 s; the host is paused
                // for joins anyway); the redirect stays set while the save system is busy, so a late write still goes to scratch.
                // Live round 10: SaveRepairedLevel only queues a save ticket (returns Undefined); the game's Update runs the queue later,
                // after the redirect was cleared, so the real write went to the level's own slot file and the scratch file stayed
                // 0 bytes (the client then died loading an empty save). Drive the queue here, on the main thread, with the redirect
                // still set, until the scratch file is complete: the writer has closed it, its size holds still and the save
                // system is idle. At most ~8 s (the host's game is held for joins anyway).
                long last = -1; int pumps = 0; var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 8000)
                {
                    try { ss.ProcessSaveQueue(); pumps++; } catch (Exception ex) { if (pumps == 0) CoopPlugin.Say("[coop] snapshot: ProcessSaveQueue: " + ex.Message); }
                    long len = -1;
                    if (File.Exists(path))
                        try { using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) len = fs.Length; } catch (IOException) { }
                    if (len > 0 && len == last && !SaveBusy(ss)) break;
                    last = len;
                    Thread.Sleep(40);
                }
                long size = -1; try { if (File.Exists(path)) size = new System.IO.FileInfo(path).Length; } catch (Exception) { }
                PatchTrace.Note("snapshot 6b settled after " + sw.ElapsedMilliseconds + " ms: " + size + " bytes, busy=" + SaveBusy(ss) + ", queue pumped " + pumps + "x");
                CoopPlugin.Say("[coop] snapshot: " + size + " bytes after " + sw.ElapsedMilliseconds + " ms (SaveRepairedLevel returned " + res + ", queue pumped " + pumps + "x, save system " + (SaveBusy(ss) ? "still busy" : "idle") + ")");
                if (SaveBusy(ss)) { release = false; Hold(path); }
                if (!File.Exists(path) && SaveBusy(ss)) { release = false; Hold(path); }
            }
            finally { if (release) SaveRedirect = null; }
            if (!File.Exists(path))
            {
                CoopPlugin.Say("[coop] snapshot: the game wrote no file (SaveRepairedLevel returned " + res + (release ? "" : ", the save is still running") + "); the join is refused");
                return null;
            }
            PatchTrace.Note("snapshot 7 file written");
            byte[] file = File.ReadAllBytes(path);
            if (file.Length < MinSaveBytes)
            {
                CoopPlugin.Say("[coop] snapshot: the save is only " + file.Length + " bytes (not finished); the join is refused and the client retries");
                return null;
            }
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(Magic); w.Write(Format);
            w.Write(MuseumBridge.Instance != null ? MuseumBridge.Instance.GameVersion : "");
            w.Write(levelId); w.Write(levelName ?? ""); w.Write(sandbox);
            w.Write(GameIds.Next);
            w.Write(file.Length); w.Write(file);
            w.Flush();
            CoopPlugin.Say("[coop] snapshot: level " + levelId + " (" + levelName + "), save " + file.Length + " bytes, result " + res + ", next id " + GameIds.Next);
            return ms.ToArray();
        }

        static bool SaveBusy(SaveSystem ss)
        {
            try { return ss.IsSaveInProgress || ss.IsSavePending; } catch (Exception) { return false; }
        }

        public static Parsed Parse(byte[] bytes, out string why)
        {
            why = null;
            try
            {
                var r = new BinaryReader(new MemoryStream(bytes));
                if (r.ReadInt32() != Magic) { why = "not a Two Point Museum co-op snapshot (another mod version?)"; return null; }
                int fmt = r.ReadInt32();
                if (fmt != Format) { why = "snapshot format " + fmt + ", this mod reads " + Format; return null; }
                var p = new Parsed();
                p.GameVersion = r.ReadString();
                p.LevelId = r.ReadInt32(); p.LevelName = r.ReadString(); p.Sandbox = r.ReadBoolean();
                p.NextId = r.ReadInt64();
                int n = r.ReadInt32(); p.File = r.ReadBytes(n);
                if (p.File.Length < MinSaveBytes) { why = "the host's save is empty or cut off (" + p.File.Length + " bytes); not loading it"; return null; }
                if (p.File.Length != n) { why = "snapshot truncated"; return null; }
                return p;
            }
            catch (Exception ex) { why = "unreadable snapshot: " + ex.Message; return null; }
        }
    }
}
