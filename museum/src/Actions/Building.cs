extern alias unitycore;
using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using TPS.Core;
using TPS.Core.Grid;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using V3 = unitycore::UnityEngine.Vector3;

namespace TpmCoop
{
    /// <summary>A room (or building) as both copies can rebuild it: its floor area, room, footprint and top-level items.
    /// Ids are ManagedEntity.ID; definitions are ScriptableObjectWithID.ID. Sent as PlayerAction.Blob.
    /// Full=true: the item list is the whole truth (host captures); false: a client's blueprint, where only listed
    /// additions/moves and the explicit Removed list count.</summary>
    public sealed class RoomPlan
    {
        public sealed class It { public long Id, Def; public V3 Lp; public float Rot; public int Var; }

        public long AreaId, ParentId, FaDef, RoomId, RoomDef;
        public V3 Lp;
        public GridCoord Anchor;
        public string Tiles = "";
        public bool Construction, Full;
        public int Cost;
        public List<It> Items = new List<It>();
        public List<long> Removed = new List<long>();

        const int Version = 1;

        /// <summary>Capture a real or blueprint floor area. For a blueprint pass the target definitions/parent explicitly.</summary>
        public static RoomPlan Capture(FloorAreaInstance fa, RoomInstance room, FloorAreaInstance parent = null, FloorAreaDefinition faDef = null, RoomDefinition roomDef = null)
        {
            var p = new RoomPlan
            {
                AreaId = BuildNet.Id(fa),
                ParentId = BuildNet.Id(parent ?? fa.ParentFloorArea),
                FaDef = BuildNet.DefId(faDef ?? fa.Definition),
                RoomId = BuildNet.Id(room),
                RoomDef = BuildNet.DefId(roomDef ?? (room != null ? room.Definition : fa.OwnerRoomDefinition)),
                Lp = fa.LocalPosition,
                Anchor = fa.LocalAnchorGrid,
                Tiles = BuildNet.Tiles(fa.TilesSelf),
            };
            try { p.Construction = fa.UsesConstructionOverTime; } catch (Exception) { }
            var seen = new HashSet<long>();
            AddItems(p, fa.Items, seen);
            try { AddItems(p, fa.OwnedDoors, seen); } catch (Exception) { }
            try { AddItems(p, fa.OwnedWindows, seen); } catch (Exception) { }
            return p;
        }

        static void AddItems(RoomPlan p, Il2CppSystem.Collections.Generic.List<GameItemInstance> list, HashSet<long> seen)
        {
            if (list == null) return;
            foreach (var it in list)
            {
                if (it == null || it.ParentItem != null || !seen.Add(it.ID)) continue;   // children come with their parent
                p.Items.Add(new It { Id = GameIds.HostId(it), Def = BuildNet.DefId(it.Definition), Lp = it.LocalPosition, Rot = it.LocalRotation, Var = it.VariationID });
            }
        }

        public byte[] ToBytes()
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(Version);
            w.Write(AreaId); w.Write(ParentId); w.Write(FaDef); w.Write(RoomId); w.Write(RoomDef);
            W(w, Lp); w.Write(Anchor.X); w.Write(Anchor.Y);
            w.Write(Tiles ?? ""); w.Write(Construction); w.Write(Full); w.Write(Cost);
            w.Write(Items.Count);
            foreach (var i in Items) { w.Write(i.Id); w.Write(i.Def); W(w, i.Lp); w.Write(i.Rot); w.Write(i.Var); }
            w.Write(Removed.Count);
            foreach (var r in Removed) w.Write(r);
            w.Flush();
            return ms.ToArray();
        }

        public static RoomPlan Read(byte[] b)
        {
            if (b == null || b.Length < 4) return null;
            // batch 29a: a short or malformed plan from a peer is "bad room plan" (null) for every caller, never a throw, a huge list
            // or a NaN position handed to the floor area / item constructors
            try
            {
                var r = new BinaryReader(new MemoryStream(b));
                if (r.ReadInt32() != Version) return null;
                var p = new RoomPlan();
                p.AreaId = r.ReadInt64(); p.ParentId = r.ReadInt64(); p.FaDef = r.ReadInt64(); p.RoomId = r.ReadInt64(); p.RoomDef = r.ReadInt64();
                p.Lp = Rv(r); p.Anchor = new GridCoord(r.ReadInt32(), r.ReadInt32());
                p.Tiles = r.ReadString(); p.Construction = r.ReadBoolean(); p.Full = r.ReadBoolean(); p.Cost = r.ReadInt32();
                if (!Sys.Pos(p.Lp.x, p.Lp.y, p.Lp.z) || !BuildNet.GridOk(p.Anchor, "room plan anchor")) { Sys.Bad("room plan position"); return null; }
                int n = Count(r, 36, "room plan items");
                for (int k = 0; k < n; k++)
                {
                    var it = new It { Id = r.ReadInt64(), Def = r.ReadInt64(), Lp = Rv(r), Rot = r.ReadSingle(), Var = r.ReadInt32() };
                    if (!Sys.Pos(it.Lp.x, it.Lp.y, it.Lp.z) || !Sys.Finite(it.Rot)) { Sys.Bad("room plan item " + it.Id + " position"); return null; }
                    p.Items.Add(it);
                }
                n = Count(r, 8, "room plan removed items");
                for (int k = 0; k < n; k++) p.Removed.Add(r.ReadInt64());
                return p;
            }
            catch (Exception ex) when (ex is EndOfStreamException || ex is Sys.BadData || ex is IOException || ex is FormatException)
            {
                Sys.Bad("room plan: " + ex.Message);
                return null;
            }
        }

        static int Count(BinaryReader r, int each, string what)
        {
            int n = r.ReadInt32();
            long left = r.BaseStream.Length - r.BaseStream.Position;
            if (n < 0 || (long)n * each > left) throw new Sys.BadData(what + ": count " + n + " with " + left + " byte(s) left");
            return n;
        }

