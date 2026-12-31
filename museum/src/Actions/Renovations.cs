extern alias unitycore;
using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using V3 = unitycore::UnityEngine.Vector3;

namespace TpmCoop
{
    /// <summary>Renovations (resizing an existing room in CursorModeRoomBuild's renovation mode: InitAddRenovation /
    /// InitEditRenovation) and the renovation areas they leave under construction.
    ///
    /// A client's renovation [guess throughout; no IL bodies]: the cursor keeps the room's resulting shape
    /// (RenovationResultantFloorArea, or _renovationMainAreaResultantTiles / _renovationMainAreaResultantAnchorGrid) [IL names],
    /// so the request (EditRoom reno=1, sent by Building's Room_Complete) carries:
    ///  * Blob = RoomPlan of the MAIN room with the resulting tiles/anchor/position, no item list, Removed = items it sells,
    ///    items outside the new shape and items on walls that go (GetRenovationMainAreaItemsOutsideResultantArea /
    ///    GetRenovationMainAreaItemsOnPendingDestructionWalls) [IL names]
    ///  * rnew = "def,x,y,z,rot,var;..." items placed in the renovation blueprint, by world position
    ///  * tilecost = CursorModeRoomBuild._buildBaseAndTileCostsApplied (what the cursor deducted for the new tiles) [IL name]
    /// The host applies it at once, as a resize (Building.Reconcile), keeps the remaining items where they stood in the world,
    /// places the new items, charges tilecost after a funds check, and sends the resulting room (Full plan) to everyone. There
    /// is no construction phase for a client's renovation.
    ///
    /// The host's own renovations keep the game's construction-over-time. Mirrored [guess]:
    ///  * op=reno.area main=&lt;FloorAreaInstance.ID&gt; Blob=RoomPlan of the new renovation area: when the host's main area gets
    ///    a renovation area (FloorAreaInstance.AddRenovationArea(area, true)), clients create it with the host's ids and link it
    ///    (SetIsARenovationAreaOf, AddRenovationArea).
    ///  * op=reno.drop main reno: AddRenovationArea(area, false) on the host (cancelled).
    ///  * op=reno.done main reno Blob=Full RoomPlan of the main room: FloorAreaInstance.ApplyCompletedRenovationArea on the
    ///    host; clients merge the same way and then match the host's room exactly.
    /// Progress itself is mirrored by Construction.cs.</summary>
    public static class Renovations
    {
        public static void Register()
        {
            ActionRegistry.OnOp("reno.area", ApplyArea);
            ActionRegistry.OnOp("reno.drop", ApplyDrop);
            ActionRegistry.OnOp("reno.done", ApplyDone);
        }

        /// <summary>The first sibling floor area (same parent) that the plan's new shape would cover, or null. Run AW: the bot's
        /// renovation widened the lowest-id room into its neighbour; the host applied it unchecked, and the client crashed loading
        /// the host's save at its next resync. The room cursor never offers such a shape; a request is checked here.</summary>
        internal static string Overlap(FloorAreaInstance fa, RoomPlan p, bool edges = false)
        {
            FloorAreaInstance parent = null;
            try { parent = fa.ParentFloorArea; } catch (Exception) { }
            return Overlap(parent, fa, p, edges);
        }

        /// <summary>The same check for a plan in <paramref name="parent"/>; <paramref name="skip"/> (may be null: a new room) is the
        /// area the plan replaces.</summary>
        internal static string Overlap(FloorAreaInstance parent, FloorAreaInstance skip, RoomPlan p, bool edges)
        {
            try
            {
                var tiles = BuildNet.Tiles(p.Tiles);
                if (tiles == null || parent == null) return null;
                var mine = new HashSet<long>();
                for (int y = 0; y < tiles.Height; y++)
                    for (int x = 0; x < tiles.Width; x++)
                        if (tiles[x, y]) mine.Add(((long)(p.Anchor.X + x) << 32) ^ (uint)(p.Anchor.Y + y));
                var pt = parent.TilesSelf;   // [guess] a child's anchor counts in its parent's tile grid
                if (pt != null)
                    for (int y = 0; y < tiles.Height; y++)
                        for (int x = 0; x < tiles.Width; x++)
                        {
                            if (!tiles[x, y]) continue;
                            int px = p.Anchor.X + x, py = p.Anchor.Y + y;
                            if (px < 0 || py < 0 || px >= pt.Width || py >= pt.Height || !pt[px, py])
                            {
                                // only the bot's own choice uses this (edges=true): the grid frame is a guess, so a player's
                                // request is not refused on it, only noted
                                if (edges) return "the edge of its building or plot";
                                CoopPlugin.Say("[coop] renovation: a new tile looks outside the parent area (" + px + "," + py + ") [unchecked guess]");
                                goto siblings;
                            }
                        }
            siblings:
                foreach (var sib in GameIds.All<FloorAreaInstance>())
                {
                    if (sib == null || (skip != null && sib.Pointer == skip.Pointer) || sib.ParentFloorArea == null || sib.ParentFloorArea.Pointer != parent.Pointer) continue;
                    var st = sib.TilesSelf; var an = sib.LocalAnchorGrid;
                    if (st == null) continue;
                    for (int y = 0; y < st.Height; y++)
                        for (int x = 0; x < st.Width; x++)
                            if (st[x, y] && mine.Contains(((long)(an.X + x) << 32) ^ (uint)(an.Y + y))) return "floor area " + GameIds.HostId(sib);
                }
            }
            catch (Exception ex) { CoopPlugin.Error("renovation overlap check", ex); }
            return null;
        }

