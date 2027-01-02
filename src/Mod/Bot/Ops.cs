using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using TH20;
using UnityEngine;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>Game-side operations for the test bot. Each calls the game's own code directly; the decompile
    /// references are in docs/AUTOTEST.md. Everything here runs on the Unity main thread from TestBot.Update.</summary>
    public static class Ops
    {
        // ------------------------------------------------------------------ unattended setup
        public static void PrepareForUnattended()
        {
            try
            {
                DebugVars.DisableTutorialMessages.Value = true;      // [IL] no advisor/tutorial popups
                DebugVars.AllowYearlyReview.Value = false;           // [IL] no yearly review screen pausing the game
                DebugVars.DisableBankruptcyFailure.Value = true;     // [IL] a test hospital never ends in game over
                DebugVars.FastLoadingScreenAnimation.Value = true;   // [IL] faster fades
                TestBot.Out("unattended: tutorials off, yearly review off, bankruptcy off, runInBackground on");
            }
            catch (Exception ex) { TestBot.Out("unattended setup failed: " + ex.Message); }
        }

        // ------------------------------------------------------------------ conditions
        public static bool InLevel()
        {
            App a = Game.App;
            return a != null && !a.IsLoading && a.Level != null && a.Level.GameTime != null && a.Level.WorldState != null;
        }

        public static bool AtMainMenu()
        {
            App a = Game.App;
            return a != null && a.GameMode == null && a.OpeningScreen != null && !a.IsLoading;
        }

        public static bool SandboxMapReady()
        {
            App a = Game.App;
            if (a == null || !(a.GameMode is GameModeSandbox) || a.IsLoading) return false;
            MetagameMap m = a.MetagameMap;
            return m != null && m.IsReadyToStart && m.StateMachine != null && m.StateMachine.TopState is SandboxStatePlayer;
        }

        // ------------------------------------------------------------------ start a level
        /// <summary>Main menu to a fresh sandbox hospital. Mirrors OpeningScreen.StartSandbox -> GameMode.LoadAsync ->
        /// SandboxStatePlayer.LaunchHospital with settings built the way SandboxMenu does ("new" + start).</summary>
        public static StepResult NewSandbox(StepCtx c)
        {
            App a = Game.App;
            if (a == null) return StepResult.Pending;
            int phase = c.Get<int>("phase", 0);
            if (phase == 0)
            {
                if (InLevel()) return StepResult.Skip("already in a level");
                if (!AtMainMenu() && !(a.GameMode is GameModeSandbox)) return StepResult.Pending;
                if (a.GameMode == null)
                {
                    a.SetGameMode<GameModeSandbox>();
                    a.StartCoroutine(a.GameMode.LoadAsync(true, 0));
                    TestBot.Out("sandbox: started GameMode.LoadAsync");
                }
                c.State["phase"] = 1; return StepResult.Pending;
            }
            if (phase == 1)
            {
                if (!SandboxMapReady()) return StepResult.Pending;
                SandboxSettings s = new SandboxSettings(a.SandboxSettingsConfig);
                string levelOpt = c.Line.Opt("level");
                if (levelOpt.Length > 0)
                {
                    LevelConfig lc = FindSandboxLevel(a.SandboxSettingsConfig, levelOpt);
                    if (lc == null) return StepResult.Fail("sandbox level '" + levelOpt + "' not found; try dump-defs");
                    s.LevelConfig = lc;
                }
                s.DisplayName = "Autotest";
                s.Name = a.SandboxSaveManager.CreateUniqueSaveName(s.DisplayName);
                s.Balance = (int)c.Line.OptNum("balance", 1000000);
                SetPublic(s, "Rooms", (int)c.Line.OptNum("rooms", 0));       // 0 = every room unlocked
                SetPublic(s, "Items", (int)c.Line.OptNum("items", 0));       // 0 = every item unlocked
                SetPublic(s, "Upgrades", (int)c.Line.OptNum("upgrades", 0));
                SetPublic(s, "Plots", (int)c.Line.OptNum("plots", 1));       // 1 = every plot bought
                if (!a.SandboxSaveManager.SaveSandboxSettings(s)) return StepResult.Fail("SaveSandboxSettings failed");
                var state = (SandboxStatePlayer)a.MetagameMap.StateMachine.TopState;
                state.LaunchHospital(s, false, false, true);
                TestBot.Out("sandbox: LaunchHospital level=" + (s.LevelConfig != null ? s.LevelConfig.UniqueId : "?") + " save=" + s.Name);
                c.State["phase"] = 2; return StepResult.Pending;
            }
            // phase 2: wait for the level (and let the loading screen finish)
            if (InLevel() && c.Elapsed > 1f)
            {
                if (!c.State.ContainsKey("t")) { c.State["t"] = Time.realtimeSinceStartup; return StepResult.Pending; }
                if (Time.realtimeSinceStartup - c.Get<float>("t") < 3f) return StepResult.Pending;   // settle: fade-in, first frames
                return StepResult.Pass("level " + Game.App.Level.UniqueID + " loaded, balance " + Game.Level.FinanceManager.Balance);
            }
            return StepResult.Pending;
        }

        static LevelConfig FindSandboxLevel(SandboxSettingsConfig cfg, string key)
        {
            int idx;
            if (int.TryParse(key, out idx) && idx >= 0 && idx < cfg.LevelOptions.Length) return cfg.LevelOptions[idx].Level.Instance;
            foreach (var o in cfg.LevelOptions)
            {
                LevelConfig lc = o.Level.Instance;
                if (lc != null && string.Equals(lc.UniqueId, key, StringComparison.OrdinalIgnoreCase)) return lc;
            }
            return null;
        }

        static void SetPublic(object target, string field, object value)
        {
            FieldInfo f = target.GetType().GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (f != null) f.SetValue(target, value);
        }

        /// <summary>Career mode: main menu to a hospital by LevelConfig.UniqueId. [IL] only: GameModeCareer.LoadAsync on a fresh
        /// metagame, then App.LoadLevel(config, null, ignoreSave: true, saveOldLevel: false).</summary>
        /// <summary>"N plots, M with a challenge (BuildObjective)": which career levels can test PlotChallenge.</summary>
        public static string PlotSummary(Level l)
        {
            try
            {
                if (l == null || l.WorldState == null || l.WorldState.HospitalPlots == null) return "plots unknown";
                int n = 0, ch = 0, bought = 0;
                foreach (HospitalPlot p in l.WorldState.HospitalPlots)
                {
                    n++;
                    if (p.Definition != null && p.Definition.BuildObjective != null && p.Definition.BuildObjective.Instance != null) ch++;
                    if (p.Bought) bought++;
                }
                return n + " plots (" + bought + " owned), " + ch + " with a challenge";
            }
            catch (Exception ex) { return "plots unknown (" + ex.GetType().Name + ")"; }
        }

        public static StepResult LoadLevel(StepCtx c)
        {
            App a = Game.App;
            if (a == null) return StepResult.Pending;
            int phase = c.Get<int>("phase", 0);
            string id = c.Line.Arg(0);
            if (id.Length == 0) return StepResult.Fail("usage: load-level <levelId>");
            if (phase == 0)
            {
                if (InLevel()) return StepResult.Skip("already in a level");
                if (!AtMainMenu() && !(a.GameMode is GameModeCareer)) return StepResult.Pending;
                if (a.GameMode == null)
                {
                    a.SetGameMode<GameModeCareer>();
                    a.StartCoroutine(a.GameMode.LoadAsync(true, 0));
                }
                c.State["phase"] = 1; return StepResult.Pending;
            }
            if (phase == 1)
            {
                MetagameMap m = a.MetagameMap;
                if (a.IsLoading || a.Metagame == null || m == null || !m.IsReadyToStart) return StepResult.Pending;
                var levels = a.Metagame.LevelList.Levels.Where(x => x != null && x.Instance != null).Select(x => x.Instance).ToList();
                int nth;
                LevelConfig lc = id == "first" ? levels.FirstOrDefault() : int.TryParse(id, out nth) && nth >= 0 && nth < levels.Count ? levels[nth] : a.Metagame.LevelList.GetLevelConfigByID(id);
                if (lc == null) return StepResult.Fail("level id '" + id + "' unknown; career levels (load-level <id>|<index>|first): " + string.Join(", ", levels.Select((x, k) => k + "=" + x.UniqueId).ToArray()));
                TestBot.Out("load-level: " + lc.UniqueId + " (" + levels.Count + " career levels: " + string.Join(", ", levels.Select((x, k) => k + "=" + x.UniqueId).ToArray()) + ")");
                a.LoadLevel(lc, null, true, false);
                if (m.IsVisible) m.CloseAfterLoad();
                c.State["phase"] = 2; return StepResult.Pending;
            }
            if (InLevel() && c.Elapsed > 1f) return StepResult.Pass("level loaded: " + Game.App.Level.UniqueID + "; " + PlotSummary(Game.Level));
            return StepResult.Pending;
        }

        // ------------------------------------------------------------------ definitions
        static int AssetId(object sharedInstance)
        {
            if (sharedInstance == null) return -1;
            foreach (string n in new[] { "ID", "Id", "_id" })
            {
                PropertyInfo p = sharedInstance.GetType().GetProperty(n, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (p != null && p.PropertyType == typeof(int)) return (int)p.GetValue(sharedInstance, null);
                FieldInfo f = sharedInstance.GetType().GetField(n, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (f != null && f.FieldType == typeof(int)) return (int)f.GetValue(sharedInstance);
            }
            return -1;
        }

        public static RoomDefinition FindRoom(string key)
        {
            Level l = Game.Level; if (l == null) return null;
            int num; bool isNum = int.TryParse(key, out num);
            foreach (var si in l.Metagame.RoomDatabase.Instance.Rooms)
            {
                RoomDefinition d = si.Instance; if (d == null) continue;
                if (string.Equals(d._type.ToString(), key, StringComparison.OrdinalIgnoreCase)) return d;
                if (isNum && ((int)d._type == num || AssetId(si) == num)) return d;
            }
            return null;
        }

        public static RoomItemDefinition FindItem(string key)
        {
            Level l = Game.Level; if (l == null) return null;
            int num; bool isNum = int.TryParse(key, out num);
            string want = key.Replace('_', ' ');
            RoomItemDefinition partial = null;
            foreach (var si in l.Metagame.RoomItemDatabase.Instance.RoomItems)
            {
                RoomItemDefinition d = si.Instance; if (d == null || d.ItemDeprecated) continue;
                if (isNum && AssetId(si) == num) return d;
                string nm = SafeName(d), tag = d.DebugTag ?? "";
                if (string.Equals(nm, want, StringComparison.OrdinalIgnoreCase) || string.Equals(tag, key, StringComparison.OrdinalIgnoreCase)) return d;
                if (partial == null && nm.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0) partial = d;
            }
            return partial;
        }

        internal static string SafeName(RoomItemDefinition d) { try { return d.GetName(); } catch (Exception) { return d.ToString(); } }

        public static void DumpDefs()
        {
            Level l = Game.Level;
            var sb = new StringBuilder("DEFS");
            App a = Game.App;
            if (a != null && a.SandboxSettingsConfig != null)
            {
                sb.Append("\n  sandbox levels:");
                for (int i = 0; i < a.SandboxSettingsConfig.LevelOptions.Length; i++)
                { LevelConfig lc = a.SandboxSettingsConfig.LevelOptions[i].Level.Instance; sb.Append("\n    [" + i + "] " + (lc != null ? lc.UniqueId : "null")); }
            }
            if (l != null)
            {
                sb.Append("\n  rooms (type, asset id, cost):");
                foreach (var si in l.Metagame.RoomDatabase.Instance.Rooms)
                    if (si.Instance != null) sb.Append("\n    " + si.Instance._type + " id=" + AssetId(si) + " cost=" + si.Instance._cost + " min=" + si.Instance._minSizeX + "x" + si.Instance._minSizeY);
                sb.Append("\n  items (name, asset id, type, cost):");
                foreach (var si in l.Metagame.RoomItemDatabase.Instance.RoomItems)
                    if (si.Instance != null && !si.Instance.ItemDeprecated) sb.Append("\n    \"" + SafeName(si.Instance) + "\" id=" + AssetId(si) + " type=" + si.Instance.ItemType + " cost=" + si.Instance.GetCost(0));
                sb.Append("\n  hospital maps:");
                foreach (HospitalMap hm in l.WorldState.HospitalMaps)
                    sb.Append("\n    anchor=" + hm.Anchor + " size=" + hm.Width + "x" + hm.Height + " bought=" + hm.Plot.Bought);
                sb.Append("\n  rooms built: " + Digest.Line());
            }
            TestBot.Out(sb.ToString());
        }

        // ------------------------------------------------------------------ build a room
        /// <summary>Mirrors the player's flow with no cursor: BuildingLogic.TransitionToNewRoomState(def), fill the blueprint's
        /// tiles, add the required items (door first), then TryAcceptRoomChanges, which reaches the private ApplyRoomChanges
        /// (the same chokepoint the probes and the co-op bridge hook). [IL], never run.</summary>
        public static StepResult BuildRoom(StepLine s)
        {
            Level l = Game.Level;
            if (l == null) return StepResult.Fail("not in a level");
            RoomDefinition def = FindRoom(s.Arg(0));
            if (def == null) return StepResult.Fail("unknown room type '" + s.Arg(0) + "'; see dump-defs");
            // a DLC room on a copy without that DLC (PC run 253, coop-dlc: TimeTunnel failed with "no unlocked item"): nothing to test here
            if (TwoPointCoop.Mod.Bridge.Defs.DlcMissing(def)) return StepResult.Skip(s.Arg(0) + " needs a DLC this copy does not have");
            bool overlap = s.Arg(1).ToLowerInvariant() == "overlap";   // anchor of the first built room: a deliberate bad request
            bool auto = s.Arg(1).ToLowerInvariant() == "auto";
            // plot=last: auto spots only inside the plot this bot bought last (a build on a just-bought plot: PC run, 0.14.49 resync)
            _autoArea = null;
            if (s.Opt("plot", "") == "last")
            {
                if (!EconomyOps.LastBoughtArea.HasValue) return StepResult.Skip("plot=last: this copy's bot has bought no plot");
                _autoArea = EconomyOps.LastBoughtArea;
            }
            bool force = overlap || s.Opt("force") == "1";              // skip the local validity checks and send the request anyway
            bool client = TwoPointCoop.Mod.Bridge.GameBridge.ClientLive;   // client: the accept becomes a request (Bridge_TransitionToNullState)
            int x = 0, z = 0, w, h;
            int wi = auto || overlap ? 2 : 3, hi = auto || overlap ? 3 : 4;
            if (overlap)
            {
                Room first = null;
                foreach (Room r in l.WorldState.AllRooms) if (r.FloorPlan != null && !r.Definition.IsHospitalOrBay && !r.Definition.IsHospitalUnbuilt) { first = r; break; }
                if (first == null) return StepResult.Fail("overlap: no built room to overlap");
                x = first.FloorPlan.Anchor.X; z = first.FloorPlan.Anchor.Y;
            }
            else if (!auto && (!int.TryParse(s.Arg(1), out x) || !int.TryParse(s.Arg(2), out z))) return StepResult.Fail("usage: build-room <type> <x> <z> <w> <h>  |  build-room <type> auto <w> <h>");
            if (!int.TryParse(s.Arg(wi), out w) || !int.TryParse(s.Arg(hi), out h)) return StepResult.Fail("usage: build-room <type> <x> <z> <w> <h>  |  build-room <type> auto <w> <h>");
            if (w < def._minSizeX || h < def._minSizeY) { int w0 = w, h0 = h; w = Math.Max(w, def._minSizeX); h = Math.Max(h, def._minSizeY); TestBot.Out("build-room: size raised from " + w0 + "x" + h0 + " to the room minimum " + w + "x" + h); }
            BuildingLogic bl = l.BuildingLogic;
            int before = Digest.TryGet("rooms", out double0) ? (int)double0 : 0;
            int money = l.FinanceManager.Balance;
            if (bl.CurrentState != BuildingLogic.State.Null) bl.TransitionToNullState(false);
            bl.TransitionToNewRoomState(def);
            try
            {
                BlueprintFloorPlan bp = bl.CurrentBlueprintFloorPlan;
                if (bp == null) return StepResult.Fail("no blueprint after TransitionToNewRoomState");
                bp.AutoFlowActive = false;
                // The greedy layout can box itself in (items placed in a corner block the next one, or leave an item
                // unreachable: ValidRoomItems=False), so retry with different scan orders; with auto, a crowded spot (a door
                // facing another room's wall) moves on to the next spot.
                string missing = null; bool laidOut = false; bool placed = false;
                for (int spot = 0; spot < (auto ? AutoSpots : 1) && !laidOut; spot++)
                {
                    if (spot > 0) { ClearBlueprintItems(bp); TestBot.Out("build-room: " + missing + " at " + x + "," + z + "; trying another spot"); }
                    placed = auto ? PlaceBlueprintAuto(l, bp, w, h, spot, out x, out z) : PlaceBlueprintAt(l, bp, x, z, w, h);
                    if (!placed && force && bp.Tiles != null) { TestBot.Out("build-room: force=1, sending an invalid blueprint at " + x + "," + z); placed = true; }
                    if (!placed) break;
                    for (int layout = 0; layout < LayoutCount && !laidOut; layout++)
                    {
                        if (layout > 0) ClearBlueprintItems(bp);
                        missing = FillRequiredItems(l, bp, w, h, layout);
                        if (missing != null) continue;
                        bp.Validate();
                        laidOut = bp.CanBeBuilt || bp.ValidRoomItems || force || !bp.ValidFloorTiles;
                        if (!laidOut) missing = "layout " + layout + " left ValidRoomItems=False";
                    }
                }
                if (!placed && missing == null && _autoArea.HasValue) { Cancel(bl); return StepResult.Skip("plot=last: no valid " + w + "x" + h + " spot on the plot just bought (still being built, or too narrow)"); }
                if (!placed && missing == null) { Cancel(bl); return StepResult.Fail("no valid " + w + "x" + h + " tiles " + (auto ? "found" : "at " + x + "," + z) + " (ValidFloorTiles=" + bp.ValidFloorTiles + " ValidRoomSize=" + bp.ValidRoomSize + ")"); }
                if (!placed) { Cancel(bl); return StepResult.Fail("could not place required item(s) at any of the first spots: " + missing); }
                if (missing != null && force) { TestBot.Out("build-room: force=1, continuing without: " + missing); missing = null; }
                // a required item locked on this copy (a DLC item the room definition itself does not flag): not something co-op can fix
                if (missing != null && missing.Contains("(no unlocked item)")) { Cancel(bl); return StepResult.Skip("required item(s) not unlocked on this copy (DLC or research): " + missing); }
                if (missing != null) { Cancel(bl); return StepResult.Fail("could not place required item(s): " + missing); }
                bp.Validate();
                if (!bp.CanBeBuilt && !force) { string why = "ValidFloorTiles=" + bp.ValidFloorTiles + " ValidRoomSize=" + bp.ValidRoomSize + " ValidRoomItems=" + bp.ValidRoomItems + " ValidRequiredItems=" + bp.ValidRequiredItems + " CanAfford=" + bp.CanAfford; Cancel(bl); return StepResult.Fail("blueprint cannot be built: " + why); }
                bl.TryAcceptRoomChanges();     // client: Bridge_TransitionToNullState sends BuildRoom and cancels locally; the room arrives with the host's replay
                if (bl.CurrentState != BuildingLogic.State.Null && force && client)
                {
                    // The game's own accept refused locally (e.g. can't afford with the mirrored balance). force=1 stands in for a client whose
                    // local view was stale: commit through the same chokepoint so the request reaches the host and the host's check is tested.
                    TestBot.Out("build-room: force=1, local accept refused (CanAfford=" + bp.CanAfford + "); committing through the intercept");
                    bl.TransitionToNullState(true);
                }
                // a message dialogue that opened with the accept (NotificationDynamicMessage on day 6 in two PC runs) superPauses the game and
                // holds the build state: answer it as a time-out would, then accept again. Clients too (run 73, coop-contest: the client's
                // build-room failed on such a message while the host's passed)
                if (bl.CurrentState != BuildingLogic.State.Null && Game.GameTime.IsSuperPaused)
                {
                    // "Sell Invalid Items?" (sell N invalid items for $X): the default choice (1) declines and the prompt returns at once,
                    // so take the first choice (sell) for that one; anything else gets its default as a time-out would
                    string title = Steps.OpenMessageTitle();
                    string answered = Steps.AnswerOpenMessage(title.IndexOf("Sell", System.StringComparison.OrdinalIgnoreCase) >= 0 ? 0 : -1);
                    if (answered != null) { TestBot.Out("build-room: answered the open message " + answered + "; accepting again"); bl.TryAcceptRoomChanges(); }
                }
                if (bl.CurrentState != BuildingLogic.State.Null)
                {
                    string popup = "";
                    try { var mb = Game.App.MessageBox; if (mb != null && mb.IsVisibleOrClosing) popup = " message box: '" + mb.TitleText + "' / '" + mb.BodyText + "'"; } catch (Exception) { }
                    try { var cur = Game.Level.Notifications == null ? null : Bridge.Refl.Get(Bridge.Refl.Get(Game.Level.Notifications, "_messagePresenter"), "_currentOpenMessage"); if (cur != null) popup += " open message: " + cur.GetType().Name; } catch (Exception) { }
                    Cancel(bl); return StepResult.Fail("accept did not leave build state (a sell-items popup?)" + popup);
                }
            }
            catch (Exception ex) { Cancel(bl); return StepResult.Fail("exception " + ex.GetType().Name + ": " + ex.Message); }
            if (client) return StepResult.Pass("request sent: " + def._type + " at " + x + "," + z + " " + w + "x" + h + (force ? " (forced)" : ""));
            int after = Digest.TryGet("rooms", out double0) ? (int)double0 : 0;
            if (after != before + 1) return StepResult.Fail("rooms " + before + " -> " + after + " (expected +1)");
            return StepResult.Pass(def._type + " at " + x + "," + z + " " + w + "x" + h + ", balance " + money + " -> " + l.FinanceManager.Balance);
        }
        static double double0;

        static void Cancel(BuildingLogic bl) { try { if (bl.CurrentState != BuildingLogic.State.Null) bl.TransitionToNullState(false); } catch (Exception) { } }

        static bool PlaceBlueprintAt(Level l, BlueprintFloorPlan bp, int x, int z, int w, int h)
        {
            var tiles = new bool[w, h];
            for (int i = 0; i < w; i++) for (int j = 0; j < h; j++) tiles[i, j] = true;
            bp.Anchor = new GridCoord(x, z);
            bp.Tiles = tiles;
            HospitalMap hm = l.WorldState.GetHospitalMapAtWorldPosition(new GridCoord(x, z));
            if (hm == null) return false;
            bp.SetHospitalMap(hm);
            bp.Validate(false, false);
            return bp.ValidFloorTiles && bp.ValidRoomSize;
        }

        /// <summary>Scan the bought hospital maps for the first anchor where a w x h blueprint is valid.</summary>
        static bool PlaceBlueprintAuto(Level l, BlueprintFloorPlan bp, int w, int h, out int ox, out int oz) { return PlaceBlueprintAuto(l, bp, w, h, 0, out ox, out oz); }

        /// <summary>The skip-th valid spot (0 = first). build-room tries later spots when a crowded one leaves no valid item layout
        /// (a door facing another room's wall).</summary>
        static bool PlaceBlueprintAuto(Level l, BlueprintFloorPlan bp, int w, int h, int skip, out int ox, out int oz)
        {
            // Two passes: first from the spot where a room of this size last went (the spots before it filled up in earlier
            // steps: in coop-suite a 5x5 GPOffice took 7-8 s of one frame), then the rest from the start.
            ox = oz = 0;
            int tries = 0, mapNo;
            long from;
            string size = w + "x" + h;
            if (!_lastBlueprint.TryGetValue(size, out from)) from = long.MinValue;
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1 && from == long.MinValue) break;
                mapNo = 0;
                foreach (HospitalMap hm in l.WorldState.HospitalMaps)
                {
                    mapNo++;
                    if (hm.Plot == null || !hm.Plot.Bought) continue;
                    for (int gx = hm.Anchor.X; gx < hm.Anchor.X + hm.Width; gx++)
                        for (int gz = hm.Anchor.Y; gz < hm.Anchor.Y + hm.Height; gz++)
                        {
                            long key = PlaceKey(mapNo, new GridCoord(gx, gz));
                            if ((pass == 0) != (key >= from)) continue;
                            if (_autoArea.HasValue && !(_autoArea.Value.IsInBounds(new GridCoord(gx, gz)) && _autoArea.Value.IsInBounds(new GridCoord(gx + w - 1, gz + h - 1)))) continue;
                            if (!MostlyIndoor(hm, gx, gz, w, h)) continue;
                            if (++tries > 600) return false;
                            if (PlaceBlueprintAt(l, bp, gx, gz, w, h)) { if (skip-- > 0) continue; ox = gx; oz = gz; _lastBlueprint[size] = key; return true; }
                        }
                }
            }
            return false;
        }

        static readonly Dictionary<string, long> _lastBlueprint = new Dictionary<string, long>();
        static GridBounds? _autoArea;   // build-room plot=last

        static bool MostlyIndoor(HospitalMap hm, int gx, int gz, int w, int h)
        {
            bool[,] ind = hm.IndoorState;
            for (int i = 0; i < w; i++)
                for (int j = 0; j < h; j++)
                {
                    int lx = gx + i - hm.Anchor.X, lz = gz + j - hm.Anchor.Y;
                    if (lx < 0 || lz < 0 || lx >= ind.GetLength(0) || lz >= ind.GetLength(1) || !ind[lx, lz]) return false;
                }
            return true;
        }

        /// <summary>Place each required item (door first) by trying tile positions and wall-edge offsets until the game's own
        /// validation marks the item valid. Returns null when all are placed, else the names that were not.</summary>
        const int LayoutCount = 4, AutoSpots = 8;

        static void ClearBlueprintItems(BlueprintFloorPlan bp)
        {
            foreach (RoomItem it in new List<RoomItem>(bp.Items))
            {
                try { bp.RemoveItem(it); } catch (Exception) { }
                try { it.Destroy(); } catch (Exception) { }
            }
        }

        /// <summary>Candidate tiles for an item, in the scan order of the given layout attempt (0 = row by row from the corner,
        /// 1 = reverse, 2 = centre outwards, 3 = checkerboard so neighbours do not wall each other in).</summary>
        static List<KeyValuePair<int, int>> TileOrder(int w, int h, int layout)
        {
            var all = new List<KeyValuePair<int, int>>();
            for (int i = 0; i < w; i++) for (int j = 0; j < h; j++) all.Add(new KeyValuePair<int, int>(i, j));
            if (layout == 1) all.Reverse();
            else if (layout == 2) all.Sort((a, b) => (Math.Abs(2 * a.Key - w + 1) + Math.Abs(2 * a.Value - h + 1)).CompareTo(Math.Abs(2 * b.Key - w + 1) + Math.Abs(2 * b.Value - h + 1)));
            else if (layout == 3) { all.Sort((a, b) => ((a.Key + a.Value) % 2).CompareTo((b.Key + b.Value) % 2)); all.Reverse(); }
            return all;
        }

        static string FillRequiredItems(Level l, BlueprintFloorPlan bp, int w, int h, int layout)
        {
            int guard = 0;
            while (bp.RequiredItems.Count > 0 && guard++ < 12)
            {
                RequiredItem req = bp.RequiredItems[0];
                List<RoomItemDefinition> valid = req.GetValidItems(l.WorldState);
                if (valid.Count == 0) return req.GroupName + " (no unlocked item)";
                bool isDoor = req.ContainsType(RoomItemDefinition.Type.Door);
                bool ok = false;
                foreach (RoomItemDefinition def in valid)
                {
                    ok = TryPlaceItem(l, bp, def, w, h, isDoor, layout);
                    if (ok) break;
                }
                if (!ok) return string.IsNullOrEmpty(req.GroupName) ? "(unnamed required item)" : req.GroupName;
            }
            return bp.RequiredItems.Count == 0 ? null : bp.RequiredItems[0].GroupName;
        }

        static bool TryPlaceItem(Level l, BlueprintFloorPlan bp, RoomItemDefinition def, int w, int h, bool edge, int layout)
        {
            Vector3[] offs = edge ? new[] { new Vector3(-1, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 0, -1), new Vector3(0, 0, 1) } : new[] { Vector3.zero };
            float[] rots = { 0f, 90f, 180f, 270f };
            foreach (var ij in TileOrder(w, h, layout))
            {
                int i = ij.Key, j = ij.Value;
                if (edge && i != 0 && j != 0 && i != w - 1 && j != h - 1) continue;      // doors sit on the room's outline
                foreach (Vector3 off in offs)
                    foreach (float rot in rots)
                    {
                        RoomItem item = new RoomItem(def, bp, l)
                        {
                            LocalPosition = GridCoord.GridCoordToWorldPosition(i, j) + off,
                            Rotation = rot
                        };
                        int req = bp.RequiredItems.Count;
                        bp.AddItem(item);
                        if (item.IsValid && bp.RequiredItems.Count < req) return true;
                        bp.RemoveItem(item);
                        try { item.Destroy(); } catch (Exception) { }
                    }
            }
            return false;
        }

        // ------------------------------------------------------------------ place an item in an existing room/corridor
        /// <summary>Mirrors CursorRoomItem.PlaceItem for a non-blueprint floor plan: new RoomItem, FloorPlan.AddItem, create visual,
        /// AddToWorld, then raise BuildEvents.OnRoomItemPurchased so FinanceManager charges. Validity comes from the game's own
        /// RoomAlgorithms.ValidateRoomItems (item.IsValid). With "auto" every free corridor tile and rotation is tried until valid.</summary>
        public static StepResult PlaceItem(StepLine s)
        {
            Level l = Game.Level;
            if (l == null) return StepResult.Fail("not in a level");
            // "racoon-bin": the bin a raccoon attack raids (its config's BinItems), so a forced attack has something to raid
            RoomItemDefinition def = s.Arg(0) == "any" ? null : s.Arg(0) == "racoon-bin" ? GapOps.RacoonBinDef() : s.Arg(0) == "trainee-desk" ? GapOps.TraineeDeskDef() : s.Arg(0) == "generator" ? GapOps.GeneratorDef() : FindItem(s.Arg(0));
            if (def == null && s.Arg(0) == "generator") return StepResult.Skip("no electricity-generating item available on this copy");
            string inRoom = s.Opt("in", "");
            string swapped = "";
            if (inRoom.Length > 0)
            {
                // an item the room does not take ("Invalid item for room": a Bench in Toilets) or "any": the room's own pick, a
                // plant or a bin when it takes one, else its cheapest item, so the pair still has something to place
                Room tr = ActionOps.FindBuiltRoom(l, inRoom, (int)s.OptNum("room-n", 0));
                if (tr != null && (def == null || !def.CanBePlacedIn(tr.Definition._type)))
                {
                    var ok = TwoPointCoop.Mod.Bridge.Defs.All(typeof(RoomItemDefinition)).OfType<RoomItemDefinition>()
                        .Where(d => d.GetCost() > 0 && !TwoPointCoop.Mod.Bridge.Defs.DlcMissing(d) && !TwoPointCoop.Mod.Bridge.Defs.Unavailable(d) && FloorItem(d) && d.CanBePlacedIn(tr.Definition._type) && d.CanBePlacedInRoomTypes != null && d.CanBePlacedInRoomTypes.Contains(tr.Definition._type)).ToList();
                    if (ok.Count == 0) ok = TwoPointCoop.Mod.Bridge.Defs.All(typeof(RoomItemDefinition)).OfType<RoomItemDefinition>().Where(d => d.GetCost() > 0 && !TwoPointCoop.Mod.Bridge.Defs.DlcMissing(d) && !TwoPointCoop.Mod.Bridge.Defs.Unavailable(d) && FloorItem(d) && d.CanBePlacedIn(tr.Definition._type)).ToList();
                    RoomItemDefinition alt = ok.Where(d => SafeName(d).IndexOf("Plant", StringComparison.OrdinalIgnoreCase) >= 0).OrderBy(d => d.GetCost()).FirstOrDefault()
                        ?? ok.Where(d => SafeName(d).IndexOf("Bin", StringComparison.OrdinalIgnoreCase) >= 0).OrderBy(d => d.GetCost()).FirstOrDefault()
                        ?? ok.OrderBy(d => d.GetCost()).FirstOrDefault();
                    if (alt != null) { swapped = " (" + (def == null ? "any" : SafeName(def)) + " is not for " + inRoom + ")"; def = alt; }
                }
            }
            if (def == null) return StepResult.Fail("unknown item '" + s.Arg(0) + "'" + CloseItemMatches(s.Arg(0)) + "; see dump-defs");
            int before = l.FinanceManager.Balance;
            int x, z, rot;
            if (inRoom.Length > 0 && s.Arg(1).ToLowerInvariant() == "auto")
            {
                // inside a built room (interaction pairs: place in a room the other player deletes or edits): each floor tile, 4 rotations
                Room target = ActionOps.FindBuiltRoom(l, inRoom, (int)s.OptNum("room-n", 0));
                if (target == null) return StepResult.Fail("no built room of type '" + inRoom + "' to place in");
                FloorPlan tfp = target.FloorPlan; string whyIn = "no tile";
                int ax = tfp.Anchor.X, ay = tfp.Anchor.Y, tries = 0;
                for (int dx = 0; dx < tfp.Width(); dx++)
                    for (int dz = 0; dz < tfp.Height(); dz++)
                        for (int k = 0; k < 4; k++)
                        {
                            tries++;
                            RoomItem placed = TryPlaceItem(l, target, def, ax + dx, ay + dz, 90 * k, out whyIn);
                            if (placed == null && whyIn != null && whyIn.StartsWith("refused"))
                            {
                                string ex = s.Opt("expect").ToLowerInvariant();
                                if (ex == "refused" || ex == "either") return StepResult.Pass(SafeName(def) + " in " + inRoom + " " + whyIn);
                                return StepResult.Fail(SafeName(def) + " in " + inRoom + " " + whyIn);
                            }
                            if (placed != null && s.Opt("expect").ToLowerInvariant() == "refused")
                                return StepResult.Fail(SafeName(def) + " placed in " + inRoom + " although expect=refused (no edit lock held?)");
                            if (placed != null) return StepResult.Pass(SafeName(def) + swapped + " in " + inRoom + " at " + (ax + dx) + "," + (ay + dz) + " (" + tries + " tries), balance " + before + " -> " + l.FinanceManager.Balance);
                        }
                return StepResult.Fail("no valid placement for '" + SafeName(def) + "' inside " + inRoom + " after " + tries + " tries; last: " + whyIn);
            }
            if (s.Arg(1).ToLowerInvariant() == "auto")
            {
                int rot0 = 0;
                int.TryParse(s.Arg(2), out rot0);
                int tries = 0; string lastWhy = "no free corridor tile";
                // Every free corridor tile in scan order, started at the tile of this item's last placement: the tiles before it
                // filled up in earlier steps (in coop-suite a Reception took 200+ tries and 7-9 s of one frame each time). Wraps round.
                var cands = new List<KeyValuePair<HospitalMap, GridCoord>>();
                var hms = new List<HospitalMap>();
                foreach (HospitalMap hm in l.WorldState.HospitalMaps)
                {
                    if (hm.Room == null || hm.Plot == null || !hm.Plot.Bought) continue;
                    hms.Add(hm);
                    foreach (GridCoord g in FreeCorridorTiles(l, hm)) cands.Add(new KeyValuePair<HospitalMap, GridCoord>(hm, g));
                }
                int start = 0;
                long last;
                if (_lastPlaced.TryGetValue(SafeName(def), out last))
                    for (int i = 0; i < cands.Count; i++)
                        if (PlaceKey(hms.IndexOf(cands[i].Key), cands[i].Value) >= last) { start = i; break; }
                for (int n = 0; n < cands.Count; n++)
                {
                    var c = cands[(start + n) % cands.Count];
                    GridCoord g = c.Value;
                    for (int k = 0; k < 4; k++)
                    {
                        if (++tries > 4000) return StepResult.Fail("gave up after " + tries + " placements; last: " + lastWhy);
                        int r = (rot0 + 90 * k) % 360;
                        RoomItem placed = TryPlaceItem(l, c.Key.Room, def, g.X, g.Y, r, out lastWhy);
                        if (placed != null)
                        {
                            _lastPlaced[SafeName(def)] = PlaceKey(hms.IndexOf(c.Key), g);
                            return StepResult.Pass(SafeName(def) + " in corridor at " + g.X + "," + g.Y + " rot " + r + " (" + tries + " tries), balance " + before + " -> " + l.FinanceManager.Balance);
                        }
                    }
                }
                return StepResult.Fail("no valid free corridor placement for '" + SafeName(def) + "' after " + tries + " tries; last: " + lastWhy);
            }
            if (!int.TryParse(s.Arg(1), out x) || !int.TryParse(s.Arg(2), out z)) return StepResult.Fail("usage: place-item <item> <x> <z> <rot>  |  place-item <item> auto [rot]");
            int.TryParse(s.Arg(3), out rot);
            Room room = l.WorldState.GetRoomAtWorldCoord(new GridCoord(x, z), true, false);
            if (room == null) return StepResult.Fail("no room or corridor at " + x + "," + z);
            string why;
            RoomItem item = TryPlaceItem(l, room, def, x, z, rot, out why);
            if (item == null) return StepResult.Fail("item invalid at " + x + "," + z + ": " + why);
            return StepResult.Pass(SafeName(def) + " in " + room.Definition._type + " at " + x + "," + z + ", balance " + before + " -> " + l.FinanceManager.Balance);
        }

        /// <summary>Adds the item, validates it with the game's own check, and either commits (purchase events) or rolls back.</summary>
        /// <summary>An ordinary floor item (not a door, window, serving hatch or wall-only fitting): what "place in a room" can put on a tile.</summary>
        static bool FloorItem(RoomItemDefinition d)
        {
            if (d == null || d.OccupyWallOnly || d.PlaceOnWall) return false;
            var t = d.ItemType;
            return t != RoomItemDefinition.Type.Door && t != RoomItemDefinition.Type.Window && t != RoomItemDefinition.Type.ServingHatch
                && t != RoomItemDefinition.Type.DEPRECATED_WholeWallDoor && t != RoomItemDefinition.Type.Landscape;
        }

        static RoomItem TryPlaceItem(Level l, Room room, RoomItemDefinition def, int x, int z, int rot, out string why)
        {
            FloorPlan fp = room.FloorPlan;
            var item = new RoomItem(def, fp, l) { WorldPosition = GridCoord.GridCoordToWorldPosition(x, z), Rotation = rot };
            fp.AddItem(item);
            try
            {
                if (room.FloorPlanVisual != null) room.FloorPlanVisual.CreateRoomItems();
                item.AddToWorld(true);
                RoomAlgorithms.ValidateRoomItems(ItemValidateMode.Set, item.MapTileBound, fp, l.WorldState, null, null);
                if (item.IsValid && TwoPointCoop.Mod.Bridge.GameBridge.ClientLive)
                {
                    // client: ask the host (as Bridge_PlaceItem does for the cursor), keep nothing locally; the replay brings the item
                    bool sent = TwoPointCoop.Mod.Bridge.GameBridge.RequestPlaceItem(fp, item);
                    why = sent ? null : "request not sent (floor plan owner has no NetId?)";
                    try { item.RemoveFromWorld(true); } catch (Exception) { }
                    try { fp.RemoveItem(item); } catch (Exception) { }
                    try { if (room.FloorPlanVisual != null) room.FloorPlanVisual.CreateRoomItems(); } catch (Exception) { }
                    try { item.Destroy(); } catch (Exception) { }
                    return sent ? item : null;
                }
                if (item.IsValid && TwoPointCoop.Mod.Bridge.GameBridge.HostPlacementBlocked(fp, item))
                    why = "refused: a client is editing that room (edit lock)";
                else if (item.IsValid)
                {
                    item.HasBeenPurchased = true;
                    l.BuildEvents.OnRoomItemPurchased.InvokeSafe(item);
                    l.BuildEvents.OnRoomItemPlaced.InvokeSafe(item, fp);
                    TwoPointCoop.Mod.Bridge.GameBridge.NotifyItemPlaced(item, fp);   // the bot bypasses CursorRoomItem.PlaceItem, so tell the session
                    why = null;
                    return item;
                }
                else why = item.InvalidReasonDebug;
            }
            catch (Exception ex) { why = ex.GetType().Name + ": " + ex.Message; }
            try { item.RemoveFromWorld(true); } catch (Exception) { }
            try { fp.RemoveItem(item); } catch (Exception) { }
            try { if (room.FloorPlanVisual != null) room.FloorPlanVisual.CreateRoomItems(); } catch (Exception) { }
            try { item.Destroy(); } catch (Exception) { }
            return null;
        }

        /// <summary>Corridor tiles of a hospital plot: inside the plot's floor plan, not inside a built room, no item there.
        /// FloorPlan.GetItemsAtCoord returns null (not an empty list) for an untouched tile, which was the old NullReferenceException.</summary>
        static readonly Dictionary<string, long> _lastPlaced = new Dictionary<string, long>();
        static long PlaceKey(int map, GridCoord g) { return ((long)map << 40) + ((long)(g.X + 100000) << 20) + (g.Y + 100000); }

        static IEnumerable<GridCoord> FreeCorridorTiles(Level l, HospitalMap hm)
        {
            FloorPlan fp = hm.Room.FloorPlan;
            if (fp == null) yield break;
            for (int i = 0; i < fp.Width(); i++)
                for (int j = 0; j < fp.Height(); j++)
                {
                    if (!fp[i, j]) continue;
                    GridCoord g = fp.Anchor + new GridCoord(i, j);
                    if (l.WorldState.GetRoomAtWorldCoord(g, false, false) != null) continue;
                    List<RoomItem> here = fp.GetItemsAtCoord(new GridCoord(i, j));
                    if (here != null && here.Count > 0) continue;
                    yield return g;
                }
        }

        static string CloseItemMatches(string key)
        {
            Level l = Game.Level; if (l == null) return "";
            string want = key.Replace('_', ' ').ToLowerInvariant();
            var scored = new List<KeyValuePair<int, string>>();
            foreach (var si in l.Metagame.RoomItemDatabase.Instance.RoomItems)
            {
                RoomItemDefinition d = si.Instance; if (d == null || d.ItemDeprecated) continue;
                string nm = SafeName(d), low = nm.ToLowerInvariant();
                int score = Edit(want, low);
                if (low.Contains(want) || want.Contains(low)) score = Math.Min(score, 1);
                foreach (string tok in want.Split(' ')) if (tok.Length > 2 && low.Contains(tok)) score = Math.Min(score, 2);
                scored.Add(new KeyValuePair<int, string>(score, nm + " (id " + AssetId(si) + ")"));
            }
            scored.Sort((p, q) => p.Key.CompareTo(q.Key));
            var sb = new StringBuilder(" (did you mean: ");
            for (int i = 0; i < Math.Min(5, scored.Count); i++) sb.Append(i > 0 ? ", " : "").Append('"').Append(scored[i].Value).Append('"');
            return sb.Append(')').ToString();
        }

        static int Edit(string a, string b)
        {
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
                for (int j = 1; j <= b.Length; j++)
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            return d[a.Length, b.Length];
        }

        // ------------------------------------------------------------------ sell item / fire staff
        /// <summary>Sells an item the way BuildingLogic does for removed items: OnRoomItemSold (finance refund) then OnRoomItemDestroy
        /// (BuildEvents.RoomItemDestroy removes it from the floor plan and world). [IL]</summary>
        /// <summary>The placed, purchased item of a type with the lowest NetId (pick=lowest): the same item on every copy (coop-races: the
        /// client moved one bench while the host sold another).</summary>
        public static RoomItem FindPlacedLowest(Level l, string name, out string why)
        {
            why = null;
            RoomItemDefinition def = FindItem(name);
            if (def == null) { why = "unknown item '" + name + "'"; return null; }
            RoomItem best = null; int bestId = int.MaxValue; var b = TwoPointCoop.Mod.Bridge.GameBridge.Instance;
            foreach (Room r in l.WorldState.AllRooms)
            {
                if (r.FloorPlan == null || r.FloorPlan is BlueprintFloorPlan) continue;
                foreach (RoomItem it in r.FloorPlan.Items)
                {
                    if (it.Definition != def || !it.HasBeenPurchased) continue;
                    int id = b == null ? 0 : b.Ids.IdOf(it);
                    if (id > 0 && id < bestId) { best = it; bestId = id; }
                }
            }
            if (best == null) why = "no placed '" + SafeName(def) + "' with a NetId";
            return best;
        }

        public static StepResult SellItem(StepLine s)
        {
            Level l = Game.Level;
            if (l == null) return StepResult.Fail("not in a level");
            RoomItemDefinition def = FindItem(s.Arg(0));
            if (def == null) return StepResult.Fail("unknown item '" + s.Arg(0) + "'" + CloseItemMatches(s.Arg(0)));
            RoomItem only = null;
            if (s.Opt("pick") == "lowest") { string why; only = FindPlacedLowest(l, s.Arg(0), out why); if (only == null) return StepResult.Fail(why); }
            foreach (Room r in l.WorldState.AllRooms)
            {
                if (r.FloorPlan == null) continue;
                foreach (RoomItem it in new List<RoomItem>(r.FloorPlan.Items))
                {
                    if (it.Definition != def || !it.HasBeenPurchased) continue;
                    if (only != null && !ReferenceEquals(it, only)) continue;
                    int before = l.FinanceManager.Balance, n0 = r.FloorPlan.Items.Count;
                    // the cursor's delete-object event: BuildEvents.CursorDeleteObject sells; Bridge_CursorDeleteObject sends it on a client
                    // (host: raises SellItem done=1 so the clients remove it too; the old direct OnRoomItemSold calls never reached them)
                    l.BuildEvents.OnCursorDeleteObject.InvokeSafe(it);
                    if (TwoPointCoop.Mod.Bridge.GameBridge.ClientLive) return StepResult.Pass("request sent: sell " + SafeName(def) + " from " + r.Definition._type);
                    if (r.FloorPlan != null && r.FloorPlan.Items.Contains(it)) return StepResult.Skip(SafeName(def) + " not sold: the sale was blocked (another player is moving or editing it)");
                    return StepResult.Pass(SafeName(def) + " sold from " + r.Definition._type + ", items " + n0 + " -> " + r.FloorPlan.Items.Count + ", balance " + before + " -> " + l.FinanceManager.Balance);
                }
            }
            return StepResult.Fail("no placed '" + SafeName(def) + "' to sell");
        }

        /// <summary>Fires the first staff member (optionally of one type) by raising CharacterEvents.OnStaffFired, as the inspector's
        /// Fire confirmation does; CharacterEvents handles it by calling Staff.Fire(). [IL]</summary>
        public static StepResult FireStaff(StepLine s)
        {
            Level l = Game.Level;
            if (l == null) return StepResult.Fail("not in a level");
            string want = s.Arg(0).Length > 0 ? MapStaff(s.Arg(0)) : null;
            foreach (Staff st in new List<Staff>(l.CharacterManager.StaffMembers))
            {
                if (want != null && !string.Equals(st.Definition._type.ToString(), want, StringComparison.OrdinalIgnoreCase)) continue;
                // S39-F1: not someone already walking out (an earlier fire or a resignation); the pick kept firing the same janitor
                if (TwoPointCoop.Mod.Bridge.GameBridge.IsLeaving(st)) continue;
                int n0 = l.CharacterManager.StaffMembers.Count;
                if (TwoPointCoop.Mod.Bridge.GameBridge.ClientLive)
                    return TwoPointCoop.Mod.Bridge.GameBridge.RequestFire(st) ? StepResult.Pass("request sent: fire " + st.Definition._type) : StepResult.Fail("fire request not sent (staff has no NetId)");
                l.CharacterEvents.OnStaffFired.InvokeSafe(st);
                return StepResult.Pass(st.Definition._type + " fired, staff " + n0 + " -> " + l.CharacterManager.StaffMembers.Count + " (leaves after walking out)");
            }
            return StepResult.Fail("no staff member" + (want != null ? " of type " + want : "") + " to fire");
        }

        /// <summary>Raises HospitalEvents.OnHospitalOpened as the OpenHospital console command and the level script action do: CharacterManager
        /// then lets patients spawn (clears its stop flag) and spawns the first one at once. [IL] CharacterManager.OnHospitalOpened</summary>
        public static StepResult OpenHospital(StepLine s)
        {
            Level l = Game.Level;
            if (l == null) return StepResult.Fail("not in a level");
            l.HospitalEvents.OnHospitalOpened.InvokeSafe();
            return StepResult.Pass("OnHospitalOpened raised");
        }

        public static Room HospitalRoom(Level l)
        {
            foreach (HospitalMap hm in l.WorldState.HospitalMaps) if (hm.Room != null && hm.Plot != null && hm.Plot.Bought) return hm.Room;
            return null;
        }

        /// <summary>Host only, test speed-up: brings the pool's next-applicant timer to its end, so the game's own
        /// JobApplicantPool.Update adds an applicant on its next tick (AddApplicant and OnJobApplicantAdded, as in play) instead of
        /// the bot waiting 20 s or more of game time. [IL: Update adds one when _nextApplicantTimeElapsed &gt;= _nextApplicantTime.]</summary>
        internal static void NudgeApplicant(JobApplicantPool pool)
        {
            try
            {
                var fTime = HarmonyLib.AccessTools.Field(typeof(JobApplicantPool), "_nextApplicantTime");
                var fElapsed = HarmonyLib.AccessTools.Field(typeof(JobApplicantPool), "_nextApplicantTimeElapsed");
                float next = (float)fTime.GetValue(pool), elapsed = (float)fElapsed.GetValue(pool);
                if (next > 0f && elapsed < next) fElapsed.SetValue(pool, next);
            }
            catch (Exception) { /* falls back to waiting at speed 3 */ }
        }

        // ------------------------------------------------------------------ hire
        /// <summary>Takes the first applicant from the real pool (waits for one), removes it, SpawnStaff, then raises
        /// OnStaffDrop and OnStaffHired as CursorStaffHeld / Level.SpawnStaffMember do, so FinanceManager charges the fee. [IL].</summary>
        public static StepResult Hire(StepCtx c)
        {
            Level l = Game.Level;
            if (l == null) return StepResult.Fail("not in a level");
            StaffDefinition.Type type;
            try { type = (StaffDefinition.Type)Enum.Parse(typeof(StaffDefinition.Type), MapStaff(c.Line.Arg(0)), true); }
            catch (Exception) { return StepResult.Fail("unknown staff type '" + c.Line.Arg(0) + "' (Doctor, Nurse, Assistant (=receptionist), Janitor)"); }
            JobApplicantPool pool = l.JobApplicantManager.GetJobApplicantPool(type);
            // a client cannot fill the pool (it fills on the host's clock): with wait= (random-actions sub-steps) give up at once
            // instead of holding the block for the whole step timeout (Sweep 24 S24-T1)
            if (pool.Applicants.Count == 0 && TwoPointCoop.Mod.Bridge.GameBridge.ClientLive && c.Line.Opts.ContainsKey("wait")) return Steps.Waiting(c.Line, "no " + type + " applicant");
            if (pool.Applicants.Count == 0)
            {
                // the pool fills over game time (30-45 s of real time at normal speed in PC runs): the host runs the clock at the
                // fastest speed until an applicant comes, then puts the speed back (fast=0 keeps the clock as it is; clients follow
                // the host's speed). The timeout applies.
                if (!TwoPointCoop.Mod.Bridge.GameBridge.ClientLive && c.Line.Opt("fast") != "0" && !c.State.ContainsKey("speed0"))
                {
                    GameTime gt = Game.GameTime;
                    c.State["speed0"] = gt.TimeScaleIndex; c.State["paused0"] = gt.IsPausedByUser;
                    gt.IsPausedByUser = false; gt.TimeScaleIndex = 3;   // clamped by the game
                }
                if (!TwoPointCoop.Mod.Bridge.GameBridge.ClientLive && c.Line.Opt("fast") != "0") NudgeApplicant(pool);
                c.Note = "waiting for a " + type + " applicant (the pool fills over game time)";
                return StepResult.Pending;
            }
            if (c.State.ContainsKey("speed0"))
            {
                GameTime gt = Game.GameTime;
                gt.TimeScaleIndex = c.Get<int>("speed0"); gt.IsPausedByUser = c.Get<bool>("paused0");
                c.State.Remove("speed0");
            }
            JobApplicant app = pool.Applicants[0];
            if (TwoPointCoop.Mod.Bridge.GameBridge.ClientLive)
            {
                // client: the event the hire button raises; Bridge_HireStart turns it into a HireStaff request (staff appears at the entrance)
                if (c.Line.Opt("force") != "1" && !l.FinanceManager.CanAfford(app.RecruitmentFee)) return StepResult.Fail("cannot afford fee " + app.RecruitmentFee);
                l.CharacterEvents.OnStaffHireEvent(app);
                return StepResult.Pass("request sent: hire " + type + " (fee " + app.RecruitmentFee + ")");
            }
            if (!l.FinanceManager.CanAfford(app.RecruitmentFee)) return StepResult.Fail("cannot afford fee " + app.RecruitmentFee);
            Room room = null;
            string roomKey = c.Line.Opt("room");
            if (roomKey.Length > 0)
                foreach (Room r in l.WorldState.AllRooms) if (string.Equals(r.Definition._type.ToString(), roomKey, StringComparison.OrdinalIgnoreCase)) { room = r; break; }
            if (room == null) room = HospitalRoom(l);
            if (room == null) return StepResult.Fail("no room to drop the staff member into");
            int before = l.FinanceManager.Balance, n0 = l.CharacterManager.StaffMembers.Count;
            SpawnHire(l, pool, app, room);
            int closed = CloseTrainingMenus();
            return StepResult.Pass(type + " into " + room.Definition._type + (closed > 0 ? " (closed the training menu it opened)" : "") + ", staff " + n0 + " -> " + l.CharacterManager.StaffMembers.Count + ", balance " + before + " -> " + l.FinanceManager.Balance);
        }

        internal static void SpawnHire(Level l, JobApplicantPool pool, JobApplicant app, Room room)
        {
            pool.RemoveApplicant(app);
            Vector3 pos = RoomAlgorithms.GetRandomSpawnPositionForCharacter(room.FloorPlan);
            Staff staff = l.CharacterManager.SpawnStaff(app, pos, false);
            l.CharacterEvents.OnStaffDrop.InvokeSafe(staff, room, true);
            l.CharacterEvents.OnStaffHired.InvokeSafe(staff, app, app.RecruitmentFee);
        }

        /// <summary>Dropping staff into a training room opens the training menu, which pauses the game (pausedByMenu) until someone closes it:
        /// nobody does in a bot run (PC run, coop-random-long -Net bad-link: the host's clock stood still for 10 minutes). Closes any open one.</summary>
        internal static int CloseTrainingMenus()
        {
            int n = 0;
            try
            {
                foreach (TrainingMenu m in Resources.FindObjectsOfTypeAll<TrainingMenu>())
                    if (m != null && m.gameObject.activeInHierarchy) { m.CloseMenu(); n++; }
            }
            catch (Exception ex) { TestBot.Out("close training menu: " + ex.GetType().Name); }
            return n;
        }

        internal static string MapStaff(string s)
        {
            switch (s.ToLowerInvariant()) { case "receptionist": return "Assistant"; case "gp": return "Doctor"; case "cleaner": return "Janitor"; }
            return s;
        }
    }
}
