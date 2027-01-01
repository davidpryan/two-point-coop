namespace TwoPointCoop.Core.Coop
{
    /// <summary>S44-1: the policy menu (PolicyTabOverviewPanel.Setup) re-wires its sliders and toggles every time it opens or is reset.
    /// A fresh slider starts at 0, so setting its minValue clamps it to the minimum and fires the write handler (QueueWarningLength 1),
    /// then the real value is written back. Those writes are the panel populating itself, not the player: the setter hooks forward a
    /// write only outside a populate scope and only when it changes the value. Game side: Intercepts.cs PolicyGate / Bridge_PolicyPanelSetup.</summary>
    public static class PolicyWrites
    {
        static int depth;

        public static void BeginPopulate() { depth++; }
        public static void EndPopulate() { if (depth > 0) depth--; }
        public static bool Populating { get { return depth > 0; } }
        public static void Reset() { depth = 0; }

        /// <summary>True when a policy write should become a request (client) or a broadcast (host).</summary>
        public static bool ShouldForward(bool changed) { return changed && depth == 0; }
    }
}
