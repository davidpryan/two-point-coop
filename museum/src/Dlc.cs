using System;
using System.Collections.Generic;
using System.Globalization;
using TPS.Core;

namespace TpmCoop
{
    /// <summary>Which content packs this copy owns, from the game's own platform layer (Platform.Instance.IsDLCInstalled). Only the packs
    /// with game content count (DLCName.DLC1, DLC2...): language, region, pre-order and special edition entries do not have to match.</summary>
    public static class Dlc
    {
        static List<string> _known;
        static double _nextRead;
        static bool _said;

        /// <summary>"pack 1", "pack 3"...; null when the game cannot tell.</summary>
        public static IList<string> Installed()
        {
            if (_known != null && Runner.Now < _nextRead) return new List<string>(_known);
            List<string> now = null;
            try { now = Read(); }
            catch (Exception ex) { if (!_said) { _said = true; CoopPlugin.Say("[coop] dlc: cannot read the installed DLC (" + ex.Message + "); it is not compared when joining"); } }
            _known = now; _nextRead = Runner.Now + 5;
            return now == null ? null : new List<string>(now);
        }

        static List<string> Read()
        {
            var p = Platform.Instance;
            if (p == null || !p.IsDLCInitialized) return null;
            var res = new List<string>();
            foreach (DLCName n in Enum.GetValues(typeof(DLCName)))
            {
                string name = n.ToString();
                int num;
                if (!name.StartsWith("DLC", StringComparison.Ordinal) || !int.TryParse(name.Substring(3), NumberStyles.None, CultureInfo.InvariantCulture, out num)) continue;
                if (p.IsDLCInstalled(n)) res.Add("pack " + num.ToString(CultureInfo.InvariantCulture));
            }
            return res;
        }
    }
}
