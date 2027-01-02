using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace TwoPointCoop.Mod.Bot
{
    public enum Outcome { Pending, Pass, Fail, Skip }

    public struct StepResult
    {
        public Outcome Outcome;
        public string Message;
        public static StepResult Pending { get { return new StepResult { Outcome = Outcome.Pending }; } }
        public static StepResult Pass(string m = "") { return new StepResult { Outcome = Outcome.Pass, Message = m }; }
        public static StepResult Fail(string m) { return new StepResult { Outcome = Outcome.Fail, Message = m }; }
        public static StepResult Skip(string m) { return new StepResult { Outcome = Outcome.Skip, Message = m }; }
    }

    /// <summary>Per-step context. State lives across polls of the same step.</summary>
    public sealed class StepCtx
    {
        public StepLine Line;
        public bool First;                       // true on the first poll of this step
        public float Elapsed;                    // real seconds since the step started
        public Dictionary<string, object> State = new Dictionary<string, object>();
        public string Note;                      // what a pending step is waiting for; a timeout failure names it
        public T Get<T>(string k, T dflt = default(T)) { object o; return State.TryGetValue(k, out o) && o is T ? (T)o : dflt; }
    }

    /// <summary>Runs a text scenario one step per line from coop.cfg "autotest=&lt;name&gt;". Drives the game from code only
    /// (no mouse or keyboard). Steps are polled once per frame until they pass, fail, skip or time out. Results go to
    /// Mods/TwoPointCoop/autotest.log; the last line is "AUTOTEST DONE pass=N fail=N skip=N". See docs/AUTOTEST.md.</summary>
    public sealed class TestBot : MonoBehaviour
    {
        public const string DefaultTimeoutKey = "timeout";
        static TestBot _instance;
        static string _logPath;

        List<StepLine> _steps;
        int _index = -1;
        StepCtx _ctx;
        float _stepStart;
        // timing, seconds since the process started (Time.realtimeSinceStartup): -1 until reached
        static float _tBegin = -1, _tFirst = -1, _tLevel = -1, _tJoin = -1, _tSession = -1, _nextMark;
        static readonly List<KeyValuePair<float, string>> _durations = new List<KeyValuePair<float, string>>();
        float _stepTimeout;
        int _pass, _fail, _skip;
        bool _finished, _abort;
        string _scenarioName;
        string _modFolder;
        float _startDelayUntil;

        public static bool Running { get { return _instance != null && !_instance._finished; } }

        /// <summary>Client, test runs: the host starts a new sandbox and this copy's first step is wait-session, so the client's
        /// first join will want sandbox mode. wait-session then starts it while the host is still loading (JoinFlow
        /// PrewarmSandbox), which takes the mode's map load off the join (docs/TEST-SPEED.md Round 2).</summary>
        public static bool PrewarmSandbox { get; private set; }

        static bool WantsPrewarm(List<StepLine> steps)
        {
            if (Settings.Role != Role.Client) return false;
            bool hostSandbox = false;
            foreach (StepLine s in steps)
            {
                if (s.RoleFilter == "host") { if (s.Verb == "new-sandbox") hostSandbox = true; continue; }
                if (s.RoleFilter != null && !Scenario.RoleMatches(s.RoleFilter, Settings.Role.ToString(), Settings.PlayerName)) continue;
                if (s.Verb == "log" || s.Verb == "unattended") continue;
                return hostSandbox && s.Verb == "wait-session";
            }
            return false;
        }

        /// <summary>Called from Main.Start when coop.cfg has autotest=name. Never throws.</summary>
        public static void Begin(string name, string modFolder, GameObject host)
        {
            try
            {
                _logPath = Path.Combine(modFolder, "autotest.log");
                File.WriteAllText(_logPath, "", Encoding.UTF8);   // fresh log per run so the runner never sees a stale DONE
                Out("AUTOTEST START scenario=" + name + " role=" + Settings.Role + " game=" + Game.VersionString + " time=" + DateTime.Now.ToString("s"));
                string src;
                string text = Scenario.Load(name, modFolder, out src);
                if (text == null)
                {
                    Out("FAIL scenario '" + name + "' not found (embedded: " + string.Join(", ", Scenario.EmbeddedNames()) + ")");
                    Out("AUTOTEST DONE pass=0 fail=1 skip=0");
                    return;
                }
                List<string> errs;
                _tBegin = Time.realtimeSinceStartup;
                List<StepLine> steps = Scenario.Expand(Scenario.Parse(text, out errs), modFolder, errs, Out);
                Out("SCENARIO " + name + " from " + src + ", " + steps.Count + " steps");
                foreach (string e in errs) Out("FAIL parse: " + e);
                var bot = host.AddComponent<TestBot>();
                bot._steps = steps; bot._scenarioName = name; bot._modFolder = modFolder;
                PrewarmSandbox = WantsPrewarm(steps);
                if (PrewarmSandbox) Out("client: sandbox prewarm armed (the host starts a new sandbox; wait-session presses Sandbox at the main menu if the host's join info has not come yet)");
                bot._fail += errs.Count;
                bot._startDelayUntil = Time.realtimeSinceStartup + 3f;
                _instance = bot;
                // Test runs must not stall when the window is not focused, and must not be interrupted by tutorials.
                Application.runInBackground = true;
                Ops.PrepareForUnattended();
            }
            catch (Exception ex) { Log.Error("autotest begin", ex); Out("FAIL begin: " + ex.Message); Out("AUTOTEST DONE pass=0 fail=1 skip=0"); }
        }

        public static void Out(string line)
        {
            try
            {
                string l = "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] " + line;
                if (_logPath != null) File.AppendAllText(_logPath, l + Environment.NewLine, Encoding.UTF8);
                Log.Write("AUTOTEST " + line);
            }
            catch (Exception) { }
        }

        void Update()
        {
            if (_finished || _steps == null) return;
            if (Time.realtimeSinceStartup < _startDelayUntil) return;
            if (Time.realtimeSinceStartup >= _nextMark) { _nextMark = Time.realtimeSinceStartup + 0.5f; Mark(Time.realtimeSinceStartup); }
            int fb = FrameBudget.Enter(FrameBudget.S.Bot);   // S35-F1
            try { Tick(); }
            catch (Exception ex)
            {
                Out("FAIL step " + (_index + 1) + " threw: " + ex);
                // Tick already points _index at the step that threw (it advances when a step starts), so do not advance again.
                _fail++; _ctx = null;
                if (_index + 1 >= _steps.Count) Finish();
            }
            finally { FrameBudget.Exit(fb); }
        }

        void Tick()
        {
            Steps.HoldMoney();
            while (true)
            {
                if (_ctx == null)
                {
                    _index++;
                    if (_index >= _steps.Count) { Finish(); return; }
                    StepLine s = _steps[_index];
                    if (s.RoleFilter != null && !Scenario.RoleMatches(s.RoleFilter, Settings.Role.ToString(), Settings.PlayerName))
                    {
                        Record(s, StepResult.Skip("role filter [" + s.RoleFilter + "] does not match " + Settings.Role));
                        continue;
                    }
                    if (_abort) { Record(s, StepResult.Skip("scenario aborted by an earlier critical failure")); continue; }
                    _ctx = new StepCtx { Line = s, First = true };
                    _stepStart = Time.realtimeSinceStartup;
                    if (_tFirst < 0) _tFirst = _stepStart;
                    if (s.Verb == "join-host" && _tJoin < 0) _tJoin = _stepStart;
                    _stepTimeout = (float)s.OptNum(DefaultTimeoutKey, Steps.DefaultTimeout(s.Verb));
                    Out("STEP " + (_index + 1) + " (line " + s.LineNo + "): " + s.Text);
                }
                _ctx.Elapsed = Time.realtimeSinceStartup - _stepStart;
                StepResult r = Steps.Run(_ctx);
                _ctx.First = false;
                if (r.Outcome == Outcome.Pending && _ctx.Elapsed > _stepTimeout)
                    r = StepResult.Fail("timed out after " + _stepTimeout.ToString("0") + "s" + (string.IsNullOrEmpty(_ctx.Note) ? "" : "; stalled at: " + _ctx.Note));
                if (r.Outcome == Outcome.Pending) return;
                Record(_ctx.Line, r, _ctx.Elapsed);
                if (_ctx.Line.Verb == "quit" && r.Outcome != Outcome.Fail) { _ctx = null; Finish(); QuitGameNow(); return; }
                if (r.Outcome == Outcome.Fail && ((Steps.IsCritical(_ctx.Line.Verb) && _ctx.Line.Opt("critical") != "0") || _ctx.Line.Opt("critical") == "1")) { _abort = true; Out("ABORT critical step failed; remaining steps are skipped"); }
                _ctx = null;
                // one step may finish per frame when it did real work; trivial ones chain in the same frame
                if (Steps.YieldAfter(_steps[_index].Verb)) return;
            }
        }

        void Record(StepLine s, StepResult r, float secs = -1)
        {
            string tag = r.Outcome == Outcome.Pass ? "PASS" : r.Outcome == Outcome.Fail ? "FAIL" : "SKIP";
            if (r.Outcome == Outcome.Pass) _pass++; else if (r.Outcome == Outcome.Fail) _fail++; else _skip++;
            string took = secs >= 0.05f ? " [" + secs.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s]" : "";
            if (secs >= 0) _durations.Add(new KeyValuePair<float, string>(secs, (_index + 1) + " " + s.Text));
            Out(tag + " " + (_index + 1) + " " + s.Text + took + (string.IsNullOrEmpty(r.Message) ? "" : " :: " + r.Message));
        }

        /// <summary>Notes the first time this copy is in a level and in an active co-op session (twice a second, cheap).</summary>
        static void Mark(float now)
        {
            try
            {
                if (_tLevel < 0 && Ops.InLevel()) _tLevel = now;
                if (_tSession < 0 && Ops.InLevel() && TwoPointCoop.Mod.Net.CoopRunner.Session != null)
                {
                    var s = TwoPointCoop.Mod.Net.CoopRunner.Session;
                    bool on = Settings.Role == Role.Client ? s.State == TwoPointCoop.Core.Coop.ClientState.Active : s.ActivePlayers.Count > 0;
                    if (on) _tSession = now;
                }
            }
            catch (Exception) { }
        }

        /// <summary>One line for run-autotest.ps1 and people: where the run's time went (seconds since the process started).
        /// load = plugin start, first-step = the first step began, level = first level, session = first active co-op session,
        /// join = join-host step start to that session, steps = first step to now; slowest = the five longest steps.</summary>
        static void Timing()
        {
            try
            {
                float now = Time.realtimeSinceStartup;
                Func<float, string> f = t => t < 0 ? "-" : t.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
                string join = _tJoin >= 0 && _tSession >= _tJoin ? f(_tSession - _tJoin) : "-";
                Out("TIMING load=" + f(_tBegin) + " first-step=" + f(_tFirst) + " level=" + f(_tLevel) + " session=" + f(_tSession)
                    + " join=" + join + " end=" + f(now) + " steps=" + f(_tFirst >= 0 ? now - _tFirst : -1));
                _durations.Sort((a, b) => b.Key.CompareTo(a.Key));
                var top = new List<string>();
                for (int i = 0; i < _durations.Count && i < 5; i++)
                    if (_durations[i].Key >= 1) top.Add(_durations[i].Key.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s: " + _durations[i].Value);
                if (top.Count > 0) Out("TIMING slowest " + string.Join(" | ", top.ToArray()));
                string worst = FrameBudget.RunSummary();   // S35-F1: the run's slowest frame in a level, by mod section (collect-results.ps1)
                if (worst.Length > 0) Out("TIMING " + worst);
            }
            catch (Exception) { }
        }

        /// <summary>End the co-op session first (no reconnect), then quit through the game's own TH20.QuitGame.Quit: a bare
        /// Application.Quit() is cancelled by App.WantsToQuit (it shows the "save before quitting?" box instead) whenever the
        /// opening screen is not showing, so a copy in a level never exited.</summary>
        static void QuitGameNow()
        {
            try { TwoPointCoop.Mod.Net.CoopRunner.LeaveForQuit(); } catch (Exception ex) { Log.Error("quit: leave session", ex); }
            try { TH20.QuitGame.Quit(); }
            catch (Exception ex) { Log.Error("quit: QuitGame.Quit", ex); Application.Quit(); }
        }

        void Finish()
        {
            Steps.ReleaseMoney();
            if (_finished) return;
            _finished = true;
            Timing();
            // skips never fail a run (role skips such as "checked on the client" are normal), but say how many there were so a
            // scenario that silently skipped its checks stands out (Sweep 21 S21-T6); collect-results.ps1 lists them per scenario
            Out("AUTOTEST DONE pass=" + _pass + " fail=" + _fail + " skip=" + _skip + (_skip > 0 ? " (" + _skip + " skipped)" : ""));
        }

        /// <summary>Used by the quit step: write DONE first so the runner script sees it, then leave the game.</summary>
        public static void FinishNow()
        {
            if (_instance != null) _instance.Finish();
        }
    }
}
