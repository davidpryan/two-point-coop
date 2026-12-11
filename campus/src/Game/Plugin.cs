extern alias unitycore;
using System;
using System.IO;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using TwoPointCoop.Shared;
using unitycore::UnityEngine;

namespace TpcCoop.Game
{
    /// <summary>Two Point Campus co-op plugin (BepInEx 6 IL2CPP). Campus is Unity 2020 + IL2CPP + Denuvo like Museum's
    /// IL2CPP setup, so the plugin follows museum/src, but everything game-facing goes through <see cref="Names"/> by
    /// reflection and the co-op logic lives in the game-free src/Shared (tested in the cloud by campus/tools/test.sh).
    ///
    /// First PC run: writes BepInEx\campus-recon.txt (which names resolved, and the members of every candidate type) and
    /// logs which patches applied. Host, join and leave from the co-op window (F8, or the Co-op button at the main menu) or
    /// coop.cfg role=; pause and speed are shared once a level runs.</summary>
    [BepInPlugin("tpc.coop", "Two Point Campus co-op", Version)]
    public class CampusPlugin : BasePlugin
    {
        public const string Version = "0.1.0";
        internal static ManualLogSource L;
        public static CampusBridge Bridge { get; private set; }
        public static ReflectGame GameImpl { get; private set; }
        public static CampusRunner RunnerImpl { get; private set; }
        /// <summary>Asked by the save patches (plan step 3: by name, once the save methods are confirmed).</summary>
        public static SaveGuard Saves { get; private set; }

        public override void Load()
        {
            L = Log;
            CampusLog.Sink = s => L.LogMessage(s);
            CampusLog.Say("[coop] TpcCoop " + Version + " loading");
            string root = Paths.GameRootPath;
            try { File.WriteAllText(Path.Combine(Paths.BepInExRootPath, "campus-recon.txt"), Names.Report()); CampusLog.Say("[coop] wrote campus-recon.txt"); }
            catch (Exception ex) { CampusLog.Error("recon", ex); }
            var cfg = CoopCfg.Load(Path.Combine(root, "coop.cfg"), CampusLog.Say);
            GameImpl = new ReflectGame(ReadGameVersion(root));
            Bridge = new CampusBridge(GameImpl);
            try { Bridge.Ids.Counter = ReflectIds.TryCreate(); } catch (Exception ex) { CampusLog.Error("ids", ex); }
            Bridge.Seeded.Random = new UnityRandom();
            if (Bridge.Ids.Counter == null) CampusLog.Say("[coop] ids: no level id counter found by name; created objects may get different ids per copy");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            RunnerImpl = new CampusRunner(cfg, CoopCfg.Ctl, Bridge, new GameRunnerPort(), Version, null, () => clock.Elapsed.TotalSeconds);
            Saves = new SaveGuard(GameImpl.Join, () => RunnerImpl.IsClient);
            // Steam friends co-op through the game's own steam_api64 (polled, no callbacks); without Steam it only reports why.
            var steam = new TwoPointCoop.Core.Net.SteamCoopLink(() => new TwoPointCoop.Core.Net.NativeFlatSteam(), "TwoPointCampusCoop", Version, CampusLog.Say,
                () => clock.Elapsed.TotalSeconds);
            RunnerImpl.Steam = steam;
            if (cfg.Ui)
            {
                var model = new CoopWindowModel(cfg, CoopCfg.Ctl, () => Bridge.InLevel, () => RunnerImpl.Phase,
                    () => RunnerImpl.Session, () => clock.Elapsed.TotalSeconds);
                model.Steam = steam;
                model.SteamHost = () => RunnerImpl.SteamTransport;
                steam.InviteSeen = f => model.Toast(f.Name + " invited you to co-op: open the co-op window (" + model.KeyName + ") to join", TwoPointCoop.Core.Coop.ToastKind.Good);
                CoopWindow.Model = model;
            }
            cfg.ApplyStartupRole(CampusLog.Say);
            var harmony = new Harmony("tpc.coop");
            Patches.Apply(harmony);
            if (cfg.Probe) Probe.Install(harmony, Path.Combine(Paths.BepInExRootPath, "campus-probe.txt"));
            try { AddComponent<CampusPump>(); CampusLog.Say("[coop] pump component added"); }
            catch (Exception ex) { CampusLog.Error("AddComponent (ClassInjector); the session will not tick", ex); }
        }

        public override bool Unload()
        {
            if (RunnerImpl != null) RunnerImpl.Shutdown();
            return true;
        }

        static string ReadGameVersion(string root)
        {
            foreach (var f in new[] { "version.txt", "Version.txt" })
            {
                try { var p = Path.Combine(root, f); if (File.Exists(p)) return File.ReadAllText(p).Trim(); } catch (Exception) { }
            }
            return Application.version ?? "unknown";
        }
    }

    /// <summary>Per-frame pump (our own MonoBehaviour, injected by BasePlugin.AddComponent).</summary>
    public class CampusPump : MonoBehaviour
    {
        public CampusPump(IntPtr ptr) : base(ptr) { }

        void Update()
        {
            CoopWindow.Keys();
            Probe.Tick();
            var g = CampusPlugin.GameImpl;
            if (g != null)
            {
                g.Join.Pump();
                if (g.JoinSteps.Place == GamePlace.MainMenu) g.Join.AtMainMenu();
            }
            var r = CampusPlugin.RunnerImpl;
            if (r != null) r.Tick();
        }

        void OnGUI() { CoopWindow.Draw(); }
    }
}
