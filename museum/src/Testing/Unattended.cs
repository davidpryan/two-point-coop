extern alias unitycore;
using System;
using TPS.Game;
using TPS.Game.UI;

namespace TpmCoop.Testing
{
    /// <summary>What an unattended run needs from the game, by code instead of clicks [IL names, build 12.1.249096; the menu path was
    /// read on the PC (live test 2) and matches the buttons: Sandbox, Continue, Start (empty slot), Memento Mile, Creative, Confirm].</summary>
    public static class Unattended
    {
        static bool _prepared;

        /// <summary>Keeps running when the window is not focused (the copies open behind other windows).</summary>
        public static void Prepare()
        {
            if (_prepared) return;
            _prepared = true;
            // by reflection: the cloud's interop (no unstripping) has no setter; the PC's may [guess: the game ships run-in-background on]
            try
            {
                var p = typeof(unitycore::UnityEngine.Application).GetProperty("runInBackground");
                if (p != null && p.CanWrite) { p.SetValue(null, true); Bot.Out("LOG runInBackground=true"); }
                else Bot.Out("LOG runInBackground has no setter here; now " + (p == null ? "?" : p.GetValue(null)));
            }
            catch (Exception ex) { Bot.Out("LOG runInBackground: " + ex.Message); }
        }

        /// <summary>coop.cfg mute=1 (default with autotest): all Unity audio off. Re-applied every 2 s in case the game resets it.</summary>
        public static void Mute()
        {
            try { UnityEngine.AudioListener.volume = 0f; } catch (Exception) { }
        }

        /// <summary>Test copies only (autotest set): stops the game listening for Steam's ValidateAuthTicketResponse. Two copies on one
        /// Steam account: when the second copy authenticates, Steam reports the first copy's ticket as invalid
        /// (Player.log "OnValidAuthTicketResponse - False") and the first copy died natively right after, in every coop-two run.
        /// Hospital never validates a ticket, so its two copies run side by side. Unregistering the Steamworks.NET callback needs no
        /// hook. Returns true once done (or once it is clear it cannot be done).</summary>
        public static bool DetachAuthCheck()
        {
            try
            {
                var pb = TPS.Core.PlatformBase<TPS.Core.Platform>.Instance;
                if (pb == null) return false;
                var p = pb.TryCast<TPS.Core.Platform>();
                if (p == null) { Bot.Out("LOG auth check: platform is not the Steam one; nothing to detach"); return true; }
                var cb = p._validAuthTicketResponseCallback;
                if (cb == null) return false;   // Steam not initialised yet: try again in 2 s
                cb.Unregister();
                Bot.Out("LOG auth check: Steam ValidateAuthTicketResponse callback unregistered (test copy; second copy on the same account)");
                return true;
            }
            catch (Exception ex) { Bot.Out("LOG auth check: " + ex.GetType().Name + " " + ex.Message); return true; }
        }

        /// <summary>The co-op session ends first (no reconnect), then the game's own quit; the harness kills the process if it lingers.</summary>
        public static void Quit()
        {
            try { CoopCfg.Ctl.Leave(); } catch (Exception) { }
            try { TPS.Core.Utils.Misc.QuitGame.Quit(); return; } catch (Exception ex) { Bot.Out("LOG QuitGame.Quit: " + ex.Message); }
            try { unitycore::UnityEngine.Application.Quit(); } catch (Exception) { }
        }

        static TPS.Core.GameMode Mode { get { var app = GameApp.Instance; return app == null ? null : app.GameMode; } }

        public static bool AtFrontend()
        {
            var app = GameApp.Instance;
            if (app == null || app.IsLoading) return false;
            var gm = app.GameMode;
            return gm != null && gm.TryCast<GameModeFrontend>() != null;
        }

        static bool InLevel { get { var b = MuseumBridge.Instance; return b != null && b.InLevel && MuseumBridge.Time != null; } }

        static StepResult Go(StepCtx c, int step, string what)
        {
            c.State["step"] = step; c.State["at"] = c.Elapsed;
            Bot.Out("LOG " + c.Line.Verb + ": " + what);
            return StepResult.Pending;
        }

        static double Age(StepCtx c) { return c.Elapsed - c.Get<double>("at"); }

