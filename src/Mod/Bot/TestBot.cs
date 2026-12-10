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
        float _stepTimeout;
        int _pass, _fail, _skip;
        bool _finished, _abort;
        string _scenarioName;
        string _modFolder;
        float _startDelayUntil;

        public static bool Running { get { return _instance != null && !_instance._finished; } }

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
                List<StepLine> steps = Scenario.Parse(text, out errs);
                Out("SCENARIO " + name + " from " + src + ", " + steps.Count + " steps");
                foreach (string e in errs) Out("FAIL parse: " + e);
                var bot = host.AddComponent<TestBot>();
                bot._steps = steps; bot._scenarioName = name; bot._modFolder = modFolder;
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
            try { Tick(); }
            catch (Exception ex)
            {
                Out("FAIL step " + (_index + 1) + " threw: " + ex);
                // Tick already points _index at the step that threw (it advances when a step starts), so do not advance again.
                _fail++; _ctx = null;
                if (_index + 1 >= _steps.Count) Finish();
            }
        }

        void Tick()
        {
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
                    _stepTimeout = (float)s.OptNum(DefaultTimeoutKey, Steps.DefaultTimeout(s.Verb));
                    Out("STEP " + (_index + 1) + " (line " + s.LineNo + "): " + s.Text);
                }
                _ctx.Elapsed = Time.realtimeSinceStartup - _stepStart;
                StepResult r = Steps.Run(_ctx);
                _ctx.First = false;
                if (r.Outcome == Outcome.Pending && _ctx.Elapsed > _stepTimeout)
                    r = StepResult.Fail("timed out after " + _stepTimeout.ToString("0") + "s" + (string.IsNullOrEmpty(_ctx.Note) ? "" : "; stalled at: " + _ctx.Note));
                if (r.Outcome == Outcome.Pending) return;
                Record(_ctx.Line, r);
                if (_ctx.Line.Verb == "quit" && r.Outcome != Outcome.Fail) { _ctx = null; Finish(); QuitGameNow(); return; }
                if (r.Outcome == Outcome.Fail && ((Steps.IsCritical(_ctx.Line.Verb) && _ctx.Line.Opt("critical") != "0") || _ctx.Line.Opt("critical") == "1")) { _abort = true; Out("ABORT critical step failed; remaining steps are skipped"); }
                _ctx = null;
                // one step may finish per frame when it did real work; trivial ones chain in the same frame
                if (Steps.YieldAfter(_steps[_index].Verb)) return;
            }
        }

        void Record(StepLine s, StepResult r)
        {
            string tag = r.Outcome == Outcome.Pass ? "PASS" : r.Outcome == Outcome.Fail ? "FAIL" : "SKIP";
            if (r.Outcome == Outcome.Pass) _pass++; else if (r.Outcome == Outcome.Fail) _fail++; else _skip++;
            Out(tag + " " + (_index + 1) + " " + s.Text + (string.IsNullOrEmpty(r.Message) ? "" : " :: " + r.Message));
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
            if (_finished) return;
            _finished = true;
            Out("AUTOTEST DONE pass=" + _pass + " fail=" + _fail + " skip=" + _skip);
        }

        /// <summary>Used by the quit step: write DONE first so the runner script sees it, then leave the game.</summary>
        public static void FinishNow()
        {
            if (_instance != null) _instance.Finish();
        }
    }
}
