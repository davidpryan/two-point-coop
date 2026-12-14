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
            }
            catch (Exception ex) { Log.Error("LogDiffDetail", ex); }
        }
    }
}