        static void W(BinaryWriter w, V3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
        static V3 Rv(BinaryReader r) { return new V3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); }
    }

    /// <summary>Rooms and plots.
    ///
    /// Actions:
    ///  * BuildRoom  room=&lt;RoomInstance.ID&gt; area=&lt;FloorAreaInstance.ID&gt; cost=&lt;client's room value&gt;, Blob=RoomPlan
    ///  * EditRoom   room, Blob=RoomPlan (resize / re-furnish in build mode); GameSpecific op=room.move: area, Blob=RoomPlan
    ///  * DeleteRoom room (sell)
    ///  * BuyPlot    plot=&lt;plot RoomInstance.ID&gt; up=0|1 (BuildLogic.StartBuildPlot)
    ///
    /// Intercepts [IL names]: CursorModeRoomBuild.CompleteBuildInternal (client: send blueprint and cancel locally; host:
    /// report the finished room), CursorModeRoomMove.Place, BuildLogic.SellBuilding, BuildLogic.StartBuildPlot.
    ///
    /// Replay builds the room without the cursor: FloorAreaInstance and RoomInstance constructors with the host's ids,
    /// Register, tile refresh, then the items through Items.Spawn [guess: CompleteBuildInternal's real sequence is
    /// unknown without IL bodies; the result should be checked against a natively built room on the first live test].</summary>
    public static class Building
    {
        public static void Register()
        {
            ActionRegistry.On(ActionKind.BuildRoom, ApplyBuild);
            ActionRegistry.On(ActionKind.EditRoom, ApplyEdit);
            ActionRegistry.OnOp("room.move", ApplyEdit);
            ActionRegistry.On(ActionKind.DeleteRoom, ApplyDelete);
            ActionRegistry.On(ActionKind.BuyPlot, ApplyPlot);
        }

        // ---- handlers

        static bool ApplyBuild(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            var p = RoomPlan.Read(a.Blob);
            if (p == null) { refuse = "bad room plan"; return false; }
            if (replay && BuildNet.Area(p.AreaId) != null) return Reconcile(a, p, true, out refuse);   // a repeat
            if (!replay && !Geom.PlanOk(p, "build room", out refuse)) return false;   // batch 40a: no tiles / off the map
            if (!replay && !Funds.Check(Math.Max(p.Cost, BuildNet.I(a.Get("cost"))), "the room", out refuse)) return false;
            if (!replay && p.ParentId == 0) Geom.Warn("build room: plan has no parent area, overlap not checked");
            if (!replay && p.ParentId != 0)
            {
                // two players placing rooms on the same tiles at once: each cursor only saw its own copy's rooms, so the host
                // refuses the later one (the check renovations use)
                var par = BuildNet.Area(p.ParentId);
                string other = par != null ? Renovations.Overlap(par, null, p, false) : null;
                if (other != null) { refuse = "the room would overlap " + other; return false; }
                Geom.RoomTypeCheck(p, par, "build room");   // batch 40a: the game's room-type rule, warn only
            }
            FloorAreaInstance fa;
            // live 2026-12-15 (O1): the host died natively ~12 s after a client's room-plan copy; mark where it gets to
            var br = MuseumBridge.Instance;
            bool theirs = !replay && br != null && a.Player != br.LocalPlayer;
            if (theirs) CoopPlugin.Say("[coop] building player " + (a.Player + 1) + "'s room: floor area def " + p.FaDef + ", room def " + p.RoomDef + ", parent " + p.ParentId
                + ", at " + p.Lp.x.ToString("0.0") + "," + p.Lp.z.ToString("0.0") + ", " + p.Items.Count + " item(s)");
            var room = Create(p, replay, out fa, out refuse);
            if (theirs) CoopPlugin.Say("[coop] building player " + (a.Player + 1) + "'s room: " + (fa == null ? "refused (" + refuse + ")" : "created area " + fa.ID));
            if (fa == null) return false;
            if (!replay)
            {
                BuildNet.Charge(Math.Max(p.Cost, BuildNet.I(a.Get("cost"))), FinanceManager.BudgetType.Building);
                // clients rebuild the host's result, with the host's ids
                var final = RoomPlan.Capture(fa, room);
                final.Full = true;
                a.Blob = final.ToBytes();
                a.Args["room"] = BuildNet.S(BuildNet.Id(room));
                a.Args["area"] = BuildNet.S(BuildNet.Id(fa));
            }
            return true;
        }

        static bool ApplyEdit(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (a.Get("op") == "room.move") Testing.Bot.Trace("[coop] room.move " + (replay ? "replay" : "request") + " from player " + (a.Player + 1) + " area " + a.Get("area") + " done=" + a.Get("done"));
            if (BuildNet.AlreadyDone(a, replay)) return true;
            bool move = a.Get("op") == "room.move";
            // Batch 36a: a room someone else has open in edit mode. Host: refuse a client's edit/move of it. Client: a replay
            // from another player changes the room under this player's blueprint: cancel the blueprint first.
            long edRoom = EditTarget(a);
            if (replay) CancelStaleEdit(edRoom, a);
            else { string who = EditedBy(edRoom, a.Player); if (who != null) { CoopPlugin.Say("[coop] " + (move ? "room.move" : "edit room") + " " + edRoom + " refused: " + who); refuse = who; return false; } }
            if (!replay && a.Get("reno") == "1") return Renovations.ApplyRequest(a, out refuse);   // Renovations.cs
            var p = RoomPlan.Read(a.Blob);
            if (p == null) { refuse = "bad room plan"; return false; }
            // Batch 36a: a client's move carries its copy's item list; the items travel with the area. Reconciling them
            // respawned (and charged) an item sold since, and pulled back items moved out of or within the room meanwhile.
            if (!replay && move) { p.Items.Clear(); p.Removed.Clear(); }
            if (!replay && !Geom.PlanOk(p, move ? "room.move" : "edit room", out refuse)) return false;   // batch 40a
            if (!replay)
            {
                // Run BH: the client's room-plan move put the host's copied room (area 15308) at 40,52, on top of the client's own
                // copy at 40,54 and its source room; the host applied it unchecked and the client died natively 0.3 s later
                // (-36863, no dump). The room cursor never offers an overlapping spot: refuse a move or edit that covers a sibling.
                var me = BuildNet.Area(p.AreaId);
                FloorAreaInstance par = p.ParentId != 0 ? BuildNet.Area(p.ParentId) : null;
                if (par == null && me != null) { try { par = me.ParentFloorArea; } catch (Exception) { } }
                string other = par != null ? Renovations.Overlap(par, me, p, false) : null;
                if (par == null) Geom.Warn((move ? "room.move" : "edit room") + " of area " + p.AreaId + ": no parent area found, overlap not checked");
                if (other != null)
                {
                    CoopPlugin.Say("[coop] " + (move ? "room.move" : "edit room") + " of area " + p.AreaId + " refused: it would overlap " + other);
                    refuse = "the room would overlap " + other; return false;
                }
            }
            if (replay && a.Get("old") != "" && BuildNet.Room(p.RoomId) == null)
            {
                // the host's edit replaced the room object: drop the old one, build the new one with the host's ids
                var old = BuildNet.Room(BuildNet.L(a.Get("old")));
                Items.InRoomOp++;
                try { if (old != null) BuildLogic.DeleteBuilding(old, true, false); }
                catch (Exception ex) { CoopPlugin.Error("replace edited room", ex); }
                finally { Items.InRoomOp--; }
                FloorAreaInstance made;
                Create(p, true, out made, out refuse);
                return made != null;
            }
            return Reconcile(a, p, replay, out refuse);
        }

        static bool ApplyDelete(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            var room = BuildNet.Room(BuildNet.L(a.Get("room")));
            if (replay) CancelStaleEdit(BuildNet.L(a.Get("room")), a);   // Batch 36a: before the room goes
            if (room == null) { if (replay) return true; refuse = "no room " + a.Get("room"); return false; }
            if (!replay)
            {
                // Batch 36a: the host's or another client's blueprint of this room would outlive it
                string who = EditedBy(BuildNet.L(a.Get("room")), a.Player);
                if (who != null) { CoopPlugin.Say("[coop] delete room " + a.Get("room") + " refused: " + who); refuse = who; return false; }
            }
            // Batch 30a: both players deleting the same room while its sale waits for a pending close: the second request would
            // schedule a second sale and broadcast the delete twice
            if (!replay && Selling(BuildNet.Id(room))) { CoopPlugin.Say("[coop] delete room " + a.Get("room") + " refused: already being deleted"); refuse = "that room is already being deleted"; return false; }
            Testing.Bot.Trace("[coop] delete room " + room.ID + " (entity " + room.Entity.Index + ":" + room.Entity.Version + ", registered " + room.IsRegistered + ")");
            // runs AB, AA, AD, AE (dump): the host died in BuildLogic.OnRoomClose, run from GameEvents.ProcessEvents as a
            // DelayedGameEvent, reading a freed buffer of the room's entity: the client closed the room (room.open 0) and
            // deleted it a few ms later, so the delayed Room.Close ran a frame after SellBuilding had destroyed the entity.
            // Sell only once that delayed event has been handled.
            if (UiActions.CloseMayBePending(room.ID))
            {
                long id = BuildNet.Id(room);   // host id: SellNow looks the room up again
                Testing.Bot.Trace("[coop] delete room " + room.ID + ": a close is still pending, selling in 3 frames");
                _selling[id] = Sys.Now;
                BuildNet.LaterFrames(3, () => SellNow(id));
                return true;
            }
            SellRoom(room);
            return true;
        }

        /// <summary>Host ids of rooms whose delete is approved but whose sale waits a few frames (a pending close).</summary>
        static readonly Dictionary<long, float> _selling = new Dictionary<long, float>();

        /// <summary>A pending sale older than 2 s is stale (its deferred work was dropped by a level exit): ids repeat across levels.</summary>
        /// <summary>Batch 33a: level load. A sale whose deferred SellNow was dropped by the level exit left its mark for good (AreaUsable
        /// walks every mark on each placement).</summary>
        internal static void ResetLevel() { _selling.Clear(); }

        static bool Selling(long id) { float t; return _selling.TryGetValue(id, out t) && Sys.Now - t < 2f; }

        /// <summary>Batch 30a, host: false (with a reason) when items must not go into this floor area any more: it is destroyed, or
        /// it is the floor of a room whose delete is approved and pending (the host deletes a room while the client places an item
        /// in it, conflicts). The item would be sold with the room on the host only after the place went out to the clients.</summary>
        internal static bool AreaUsable(FloorAreaInstance area, out string why)
        {
            why = null;
            try { if (area.Destroyed || !TPS.Core.Entities.ManagedEntity.Exists(area)) { why = "that floor area is gone"; return false; } } catch (Exception) { }
            foreach (long id in _selling.Keys)
            {
                if (!Selling(id)) continue;
                var r = BuildNet.Room(id);
                FloorAreaInstance fa = null;
                try { fa = r == null ? null : r.FloorArea; } catch (Exception) { }
                if (fa != null && fa.Pointer == area.Pointer) { why = "that room is being deleted"; return false; }
            }
            if (HostEditingArea(area)) { why = "the host is editing that room"; return false; }   // Batch 36a
            return true;
        }

        // ---- Batch 36a: rooms open in edit mode (Museum has no edit locks; the host's own cursor is exact, clients' come
        // from their presence, PlayerInfo.EditRoom, polled about twice a second)

        /// <summary>Host id of the room this copy's own cursor has open in room edit (or renovation) mode, 0 = none.</summary>
        internal static long LocalEditing()
        {
            try
            {
                var cm = CursorManager.Instance;
                var m = cm == null ? null : cm._mode;
                var b = m == null ? null : m.TryCast<CursorModeRoomBuild>();
                if (b == null) return 0;
                if (b._editMode != CursorModeRoomBuild.EditMode.EditBuilding && b._editMode != CursorModeRoomBuild.EditMode.EditRenovation) return 0;
                return Ui.WorldSpots.Edited(b);
            }
            catch (Exception) { return 0; }
        }

        /// <summary>The room (host id) an EditRoom / room.move / DeleteRoom names, 0 = unknown.</summary>
        static long EditTarget(PlayerAction a)
        {
            long r = BuildNet.L(a.Get("old"));
            if (r == 0) r = BuildNet.L(a.Get("room"));
            if (r == 0 && a.Get("op") == "room.move")
            {
                try { var fa = BuildNet.Area(BuildNet.L(a.Get("area"))); var own = fa == null ? null : fa.OwnerRoomInstance; r = own == null ? 0 : BuildNet.Id(own); } catch (Exception) { }
            }
            return r;
        }

        /// <summary>Host: who other than <paramref name="player"/> has this room open in edit mode ("the host is editing that
        /// room"), or null.</summary>
        internal static string EditedBy(long room, int player)
        {
            if (room == 0 || !Runner.IsHost) return null;
            var br = MuseumBridge.Instance;
            int me = br == null ? 0 : br.LocalPlayer;
            if (player != me && LocalEditing() == room) return "the host is editing that room";
            try
            {
                var s = Runner.Session;
                if (s == null) return null;
                foreach (var pi in s.Players)
                    if (pi != null && pi.Index != me && pi.Index != player && !pi.Loading && pi.EditRoom == room)
                        return (string.IsNullOrEmpty(pi.Name) ? "another player" : pi.Name) + " is editing that room";
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>Host: true when the host's own cursor has the room of this floor area open in edit mode (an item placed,
        /// moved or sold there would race the host's blueprint, whose completion is native).</summary>
        internal static bool HostEditingArea(FloorAreaInstance area)
        {
            if (area == null || !Runner.IsHost) return false;
            long ed = LocalEditing();
            if (ed == 0) return false;
            try { var own = area.OwnerRoomInstance; return own != null && BuildNet.Id(own) == ed; } catch (Exception) { return false; }
        }

        /// <summary>Client: another player's replay edits, moves or deletes the room this player has open in edit mode. The
        /// blueprint is stale (and would hold a dead room after a delete): cancel it, with a toast.</summary>
        static void CancelStaleEdit(long room, PlayerAction a)
        {
            if (room == 0 || !Runner.IsClient) return;
            var br = MuseumBridge.Instance;
            if (br != null && a.Player == br.LocalPlayer) return;
            if (LocalEditing() != room) return;
            CoopPlugin.Say("[coop] room " + room + " changed by player " + (a.Player + 1) + " (" + a.Kind + " " + a.Get("op") + "): cancelling this player's edit of it");
            try { BuildLogic.CancelBuildNoPrompt(); } catch (Exception ex) { CoopPlugin.Error("cancel stale edit", ex); }
            try { Ui.CoopUi.Toast("Another player changed the room you were editing; your edit was cancelled", ToastKind.Warn); } catch (Exception) { }
        }

        static void SellNow(long id)
        {
            _selling.Remove(id);
            var room = BuildNet.Room(id);
            if (room == null) { Testing.Bot.Trace("[coop] delete room " + id + ": already gone"); return; }
            Testing.Bot.Trace("[coop] delete room " + id + " now");
            SellRoom(room);
        }

        static void SellRoom(RoomInstance room)
        {
            UiActions.ClosedAt.Remove(room.ID);
            Items.InRoomOp++;
            try { BuildLogic.SellBuilding(room, true, true); }
            finally { Items.InRoomOp--; }
        }

        static bool ApplyPlot(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            var plot = BuildNet.Room(BuildNet.L(a.Get("plot")));
            if (plot == null) { refuse = "no plot " + a.Get("plot"); return false; }
            var bl = BuildLogic.Instance;
            if (bl == null) { refuse = "no build logic"; return false; }
            if (!replay)
            {
                // batch 40a: as plot.start (run U), a second start of a plot already being built added a second set of its scenery
                FloorAreaPlotInstance pa = null;
                try { pa = plot.FloorArea == null ? null : plot.FloorArea.TryCast<FloorAreaPlotInstance>(); } catch (Exception) { }
                bool started = false;
                try { started = pa != null && (pa.IsBeingBuilt || pa.IsBuilt || !pa.IsUnbuilt); } catch (Exception) { }
                if (started) { refuse = "that plot is already being built"; CoopPlugin.Say("[coop] buy plot " + a.Get("plot") + " refused: " + refuse); return false; }
                if (pa == null) Geom.Warn("buy plot " + a.Get("plot") + ": its floor area is not a plot");
            }
            using (GameIds.Pin(a)) bl.StartBuildPlot(plot, a.Get("up") == "1");   // the host's id counter (stamped before its own run)
            return true;
        }

        // ---- game-side operations

        /// <summary>Create the floor area, room and items of a plan [guess, see class summary].</summary>
        internal static RoomInstance Create(RoomPlan p, bool replay, out FloorAreaInstance fa, out string refuse)
        {
            refuse = null;
            fa = null;
            var fdef = BuildNet.Def<FloorAreaDefinition>(p.FaDef);
            if (fdef == null) { refuse = "unknown floor area definition " + p.FaDef; return null; }
            var rdef = p.RoomDef != 0 ? BuildNet.Def<RoomDefinition>(p.RoomDef) : null;
            if (p.RoomDef != 0 && rdef == null) { refuse = "unknown room definition " + p.RoomDef; return null; }
            var parent = BuildNet.Area(p.ParentId);
            if (p.ParentId != 0 && parent == null) { refuse = "unknown parent area " + p.ParentId; return null; }
            var tiles = BuildNet.Tiles(p.Tiles);
            if (tiles == null) { refuse = "no tiles"; return null; }

            // runs O1, S and T: the copies died natively (coreclr FailFast) within a second of building a client's copied room, with
            // the last log lines lost; first calls of every hook are logged again from here so the trace shows what ran last
            PatchTrace.Rearm("room from a plan, " + p.Items.Count + " items");
            PatchTrace.Note("room plan 1 area");
            fa = new FloorAreaInstance(fdef, p.Lp, tiles, parent, p.Construction, BuildNet.SavedId(replay ? p.AreaId : 0));
            BuildNet.Bind(replay ? p.AreaId : 0, fa);
            try
            {
                if (fa.LocalAnchorGrid.X != p.Anchor.X || fa.LocalAnchorGrid.Y != p.Anchor.Y) fa.SetAnchor(p.Anchor);
                fa.HasBeenPurchased = true;
                fa.Register();
                if (parent != null && !Contains(parent.OwnedFloorAreas, fa)) parent.AddOwnedFloorArea(fa);
            }
            catch (Exception ex) { CoopPlugin.Error("create floor area", ex); }

            RoomInstance room = null;
            if (rdef != null)
            {
                room = fa.OwnerRoomInstance;
                if (room == null)
                {
                    room = new RoomInstance(rdef, fa, false, BuildNet.SavedId(replay ? p.RoomId : 0));
                    BuildNet.Bind(replay ? p.RoomId : 0, room);
                    try
                    {
                        // run Y: both copies died deleting/closing a room made here: RoomInstance.EvictOccupants (sell) and
                        // BuildLogic.OnRoomClose read a DynamicBuffer of the room's ECS entity, which was Entity.Null because
                        // only CreateEntity (EntityFactory.CreateRoom + FloorAreaInstance.SetRoomInstance) makes it; the game's
                        // CursorModeRoomBuild.CompleteBuildInternal calls it right after the constructor
                        room.CreateEntity();
                        fa.OwnerRoomDefinition = rdef;
                        if (fa.OwnerRoomInstance == null || fa.OwnerRoomInstance.Pointer != room.Pointer) fa.OwnerRoomInstance = room;
                        room.Register();
                        if (room.Entity.Index == 0) CoopPlugin.Say("[coop] room " + room.ID + ": STILL NO ECS ENTITY after CreateEntity");
                    }
                    catch (Exception ex) { CoopPlugin.Error("create room", ex); }
                }
            }

            // run W: with the visual made (PR 270) the host died in RefreshTileData -> RebuildVisual -> FloorAreaVisualBuilding.
            // RebuildWalls -> WallCorners.Build -> FloorAreaVisualWallOccluders.Rebuild+0x24d reading OwnerRoomInstance (field
            // 0xd8) as null: the walls of a room's area assume its RoomInstance exists, so the visual is built after the room
            PatchTrace.Note("room plan 1b visual");
            try
            {
                EnsureVisual(fa);
                fa.RefreshTileData(true, true, true, false, true, false);
                fa.RebuildVisual(true, true, false, true, false);
                // run Z: creating the area's entity right after Register died in FloorAreaECSUtils.RebuildTileBuffer (no tile
                // grid yet); only once the tile data exists, and only if the game has not made it by then
                if (fa.Entity.Index == 0) { CoopPlugin.Say("[coop] floor area " + fa.ID + ": no ECS entity after its tile data; creating it"); fa.CreateEntity(); }
            }
            catch (Exception ex) { CoopPlugin.Error("floor area visual", ex); }

            PatchTrace.Note("room plan 2 items");
            ReconcileItems(fa, p, replay, false);
            PatchTrace.Note("room plan 3 events");

            try
            {
                if (room != null) { var built = new GameEvent.Room.Built(); built.Room = room; GameEv.Raise(built); }
                var done = new GameEvent.FloorArea.CompleteBuild();
                done.FloorArea = fa; done.ParentFloorArea = parent; done.BuiltRoomDefinition = rdef;
                GameEv.Raise(done);
            }
            catch (Exception ex) { CoopPlugin.Error("room built events", ex); }
            PatchTrace.Note("room plan 4 done");
            CoopPlugin.Say("[coop] built room " + BuildNet.Id(room) + " area " + fa.ID + " (" + p.Items.Count + " items)");
            return room;
        }

        /// <summary>A floor area made with its constructor has no FloorAreaVisual until Initialise/CreateVisual run (the level load
        /// and the game's own build do that). Runs O1, S, T, U: both copies died a few seconds after a client's copied room was
        /// built: the dump of run T shows NavMesh.OnUpdate -> Level.AddToNavSources -> NavMeshUtils.AddFloorArea -> AddFloor ->
        /// AddWallsUsingNavSourceMesh reading FloorAreaInstance.Visual (field 0xa8) as null; the access violation in game code
        /// ended in coreclr's FailFast because GameApp.Update runs under our patch.</summary>
        internal static void EnsureVisual(FloorAreaInstance fa)
        {
            if (fa == null) return;
            bool init = false, vis = false;
            try { if (fa.Wallpaper == null) { fa.Initialise(); init = true; } }
            catch (Exception ex) { CoopPlugin.Error("floor area initialise", ex); }
            try { if (fa.Visual == null) { fa.CreateVisual(); vis = true; } }
            catch (Exception ex) { CoopPlugin.Error("floor area visual", ex); }
            bool has = false; try { has = fa.Visual != null; } catch (Exception) { }
            if (init || vis || !has) CoopPlugin.Say("[coop] floor area " + fa.ID + ": " + (init ? "initialised, " : "") + (vis ? "visual created, " : "") + (has ? "has a visual" : "STILL NO VISUAL"));
        }

        /// <summary>Make an existing room match a plan: footprint, position/parent (moves), items.</summary>
        internal static bool Reconcile(PlayerAction a, RoomPlan p, bool replay, out string refuse)
        {
            refuse = null;
            var room = BuildNet.Room(p.RoomId != 0 ? p.RoomId : BuildNet.L(a.Get("room")));
            var fa = room != null ? room.FloorArea : BuildNet.Area(p.AreaId != 0 ? p.AreaId : BuildNet.L(a.Get("area")));
            if (fa == null)
            {
                refuse = "no such room or area";
                Testing.Bot.Trace("[coop] reconcile " + (replay ? "replay" : "request") + ": no room " + p.RoomId + " / area " + p.AreaId + " (room found " + (room != null) + ")");
                return false;
            }

            long tileCost = 0;
            if (!replay)
            {
                // Batch 36a: a client's edit buys the items its plan adds; nothing checked the money (a build does)
                long cost = NewItemsCost(fa, p);
                // Batch 37b: a plain edit's tile charge/refund (a renovation charges its own in Renovations.ApplyRequest)
                if (a.Get("op") != "room.move" && a.Get("reno") != "1" && a.Args.ContainsKey("tilecost")) tileCost = TileCost.Bounded(fa, p, BuildNet.I(a.Get("tilecost")));
                if (!Funds.Check(cost + Math.Max(0, tileCost), "the room edit", out refuse)) { CoopPlugin.Say("[coop] edit area " + fa.ID + " refused: " + refuse); return false; }
            }
            var tiles = BuildNet.Tiles(p.Tiles);
            var parent = BuildNet.Area(p.ParentId);
            bool reparent = parent != null && (fa.ParentFloorArea == null || fa.ParentFloorArea.Pointer != parent.Pointer);
            bool moved = reparent || (fa.LocalPosition - p.Lp).sqrMagnitude > 1e-6f
                || fa.LocalAnchorGrid.X != p.Anchor.X || fa.LocalAnchorGrid.Y != p.Anchor.Y;
            bool reshaped = tiles != null && !BuildNet.SameTiles(fa.TilesSelf, tiles);
            // run AE: the client logged the host's room.move replay but never moved the room; show what it compared
            if (a.Get("op") == "room.move")
                Testing.Bot.Trace("[coop] reconcile " + (replay ? "replay" : "request") + " area " + fa.ID + " at " + fa.LocalPosition.x.ToString("0.0", BuildNet.Inv) + "," + fa.LocalPosition.z.ToString("0.0", BuildNet.Inv)
                    + " plan " + p.Lp.x.ToString("0.0", BuildNet.Inv) + "," + p.Lp.z.ToString("0.0", BuildNet.Inv) + " anchor " + fa.LocalAnchorGrid.X + "," + fa.LocalAnchorGrid.Y + "/" + p.Anchor.X + "," + p.Anchor.Y
                    + " parent " + p.ParentId + (parent == null ? " (not found)" : "") + " moved=" + moved + " reparent=" + reparent + " reshaped=" + reshaped);
            if (moved)
            {
                PatchTrace.Rearm("room move, area " + fa.ID);
                MoveArea(fa, reparent ? parent : fa.ParentFloorArea, p, reshaped ? tiles : null);
            }
            else if (reshaped)
            {
                fa.TilesSelf = tiles;
                try
                {
                    fa.RefreshTileData(true, true, true, false, true, false);
                    fa.RebuildVisual(true, true, false, true, false);
                }
                catch (Exception ex) { CoopPlugin.Error("reshape area " + fa.ID, ex); }
            }

            ReconcileItems(fa, p, replay, true);
            if (moved) { try { fa.SyncItemsPositionWithGameObject(); } catch (Exception) { } }

            if (!replay)
            {
                if (tileCost != 0) { TileCost.Apply(tileCost); a.Args.Remove("tilecost"); }
                var final = RoomPlan.Capture(fa, room);
                final.Full = true;
                a.Blob = final.ToBytes();
            }
            return true;
        }

        /// <summary>Moves a registered floor area the way the game's room cursor does. Run X: the host died (0xC0000005, no
        /// dump) applying a client's room.move on a copied room; we had set LocalPosition/SetParent on an area that was still
        /// registered in its parent's tile data. CursorModeRoomMove.OnBecomeActive (pick up): DeregisterChildren, Deregister,
        /// RebuildWalls(false), SetParent(null, true). Place: SetParent(target, true), target.RefreshTileData(true, rest false),
        /// OnTilesChanged(all false), RefreshTileDataChildren(true, false, false), Register, RegisterChildren,
        /// InvalidateAllItemBounds (read from GameAssembly).</summary>
        static void MoveArea(FloorAreaInstance fa, FloorAreaInstance target, RoomPlan p, GridArray<bool> tiles)
        {
            bool reg = false;
            try
            {
                PatchTrace.Note("room move 1 pick up");
                // run AD: deleting a room moved here crashed (BuildLogic.OnRoomClose read a bad buffer of the room's entity);
                // the same room unmoved closed and sold fine. The room cursor raises FloorArea.BeingMoved at pick up and
                // FloorArea.Moved after the drop, which let the game's systems rebuild what the move invalidates.
                var oldParent = fa.ParentFloorArea;
                try { var bm = new GameEvent.FloorArea.BeingMoved(); bm.FloorArea = fa; bm.OldParentFloorArea = oldParent; bm.NewParentFloorArea = target; GameEv.RaiseImmediate(bm); }
                catch (Exception ex) { CoopPlugin.Error("room move: BeingMoved", ex); }
                var ownRoom = fa.OwnerRoomInstance;
                Testing.Bot.Trace("[coop] room move: area " + fa.ID + " entity " + fa.Entity.Index + ":" + fa.Entity.Version
                    + (ownRoom != null ? ", room " + ownRoom.ID + " entity " + ownRoom.Entity.Index + ":" + ownRoom.Entity.Version : ", no room"));
                reg = fa.IsRegistered;
                var old = fa.ParentFloorArea;
                if (reg) { fa.DeregisterChildren(); fa.Deregister(); }
                fa.RebuildWalls(false);
                fa.SetParent(null, true);
                if (old != null && (target == null || old.Pointer != target.Pointer)) old.RefreshTileData(true, false, false, false, false, false);

                PatchTrace.Note("room move 2 place");
                if (target != null) fa.SetParent(target, true);
                fa.LocalPosition = p.Lp;
                if (fa.LocalAnchorGrid.X != p.Anchor.X || fa.LocalAnchorGrid.Y != p.Anchor.Y) fa.SetAnchor(p.Anchor);
                if (tiles != null) fa.TilesSelf = tiles;
                fa.OnMoved();
                if (target != null) target.RefreshTileData(true, false, false, false, false, false);
                fa.OnTilesChanged(false, false, false, false);
                fa.RefreshTileDataChildren(true, false, false);

                PatchTrace.Note("room move 3 register");
                if (reg) { fa.Register(); fa.RegisterChildren(); reg = false; }
                fa.InvalidateAllItemBounds();
                PatchTrace.Note("room move 4 visual");
                fa.RefreshTileData(true, true, true, false, true, false);
                fa.RebuildVisual(true, true, false, true, false);
                try { var mv = new GameEvent.FloorArea.Moved(); mv.FloorArea = fa; mv.OldParentFloorArea = oldParent; mv.NewParentFloorArea = target; GameEv.RaiseImmediate(mv); }
                catch (Exception ex) { CoopPlugin.Error("room move: Moved", ex); }
                PatchTrace.Note("room move 5 done");
                var r2 = fa.OwnerRoomInstance;
                bool ex2 = false; try { ex2 = r2 != null && TPS.Core.Entities.EntityManager.Exists(r2.Entity); } catch (Exception) { }
                Testing.Bot.Trace("[coop] room move done: area entity " + fa.Entity.Index + ":" + fa.Entity.Version
                    + (r2 != null ? ", room entity " + r2.Entity.Index + ":" + r2.Entity.Version + (ex2 ? " exists" : " GONE") + ", registered " + r2.IsRegistered : ", no room"));
            }
            catch (Exception ex)
            {
                CoopPlugin.Error("move area " + fa.ID, ex);
                if (reg) { try { fa.Register(); fa.RegisterChildren(); } catch (Exception) { } }
            }
        }

        /// <summary>Items: add the missing, move the misplaced, remove what the plan drops (Full) or lists (Removed).
        /// A plan id that matches a local item of another definition is treated as new (a client's blueprint ids are its
        /// own temporary ids).</summary>
        static void ReconcileItems(FloorAreaInstance fa, RoomPlan p, bool replay, bool chargeNew)
        {
            var want = new HashSet<long>();
            foreach (var w in p.Items) want.Add(w.Id);
            if (p.Full || p.Removed.Count > 0)
            {
                var drop = new List<GameItemInstance>();
                var have = fa.Items;
                if (have != null)
                    foreach (var it in have)
                    {
                        if (it == null || it.ParentItem != null) continue;
                        long hid = BuildNet.HostOf(it.ID);
                        if ((p.Full && !want.Contains(hid)) || p.Removed.Contains(hid)) drop.Add(it);
                    }
                foreach (var it in drop)
                {
                    try { BuildLogic.SellItem(it, true, false, false, false); }
                    catch (Exception ex) { CoopPlugin.Error("reconcile: sell " + it.ID, ex); }
                }
            }
            var claimed = new HashSet<long>();
            int stale = 0;
            foreach (var w in p.Items)
            {
                try
                {
                    bool skip;
                    var it = Find(fa, p, w, claimed, !replay, out skip);
                    if (skip) { stale++; continue; }
                    if (it != null) claimed.Add(it.ID);
                    if (it == null)
                    {
                        var def = BuildNet.Def<GameItemDefinition>(w.Def);
                        if (def == null) { CoopPlugin.Say("[coop] room item skipped: unknown definition " + w.Def); continue; }
                        Items.Spawn(def, fa, w.Lp, w.Rot, w.Var, replay ? w.Id : 0, chargeNew && !replay);
                        continue;
                    }
                    // Batch 38b: a stored exhibit (Inventory.ReturnedEntities) put in the blueprint leaves storage the game's way
                    // first (no-op otherwise); an item on a nested area or a door/window the room owns keeps its own area (the
                    // plan's Lp is its LocalPosition there), anything else is moved onto this room's area.
                    InventoryPlace.Unstore(it);
                    var home = HomeArea(fa, it) ?? fa;
                    bool sameArea = it.FloorArea != null && it.FloorArea.Pointer == home.Pointer;
                    if (!sameArea || (it.LocalPosition - w.Lp).sqrMagnitude > 1e-4f || Math.Abs(it.LocalRotation - w.Rot) > 0.01f)
                        Items.MoveTo(it, home, w.Lp, w.Rot);
                }
                catch (Exception ex) { CoopPlugin.Error("reconcile: item " + w.Id, ex); }
            }
            if (stale > 0) CoopPlugin.Say("[coop] edit area " + fa.ID + ": skipped " + stale + " stale item(s) (sold or moved out of the room since the client's blueprint)");
        }

        /// <summary>The local item a plan entry stands for, or null for a new one. Batch 36a, <paramref name="request"/> (a
        /// client's edit on the host): <paramref name="skip"/> when the entry is stale: an item from the host's id range that
        /// is gone here (sold or deleted since the client opened its blueprint: respawning it bought it again), or one that now
        /// stands outside this room (moved out since: moving it back yanked it from another room). A new blueprint item has a
        /// client-local id (GameIds.ClientLocalBase and up).</summary>
        static GameItemInstance Find(FloorAreaInstance fa, RoomPlan p, RoomPlan.It w, HashSet<long> claimed, bool request, out bool skip)
        {
            skip = false;
            var it = BuildNet.Item(w.Id);
            if (it != null && BuildNet.DefId(it.Definition) != w.Def) it = null;
            if (it == null && !p.Full) it = SamePlace(fa, w, claimed);   // a blueprint copy of an unchanged item
            if (!request) return it;
            if (it == null) { if (w.Id > 0 && w.Id < GameIds.ClientLocalBase) skip = true; }
            else if (HomeArea(fa, it) == null && !InventoryPlace.IsStored(it)) skip = true;
            return it;
        }

        /// <summary>Batch 38b: the area a plan item of room area <paramref name="fa"/> stays on, or null when the item stands outside
        /// the room: its FloorArea is <paramref name="fa"/> or a descendant of it (ParentFloorArea chain), or it is one of the
        /// room's OwnedDoors/OwnedWindows (both are listed in the plan by <see cref="RoomPlan.Capture"/>, and a wall item's FloorArea
        /// may be the area on the other side [guess]). Before, only FloorArea == fa counted, so a client's edit dropped items on
        /// a nested area, owned doors on another area and stored exhibits placed in the blueprint as "stale".</summary>
        static FloorAreaInstance HomeArea(FloorAreaInstance fa, GameItemInstance it)
        {
            FloorAreaInstance own = null;
            try { own = it.FloorArea; } catch (Exception) { }
            for (var a = own; a != null; )
            {
                if (a.Pointer == fa.Pointer) return own;
                FloorAreaInstance up = null;
                try { up = a.ParentFloorArea; } catch (Exception) { }
                if (up != null && up.Pointer == a.Pointer) break;
                a = up;
            }
            try { if (own != null && (Contains(fa.OwnedDoors, it) || Contains(fa.OwnedWindows, it))) return own; } catch (Exception) { }
            return null;
        }

        static bool Contains(Il2CppSystem.Collections.Generic.List<GameItemInstance> list, GameItemInstance it)
        {
            if (list == null) return false;
            foreach (var x in list) if (x != null && x.Pointer == it.Pointer) return true;
            return false;
        }

        /// <summary>Batch 36a: what a client's edit plan would buy (the items <see cref="ReconcileItems"/> would spawn).</summary>
        static long NewItemsCost(FloorAreaInstance fa, RoomPlan p)
        {
            long cost = 0;
            var claimed = new HashSet<long>();
            foreach (var w in p.Items)
            {
                try
                {
                    bool skip;
                    var it = Find(fa, p, w, claimed, true, out skip);
                    if (skip) continue;
                    if (it != null) { claimed.Add(it.ID); continue; }
                    var def = BuildNet.Def<GameItemDefinition>(w.Def);
                    if (def != null) cost += def.Cost;
                }
                catch (Exception) { }
            }
            return cost;
        }

        /// <summary>An unclaimed item of the same definition at (almost) the same spot in this area: how a client's blueprint
        /// item is matched when the blueprint holds copies with new ids [guess: whether it does is unknown].</summary>
        static GameItemInstance SamePlace(FloorAreaInstance fa, RoomPlan.It w, HashSet<long> claimed)
        {
            var have = fa.Items;
            if (have == null) return null;
            foreach (var it in have)
            {
                if (it == null || it.ParentItem != null || claimed.Contains(it.ID)) continue;
                if (BuildNet.DefId(it.Definition) != w.Def) continue;
                if ((it.LocalPosition - w.Lp).sqrMagnitude < 0.0025f && Math.Abs(it.LocalRotation - w.Rot) < 0.01f) return it;
            }
            return null;
        }

        static bool Contains(Il2CppSystem.Collections.Generic.List<FloorAreaInstance> list, FloorAreaInstance fa)
        {
            if (list == null) return false;
            foreach (var x in list) if (x != null && x.Pointer == fa.Pointer) return true;
            return false;
        }

        internal static HashSet<long> RoomIds()
        {
            var s = new HashSet<long>();
            foreach (var r in BuildNet.All<RoomInstance>()) s.Add(r.ID);
            return s;
        }
    }

    // ---- intercepts

    /// <summary>The build-mode accept (after the game's own confirmation). Client: send the blueprint, then leave build mode
    /// without building (the room arrives with the host's replay; an edited room is restored until then). Host: report the
    /// finished room.</summary>
    [HarmonyPatch(typeof(CursorModeRoomBuild), nameof(CursorModeRoomBuild.CompleteBuildInternal))]
    static class Room_Complete
    {
        sealed class St { public HashSet<long> Before; public RoomInstance Edited; public long EditedId; }

        static bool Prefix(CursorModeRoomBuild __instance, out object __state)
        {
            __state = null;
            try
            {
                bool reno = renovation(__instance);
                bool edit = __instance.IsInEditModeEdit || reno;
                RoomInstance orig = null;
                try { orig = edit ? (__instance.OriginalRoomInstance ?? __instance.RenovationMainRoomInstance) : null; } catch (Exception) { }
                if (BuildNet.HostCapture)
                {
                    __state = new St { Before = Building.RoomIds(), Edited = orig, EditedId = BuildNet.Id(orig) };
                    Items.InRoomOp++;   // the completion's own item sells/placements are part of this action
                    return true;
                }
                if (!BuildNet.ClientGate) return true;
                var bp = __instance.FloorAreaBP;
                if (bp == null) return true;
                var plan = RoomPlan.Capture(bp, orig, bp.TargetParentFloorArea, bp.TargetFloorAreaDefinition ?? __instance.BuildingDefinition, __instance.RoomDefinition);
                try { plan.Cost = __instance.RoomCurrentTotalValue; } catch (Exception) { }
                var a = BuildNet.New(edit ? ActionKind.EditRoom : ActionKind.BuildRoom);
                if (orig != null)
                {
                    a.Args["room"] = GameIds.Str(orig);
                    plan.RoomId = GameIds.HostId(orig);
                    plan.AreaId = BuildNet.Id(orig.FloorArea);
                    // items sold in build mode are only marked; the game sells them on completion (SellAllSellItems) [guess]
                    try
                    {
                        // via reflection: its type (Il2CppSystem HashSet) lives in Il2CppSystem.Core, which this project does not reference
                        foreach (var o in BuildNet.Enumerate(typeof(CursorModeRoomBuild).GetProperty("_sellItems").GetValue(__instance)))
                        {
                            var it = o as GameItemInstance;
                            if (it != null) plan.Removed.Add(GameIds.HostId(it));
                        }
                    }
                    catch (Exception ex) { CoopPlugin.Error("room edit: sell list", ex); }
                }
                if (reno) { a.Args["reno"] = "1"; Renovations.DescribeRequest(__instance, orig, plan, a); }
                else if (orig != null)
                {
                    // Batch 37b: what the cursor charged (or refunded) for tiles; the host clamps and applies it (TileCost)
                    int tc = 0;
                    try { tc = __instance._buildBaseAndTileCostsApplied; } catch (Exception) { }
                    a.Args["tilecost"] = BuildNet.S(tc);
                }
                a.Args["cost"] = BuildNet.S(plan.Cost);
                a.Blob = plan.ToBytes();
                if (!BuildNet.Request(a)) return true;
                BuildNet.Later(() => BuildLogic.CancelBuildNoPrompt());
                return false;
            }
            catch (Exception ex) { CoopPlugin.Error("Room_Complete.Prefix", ex); return true; }
        }

        static bool renovation(CursorModeRoomBuild c) { try { return c.IsInRenovationEditMode || c.IsInRenovationEditModeNew; } catch (Exception) { return false; } }

        static void Postfix(object __state)
        {
            var st = __state as St;
            if (st == null) return;
            try
            {
                RoomInstance room = st.Edited, replaced = null;
                if (room != null && !TPS.Core.Entities.ManagedEntity.Exists(room)) { replaced = room; room = null; }   // the edit rebuilt the room [guess]
                if (room == null && st.Before != null)
                {
                    foreach (var r in BuildNet.All<RoomInstance>())
                        if (!st.Before.Contains(r.ID) && (room == null || r.ID > room.ID)) room = r;
                }
                if (room == null || room.FloorArea == null) { CoopPlugin.Say("[coop] build: finished room not found, not shared [guess: built later]"); return; }
                var plan = RoomPlan.Capture(room.FloorArea, room);
                plan.Full = true;
                var a = BuildNet.New(st.Edited != null ? ActionKind.EditRoom : ActionKind.BuildRoom);
                a.Args["room"] = GameIds.Str(room);
                a.Args["area"] = GameIds.Str(room.FloorArea);
                if (replaced != null) a.Args["old"] = BuildNet.S(st.EditedId);
                a.Blob = plan.ToBytes();
                BuildNet.Report(a);
            }
            catch (Exception ex) { CoopPlugin.Error("Room_Complete.Postfix", ex); }
        }

        /// <summary>Ends the prefix's InRoomOp scope; a finalizer runs even when the completion throws.</summary>
        static void Finalizer(object __state) { if (__state is St && Items.InRoomOp > 0) Items.InRoomOp--; }
    }

    /// <summary>Room move (pick up and place a whole room).</summary>
    [HarmonyPatch(typeof(CursorModeRoomMove), nameof(CursorModeRoomMove.Place))]
    static class Room_MovePlace
    {
        static bool Prefix(CursorModeRoomMove __instance, out FloorAreaInstance __state)
        {
            __state = null;
            try
            {
                var fa = __instance.FloorArea;
                if (fa == null) return true;
                if (BuildNet.HostCapture) { __state = fa; return true; }
                if (!BuildNet.ClientGate) return true;
                var a = BuildNet.Op("room.move");
                var plan = RoomPlan.Capture(fa, fa.OwnerRoomInstance);
                a.Args["area"] = GameIds.Str(fa);
                a.Blob = plan.ToBytes();
                if (!BuildNet.Request(a)) return true;
                BuildNet.Later(() => __instance.Cancel());
                return false;
            }
            catch (Exception ex) { CoopPlugin.Error("Room_MovePlace.Prefix", ex); return true; }
        }

        static void Postfix(FloorAreaInstance __state)
        {
            if (__state == null) return;
            try
            {
                var plan = RoomPlan.Capture(__state, __state.OwnerRoomInstance);
                plan.Full = true;
                var a = BuildNet.Op("room.move");
                a.Args["area"] = GameIds.Str(__state);
                a.Blob = plan.ToBytes();
                BuildNet.Report(a);
            }
            catch (Exception ex) { CoopPlugin.Error("Room_MovePlace.Postfix", ex); }
        }
    }

    /// <summary>Sell a room (after the game's sell prompt).</summary>
    [HarmonyPatch(typeof(BuildLogic), nameof(BuildLogic.SellBuilding))]
    static class Room_Sell
    {
        static bool Prefix(RoomInstance room, out long __state)
        {
            __state = 0;
            try
            {
                if (room == null) return true;
                if (BuildNet.HostCapture) { __state = room.ID; Items.InRoomOp++; return true; }
                if (BuildNet.ClientGate)
                {
                    var a = BuildNet.New(ActionKind.DeleteRoom);
                    a.Args["room"] = GameIds.Str(room);
                    if (BuildNet.Request(a)) return false;
                }
                return true;
            }
            catch (Exception ex) { CoopPlugin.Error("Room_Sell", ex); return true; }
        }

        static void Postfix(long __state)
        {
            if (__state == 0) return;
            var a = BuildNet.New(ActionKind.DeleteRoom);
            a.Args["room"] = BuildNet.S(__state);
            BuildNet.Report(a);
        }

        static void Finalizer(long __state) { if (__state != 0 && Items.InRoomOp > 0) Items.InRoomOp--; }
    }

    /// <summary>Buy/build a plot (expansion).</summary>
    [HarmonyPatch(typeof(BuildLogic), nameof(BuildLogic.StartBuildPlot))]
    static class Plot_StartBuild
    {
        public struct St { public long Plot, Nid; }

        static bool Prefix(RoomInstance plotRoom, bool builtUp, out St __state)
        {
            __state = default(St);
            try
            {
                if (plotRoom == null) return true;
                // the id counter BEFORE the native run: the clients' replay pins to it, so the plot's new rooms/areas get the host's ids
                if (BuildNet.HostCapture) { __state.Plot = plotRoom.ID; __state.Nid = BuildNet.Stamp(); return true; }
                if (BuildNet.ClientGate)
                {
                    var a = BuildNet.New(ActionKind.BuyPlot);
                    a.Args["plot"] = GameIds.Str(plotRoom);
                    a.Args["up"] = builtUp ? "1" : "0";
                    if (BuildNet.Request(a)) return false;
                }
                return true;
            }
            catch (Exception ex) { CoopPlugin.Error("Plot_StartBuild", ex); return true; }
        }

        static void Postfix(St __state, bool builtUp)
        {
            if (__state.Plot == 0) return;
            var a = BuildNet.New(ActionKind.BuyPlot);
            a.Args["plot"] = BuildNet.S(__state.Plot);
            a.Args["up"] = builtUp ? "1" : "0";
            BuildNet.Report(a, __state.Nid);
        }
    }
}

// Room_CloseGone (a prefix on BuildLogic.OnRoomClose(ref GameEvent.Room.Close)) was removed in batch 26a: Room.Close holds a
// RoomInstance, so the interop wraps it (Il2CppSystem.ValueType) and a hook taking it by ref dies in the trampoline (batch 21).
// Run AC showed the prefix never ran (listeners are called through delegates); the pending-close wait in ApplyDelete
// (UiActions.CloseMayBePending) is what protects the delete.
