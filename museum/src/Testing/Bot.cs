extern alias unitycore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using BepInEx;

namespace TpmCoop.Testing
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

    /// <summary>One scenario line: "[filter] verb arg arg key=value". Same format as the Hospital bot (docs/AUTOTEST.md).</summary>
    public sealed class StepLine
    {
        public int LineNo;
        public string Text, Verb, RoleFilter;
        public List<string> Args = new List<string>();
        public Dictionary<string, string> Opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Arg(int i, string dflt = "") { return i < Args.Count ? Args[i] : dflt; }
        public string Opt(string k, string dflt = "") { string v; return Opts.TryGetValue(k, out v) ? v : dflt; }
        public double OptNum(string k, double dflt)
        {
            string v; double d;
            return Opts.TryGetValue(k, out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : dflt;
        }
    }

    public sealed class StepCtx
    {
        public StepLine Line;
        public bool First;
        public double Elapsed;
        public string Note;
        public Dictionary<string, object> State = new Dictionary<string, object>();
        public T Get<T>(string k, T dflt = default(T)) { object o; return State.TryGetValue(k, out o) && o is T ? (T)o : dflt; }
    }

    /// <summary>Runs a text scenario from coop.cfg autotest=&lt;name&gt;, polled once per frame from the GameApp.Update pump (no
    /// MonoBehaviour: ClassInjector is broken here). Drives the game from code only: no mouse, keyboard or window control.
    /// Log: BepInEx\coop-autotest.log (rewritten each start): "STEP n (line L): text", "PASS|FAIL|SKIP n text :: message",
    /// then "AUTOTEST DONE pass=N fail=N skip=N" (what museum/scripts/run-autotest.ps1 waits for). See museum/AUTOTEST.md.</summary>
    public static class Bot
    {
        static string _logPath;
        static List<StepLine> _steps;
        static int _index = -1;
        static StepCtx _ctx;
        static double _stepStart, _stepTimeout, _startAt = -1, _nextMute;
        static int _pass, _fail, _skip;
        static bool _finished, _abort, _begun;
        public static string Role = "solo", Name = "";

        public static bool Running { get { return _begun && !_finished; } }
        public static bool Active { get { return _begun; } }

        public static double Now
        {
            get { try { return unitycore::UnityEngine.Time.realtimeSinceStartupAsDouble; } catch (Exception) { return 0; } }
        }

        /// <summary>From CoopPlugin.Load when coop.cfg has autotest=. Never throws.</summary>
        public static void Begin(CoopCfg cfg)
        {
            try
            {
                _begun = true;
                Role = cfg.Role == CfgRole.Host ? "host" : cfg.Role == CfgRole.Client ? "client" : "solo";
                Name = cfg.Name ?? "";
                _logPath = Path.Combine(Paths.BepInExRootPath, "coop-autotest.log");
                File.WriteAllText(_logPath, "", Encoding.UTF8);
                Out("AUTOTEST START scenario=" + cfg.Autotest + " role=" + Role + " name=" + Name + " mod=" + CoopPlugin.Version + " time=" + DateTime.Now.ToString("s"));
                string src;
                string text = Load(cfg.Autotest, out src);
                if (text == null)
                {
                    Out("FAIL scenario '" + cfg.Autotest + "' not found (embedded: " + string.Join(", ", EmbeddedNames()) + ")");
                    _fail++; Finish(); return;
                }
                List<string> errs;
                _steps = Parse(text, out errs);
                Out("SCENARIO " + cfg.Autotest + " from " + src + ", " + _steps.Count + " steps");
                foreach (var e in errs) { Out("FAIL parse: " + e); _fail++; }
            }
            catch (Exception ex) { CoopPlugin.Error("autotest begin", ex); Out("FAIL begin: " + ex.Message); _fail++; Finish(); }
        }

        /// <summary>Appends to coop-autotest.log only (written at once, unlike LogOutput.log, whose last lines a native crash can
        /// lose): trace hits, steps and the session's own log lines, so the last line before a crash is really the last.</summary>
        public static void Trace(string line)
        {
            try
            {
                if (_logPath != null)
                    File.AppendAllText(_logPath, "[" + DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "] TRACE " + line + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception) { }
        }

        public static void Out(string line)
        {
            try
            {
                string l = "[" + DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "] " + line;
                if (_logPath != null) File.AppendAllText(_logPath, l + Environment.NewLine, Encoding.UTF8);
                CoopPlugin.Say("[autotest] " + line);
            }
            catch (Exception) { }
        }

        /// <summary>Every frame (GameApp.Update postfix). Waits for the late patches, then 3 s, then polls the current step.</summary>
        static bool _authDetached;
        static double _nextAuth;

        public static void Tick()
        {
            if (!_begun) return;
            double now = Now;
            if (CoopCfg.Current != null && CoopCfg.Current.Mute && now >= _nextMute) { _nextMute = now + 2; Unattended.Mute(); }
            if (!_authDetached && now >= _nextAuth) { _nextAuth = now + 2; _authDetached = Unattended.DetachAuthCheck(); }
            if (_finished || _steps == null || !Runner.PatchesReady) return;
            Sync.Poll();
            if (_startAt < 0) { _startAt = now + 3; Unattended.Prepare(); return; }
            if (now < _startAt) return;
            try { Step(now); }
            catch (Exception ex)
            {
                Out("FAIL step " + (_index + 1) + " threw: " + ex);
                _fail++; _ctx = null;
                if (_index + 1 >= _steps.Count) Finish();
            }
        }

        static void Step(double now)
        {
            for (int guard = 0; guard < 50; guard++)
            {
                if (_ctx == null)
                {
                    _index++;
                    if (_index >= _steps.Count) { Finish(); return; }
                    var s = _steps[_index];
                    if (s.RoleFilter != null && !RoleMatches(s.RoleFilter)) { Record(s, StepResult.Skip("not for [" + s.RoleFilter + "]")); continue; }
                    if (_abort) { Record(s, StepResult.Skip("scenario aborted by an earlier critical failure")); continue; }
                    _ctx = new StepCtx { Line = s, First = true };
                    _stepStart = now;
                    _stepTimeout = s.OptNum("timeout", Steps.DefaultTimeout(s.Verb));
                    Out("STEP " + (_index + 1) + " (line " + s.LineNo + "): " + s.Text);
                }
                _ctx.Elapsed = now - _stepStart;
                var r = Steps.Run(_ctx);
                _ctx.First = false;
                if (r.Outcome == Outcome.Pending && _ctx.Elapsed > _stepTimeout)
                    r = StepResult.Fail("timed out after " + _stepTimeout.ToString("0", CultureInfo.InvariantCulture) + " s" + (string.IsNullOrEmpty(_ctx.Note) ? "" : "; stalled at: " + _ctx.Note));
                if (r.Outcome == Outcome.Pending) return;
                var line = _ctx.Line;
                Record(line, r);
                _ctx = null;
                if (line.Verb == "quit" && r.Outcome != Outcome.Fail) { Finish(); Unattended.Quit(); return; }
                if (r.Outcome == Outcome.Fail && ((Steps.IsCritical(line.Verb) && line.Opt("critical") != "0") || line.Opt("critical") == "1"))
                { _abort = true; Out("ABORT critical step failed; remaining steps are skipped"); }
                if (Steps.YieldAfter(line.Verb)) return;
            }
        }

        static void Record(StepLine s, StepResult r)
        {
            string tag = r.Outcome == Outcome.Pass ? "PASS" : r.Outcome == Outcome.Fail ? "FAIL" : "SKIP";
            if (r.Outcome == Outcome.Pass) _pass++; else if (r.Outcome == Outcome.Fail) _fail++; else _skip++;
            Out(tag + " " + (_index + 1) + " " + s.Text + (string.IsNullOrEmpty(r.Message) ? "" : " :: " + r.Message));
        }

        static void Finish()
        {
            if (_finished) return;
            _finished = true;
            Out("AUTOTEST DONE pass=" + _pass + " fail=" + _fail + " skip=" + _skip);
            if (Role == "client") Sync.Bye("pass=" + _pass + " fail=" + _fail + (_abort ? " aborted" : ""));
        }

        // ---- scenario text

        /// <summary>Override file first (BepInEx\scenarios\&lt;name&gt;.txt, then &lt;game&gt;\autotest\&lt;name&gt;.txt), else the embedded resource.</summary>
        static string Load(string name, out string source)
        {
            string[] files =
            {
                Path.Combine(Path.Combine(Paths.BepInExRootPath, "scenarios"), name + ".txt"),
                Path.Combine(Path.Combine(Paths.GameRootPath, "autotest"), name + ".txt"),
            };
            foreach (var f in files) if (File.Exists(f)) { source = "file " + f; return File.ReadAllText(f, Encoding.UTF8); }
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("scenario." + name + ".txt"))
            {
                if (s != null) { source = "embedded scenario." + name + ".txt"; using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd(); }
            }
            source = null;
            return null;
        }

        static string[] EmbeddedNames()
        {
            var l = new List<string>();
            foreach (var n in Assembly.GetExecutingAssembly().GetManifestResourceNames())
                if (n.StartsWith("scenario.", StringComparison.Ordinal) && n.EndsWith(".txt", StringComparison.Ordinal)) l.Add(n.Substring(9, n.Length - 13));
            return l.ToArray();
        }

        /// <summary>"host", "client", "solo", "client:B" or just "B" (the copy's coop.cfg name).</summary>
        static bool RoleMatches(string f)
        {
            string role = Role, name = Name.ToLowerInvariant();
            if (f == role) return true;
            if (f == "host" || f == "client" || f == "solo") return false;
            if (f.StartsWith("client:", StringComparison.Ordinal)) return role == "client" && f.Substring(7) == name;
            return f == name;
        }

        public static List<StepLine> Parse(string text, out List<string> errors)
        {
            errors = new List<string>();
            var steps = new List<StepLine>();
            var lines = text.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                int h = line.IndexOf('#');
                if (h >= 0) line = line.Substring(0, h);
                line = line.Trim();
                if (line.Length == 0) continue;
                var s = new StepLine { LineNo = i + 1, Text = line };
                var toks = Tokenize(line);
                if (toks.Count > 0 && toks[0].StartsWith("[", StringComparison.Ordinal) && toks[0].EndsWith("]", StringComparison.Ordinal))
                {
                    s.RoleFilter = toks[0].Substring(1, toks[0].Length - 2).ToLowerInvariant();
                    toks.RemoveAt(0);
                }
                if (toks.Count == 0) { errors.Add("line " + s.LineNo + ": role filter without a step"); continue; }
                s.Verb = toks[0].ToLowerInvariant();
                for (int t = 1; t < toks.Count; t++)
                {
                    int eq = toks[t].IndexOf('=');
                    if (eq > 0 && char.IsLetter(toks[t][0])) s.Opts[toks[t].Substring(0, eq)] = toks[t].Substring(eq + 1);
                    else s.Args.Add(toks[t]);
                }
                if (!Steps.Known(s.Verb)) errors.Add("line " + s.LineNo + ": unknown step '" + s.Verb + "'");
                steps.Add(s);
            }
            return steps;
        }

        static List<string> Tokenize(string line)
        {
            var res = new List<string>();
            var sb = new StringBuilder();
            bool quoted = false;
            foreach (char c in line)
            {
                if (c == '"') { quoted = !quoted; continue; }
                if (!quoted && char.IsWhiteSpace(c)) { if (sb.Length > 0) { res.Add(sb.ToString()); sb.Length = 0; } continue; }
                sb.Append(c);
            }
            if (sb.Length > 0) res.Add(sb.ToString());
            return res;
        }
    }
}
