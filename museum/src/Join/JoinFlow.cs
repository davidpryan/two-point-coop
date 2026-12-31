using System;
using System.Diagnostics;
using System.IO;
using TPS.Core;
using TPS.Game;
using TPS.Game.Save;

namespace TpmCoop
{
    /// <summary>
    /// The client side of a join (and of a resync), from "the host's save arrived" to "the host's museum is up". Ported from
    /// the Hospital JoinFlow (src/Mod/Bridge/JoinFlow.cs): one step per frame (Runner.Tick calls <see cref="Pump"/>), every
    /// wait has a timeout, every failure is a clean done(false) with a log line.
    ///
    ///   Decide -> (SavingOwn: this copy's own museum is saved the normal way, LevelManager.QuickSave, before it is left)
    ///          -> (LeavingMode: a sandbox menu or other mode -> GameApp.SwitchGameModeToFrontEnd)
    ///          -> (StartingCareer: main menu -> GameModeFrontend.OnContinueSaveSlot(most recent slot), the menu's own Continue)
    ///          -> Loading: career map  -> MetagameMapManager.ExecuteLoadLevel(host level, StartOrContinue)
    ///                      in a level  -> GameApp.QuickLoadRoutine(header of the host's file, host level)
///                      (a resync/rejoin while the host's museum is already loaded goes via LeavingMode and the career map)
    ///             with LevelManager.LoadSaveData / SaveSystem.GetSaveForLevel / DoesLevelSaveFileExist answering with the host's
    ///             file (SaveGuard.cs), so the game restores the HOST's museum, not this copy's save of that level.
    ///          -> done(true) once LevelManager has the level up (State Loaded, GameTime ready).
    ///
    /// What the client may write to disk: BepInEx\coop-scratch\coopsnap-<pid>.* (the host's file, deleted once no load reads it) and, when it joins from inside its
    /// own museum, that museum's normal save into its own slot (as the game's quicksave would). Nothing else: from the moment
    /// a join starts until the game is back at the main menu, every save path is blocked (SaveGuard.SavesBlocked), because
    /// the host's museum and any career progress made in it live in this copy's metagame in memory. Leaving co-op takes the
    /// client to the main menu without saving (<see cref="LeaveHostGame"/>). The career and its slots are never overwritten.
    ///
    /// Sandbox hosts: the client loads the host's museum inside its own career context [guess: the level save carries the
    /// museum; sandbox-only unlocks may show differently on the client]. A client with no career save cannot join.
    /// </summary>
    public static class JoinFlow
    {
        enum Step { Idle, Decide, SavingOwn, LeavingMode, StartingCareer, Loading }

        const double BusySeconds = 120, SaveSeconds = 60, ModeSeconds = 180, LoadSeconds = 300, SettleSeconds = 1.5;

        static readonly Stopwatch Clock = Stopwatch.StartNew();
        static Snapshot.Parsed _plan;
        static Action<bool> _done;
        static Step _step;
        static double _stepAt;
        static string _phase;
        static bool _savedOwn, _sawLoading;
        static IntPtr _prevLevel;
        static IntPtr _hostLevel;
        /// <summary>The client's id counter was moved to the client range for the level that is coming up (WaitLoaded).</summary>
        static bool _rangeSet;
        /// <summary>A newer host save that arrived while the game was loading the previous one; it starts when that load ends.</summary>
        static byte[] _queuedSave;
        static Action<bool> _queuedDone;
        /// <summary>A host museum was loaded into this game mode; saves stay blocked until the main menu.</summary>
        static bool _tainted;
        /// <summary>True only while this player's own museum is being saved before the join leaves it.</summary>
        public static bool SavingOwn;
        /// <summary>Batch 36b (Hospital S27-J1): the join ended (session gone, timeout) while the game was still loading the host's
        /// file. The redirect stays until that load ends, so the game finishes the host's museum rather than switching to this
        /// copy's save of that level half way; a newer host save waits for it (the scratch file must not change under it).</summary>
        static bool _orphanLoad;
        static double _orphanSince;
        /// <summary>This process's copy of the host's save is on disk and no longer needed once no load reads it.</summary>
        static bool _scratchLeft;

