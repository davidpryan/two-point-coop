using System;
using System.Collections.Generic;
using TwoPointCoop.Shared;

namespace TpcCoop
{
    /// <summary>Campus's coop.cfg: the shared keys (src/Shared/CoopCfgBase.cs; port defaults to 7797 here) plus
    ///   probe=0                 1 = log which game methods fire (recon, BepInEx\campus-probe.txt; test copies only)</summary>
    public sealed class CoopCfg : CoopCfgBase
    {
        public const int DefaultPort = 7797;
        /// <summary>probe=1: log-only recon hooks (src/Game/Probe.cs). Test copies only.</summary>
        public bool Probe;

        public CoopCfg() { Port = DefaultPort; }

        public static CoopCfg Current { get; private set; }

        public static CoopCfg Load(string path, Action<string> log)
        {
            Current = Load(new CoopCfg(), path, log);
            return Current;
        }

        protected override void ReadExtra(Dictionary<string, string> kv, Action<string> log)
        {
            string v;
            if (kv.TryGetValue("probe", out v)) Probe = Flag(v);
        }

        protected override string LogExtra() { return Probe ? " probe=1" : ""; }
    }
}
