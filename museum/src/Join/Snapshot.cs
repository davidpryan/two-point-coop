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
    /// Host (<see cref="HostSave"/>), in two calls because the game's save is asynchronous:
    ///   LevelSaveDataCreator.CreateSaveData(level, ref data)       the game's own level -> save data
    ///   new SaveFileHeader(ref data); header.SetFilePath(scratch)  the game's own header for it
    ///   SaveSystem.SaveRepairedLevel(ref data, ref header)          only queues a save ticket (returns Undefined)
    /// The ticket runs SaveProcess, a Task whose continuations need the main thread, so the file is written frames later
    /// (live round 11: blocking the main thread for 8 s while pumping ProcessSaveQueue wrote nothing; the write landed
    /// right after the wait ended). So the first HostSave starts the save and returns null (Core refuses the joiner with
    /// "retry"); the redirect stays set (SaveGuard.cs: GetLevelFileInfo / GetFileInfoFromSaveName answer with our scratch
    /// file) until the file is complete, and the next HostSave (the client's retry, or a resync) takes the finished file.
    ///
    /// Scratch folder: BepInEx\coop-scratch next to the game; file names carry the process id (two copies started from one
    /// install share the folder).
    ///
    /// Layout: int magic "TPM1", int format, string game version, int level id, string level name, bool sandbox,
    /// long NextLevelID, int length + bytes of the save file.
    /// </summary>
    public static class Snapshot
    {
        const int Magic = 0x314D5054;   // "TPM1"
        const int Format = 3;   // 2: + the save's counter and the id table (IdAlign); 3: + the sandbox settings (SandboxSync)
        /// <summary>Per process (batch 36b, as Hospital's S24-S2): two copies started from one install share BepInEx\coop-scratch,
        /// and copies with the same product name share the game's save folder, so fixed names let one copy's snapshot or join file
        /// be rewritten or deleted under another. Deletes only touch this process's names; stale ones (a day old) go once.</summary>
        public static readonly string HostName = "coopsnap-host-" + Pid();
        public static readonly string ClientName = "coopsnap-" + Pid();
        const string HostPrefix = "coopsnap-host", ClientPrefix = "coopsnap";

        static string Pid()
        {
            try { return System.Diagnostics.Process.GetCurrentProcess().Id.ToString(System.Globalization.CultureInfo.InvariantCulture); }
            catch (Exception) { return new Random().Next(1, int.MaxValue).ToString(System.Globalization.CultureInfo.InvariantCulture); }
        }

        /// <summary>True for a file of ours: the name is <paramref name="ours"/> followed by '.', '_', '-' or the end, never a digit
        /// (coopsnap-host-12 must not take coopsnap-host-123's files).</summary>
        internal static bool IsOurs(string fileName, string ours)
        {
            if (fileName == null || !fileName.StartsWith(ours, StringComparison.OrdinalIgnoreCase)) return false;
            return fileName.Length == ours.Length || !char.IsDigit(fileName[ours.Length]);
        }

        static bool _staleScratch, _staleSaves;

        /// <summary>Once per process and folder: remove co-op scratch files (any process's, older builds' fixed names too) older than
        /// a day; a running copy rewrites its own within seconds, so nothing in use is that old.</summary>
        internal static void DeleteStale(string dir, string prefix, ref bool done)
        {
            if (done) return;
            done = true;
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                int n = 0;
                foreach (var f in Directory.GetFiles(dir, prefix + "*"))
                {
                    try { if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromDays(1)) { File.Delete(f); n++; } } catch (Exception) { }
                }
                if (n > 0) CoopPlugin.Say("[coop] snapshot: removed " + n + " stale co-op scratch file(s) from " + dir);
            }
            catch (Exception) { }
        }

        /// <summary>Client: this process's copy of the host's save (BepInEx\coop-scratch), once no load reads it any more.</summary>
        public static void DeleteClientScratch()
        {
            try
            {
                string dir = ScratchDir();
                foreach (var f in Directory.GetFiles(dir, ClientName + "*"))
                    if (IsOurs(Path.GetFileName(f), ClientName)) { try { File.Delete(f); } catch (Exception) { } }
            }
            catch (Exception) { }
        }

        /// <summary>Set from the start of a snapshot save until its file is complete (or <see cref="HoldSeconds"/> pass): the file
        /// the game must write instead of a slot file. Side effect while held: another save the game starts in that window also
        /// lands in the scratch folder (a lost save, never an overwritten slot).</summary>
        public static string SaveAsName;

        const float HoldSeconds = 45f;
        /// <summary>A finished snapshot older than this is stale: the next request starts a fresh save.</summary>
        const float ReadyMaxAge = 45f;
        static float _holdSince = -1f;
        static string _holdPath;
        static bool _holdTick;
        static long _holdLast = -1;
        static int _holdSteady;
        static float _readyAt = -1f;
        static float _waitNoted;
        /// <summary>Calls to the redirect hooks while the snapshot save is held (live diagnostics: does the writer ask us?).</summary>
        public static int RedirectHits;

        /// <summary>Per frame while a snapshot save is running: release the redirect once the scratch file is complete (non-empty,
        /// openable, the same size on 3 frames in a row, save system idle) or the hold times out.</summary>
        static void HoldTick()
        {
            if (_holdSince < 0f)
            {
                // a finished snapshot nobody came for: remove it from the player's save folder once it is stale
                if (_readyAt >= 0f && Sys.Now - _readyAt > ReadyMaxAge) { DeleteOurs(_holdPath); _holdPath = null; _readyAt = -1f; }
                return;
            }
            float age = Sys.Now - _holdSince;
            long len = -1;
            try
            {
                if (_holdPath != null && File.Exists(_holdPath))
                    using (var fs = new FileStream(_holdPath, FileMode.Open, FileAccess.Read, FileShare.None)) len = fs.Length;
            }
            catch (IOException) { }
            bool busy = SaveBusy();
            // No ProcessSaveQueue pumping: in the game code it only runs queued metagame saves (ExecuteMetagameSave), and one run
            // here would send that save's level file through our rename. SaveRepairedLevel runs its own save Task (SaveProcess,
            // via Task.RunSynchronously); it returns Undefined when that task has not finished, and the rest happens on later frames.
            if (len >= MinSaveBytes && len == _holdLast && !busy) _holdSteady++; else _holdSteady = 0;
            _holdLast = len;
            if (age - _waitNoted >= 1f) { _waitNoted = age; PatchTrace.Note("snapshot hold " + age.ToString("0") + " s: " + len + " bytes, busy=" + busy + ", redirect hits " + RedirectHits + ", " + QueueState()); }
            if (_holdSteady >= 3)
            {
                CoopPlugin.Say("[coop] snapshot: save finished after " + age.ToString("0.0") + " s, " + len + " bytes (redirect asked " + RedirectHits + "x); the next join or resync takes it");
                SaveAsName = null; _holdSince = -1f; _readyAt = Sys.Now;
            }
            else if (age > HoldSeconds || age < 0f)
            {
                CoopPlugin.Say("[coop] snapshot: gave up waiting for the save after " + age.ToString("0") + " s (scratch file " + len + " bytes, busy=" + busy + ", redirect asked " + RedirectHits + "x)");
                SaveAsName = null; _holdSince = -1f; _readyAt = -1f;
                DeleteOurs(_holdPath); _holdPath = null;   // a half-written save must not stay in the player's save folder
            }
        }

        /// <summary>After an error in HostSave: drop the redirect unless a pending write still needs it.</summary>
        public static void AbortRedirect() { if (_holdSince < 0f) SaveAsName = null; }

        static void Hold(string path)
        {
            if (!_holdTick) { _holdTick = true; Sys.OnTick(HoldTick); }
            _holdSince = Sys.Now; _holdPath = path; _holdLast = -1; _holdSteady = 0; _waitNoted = 0f; _readyAt = -1f; RedirectHits = 0;
        }

        public static string ScratchDir()
        {
            string d = Path.Combine(BepInEx.Paths.BepInExRootPath, "coop-scratch");
            Directory.CreateDirectory(d);
            DeleteStale(d, ClientPrefix, ref _staleScratch);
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
            public long SaveNext;      // the counter in the save data (the joiner's load numbers new objects from here)
            public byte[] IdTable;     // IdAlign: the host's items, rooms and plots by place
            public string SandboxSettings = "";
            public byte[] File;
        }

        /// <summary>A museum save is hundreds of KB; anything under this is an unfinished or failed write (never load it: live round 10
        /// the client died natively on a 0-byte save).</summary>
        const int MinSaveBytes = 4096;

        /// <summary>The snapshot bytes, or null for "not yet": the first call starts the game's (asynchronous) save into the scratch
        /// file and returns null, so Core refuses the joiner with "retry"; a later call, once that file is complete, returns it.</summary>
        public static byte[] HostSave()
        {
            var app = GameApp.Instance;
            var lm = LevelManager.Instance;
            if (app == null || lm == null || lm.Level == null) { CoopPlugin.Say("[coop] snapshot: no level"); return null; }
            PatchTrace.Note("snapshot 1 start");
            var ss = app.SaveSystem;
            Level level = lm.Level;
            int levelId = 0; string levelName = ""; bool sandbox = false;
            try { levelId = lm.LevelConfig.LevelID.ID; levelName = lm.LevelConfig.DebugName; sandbox = level.IsSandboxLevel; } catch (Exception) { }

            if (_holdSince >= 0f)
            {
                CoopPlugin.Say("[coop] snapshot: the save is still being written (" + (Sys.Now - _holdSince).ToString("0") + " s); the join waits for it");
                return null;
            }
            if (_readyAt >= 0f && _holdPath != null && Sys.Now - _readyAt <= ReadyMaxAge && File.Exists(_holdPath))
            {
                _readyAt = -1f;
                PatchTrace.Note("snapshot 7 file ready");
                byte[] file = File.ReadAllBytes(_holdPath);
                DeleteOurs(_holdPath);
                if (levelId != _capLevel) CoopPlugin.Say("[coop] snapshot: the finished save is of level " + _capLevel + ", the host is in level " + levelId + " now; starting again");
                // run BG finale: after level.nuke (same level id, a new Level object) a rejoin got a save captured before the nuke
                // and showed the old museum (n.rooms host=17 here=30). The capture now also names the Level object.
                else if (level.Pointer != _capLevelPtr) CoopPlugin.Say("[coop] snapshot: the finished save is of an earlier load of level " + levelId + " (reloaded or nuked since); starting again");
                else if (file.Length >= MinSaveBytes) { LastSeq = _capSeq; return Pack(file, levelId, levelName, sandbox); }
                else CoopPlugin.Say("[coop] snapshot: the finished save is only " + file.Length + " bytes; starting again");
            }
            _readyAt = -1f;

            PatchTrace.Note("snapshot 2 FileInfo");
            SaveResult got = SaveResult.Success;
            IPlatformFileInfo fi = ss.GetLevelFileInfo(HostName, out got);
            string path = PathOf(fi);
            if (fi == null || string.IsNullOrEmpty(path)) { CoopPlugin.Say("[coop] snapshot: the game gave no file for the snapshot save (" + got + ")"); return null; }
            DeleteOurs(path);
            DeleteStale(Path.GetDirectoryName(path), HostPrefix, ref _staleSaves);
            var data = new LevelSaveData();
            PatchTrace.Note("snapshot 3 CreateSaveData");
            LevelSaveDataCreator.CreateSaveData(level, ref data);
            _table = IdAlign.HostCapture(out _saveNext);   // same moment as the save data
            _capSeq = Runner.Session != null ? Runner.Session.Seq : -1; _capLevel = levelId; _capLevelPtr = level.Pointer;   // the stream number the save data is at (batch 32b)
            PatchTrace.Note("snapshot 4 SaveFileHeader");
            var header = new SaveFileHeader(ref data);
            try { header.SetFilePath(fi, HostName); } catch (Exception ex) { CoopPlugin.Say("[coop] snapshot: SetFilePath: " + ex.Message); }
            SaveAsName = HostName;
            Hold(path);
            CoopPlugin.Say("[coop] snapshot: writing to " + path);
            SaveResult res;
            try
            {
                PatchTrace.Note("snapshot 5 SaveRepairedLevel");
                res = ss.SaveRepairedLevel(ref data, ref header);
                PatchTrace.Note("snapshot 6 SaveRepairedLevel returned " + res);
            }
            catch (Exception)
            {
                SaveAsName = null; _holdSince = -1f; _holdPath = null;
                throw;
            }
            CoopPlugin.Say("[coop] snapshot: level " + levelId + " save started (SaveRepairedLevel returned " + res + "); the joiner is asked to retry while it is written");
            // run BG gaps-edges: every join was refused because the game said "a save is already in progress (active type
            // Metagame, 0 queued)" and that save never ended. Say so with the save system's state, so a run names it.
            bool busyNow = SaveBusy(ss);
            if (busyNow) { _busyStarts++; CoopPlugin.Say("[coop] snapshot: the game's save system is busy with another save (" + _busyStarts + " start(s) in a row; " + QueueState() + ", in progress " + SafeBool(() => ss.IsSaveInProgress) + ", pending " + SafeBool(() => ss.IsSavePending) + ")"); }
            else _busyStarts = 0;
            return null;
        }

        static byte[] _table; static long _saveNext;
        static int _busyStarts;
        static string SafeBool(Func<bool> f) { try { return f() ? "yes" : "no"; } catch (Exception) { return "?"; } }
        static long _capSeq = -1; static int _capLevel; static IntPtr _capLevelPtr;
        /// <summary>The host stream number the bytes last returned by HostSave were captured at (MuseumBridge.SnapshotSeq, Core ISnapshotSeq):
        /// the game writes the file seconds after the capture, and the stream entries numbered meanwhile are replayed to the joiner (batch 32b).</summary>
        public static long LastSeq = -1;

        static byte[] Pack(byte[] file, int levelId, string levelName, bool sandbox)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(Magic); w.Write(Format);
            w.Write(MuseumBridge.Instance != null ? MuseumBridge.Instance.GameVersion : "");
            w.Write(levelId); w.Write(levelName ?? ""); w.Write(sandbox);
            w.Write(GameIds.Next);
            w.Write(_saveNext);
            var t = _table ?? new byte[0]; w.Write(t.Length); w.Write(t);
            w.Write(SandboxSync.HostCapture() ?? "");
            w.Write(file.Length); w.Write(file);
            w.Flush();
            CoopPlugin.Say("[coop] snapshot: level " + levelId + " (" + levelName + "), save " + file.Length + " bytes, next id " + GameIds.Next);
            return ms.ToArray();
        }

        static string PathOf(IPlatformFileInfo fi)
        {
            if (fi == null) return null;
            try { var p = fi.TryCast<PlatformFileInfo>(); if (p != null && !string.IsNullOrEmpty(p._fullPath)) return p._fullPath; } catch (Exception) { }
            try { var s = fi.TryCast<IPlatformStorageInfo>(); return s != null ? s.GetDebugName() : null; } catch (Exception) { return null; }
        }

        /// <summary>Delete our snapshot file and any backups or temp files the game made next to it (names start with ours).</summary>
        static void DeleteOurs(string path)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir, HostName + "*"))
                    if (IsOurs(Path.GetFileName(f), HostName)) { try { File.Delete(f); } catch (Exception) { } }
            }
            catch (Exception) { }
        }

        static string QueueState()
        {
            try
            {
                var ss = GameApp.Instance.SaveSystem;
                int q = ss.SaveQueue != null ? ss.SaveQueue.Count : -1;
                int e = ss.ActiveErrorTickets != null ? ss.ActiveErrorTickets.Count : -1;
                return "queue " + q + ", error tickets " + e + (ss.IsErrorTicketPending ? " (pending)" : "");
            }
            catch (Exception) { return "queue ?"; }
        }

        static bool SaveBusy()
        {
            try { var app = GameApp.Instance; return app != null && SaveBusy(app.SaveSystem); } catch (Exception) { return false; }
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
                p.SaveNext = r.ReadInt64();
                // lengths are checked against the bytes left, so a bad length cannot allocate its whole count
                int tn = r.ReadInt32();
                if (tn < 0 || tn > bytes.Length - r.BaseStream.Position) { why = "snapshot id table length " + tn + " is out of range"; return null; }
                p.IdTable = r.ReadBytes(tn);
                p.SandboxSettings = r.ReadString();
                int n = r.ReadInt32();
                if (n < 0 || n > bytes.Length - r.BaseStream.Position) { why = "snapshot truncated (save length " + n + ", " + (bytes.Length - r.BaseStream.Position) + " bytes left)"; return null; }
                p.File = r.ReadBytes(n);
                if (p.File.Length < MinSaveBytes) { why = "the host's save is empty or cut off (" + p.File.Length + " bytes); not loading it"; return null; }
                if (p.File.Length != n) { why = "snapshot truncated"; return null; }
                return p;
            }
            catch (Exception ex) { why = "unreadable snapshot: " + ex.Message; return null; }
        }
    }
}