        // ---- a client's renovation

        /// <summary>Client, from Room_Complete's prefix: turn the blueprint plan into "main room after the renovation".</summary>
        public static void DescribeRequest(CursorModeRoomBuild c, RoomInstance orig, RoomPlan plan, PlayerAction a)
        {
            try
            {
                FloorAreaInstance main = null;
                try { main = c.RenovationMainFloorArea; } catch (Exception) { }
                if (main == null && orig != null) main = orig.FloorArea;
                if (main == null) return;
                plan.AreaId = GameIds.HostId(main);
                plan.ParentId = BuildNet.Id(main.ParentFloorArea);
                plan.FaDef = BuildNet.DefId(main.Definition);
                if (orig != null) { plan.RoomId = GameIds.HostId(orig); plan.RoomDef = BuildNet.DefId(orig.Definition); }
                plan.Lp = main.LocalPosition;
                plan.Anchor = main.LocalAnchorGrid;
                plan.Tiles = BuildNet.Tiles(main.TilesSelf);
                FloorAreaInstance res = null;
                try { res = c.RenovationResultantFloorArea; } catch (Exception) { }
                if (res != null && res.TilesSelf != null)
                {
                    plan.Tiles = BuildNet.Tiles(res.TilesSelf);
                    plan.Anchor = res.LocalAnchorGrid;
                    plan.Lp = res.LocalPosition;
                }
                else
                {
                    try
                    {
                        var t = c._renovationMainAreaResultantTiles;
                        if (t != null) { plan.Tiles = BuildNet.Tiles(t); plan.Anchor = c._renovationMainAreaResultantAnchorGrid; }
                    }
                    catch (Exception) { }
                }
                // the blueprint's own items are new items, sent by world position
                var bpItems = new List<GameItemInstance>();
                var bp = c.FloorAreaBP;
                if (bp != null && bp.Items != null)
                    foreach (var it in bp.Items) if (it != null && it.ParentItem == null) bpItems.Add(it);
                plan.Items.Clear();
                plan.Full = false;
                AddRemoved(plan, c.GetRenovationMainAreaItemsOutsideResultantArea());
                AddRemoved(plan, c.GetRenovationMainAreaItemsOnPendingDestructionWalls());
                var sb = new StringBuilder();
                foreach (var it in bpItems)
                {
                    if (sb.Length > 0) sb.Append(';');
                    var wp = it.WorldPosition;
                    sb.Append(BuildNet.S(BuildNet.DefId(it.Definition))).Append(',').Append(BuildNet.V(wp)).Append(',')
                      .Append(BuildNet.F(it.LocalRotation)).Append(',').Append(BuildNet.S(it.VariationID));
                }
                a.Args["rnew"] = sb.ToString();
                int tc = 0;
                try { tc = c._buildBaseAndTileCostsApplied; } catch (Exception) { }
                a.Args["tilecost"] = BuildNet.S(tc);
            }
            catch (Exception ex) { CoopPlugin.Error("renovation request", ex); }
        }

        static void AddRemoved(RoomPlan p, Il2CppSystem.Collections.Generic.HashSet<GameItemInstance> set)
        {
            if (set == null) return;
            foreach (var it in set) { if (it == null) continue; long hid = GameIds.HostId(it); if (!p.Removed.Contains(hid)) p.Removed.Add(hid); }
        }

