using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>One parsed scenario line: "[role] verb arg arg key=value".</summary>
    public sealed class StepLine
    {
        public int LineNo;
        public string Text;                 // original text, for the log
        public string Verb;
        public string Scope;                // set when the line came in through "include": the included scenario's tag
        public List<string> Args = new List<string>();
        public Dictionary<string, string> Opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string RoleFilter;           // null = every role; "host", "client", "solo", "client:<name>" or "<name>"

        public string Arg(int i, string dflt = "") { return i < Args.Count ? Args[i] : dflt; }
        public string Opt(string k, string dflt = "") { string v; return Opts.TryGetValue(k, out v) ? v : dflt; }
        public double OptNum(string k, double dflt)
        {
            string v; double d;
            return Opts.TryGetValue(k, out v) && double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) ? d : dflt;
        }
    }

    /// <summary>Scenario text: embedded resource "scenario.&lt;name&gt;.txt" (from tests/scenarios/&lt;name&gt;.txt), or an
    /// override file Mods/TwoPointCoop/scenarios/&lt;name&gt;.txt (or autotest/&lt;name&gt;.txt in the game folder) that wins.</summary>
    public static class Scenario
    {
        public static string Load(string name, string modFolder, out string source)
        {
            string[] overrides =
            {
                Path.Combine(Path.Combine(modFolder, "scenarios"), name + ".txt"),
                Path.Combine(Path.Combine(Directory.GetCurrentDirectory(), "autotest"), name + ".txt"),
            };
            foreach (string p in overrides)
                if (File.Exists(p)) { source = "file " + p; return File.ReadAllText(p, Encoding.UTF8); }
            Assembly asm = typeof(Scenario).Assembly;
            string res = "scenario." + name + ".txt";
            using (Stream s = asm.GetManifestResourceStream(res))
            {
                if (s != null)
                {
                    source = "embedded " + res;
                    using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
                }
            }
            source = null;
            return null;
        }

        /// <summary>Filter text is "host", "client", "solo", or "client:&lt;name&gt;" / "&lt;name&gt;" to pick one copy by its coop.cfg name
        /// (a role word wins over a name; names are matched case-insensitively), e.g. "[client:B]" or "[C]".</summary>
        public static bool RoleMatches(string filter, string role, string name)
        {
            filter = filter.ToLowerInvariant(); role = role.ToLowerInvariant(); name = (name ?? "").ToLowerInvariant();
            if (filter == role) return true;
            if (filter == "host" || filter == "client" || filter == "solo") return false;
            if (filter.StartsWith("client:")) return role == "client" && filter.Substring(7) == name;
            return filter == name;
        }

        /// <summary>"include &lt;name&gt; [section=body] [as=tag]" splices another scenario's steps in at load, so several scenarios
        /// share one boot and one join. Only the lines after "section body" up to the next "section" line are taken (the whole
        /// file when it has no such section). Included barriers become "&lt;tag&gt;/&lt;name&gt;" (tag = the name, or as=; a repeat gets
        /// "#2") so they never meet an already-released barrier; steps log as "&lt;tag&gt;: ...". "section" lines are dropped.
        /// No role filter on the include line; nesting stops at depth 4.</summary>
        public static List<StepLine> Expand(List<StepLine> steps, string modFolder, List<string> errs, Action<string> log, int depth = 0, Dictionary<string, int> tags = null)
        {
            if (tags == null) tags = new Dictionary<string, int>();
            var res = new List<StepLine>();
            foreach (StepLine s in steps)
            {
                if (s.Verb == "section") continue;
                if (s.Verb != "include") { res.Add(s); continue; }
                string name = s.Arg(0);
                if (name.Length == 0 || s.RoleFilter != null) { errs.Add("line " + s.LineNo + ": usage: include <scenario> [section=body] [as=tag] (no role filter)"); continue; }
                if (depth >= 4) { errs.Add("line " + s.LineNo + ": include '" + name + "' nested too deep"); continue; }
                string src, text = Load(name, modFolder, out src);
                if (text == null) { errs.Add("line " + s.LineNo + ": include '" + name + "' not found"); continue; }
                List<string> inner;
                List<StepLine> lines = Parse(text, out inner);
                foreach (string e in inner) errs.Add(name + " " + e);
                lines = Section(lines, s.Opt("section", "body"));
                string tag = s.Opt("as", name);
                int n; tags.TryGetValue(tag, out n); tags[tag] = ++n;
                if (n > 1) tag += "#" + n;
                lines = Expand(lines, modFolder, errs, log, depth + 1, tags);
                foreach (StepLine t in lines)
                {
                    if (t.Verb == "barrier" && t.Args.Count > 0) t.Args[0] = tag + "/" + t.Args[0];
                    t.Scope = t.Scope == null ? tag : tag + "/" + t.Scope;
                    t.Text = tag + ": " + t.Text;
                    res.Add(t);
                }
                if (log != null) log("INCLUDE " + name + " as " + tag + " from " + src + ", " + lines.Count + " steps");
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

        public static string[] EmbeddedNames()
        {
            var l = new List<string>();
            foreach (string n in typeof(Scenario).Assembly.GetManifestResourceNames())
                if (n.StartsWith("scenario.") && n.EndsWith(".txt")) l.Add(n.Substring(9, n.Length - 13));
            return l.ToArray();
        }

        public static List<StepLine> Parse(string text, out List<string> errors)
        {
            errors = new List<string>();
            var steps = new List<StepLine>();
            string[] lines = text.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                int h = line.IndexOf('#');
                if (h >= 0) line = line.Substring(0, h);
                line = line.Trim();
                if (line.Length == 0) continue;
                var s = new StepLine { LineNo = i + 1, Text = line };
                List<string> toks = Tokenize(line);
                if (toks.Count > 0 && toks[0].StartsWith("[") && toks[0].EndsWith("]"))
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
