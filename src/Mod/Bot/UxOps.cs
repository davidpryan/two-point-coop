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

        /// <summary>ui-ping: pings where this copy's camera looks (the ping key; no mouse moves in a test).</summary>
        public static StepResult UiPing(StepCtx c)
        {
            if (Settings.Role == Role.Solo) return StepResult.Skip("role=solo");
            var cam = Game.Level == null ? null : Game.Level.CameraLogic;
            if (cam == null) return StepResult.Fail("no camera");
            var at = cam.GetTargetFocalPoint();
            return CoopUi.TestPing(at) ? StepResult.Pass("pinged " + at) : StepResult.Fail("the ping was not sent");
        }

        /// <summary>expect-ui [parts|look|players|editing|waiting]: the co-op interface works in the running game. parts (default): opens the window,
        /// help, settings, a key choice and the chat, and checks each for drawing errors, fit and who has the keyboard (Core UiCheck). look: the look
        /// key brings the camera to another player's ping. players: every other player has a name and a known spot. editing / waiting: such a sign
        /// has been on this copy's screen since the start (waiting: skipped when the link was too fast for one).</summary>
        public static StepResult ExpectUi(StepCtx c)
        {
            string what = c.Line.Arg(0, "parts");
            if (Overlay.Errors > 0) return StepResult.Fail(Overlay.Errors + " overlay drawing error(s), see the log");
            if (what == "parts")
            {
                var ui = c.Get<UiCheck>("ui");
                if (ui == null) c.State["ui"] = ui = new UiCheck(CoopUi.TestHost());
                string r = ui.Step(UnityEngine.Time.realtimeSinceStartup);
                c.Note = "at " + ui.Part;
                return r == null ? StepResult.Pending : r.Length == 0 ? StepResult.Pass(ui.Done) : StepResult.Fail(r);
            }
            if (Settings.Role == Role.Solo) return StepResult.Skip("role=solo");
            var s = Net.CoopRunner.Session;
            if (s == null) return StepResult.Fail("no co-op session");
            switch (what)
            {
                case "look":
                    if (!c.Get<bool>("jumped"))
                    {
                        var to = CoopUi.TestLook();
                        if (to == null) { c.Note = "no ping of another player yet"; return StepResult.Pending; }
                        c.State["to"] = to.Value; c.State["jumped"] = true;
                        return StepResult.Pending;
                    }
                    var cam = Game.Level == null ? null : Game.Level.CameraLogic;
                    if (cam == null) return StepResult.Fail("no camera");
                    var ping = c.Get<UnityEngine.Vector3>("to");
                    var d = cam.GetFocalPoint() - ping; d.y = 0f;
                    var dt = cam.GetTargetFocalPoint() - ping; dt.y = 0f;
                    c.Note = "the camera is " + d.magnitude.ToString("0.0") + " m from the ping";
                    if (d.magnitude < 3f) return StepResult.Pass(c.Note);
                    // A ping near the map corner may lie outside this copy's camera bounds (PC run on 0.14.92, coop-ux: ping at -96,95,
                    // target held 21.5 m away; the host had sold plots, so the bounds differ): the camera goes as near as the game lets
                    // it, the bounds-clamped ping. Pass when both the camera and its target are there. S58-2.
                    UnityEngine.Vector3 clamped;
                    if (ClampedToCameraBounds(cam, ping, out clamped))
                    {
                        var dc = cam.GetFocalPoint() - clamped; dc.y = 0f;
                        var dtc = cam.GetTargetFocalPoint() - clamped; dtc.y = 0f;
                        if (dc.magnitude < 3f && dtc.magnitude < 3f)
                            return StepResult.Pass(c.Note + "; the ping is outside the camera bounds and the camera is " + dc.magnitude.ToString("0.0") + " m from the nearest spot it can centre on");
                    }
                    // Say why it is not getting there (PC run 347: B's camera stayed 82 m away for 20 s with no reason logged). The game
                    // moves the camera only in Level.Update, and not while super-paused or while a pause-time menu is open; the target
                    // can be moved off the ping by input (pan keys, drag) or clamped to the hospital's camera bounds.
                    var lv = Game.Level;
                    bool superPaused = lv.GameTime != null && lv.GameTime.IsSuperPaused;
                    bool menu = lv.HUD != null && lv.HUD.IsPauseTimeMenuOpen;
                    if (superPaused || menu) c.Note += "; the game is not moving the camera (" + (superPaused ? "super-paused" : "a pause-time menu is open") + ")";
                    else if (dt.magnitude >= 3f)
                    {
                        // the target was moved off the ping after the jump: look again once a second (as a player would press the key again)
                        c.Note += "; its target is " + dt.magnitude.ToString("0.0") + " m from the ping (moved by input or held by the camera bounds)";
                        float last = c.Get<float>("again");
                        if (c.Elapsed - last >= 1f) { c.State["again"] = c.Elapsed; CoopUi.TestLook(); }
                    }
                    else c.Note += "; its target is on the ping, still moving";
                    return StepResult.Pending;
                case "players":
                    var others = s.Players.Where(p => p.Index != s.LocalIndex).ToList();
                    c.Note = string.Join(", ", others.Select(p => CoopText.Row(p, s.LocalIndex) + (PresenceText.HasSpot(p) ? "" : " (no spot)")).ToArray());
                    return others.Count > 0 && others.All(p => !string.IsNullOrEmpty(p.Name) && PresenceText.HasSpot(p)) ? StepResult.Pass(c.Note) : StepResult.Pending;
                case "editing": c.Note = "no editing sign seen"; return Overlay.MostEditing > 0 ? StepResult.Pass(Overlay.MostEditing + " at once") : StepResult.Pending;
                case "waiting": return Overlay.MostWaiting > 0 ? StepResult.Pass(Overlay.MostWaiting + " at once") : StepResult.Skip("no request waited long enough for a marker (fast link)");
            }
            return StepResult.Fail("usage: expect-ui [parts|look|players|editing|waiting]");
        }

        /// <summary>The nearest spot to p that the game's camera can centre on (TopDownCameraLogic clamps its focal point to _convexBounds
        /// while _boundCamera); false when the bounds are off or unreadable. S58-2.</summary>
        static bool ClampedToCameraBounds(TH20.TopDownCameraLogic cam, UnityEngine.Vector3 p, out UnityEngine.Vector3 clamped)
        {
            clamped = p;
            try
            {
                if (!(bool)Bridge.Refl.Get(cam, "_boundCamera")) return false;
                var poly = Bridge.Refl.Get(cam, "_convexBounds") as TH20.ConvexPolygon;
                if (poly == null || poly.Points == null || poly.Points.Count < 3) return false;
                var v = poly.ClampToBounds(new UnityEngine.Vector2(p.x, p.z));
                clamped = new UnityEngine.Vector3(v.x, p.y, v.y);
                return true;
            }
            catch (Exception ex) { TestBot.Out("camera bounds: " + ex.GetType().Name); return false; }
        }

        /// <summary>hold-ready &lt;s&gt; (client, test only, autotests only): the next successful load of the host's save reports "loaded"
        /// to the session s seconds late (GameBridge.TestHoldReadySeconds, one-shot), so the host's join pause lasts long enough for
        /// join-pause-toggle to act in it (S63-8).</summary>
        public static StepResult HoldReady(StepCtx c)
        {
            float v;
            if (!float.TryParse(c.Line.Arg(0), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) || v < 0 || v > 60)
                return StepResult.Fail("usage: hold-ready <0-60 s>");
            if (string.IsNullOrEmpty(Settings.AutoTest)) return StepResult.Skip("autotests only");
            Bridge.GameBridge.TestHoldReadySeconds = v;
            return StepResult.Pass("the next load reports loaded " + v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s late");
        }

        /// <summary>join-pause-toggle (host, S63-1/S63-8): waits for the session's join pause (a client joining), resumes natively the
        /// way the pause key does (GameTime.IsPausedByUser, no session action), pauses again 0.5 s later, then waits for the join to
        /// end: the game must still be paused and the session must have counted the takeover ("the host resumed the game during a
        /// join"). Stages: 0 waiting for the join pause, 1 resumed, 2 paused again.</summary>
        public static StepResult JoinPauseToggle(StepCtx c)
        {
            if (Settings.Role != Role.Host) return StepResult.Skip("host only");
            var s = Net.CoopRunner.Session;
            if (s == null) return StepResult.Fail("no co-op session");
            if (!Ops.InLevel()) { c.Note = "not in a level"; return StepResult.Pending; }
            var gt = Game.GameTime;
            int stage = c.Get<int>("pt");
            if (!c.Get<bool>("armed")) { c.State["armed"] = true; c.State["tk0"] = s.JoinPauseTakeovers; }
            int tk0 = c.Get<int>("tk0");
            switch (stage)
            {
                case 0:
                    c.Note = "waiting for a join pause (joinPaused=" + s.JoinPaused + ", loading=" + s.LoadingCount + ")";
                    if (!s.JoinPaused || !gt.IsPausedByUser) { c.State.Remove("seenT"); return StepResult.Pending; }
                    if (!c.State.ContainsKey("seenT")) { c.State["seenT"] = c.Elapsed; return StepResult.Pending; }
                    if (c.Elapsed - c.Get<float>("seenT") < 0.5f) return StepResult.Pending;   // the session polls the pause every 50 ms
                    if (s.LoadingCount == 0) return StepResult.Fail("the join ended before the host could resume (hold-ready too short?)");
                    gt.IsPausedByUser = false; c.State["pt"] = 1; c.State["ptT"] = c.Elapsed;
                    TestBot.Out("join-pause-toggle: resumed natively during the join");
                    return StepResult.Pending;
                case 1:
                    c.Note = "resumed; pausing again";
                    if (c.Elapsed - c.Get<float>("ptT") < 0.5f) return StepResult.Pending;
                    if (s.LoadingCount == 0) return StepResult.Fail("the join ended while the host's game ran (hold-ready too short?)");
                    gt.IsPausedByUser = true; c.State["pt"] = 2;
                    TestBot.Out("join-pause-toggle: paused again during the join");
                    return StepResult.Pending;
                default:
                    c.Note = "paused again; waiting for the join to end (loading=" + s.LoadingCount + ", active=" + s.ActivePlayers.Count + ")";
                    if (s.LoadingCount > 0 || s.ActivePlayers.Count == 0) return StepResult.Pending;
                    if (!c.State.ContainsKey("endT")) { c.State["endT"] = c.Elapsed; return StepResult.Pending; }
                    if (c.Elapsed - c.Get<float>("endT") < 1f) return StepResult.Pending;   // the end of the join applies its resume at once; give it a second
                    if (s.JoinPauseTakeovers <= tk0) return StepResult.Fail("the session did not see the host's native resume during the join (no \"the host resumed the game during a join\")");
                    if (!gt.IsPausedByUser) return StepResult.Fail("the host paused again during the join, but the end of the join resumed the game");
                    return StepResult.Pass("host resumed and paused again during the join; still paused after it; the session logged the takeover");
            }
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
            if (seen && inLevel && counted)
            {
                return StepResult.Pass("resynced" + (host ? " (resyncs " + r0 + " -> " + s.Resyncs + ")" : ""));
            }
            if (!seen && c.Elapsed - c.Get<float>("t") > 30)
            {
                if (host && counted) return StepResult.Pass("reload not observed on the host (clients may have been quick), resyncs " + r0 + " -> " + s.Resyncs + "; the digest check decides");
                if (!host) return StepResult.Fail("the reload never started after the resync request");
            }
            return StepResult.Pending;
        }
    }
}
