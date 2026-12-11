using System;
using TH20;
using TwoPointCoop.Core.Coop;
using UnityEngine;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Bridge
{
    // Host side of the session lifecycle (docs/LIFECYCLE.md): watch the host's level come and go, and tell the session.
    // Polled once per frame from Pump (MainScript.Update postfix), from the same App flags the game's own flow sets:
    //   App.Level           _loadedLevel: null while UnloadLevelIfLoaded runs and on the map / main menu
    //   App.IsLoading       true for the whole LoadLevelCoroutine (including OnLevelLoaded and the loading screen)
    //   App.IsQuitting      true for QuitToMenuCoroutine / quit-to-menu flows
    // Loading a save, starting a level from the map, level complete -> next level and quitting to the menu all go through
    // LoadLevelCoroutine or QuitToMenuCoroutine, so they all show up as "level left", then "level entered".
    public sealed partial class GameBridge
    {
        /// <summary>Host: the host's level went away (text says why, for the clients' banner). Raised again when the reason changes.</summary>
        public event Action<string> HostLevelLeft;
        /// <summary>Host: a stable level is up again; true = the very same level object (it never unloaded).</summary>
        public event Action<bool> HostLevelEntered;
        /// <summary>Host: (true, why) the host is about to save and may stall for a moment, (false, "") it is done.</summary>
        public event Action<bool, string> HostSaving;

        LevelWatch _watch;
        bool _watchOn, _hostAway;
        string _awayText = "";
        Level _tokenLevel; long _tokenCounter;
        bool _saving; float _savingAt; int _savingFrame;

        long LevelToken(Level l)
        {
            if (!ReferenceEquals(l, _tokenLevel)) { _tokenLevel = l; _tokenCounter++; }
            return l == null ? 0 : _tokenCounter;
        }

        static string AwayText(string because, App app)
        {
            if (because == "loading") return "the host is loading another hospital or a save";
            if (because == "quitting") return "the host is going back to the main menu";
            return app.GameMode == null ? "the host is at the main menu" : "the host is on the world map";
        }

        /// <summary>Once per frame, host only.</summary>
        internal void LifecycleTick()
        {
            try
            {
                if (Role != CoopRole.Host) { if (_watchOn || _tokenLevel != null) { _watchOn = false; _hostAway = false; _saving = false; _tokenLevel = null; } return; }   // drop the level reference: it kept a whole unloaded level alive
                var app = Game.App; if (app == null) return;
                long tok = LevelToken(app.Level);
                bool loading = app.IsLoading, quitting = App.IsQuitting;
                if (!_watchOn)
                {
                    _watch = new LevelWatch(); _watch.Start(tok, loading, quitting); _watchOn = true; _hostAway = false;
                    if (tok == 0 || loading || quitting) { _hostAway = true; _awayText = ""; }   // hosting began while a level was still loading
                    return;
                }
                LevelWatch.Change ch = _watch.Observe(tok, loading, quitting);
                if ((ch & LevelWatch.Change.Left) != 0) { _hostAway = true; if (_watch.LeftBecause != "none") _sandboxAt = 0f; RaiseLeft(AwayText(_watch.LeftBecause, app)); }   // another level: everybody reloads anyway
                else if (_hostAway && _watch.Current == 0)
                {
                    string t = AwayText(loading ? "loading" : quitting ? "quitting" : "none", app);
                    if (t != _awayText) RaiseLeft(t);
                }
                if ((ch & LevelWatch.Change.Entered) != 0)
                {
                    bool same = _watch.Same;
                    _hostAway = false; _awayText = "";
                    Log.Write("BRIDGE lifecycle: the host's level is up again (" + LevelId + (same ? ", the same level" : ", a new level") + ")");
                    var h = HostLevelEntered; if (h != null) h(same);
                }
                if (_saving && Time.realtimeSinceStartup - _savingAt > 1.5f && Time.frameCount - _savingFrame >= 3)
                {
                    _saving = false;
                    var s = HostSaving; if (s != null) s(false, "");
                }
                SandboxResyncTick();
            }
            catch (Exception ex) { Log.Error("LifecycleTick", ex); }
        }

        void RaiseLeft(string text)
        {
            _awayText = text;
            Log.Write("BRIDGE lifecycle: the host's level is away: " + text);
            var h = HostLevelLeft; if (h != null) h(text);
        }

        /// <summary>Host: raised once after the host changed its sandbox settings mid-game; the runner resyncs every client.</summary>
        public event Action SandboxChanged;
        float _sandboxAt;

        /// <summary>SandboxMenu applied settings to the running level (hooked after the fact). Clients resync once the menu is gone.</summary>
        internal void NoteSandboxApplied()
        {
            if (Role == CoopRole.Host && Game.Level != null) _sandboxAt = Time.realtimeSinceStartup;
        }

        void SandboxResyncTick()
        {
            if (_sandboxAt <= 0f || _hostAway || Time.realtimeSinceStartup - _sandboxAt < 1.5f) return;
            _sandboxAt = 0f;
            Log.Write("BRIDGE sandbox settings changed by the host: resyncing every client");
            var h = SandboxChanged; if (h != null) h();
        }

        /// <summary>A save is about to run on the host (autosave, quicksave, save-as, metagame save): clients are told so they hold their
        /// clock instead of running ahead of a host that is about to stall. Saving never changes the game state itself.</summary>
        internal void NoteHostSave(string what)
        {
            try
            {
                if (Role != CoopRole.Host || _hostAway || !_watchOn) return;
                bool was = _saving;
                _saving = true; _savingAt = Time.realtimeSinceStartup; _savingFrame = Time.frameCount;
                if (!was) { var h = HostSaving; if (h != null) h(true, what); }
            }
            catch (Exception ex) { Log.Error("NoteHostSave", ex); }
        }
    }
}
