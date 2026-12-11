using System;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using TwoPointCoop.Shared;

namespace TpcCoop
{
    /// <summary>What the runner needs from the game besides the bridge (game side: src/Game/GameRunnerPort.cs; tests: a fake).</summary>
    public interface IRunnerGame
    {
        /// <summary>The game is loading or not ready to start a client session (main menu still coming up...).</summary>
        bool Busy { get; }
        /// <summary>A client leaves the host's campus: back to the main menu without saving anything.</summary>
        void LeaveHostGame();
        /// <summary>Stop a join in progress (session ended).</summary>
        void CancelJoin(string why);
        /// <summary>What the join flow is doing, or null when no join runs.</summary>
        string JoinPhase { get; }
        void Toast(string text, ToastKind kind);
    }

    /// <summary>Campus's co-op runner: the shared GameRunner (src/Shared/GameRunner.cs) on the CampusBridge through CampusLink.</summary>
    public sealed class CampusRunner : GameRunner
    {
        public CampusRunner(CoopCfg cfg, CoopController ctl, CampusBridge bridge, IRunnerGame game, string modVersion,
            Func<ITransport> newTransport = null, Func<double> clock = null)
            : base(cfg, ctl, new Port(game, bridge), GameWords.Campus, modVersion,
                (host, t, opt, c) => host ? (IGameLink)CampusLink.Host(bridge, t, opt, c) : CampusLink.Client(bridge, t, opt, c), newTransport, clock)
        {
        }

        sealed class Port : IGamePort
        {
            readonly IRunnerGame _g; readonly CampusBridge _b;
            public Port(IRunnerGame g, CampusBridge b) { _g = g; _b = b; }
            public bool Busy { get { return _g.Busy; } }
            public bool InLevel { get { return _b.InLevel; } }
            public void LeaveHostGame() { _g.LeaveHostGame(); }
            public void CancelJoin(string why) { _g.CancelJoin(why); }
            public string JoinPhase { get { return _g.JoinPhase; } }
            public void Toast(string text, ToastKind kind) { _g.Toast(text, kind); }
        }
    }
}
