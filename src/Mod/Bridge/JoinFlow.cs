using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using FullInspector.Internal;
using FullSerializerSave;
using TH20;
using TwoPointCoop.Core;
using UnityEngine;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Bridge
{
    // The client side of a join, from "the host's save arrived" to "the host's level is up" (docs/BRIDGE.md, Join flow).
    // A client can be anywhere when the save arrives: at the main menu (no Metagame at all), in the other game mode, in
    // its own sandbox or career hospital, or already in the host's level (resync, rejoin). Each frame Pump calls
    // AdvanceJoin, which moves one step at a time and gives every wait a timeout:
    //
    //   Decide -> (LeavingGame: App.QuitToMenuDontSave, after saving this copy's own hospital the game's own way)
    //          -> (StartingMode: OpeningScreen.OnSandboxPressed / OnContinuePressed, the main menu's own buttons)
    //          -> StartJoinLoad: App.LoadLevel(host config, scratch save header, ignoreSave:false, saveOldLevel:false)
    //
    // What can be written to disk on the client (nothing else is):
    // * Application.temporaryCachePath/coop/: coopsnap-<pid>-join.sav (the host's level save) and coopsandbox-<pid>.set (its
    //   sandbox settings), named per process so test copies on one PC never share a file; deleted once the load is over.
    // * Joining a sandbox host: an empty folder Sandbox/<hash of "TwoPointCoop-join"> under the game's cloud save folder,
    //   because SaveSystem lists the current sandbox's folder as soon as the settings become current (Directory.GetFiles
    //   throws on a missing folder). Saves are blocked while the host's data is loaded, so it stays empty; it has no
    //   sandbox.set, so the sandbox menu never lists it.
    // * Before leaving its own hospital for the host's, the client saves that hospital (QuickSaveInstantly / metagame
    //   save), into its own slot, exactly as quitting to the menu with "save" would.
    public sealed partial class GameBridge
    {
        sealed class JoinPlan
        {
            public string LevelId;
            public bool Sandbox;
            public byte[] SandboxBlob;
            public readonly List<uint> Dlc = new List<uint>();
            public byte[] File;
            public BindManifest Manifest;
        }

        enum JoinStep { Idle, Decide, LeavingGame, StartingMode, Loading }

        /// <summary>Name given to the host's sandbox settings on a client. Its save folder (a hash of the name) is never a
        /// sandbox of the player's.</summary>
        internal const string JoinSandboxName = "TwoPointCoop-join";
        const float BusySeconds = 120f, LeaveSeconds = 120f, ModeSeconds = 180f, FallbackSeconds = 20f;

        JoinPlan _join;
        JoinStep _joinStep;
        float _joinStepAt;
        string _joinPhase;
        bool _modeFallbackTried;
        /// <summary>The sandbox metagame this copy made fresh for a join (never saved).</summary>
        Metagame _joinMetagame;
        /// <summary>The level loaded from the host's snapshot and the metagame it was loaded into. While either is the
        /// game's current one, no save is written (the host's hospital, or host rewards in this player's career, would land
        /// in the player's slots).</summary>
        Level _hostLevel;
        Metagame _hostMetagame;
        /// <summary>True only while the join flow saves this player's own hospital before leaving it.</summary>
        static bool _savingOwn;

        bool JoinLoading { get { return _join != null && _joinStep == JoinStep.Loading; } }

        /// <summary>What the join is waiting for (null when no join is in progress), for logs and the test bot.</summary>
        public string JoinPhase { get { return _join == null ? null : _joinPhase; } }

        /// <summary>The host's hospital (or a career metagame that played it) is what the game has loaded now.</summary>
        internal bool HostDataLoaded
        {
            get
            {
                var app = Game.App;
                if (app == null) return false;
                return (_hostLevel != null && app.Level == _hostLevel) || (_hostMetagame != null && app.Metagame == _hostMetagame);
            }
        }

        internal bool HostLevelShown { get { var app = Game.App; return app != null && _hostLevel != null && app.Level == _hostLevel; } }

        /// <summary>Every save path (autosave, quicksave, save-as, metagame save) is skipped while true: a live client, a join
        /// in progress, or the host's data still loaded after the session ended.</summary>
        internal static bool SavesBlocked
        {
            get
            {
                var b = Instance;
                if (b == null || _savingOwn) return false;
                return b.Role == CoopRole.Client || b._join != null || b.HostDataLoaded || b.OrphanLoadInFlight;
            }
        }

        /// <summary>S47-2: a quicksave (pause menu button, quicksave key) or save-as the player asked for was skipped because saves are
        /// blocked: say so (one log line and toast per press; the toast queue folds repeats). QuickSaveDeferred also runs at the end of a
        /// fresh level load (App.cs:1059, IsLoading still set): not a player's save, no toast.</summary>
        internal static void NoteSaveRefused(string what)
        {
            try
            {
                var b = Instance; if (b == null) return;
                var app = Game.App;
                string toast = Core.Coop.LoadGuard.SaveRefusal(SavesBlocked, b.Role == CoopRole.Client || b._join != null, true, app != null && app.IsLoading);
                if (toast == null) return;
                Log.Write("BRIDGE save guard: refused " + what + " (" + (b.Role == CoopRole.Client || b._join != null ? "co-op client" : "the host's hospital is still loaded") + ")");
                CoopUi.Toast(toast, Core.Coop.ToastKind.Warn);
            }
            catch (Exception ex) { Log.Error("NoteSaveRefused", ex); }
        }

        // ---- host: the sandbox settings ride in the snapshot ------------------------------------------------------------

        /// <summary>The host's current SandboxSettings as the bytes of a sandbox.set file, serialised the way
        /// SandboxSaveManager.SaveSandboxSettings does (its own fsSerializer, so asset references travel as asset ids),
        /// without writing anything. Empty on failure (the client then falls back to default settings for the level).</summary>
        static byte[] EncodeSandboxSettings(SandboxSettings settings)
        {
            try
            {
                var mgr = Game.App.SandboxSaveManager;
                var ser = (fsSerializer)Refl.Get(mgr, "_serializer");
                fsData data;
                fsResult res;
                try
                {
                    fiSerializationManager.IsInSaveOrLoad = true;
                    fiSerializationManager.DisableAutomaticSerialization = true;
                    res = ser.TrySerialize(settings, out data);
                }
                finally
                {
                    fiSerializationManager.DisableAutomaticSerialization = false;
                    fiSerializationManager.IsInSaveOrLoad = false;
                }
                if (res.Failed || data == null) { Log.Write("BRIDGE sandbox settings: serialise failed: " + res.FormattedMessages); return new byte[0]; }
                string json = fsJsonPrinter.CompressedJson(data);
                var ms = new MemoryStream();
                var w = new BinaryWriter(ms);
                w.Write(50159747054UL);   // SandboxSaveManager.Magic
                w.Write(5);               // SandboxSaveManager.Version (1.30.0)
                w.Write(json);
                w.Flush();
                return ms.ToArray();
            }
            catch (Exception ex) { Log.Error("EncodeSandboxSettings", ex); return new byte[0]; }
        }

        // S34-B1: the settings last applied to the running level. SandboxMenu edits SandboxSaveManager.CurrentSettings in place while the
        // host plays it (SandboxMenu.IsPlayingLevel) and closing the menu does not undo unapplied edits, so encoding the live object at a
        // join or resync sent clients settings the host's own level never got. Taken after every SandboxSettings.Apply (the level load in
        // SandboxStateInHospital.OnLevelLoaded, and SandboxMenu.ApplyAndSaveSettings while playing).
        static SandboxSettings _appliedSettings;
        static byte[] _appliedBlob;

        internal static void NoteSandboxSettingsApplied(SandboxSettings s)
        {
            if (s == null || !ReferenceEquals(s, SandboxSaveManager.CurrentSettings) || s.Name == JoinSandboxName) return;   // a client's copy of the host's settings is not this player's own
            byte[] b = EncodeSandboxSettings(s);
            if (b.Length == 0) return;
            _appliedSettings = s; _appliedBlob = b;
        }

        /// <summary>Host: the settings blob for a snapshot: the last applied copy of the current settings, or (never applied while this
        /// mod ran) the current object as it is.</summary>
        static byte[] HostSandboxBlob(SandboxSettings current)
        {
            if (ReferenceEquals(current, _appliedSettings) && _appliedBlob != null) return _appliedBlob;
            Log.Write("BRIDGE sandbox settings: no applied copy of the current settings; sending them as they are");
            return EncodeSandboxSettings(current);
        }

        /// <summary>Client: the host's settings, read by the game's own SandboxSaveManager.LoadSandboxSave from a scratch
        /// file (it runs SandboxSettings.RestoreFromSave). Renamed to <see cref="JoinSandboxName"/>. Null when the blob is
        /// missing or does not load (S34-B3: the join then fails; default settings would run another game than the host's).</summary>
        static SandboxSettings DecodeSandboxSettings(byte[] blob)
        {
            var app = Game.App;
            SandboxSettings s = null;
            if (blob == null || blob.Length == 0) return null;
            try
            {
                string path = Path.Combine(ScratchDir(), JoinSandboxFile);
                File.WriteAllBytes(path, blob);
                s = Refl.Call(app.SandboxSaveManager, "LoadSandboxSave", path) as SandboxSettings;
            }
            catch (Exception ex) { Log.Error("DecodeSandboxSettings", ex); }
            if (s != null) s.Name = JoinSandboxName;
            return s;
        }

        /// <summary>Client: the last sandbox settings blob the host sent (S34-B4: a refused edit is undone from it).</summary>
        static byte[] _hostSandboxBlob;

        /// <summary>Client: put the host's settings back into <paramref name="edited"/> after a refused SandboxMenu apply, so the
        /// unapplied edits do not stay in memory (and are not saved by Keep playing solo). Name and display name stay.</summary>
        internal static bool RestoreHostSandboxSettings(SandboxSettings edited)
        {
            if (edited == null || _hostSandboxBlob == null) return false;
            SandboxSettings host = DecodeSandboxSettings(_hostSandboxBlob);
            if (host == null) return false;
            foreach (FieldInfo f in typeof(SandboxSettings).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (f.Name == "Name" || f.Name == "DisplayName" || f.Name == "_config" || f.Name == "_thumbnail" || typeof(Delegate).IsAssignableFrom(f.FieldType)) continue;
                f.SetValue(edited, f.GetValue(host));
            }
            return true;
        }

        // ---- client, test runs only: sandbox mode started before the host's join info arrives ------------------------------
        // (docs/TEST-SPEED.md Round 2). On the PC the client boots next to a host that still loads its level, and sat at the main
        // menu until the join info came; the join then pressed Sandbox and waited for the map. The test bot (wait-session, when
        // the scenario's host starts a new sandbox) presses it early instead; Decide then finds the map up and loads the host's
        // level at once. Once per process; players never take this path.
        float _prewarmAt = -1f;
        bool _prewarmMeta;   // the metagame the early press makes is fresh (LoadAsync ignoreSave:true), as WaitMode's is

        internal void PrewarmSandbox()
        {
            var app = Game.App;
            if (_prewarmAt >= 0f) return;
            if (_join != null || Role != CoopRole.Solo)
            {
                // S48-1: the host's join info came first (normal on the PC: the host listens before this copy's menu is up), so the
                // join's Decide presses Sandbox itself as soon as the menu is ready; nothing to prewarm. Say so once per process.
                _prewarmAt = Time.realtimeSinceStartup;
                Log.Write("BRIDGE join: test run: sandbox prewarm not used (the host's join info came before the early press could run, "
                    + Time.realtimeSinceStartup.ToString("0.0") + " s after start); the join starts the mode itself");
                return;
            }
            if (app == null || !AtMainMenu(app)) return;
            _prewarmAt = Time.realtimeSinceStartup;
            OwnLoadDepth++;   // ClientLoadGuard: the join flow's own press
            try { Refl.Call(app.OpeningScreen, "OnSandboxPressed"); _prewarmMeta = true; }
            catch (Exception ex) { Log.Write("BRIDGE join: test run: early OnSandboxPressed failed (" + ex.Message + "); the join starts the mode itself"); return; }
            finally { OwnLoadDepth--; }
            Log.Write("BRIDGE join: test run: starting sandbox mode while the host loads (the join then finds the map up)");
        }

        // ---- client: the join state machine -----------------------------------------------------------------------------

        void BeginJoin(JoinPlan plan)
        {
            _join = plan;
            _orphanLeave = false;   // joining again: a leave chosen during an earlier load no longer applies
            _modeFallbackTried = false;
            JoinTimeline.Mark("info");
            Log.Write("BRIDGE join: host level " + plan.LevelId + (plan.Sandbox ? " (sandbox)" : " (career)") + ", save " + plan.File.Length + " bytes");
            SetStep(JoinStep.Decide, "checking what this copy has loaded");
            AdvanceJoin();
        }

        void SetStep(JoinStep step, string phase)
        {
            if (step != _joinStep || phase != _joinPhase) Log.Write("BRIDGE join: " + phase);
            if (step != _joinStep) _joinStepAt = Time.realtimeSinceStartup;
            _joinStep = step;
            _joinPhase = phase;
        }

        float StepAge { get { return Time.realtimeSinceStartup - _joinStepAt; } }

        void JoinFail(string why)
        {
            Log.Write("BRIDGE join failed: " + why);
            FinishLoad(false);
        }

        /// <summary>Called by FinishLoad: the join is over either way.</summary>
        void EndJoin(bool ok)
        {
            if (_join == null) return;
            if (!ok && !HostLevelShown && !_joinLoadInFlight)
            {
                // a failed load must not leave the scratch settings current on the sandbox map (but while the game's restore still runs
                // it reads them: the orphaned load clears them when it ends, S27-J1)
                ClearJoinSettings();
                // nor leave this player's own career (or the sandbox metagame) counted as the host's: saves stayed blocked and host
                // rewards were mirrored into it (S27-J3)
                _hostLevel = null; _hostMetagame = null;
            }
            _join = null;
            _joinStep = JoinStep.Idle;
            _joinPhase = null;
            // the scratch save and settings are not needed once the load is over; while the game's load coroutine may still
            // read them (a session that ended mid-load), JoinLoadTick deletes them when it ends
            if (!_joinLoadInFlight) DeleteScratch(false, true);
        }

        // ---- client: a failed restore must never touch this player's saves (sweep 24, S24-S1) ------------------------------
        // App.LoadLevelCoroutine, when the restore throws, calls BackupSaveBox.ShowLevelBackup(host level config, ...), which works on
        // this copy's own slot (SaveSystem.CurrentSaveSlot): with no backup it deletes the player's save of that level at once
        // (DeleteLevelSave, deleteBackups:true), with one its buttons delete it or overwrite it with the backup. The host's level
        // is not the player's, so while our load is in flight that box is never shown and the join fails cleanly instead.

        /// <summary>Set by StartJoinLoad just before App.LoadLevel; cleared by JoinLoadTick when the game's load is over (it
        /// outlives a join cancelled mid-load, as the coroutine keeps running).</summary>
        static bool _joinLoadInFlight;
        static bool _inFlightSawLoading;

        /// <summary>Test bot (kill-link when=loading, S35-T2): the game's load of the host's level has started and is not over.</summary>
        internal static bool JoinLevelLoadInFlight { get { return _joinLoadInFlight; } }

        /// <summary>A load of the host's snapshot is in progress (the join flow's load step, or its coroutine still running).</summary>
        internal static bool JoinLoadInProgress
        {
            get { var b = Instance; return _joinLoadInFlight || (b != null && b.JoinLoading); }
        }

        /// <summary>Bridge_BackupLevelBox: the game would offer to delete or restore this player's save of the host's level.</summary>
        internal void RefuseLevelBackupBox(string levelId)
        {
            Log.Write("BRIDGE join: the game could not restore the host's save of " + levelId + "; its backup box (which deletes or replaces"
                + " this copy's own save of that level) was not shown and no save of this player was touched");
            _joinLoadInFlight = false;   // the coroutine is past the restore: the scratch file is free
            if (_join != null)
            {
                Core.Coop.CoopSession.LoadFailure = "the host's save could not be loaded on this copy (your own saves were not touched)";
                Core.Coop.CoopSession.LoadFailurePermanent = true;   // the same save fails the same way on every try (S27-J2)
                JoinFail("the game could not restore the host's save of " + levelId);
            }
            else { DeleteScratch(false, true); if (_orphanLoad) EndOrphanLoad("its restore failed"); }
        }

        /// <summary>Once per frame (Pump): notices the end of the game's load coroutine for the host's snapshot.</summary>
        void JoinLoadTick(App app)
        {
            if (!_joinLoadInFlight) return;
            if (app.IsLoading) { _inFlightSawLoading = true; return; }
            if (!_inFlightSawLoading && Time.realtimeSinceStartup - _loadStarted <= 5f) return;
            _joinLoadInFlight = false;
            if (_join == null) DeleteScratch(false, true);
            if (_orphanLoad) EndOrphanLoad("the load ended without the level");
        }

        // ---- client: a session that ended while the game was loading the host's level (sweep 27, S27-J1) -----------------------
        // The game's load coroutine can't be stopped: the host's hospital still arrives after the link was lost or the player left.
        // CancelJoin hands the load to a one-shot handler, so that hospital is remembered as the host's (never saved here) and is then
        // paused with the co-op banner and "Keep playing solo", as after a session that ended in the level, or quit to the menu
        // without saving when the player chose to leave. The sandbox settings stay current until then (the restore reads them).

        bool _orphanLoad, _orphanSandbox, _orphanLeave, _orphanLanded;
        float _orphanLandedAt;

        /// <summary>The game is still loading the host's level for a session that has ended.</summary>
        internal bool OrphanLoadInFlight { get { return _orphanLoad || _orphanLanded; } }

        /// <summary>CoopRunner.GiveUp while the host's level still loads: quit to the menu, unsaved, once it is up.</summary>
        internal void LeaveAfterOrphanLoad()
        {
            if (!OrphanLoadInFlight) return;
            _orphanLeave = true;
            Log.Write("BRIDGE join: the player left while the host's level was loading: back to the main menu, unsaved, once it is up");
        }

        void OrphanLoad()
        {
            var app = Game.App;
            _orphanLoad = true; _orphanLanded = false;
            _orphanSandbox = _join != null && _join.Sandbox;
            if (app != null) { app.OnLevelLoaded -= OnLevelLoadedForSnapshot; app.OnLevelLoaded -= OnOrphanLevelLoaded; app.OnLevelLoaded += OnOrphanLevelLoaded; }
            Log.Write("BRIDGE join: the game is still loading the host's level; it will stay the host's (paused, never saved) when it arrives");
        }

        void OnOrphanLevelLoaded(Level level, bool restored)
        {
            if (Game.App != null) Game.App.OnLevelLoaded -= OnOrphanLevelLoaded;
            if (!_orphanLoad) return;
            _orphanLoad = false;
            _joinLoadInFlight = false;
            try { _hostLevel = level; ApplyJoinSandboxSettings(level, restored, _orphanSandbox); }
            catch (Exception ex) { Log.Error("join: orphaned level loaded", ex); }
            if (_join == null) DeleteScratch(false, true);
            _orphanLanded = true; _orphanLandedAt = Time.realtimeSinceStartup;
            Log.Write("BRIDGE join: the host's level arrived after the session ended");
        }

        void EndOrphanLoad(string why)
        {
            if (Game.App != null) Game.App.OnLevelLoaded -= OnOrphanLevelLoaded;
            _orphanLoad = false; _orphanLeave = false;
            if (_join == null && !HostLevelShown) { ClearJoinSettings(); _hostLevel = null; _hostMetagame = null; }
            Log.Write("BRIDGE join: the host's level did not arrive after the session ended (" + why + ")");
        }

        /// <summary>Once per frame (Pump): an orphaned host level that is up gets paused (or left, as the player chose).</summary>
        void OrphanTick(App app)
        {
            if (!_orphanLanded) return;
            if (_join != null) { _orphanLanded = false; _orphanLeave = false; return; }   // a new join took over: it reloads or replaces it
            if (app.IsLoading || App.IsQuitting) return;
            if (!InLevel || !HostLevelShown)
            {
                if (Time.realtimeSinceStartup - _orphanLandedAt > 30f) { _orphanLanded = false; _orphanLeave = false; }
                return;
            }
            _orphanLanded = false;
            if (_orphanLeave)
            {
                _orphanLeave = false;
                Log.Write("BRIDGE join: leaving the host's hospital (it finished loading after the player left) for the main menu without saving");
                try { app.QuitToMenuDontSave(); } catch (Exception ex) { Log.Error("join: leave after load", ex); }
                return;
            }
            if (Role == CoopRole.Client) return;   // a new session is live (it will send its own save)
            ApplyDepth++;
            try { var gt = Game.GameTime; if (gt != null && !gt.IsPausedByUser) gt.IsPausedByUser = true; }
            catch (Exception ex) { Log.Error("orphaned level pause", ex); }
            finally { ApplyDepth--; }
            Log.Write("BRIDGE session ended during the load: the host's hospital stays loaded here, paused and never saved");
        }

        static void ClearJoinSettings()
        {
            if (SandboxSaveManager.CurrentSettings != null && SandboxSaveManager.CurrentSettings.Name == JoinSandboxName)
                try { SandboxSaveManager.CurrentSettings = null; } catch (Exception) { }
        }

        /// <summary>EndSession: drop a join still in progress (the session is gone, nobody waits for it).</summary>
        void CancelJoin(string why)
        {
            if (_loadDone == null && _join == null) return;
            Log.Write("BRIDGE join cancelled: " + why);
            _loadDone = null;
            if (Game.App != null) Game.App.OnLevelLoaded -= OnLevelLoadedForSnapshot;
            if (_joinLoadInFlight && !_orphanLoad) OrphanLoad();   // the game goes on loading the host's level (S27-J1)
            EndJoin(false);
        }

        static bool AtMainMenu(App app) { return app.GameMode == null && app.OpeningScreen != null && !app.IsLoading && !App.IsQuitting; }

        static bool SandboxMapReady(App app)
        {
            if (!(app.GameMode is GameModeSandbox) || app.IsLoading) return false;
            MetagameMap m = app.MetagameMap;
            return m != null && m.IsReadyToStart && m.StateMachine != null && m.StateMachine.TopState is SandboxStatePlayer;
        }

        static bool CareerMapReady(App app)
        {
            if (!(app.GameMode is GameModeCareer) || app.IsLoading) return false;
            MetagameMap m = app.MetagameMap;
            return app.Metagame != null && m != null && m.IsReadyToStart;
        }

        internal void AdvanceJoin()
        {
            if (_join == null || _loadDone == null) return;
            try
            {
                switch (_joinStep)
                {
                    case JoinStep.Decide: Decide(); break;
                    case JoinStep.LeavingGame: WaitLeft(); break;
                    case JoinStep.StartingMode: WaitMode(); break;
                }
            }
            catch (Exception ex) { Log.Error("join step " + _joinStep, ex); FinishLoad(false); }
        }

        void Decide()
        {
            var app = Game.App;
            if (app.IsLoading || App.IsQuitting)
            {
                if (StepAge > BusySeconds) JoinFail("the game stayed busy (loading or quitting) for " + BusySeconds + " s");
                else SetStep(JoinStep.Decide, "waiting for the game to finish loading");
                return;
            }
            GameMode gm = app.GameMode;
            if (_join.Sandbox)
            {
                if (gm == null && _prewarmMeta && Time.realtimeSinceStartup - _prewarmAt < FallbackSeconds)
                {
                    SetStep(JoinStep.Decide, "waiting for the sandbox mode started early (menu fade)");   // never press it twice
                    return;
                }
                if (gm == null) { _prewarmMeta = false; StartMode(app, true); return; }
                if (!(gm is GameModeSandbox)) { LeaveGame(app, "the host plays a sandbox and this copy is in the career"); return; }
                if (app.Level != null)
                {
                    // already in the host's sandbox hospital (a resync or a rejoin): reload it in place
                    if (app.Level == _hostLevel && _joinMetagame != null && app.Metagame == _joinMetagame) { StartJoinLoad(app); return; }
                    LeaveGame(app, "this copy is in a sandbox hospital of its own");
                    return;
                }
                if (!SandboxMapReady(app))
                {
                    if (StepAge > ModeSeconds) JoinFail("the sandbox map did not become ready in " + ModeSeconds + " s");
                    else SetStep(JoinStep.Decide, "waiting for the sandbox map");
                    return;
                }
                if (_prewarmMeta && _joinMetagame == null && app.Metagame != null)
                {
                    _joinMetagame = app.Metagame;   // the early press's fresh metagame, as WaitMode takes it
                    JoinTimeline.Mark("map");
                    Log.Write("BRIDGE join: sandbox map is up (started early by the test run)");
                }
                _prewarmMeta = false;
                if (app.Metagame == null || app.Metagame != _joinMetagame)
                {
                    // what SandboxStateInHospital.Enter does for a new sandbox: a fresh metagame (not saved; GameModeSandbox writes nothing here)
                    app.GameMode.LoadMetagame(true, 0);
                    _joinMetagame = app.Metagame;
                    if (_joinMetagame == null) { JoinFail("could not create a sandbox metagame"); return; }
                    Log.Write("BRIDGE join: fresh sandbox metagame for the host's sandbox (never saved)");
                }
                StartJoinLoad(app);
                return;
            }
            // career host: this player's own career must be loaded (any slot); its unlocks decide the build menu
            if (gm == null)
            {
                if (app.SaveSystem.MostRecentMetagameSaveSlotIndex < 0)
                {
                    Core.Coop.CoopSession.LoadFailure = "the host is playing a career and you haven't started one on this computer yet. Start a career once (any level), then join again";
                    Core.Coop.CoopSession.LoadFailurePermanent = true;
                    JoinFail("the host plays the career and this copy has no career save to continue: start a career once on this copy, then join"); return;
                }
                StartMode(app, false);
                return;
            }
            if (!(gm is GameModeCareer)) { LeaveGame(app, "the host plays the career and this copy is in a sandbox"); return; }
            if (app.Level == null && !CareerMapReady(app))
            {
                if (StepAge > ModeSeconds) JoinFail("the career map did not become ready in " + ModeSeconds + " s");
                else SetStep(JoinStep.Decide, "waiting for the career map");
                return;
            }
            if (app.Metagame == null) { JoinFail("career mode has no metagame"); return; }
            StartJoinLoad(app);
        }

        /// <summary>Save this player's own hospital (never the host's), the way quitting to the menu with save does.</summary>
        void SaveOwnGame(App app)
        {
            if (HostDataLoaded || app.Metagame == null) return;
            try
            {
                if (app.GameMode != null && !app.GameMode.AllowGameToBeSaved()) return;
                _savingOwn = true;
                if (app.Level != null)
                {
                    if (app.Level.FinanceManager != null && app.Level.FinanceManager.IsBankrupt) return;
                    app.QuickSaveInstantly();
                    Log.Write("BRIDGE join: saved this copy's own hospital " + app.Level.Config.UniqueId + " before leaving it");
                }
                else
                {
                    app.SaveMetagameInstantly();
                    Log.Write("BRIDGE join: saved this copy's own metagame before leaving it");
                }
            }
            catch (Exception ex) { Log.Error("join: own save", ex); }
            finally { _savingOwn = false; }
        }

        void LeaveGame(App app, string why)
        {
            SaveOwnGame(app);
            app.QuitToMenuDontSave();
            SetStep(JoinStep.LeavingGame, "leaving the current game for the main menu (" + why + ")");
        }

        void WaitLeft()
        {
            var app = Game.App;
            if (AtMainMenu(app)) { SetStep(JoinStep.Decide, "at the main menu"); Decide(); return; }
            if (StepAge > LeaveSeconds) JoinFail("did not get back to the main menu in " + LeaveSeconds + " s");
        }

        void StartMode(App app, bool sandbox)
        {
            if (!AtMainMenu(app))
            {
                if (StepAge > BusySeconds) JoinFail("no game mode is loaded and the main menu is not up after " + BusySeconds + " s");
                else SetStep(JoinStep.Decide, "waiting for the main menu");
                return;
            }
            // the main menu's own buttons: they fade the menu out and run GameMode.LoadAsync (sandbox: fresh metagame,
            // nothing saved; career "Continue": the most recent slot, loaded, not overwritten)
            string button = sandbox ? "OnSandboxPressed" : "OnContinuePressed";
            OwnLoadDepth++;   // ClientLoadGuard: the join flow's own presses of the menu buttons
            try
            {
                try { if (sandbox) Refl.Call(app.OpeningScreen, "OnSandboxPressed"); else Refl.Call(app.OpeningScreen, "OnContinuePressed"); }
                catch (Exception ex) { Log.Write("BRIDGE join: OpeningScreen." + button + " failed (" + ex.Message + "); starting the mode directly"); StartModeDirect(app, sandbox); }
            }
            finally { OwnLoadDepth--; }
            JoinTimeline.Mark("mode");
            SetStep(JoinStep.StartingMode, sandbox ? "starting sandbox mode from the main menu" : "continuing this copy's career (slot " + (app.SaveSystem.MostRecentMetagameSaveSlotIndex + 1) + ") from the main menu");
        }

        /// <summary>Fallback when the menu button did not start anything: what OpeningScreen.StartSandbox/StartGame do after their fade.</summary>
        static void StartModeDirect(App app, bool sandbox)
        {
            if (app.GameMode != null) return;
            if (sandbox) { app.SetGameMode<GameModeSandbox>(); app.StartCoroutine(app.GameMode.LoadAsync(true, 0)); }
            else { app.SetGameMode<GameModeCareer>(); app.StartCoroutine(app.GameMode.LoadAsync(false, app.SaveSystem.MostRecentMetagameSaveSlotIndex)); }
        }

        void WaitMode()
        {
            var app = Game.App;
            bool ready = _join.Sandbox ? SandboxMapReady(app) : CareerMapReady(app);
            if (ready)
            {
                if (_join.Sandbox) _joinMetagame = app.Metagame;   // LoadAsync(ignoreSave:true) made it fresh
                JoinTimeline.Mark("map");
                SetStep(JoinStep.Decide, _join.Sandbox ? "sandbox map is up" : "career map is up");
                Decide();
                return;
            }
            if (app.GameMode == null && !app.IsLoading && StepAge > FallbackSeconds)
            {
                if (_modeFallbackTried) { JoinFail("the game mode did not start (back at the main menu; a broken career save?)"); return; }
                _modeFallbackTried = true;
                Log.Write("BRIDGE join: the main menu did not start the mode in " + FallbackSeconds + " s; starting it directly");
                StartModeDirect(app, _join.Sandbox);
                _joinStepAt = Time.realtimeSinceStartup;
                return;
            }
            if (StepAge > ModeSeconds) JoinFail("the " + (_join.Sandbox ? "sandbox" : "career") + " map did not become ready in " + ModeSeconds + " s");
        }

        /// <summary>The context is right: check what the load needs, then App.LoadLevel with the host's file. Each refusal is a
        /// clean done(false) with a log line, never a half-started load.</summary>
        void StartJoinLoad(App app)
        {
            JoinPlan plan = _join;
            // No career check is made by App.LoadLevel itself (those live in the world-map menus), so a level this career has
            // not unlocked loads fine. What it does need is checked here.
            if (app.Metagame == null) { JoinFail("no metagame is loaded"); return; }
            LevelConfig cfg = app.Metagame.LevelList.GetLevelConfigByID(plan.LevelId);
            if (cfg == null)
            {
                Core.Coop.CoopSession.LoadFailure = "the host's hospital (" + plan.LevelId + ") isn't in this copy of the game (a missing DLC or an older game version?)";
                Core.Coop.CoopSession.LoadFailurePermanent = true;
                JoinFail("this copy has no level " + plan.LevelId); return;
            }
            foreach (uint d in plan.Dlc)
                if (!DLCUtils.IsDLCInstalled(d))
                {
                    Core.Coop.CoopSession.LoadFailure = "the host's hospital uses a DLC that isn't installed here (Steam app " + d + ")";
                    Core.Coop.CoopSession.LoadFailurePermanent = true;
                    JoinFail("the save needs DLC " + d + " which is not installed here"); return;
                }
            if (Application.CanStreamedLevelBeLoaded(cfg.SceneName) == false)
            {
                Core.Coop.CoopSession.LoadFailure = "the host's hospital map isn't in this install (a missing DLC or an older game version?)";
                Core.Coop.CoopSession.LoadFailurePermanent = true;
                JoinFail("scene " + cfg.SceneName + " is not in this install"); return;
            }

            SaveOwnGame(app);   // a career client in its own level: keep that level, as switching levels in the game would

            if (plan.Sandbox)
            {
                SandboxSettings s = DecodeSandboxSettings(plan.SandboxBlob);
                if (s == null)
                {
                    // S34-B3: the same blob fails the same way on every try (most likely another game version on one side)
                    Core.Coop.CoopSession.LoadFailure = (plan.SandboxBlob == null || plan.SandboxBlob.Length == 0)
                        ? "the host's sandbox settings did not arrive (the host could not write them)"
                        : "the host's sandbox settings would not load here (a different game version?)";
                    Core.Coop.CoopSession.LoadFailurePermanent = true;
                    JoinFail("the host's sandbox settings did not load (" + (plan.SandboxBlob == null ? 0 : plan.SandboxBlob.Length) + " bytes)"); return;
                }
                _hostSandboxBlob = plan.SandboxBlob;
                Directory.CreateDirectory(SandboxSaveManager.SavePathForSettings(s));   // SaveSystem lists it when the settings become current
                SandboxSaveManager.CurrentSettings = s;   // Level.IsSandbox() and the sandbox configs read this static during the restore
            }
            if (plan.Sandbox != (SandboxSaveManager.CurrentSettings != null)) { JoinFail("host " + (plan.Sandbox ? "plays a sandbox" : "plays the career") + " and this copy does not (Level.IsSandbox() reads a static)"); return; }

            string path = Path.Combine(ScratchDir(), JoinSnapName + ".sav");
            File.WriteAllBytes(path, plan.File);
            // SetFilePath computes a display name from Name with a regex, so Name must be set first (null threw ArgumentNullException
            // in the first in-game run). App.LoadLevelCoroutine only reads FilePath from a manually chosen header.
            var header = new SaveFileHeader { Name = "TwoPointCoop", LevelID = plan.LevelId };
            header.SetFilePath(path, JoinSnapName + ".sav");
            Role = CoopRole.Client;   // from here on the client role is live: the restore must not spawn, hire or save on its own
            _hostMetagame = app.Metagame;
            _sawLoading = false; _loadStarted = Time.realtimeSinceStartup;
            JoinTimeline.Mark("load");
            SetStep(JoinStep.Loading, "loading the host's level " + plan.LevelId);
            app.OnLevelLoaded += OnLevelLoadedForSnapshot;
            OwnLoadDepth++;   // ClientLoadGuard: the host's level is the one load a client makes
            _joinLoadInFlight = true; _inFlightSawLoading = false;   // BackupSaveBox guard, until the game's load coroutine is over
            try { app.LoadLevel(cfg, header, false, false); }
            finally { OwnLoadDepth--; }
            if (app.MetagameMap != null && app.MetagameMap.IsVisible) app.MetagameMap.CloseAfterLoad();
        }

        /// <summary>OnLevelLoaded of the host's level: what SandboxStateInHospital.OnLevelLoaded does (apply the sandbox settings:
        /// unlocks, illnesses, arrival rate, income multiplier), and remember the level so it is never saved here.</summary>
        void OnHostLevelLoaded(Level level, bool restored)
        {
            _hostLevel = level;
            ApplyJoinSandboxSettings(level, restored, _join != null && _join.Sandbox);
        }

        void ApplyJoinSandboxSettings(Level level, bool restored, bool sandbox)
        {
            SandboxSettings s = SandboxSaveManager.CurrentSettings;
            if (sandbox && s != null && level != null)
            {
                // The host ran SandboxSettings.Apply(level, playingLevel:false) when it started this sandbox: buy all plots (if
                // Plots == 1), balance, kudosh, Metagame.RemoveExcludedResearchProjects, then the unlocks. Plots and balance are in
                // the level save (and HostState); kudosh comes from the manifest (SyncPlots). The research exclusion is metagame
                // state, and this copy's sandbox metagame is fresh, so do it here, before the unlocks as the host did.
                if (level.Metagame != null && ReferenceEquals(level.Metagame, _joinMetagame))
                {
                    try { level.Metagame.RemoveExcludedResearchProjects(); } catch (Exception ex) { Log.Error("join: RemoveExcludedResearchProjects", ex); }
                }
                s.Apply(level, restored);
                Log.Write("BRIDGE join: sandbox settings applied (restored=" + restored + ", plots option " + s.Plots + ", rooms " + s.Rooms + ", items " + s.Items + ")");
            }
        }
    }
}
