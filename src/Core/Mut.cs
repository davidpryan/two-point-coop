namespace TwoPointCoop.Core
{
    /// <summary>
    /// Stand-in for the Kingmaker mod's mutation-testing switchboard ("twins": deliberate bugs a test must catch).
    /// Not ported: every twin is off, so production behaviour is the real one.
    /// </summary>
    internal static class Mut
    {
        public static bool On(string twin) { return false; }
    }
}