        // load redirect, read by SaveGuard while a join loads
        public static IPlatformFileInfo RedirectFile;
        public static SaveFileHeader RedirectHeader;
        public static int RedirectLevel;

        static double Now { get { return Clock.Elapsed.TotalSeconds; } }
        static double StepAge { get { return Now - _stepAt; } }

        public static bool InProgress { get { return _plan != null; } }
        public static string Phase { get { return _plan == null ? null : _phase; } }

        public static bool HostDataLoaded
        {
            get
            {
                if (_hostLevel == IntPtr.Zero) return false;
                try { var lm = LevelManager.Instance; return lm != null && lm.Level != null && lm.Level.Pointer == _hostLevel; }
                catch (Exception) { return false; }
            }
        }

        /// <summary>Every save path is skipped while true (SaveGuard).</summary>
        public static bool SavesBlocked
        {
            get
            {
                if (SavingOwn) return false;
                return InProgress || _tainted || HostDataLoaded || Runner.IsClient;
            }
        }

        /// <summary>Start loading the host's save. A newer save (a resync while a join or resync still runs) replaces the running
        /// plan: the old plan's done is dropped without a call (the session already moved to the new load and ignores it), the new
        /// done is the one that will be called, exactly once. If the game is in the middle of loading the old file, the new plan waits
        /// for that load to end (the scratch file must not change under it) and then starts with no own-museum save (whatever is
        /// loaded by then is the host's, never this player's).</summary>
        public static void Begin(byte[] save, Action<bool> done)
        {
            if (done == null) done = ok => { };
            if (_plan == null && _orphanLoad)
            {
                if (_queuedDone != null) CoopPlugin.Say("[coop] join: an even newer host save arrived; the waiting one is dropped");
                CoopPlugin.Say("[coop] join: the game is still loading the previous host save; this one starts when that load ends");
                _queuedSave = save; _queuedDone = done;
                return;
            }
            if (_plan != null)
            {
                _done = null;   // the old plan ends silently
                if (_queuedDone != null) CoopPlugin.Say("[coop] join: an even newer host save arrived; the waiting one is dropped");
                if (_step == Step.Loading)
                {
                    CoopPlugin.Say("[coop] join: a newer host save arrived while the previous one loads; it starts when that load ends");
                    _queuedSave = save; _queuedDone = done;
                    return;
                }
                CoopPlugin.Say("[coop] join: a newer host save arrived; it replaces the running join (" + _phase + ")");
                _queuedSave = null; _queuedDone = null;
                Start(save, done, true);
                return;
            }
            Start(save, done, false);
        }

        /// <param name="replace">True: a plan is running and not loading; the new one takes over its step (its own-museum save, mode
        /// changes and waits carry on as they are).</param>
        static void Start(byte[] save, Action<bool> done, bool replace)
        {
            string why;
            var p = Snapshot.Parse(save, out why);
            if (p == null)
            {
                CoopPlugin.Say("[coop] join: " + why);
                if (replace) { _done = null; Finish(false, "replaced by an unreadable save"); }
                done(false);
                return;
            }
            if (MuseumBridge.Instance != null && p.GameVersion != MuseumBridge.Instance.GameVersion)
                CoopPlugin.Say("[coop] join: host game version " + p.GameVersion + ", here " + MuseumBridge.Instance.GameVersion + " (the save may not load)");
            try
            {
                string dir = Snapshot.ScratchDir();
                foreach (var f in Directory.GetFiles(dir, Snapshot.ClientName + ".*")) { try { File.Delete(f); } catch (Exception) { } }
                string fileName = Snapshot.ClientName + Snapshot.Ext();
                File.WriteAllBytes(Path.Combine(dir, fileName), p.File);
                _scratchLeft = true;
                CoopPlugin.Say("[coop] join: host save written to scratch, " + p.File.Length + " bytes");
                PatchTrace.Note("join save " + p.File.Length + " bytes");
                RedirectFile = Snapshot.FileInfo(dir, fileName);
                RedirectHeader = ReadHeader(RedirectFile, p);
                RedirectLevel = p.LevelId;
            }
            catch (Exception ex)
            {
                CoopPlugin.Error("join: scratch file", ex);
                if (replace) { _done = null; Finish(false, "scratch file for the newer save failed"); }
                done(false);
                return;
            }
            // Batch 36b (Hospital S24-S1/S27-J1): once anything of the host's reached this game mode (a join or resync whose load
            // started, finished, or was cut off by a dropped link), what is loaded is never this player's own museum: a reconnect's
            // new join must not "save the own museum first", which wrote the host's museum into this player's slot for that level.
            bool hostHere = _tainted || _orphanLoad || HostDataLoaded;
            _tainted = true;
            CoopPlugin.Say("[coop] join: host level " + p.LevelId + " (" + p.LevelName + (p.Sandbox ? ", sandbox" : "") + "), save " + p.File.Length + " bytes");
            if (replace && _plan != null)
            {
                _plan = p; _done = done;   // same step, same waits; the new file is what the coming load reads
                return;
            }
            if (hostHere) CoopPlugin.Say("[coop] join: the host's museum (or a cut-off load of it) is loaded here; no own-museum save");
            _plan = p; _done = done; _savedOwn = hostHere; _sawLoading = false; _rangeSet = false; _earlyMoves = 0;
            SetStep(Step.Decide, "checking what this copy has loaded");
        }

