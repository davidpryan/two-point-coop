using System;
using System.Globalization;
using System.Linq;
using TH20;
using UnityEngine;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>The step vocabulary. See docs/AUTOTEST.md for the table with confidence per step.</summary>
    public static class Steps
    {
        public static float DefaultTimeout(string verb)
        {
            switch (verb)
            {
                case "new-sandbox": case "load-level": return 240f;
                case "wait-until": return 180f;
                case "wait-days": return 900f;
                case "hire": return 120f;
                case "wait-session": return 600f;
                case "barrier": return 300f;
                case "expect": return 120f;      // waits through a join/resync load
                case "expect-same-digest": return 30f;
                case "wait-seconds": return 100000f;
                default: return 30f;
            }
        }

        /// <summary>A failure here makes every later step pointless, so the rest of the scenario is skipped.</summary>
        public static bool IsCritical(string verb) { return verb == "new-sandbox" || verb == "load-level" || verb == "wait-until"; }

        /// <summary>Steps that change the game get a frame to settle before the next one runs.</summary>
        public static bool YieldAfter(string verb) { return verb != "log" && verb != "expect" && verb != "digest"; }

        public static StepResult Run(StepCtx c)
        {
            StepLine s = c.Line;
            switch (s.Verb)
            {
                case "log": TestBot.Out("LOG " + string.Join(" ", s.Args.ToArray()).Replace("%role", Settings.Role.ToString())); return StepResult.Pass();
                case "wait-seconds":
                {
                    double secs = ParseNum(s.Arg(0), 1);
                    return c.Elapsed >= secs ? StepResult.Pass() : StepResult.Pending;
                }
                case "wait-days": return WaitDays(c);
                case "wait-until": return WaitUntil(c);
                case "new-sandbox": return Ops.NewSandbox(c);
                case "load-level": return Ops.LoadLevel(c);
                case "set-money": return SetMoney(s);
                case "build-room": return NeedLevel(s, Ops.BuildRoom);
                case "place-item": return NeedLevel(s, Ops.PlaceItem);
                case "hire": return Ops.Hire(c);
                case "sell-item": return NeedLevel(s, Ops.SellItem);
                case "fire-staff": return NeedLevel(s, Ops.FireStaff);
                case "speed": return Speed(s);
                case "pause": return Pause(s);
                case "quicksave": return QuickSave(s);
                case "expect": return Expect(c);
                case "digest": TestBot.Out(Digest.Line()); return StepResult.Pass();
                case "dump-defs": Ops.DumpDefs(); return StepResult.Pass();
                case "quit": return StepResult.Pass("quitting the game");
                // Steps that need the co-op session (owned by src/Core/Coop). Skipped until it exists.
                case "wait-session": return WaitSession(c);
                case "expect-peer": return ExpectPeer(c);
                case "expect-same-digest": return ExpectSameDigest(c);
                case "barrier": return Sync.Barrier(c);
                case "open-hospital": return NeedLevel(s, Ops.OpenHospital);
                default: return StepResult.Fail("unknown step '" + s.Verb + "'");
            }
        }

        delegate StepResult LevelStep(StepLine s);
        static StepResult NeedLevel(StepLine s, LevelStep f)
        {
            return Ops.InLevel() ? f(s) : StepResult.Fail("not in a level (use new-sandbox / load-level and wait-until in-level first)");
        }

        static double ParseNum(string t, double dflt)
        {
            double d; return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : dflt;
        }

        /// <summary>Measures real in-game time: whole days (TotalGameDaysPassed) plus the clock inside the day (Hour/Minutes), so a step
        /// started mid-day still waits N full days (GameAlgorithmsConfig.SecondsPerDay = 4 game seconds, so a day is short at low speeds too).</summary>
        static StepResult WaitDays(StepCtx c)
        {
            if (!Ops.InLevel()) return StepResult.Fail("not in a level");
            double now = Digest.GameHours(Game.Level);
            if (c.First) c.State["start"] = now;
            double start = c.Get<double>("start");
            double want = ParseNum(c.Line.Arg(0), 1);
            if (now - start >= want * 24.0) return StepResult.Pass("game hours " + start.ToString("0.#", CultureInfo.InvariantCulture) + " -> " + now.ToString("0.#", CultureInfo.InvariantCulture) + " (day " + Game.Level.TimelineManager.TotalGameDaysPassed + ", " + c.Elapsed.ToString("0.0", CultureInfo.InvariantCulture) + " real s)");
            return StepResult.Pending;
        }

        static StepResult WaitUntil(StepCtx c)
        {
            string cond = c.Line.Arg(0).ToLowerInvariant();
            switch (cond)
            {
                case "in-level": return Ops.InLevel() ? StepResult.Pass() : StepResult.Pending;
                case "main-menu": return Ops.AtMainMenu() ? StepResult.Pass() : StepResult.Pending;
                case "sandbox-ready": return Ops.SandboxMapReady() ? StepResult.Pass() : StepResult.Pending;
                case "session": return WaitSession(c);
            }
            // "<digest key> <op> <value>"
            double have;
            if (!Digest.TryGet(cond, out have))
            {
                if (!Ops.InLevel()) return StepResult.Pending;
                return StepResult.Fail("unknown condition '" + cond + "'");
            }
            double want = ParseNum(c.Line.Arg(2), 0);
            return Digest.Compare(have, c.Line.Arg(1, ">="), want) ? StepResult.Pass(cond + "=" + have) : StepResult.Pending;
        }

        static StepResult SetMoney(StepLine s)
        {
            if (!Ops.InLevel()) return StepResult.Fail("not in a level");
            if (SandboxSaveManager.CurrentSettings == null) return StepResult.Skip("set-money is sandbox only (no sandbox settings are active)");
            int v;
            if (!int.TryParse(s.Arg(0), out v)) return StepResult.Fail("usage: set-money <int>");
            int before = Game.Level.FinanceManager.Balance;
            Game.Level.FinanceManager.Balance = v;     // [IL] public setter, fires OnBalanceUpdated
            return StepResult.Pass(before + " -> " + Game.Level.FinanceManager.Balance);
        }

        static StepResult Speed(StepLine s)
        {
            if (!Ops.InLevel()) return StepResult.Fail("not in a level");
            int idx;
            if (!int.TryParse(s.Arg(0), out idx)) return StepResult.Fail("usage: speed <index>");
            GameTime gt = Game.GameTime;
            gt.IsPausedByUser = false;
            gt.TimeScaleIndex = idx;
            return StepResult.Pass("TimeScaleIndex=" + gt.TimeScaleIndex + " (requested " + idx + ", clamped by the game) timeScale=" + Time.timeScale);
        }

        static StepResult Pause(StepLine s)
        {
            if (!Ops.InLevel()) return StepResult.Fail("not in a level");
            string v = s.Arg(0).ToLowerInvariant();
            if (v != "on" && v != "off") return StepResult.Fail("usage: pause on|off");
            Game.GameTime.IsPausedByUser = v == "on";
            return StepResult.Pass("IsPausedByUser=" + Game.GameTime.IsPausedByUser);
        }

        static StepResult QuickSave(StepLine s)
        {
            if (!Ops.InLevel()) return StepResult.Fail("not in a level");
            if (Game.App.GameMode != null && !Game.App.GameMode.AllowGameToBeSaved()) return StepResult.Skip("game mode does not allow saving right now");
            Game.App.QuickSaveInstantly();       // [IL] synchronous, writes to the copy's own save folder
            return StepResult.Pass("QuickSaveInstantly returned");
        }

        static StepResult Expect(StepCtx c)
        {
            StepLine s = c.Line;
            if (Settings.Role != Role.Solo)
            {
                // a co-op copy that is joining or being resynced (loading the host's save) is not in a level for a moment: wait for it
                string fatal = Net.CoopRunner.FatalError;
                if (fatal != null) return StepResult.Fail("co-op session stopped: " + fatal);
                var cs = Net.CoopRunner.Session;
                bool ready = Ops.InLevel() && cs != null && cs.State == TwoPointCoop.Core.Coop.ClientState.Active;
                if (!ready) { c.Note = "waiting for a level in step (" + (cs == null ? "no session" : cs.State.ToString()) + "); " + Net.CoopRunner.Phase; return StepResult.Pending; }
            }
            if (!Ops.InLevel()) return StepResult.Fail("not in a level");
            string key = s.Arg(0); string op = s.Arg(1, "=");
            double want = ParseNum(s.Arg(2), double.NaN), have;
            if (double.IsNaN(want)) return StepResult.Fail("usage: expect <key> <op> <number>  (keys: " + string.Join(", ", Digest.Keys) + ")");
            if (!Digest.TryGet(key, out have)) return StepResult.Fail("unknown digest key '" + key + "'");
            bool ok;
            try { ok = Digest.Compare(have, op, want); } catch (ArgumentException ex) { return StepResult.Fail(ex.Message); }
            string m = key + "=" + have.ToString("0.##", CultureInfo.InvariantCulture) + " " + op + " " + want.ToString("0.##", CultureInfo.InvariantCulture);
            return ok ? StepResult.Pass(m) : StepResult.Fail(m);
        }

        // ---- co-op steps (src/Mod/Net/CoopRunner owns the session)

        /// <summary>Host: passes once at least one client is Active (loaded the save and in step). Client: passes once it is
        /// Active and in the host's level. Fails at once when the runner stopped for good (port in use, refused, gave up);
        /// a timeout names the phase that stalled (CoopRunner.Phase).</summary>
        static StepResult WaitSession(StepCtx c)
        {
            if (Settings.Role == Role.Solo) return StepResult.Skip("role=solo");
            string fatal = Net.CoopRunner.FatalError;
            if (fatal != null) return StepResult.Fail("co-op session stopped: " + fatal);
            c.Note = Net.CoopRunner.Phase;
            var s = Net.CoopRunner.Session;
            if (s == null) return StepResult.Pending;
            if (Settings.Role == Role.Host)
                return s.ActivePlayers.Count >= 1 ? StepResult.Pass(s.ActivePlayers.Count + " client(s) active: players " + string.Join(",", s.ActivePlayers.Select(i => i.ToString()).ToArray())) : StepResult.Pending;
            return s.State == TwoPointCoop.Core.Coop.ClientState.Active && Ops.InLevel() ? StepResult.Pass("joined as player " + s.LocalIndex + ", in level " + Game.Level.UniqueID) : StepResult.Pending;
        }

        /// <summary>expect-peer N: at least N players in the game, host included (host: itself + Active clients; client: the
        /// host's player list).</summary>
        static StepResult ExpectPeer(StepCtx c)
        {
            var s = Net.CoopRunner.Session;
            if (s == null) return StepResult.Fail("no co-op session");
            int want = (int)ParseNum(c.Line.Arg(0), 2);
            int have = Settings.Role == Role.Host ? s.ActivePlayers.Count + 1 : s.Players.Count;
            c.Note = have + " player(s); " + Net.CoopRunner.Phase;
            return have >= want ? StepResult.Pass(have + " players") : StepResult.Pending;
        }

        static StepResult ExpectSameDigest(StepCtx c) { return Sync.SameDigest(c); }
    }
}
