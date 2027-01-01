using System;

// Game-free rules for what a co-op client may load, restart or start (docs/LIFECYCLE.md, "Loads on a client") and the client's hold
// of its year-end review until the host's awards arrive (docs/BRIDGE.md, Year-end awards). The game side is
// src/Mod/Bridge/Lifecycle/ClientLoadGuard.cs and src/Mod/Bridge/Sim/AwardsHold.cs. No game or Unity types here.
namespace TwoPointCoop.Core.Coop
{
    public static class LoadGuard
    {
        /// <summary>The toast a client gets when it tries to load a save, quick-load, restart or start another hospital in a session.</summary>
        public const string LeaveFirst = "Leave the co-op game first (co-op window)";
        /// <summary>The toast a client gets when it applies changed sandbox settings to the host's sandbox (town map, sandbox menu).</summary>
        public const string HostOwnsSandbox = "Only the host can change this sandbox's settings";
        /// <summary>The toast when a player places or moves a workshop (user-created) item in a session (sweep 18, S18-1).</summary>
        public const string NoWorkshopItems = "Workshop items can't be placed or moved in co-op";

        /// <summary>A workshop item has no definition name on the wire, so no other copy can build it: placed or moved in a session it
        /// existed on one copy only (the host's resynced every client; a client's stayed local until a resync took it away). Refused
        /// on every copy while a session runs; solo play is unchanged.</summary>
        public static bool BlocksWorkshopItem(bool inSession, bool isWorkshopItem)
        {
            return inSession && isWorkshopItem;
        }

        /// <summary>Applying sandbox settings is refused when they are the loaded (host's) sandbox's and this copy's saves are blocked:
        /// SandboxMenu.ApplyAndSaveSettings writes the settings file into this player's sandbox saves and SandboxSettings.Apply changes
        /// the running level (illnesses, arrival rate, income multiplier, temperature, applicants, unlocks) on this copy only.</summary>
        public static bool BlocksSandboxApply(bool savesBlocked, bool editingLoadedSandbox)
        {
            return savesBlocked && editingLoadedSandbox;
        }

        /// <summary>The toast for an online challenge started (or abandoned) during a co-op session, on any copy.</summary>
        public const string NoOnlineChallenge = "Online challenges are not available in co-op";

        /// <summary>A load the player started is refused: this copy is a client (or a join is moving it into the host's hospital) and
        /// the call does not come from the mod's own join flow (<paramref name="ownDepth"/> &gt; 0).</summary>
        public static bool Blocks(bool client, bool joining, int ownDepth)
        {
            return (client || joining) && ownDepth <= 0;
        }

        /// <summary>The toast for a restart or another hospital while the host's hospital is still loaded after the session ended.</summary>
        public const string HostHospitalLoaded = "This is the host's hospital: return to the main menu first (co-op banner)";

        /// <summary>A restart or another hospital from the map (not a save load, not the way back to the main menu) is refused while the
        /// host's hospital or career metagame is still loaded after the session ended: Replay() and the restart would run on the
        /// host's metagame, a hospital whose saves stay blocked (review of PR #54). The mod's own loads pass.</summary>
        public static bool BlocksAfterSession(bool inSession, bool hostDataLoaded, int ownDepth)
        {
            return !inSession && hostDataLoaded && ownDepth <= 0;
        }

        /// <summary>A hospital picked on the client's world map: only "go back into the hospital already loaded" (the host's) is allowed,
        /// never a restart, a new game or another hospital.</summary>
        public static bool MapLaunchAllowed(bool sameAsLoaded, bool restart, bool newGame)
        {
            return sameAsLoaded && !restart && !newGame;
        }

        /// <summary>Whether MetagameMap.Close(next, ignoreSave, saveOldLevel, forceLevelLoad) ends in App.LoadLevel (MetagameMap.cs:242-251):
        /// the loaded level is bankrupt and the map goes back to it, or another level (or a forced / fresh load) is asked for.</summary>
        public static bool MapCloseLoads(bool hasLevel, bool bankrupt, bool hasNext, bool nextIsLoaded, bool ignoreSave, bool forceLevelLoad)
        {
            if (hasLevel && bankrupt && (!hasNext || nextIsLoaded)) return true;
            return hasNext && (!hasLevel || !nextIsLoaded || ignoreSave || forceLevelLoad);
        }

        /// <summary>Online challenges in a session: refused on a client (the host's copy is the hospital; a challenge run on a client would
        /// score the host's hospital as this player's) and on a host while hosting (the challenge objective is not part of the sync:
        /// SimProgress.ObjKey skips it, so clients would get it only through the next snapshot and then run, finish and upload their own
        /// copy). Stopping one is always allowed on the host. Null = allowed.</summary>
        public static string OnlineChallengeRefusal(bool client, bool hosting, bool starting)
        {
            if (client) return NoOnlineChallenge;
            if (hosting && starting) return NoOnlineChallenge;
            return null;
        }