        static SaveFileHeader ReadHeader(IPlatformFileInfo fi, Snapshot.Parsed p)
        {
            SaveFileHeader h = null;
            try { h = GameApp.Instance.SaveSystem.LoadLevelSaveFileHeader(fi); } catch (Exception ex) { CoopPlugin.Say("[coop] join: LoadLevelSaveFileHeader: " + ex.Message); }
            if (h == null) { h = new SaveFileHeader(fi); h.LevelID = p.LevelId; }
            try { h.SetFilePath(fi, Snapshot.ClientName); } catch (Exception) { }
            return h;
        }

        static void SetStep(Step s, string phase)
        {
            if (s != _step || phase != _phase) CoopPlugin.Say("[coop] join: " + phase);
            if (s != _step) _stepAt = Now;
            _step = s; _phase = phase;
        }

        /// <summary>Trying again cannot help: the session stops instead of reconnecting, and the player reads why.</summary>
        static void FinishForGood(string why)
        {
            TwoPointCoop.Core.Coop.CoopSession.LoadFailure = why; TwoPointCoop.Core.Coop.CoopSession.LoadFailurePermanent = true;
            Finish(false, why);
        }

        static void Finish(bool ok, string why)
        {
            var d = _done;
            if (!ok)
            {
                CoopPlugin.Say("[coop] join failed: " + why);
                // nothing of the host's reached the game (no load started): this copy's own game may save again
                // batch 36b: any issued load counts (the game may read the host's file on the frame the link drops)
                bool touched = _hostLevel != IntPtr.Zero || _step == Step.Loading;
                if (!touched) _tainted = false;
            }
            bool orphan = !ok && _step == Step.Loading && LoadInFlight();
            _plan = null; _done = null; _step = Step.Idle; _phase = null; _rangeSet = false;
            if (orphan)
            {
                _orphanLoad = true; _orphanSince = Now;
                CoopPlugin.Say("[coop] join: the game is still loading the host's museum; it reads the host's file until that load ends (saves stay blocked)");
            }
            else { RedirectFile = null; RedirectHeader = null; RedirectLevel = 0; }
            if (d != null) { try { d(ok); } catch (Exception ex) { CoopPlugin.Error("join callback", ex); } }
            if (_queuedSave != null && !_orphanLoad)
            {
                // a newer host save waited for this load: start it now. The old load reached the game, so there is no own museum to
                // save any more (only the host's data, or a failed load of it, is loaded)
                var s = _queuedSave; var qd = _queuedDone;
                _queuedSave = null; _queuedDone = null;
                Start(s, qd, false);
                if (_plan != null) _savedOwn = true;
            }
        }

        /// <summary>The session went away: drop a join still in progress.</summary>
        public static void Cancel(string why)
        {
            if (_plan == null)
            {
                if (_queuedSave != null) { CoopPlugin.Say("[coop] join: the host save waiting for the previous load is dropped: " + why); _queuedSave = null; _queuedDone = null; }
                return;
            }
            CoopPlugin.Say("[coop] join cancelled: " + why);
            _done = null;
            _queuedSave = null; _queuedDone = null;
            Finish(false, why);
        }

