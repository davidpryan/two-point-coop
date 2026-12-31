using System;
using System.IO;
using System.Linq;
using TwoPointCoop.Core.Coop;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>Steps for the co-op buttons "Report a desync" and "Resync": they call the same code the buttons call.</summary>
    public static class UxOps
    {
        static DateTime _reportMark = DateTime.MinValue;

        /// <summary>report-desync: what the button does (this copy asks every copy to write a bundle under one new id).</summary>
        public static StepResult ReportDesync(StepCtx c)
        {
            if (Settings.Role == Role.Solo) return StepResult.Skip("role=solo");
            var s = Net.CoopRunner.Session;
            if (s == null) return StepResult.Fail("no co-op session");
            _reportMark = DateTime.Now.AddSeconds(-1);
            string id = CoopUi.RequestReport(s);
            return id != null ? StepResult.Pass("report " + id + " requested") : StepResult.Fail("not connected: nothing to report");
        }

        /// <summary>expect-report [files=a,b,c]: a bundle folder under CoopReports newer than the last report-desync on this copy (else newer than
        /// this game process) holds all files, non-empty. Logs the folder.</summary>
        public static StepResult ExpectReport(StepCtx c)
        {
            if (Settings.Role == Role.Solo) return StepResult.Skip("role=solo");
            string[] files = c.Line.Opt("files", "summary.txt,digest.txt,mod-log-tail.txt").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            string game = Testing.SecondInstance.GameFolder();
            string root = game == null ? null : Path.Combine(game, "CoopReports");
            DateTime since = _reportMark != DateTime.MinValue ? _reportMark : System.Diagnostics.Process.GetCurrentProcess().StartTime;
            c.Note = "no complete bundle under " + root;
            if (root == null || !Directory.Exists(root)) return StepResult.Pending;
            foreach (string d in Directory.GetDirectories(root).OrderByDescending(x => Directory.GetLastWriteTime(x)))
            {
                if (Directory.GetLastWriteTime(d) < since) break;
                bool ok = files.All(f => { var fi = new FileInfo(Path.Combine(d, f.Trim())); return fi.Exists && fi.Length > 0; });
                if (!ok) continue;
                TestBot.Out("LOG report bundle " + d);
                return StepResult.Pass(d);
            }
            return StepResult.Pending;
        }

        /// <summary>manual-resync: client = the Resync button (RequestManualResync), host = "Resync all players" (ResyncAll). Then waits for the
        /// reload to be seen and finished (client: Loading, then Active in a level again; host: clients dropped out of Active, then back).</summary>
        public static StepResult ManualResync(StepCtx c)
        {
            if (Settings.Role == Role.Solo) return StepResult.Skip("role=solo");
            var s = Net.CoopRunner.Session;
            if (s == null) return StepResult.Fail("no co-op session");
            bool host = Settings.Role == Role.Host;
            if (!c.Get<bool>("sent"))
            {
                // The button is greyed during the cooldown; wait it out instead of failing.
                if (!s.CanManualResync) { c.Note = "resync cooldown " + (int)s.ManualResyncWait + " s"; return StepResult.Pending; }
                int n = host ? s.ActivePlayers.Count : 1;
                c.State["r0"] = s.Resyncs;
                bool ok = host ? s.ResyncAll() > 0 : s.RequestManualResync();
                if (!ok) return StepResult.Fail("resync not possible right now");
                c.State["sent"] = true; c.State["want"] = n; c.State["t"] = c.Elapsed;
                return StepResult.Pending;
            }
            int want = c.Get<int>("want", 1);
            bool inLevel = host ? s.ActivePlayers.Count >= want : s.State == ClientState.Active && Ops.InLevel();
            bool left = host ? s.ActivePlayers.Count < want : s.State != ClientState.Active || !Ops.InLevel();
            if (left) c.State["left"] = true;
            bool seen = c.Get<bool>("left");
            c.Note = (seen ? "reloading" : "waiting for the reload to start") + "; state=" + s.State;
            // host: a pass needs proof that a save really went out (CoopSession.Resyncs went up, Sweep 21 S21-T4); without it the step
            // waits until its timeout fails it
            int r0 = c.Get<int>("r0");
            bool counted = !host || s.Resyncs > r0;
            if (host && !counted) c.Note += "; waiting for the resync count to rise (resyncs=" + s.Resyncs + ", was " + r0 + ")";
            if (seen && inLevel && counted) return StepResult.Pass("resynced" + (host ? " (resyncs " + r0 + " -> " + s.Resyncs + ")" : ""));
            if (!seen && c.Elapsed - c.Get<float>("t") > 30)
            {
                if (host && counted) return StepResult.Pass("reload not observed on the host (clients may have been quick), resyncs " + r0 + " -> " + s.Resyncs + "; the digest check decides");
                if (!host) return StepResult.Fail("the reload never started after the resync request");
            }
            return StepResult.Pending;
        }
    }
}
