using System;
using System.IO;
using TH20;
using TwoPointCoop.Core.Coop;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Bridge
{
    // "Keep playing solo" (docs/LIFECYCLE.md): the session is over for good (the host quit, ended the session, or the retries ran out)
    // and the host's hospital is still on screen here, paused and never saved. The player may take it over as a save of their own:
    //  * sandbox: the joined settings get a new unique save name, so the hospital becomes a new sandbox save next to the player's own;
    //  * career: the hospital and the career that played it (this copy's career with the host's progress mirrored in memory) go to an
    //    EMPTY career slot. The player's own career slots are never written; with no empty slot the offer is refused.
    // Then the host's data stops counting as the host's (saves are allowed again) and the game is unpaused, as a solo game.
    public sealed partial class GameBridge
    {
        /// <summary>The offer applies: the host's hospital is shown, no session or join runs, and the level can be saved.</summary>
        internal bool CanKeepSolo { get { return Role == CoopRole.Solo && _join == null && HostLevelShown && InLevel; } }

        /// <summary>The first career slot with no metagame save, or -1.</summary>
        static int EmptyCareerSlot(SaveSystem saves)
        {
            for (int i = 0; i < SaveSystem.NumSaveSlots; i++)
                if (saves.LoadMetagameSaveHeaderIfExists(i) == null) return i;
            return -1;
        }

        /// <summary>Why "Keep playing solo" can't be done now, or null when it can.</summary>
        internal string KeepSoloBlocked()
        {
            var app = Game.App;
            if (app == null || !CanKeepSolo) return "the host's hospital is not what is loaded here";
            if (app.IsLoading) return "the game is loading";
            if (app.Level.FinanceManager != null && app.Level.FinanceManager.IsBankrupt) return "the hospital is bankrupt";
            if (SandboxSaveManager.CurrentSettings == null && app.SaveSystem != null && EmptyCareerSlot(app.SaveSystem) < 0)
                return "all " + SaveSystem.NumSaveSlots + " career slots are in use (free one from the main menu to keep a host's career hospital)";
            return null;
        }

        /// <summary>Takes the host's hospital over as this player's own solo game. Returns null on success, else why not.</summary>
        internal string KeepPlayingSolo()
        {
            string why = KeepSoloBlocked();
            if (why != null) return why;
            var app = Game.App;
            string where;
            try
            {
                SandboxSettings s = SandboxSaveManager.CurrentSettings;
                if (s != null)
                {
                    string shown = string.IsNullOrEmpty(s.DisplayName) ? "Co-op hospital" : s.DisplayName + " (co-op)";
                    s.DisplayName = shown;
                    s.Name = app.SandboxSaveManager.CreateUniqueSaveName(shown);
                    Directory.CreateDirectory(SandboxSaveManager.SavePathForSettings(s));
                    if (!app.SandboxSaveManager.SaveSandboxSettings(s)) return "the game could not save the sandbox settings";
                    SandboxSaveManager.CurrentSettings = s;   // the save path follows the current settings (SaveSystem.SaveLocationForSlot)
                    where = "a new sandbox save \"" + shown + "\"";
                }
                else
                {
                    int slot = EmptyCareerSlot(app.SaveSystem);
                    if (slot < 0) return "no empty career slot";
                    app.SaveSystem.CurrentSaveSlot = slot;
                    where = "career slot " + (slot + 1);
                }
                // from here the hospital is this player's: saves are no longer blocked (SavesBlocked reads HostDataLoaded)
                _hostLevel = null;
                _hostMetagame = null;
                app.QuickSaveInstantly();
            }
            catch (Exception ex) { Log.Error("keep playing solo", ex); return "saving failed: " + ex.Message; }
            try { var gt = Game.GameTime; if (gt != null && gt.IsPausedByUser) gt.IsPausedByUser = false; }
            catch (Exception ex) { Log.Error("keep playing solo: unpause", ex); }
            Log.Write("BRIDGE keep playing solo: the host's hospital is now this player's own, saved to " + where);
            return null;
        }
    }
}