        /// <summary>Per frame (Runner.Tick, main thread).</summary>
        public static void Pump()
        {
            try
            {
                OrphanTick();
                PumpQuit();
                if (_scratchLeft && _plan == null && !_orphanLoad && !LoadInFlight()) { _scratchLeft = false; Snapshot.DeleteClientScratch(); }
                if (_tainted && _plan == null && !_orphanLoad && AtFrontend()) { _tainted = false; _hostLevel = IntPtr.Zero; CoopPlugin.Say("[coop] back at the main menu: saves allowed again"); }
                if (_plan == null) return;
                switch (_step)
                {
                    case Step.Decide: Decide(); break;
                    case Step.SavingOwn: WaitSaved(); break;
                    case Step.LeavingMode: if (AtFrontend()) SetStep(Step.Decide, "at the main menu"); else if (StepAge > ModeSeconds) Finish(false, "did not reach the main menu in " + ModeSeconds + " s"); break;
                    case Step.StartingCareer: WaitCareer(); break;
                    case Step.Loading: WaitLoaded(); break;
                }
            }
            catch (Exception ex) { CoopPlugin.Error("join step " + _step, ex); Finish(false, "threw: " + ex.Message); }
        }

        static GameMode Mode { get { var app = GameApp.Instance; return app == null ? null : app.GameMode; } }

        static bool AtFrontend()
        {
            var app = GameApp.Instance;
            if (app == null || app.IsLoading) return false;
            var gm = app.GameMode;
            return gm != null && gm.TryCast<GameModeFrontend>() != null;
        }

        static bool Busy(GameApp app, LevelManager lm)
        {
            return app.IsLoading || app.IsQuitting || (lm != null && lm.LoadingLevel);
        }

        static void Decide()
        {
            var app = GameApp.Instance;
            if (app == null) { if (StepAge > BusySeconds) Finish(false, "the game is not up"); return; }
            var lm = LevelManager.Instance;
            if (Busy(app, lm))
            {
                if (StepAge > BusySeconds) Finish(false, "the game stayed busy (loading or quitting) for " + BusySeconds + " s");
                else SetStep(Step.Decide, "waiting for the game to finish loading");
                return;
            }
            var gm = app.GameMode;
            if (lm != null && lm.Level != null)
            {
                if (!HostDataLoaded && !_savedOwn) { SaveOwn(lm); return; }
                if ((HostDataLoaded || _tainted) && GuestSync.Cfg.ReloadMenu)
                {
                    // reload=menu: leave for the main menu and come back through the career map. Round 19h: the career reload
                    // after that never finished (App.IsLoading stuck), so this is no longer the default.
                    app.SwitchGameModeToFrontEnd();
                    SetStep(Step.LeavingMode, "reloading the host's museum: leaving it for the main menu first");
                    return;
                }
                // A resync or rejoin in place. Rounds 15-19: the client died leaving a level that held the client's own guests
                // (fallbacks, duplicate replayed groups); they are destroyed first, at once, as the in-place load gives no frame.
                if (HostDataLoaded || _tainted) GuestSync.PurgeForLevelExit("in-place reload", true);
                StartInLevel(app, lm);
                return;
            }
            if (gm != null && gm.TryCast<GameModeCareer>() != null)
            {
                var mm = MetagameMapManager.Instance;
                if (mm == null || lm == null || StepAge < SettleSeconds)
                {
                    if (StepAge > ModeSeconds) Finish(false, "the career map did not come up in " + ModeSeconds + " s");
                    else SetStep(Step.Decide, "waiting for the career map");
                    return;
                }
                StartFromMap(mm, lm);
                return;
            }
            if (gm != null && gm.TryCast<GameModeFrontend>() != null)
            {
                int slot = app.SaveSystem.MostRecentMetagameSaveSlotIndex;
                if (slot < 0) { FinishForGood("this copy of the game has no career save. Start a career once (any slot), then join again"); return; }
                gm.Cast<GameModeFrontend>().OnContinueSaveSlot(slot);
                _careerSaid = 0; SetStep(Step.StartingCareer, "continuing this copy's career (slot " + (slot + 1) + ") from the main menu");
                return;
            }
            if (gm != null)
            {
                app.SwitchGameModeToFrontEnd();
                SetStep(Step.LeavingMode, "leaving " + gm.GetIl2CppType().Name + " for the main menu");
                return;
            }
            if (StepAge > BusySeconds) Finish(false, "no game mode after " + BusySeconds + " s");
        }

