using System;
using System.Collections.Generic;
using System.Linq;
using TH20;

namespace TwoPointCoop.Mod.Bridge
{
    // When a compare fails on a key the digest only counts or hashes, log what lies behind it on this copy, so the two logs can be
    // diffed line by line. PC run, coop-random-long on 0.14.50: "people.staff: host=43 here=42" with people.salaries and
    // people.staffjobs, a resync, and no way to tell from the logs which staff member was counted on one side only.
    public sealed partial class GameBridge
    {
        static double _diffDetailAt = -100;

        static void LogDiffDetail(string who, IList<string> keys)
        {
            try
            {
                double now = UnityEngine.Time.realtimeSinceStartup;
                if (now - _diffDetailAt < 5) return;
                _diffDetailAt = now;
                var b = Instance; var cm = Game.Level == null ? null : Game.Level.CharacterManager;
                if (b == null || cm == null) return;
                if (keys.Any(k => k.StartsWith("people.staff", StringComparison.Ordinal) || k == "people.salaries" || k == "staff"))
                {
                    Staff held = HeldNewHire();
                    var rows = new List<string>();
                    foreach (Staff s in cm.StaffMembers)
                    {
                        if (s == null) continue;
                        string row = b.Ids.IdOf(s) + ":" + s.Definition._type + ":" + s.CurrentMode + (s.HasPendingModeChange() ? "+pending" : "")
                            + (IsLeaving(s) ? ":leaving" : "") + (ReferenceEquals(s, held) ? ":held" : "") + ":$" + s.GetSalary();
                        rows.Add(row);
                    }
                    rows.Sort(StringComparer.Ordinal);
                    Log.Write("BRIDGE diff detail (" + who + ") staff " + rows.Count + ": " + string.Join(" ", rows.ToArray()));
                }
                // Sweep 21 (PC runs 260/263): slow.objectives counts only Active objectives; list every level objective and staff
                // challenge with its key and state, so the one a copy has alone (or started alone) shows in the two logs
                var lsm = Game.Level.LevelScriptManager;
                if (lsm != null && keys.Any(k => k == Core.Coop.SlowKeys.Prefix + "objectives"))
                {
                    var rows = new List<string>();
                    foreach (LevelObjective o in lsm.ActiveObjectives.Concat(lsm.StaffChallenges.Cast<LevelObjective>()))
                    {
                        if (o == null) continue;
                        rows.Add((b.ObjKey(o) ?? ("?" + o.GetType().Name)) + ":" + o.State + (o.State == Objective.ObjectiveState.Finished ? "/" + o.CompletionResult : ""));
                    }
                    rows.Sort(StringComparer.Ordinal);
                    Log.Write("BRIDGE diff detail (" + who + ") objectives " + rows.Count + ": " + string.Join(" ", rows.ToArray()));
                }
                // Sweep 29: slow.treated hashes "NetId:outcome" of treated stream patients (a client lists only those the host shows as treated)
                if (keys.Any(k => k == Core.Coop.SlowKeys.Prefix + "treated"))
                    Log.Write("BRIDGE diff detail (" + who + ") treated " + b.TreatedDigestRows());
                // Sweep 37 (S37-S1): the applicant keys per pool, so the applicant one copy has alone shows in the two logs
                if (keys.Any(k => k == Core.Coop.SlowKeys.Prefix + "applicants"))
                    Log.Write("BRIDGE diff detail (" + who + ") applicants " + ApplicantDigest());
                // Sweep 56 (S56-1): slow.policy's lines (policy settings, work-life sliders), so the setting that differs shows in the two logs
                if (keys.Any(k => k == Core.Coop.SlowKeys.Prefix + "policy"))
                {
                    var rows = new List<string>(b._sdPol);
                    rows.Sort(StringComparer.Ordinal);
                    Log.Write("BRIDGE diff detail (" + who + ") policy " + string.Join(" ", rows.ToArray()));
                }
            }
            catch (Exception ex) { Log.Error("LogDiffDetail", ex); }
        }
    }
}
