using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    /// <summary>Client: when each phase of a join started (seconds since the process started), logged as one line when the
    /// client becomes Active, so PC runs show where a join's time goes (docs/TEST-SPEED.md Round 2). Marks: connect (the
    /// session began connecting), info (the host's join info and save are here; the join flow starts), mode (the main menu's
    /// game mode button was pressed), map (the mode's map is up), load (App.LoadLevel with the host's save), loaded (the
    /// level is up and the save restored), active (the host confirmed this player). A mark is kept from its first time.</summary>
    internal static class JoinTimeline
    {
        static readonly List<KeyValuePair<string, float>> _marks = new List<KeyValuePair<string, float>>();

        /// <summary>A new connection attempt: the marks start over.</summary>
        public static void Start() { _marks.Clear(); Mark("connect"); }

        public static void Mark(string name)
        {
            foreach (var m in _marks) if (m.Key == name) return;
            _marks.Add(new KeyValuePair<string, float>(name, Time.realtimeSinceStartup));
        }

        /// <summary>"connect>info 10.2 s, info>map 1.8 s, ..., total 14.4 s" (the time from each mark to the next, in order).</summary>
        public static string Line()
        {
            if (_marks.Count < 2) return "";
            var b = new StringBuilder();
            for (int i = 1; i < _marks.Count; i++)
            {
                if (b.Length > 0) b.Append(", ");
                b.Append(_marks[i - 1].Key).Append('>').Append(_marks[i].Key).Append(' ')
                 .Append((_marks[i].Value - _marks[i - 1].Value).ToString("0.00", CultureInfo.InvariantCulture)).Append(" s");
            }
            b.Append(", total ").Append((_marks[_marks.Count - 1].Value - _marks[0].Value).ToString("0.00", CultureInfo.InvariantCulture)).Append(" s");
            return b.ToString();
        }

        /// <summary>Marks "active" and logs the line once; the marks are then cleared (a resync's load is not a join).</summary>
        public static void Active()
        {
            if (_marks.Count == 0) return;
            Mark("active");
            Log.Write("[coop] join timeline: " + Line());
            _marks.Clear();
        }
    }
}
