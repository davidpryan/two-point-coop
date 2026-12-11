using System;
using System.Diagnostics;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using TwoPointCoop.Shared;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TpmCoop
{
    /// <summary>Owns the co-op session in the game: the shared GameRunner (src/Shared/GameRunner.cs, tested in the cloud through
    /// Campus) on the MuseumBridge, behind the static API the rest of the plugin and the test bot use. <see cref="Tick"/> runs
    /// once per frame from the GameApp.Update postfix (no MonoBehaviour: ClassInjector is broken on this Unity build).
    ///
    /// Always present. What to do comes from <see cref="CoopCfgBase.Ctl"/> (the co-op window, the hotkeys, or coop.cfg role= at
    /// boot); every change bumps its Generation and the runner tears the old session down and starts the new one.
    /// * Host: listens (TCP) or opens a Steam lobby once a museum is loaded (the join sends a save).
    /// * Client: connects from anywhere (main menu included: the join flow brings up the host's museum). After a lost link it
    ///   reconnects with backoff; a host refusal, the host's goodbye or used-up retries stop it and go back to the main menu
    ///   without saving.
    /// * Off: nothing; the game stays vanilla.</summary>
    public sealed class Runner
    {
        public static Runner Instance { get; private set; }

        /// <summary>Steam friends co-op over the game's own steam_api64 (the game's Steamworks.NET has no networking).
        /// Polled, no callbacks; without Steam it only reports why and TCP keeps working.</summary>
        public static readonly SteamCoopLink Steam = new SteamCoopLink(() => new NativeFlatSteam(), "TwoPointMuseumCoop", CoopPlugin.Version, CoopPlugin.Say);

        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly GameRunner _g;

        Runner(CoopCfg cfg)
        {
            _g = new GameRunner(cfg, CoopCfg.Ctl, new MuseumPort(), GameWords.Museum, CoopPlugin.Version,
                (host, t, opt, clock) => new MuseumLink(MuseumBridge.Instance, host, t, opt, clock), null, () => _clock.Elapsed.TotalSeconds);
            _g.Steam = Steam;
        }

        public static void Create(CoopCfg cfg)
        {
            if (Instance != null) return;
            CoopLog.Sink = CoopPlugin.Say;
            Instance = new Runner(cfg);
        }

        /// <summary>The shared runner (the co-op window's model reads its phase and Steam transport).</summary>
        public static GameRunner Shared { get { return Instance == null ? null : Instance._g; } }
        public static double Now { get { return Instance == null ? 0 : Instance._clock.Elapsed.TotalSeconds; } }
        public static CoopSession Session { get { return Instance == null ? null : Instance._g.Session; } }
        public static string Status { get { return Instance == null ? "off" : Instance._g.Status; } }
        public static string FatalError { get { return Instance == null ? null : Instance._g.FatalError; } }
        /// <summary>A client session that is getting or has the host's game (local actions become requests).</summary>
        public static bool IsClient { get { return Instance != null && Instance._g.IsClient; } }
        public static bool IsHost { get { return Instance != null && Instance._g.IsHost; } }
        /// <summary>The Steam transport while hosting or joining via Steam (lobby code, invites), else null.</summary>
        public static P2PTransport SteamTransport { get { return Instance == null ? null : Instance._g.SteamTransport; } }
        /// <summary>What the session is doing or waiting for (window, status line, logs).</summary>
        public static string Phase { get { return Instance == null ? "no co-op runner" : Instance._g.Phase; } }

        /// <summary>Set once CoopPlugin has applied the late patch classes; nothing runs before (no intercepts yet).</summary>
        public static bool PatchesReady { get; private set; }
        public static void OnPatchesReady() { PatchesReady = true; }

        /// <summary>Called on the Unity main thread every frame.</summary>
        public void Tick()
        {
            try
            {
                if (!PatchesReady) return;
                if (MuseumBridge.Instance == null) return;
                Ui.CoopUi.Tick();
                JoinFlow.Pump();
                if (Steam.InviteSeen == null) Steam.InviteSeen = f => Ui.CoopUi.Toast(f.Name + " invited you to co-op: open the co-op window (" + Ui.Hotkeys.KeyName + ") to join", ToastKind.Good);
            }
            catch (Exception ex) { CoopPlugin.Error("coop tick", ex); }
            _g.Tick();
        }

        /// <summary>What the shared runner needs from the game.</summary>
        sealed class MuseumPort : IGamePort
        {
            public bool Busy { get { try { var app = GameApp.Instance; return app == null || app.IsLoading; } catch (Exception) { return true; } } }
            public bool InLevel { get { var b = MuseumBridge.Instance; return b != null && b.InLevel; } }
            /// <summary>No more attempts: a client in the host's museum goes back to the main menu without saving.</summary>
            public void LeaveHostGame() { JoinFlow.LeaveHostGame(); }
            public void CancelJoin(string why) { JoinFlow.Cancel(why); }
            public string JoinPhase { get { return JoinFlow.Phase; } }
            public void Toast(string text, ToastKind kind) { Ui.CoopUi.Toast(text, kind); }
        }

        /// <summary>One session on the MuseumBridge: player index, host-only decisions, resync requests, echo counters.</summary>
        sealed class MuseumLink : IGameLink
        {
            readonly MuseumBridge _b;
            readonly Action<string> _resync;
            bool _disposed;
            public CoopSession Session { get; private set; }

            public MuseumLink(MuseumBridge b, bool host, ITransport t, SessionOptions opt, Func<double> clock)
            {
                _b = b;
                Sys.ResetCounters();   // nesting counters and echo tokens start clean with every session
                var s = new CoopSession(b, t, host ? CoopRole.Host : CoopRole.Client, opt, clock);
                Session = s;
                b.LocalPlayer = host ? 0 : -1;
                MuseumBridge.DecisionSink = (d, subj, o, p) => { if (!_disposed && s.Role == CoopRole.Host) s.Decide(d, subj, o, p); };
                _resync = why => { if (!_disposed) s.RequestResync(why); };
                b.ResyncWanted += _resync;
            }

            public void Update()
            {
                if (_disposed) return;
                Session.Update();
                if (Session.Role == CoopRole.Client && Session.LocalIndex >= 0) _b.LocalPlayer = Session.LocalIndex;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                try { Session.Dispose(); } catch (Exception ex) { CoopPlugin.Error("session dispose", ex); }
                _b.ResyncWanted -= _resync;
                _b.LocalPlayer = -1;
                MuseumBridge.DecisionSink = null;
                Sys.ResetCounters();
            }
        }
    }
}
