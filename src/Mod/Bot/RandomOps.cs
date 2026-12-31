using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>random-actions [n=40] [seed=1] [step-timeout=20] [pool=a,b]: a random two-player session. Each copy runs n player
    /// actions picked at random (seeded by seed plus this copy's role and name, so host and client differ but a run can be repeated)
    /// from a pool of the bot's own steps, one after the other, while the other copy does the same. Every sub-step carries
    /// expect=either: a refusal or "nothing to act on" is expected; what counts is that the copies still agree afterwards, so put a
    /// barrier and expect-same-digest after each block (coop-random). The step passes with a tally and fails when a sub-step
    /// threw (an exception in the bot or the game), when none passed (refusals count as passes), or when more than half of the n
    /// picks failed or timed out (outcome "timeout"). Each pick is logged as "RANDOM i/n: line -> outcome: message".</summary>
    internal static class RandomOps
    {
        // weight, line. Host-only steps skip on a client (and the reverse), which is fine.
        static readonly KeyValuePair<int, string>[] Pool =
        {
            P(3, "build-room Toilets auto 4 4"), P(2, "build-room StaffRoom auto 6 6"), P(1, "build-room GPOffice auto 5 5"),
            P(2, "delete-room Toilets"), P(1, "delete-room StaffRoom"),
            P(4, "place-item Bench auto 0"), P(2, "place-item Bench auto in=Toilets"), P(1, "place-item Bench auto in=GPOffice"),
            P(3, "move-item Bench"), P(2, "sell-item Bench"),
            P(1, "fill-applicants Janitor 2"), P(2, "hire Janitor"), P(1, "hire Assistant"),
            P(2, "fire-staff Janitor"), P(2, "set-salary Janitor +50"), P(1, "rename staff Janitor Rnd_Jan"),
            P(1, "set-price first +10"), P(1, "set-price first -10"),
            P(2, "room-open Toilets close"), P(2, "room-open Toilets open"), P(2, "room-setting GPOffice high"),
            P(2, "room-who StaffRoom 0 0"), P(1, "cosmetic GPOffice floor"),
            P(1, "speed 1"), P(1, "speed 3"), P(1, "pause on"), P(2, "pause off"),
            P(1, "staff-jobs Janitor"), P(1, "work-life Janitor 0 0.5"), P(1, "staff-break Janitor"), P(1, "staff-outfit Janitor"),
            P(2, "send-home"), P(1, "patient-order treat"), P(1, "item-maint any repair"),
            P(1, "spawn-pest 1"), P(2, "shoot-pest"),
            P(1, "edit-room GPOffice start"), P(2, "edit-room GPOffice cancel"),
            P(1, "train-staff"), P(1, "promote"), P(1, "loan take"), P(1, "loan repay"), P(1, "research select"), P(1, "research shelve"),
            P(1, "policy DiagnosisCertainty 0.6"), P(1, "policy QueueWarningLength 7"), P(1, "policy StaffLeaveRooms"),
            P(1, "marketing start"), P(1, "marketing cancel"), P(1, "vaccinate"), P(1, "item-maint any upgrade"), P(1, "item-maint any cancelUpgrade"),
            P(1, "item-maint any cancelRepair"), P(1, "patient-order queue"), P(1, "patient-order treatdec choice=1"), P(1, "patient-order diag choice=2"),
            P(1, "reject-applicant Janitor"), P(1, "accept-objective"), P(1, "kudosh-unlock"), P(1, "buy-plot next"), P(1, "sell-plot empty"),
            P(1, "room-setting Pharmacy high"), P(1, "spawn-pest 2"),
        };
        static KeyValuePair<int, string> P(int w, string l) { return new KeyValuePair<int, string>(w, l); }

        public static StepResult Run(StepCtx c)
        {
            StepLine s = c.Line;
            if (!Ops.InLevel())
            {
                // a client being resynced is out of its level for a few seconds: wait for the reload instead of giving up mid-block
                // (PC run, coop-random-long -Net bad-link: "not in a level" 12 actions into a block)
                if (c.First) return StepResult.Fail("not in a level");
                if (!c.State.ContainsKey("outAt")) c.State["outAt"] = c.Elapsed;
                if (c.Elapsed - c.Get<float>("outAt") > 120f) return StepResult.Fail("not in a level for 120 s (a reload that never finished?)");
                c.Note = "waiting for a reload to finish; " + Net.CoopRunner.Phase;
                return StepResult.Pending;
            }
            c.State.Remove("outAt");
            if (c.First)
            {
                int n = Math.Max(1, (int)s.OptNum("n", 40)), seed = (int)s.OptNum("seed", 1);
                int salt = Settings.Role.ToString().GetHashCode() ^ (Settings.PlayerName ?? "").GetHashCode();
                var rng = new System.Random(seed * 7919 + (salt & 0xffff));
                var only = s.Opt("pool", "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();
                var pool = Pool.Where(p => only.Count == 0 || only.Any(o => p.Value.StartsWith(o, StringComparison.OrdinalIgnoreCase))).ToList();
                if (pool.Count == 0) return StepResult.Fail("pool= matched no action (pool lines start with a step verb, e.g. pool=build-room,move-item)");
                int total = pool.Sum(p => p.Key);
                var picks = new List<string>();
                for (int i = 0; i < n; i++)
                {
                    int r = rng.Next(total), acc = 0;
                    foreach (var p in pool) { acc += p.Key; if (r < acc) { picks.Add(p.Value); break; } }
                }
                c.State["picks"] = picks; c.State["i"] = 0; c.State["tally"] = new Dictionary<string, int>();
                TestBot.Out("RANDOM seed " + seed + " salt " + (salt & 0xffff) + " (" + Settings.Role + " " + Settings.PlayerName + "): " + n + " actions from " + pool.Count);
            }
            var list = c.Get<List<string>>("picks"); var tally = c.Get<Dictionary<string, int>>("tally");
            int idx = c.Get<int>("i");
            float stepTimeout = (float)s.OptNum("step-timeout", 20);
            // run sub-steps until one is pending (one frame each), so a long block does not hold a frame for long
            for (int guard = 0; guard < 4 && idx < list.Count; guard++)
            {
                var sub = c.Get<StepCtx>("sub");
                if (sub == null)
                {
                    List<string> errs;
                    var parsed = Scenario.Parse(list[idx] + " expect=either critical=0 wait=1", out errs);
                    if (parsed.Count == 0) { Count(tally, "bad"); idx++; c.State["i"] = idx; continue; }
                    sub = new StepCtx { Line = parsed[0], First = true };
                    c.State["sub"] = sub; c.State["subStart"] = Time.realtimeSinceStartup;
                }
                sub.Elapsed = Time.realtimeSinceStartup - c.Get<float>("subStart");
                StepResult r;
                try { r = Steps.Run(sub); }
                catch (Exception ex) { r = StepResult.Fail("threw " + ex.GetType().Name + ": " + ex.Message); }
                sub.First = false;
                bool timedOut = false;
                if (r.Outcome == Outcome.Pending && sub.Elapsed > stepTimeout) { timedOut = true; r = StepResult.Skip("timed out after " + stepTimeout.ToString("0") + " s" + (string.IsNullOrEmpty(sub.Note) ? "" : " at " + sub.Note)); }
                if (r.Outcome == Outcome.Pending) { c.Note = "random " + (idx + 1) + "/" + list.Count + ": " + list[idx]; return StepResult.Pending; }
                string kind = r.Outcome == Outcome.Fail && (r.Message ?? "").IndexOf("threw", StringComparison.Ordinal) >= 0 ? "threw" : timedOut ? "timeout" : r.Outcome.ToString().ToLowerInvariant();
                // a host refusal is a pass under expect=either, but say so: a pass that hides a refusal hid real bugs (the host refusing
                // every client promote went unnoticed). Counted as "refused" so the summary separates them.
                if (r.Outcome == Outcome.Pass && (r.Message ?? "").IndexOf("refused by the host", StringComparison.Ordinal) >= 0) kind = "refused";
                Count(tally, kind);
                TestBot.Out("RANDOM " + (idx + 1) + "/" + list.Count + ": " + list[idx] + " -> " + kind + ": " + r.Message);
                c.State["sub"] = null; idx++; c.State["i"] = idx;
            }
            if (idx < list.Count) return StepResult.Pending;
            string sum = string.Join(", ", tally.OrderBy(kv => kv.Key).Select(kv => kv.Key + " " + kv.Value).ToArray());
            if (tally.ContainsKey("threw")) return StepResult.Fail(list.Count + " random actions, some threw: " + sum);
            // A block where nothing went through, or where most picks failed or hung, proved nothing about the copies agreeing
            // (Sweep 21 S21-T3). Refusals and role skips are expected and count for neither side.
            int ok = Tally(tally, "pass") + Tally(tally, "refused"), bad = Tally(tally, "fail") + Tally(tally, "timeout") + Tally(tally, "bad");
            if (ok == 0) return StepResult.Fail(list.Count + " random actions, none passed: " + sum);
            if (bad * 2 > list.Count) return StepResult.Fail(list.Count + " random actions, more than half failed or timed out: " + sum);
            return StepResult.Pass(list.Count + " random actions: " + sum);
        }

        static void Count(Dictionary<string, int> t, string k) { int v; t.TryGetValue(k, out v); t[k] = v + 1; }
        static int Tally(Dictionary<string, int> t, string k) { int v; t.TryGetValue(k, out v); return v; }
    }
}
