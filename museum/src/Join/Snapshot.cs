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

        /// <summary>Set only while HostSave runs: the file the game must write instead of a slot file.</summary>
        public static IPlatformFileInfo SaveRedirect;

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

        public static byte[] HostSave()
        {
            var app = GameApp.Instance;
            var lm = LevelManager.Instance;
            if (app == null || lm == null || lm.Level == null) { CoopPlugin.Say("[coop] snapshot: no level"); return null; }
            var ss = app.SaveSystem;
            string dir = ScratchDir();
            string fileName = HostName + Ext();
            string path = Path.Combine(dir, fileName);
            foreach (var f in Directory.GetFiles(dir, HostName + "*")) { try { File.Delete(f); } catch (Exception) { } }
            Level level = lm.Level;
            int levelId = 0; string levelName = ""; bool sandbox = false;
            try { levelId = lm.LevelConfig.LevelID.ID; levelName = lm.LevelConfig.DebugName; sandbox = level.IsSandboxLevel; } catch (Exception) { }

            IPlatformFileInfo fi = FileInfo(dir, fileName);
            var data = new LevelSaveData();
            LevelSaveDataCreator.CreateSaveData(level, ref data);
            var header = new SaveFileHeader(ref data);
            try { header.SetFilePath(fi, HostName); } catch (Exception ex) { CoopPlugin.Say("[coop] snapshot: SetFilePath: " + ex.Message); }
            SaveResult res;
            SaveRedirect = fi;
            try { res = ss.SaveRepairedLevel(ref data, ref header); }
            finally { SaveRedirect = null; }
            // [guess] if the write went to a worker, give it a moment (bounded; the host pauses for joins anyway)
            for (int i = 0; i < 100 && !File.Exists(path); i++)
            {
                bool busy = false; try { busy = ss.IsSaveInProgress; } catch (Exception) { }
                if (!busy && i > 5) break;
                Thread.Sleep(30);
            }
            if (!File.Exists(path))
            {
                CoopPlugin.Say("[coop] snapshot: the game wrote no file (SaveRepairedLevel returned " + res + "); the join is refused");
                return null;
            }
            byte[] file = File.ReadAllBytes(path);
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
                if (p.File.Length != n) { why = "snapshot truncated"; return null; }
                return p;
            }
            catch (Exception ex) { why = "unreadable snapshot: " + ex.Message; return null; }
        }
    }
}