        /// <summary>Host: perform a client's renovation as an instant resize (see class summary).</summary>
        public static bool ApplyRequest(PlayerAction a, out string refuse)
        {
            refuse = null;
            var p = RoomPlan.Read(a.Blob);
            if (p == null) { refuse = "bad room plan"; return false; }
            var room = BuildNet.Room(p.RoomId);
            var fa = room != null ? room.FloorArea : BuildNet.Area(p.AreaId);
            if (fa == null) { refuse = "that room no longer exists"; return false; }
            if (!Geom.PlanOk(p, "renovation", out refuse)) return false;   // batch 40a
            string other = Overlap(fa, p);
            if (other != null) { refuse = "the room would overlap " + other; return false; }
            var news = ParseNew(a.Get("rnew"));
            long tileCost = Math.Max(0, TileCost.Bounded(fa, p, BuildNet.I(a.Get("tilecost"))));   // batch 37b: clamped to the game's tile prices
            long cost = tileCost;
            foreach (var n in news) { var d = BuildNet.Def<GameItemDefinition>(n.Def); if (d != null) cost += d.Cost; }
            if (!Funds.Check(cost, "the renovation", out refuse)) return false;

            // where everything that stays stands in the world now
            var keep = new Dictionary<long, V3>();
            if (fa.Items != null)
                foreach (var it in fa.Items)
                    if (it != null && it.ParentItem == null && !p.Removed.Contains(GameIds.HostId(it))) keep[it.ID] = it.WorldPosition;

            p.Full = false;
            p.Items.Clear();
            if (!Building.Reconcile(a, p, false, out refuse)) return false;

            foreach (var kv in keep)
            {
                var it = BuildNet.Item(kv.Key);
                if (it == null || (it.WorldPosition - kv.Value).sqrMagnitude < 1e-4f) continue;
                try { it.WorldPosition = kv.Value; it.SyncItemGameObjectWithPosition(); }
                catch (Exception ex) { CoopPlugin.Error("renovation: keep item " + kv.Key, ex); }
            }
            BuildNet.Charge(tileCost, FinanceManager.BudgetType.Building);
            foreach (var n in news)
            {
                var def = BuildNet.Def<GameItemDefinition>(n.Def);
                if (def == null) { CoopPlugin.Say("[coop] renovation item skipped: unknown definition " + n.Def); continue; }
                var it = Items.Spawn(def, fa, new V3(0, 0, 0), n.Rot, n.Var, 0, true);
                if (it == null) continue;
                try { it.WorldPosition = n.Wp; it.SyncItemGameObjectWithPosition(); }
                catch (Exception ex) { CoopPlugin.Error("renovation: place item", ex); }
                Geom.ItemLanded(it, "renovation item");   // batch 40a: warn only
            }
            try { fa.SyncItemsPositionWithGameObject(); } catch (Exception) { }
            var final = RoomPlan.Capture(fa, room);
            final.Full = true;
            a.Blob = final.ToBytes();
            a.Args.Remove("rnew");
            a.Args.Remove("reno");   // clients replay a plain edit of the room
            return true;
        }

        sealed class NewItem { public long Def; public V3 Wp; public float Rot; public int Var; }

        static List<NewItem> ParseNew(string s)
        {
            var res = new List<NewItem>();
            if (string.IsNullOrEmpty(s)) return res;
            foreach (var e in s.Split(';'))
            {
                var p = e.Split(',');
                if (p.Length < 6) continue;
                res.Add(new NewItem
                {
                    Def = BuildNet.L(p[0]),
                    Wp = new V3(BuildNet.Fl(p[1]), BuildNet.Fl(p[2]), BuildNet.Fl(p[3])),
                    Rot = BuildNet.Fl(p[4]),
                    Var = BuildNet.I(p[5], -1),
                });
            }
            return res;
        }

        // ---- the host's renovation areas

        static bool ApplyArea(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            if (!replay) { refuse = "renovation areas come from the host"; return false; }
            var p = RoomPlan.Read(a.Blob);
            var main = BuildNet.Area(BuildNet.L(a.Get("main")));
            if (p == null || main == null) { CoopPlugin.Say("[coop] reno.area: main area " + a.Get("main") + " not here, skipped"); return true; }
            var reno = BuildNet.Area(p.AreaId);
            if (reno == null)
            {
                Items.InRoomOp++;
                try { Building.Create(p, true, out reno, out refuse); }
                finally { Items.InRoomOp--; }
                if (reno == null) { CoopPlugin.Say("[coop] reno.area: could not create (" + refuse + ")"); refuse = null; return true; }
            }
            try
            {
                reno.SetIsARenovationAreaOf(main);
                if (!Contains(main.RenovationAreas, reno)) main.AddRenovationArea(reno, true);
                if (p.Construction && !reno.IsUnderConstruction) reno.SetUnderConstruction(true);
                float prog = BuildNet.Fl(a.Get("prog"));
                if (p.Construction) reno.SetConstructionProgress(prog, true);
            }
            catch (Exception ex) { CoopPlugin.Error("reno.area link", ex); }
            return true;
        }