        /// <summary>This player's own museum: save it the game's way before leaving it (its own slot, as quicksave does).</summary>
        static void SaveOwn(LevelManager lm)
        {
            _savedOwn = true;
            try
            {
                SavingOwn = true;
                lm.QuickSave();
                SetStep(Step.SavingOwn, "saving this copy's own museum before leaving it");
            }
            catch (Exception ex) { SavingOwn = false; CoopPlugin.Error("join: own save", ex); SetStep(Step.Decide, "own save failed; continuing"); }
        }

        static void WaitSaved()
        {
            var ss = GameApp.Instance.SaveSystem;
            bool busy = ss.IsSaveInProgress || ss.IsSavePending;
            if (!busy && StepAge > 1) { SavingOwn = false; SetStep(Step.Decide, "own museum saved"); return; }
            if (StepAge > SaveSeconds) { SavingOwn = false; CoopPlugin.Say("[coop] join: own save still busy after " + SaveSeconds + " s; continuing"); SetStep(Step.Decide, "continuing"); }
        }

        static void WaitCareer()
        {
            var app = GameApp.Instance;
            var gm = app.GameMode;
            if (gm != null && gm.TryCast<GameModeCareer>() != null && MetagameMapManager.Instance != null && !Busy(app, LevelManager.Instance))
            {
                SetStep(Step.Decide, "career map is up");
                return;
            }
            if (StepAge - _careerSaid >= 20)
            {
                // round 19 R1: after leaving a level this wait never ended and the reconnect never fired (GameApp.IsLoading stuck?)
                _careerSaid = StepAge;
                var lm = LevelManager.Instance;
                string st = "mode " + (gm == null ? "none" : gm.GetIl2CppType().Name) + ", map " + (MetagameMapManager.Instance != null)
                    + ", app loading " + app.IsLoading + ", quitting " + app.IsQuitting + ", level loading " + (lm != null && lm.LoadingLevel)
                    + ", level " + (lm != null && lm.Level != null);
                CoopPlugin.Say("[coop] join: still waiting for the career map after " + (int)StepAge + " s: " + st);
            }
            if (StepAge > ModeSeconds) Finish(false, "the career did not load in " + ModeSeconds + " s");
        }
        static double _careerSaid;

        static LevelConfig Config(LevelManager lm)
        {
            LevelConfig cfg = null;
            try { cfg = lm.GetLevelConfig(new LevelID(_plan.LevelId)); } catch (Exception) { }
            if (cfg == null) FinishForGood("this copy of the game does not have the host's museum \"" + _plan.LevelName + "\" (level " + _plan.LevelId + "). It probably belongs to a DLC you do not own");
            return cfg;
        }

        static void BeginLoad(LevelManager lm, string phase)
        {
            _sawLoading = false;
            _prevLevel = lm.Level == null ? IntPtr.Zero : lm.Level.Pointer;
            SetStep(Step.Loading, phase);
        }

        static void StartFromMap(MetagameMapManager mm, LevelManager lm)
        {
            var cfg = Config(lm); if (cfg == null) return;
            BeginLoad(lm, "loading the host's museum " + _plan.LevelName + " from the career map");
            mm.ExecuteLoadLevel(cfg, LevelLoadMode.StartOrContinue);
        }

        static void StartInLevel(GameApp app, LevelManager lm)
        {
            var cfg = Config(lm); if (cfg == null) return;
            BeginLoad(lm, "loading the host's museum " + _plan.LevelName + " in place");
            app.StartCoroutine(app.QuickLoadRoutine(RedirectHeader, cfg));
        }

        static int _earlyMoves;

