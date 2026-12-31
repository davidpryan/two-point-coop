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
        /// <summary>Set when the line came in through "include": the included scenario's name (its barrier prefix).</summary>
        public string Scope;
        /// <summary>Batch 38a: set when the line came in through "include ... quick=1" (museum-all): a "wait-seconds N quick=M"
        /// step then waits M s. For pure let-it-run waits whose drift check the rest of the long run already covers.</summary>
        public bool Quick;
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
        // timing, seconds since the process started (Time.realtimeSinceStartup): -1 until reached
        static double _tBegin = -1, _tPatches = -1, _tFirst = -1, _tLevel = -1, _tJoin = -1, _tSession = -1, _nextMark;
        static readonly List<KeyValuePair<double, string>> _durations = new List<KeyValuePair<double, string>>();
        static bool _finished, _abort, _begun;
        // hold/queue mode: tags persist so barriers in later batches never meet released ones; _batch = the running queued file
        static readonly Dictionary<string, int> _tags = new Dictionary<string, int>();
        static string _batch;
        static int _batchPass, _batchFail, _batchSkip;
        static double _batchStart;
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
                _tBegin = Now;
                ClearQueue();
                _steps = Expand(Parse(text, out errs), 0, errs, _tags);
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
            if (_tPatches < 0) _tPatches = now;
            if (now >= _nextMark) { _nextMark = now + 0.5; Mark(now); }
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
                    if (_abort && !(s.Verb == "hold" && _batch != null)) { Record(s, StepResult.Skip("scenario aborted by an earlier critical failure")); continue; }
                    _ctx = new StepCtx { Line = s, First = true };
                    _stepStart = now;
                    if (_tFirst < 0) _tFirst = now;
                    if (s.Verb == "join" && _tJoin < 0) _tJoin = now;
                    _stepTimeout = s.OptNum("timeout", Steps.DefaultTimeout(s.Verb));
                    Out("STEP " + (_index + 1) + " (line " + s.LineNo + "): " + s.Text);
                }
                _ctx.Elapsed = now - _stepStart;
                var r = _ctx.Line.Verb == "hold" ? Hold(_ctx) : Steps.Run(_ctx);
                _ctx.First = false;
                if (r.Outcome == Outcome.Pending && _ctx.Elapsed > _stepTimeout)
                    r = StepResult.Fail("timed out after " + _stepTimeout.ToString("0", CultureInfo.InvariantCulture) + " s" + (string.IsNullOrEmpty(_ctx.Note) ? "" : "; stalled at: " + _ctx.Note));
                if (r.Outcome == Outcome.Pending) return;
                var line = _ctx.Line;
                Record(line, r, _ctx.Elapsed);
                _ctx = null;
                if ((line.Verb == "quit" || (line.Verb == "hold" && r.Message == "quit")) && r.Outcome != Outcome.Fail) { Finish(); Unattended.Quit(); return; }
                // Live 2026-12-15 (M2): after one barrier timed out the copies stayed a barrier apart and every later barrier timed
                // out too (300 s each, 35 minutes in all), so a timed-out barrier now ends the run (critical=0 keeps the old way).
                bool barrierTimeout = line.Verb == "barrier" && r.Message != null && r.Message.StartsWith("timed out", StringComparison.Ordinal);
                if (r.Outcome == Outcome.Fail && (((Steps.IsCritical(line.Verb) || barrierTimeout) && line.Opt("critical") != "0") || line.Opt("critical") == "1"))
                {
                    _abort = true;
                    // in a queued batch the copies stay up for the next one, so this must not read as ABORT to run-autotest.ps1's fail fast
                    Out(_batch != null ? "QUEUE STOPPED critical step failed; the rest of " + _batch + " is skipped" : "ABORT critical step failed; remaining steps are skipped");
                }
                if (Steps.YieldAfter(line.Verb)) return;
            }
        }

        static string QueueDir { get { return Path.Combine(Path.Combine(Paths.BepInExRootPath, "scenarios"), "queue"); } }

        static void ClearQueue()
        {
            try { if (Directory.Exists(QueueDir)) foreach (var f in Directory.GetFiles(QueueDir, "*.txt")) File.Delete(f); }
            catch (Exception ex) { Out("NOTE could not clear " + QueueDir + ": " + ex.Message); }
        }

        /// <summary>"hold [for=SECONDS]": keeps the game open and runs queued scenario text, so one launch serves many test batches
        /// (scenario edits need no relaunch; a new DLL still does). Every 0.5 s it takes the oldest BepInEx\scenarios\queue\*.txt
        /// (by name), deletes it, and splices its steps in after this one (include works inside), followed by another hold.
        /// A file whose text is just "quit" ends the run like the quit step. When a batch ends: "QUEUE DONE &lt;file&gt; pass= fail= skip=".
        /// A critical failure skips the rest of that batch only. for= ends the hold (pass) after that long with nothing queued.
        /// museum/scripts/queue-scenario.ps1 drives it from the PC.</summary>
        static StepResult Hold(StepCtx c)
        {
            if (c.First)
            {
                if (_batch != null)
                {
                    Out("QUEUE DONE " + _batch + " pass=" + (_pass - _batchPass) + " fail=" + (_fail - _batchFail) + " skip=" + (_skip - _batchSkip)
                        + " took=" + (Now - _batchStart).ToString("0.0", CultureInfo.InvariantCulture) + "s");
                    _batch = null; _abort = false;
                }
                Out("HOLD waiting for " + QueueDir + "\\*.txt (pass=" + _pass + " fail=" + _fail + " skip=" + _skip + ")");
                c.State["poll"] = -10.0;
            }
            double every = 0.5;   // was 2 s: a queued batch starts sooner (one directory listing, cheap)
            if (c.Elapsed - c.Get<double>("poll", -10) < every) return StepResult.Pending;
            c.State["poll"] = c.Elapsed;
            string file = null;
            try
            {
                if (Directory.Exists(QueueDir))
                {
                    var files = Directory.GetFiles(QueueDir, "*.txt");
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    if (files.Length > 0) file = files[0];
                }
            }
            catch (Exception) { }
            if (file == null)
            {
                double max = c.Line.OptNum("for", 0);
                if (max > 0 && c.Elapsed >= max) return StepResult.Pass("nothing queued for " + max.ToString("0", CultureInfo.InvariantCulture) + " s");
                return StepResult.Pending;
            }
            string text, name = Path.GetFileNameWithoutExtension(file);
            try { text = File.ReadAllText(file, Encoding.UTF8); File.Delete(file); }
            catch (Exception) { return StepResult.Pending; }   // still being written; next poll
            if (text.Trim().Equals("quit", StringComparison.OrdinalIgnoreCase)) return StepResult.Pass("quit");
            List<string> errs;
            var lines = Expand(Parse(text, out errs), 0, errs, _tags);
            foreach (var e in errs) { Out("FAIL parse " + name + ": " + e); _fail++; }
            var again = new StepLine { LineNo = c.Line.LineNo, Text = "hold", Verb = "hold", Scope = c.Line.Scope };
            foreach (var kv in c.Line.Opts) again.Opts[kv.Key] = kv.Value;
            lines.Add(again);
            _steps.InsertRange(_index + 1, lines);
            _batch = name; _batchPass = _pass; _batchFail = _fail; _batchSkip = _skip; _batchStart = Now;
            Out("QUEUE START " + name + ", " + (lines.Count - 1) + " steps");
            return StepResult.Pass("queued " + name);
        }

        static void Record(StepLine s, StepResult r, double secs = -1)
        {
            string tag = r.Outcome == Outcome.Pass ? "PASS" : r.Outcome == Outcome.Fail ? "FAIL" : "SKIP";
            if (r.Outcome == Outcome.Pass) _pass++; else if (r.Outcome == Outcome.Fail) _fail++; else _skip++;
            string took = secs >= 0.05 ? " [" + secs.ToString("0.0", CultureInfo.InvariantCulture) + " s]" : "";
            if (secs >= 0) _durations.Add(new KeyValuePair<double, string>(secs, (_index + 1) + " " + s.Text));
            Out(tag + " " + (_index + 1) + " " + s.Text + took + (string.IsNullOrEmpty(r.Message) ? "" : " :: " + r.Message));
        }

        /// <summary>Notes the first time this copy is in a museum and in an active co-op session (twice a second, cheap).</summary>
        static void Mark(double now)
        {
            if (_tLevel >= 0 && _tSession >= 0) return;   // both noted (they are set once per process)
            try
            {
                if (_tLevel < 0 && Steps.InLevel) _tLevel = now;
                if (_tSession < 0 && Runner.Session != null && Steps.InLevel)
                {
                    var s = Runner.Session;
                    bool on = Role == "client" ? s.State == TwoPointCoop.Core.Coop.ClientState.Active : s.ActivePlayers.Count > 0;
                    if (on) _tSession = now;
                }
            }
            catch (Exception) { }
        }

        /// <summary>One line for run-autotest.ps1 and people: where the run's time went (seconds since the process started).
        /// load = process start to plugin load, patches = to the late patches, level = to the first museum, session = to an
        /// active co-op session; join = join step start to that session; slowest = the steps that took longest.</summary>
        static void Timing()
        {
            try
            {
                double now = Now;
                Func<double, string> f = t => t < 0 ? "-" : t.ToString("0.0", CultureInfo.InvariantCulture);
                string join = _tJoin >= 0 && _tSession >= _tJoin ? f(_tSession - _tJoin) : "-";
                Out("TIMING load=" + f(_tBegin) + " patches=" + f(_tPatches) + " first-step=" + f(_tFirst) + " level=" + f(_tLevel)
                    + " session=" + f(_tSession) + " join=" + join + " end=" + f(now) + " steps=" + f(_tFirst >= 0 ? now - _tFirst : -1));
                _durations.Sort((a, b) => b.Key.CompareTo(a.Key));
                var top = new List<string>();
                for (int i = 0; i < _durations.Count && i < 5; i++)
                    if (_durations[i].Key >= 1) top.Add(_durations[i].Key.ToString("0.0", CultureInfo.InvariantCulture) + " s: " + _durations[i].Value);
                if (top.Count > 0) Out("TIMING slowest " + string.Join(" | ", top.ToArray()));
            }
            catch (Exception) { }
        }

        static void Finish()
        {
            if (_finished) return;
            _finished = true;
            Timing();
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

        /// <summary>"include &lt;name&gt; [section=body] [as=tag]" splices another scenario's steps in, so several scenarios share
        /// one boot and one join. Only the lines after "section body" up to the next "section" line are taken (the whole file
        /// when it has no such section), so a scenario can keep its own setup and quit for running alone. Included barriers
        /// are renamed "&lt;tag&gt;/&lt;name&gt;" (tag = the name, or as=; a repeat gets "#2") so they never meet one already released.
        /// "section" lines are markers only and are dropped. Nesting stops at depth 4.</summary>
        static List<StepLine> Expand(List<StepLine> steps, int depth, List<string> errs, Dictionary<string, int> tags)
        {
            var res = new List<StepLine>();
            foreach (var s in steps)
            {
                if (s.Verb == "section") continue;
                if (s.Verb != "include") { res.Add(s); continue; }
                string name = s.Arg(0);
                if (name.Length == 0 || s.RoleFilter != null) { errs.Add("line " + s.LineNo + ": usage: include <scenario> [section=body] [as=tag] [quick=1] (no role filter)"); continue; }
                if (depth >= 4) { errs.Add("line " + s.LineNo + ": include '" + name + "' nested too deep"); continue; }
                string src, text = Load(name, out src);
                if (text == null) { errs.Add("line " + s.LineNo + ": include '" + name + "' not found"); continue; }
                List<string> inner;
                var lines = Parse(text, out inner);
                foreach (var e in inner) errs.Add(name + " " + e);
                lines = Section(lines, s.Opt("section", "body"));
                string tag = s.Opt("as", name);
                bool quick = s.Opt("quick") == "1";
                int n; tags.TryGetValue(tag, out n); tags[tag] = ++n;
                if (n > 1) tag += "#" + n;
                lines = Expand(lines, depth + 1, errs, tags);
                foreach (var t in lines)
                {
                    if (t.Verb == "barrier" && t.Args.Count > 0) t.Args[0] = tag + "/" + t.Args[0];
                    t.Scope = t.Scope == null ? tag : tag + "/" + t.Scope;
                    if (quick) t.Quick = true;
                    t.Text = tag + ": " + t.Text;
                    res.Add(t);
                }
                Out("INCLUDE " + name + " as " + tag + " from " + src + ", " + lines.Count + " steps");
            }
            return res;
        }

        static List<StepLine> Section(List<StepLine> lines, string part)
        {
            int start = lines.FindIndex(l => l.Verb == "section" && string.Equals(l.Arg(0), part, StringComparison.OrdinalIgnoreCase));
            if (start < 0) return lines;
            var res = new List<StepLine>();
            for (int i = start + 1; i < lines.Count && lines[i].Verb != "section"; i++) res.Add(lines[i]);
            return res;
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
