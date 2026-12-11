using System;
using System.Collections.Generic;
using TwoPointCoop.Shared;

namespace TpmCoop
{
    /// <summary>coop.cfg next to TPM.exe: the shared keys (src/Shared/CoopCfgBase.cs) plus Museum's test keys. Every key is optional;
    /// a missing file means the game starts solo (vanilla) and the co-op window (F8) hosts or joins at runtime.
    ///
    ///   role=host|client|solo   start hosting / joining at boot (solo = wait for the window)
    ///   ip=127.0.0.1            host address for role=client and the window's default
    ///   port=7787               7777 is the Hospital/Kingmaker test default; Museum keeps apart
    ///   name=A                  player name shown to the others
    ///   retries=5               client: reconnect attempts after a lost link (0 = never)
    ///   retry_seconds=2         client: first wait, doubled per attempt ...
    ///   retry_max_seconds=30    ... up to this
    ///   load_timeout=300        host: seconds a joining client may take to load the save
    ///   max_players=4           host + clients (2..4)
    ///   hotkey=F8               opens the co-op window (F1..F12)
    ///   ui=1                    0 = no IMGUI window (hotkeys and log only)
    ///   allow_other_version=0   1 = accept a peer with a different mod version
    ///
    /// Test keys (museum/AUTOTEST.md):
    ///   autotest=<scenario>     run a scripted scenario (Testing/Bot.cs); log in BepInEx\coop-autotest.log
    ///   mute=1                  all game audio off (AudioListener); default on when autotest is set
    ///   skip_patches=A,B        patch classes not to apply (names as in the log; the TPMCOOP_SKIP environment variable adds more)
    ///   only_patches=A,B        apply only these patch classes (the frame pump always), for bisecting a crash
    ///   trace_hits=1            log the first call of every patched method (finds the hook running when the process dies)
    ///
    /// The window writes name, ip and port back (Save): known lines are updated in place, comments and other keys stay.
    /// Role is never written, so a game only starts in co-op when the player put role= there by hand.</summary>
    public sealed class CoopCfg : CoopCfgBase
    {
        public const int DefaultPort = 7787;
        public string Autotest = "";
        public bool Mute;
        public bool TraceHits;
        public readonly HashSet<string> SkipPatches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> OnlyPatches;

        public CoopCfg() { Port = DefaultPort; }

        public static CoopCfg Current { get; private set; }

        /// <summary>skip_patches / only_patches / TPMCOOP_SKIP.</summary>
        public bool WantsPatch(string cls)
        {
            if (SkipPatches.Contains(cls)) return false;
            return OnlyPatches == null || OnlyPatches.Contains(cls);
        }

        static void AddList(ICollection<string> to, string v)
        {
            if (string.IsNullOrEmpty(v)) return;
            foreach (var w in v.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)) to.Add(w.Trim());
        }

        public static CoopCfg Load(string path, Action<string> log)
        {
            var c = new CoopCfg();
            Current = c;
            try { AddList(c.SkipPatches, Environment.GetEnvironmentVariable("TPMCOOP_SKIP")); } catch (Exception) { }
            Load(c, path, log);
            return c;
        }

        protected override void ReadExtra(Dictionary<string, string> kv, Action<string> log)
        {
            string v;
            if (kv.TryGetValue("digest_counts", out v)) DigestCounts.Enabled = !(v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase));
            if (kv.TryGetValue("autotest", out v)) Autotest = v;
            Mute = Autotest.Length > 0;
            if (kv.TryGetValue("mute", out v)) Mute = Flag(v);
            if (kv.TryGetValue("trace_hits", out v)) TraceHits = Flag(v);
            if (kv.TryGetValue("skip_patches", out v)) AddList(SkipPatches, v);
            if (kv.TryGetValue("only_patches", out v) && v.Trim().Length > 0) { OnlyPatches = new HashSet<string>(StringComparer.OrdinalIgnoreCase); AddList(OnlyPatches, v); }
            if (Autotest.Length > 0 || Mute || TraceHits || SkipPatches.Count > 0 || OnlyPatches != null)
                log("coop.cfg test keys: autotest=" + Autotest + " mute=" + (Mute ? 1 : 0) + " trace_hits=" + (TraceHits ? 1 : 0)
                    + " skip_patches=" + string.Join(",", new List<string>(SkipPatches).ToArray())
                    + (OnlyPatches != null ? " only_patches=" + string.Join(",", new List<string>(OnlyPatches).ToArray()) : ""));
        }
    }
}