        /// <summary>While the host's save loads, keep the level id counter out of the host's range. Live 2026-12-15 (O1, P1): the
        /// counter moved to the client range only once the level was up, so objects the load made took host ids from the save's next
        /// id on ("ids: host counter 1854 is taken here; not pinned"), the host's next replay could not take its id, and the
        /// client's newest items had ids far past the host's (newest.id host=1756 here=2807). The save sets the counter while it
        /// loads, so this looks every frame and moves it as soon as it is in the host's range.</summary>
        static void EarlyClientRange()
        {
            try
            {
                if (_plan == null || _plan.NextId <= 0) return;
                long n = GameIds.Next;
                if (n < _plan.NextId || n >= GameIds.ClientLocalBase) return;
                long target = GameIds.ClientLocalBase + n;
                if (TPS.Core.Entities.ManagedEntityDirectory.IsMetagameID(target)) return;
                GameIds.Next = target;
                if (_earlyMoves++ < 3) CoopPlugin.Say("[coop] ids: moved the counter from " + n + " to the client range while the host's save loads");
            }
            catch (Exception) { }
        }

        static void WaitLoaded()
        {
            var app = GameApp.Instance;
            var lm = LevelManager.Instance;
            if (app.IsLoading || (lm != null && lm.LoadingLevel)) _sawLoading = true;
            if (!_rangeSet) EarlyClientRange();
            if (lm != null && lm.State == LevelLoadState.Failed) { Finish(false, "the game could not load the host's save (LevelManager state Failed)"); return; }
            bool up = lm != null && lm.Level != null && !lm.LoadingLevel && !app.IsLoading && MuseumBridge.Time != null
                      && (lm.State == LevelLoadState.Loaded || lm.State == LevelLoadState.AutoSavePending)
                      && (_sawLoading || lm.Level.Pointer != _prevLevel);
            if (up)
            {
                int id = 0; try { id = lm.LevelConfig.LevelID.ID; } catch (Exception) { }
                if (!_rangeSet && id == _plan.LevelId)
                {
                    // at once, not after the settle wait: anything this copy spawns from its first simulated frame (visitors...) must
                    // draw from the client range, or it takes ids the host will hand out
                    _rangeSet = true;
                    _hostLevel = lm.Level.Pointer;
                    GameIds.Reset();
                    GameIds.HostCounter = _plan.NextId;
                    GameIds.EnterClientRange();
                    // nothing of the host's save can have an id at or past the host's counter: anything there clashes with the host's
                    // next ids (round 19q: "host counter N is taken here", every other id, from the first minute after joining)
                    CoopPlugin.Say("[coop] ids: objects here in the host's free range (" + _plan.NextId + " up) when the level came up: " + GameIds.Census(_plan.NextId, GameIds.ClientLocalBase)
                        + (_plan.SaveNext > 0 && _plan.SaveNext < _plan.NextId ? "; numbered by this load (" + _plan.SaveNext + " up): " + GameIds.Census(_plan.SaveNext, _plan.NextId) : ""));
                    IdAlign.ClientApply(_plan.IdTable);
                    SandboxSync.ClientApply(_plan.SandboxSettings, "level up");
                }
                if (StepAge > SettleSeconds)
                {
                    if (id != _plan.LevelId) { Finish(false, "a different level came up (" + id + ", wanted " + _plan.LevelId + ")"); return; }
                    CoopPlugin.Say("[coop] join: the host's museum is up; objects in the host's free range now: " + GameIds.Census(Math.Max(_plan.NextId, GameIds.HostCounter), GameIds.ClientLocalBase));
                    Finish(true, null);
                    return;
                }
            }
            if (StepAge > LoadSeconds) Finish(false, "the level did not come up in " + LoadSeconds + " s");
        }

        /// <summary>Leaving co-op as a client (or giving up): back to the main menu without saving, so neither the host's museum
        /// nor anything earned in it reaches this player's slots.</summary>
        public static void LeaveHostGame()
        {
            Cancel("left co-op");
            if (!_tainted && !HostDataLoaded) return;
            var app = GameApp.Instance;
            if (app == null || app.IsQuitting || AtFrontend()) return;
            // Run BB: the client left while the host's museum was still loading in place (session-life leave after a nuke
            // reload). The quit to the menu cut that load short (scenes Level_City, Main, LevelSelect, Main within a second) and the
            // copy died natively in the menu with nothing logged. A load in flight now finishes first; Pump quits after it.
            if (LoadInFlight())
            {
                if (!_quitAfterLoad) { _quitAfterLoad = true; _quitAsked = Now; CoopPlugin.Say("[coop] client: a level is still loading; leaving for the main menu once it is up"); }
                return;
            }
            QuitToMenu(app);
        }

