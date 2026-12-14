using System;
using TH20;

namespace TwoPointCoop.Mod.Bridge
{
    // Rooms the host numbers late. Buying and selling plots (and other rebuilds) replace a hospital area's Room object on every copy, and the
    // host gives the new object a NetId only when something first uses it (Nid). Until then a client has no number for its own copy of that
    // room, so the host's next action naming it failed ("unknown room 583/454/608", resyncs) or a compare listed one room fewer on the
    // client (PC run, coop-random-long on 0.14.48: whocanuse host 66 rooms, client 65, the extra one "719:" numbered in block 12).
    // Now the host announces each room it numbers this way as a decision ("roomid": NetId, room type, one grid cell inside the room), and a
    // client binds its own room at that cell when the type matches. The decision goes out before whatever action carries the new number.
    public sealed partial class GameBridge
    {
        internal const string RoomIdDomain = "roomid";

        /// <summary>Host: announce a room that Nid just numbered.</summary>
        void AnnounceRoomId(Room r, int id)
        {
            try
            {
                if (r == null || r.FloorPlan == null || DecisionSink == null || Game.Level == null) return;
                var ws = Game.Level.WorldState; GridBounds gb = r.FloorPlan.WorldBounds;
                for (int x = gb.Min.X; x <= gb.Max.X; x++)
                    for (int y = gb.Min.Y; y <= gb.Max.Y; y++)
                    {
                        Room at = null;
                        try { at = ws.GetRoomAtWorldCoord(new GridCoord(x, y), true, true); } catch (Exception) { }
                        if (!ReferenceEquals(at, r)) continue;
                        string rdef = Defs.Name(r.Definition);
                        Decide(RoomIdDomain, Inv.S(id), new W().I(id).S(rdef).I(x).I(y).ToArray());
                        Log.Write("BRIDGE room #" + id + " (" + rdef + ") numbered here; announced at " + x + "," + y);
                        return;
                    }
                Log.Write("BRIDGE room #" + id + " numbered here but has no cell of its own to announce");
            }
            catch (Exception ex) { Log.Error("AnnounceRoomId", ex); }
        }

        /// <summary>Client: bind the host's number to the room of the same type at the announced cell.</summary>
        internal bool ApplyRoomIdDecision(string domain, byte[] payload)
        {
            if (domain != RoomIdDomain) return false;
            var rd = new R(payload);
            int rid = rd.I(); string rdef = rd.S(); int gx = rd.I(), gy = rd.I();
            Room room = null;
            try { room = Game.Level.WorldState.GetRoomAtWorldCoord(new GridCoord(gx, gy), true, true); } catch (Exception) { }
            if (room == null || Defs.Name(room.Definition) != rdef)
            {
                Log.Write("BRIDGE room #" + rid + " (" + rdef + ") announced at " + gx + "," + gy + " but this copy has " + (room == null ? "no room" : Defs.Name(room.Definition)) + " there");
                return true;
            }
            int had = Ids.IdOf(room);
            if (had == rid) return true;
            Ids.Bind(rid, room);
            Log.Write("BRIDGE room #" + rid + " (" + rdef + ") bound here from the host's announcement" + (had != 0 ? " (was #" + had + " here)" : ""));
            return true;
        }
    }
}
