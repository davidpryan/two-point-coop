using System;
using System.IO;
using System.Text;

namespace TpcCoop
{
    /// <summary>Join and resync payload: a small header + the game's own level save file, so the client can check what it is
    /// about to load before touching the game. Same idea as Museum's Join/Snapshot.cs, format "TPC1".
    /// Layout: int magic, int format, string game version, string level id, string level name, bool sandbox,
    /// long id counter, int length + bytes of the save file.</summary>
    public sealed class CampusSnapshot
    {
        const int Magic = 0x31435054;   // "TPC1"
        const int Format = 1;
        const int MaxFile = 512 * 1024 * 1024;

        public string GameVersion = "";
        public string LevelId = "";
        public string LevelName = "";
        public bool Sandbox;
        public long IdCounter;
        public byte[] File = new byte[0];

        public byte[] Build()
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write(Magic); w.Write(Format);
                w.Write(GameVersion ?? ""); w.Write(LevelId ?? ""); w.Write(LevelName ?? ""); w.Write(Sandbox); w.Write(IdCounter);
                w.Write(File.Length); w.Write(File);
                w.Flush();
                return ms.ToArray();
            }
        }

        /// <summary>Null with a reason when the bytes are not a whole snapshot of this format.</summary>
        public static CampusSnapshot Parse(byte[] data, out string why)
        {
            why = null;
            if (data == null || data.Length < 8) { why = "no save data from the host"; return null; }
            try
            {
                using (var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8))
                {
                    if (r.ReadInt32() != Magic) { why = "not a Two Point Campus co-op save (wrong header)"; return null; }
                    int f = r.ReadInt32();
                    if (f != Format) { why = "save format " + f + " from the host, this mod reads " + Format + " (update the mod)"; return null; }
                    var s = new CampusSnapshot
                    {
                        GameVersion = r.ReadString(), LevelId = r.ReadString(), LevelName = r.ReadString(), Sandbox = r.ReadBoolean(), IdCounter = r.ReadInt64(),
                    };
                    int n = r.ReadInt32();
                    if (n <= 0 || n > MaxFile) { why = "bad save size " + n; return null; }
                    long left = r.BaseStream.Length - r.BaseStream.Position;
                    if (n > left) { why = "the host's save is cut short (" + left + " of " + n + " bytes)"; return null; }
                    s.File = r.ReadBytes(n);
                    if (s.File.Length != n) { why = "the host's save is cut short (" + s.File.Length + " of " + n + " bytes)"; return null; }
                    return s;
                }
            }
            catch (EndOfStreamException) { why = "the host's save is cut short"; return null; }
            catch (Exception ex) { why = "unreadable save from the host: " + ex.Message; return null; }
        }
    }

    /// <summary>Where the client's game is when a join starts or moves on.</summary>
    public enum GamePlace { Busy, MainMenu, WorldMap, InLevel, Other }

    /// <summary>The game-specific steps of a client join (src/Game: by name, plan step 3; tests: a fake game). Each Start*
    /// method only starts something; the machine polls <see cref="Place"/> / <see cref="OwnSaveDone"/> / <see cref="HostLevelUp"/>.</summary>
    public interface IJoinSteps
    {
        GamePlace Place { get; }
        /// <summary>Write the save file to the client's scratch folder; return its path (the save guard redirects loads to it).</summary>
        string WriteScratch(CampusSnapshot snap);
        /// <summary>In this player's own campus: save it the normal way into its own slot before leaving it.</summary>
        void StartSaveOwn();
        bool OwnSaveDone { get; }
        /// <summary>Some other mode (sandbox menu...): go to the main menu.</summary>
        void StartLeaveMode();
        /// <summary>At the main menu: open this player's career (the world map) the way the menu's Continue does.
        /// False when there is no career save to open.</summary>
        bool StartCareer();
        /// <summary>At the world map or in a level: load the host's level; loads of that level read the scratch file.</summary>
        void StartLoadHostLevel(CampusSnapshot snap, string scratchPath);
        /// <summary>A level loaded from the scratch file is up and running (the game-side check should compare against the
        /// level object that was up when the load started, so an old level does not count).</summary>
        bool HostLevelUp { get; }
        /// <summary>Back to the main menu without saving (leave co-op, give up).</summary>
        void StartQuitToMenu();
    }

    /// <summary>The client side of a join or resync, game-free: from "the host's save arrived" to "the host's campus is up".
    /// Ported from Museum's Join/JoinFlow.cs. One step per <see cref="Pump"/> (once per frame), every wait has a timeout,
    /// every failure is a clean done(false) with a reason.
    ///
    ///   Decide -> (SavingOwn: in our own campus, save it normally first) -> (LeavingMode: other modes go to the main menu)
    ///          -> (StartingCareer: main menu -> world map) -> Loading (world map or level: load the host's level)
    ///          -> done(true) once the host's level is up (and a load was seen, or enough time passed).
    ///
    /// Saves: from the moment a join starts until the game is back at the main menu, <see cref="SavesBlocked"/> is true
    /// (except the client's own save before it leaves its own campus). Once a load of the host's file has started, the
    /// level in memory may be the host's: <see cref="HostDataLoaded"/> stays true until <see cref="AtMainMenu"/>, so a
    /// reconnect or resync never saves "your own" campus over your slot, and leaving co-op quits to the menu only then.
    ///
    /// A newer host save while a join runs (resync, rejoin) replaces the running plan: the old done is dropped silently (the
    /// session has moved on), the new one is called exactly once. During a load it waits for that load to end first.</summary>
    public sealed class JoinMachine
    {
        enum Step { Idle, Decide, SavingOwn, LeavingMode, StartingCareer, Loading }

        public double BusySeconds = 120, SaveSeconds = 60, ModeSeconds = 180, LoadSeconds = 300;
        /// <summary>Accept "host level up" without having seen the game busy only after this long in the load step.</summary>
        public double SettleSeconds = 3;

        readonly IJoinSteps _game;
        readonly Func<double> _clock;
        readonly Func<string> _localVersion;
        CampusSnapshot _plan;
        Action<bool> _done;
        byte[] _queuedSave;
        Action<bool> _queuedDone;
        Step _step;
        double _stepAt;
        string _phase;
        bool _savedOwn, _sawBusy, _savingOwn;

        public JoinMachine(IJoinSteps game, Func<double> clock, Func<string> localVersion = null)
        {
            _game = game; _clock = clock; _localVersion = localVersion;
        }

        double StepAge { get { return _clock() - _stepAt; } }
        public bool InProgress { get { return _plan != null; } }
        public string Phase { get { return _plan == null ? null : _phase; } }
        public string LastError { get; private set; }

        /// <summary>A load of the host's file was started since the game was last at the main menu: what is in memory may be
        /// the host's campus.</summary>
        public bool HostDataLoaded { get; private set; }

        /// <summary>Where loads of the host's level must read from while a join loads (null otherwise).</summary>
        public string RedirectPath { get; private set; }
        public string RedirectLevel { get; private set; }

        /// <summary>Every save path is skipped while true. The client role is added by <see cref="SaveGuard"/>.</summary>
        public bool SavesBlocked { get { return !_savingOwn && (InProgress || HostDataLoaded); } }

        /// <summary>The game is at the main menu (call every frame it is): nothing of the host's is loaded any more.</summary>
        public void AtMainMenu() { if (!InProgress || _step == Step.LeavingMode || _step == Step.Decide) HostDataLoaded = false; }

        public void Begin(byte[] save, Action<bool> done)
        {
            if (done == null) done = ok => { };
            if (_plan != null)
            {
                _done = null;   // the old plan ends silently
                if (_queuedDone != null) CampusLog.Say("[coop] join: an even newer host save arrived; the waiting one is dropped");
                if (_step == Step.Loading)
                {
                    CampusLog.Say("[coop] join: a newer host save arrived while the previous one loads; it starts when that load ends");
                    _queuedSave = save; _queuedDone = done;
                    return;
                }
                CampusLog.Say("[coop] join: a newer host save arrived; it replaces the running join (" + _phase + ")");
                _queuedSave = null; _queuedDone = null;
                Start(save, done, true);
                return;
            }
            Start(save, done, false);
        }

        void Start(byte[] save, Action<bool> done, bool replace)
        {
            string why;
            var p = CampusSnapshot.Parse(save, out why);
            if (p == null)
            {
                if (replace) { _done = null; Finish(false, "replaced by an unreadable save"); }
                Fail0(why, done);
                return;
            }
            string mine = _localVersion == null ? null : _localVersion();
            if (mine != null && p.GameVersion != mine)
                CampusLog.Say("[coop] join: host game version " + p.GameVersion + ", here " + mine + " (the save may not load)");
            string path;
            try { path = _game.WriteScratch(p); }
            catch (Exception ex)
            {
                if (replace) { _done = null; Finish(false, "scratch file for the newer save failed"); }
                Fail0("could not write the scratch file: " + ex.Message, done);
                return;
            }
            LastError = null;
            RedirectPath = path; RedirectLevel = p.LevelId;
            CampusLog.Say("[coop] join: host level " + p.LevelId + " (" + p.LevelName + (p.Sandbox ? ", sandbox" : "") + "), save " + p.File.Length + " bytes");
            if (replace && _plan != null) { _plan = p; _done = done; return; }   // same step, same waits; the new file is what the coming load reads
            _plan = p; _done = done; _savedOwn = false; _sawBusy = false;
            SetStep(Step.Decide, "checking what this copy has loaded");
        }

        void Fail0(string why, Action<bool> done)
        {
            LastError = why;
            CampusLog.Say("[coop] join failed: " + why);
            try { done(false); } catch (Exception ex) { CampusLog.Error("join callback", ex); }
        }

        void SetStep(Step s, string phase)
        {
            if (s != _step || phase != _phase) CampusLog.Say("[coop] join: " + phase);
            if (s != _step) _stepAt = _clock();
            _step = s; _phase = phase;
        }

        void Finish(bool ok, string why)
        {
            var d = _done;
            if (!ok)
            {
                LastError = why;
                CampusLog.Say("[coop] join failed: " + why);
            }
            _plan = null; _done = null; _step = Step.Idle; _phase = null; _savingOwn = false;
            RedirectPath = null; RedirectLevel = null;
            if (d != null) { try { d(ok); } catch (Exception ex) { CampusLog.Error("join callback", ex); } }
            if (_queuedSave != null)
            {
                var qs = _queuedSave; var qd = _queuedDone;
                _queuedSave = null; _queuedDone = null;
                CampusLog.Say("[coop] join: starting the newer host save");
                Start(qs, qd, false);
            }
        }

        /// <summary>The session ended or the player left: stop a join in progress (and drop a waiting newer save).</summary>
        public void Cancel(string why)
        {
            _queuedSave = null; _queuedDone = null;
            if (_plan != null) Finish(false, "cancelled: " + why);
        }

        /// <summary>Leave co-op / give up: stop any join, and go back to the main menu without saving only if the host's
        /// campus may be loaded. A player still in their own campus stays there.</summary>
        public void LeaveHostGame()
        {
            Cancel("leaving");
            if (HostDataLoaded) { try { _game.StartQuitToMenu(); } catch (Exception ex) { CampusLog.Error("quit to menu", ex); } }
        }

        public void Pump()
        {
            if (_plan == null) return;
            try { Step1(); }
            catch (Exception ex) { CampusLog.Error("join step " + _step, ex); Finish(false, "threw in " + _step + ": " + ex.Message); }
        }

        void Step1()
        {
            GamePlace at = _game.Place;
            switch (_step)
            {
                case Step.Decide:
                    switch (at)
                    {
                        case GamePlace.Busy:
                            if (StepAge > BusySeconds) Finish(false, "the game stayed busy for " + BusySeconds + " s");
                            else _phase = "waiting for the game to finish loading";
                            return;
                        case GamePlace.InLevel:
                            // never save when what is loaded may be the host's campus (reconnect, resync, a second join)
                            if (!_savedOwn && !HostDataLoaded) { _savingOwn = true; _game.StartSaveOwn(); SetStep(Step.SavingOwn, "saving your own campus before joining"); return; }
                            StartLoad(); return;
                        case GamePlace.WorldMap: StartLoad(); return;
                        case GamePlace.MainMenu:
                            if (!_game.StartCareer()) { Finish(false, "no career save on this copy: start a campus once (any slot), then join again"); return; }
                            SetStep(Step.StartingCareer, "opening your career to load the host's campus"); return;
                        default:
                            _game.StartLeaveMode(); SetStep(Step.LeavingMode, "going to the main menu"); return;
                    }
                case Step.SavingOwn:
                    if (_game.OwnSaveDone) { _savingOwn = false; _savedOwn = true; StartLoad(); return; }
                    if (StepAge > SaveSeconds) { _savingOwn = false; Finish(false, "saving your own campus took over " + SaveSeconds + " s"); }
                    return;
                case Step.LeavingMode:
                    if (at == GamePlace.MainMenu) { SetStep(Step.Decide, "at the main menu"); return; }
                    if (StepAge > ModeSeconds) Finish(false, "did not reach the main menu in " + ModeSeconds + " s");
                    return;
                case Step.StartingCareer:
                    if (at == GamePlace.WorldMap) { StartLoad(); return; }
                    if (StepAge > ModeSeconds) Finish(false, "the career did not open in " + ModeSeconds + " s");
                    return;
                case Step.Loading:
                    if (at == GamePlace.Busy) _sawBusy = true;
                    if (_game.HostLevelUp && (_sawBusy || StepAge >= SettleSeconds)) { CampusLog.Say("[coop] join: the host's campus is up"); Finish(true, null); return; }
                    if (StepAge > LoadSeconds) Finish(false, "the host's campus did not load in " + LoadSeconds + " s");
                    return;
            }
        }

        void StartLoad()
        {
            HostDataLoaded = true;
            _sawBusy = false;
            _game.StartLoadHostLevel(_plan, RedirectPath);
            SetStep(Step.Loading, "loading the host's campus");
        }
    }

    /// <summary>Whether a save must be skipped right now: during a join, while the host's campus may be loaded, and whenever
    /// this copy is a client in a session. The game-side save patches ask <see cref="Blocked"/> and log the first few skips.</summary>
    public sealed class SaveGuard
    {
        readonly JoinMachine _join;
        readonly Func<bool> _clientLive;
        int _logged;

        public SaveGuard(JoinMachine join, Func<bool> clientLive) { _join = join; _clientLive = clientLive; }

        public bool Blocked
        {
            get
            {
                if (_join.SavesBlocked) return true;
                try { return _clientLive != null && _clientLive(); } catch (Exception) { return true; }
            }
        }

        /// <summary>For a save prefix: true = skip the save (logged, at most 30 lines).</summary>
        public bool Skip(string what)
        {
            if (!Blocked) return false;
            if (_logged++ < 30) CampusLog.Say("[coop] save skipped (" + what + "): the host's campus or a join is loaded here");
            return true;
        }
    }
}