        /// <summary>Per frame: the load a cancelled join left running has ended (or 300 s passed). A host level that came up is
        /// recorded as the host's (saves stay blocked, a later resync reloads in place without an own-museum save); then the redirect
        /// goes and a host save that waited starts.</summary>
        static void OrphanTick()
        {
            if (!_orphanLoad) return;
            bool waited = Now - _orphanSince > LoadSeconds;
            if (LoadInFlight() && !waited) return;
            _orphanLoad = false;
            int id = 0; bool up = false;
            try
            {
                var lm = LevelManager.Instance;
                if (lm != null && lm.Level != null) { id = lm.LevelConfig.LevelID.ID; if (id == RedirectLevel) { _hostLevel = lm.Level.Pointer; up = true; } }
            }
            catch (Exception) { }
            CoopPlugin.Say("[coop] join: the cut-off load " + (waited ? "took over " + LoadSeconds + " s" : "ended") + (up ? "; the host's museum is loaded (not this copy's; saves stay blocked until the main menu)" : "; level " + id + " is loaded"));
            RedirectFile = null; RedirectHeader = null; RedirectLevel = 0;
            if (_queuedSave != null)
            {
                var s = _queuedSave; var qd = _queuedDone;
                _queuedSave = null; _queuedDone = null;
                Start(s, qd, false);
            }
        }

        static bool _quitAfterLoad;
        static double _quitAsked;
        const double QuitWaitSeconds = 120;

        static bool LoadInFlight()
        {
            try
            {
                var app = GameApp.Instance; var lm = LevelManager.Instance;
                if (app != null && app.IsLoading) return true;
                if (lm != null && (lm.LoadingLevel || lm.State == LevelLoadState.Loading)) return true;
            }
            catch (Exception) { }
            return false;
        }

        /// <summary>Per frame: the quit LeaveHostGame put off while a level loaded.</summary>
        static void PumpQuit()
        {
            if (!_quitAfterLoad) return;
            var app = GameApp.Instance;
            if (app == null || app.IsQuitting || AtFrontend()) { _quitAfterLoad = false; return; }
            bool waited = Now - _quitAsked > QuitWaitSeconds;
            if (LoadInFlight() && !waited) return;
            var lm = LevelManager.Instance;
            if (!waited && lm != null && lm.Level != null && MuseumBridge.Time == null) return;   // level object up, simulation not yet
            _quitAfterLoad = false;
            CoopPlugin.Say("[coop] client: the load " + (waited ? "took over " + QuitWaitSeconds + " s" : "finished") + "; leaving for the main menu now");
            QuitToMenu(app);
        }

        static double _quitIssued = -1;
        const double QuitSettleSeconds = 90;

        /// <summary>Why a new join must wait, or null. Run BE: the client left 0.6 s after a resync load and the next join
        /// connected while the host's museum was still being torn down; the copy died in the level-exit teardown (access
        /// violation after ManagedEntityDirectory.VerifyOnLevelExit). A join now waits until the quit has reached the main menu.</summary>
        public static string JoinBlocked()
        {
            if (_quitAfterLoad) return "leaving the host's museum once its load finishes";
            if (_quitIssued >= 0)
            {
                if (AtFrontend() || Now - _quitIssued > QuitSettleSeconds) _quitIssued = -1;
                else return "the host's museum is still closing";
            }
            return null;
        }

        static void QuitToMenu(GameApp app)
        {
            _quitIssued = Now;
            CoopPlugin.Say("[coop] client: leaving the host's museum for the main menu without saving");
            try { app.Debug_QuitToMenuDontSave(); return; }
            catch (Exception ex) { CoopPlugin.Say("[coop] Debug_QuitToMenuDontSave failed (" + ex.Message + "); using QuitToFrontend (saves stay blocked)"); }
            try { app.QuitToFrontend(false, null); } catch (Exception ex) { CoopPlugin.Error("quit to frontend", ex); }
        }
    }
}