        /// <summary>new-sandbox [map=0] [mode=0]: main menu to a fresh sandbox museum. map 0 = Memento Mile, mode 0 = Creative.</summary>
        public static StepResult NewSandbox(StepCtx c)
        {
            if (c.First && InLevel) return StepResult.Pass("already in a museum");
            int map = (int)c.Line.OptNum("map", 0), mode = (int)c.Line.OptNum("mode", 0);
            var gm = Mode;
            int step = c.Get<int>("step");
            switch (step)
            {
                case 0:
                {
                    var fe = gm == null ? null : gm.TryCast<GameModeFrontend>();
                    c.Note = "waiting for the main menu";
                    if (fe == null || fe._frontendUI == null || !AtFrontend()) return StepResult.Pending;
                    return Go(c, 1, "main menu up; settling 5 s");
                }
                case 1:
                {
                    if (Age(c) < 5) return StepResult.Pending;
                    var fe = gm == null ? null : gm.TryCast<GameModeFrontend>();
                    if (fe == null || fe._frontendUI == null) { c.State["step"] = 0; return StepResult.Pending; }
                    var ui = fe._frontendUI;
                    bool locked = false; try { locked = ui.IsSandboxLocked; } catch (Exception) { }
                    ui.OpenSandboxMenu();
                    return Go(c, 2, "FrontendV2UI.OpenSandboxMenu() (Sandbox + Continue)" + (locked ? "; IsSandboxLocked=true" : ""));
                }
                case 2:
                {
                    var sb = gm == null ? null : gm.TryCast<GameModeSandbox>();
                    c.Note = "waiting for the sandbox screen (GameModeSandbox.IsLoaded, _sandboxMenu)";
                    if (sb == null || !sb.IsLoaded || sb._sandboxMenu == null) return Age(c) > 120 ? StepResult.Fail("sandbox screen did not open in 120 s; game mode " + Name(gm)) : StepResult.Pending;
                    return Go(c, 3, "sandbox screen up; settling 3 s");
                }
                case 3:
                {
                    if (Age(c) < 3) return StepResult.Pending;
                    gm.TryCast<GameModeSandbox>()._sandboxMenu.OpenSetupMenu();
                    return Go(c, 4, "SandboxMenu.OpenSetupMenu() (empty slot + Start)");
                }
                case 4:
                {
                    var sb = gm == null ? null : gm.TryCast<GameModeSandbox>();
                    var setup = sb == null ? null : sb._sandboxSetupMenu;
                    c.Note = "waiting for the sandbox setup menu";
                    if (setup == null || !setup.gameObject.activeInHierarchy) return Age(c) > 30 ? StepResult.Fail("sandbox setup menu did not open in 30 s") : StepResult.Pending;
                    if (Age(c) < 2) return StepResult.Pending;
                    setup.OnMapSelected(map);
                    return Go(c, 5, "SandboxSetupMenu.OnMapSelected(" + map + ")");
                }
                case 5:
                {
                    if (Age(c) < 2) return StepResult.Pending;
                    gm.TryCast<GameModeSandbox>()._sandboxSetupMenu.OnModeSelected(mode);
                    return Go(c, 6, "SandboxSetupMenu.OnModeSelected(" + mode + ")");
                }
                case 6:
                {
                    if (Age(c) < 2) return StepResult.Pending;
                    gm.TryCast<GameModeSandbox>()._sandboxSetupMenu.StartNewGame();
                    return Go(c, 7, "SandboxSetupMenu.StartNewGame() (Confirm); loading the museum");
                }
                default:
                    c.Note = "loading the museum (" + Name(gm) + ")";
                    return InLevel ? StepResult.Pass("in the museum after " + c.Elapsed.ToString("0") + " s; co-op: " + Runner.Status) : StepResult.Pending;
            }
        }

        /// <summary>ensure-career [slot=0]: a client joins inside a career (JoinFlow continues the most recent career slot), and a fresh
        /// test copy has none. If this copy has no career save, starts a new career in that slot from the main menu
        /// (GameModeFrontend.OnStartNewGameInSaveSlot) and waits for the career map or a level; otherwise passes at once.</summary>
        public static StepResult EnsureCareer(StepCtx c)
        {
            var app = GameApp.Instance;
            int step = c.Get<int>("step");
            if (step == 0)
            {
                c.Note = "waiting for the main menu";
                if (!AtFrontend()) return StepResult.Pending;
                int have = app.SaveSystem.MostRecentMetagameSaveSlotIndex;
                if (have >= 0) return StepResult.Pass("career save in slot " + (have + 1));
                int slot = (int)c.Line.OptNum("slot", 0);
                return Go(c, 1, "no career save; starting a new career in slot " + (slot + 1) + " after 5 s");
            }
            if (step == 1)
            {
                if (Age(c) < 5) return StepResult.Pending;
                var fe = Mode == null ? null : Mode.TryCast<GameModeFrontend>();
                if (fe == null) { c.State["step"] = 0; return StepResult.Pending; }
                fe.OnStartNewGameInSaveSlot((int)c.Line.OptNum("slot", 0));
                return Go(c, 2, "GameModeFrontend.OnStartNewGameInSaveSlot");
            }
            var gm = Mode;
            c.Note = "waiting for the career map (" + Name(gm) + ")";
            bool map = gm != null && gm.TryCast<GameModeCareer>() != null && MetagameMapManager.Instance != null && !app.IsLoading;
            if (map && Age(c) > 3) return StepResult.Pass("career map up");
            if (InLevel) return StepResult.Pass("the new career went straight into a level");
            return StepResult.Pending;
        }

        static string Name(TPS.Core.GameMode gm) { try { return gm == null ? "none" : gm.GetIl2CppType().Name; } catch (Exception) { return "?"; } }
    }
}