        /// <summary>The toast a client gets when it presses quicksave (pause menu button, quicksave key) or saves under a name in a
        /// session (S47-2). The save itself was already skipped (Bridge_QuickSaveDeferred / Bridge_SaveAs), silently: nothing told the
        /// player that no save was written.</summary>
        public const string NoClientSaves = "Saving is off in someone else's game: the host's saves keep this hospital";

        /// <summary>S47-2: the toast for a save the player asked for that <c>SavesBlocked</c> skipped, or null for none. A client (or
        /// a joiner) gets <see cref="NoClientSaves"/>; after the session, with the host's hospital still loaded,
        /// <see cref="HostHospitalLoaded"/>. Saves the game makes by itself (autosave, the save on quit, a new level's first save
        /// while loading) get none.</summary>
        public static string SaveRefusal(bool savesBlocked, bool clientOrJoining, bool byPlayer, bool loading)
        {
            if (!savesBlocked || !byPlayer || loading) return null;
            return clientOrJoining ? NoClientSaves : HostHospitalLoaded;
        }
    }

    /// <summary>S47-1: keeps the game running while its window is in the background for as long as a session runs. Hospital's update
    /// loop (and with it the session's heartbeats, the host's frames and digests) follows Unity's <c>Application.runInBackground</c>,
    /// a player setting the game never changes (App.OnApplicationFocus only resets input); with it off, an alt-tabbed host stopped
    /// sending and every client hit the 30 s dead-link limit, and an alt-tabbed client was dropped the same way. The player's own
    /// value comes back when the session ends.</summary>
    public sealed class BackgroundRun
    {
        bool _held, _saved;

        /// <summary>S48-2: set by the <see cref="Want"/> call that starts or ends a hold (one log line each, even when nothing had to
        /// change, e.g. the test bot had already turned it on), null on every other call.</summary>
        public string Note { get; private set; }

        /// <summary>The value to set now, or null to leave it. <paramref name="inSession"/>: a session (or join) is running.</summary>
        public bool? Want(bool inSession, bool current)
        {
            Note = null;
            if (inSession)
            {
                if (!_held) { _held = true; _saved = current; Note = "run in background: on (was " + (current ? "on" : "off") + ")"; }
                return current ? (bool?)null : true;
            }
            if (!_held) return null;
            _held = false;
            Note = "run in background: " + (_saved ? "on" : "off") + " again (the setting before the session)";
            return _saved == current ? (bool?)null : _saved;
        }
    }

    /// <summary>
    /// A client's yearly review waits for the host's award results of that year (REVIEW R6). The review screen leads to
    /// HospitalAwardsManager.ProcessAwards (rewards, award counts, the ceremony), which asks DidWinAward; without the host's results it
    /// evaluated the client's own records and kept that result. The game side holds HospitalHUDManager.ShowYearlyReviewMenu and asks
    /// <see cref="Tick"/> once per frame. The wait counts only while the host is running (a host paused on a menu stops the year from
    /// ending there); a hard cap ends it anyway.
    /// </summary>
    public sealed class AwardsWait
    {
        public enum Outcome { Wait, ShowHost, ShowLocal, Drop }

        /// <summary>Seconds of a running host after which the review is shown with this copy's own results.</summary>
        public double WaitSeconds = 15;
        /// <summary>Seconds after which the review is shown whatever the host does.</summary>
        public double CapSeconds = 120;

        /// <summary>The game year (TimelineManager.TotalGameYearsPassed) being held, -1 when nothing is held.</summary>
        public int Year { get; private set; }
        public bool Holding { get { return Year >= 0; } }
        double _waited, _total;

        public AwardsWait() { Year = -1; }

        /// <summary>Hold the review now? A client in a level whose host results for <paramref name="year"/> are not here yet.</summary>
        public static bool ShouldHold(bool clientLive, int year, int hostAwardsYear)
        {
            return clientLive && year > 0 && hostAwardsYear != year;
        }

        public void Hold(int year) { Year = year; _waited = 0; _total = 0; }
        public void Clear() { Year = -1; _waited = 0; _total = 0; }

        /// <summary>One frame: <paramref name="year"/> is the client's current year (-1 = no level), <paramref name="hostAwardsYear"/> the
        /// year of the host's last award results, <paramref name="hostStopped"/> true while the host's sim is frozen or away. Anything but
        /// Wait clears the hold; Drop means the level is gone or the year moved on (nothing to show).</summary>
        public Outcome Tick(double dt, int year, int hostAwardsYear, bool hostStopped)
        {
            if (!Holding) return Outcome.Drop;
            Outcome o;
            if (year != Year) o = Outcome.Drop;
            else if (hostAwardsYear == Year) o = Outcome.ShowHost;
            else
            {
                if (dt > 0) { _total += dt; if (!hostStopped) _waited += dt; }
                o = _waited >= WaitSeconds || _total >= CapSeconds ? Outcome.ShowLocal : Outcome.Wait;
            }
            if (o != Outcome.Wait) Clear();
            return o;
        }
    }
}
