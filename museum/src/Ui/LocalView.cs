extern alias unitycore;
using System;
using System.Collections.Generic;
using TPS.Core;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using PlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;
using Vector3 = unitycore::UnityEngine.Vector3;

namespace TpmCoop.Ui
{
    /// <summary>This player's own view of the museum, through the game's own objects and without a hook: the spot under the pointer, what
    /// they hold and do, moving the camera, the names of things for the "who did what" list, and keeping the game's keys quiet while a
    /// co-op text box is typed in. Every call into the game sits in a method of its own behind a try: one that is missing in some game
    /// version takes that one feature with it and nothing else.</summary>
    public static class LocalView
    {
        const double PollSeconds = 0.5;
        static readonly PresenceTracker Tracker = new PresenceTracker();
        static double _nextPoll;
        static string _held = "";
        static long _room;   // the room open in build mode (host id)
        static readonly HashSet<string> _said = new HashSet<string>();

        static void Once(string what, Exception ex) { if (_said.Add(what)) CoopPlugin.Error("coop view: " + what, ex); }

        // ---- where the pointer is

        /// <summary>The spot in the museum under this player's pointer.</summary>
        public static bool Pointer(out float x, out float y, out float z)
        {
            x = y = z = 0;
            try { return PointerCore(out x, out y, out z) && PingBoard.Valid(x, y, z); } catch (Exception ex) { Once("pointer", ex); return false; }
        }
        static bool PointerCore(out float x, out float y, out float z)
        {
            x = y = z = 0;
            var b = MuseumBridge.Instance;
            if (b == null || !b.InLevel) return false;
            var cm = CursorManager.Instance;
            if (cm == null) return false;
            Vector3 w = cm.WorldPosition;
            x = w.x; y = w.y; z = w.z;
            return true;
        }

        /// <summary>For IGameBridge.LocalCursor: spot, what is held, what the player does.</summary>
        public static void Fill(PlayerInfo p)
        {
            float x, y, z;
            if (Pointer(out x, out y, out z)) { p.CursorX = x; p.CursorY = y; p.CursorZ = z; }
            p.Held = _held; p.Doing = Tracker.Current(Runner.Now); p.EditRoom = _room;
        }

        // ---- camera

        /// <summary>Glides this player's camera to a spot. Only the view changes. False when there is no level camera.</summary>
        public static bool LookAt(float x, float y, float z)
        {
            if (!PingBoard.Valid(x, y, z)) return false;
            try { return LookAtCore(new Vector3(x, y, z)); } catch (Exception ex) { Once("camera", ex); return false; }
        }
        static bool LookAtCore(Vector3 to)
        {
            var b = MuseumBridge.Instance;
            var cm = CursorManager.Instance;
            var cam = b == null || !b.InLevel || cm == null ? null : cm._cameraLogic;
            if (cam == null) return false;
            var mode = cm._mode;
            if (mode != null && (mode.TryCast<CursorModeInCutscene>() != null || mode.TryCast<CursorModePhotoMode>() != null)) return false;
            cam.TrackObject(null);   // the game follows a selected guest or staff member: let go first
            cam.SetFocalPoint(to, false, 0f);
            return true;
        }

        // ---- what this player does

        /// <summary>Every frame while a session runs.</summary>
        public static void Tick(bool input)
        {
            double now = Runner.Now;
            if (input) Tracker.Input(now);
            if (now < _nextPoll) return;
            _nextPoll = now + PollSeconds;
            string text = "", held = "";
            _room = 0;
            try { Read(out text, out held); } catch (Exception ex) { Once("activity", ex); }
            _held = HeldText.Clean(held);
            Tracker.Report(text);
        }

        public static void Reset() { Tracker.Reset(); _nextPoll = 0; _held = ""; _room = 0; }

        static void Read(out string text, out string held)
        {
            text = held = "";
            var b = MuseumBridge.Instance;
            if (b == null || !b.InLevel) return;
            var cm = CursorManager.Instance;
            var im = cm == null ? null : cm.InputManager;
            if (im != null && im.IsFullscreenMenuActive) { text = "in a menu"; return; }
            var m = cm == null ? null : cm._mode;
            if (m == null) return;
            var build = m.TryCast<CursorModeRoomBuild>();
            if (build != null)
            {
                bool edit = build._editMode == CursorModeRoomBuild.EditMode.EditBuilding || build._editMode == CursorModeRoomBuild.EditMode.EditRenovation;
                if (edit) _room = WorldSpots.Edited(build);
                text = PresenceText.Of(edit ? PresenceKind.EditRoom : PresenceKind.BuildRoom, Name(build.RoomDefinition));
                return;
            }
            var item = m.TryCast<CursorModePlaceItem>();
            if (item != null)
            {
                held = Name(item._definition);
                text = PresenceText.Of(item._editMode == CursorModePlaceItem.EditMode.Existing ? PresenceKind.MoveItem : PresenceKind.PlaceItem, held);
                return;
            }
            var proc = m.TryCast<CursorModePlaceProceduralItem>();
            if (proc != null) { held = Name(proc._definition); text = PresenceText.Of(PresenceKind.PlaceItem, held); return; }
            var who = m.TryCast<CursorModePlaceCharacter>();
            if (who != null) { held = who.Character == null ? "" : Known(who.Character.DisplayName); text = PresenceText.Of(PresenceKind.Carry, held); return; }
            string words;
            if (Modes.TryGetValue(m.GetIl2CppType().Name, out words)) text = words;
        }