        static bool ApplyDrop(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            if (!replay) { refuse = "renovation areas come from the host"; return false; }
            var main = BuildNet.Area(BuildNet.L(a.Get("main")));
            var reno = BuildNet.Area(BuildNet.L(a.Get("reno")));
            if (main == null || reno == null) return true;
            try
            {
                main.AddRenovationArea(reno, false);
                var parent = reno.ParentFloorArea;
                if (parent != null) parent.RemoveOwnedFloorArea(reno);
                reno.Destroy();
            }
            catch (Exception ex) { CoopPlugin.Error("reno.drop", ex); }
            return true;
        }

        static bool ApplyDone(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            if (!replay) { refuse = "renovations are finished by the host's builders"; return false; }
            var main = BuildNet.Area(BuildNet.L(a.Get("main")));
            if (main == null) return true;
            var reno = BuildNet.Area(BuildNet.L(a.Get("reno")));
            Items.InRoomOp++;
            try { if (reno != null) main.ApplyCompletedRenovationArea(reno); }
            catch (Exception ex) { CoopPlugin.Error("reno.done merge", ex); }
            finally { Items.InRoomOp--; }
            var p = RoomPlan.Read(a.Blob);
            if (p == null) return true;
            p.Full = true;
            string r;
            Building.Reconcile(a, p, true, out r);
            return true;
        }

        static bool Contains(Il2CppSystem.Collections.Generic.List<FloorAreaInstance> list, FloorAreaInstance fa)
        {
            if (list == null || fa == null) return false;
            foreach (var x in list) if (x != null && x.Pointer == fa.Pointer) return true;
            return false;
        }

        // ---- host capture helpers

        internal static void ReportArea(FloorAreaInstance main, FloorAreaInstance reno)
        {
            if (main == null || reno == null || !BuildNet.HostCapture) return;
            long mainId = main.ID, renoId = reno.ID;
            // next frame: the cursor finishes setting the area up (items, construction) first
            BuildNet.Later(() =>
            {
                var m = BuildNet.Area(mainId); var r = BuildNet.Area(renoId);
                if (m == null || r == null) return;
                var a = BuildNet.Op("reno.area");
                a.Args["main"] = BuildNet.S(mainId);
                try { a.Args["prog"] = BuildNet.F(r.ConstructionProgress); } catch (Exception) { }
                a.Blob = RoomPlan.Capture(r, null).ToBytes();
                Report(a);
            });
        }

        /// <summary>BuildNet.Report from inside BuildNet.Later work (which runs with Suppress set).</summary>
        internal static void Report(PlayerAction a)
        {
            int s = BuildNet.Suppress;
            BuildNet.Suppress = 0;
            try { BuildNet.Report(a); } finally { BuildNet.Suppress = s; }
        }
    }

    // ---- intercepts (host capture; clients never merge or link on their own)

    [HarmonyPatch(typeof(FloorAreaInstance), nameof(FloorAreaInstance.AddRenovationArea))]
    static class Reno_AddArea
    {
        static void Postfix(FloorAreaInstance __instance, FloorAreaInstance renovationArea, bool bAdd)
        {
            try
            {
                if (!BuildNet.HostCapture || renovationArea == null) return;
                if (bAdd) { Renovations.ReportArea(__instance, renovationArea); return; }
                var a = BuildNet.Op("reno.drop");
                a.Args["main"] = GameIds.Str(__instance);
                a.Args["reno"] = GameIds.Str(renovationArea);
                BuildNet.Report(a);
            }
            catch (Exception ex) { CoopPlugin.Error("Reno_AddArea", ex); }
        }
    }

    [HarmonyPatch(typeof(FloorAreaInstance), nameof(FloorAreaInstance.ApplyCompletedRenovationArea))]
    static class Reno_Complete
    {
        static bool Prefix(FloorAreaInstance renovationArea, out long __state)
        {
            __state = 0;
            if (Construction.ClientBlocks()) return false;   // the host's reno.done does it here
            if (BuildNet.HostCapture && renovationArea != null) __state = renovationArea.ID;
            return true;
        }

        static void Postfix(FloorAreaInstance __instance, long __state)
        {
            if (__state == 0) return;
            long mainId = __instance.ID, renoId = __state;
            BuildNet.Later(() =>
            {
                var m = BuildNet.Area(mainId);
                if (m == null) return;
                var a = BuildNet.Op("reno.done");
                a.Args["main"] = BuildNet.S(mainId);
                a.Args["reno"] = BuildNet.S(renoId);
                var room = m.OwnerRoomInstance;
                if (room != null) a.Args["room"] = GameIds.Str(room);
                var p = RoomPlan.Capture(m, room);
                p.Full = true;
                a.Blob = p.ToBytes();
                Renovations.Report(a);
            });
        }
    }
}
