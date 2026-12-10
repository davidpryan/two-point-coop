using System;
using TPS.Game;

namespace TpmCoop
{
    /// <summary>Host-side money check before it builds something on a client's behalf. The client's own copy checked its
    /// mirrored balance in its UI already, but that can be a host-state tick old, and two players can spend the same money
    /// at once. Uses FinanceManager.CanAfford(int) [IL]; falls back to Balance &gt;= cost. Costs above int range are compared
    /// against the balance directly. Only the host decides; on a client (replay) the check is never made.</summary>
    public static class Funds
    {
        public static bool Check(long cost, string what, out string refuse)
        {
            refuse = null;
            if (cost <= 0 || !Runner.IsHost) return true;
            try
            {
                var fm = FinanceManager.Instance;
                if (fm == null) return true;
                bool ok = cost <= int.MaxValue ? fm.CanAfford((int)cost) : fm.Balance >= cost;
                if (ok) return true;
                refuse = "not enough money for " + what + " (" + cost + " needed, " + fm.Balance + " in the bank)";
                return false;
            }
            catch (Exception ex) { CoopPlugin.Error("funds check", ex); return true; }
        }
    }
}
