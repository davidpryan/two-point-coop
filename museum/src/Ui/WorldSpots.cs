extern alias unitycore;
using System;
using System.Collections.Generic;
using TPS.Core;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using Vector3 = unitycore::UnityEngine.Vector3;

namespace TpmCoop.Ui
{
    /// <summary>Where things are in this copy's museum, for what Overlay draws (waiting requests, rooms being edited). Reads only. Each
    /// call into the game sits in a method of its own behind a try, so one a game version lacks only costs its own marker.</summary>
    static class WorldSpots
    {
        static readonly HashSet<string> _said = new HashSet<string>();
        static void Once(string what, Exception ex) { if (_said.Add(what)) CoopPlugin.Error("coop spots: " + what, ex); }

        /// <summary>The spot an action of this player is about: where it puts something, else the item or room it names. False: it has none.</summary>
        public static bool Request(PlayerAction a, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            string v;
            try
            {
                if (a.Args.TryGetValue("wp", out v)) return Put(BuildNet.V(v), out x, out y, out z);
                string op = a.Kind == ActionKind.GameSpecific ? a.Get("op") : "";
                if ((op == "char.drop" || op == "hire.place") && a.Args.ContainsKey("x")) return Put(new Vector3(BuildNet.Fl(a.Get("x")), BuildNet.Fl(a.Get("y")), BuildNet.Fl(a.Get("z"))), out x, out y, out z);
                if (a.Blob != null && (a.Kind == ActionKind.BuildRoom || op == "room.move")) return Plan(a, out x, out y, out z);
            }
            catch (Exception ex) { Once("target", ex); return false; }
            if (a.Args.TryGetValue("item", out v)) { try { if (Item(BuildNet.L(v), out x, out y, out z)) return true; } catch (Exception ex) { Once("item", ex); } }
            if (a.Args.TryGetValue("room", out v) || a.Args.TryGetValue("plot", out v)) return Room(BuildNet.L(v), out x, out y, out z);
            return false;
        }

        /// <summary>The middle of a room by the host's id. False: this copy does not have it.</summary>
        public static bool Room(long id, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            var b = MuseumBridge.Instance;
            if (id <= 0 || b == null || !b.InLevel) return false;
            try { return RoomCore(id, out x, out y, out z); } catch (Exception ex) { Once("room", ex); return false; }
        }

        static bool RoomCore(long id, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            var room = GameIds.Room(id);
            return room != null && Put(room.cameraFocusPosition, out x, out y, out z);
        }

        static bool Item(long id, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            var it = GameIds.Item(id);
            return it != null && Put(it.WorldPosition, out x, out y, out z);
        }

        /// <summary>A new or moved room: its blueprint's place in the area it goes into [guess: LocalPosition counts from the parent's Position].</summary>
        static bool Plan(PlayerAction a, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            var plan = RoomPlan.Read(a.Blob);
            if (plan == null) return false;
            var at = plan.Lp;
            if (plan.ParentId != 0)
            {
                var parent = GameIds.FloorArea(plan.ParentId);
                if (parent == null) return false;
                var p = parent.Position;
                at = new Vector3(at.x + p.x, at.y + p.y, at.z + p.z);
            }
            return Put(at, out x, out y, out z);
        }

        static bool Put(Vector3 w, out float x, out float y, out float z) { x = w.x; y = w.y; z = w.z; return true; }

        /// <summary>The host's id of the room this player has open in build mode, 0 = none.</summary>
        public static long Edited(CursorModeRoomBuild build) { try { return EditedCore(build); } catch (Exception ex) { Once("edited room", ex); return 0; } }
        static long EditedCore(CursorModeRoomBuild build)
        {
            var room = build.OriginalRoomInstance ?? build.RenovationMainRoomInstance;
            return room == null ? 0 : GameIds.HostId(room);
        }
    }
}
