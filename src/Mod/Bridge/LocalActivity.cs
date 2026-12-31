using System;
using System.Collections.Generic;
using TH20;
using TwoPointCoop.Core.Coop;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    /// <summary>What this player is doing now, for the other players' lists ("editing the GP's Office", "in the staff menu", "away").
    /// Read-only: looks at the cursor mode, the building state and the open menus twice a second; no hooks. Words and the away rule are
    /// in Core (Presence.cs).</summary>
    internal static class LocalActivity
    {
        const float PollSeconds = 0.5f;
        static readonly PresenceTracker Tracker = new PresenceTracker();
        static float _nextPoll;
        static Vector3 _mouse;

        // menus the player opens on purpose, by class name; the ones that are always on screen (time bar, inbox icons, inspector) are not here
        static readonly Dictionary<string, string> Menus = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "PauseMenu", "in the pause menu" }, { "OptionsMenu", "in the options" }, { "StaffMenu", "in the staff menu" },
            { "PatientsMenu2", "in the patient list" }, { "IllnessesMenu2", "in the illness list" }, { "PricesMenu2", "in the prices menu" },
            { "LoanMenu", "in the loans menu" }, { "ResearchProjectMenu", "choosing research" }, { "MarketingCampaignMenu", "choosing a marketing campaign" },
            { "TrainingMenu", "choosing training" }, { "ElectricityMenu", "in the electricity menu" }, { "HospitalEventLogMenu", "reading the event log" },
            { "ViewYearlyReviewMenu", "reading the yearly review" }, { "CollaborativeResearchMenu", "in the Superbug menu" },
            { "RoomCustomisationMenu", "decorating a room" }, { "StaffCustomisationMenu", "choosing staff outfits" },
            { "AmbulanceLeagueMenu", "in the ambulance menu" }, { "CareersMenu", "in the career menu" },
        };

        /// <summary>Every frame while a session runs (Overlay.Update).</summary>
        public static void Tick()
        {
            float now = Time.realtimeSinceStartup;
            // input only while the game has the focus: the mouse moving over another program is not playing
            Vector3 m = Input.mousePosition;
            if (Application.isFocused && (Input.anyKey || (m - _mouse).sqrMagnitude > 1f || Input.mouseScrollDelta.sqrMagnitude > 0f)) Tracker.Input(now);
            _mouse = m;
            if (now < _nextPoll) return;
            _nextPoll = now + PollSeconds;
            string text = "";
            try { text = Read(); } catch (Exception) { }
            Tracker.Report(text);
        }

        public static string Current { get { return Tracker.Current(Time.realtimeSinceStartup); } }

        public static void Reset() { Tracker.Reset(); _nextPoll = 0; }

        static string Read()
        {
            var level = Game.Level; var cm = Game.CursorManager;
            if (level == null || cm == null) return "";
            // a menu over the hospital comes first: a room edit may still be open below it
            string menu = OpenMenu(level.HUD);
            if (menu != null) return menu;
            CursorStaffHeld staff;
            if (cm.TryGetActiveMode<CursorStaffHeld>(out staff)) { var s = Refl.TryGet<Staff>(staff, "_staff"); return PresenceText.Of(PresenceKind.Carry, s == null ? "" : s.Name); }
            if (cm.IsModeActive<CursorMovePatientToQueue>()) return "moving a patient";
            if (cm.IsModeActive<CursorVaccinate>()) return "vaccinating";
            CursorRoomItem item;
            if (cm.TryGetActiveMode<CursorRoomItem>(out item))
            {
                string n = HeldLabel.ItemName(item);
                object mode = null; try { mode = Refl.Get(item, "_editMode"); } catch (Exception) { }
                return PresenceText.Of(mode != null && mode.ToString() == "Existing" ? PresenceKind.MoveItem : PresenceKind.PlaceItem, n);
            }
            var bl = level.BuildingLogic;
            if (bl != null)
            {
                if (bl.CurrentState == BuildingLogic.State.NewRoom)
                {
                    var plan = bl.CurrentFloorPlan;
                    return PresenceText.Of(PresenceKind.BuildRoom, RoomName(plan == null ? null : plan.Definition));
                }
                var room = EditSync.EditedRoom(bl);
                if (room != null && room.Definition != null && !room.Definition.IsHospitalOrBay) return PresenceText.Of(PresenceKind.EditRoom, RoomName(room.Definition));
            }
            var ribbon = level.HUD == null ? null : level.HUD.FindMenu<RibbonMenu>(false);
            if (ribbon != null)
                switch (ribbon.CurrentMode)
                {
                    case RibbonMenu.Mode.Hire: return "looking for staff to hire";
                    case RibbonMenu.Mode.Rooms: return "choosing a room to build";
                    case RibbonMenu.Mode.Items: return "choosing an item";
                }
            return "";
        }

        static string OpenMenu(HUD hud)
        {
            if (hud == null) return null;
            var list = Refl.TryGet<List<MenuBase>>(hud, "_createdMenus");
            if (list == null) return null;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var m = list[i];
                string words;
                if (m == null || !Menus.TryGetValue(m.GetType().Name, out words)) continue;
                if (m.isActiveAndEnabled && !m.IsClosed() && !m.IsClosing()) return words;
            }
            return null;
        }

        static string RoomName(RoomDefinition d)
        {
            string n = d == null ? null : d.GetLocalisedName();
            return ActivityText.IsMissing(n) ? "" : n;
        }
    }

    /// <summary>This player's own view: moving the camera to a spot, and which keys the game itself uses.</summary>
    internal static class LocalView
    {
        /// <summary>Glides this player's camera to a spot in the hospital (the game's own camera call, which keeps it inside the level). Only
        /// the view changes. False when there is no level camera, or a cutscene has it.</summary>
        public static bool LookAt(float x, float y, float z)
        {
            try
            {
                if (!PingBoard.Valid(x, y, z)) return false;
                var level = Game.Level; var cam = level == null ? null : level.CameraLogic;
                if (cam == null || (cam.CutsceneCamera != null && cam.CutsceneCamera.IsInCutscene)) return false;
                cam.TrackObject(null);   // else a followed patient or staff member pulls the view straight back
                cam.SetFocalPoint(new Vector3(x, y, z), false);
                return true;
            }
            catch (Exception ex) { Log.Error("look at spot", ex); return false; }
        }

        /// <summary>The keys the game's own controls use now (Rewired keyboard maps, the player's changes included). Empty when they cannot be read.
        /// <paramref name="all"/>: also the maps that are off now (at the main menu the keys used in a hospital are).</summary>
        public static HashSet<KeyCode> GameKeys(bool all = false)
        {
            var res = new HashSet<KeyCode>();
            try
            {
                if (!Rewired.ReInput.isReady || Rewired.ReInput.players == null) return res;
                var player = Rewired.ReInput.players.GetPlayer(0);
                if (player == null) return res;
                foreach (var map in player.controllers.maps.GetMaps(Rewired.ControllerType.Keyboard, 0))
                {
                    if (map == null || !map.enabled && !all) continue;
                    foreach (var e in map.GetElementMaps()) if (e != null && e.keyCode != KeyCode.None) res.Add(e.keyCode);
                }
            }
            catch (Exception ex) { Log.Error("game keys", ex); }
            return res;
        }
    }
}
