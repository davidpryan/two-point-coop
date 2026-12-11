using System;
using System.Collections.Generic;
using TwoPointCoop.Core.Coop;

namespace TpcCoop
{
    /// <summary>Where co-op logs go. The plugin points these at BepInEx's log; tests at the console or a list.</summary>
    public static class CampusLog
    {
        /// <summary>Same sink as the shared layer's TwoPointCoop.Shared.CoopLog.</summary>
        public static Action<string> Sink { get { return TwoPointCoop.Shared.CoopLog.Sink; } set { TwoPointCoop.Shared.CoopLog.Sink = value; } }
        public static void Say(string s) { TwoPointCoop.Shared.CoopLog.Say(s); }
        public static void Error(string what, Exception ex) { TwoPointCoop.Shared.CoopLog.Error(what, ex); }
    }

    public enum CampusRole { Solo, Host, Client }

    /// <summary>The few things every Two Point Campus co-op feature needs from the game. Game-free on purpose: the real
    /// implementation (src/Game/ReflectGame.cs) reaches the IL2CPP game through Il2CppInterop on the PC; tests use
    /// tests/FakeCampus.cs. Everything is called on the Unity main thread only.
    ///
    /// Campus-specific areas (courses, tuition, clubs, parties, students, dorms...) are not here: each is an
    /// <see cref="ICampusFeature"/> so a feature that a game update breaks can be switched off alone.</summary>
    public interface ICampusGame
    {
        /// <summary>A campus level is loaded and running (not the main menu, not the world map, not mid-load).</summary>
        bool InLevel { get; }
        string LevelId { get; }
        string GameVersion { get; }
        /// <summary>DLC the running level needs or the player owns (cleaned by Core's Joincheck).</summary>
        IList<string> OwnedDlc { get; }

        long Balance { get; set; }
        int SpeedIndex { get; set; }
        bool PausedByUser { get; set; }

        /// <summary>In-game calendar for the host-state mirror and the digest. Campus runs in academic years [guess].</summary>
        void ReadCalendar(out int year, out int month, out int day);

        /// <summary>Campus star rating / level stars (host-owned, mirrored). -1 when unknown.</summary>
        int Rating { get; }

        /// <summary>Host: the running level written through the game's own save code to bytes (never into a player's slot).</summary>
        byte[] SaveLevel();
        /// <summary>Client: load the host's level from those bytes without touching the player's own saves; done(true) once in level.</summary>
        void LoadLevel(byte[] save, Action<bool> done);
    }

    /// <summary>One area of the game (time, tuition, courses, staff...). Registered with <see cref="CampusBridge.Add"/>.
    /// Each part is optional: a feature that has nothing to mirror leaves ReadMirror/ApplyMirror empty.</summary>
    public interface ICampusFeature
    {
        string Name { get; }
        /// <summary>Add apply handlers and decision domains.</summary>
        void Register(ActionTable table);
        /// <summary>Host: write host-owned values (latest wins) into HostState.Extra. Prefix keys with the feature name.</summary>
        void ReadMirror(IDictionary<string, string> extra);
        /// <summary>Client: set those values in the local game (runs with CampusBridge.Applying = true).</summary>
        void ApplyMirror(IDictionary<string, string> extra);
        /// <summary>Values that must match on every copy when in step (compared by the desync check and the test bot).</summary>
        void Digest(IDictionary<string, string> d);
    }

    /// <summary>Apply handler for one action. Host: validate and perform it through the game's own code (any player's request).
    /// Client: replay = true, the host already accepted it. Return false with a reason to refuse; a refusal must change nothing.</summary>
    public delegate bool ActionHandler(PlayerAction a, bool replay, out string refuse);

    /// <summary>Client side of one host-only outcome (student intake, applicants, events...).</summary>
    public delegate void DecisionHandler(string subject, int occurrence, byte[] payload);
}
