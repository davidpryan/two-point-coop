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
        /// <summary>The host's level (from the scratch file) is loaded and running.</summary>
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
    ///          -> done(true) once the host's level is up.
    ///
    /// Saves: from the moment a join starts until the game is back at the main menu, <see cref="SavesBlocked"/> is true
    /// (except the client's own save before it leaves its campus), so the host's campus never reaches the player's slots.</summary>
    public sealed class JoinMachine
    {
        enum Step { Idle, Decide, SavingOwn, LeavingMode, StartingCareer, Loading }

        public double BusySeconds = 120, SaveSeconds = 60, ModeSeconds = 180, LoadSeconds = 300;

        readonly IJoinSteps _game;
        readonly Func<double> _clock;
        readonly Func<string> _localVersion;
        CampusSnapshot _plan;
        Action<bool> _done;
        Step _step;
        double _stepAt;
        string _phase;
        bool _savedOwn, _sawLoad, _tainted, _savingOwn;

        public JoinMachine(IJoinSteps game, Func<double> clock, Func<string> localVersion = null)
        {
            _game = game; _clock = clock; _localVersion = localVersion;
        }

        double StepAge { get { return _clock() - _stepAt; } }
        public bool InProgress { get { return _plan != null; } }
        public string Phase { get { return _plan == null ? null : _phase; } }
        public string LastError { get; private set; }

        /// <summary>Where loads of the host's level must read from while a join loads (null otherwise).</summary>
        public string RedirectPath { get; private set; }
        public string RedirectLevel { get; private set; }

        /// <summary>Every save path is skipped while true. Client role is added by the caller.</summary>
        public bool SavesBlocked { get { return !_savingOwn && (InProgress || _tainted); } }

        /// <summary>The game is back at the main menu: nothing of the host's is loaded any more.</summary>
        public void AtMainMenu() { if (!InProgress) _tainted = false; }

        public void Begin(byte[] save, Action<bool> done)
        {
            if (done == null) done = ok => { };
            if (_plan != null) { Fail0("a load is already in progress", done); return; }
            string why;
            var p = CampusSnapshot.Parse(save, out why);
            if (p == null) { Fail0(why, done); return; }
            string mine = _localVersion == null ? null : _localVersion();
            if (mine != null && p.GameVersion != mine)
                CampusLog.Say("[coop] join: host game version " + p.GameVersion + ", here " + mine + " (the save may not load)");
            string path;
            try { path = _game.WriteScratch(p); }
            catch (Exception ex) { Fail0("could not write the scratch file: " + ex.Message, done); return; }
            _plan = p; _done = done; _savedOwn = false; _sawLoad = false; _tainted = true; LastError = null;
            RedirectPath = path; RedirectLevel = p.LevelId;
            CampusLog.Say("[coop] join: host level " + p.LevelId + " (" + p.LevelName + (p.Sandbox ? ", sandbox" : "") + "), save " + p.File.Length + " bytes");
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
                if (_step != Step.Loading && !_sawLoad) _tainted = false;   // nothing of the host's reached the game
            }
            _plan = null; _done = null; _step = Step.Idle; _phase = null; _savingOwn = false;
            RedirectPath = null; RedirectLevel = null;
            if (d != null) { try { d(ok); } catch (Exception ex) { CampusLog.Error("join callback", ex); } }
        }

        /// <summary>The session ended or the player left: stop a join in progress.</summary>
        public void Cancel(string why) { if (_plan != null) Finish(false, "cancelled: " + why); }

        /// <summary>Leave co-op / give up: back to the main menu without saving.</summary>
        public void LeaveHostGame()
        {
            Cancel("leaving");
            if (_tainted) { try { _game.StartQuitToMenu(); } catch (Exception ex) { CampusLog.Error("quit to menu", ex); } }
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
                            if (!_savedOwn) { _savingOwn = true; _game.StartSaveOwn(); SetStep(Step.SavingOwn, "saving your own campus before joining"); return; }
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
                    if (at == GamePlace.Busy) _sawLoad = true;
                    if (_game.HostLevelUp) { CampusLog.Say("[coop] join: the host's campus is up"); Finish(true, null); return; }
                    if (StepAge > LoadSeconds) Finish(false, "the host's campus did not load in " + LoadSeconds + " s");
                    return;
            }
        }

        void StartLoad()
        {
            _sawLoad = true;
            _game.StartLoadHostLevel(_plan, RedirectPath);
            SetStep(Step.Loading, "loading the host's campus");
        }
    }
}
