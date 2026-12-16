using System;
using System.Collections.Generic;
using System.Globalization;
using TPS.Game;

namespace TpmCoop
{
    /// <summary>The sandbox's rules (SandboxManager.Settings) live in the sandbox slot's settings file, not in the level save, so a
    /// joiner kept its OWN sandbox rules. Run Y: every staff member's salary on the client was exactly double the host's
    /// (StaffUtils.CalculateSalary reads SandboxManager when IsSandboxGame: SalaryMultiplier). The host sends its settings with
    /// the snapshot (format 3); the client sets them before and after the load.</summary>
    internal static class SandboxSync
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        internal static string HostCapture()
        {
            try
            {
                var m = SandboxManager.Instance;
                var s = m != null ? m.Settings : null;
                if (s == null) return "";
                var d = new List<string>
                {
                    "sal=" + s.SalaryMultiplier.ToString("R", Inv),
                    "don=" + s.DonationsMultiplier.ToString("R", Inv),
                    "gmin=" + s.MonthlyGrantMin.ToString(Inv),
                    "gmax=" + s.MonthlyGrantMax.ToString(Inv),
                    "obj=" + ((int)s.ObjectiveProgression).ToString(Inv),
                    "thief=" + ((int)s.ThiefThreat).ToString(Inv),
                    "plots=" + ((int)s.Plots).ToString(Inv),
                    "oidx=" + s.ObjectiveIndex.ToString(Inv),
                    "nocur=" + (s.DisableCuratorClassObjectives ? "1" : "0"),
                };
                return string.Join(";", d.ToArray());
            }
            catch (Exception ex) { CoopPlugin.Say("[coop] sandbox settings: could not read them: " + ex.Message); return ""; }
        }

        /// <summary>Sets the host's sandbox rules on this copy; true when anything was set.</summary>
        internal static bool ClientApply(string packed, string when)
        {
            if (string.IsNullOrEmpty(packed)) return false;
            try
            {
                var m = SandboxManager.Instance;
                var s = m != null ? m.Settings : null;
                if (s == null) { CoopPlugin.Say("[coop] sandbox settings (" + when + "): no SandboxManager here yet"); return false; }
                var kv = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var part in packed.Split(';')) { int i = part.IndexOf('='); if (i > 0) kv[part.Substring(0, i)] = part.Substring(i + 1); }
                float before = s.SalaryMultiplier;
                string v; float f; int n;
                if (kv.TryGetValue("sal", out v) && float.TryParse(v, NumberStyles.Float, Inv, out f)) s.SalaryMultiplier = f;
                if (kv.TryGetValue("don", out v) && float.TryParse(v, NumberStyles.Float, Inv, out f)) s.DonationsMultiplier = f;
                if (kv.TryGetValue("gmin", out v) && int.TryParse(v, NumberStyles.Integer, Inv, out n)) s.MonthlyGrantMin = n;
                if (kv.TryGetValue("gmax", out v) && int.TryParse(v, NumberStyles.Integer, Inv, out n)) s.MonthlyGrantMax = n;
                if (kv.TryGetValue("obj", out v) && int.TryParse(v, NumberStyles.Integer, Inv, out n)) s.ObjectiveProgression = (SandboxSettings.EObjectiveProgression)n;
                if (kv.TryGetValue("thief", out v) && int.TryParse(v, NumberStyles.Integer, Inv, out n)) s.ThiefThreat = (SandboxSettings.EThiefThreat)n;
                if (kv.TryGetValue("plots", out v) && int.TryParse(v, NumberStyles.Integer, Inv, out n)) s.Plots = (SandboxSettings.EPlots)n;
                if (kv.TryGetValue("oidx", out v) && int.TryParse(v, NumberStyles.Integer, Inv, out n)) s.ObjectiveIndex = n;
                if (kv.TryGetValue("nocur", out v)) s.DisableCuratorClassObjectives = v == "1";
                CoopPlugin.Say("[coop] sandbox settings (" + when + "): the host's set here (" + packed + "; salary multiplier was " + before.ToString("0.###", Inv) + ")");
                return true;
            }
            catch (Exception ex) { CoopPlugin.Error("sandbox settings", ex); return false; }
        }
    }
}
