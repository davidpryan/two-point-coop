using System;
using TwoPointCoop.Core.Coop;

namespace TwoPointCoop.Shared
{
    /// <summary>Where the shared co-op layer logs: each plugin points Sink at its own logger at load.</summary>
    public static class CoopLog
    {
        public static Action<string> Sink = s => { };
        public static void Say(string s) { try { Sink(s); } catch (Exception) { } }
        public static void Error(string what, Exception ex) { Say("[coop] ERROR " + what + ": " + ex); }
    }

    /// <summary>The words that differ between games in the window, the status line and toasts.</summary>
    public sealed class GameWords
    {
        /// <summary>"Two Point Campus"</summary>
        public string Title = "Two Point";
        /// <summary>What a level is called: "campus", "museum", "hospital".</summary>
        public string Place = "game";
        /// <summary>Where a client may join from, e.g. "the main menu" or "the main menu or the career map".</summary>
        public string JoinFrom = "the main menu";

        public static GameWords Campus { get { return new GameWords { Title = "Two Point Campus", Place = "campus" }; } }
        public static GameWords Museum { get { return new GameWords { Title = "Two Point Museum", Place = "museum", JoinFrom = "the main menu or the career map" }; } }
    }

    /// <summary>What the runner needs from the game besides the session link (a game's port; tests: a fake).</summary>
    public interface IGamePort
    {
        /// <summary>The game is loading or not ready to start a client session (main menu still coming up...).</summary>
        bool Busy { get; }
        /// <summary>A level is running (the host can open its game).</summary>
        bool InLevel { get; }
        /// <summary>A client leaves the host's game: back to the main menu without saving anything.</summary>
        void LeaveHostGame();
        /// <summary>Stop a join in progress (session ended).</summary>
        void CancelJoin(string why);
        /// <summary>What the join flow is doing, or null when no join runs.</summary>
        string JoinPhase { get; }
        void Toast(string text, ToastKind kind);
    }

    /// <summary>One co-op session wired to a game's bridge (role, player index, decision sink). Disposing it ends the session
    /// and puts the bridge back to solo.</summary>
    public interface IGameLink : IDisposable
    {
        CoopSession Session { get; }
        /// <summary>Once per frame on the main thread.</summary>
        void Update();
    }
}