        static readonly Dictionary<string, string> Modes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "CursorModeRoomMove", "moving a room" }, { "CursorModeStaffZone", "drawing a staff zone" }, { "CursorModeTrackRide", "building a ride track" },
            { "CursorModeWallpaper", "decorating walls" }, { "CursorModeFloorTiles", "decorating floors" }, { "CursorModeLandscaping", "landscaping" },
            { "CursorModeQueueBuild", "drawing a queue" }, { "CursorModeSelectTourExhibit", "planning a tour" }, { "CursorModePhotoMode", "taking photos" },
            { "CursorModeInCutscene", "watching a cutscene" },
        };

        // ---- names for the feed

        static string Known(string n) { return ActivityText.IsMissing(n) ? "" : n; }
        static string Name(GameItemDefinition d) { return d == null ? "" : Known(d.DisplayName); }
        static string Name(RoomDefinition d) { return d == null ? "" : Known(d.DisplayName); }

        /// <summary>The game's own name of what an action is about, or null. Only what is quick to look up: rooms, items and people by their
        /// id, and the room and item definitions the action itself has just used.</summary>
        public static string Noun(PlayerAction a) { try { return NounCore(a); } catch (Exception ex) { Once("names", ex); return null; } }

        static string NounCore(PlayerAction a)
        {
            if ((a.Kind == ActionKind.BuildRoom || a.Kind == ActionKind.EditRoom) && a.Blob != null)
            {
                var plan = RoomPlan.Read(a.Blob);
                return plan == null || plan.RoomDef == 0 ? null : Name(GameIds.Def<RoomDefinition>(plan.RoomDef));
            }
            if (a.Kind == ActionKind.PlaceItem) return Name(GameIds.Def<GameItemDefinition>(L(a, "def")));
            long id = L(a, "staff"); if (id == 0) id = L(a, "who");
            if (id != 0) { var c = GameIds.Character(id); return c == null ? null : Known(c.DisplayName); }
            id = L(a, "item");
            if (id != 0) { var i = GameIds.Item(id); return i == null ? null : Known(i.DisplayName); }
            id = L(a, "room");
            if (id != 0 && a.Kind != ActionKind.StartCampaign && a.Kind != ActionKind.AssignResearch)   // there the room is only where it is done
            {
                string op = a.Get("op") ?? "";
                if (op.StartsWith("workshop.", StringComparison.Ordinal) || op.StartsWith("lecture.", StringComparison.Ordinal) || op.StartsWith("cafe.", StringComparison.Ordinal) || op == "vet.send") return null;
                var r = GameIds.Room(id); return r == null ? null : Known(r.DisplayName);
            }
            return null;
        }

        static long L(PlayerAction a, string key) { long v; return long.TryParse(a.Get(key) ?? "", System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : 0; }

        // ---- the game's keyboard

        static bool _blocked;
        /// <summary>For the test bot: held here, or (once the player is done typing) still held in the game although none of its boxes is in use.</summary>
        public static bool HoldingKeys { get { if (_blocked) return true; try { return EditingCore(); } catch (Exception) { return false; } } }
        /// <summary>Where the game's camera looks.</summary>
        public static Vector3 CameraSpot() { return AudioAmbienceManager.GetCameraFocalPoint(); }

        /// <summary>True while the player types in one of the game's own text boxes (a name). Not meaningful while we hold the keys.</summary>
        public static bool GameEditingText() { if (_blocked) return false; try { return EditingCore(); } catch (Exception ex) { Once("game text box", ex); return false; } }
        static bool EditingCore() { var app = GameApp.Instance; var im = app == null ? null : app.InputManager; return im != null && im.IsEditingText(); }

        /// <summary>Tells the game a text is being edited, as its own text boxes do, so its keys do nothing while the player types here.</summary>
        public static void HoldGameKeys(bool on)
        {
            if (on == _blocked) return;
            _blocked = on;
            try
            {
                if (on)
                {
                    _wasEditing = EditingCore(); _ownAnswer = true;
                    if (!_wasEditing) Take();   // else the game holds them itself: asking twice could lose its list of what to switch back on
                }
                else if (!_ownAnswer || !EditingCore()) HoldCore(false);   // a text box of the game is in use: its keys stay held, and the game gives them back
            }
            catch (Exception ex) { Once("game keys", ex); }
        }
        static bool _ownAnswer, _wasEditing;

        /// <summary>Once per frame: a text box of the game that closes while the player types here gave the keys back; take them again.</summary>
        public static void KeepGameKeys()
        {
            if (!_blocked) return;
            try { EatEsc(); } catch (Exception ex) { Once("game Esc", ex); }
            if (!_ownAnswer) return;
            try { bool now = EditingCore(); if (_wasEditing && !now) Take(); _wasEditing = _ownAnswer && now; } catch (Exception ex) { Once("game keys", ex); }
        }
        /// <summary>The game's own answer is only of use while our call does not change it (else it would never read false again).</summary>
        static void Take() { HoldCore(true); _ownAnswer = !EditingCore(); }
        /// <summary>The Esc that ends typing here is read apart from the other keys: it must not open the game's menu as well.</summary>
        static void EatEsc() { var app = GameApp.Instance; var im = app == null ? null : app.InputManager; if (im != null) im.ConsumeEscapeKeyJustPressed(); }
        static void HoldCore(bool on) { var app = GameApp.Instance; if (app != null) app.OnEditingTextChanged(on); }

        /// <summary>Lower-case names of the keyboard keys the game's own controls use; empty when they cannot be read.</summary>
        public static HashSet<string> UsedKeys() { try { return UsedCore(); } catch (Exception ex) { Once("game key list", ex); return new HashSet<string>(); } }
        static HashSet<string> UsedCore()
        {
            var app = GameApp.Instance; var ia = app == null ? null : app.InputActions; var asset = ia == null ? null : ia.asset;
            return GameKeys.FromJson(asset == null ? null : asset.ToJson());
        }
    }
}
