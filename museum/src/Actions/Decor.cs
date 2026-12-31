extern alias unitycore;
using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using V3 = unitycore::UnityEngine.Vector3;
using TPS.Core.Grid;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>Floor tiles, wallpaper and landscaping (all GameSpecific ops, area = FloorAreaInstance.ID, definitions by
    /// ScriptableObjectWithID.ID).
    ///  * op=tiles kind=rect|diag|tri area mat a=x,y b=x,y [anchor=x,y mask=&lt;tiles&gt; shift=n]
    ///    (FloorAreaTileMaterials.ModifyRectangle / ModifyRectangleDiagonal / ModifyTileTriangle) [IL]
    ///  * op=wallpaper kind=add|single|fill|remove area def wc=x,y,rot,side side=n int=0|1
    ///    (FloorAreaWallpaper.Add / AddSingle / ModifyFill / Remove) [IL]
    ///  * op=landscape kind=splat|attr|dozeTerrain|dozeObject|dozeVis area main=0|1 [def brush a b | cells=x,y;...] [add rem rt rp]
    ///    (CursorModeLandscaping.Splat / SplatAttribute / Bulldoze*, replayed through the Landscape methods of the same name) [IL]
    /// These low-level methods are only treated as player actions while the matching cursor mode is active
    /// (BuildLogic.GetCursorModeFloorTiles / GetCursorModeWallpaper; landscaping patches the cursor mode itself) [guess:
    /// the getters return null when that mode is not active]. Only the outermost call of a nest is sent.
    /// The host charges Cost x changed tiles for a client's painting [guess: the cursor mode charges natively].</summary>
    public static class Decor
    {
        public static void Register()
        {
            ActionRegistry.OnOp("tiles", ApplyTiles);
            ActionRegistry.OnOp("wallpaper", ApplyWallpaper);
            ActionRegistry.OnOp("itemwp", ApplyItemWallpaper);
            ActionRegistry.OnOp("landscape", ApplyLandscape);
        }

        internal static int Depth;

        // ---- reverse lookups: which floor area owns this tile-material / wallpaper / landscape object

        static readonly Dictionary<IntPtr, long> _owner = new Dictionary<IntPtr, long>();
        internal static void ResetCache() { _owner.Clear(); }

        internal static FloorAreaInstance OwnerOf(IntPtr obj, Func<FloorAreaInstance, IntPtr[]> parts, out int which)
        {
            which = 0;
            long id;
            if (_owner.TryGetValue(obj, out id))
            {
                var fa = BuildNet.Area(id);
                if (fa != null) { var ps = parts(fa); for (int i = 0; i < ps.Length; i++) if (ps[i] == obj) { which = i; return fa; } }
                _owner.Remove(obj);
            }
            foreach (var fa in BuildNet.All<FloorAreaInstance>())
            {
                IntPtr[] ps;
                try { ps = parts(fa); } catch (Exception) { continue; }
                for (int i = 0; i < ps.Length; i++)
                    if (ps[i] == obj && obj != IntPtr.Zero) { _owner[obj] = fa.ID; which = i; return fa; }
            }
            return null;
        }

        static IntPtr P(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase o) { return o == null ? IntPtr.Zero : o.Pointer; }
        internal static FloorAreaInstance TilesOwner(FloorAreaTileMaterials tm) { int w; return OwnerOf(P(tm), fa => new[] { P(fa.TileMaterials) }, out w); }
        internal static FloorAreaInstance WallpaperOwner(FloorAreaWallpaper wp) { int w; return OwnerOf(P(wp), fa => new[] { P(fa.Wallpaper) }, out w); }
        internal static FloorAreaInstance LandscapeOwner(Landscape l, out int main) { return OwnerOf(P(l), fa => new[] { P(fa.Landscape), P(fa.LandscapeMain) }, out main); }

        internal static bool TilesMode { get { try { return BuildLogic.GetCursorModeFloorTiles() != null; } catch (Exception) { return false; } } }
        internal static bool WallpaperMode { get { try { return BuildLogic.GetCursorModeWallpaper() != null; } catch (Exception) { return false; } } }

        // ---- encoding

        internal static string Wc(WallCoord c) { return BuildNet.S(c.Position.X) + "," + BuildNet.S(c.Position.Y) + "," + BuildNet.S((int)c.Rotation) + "," + BuildNet.S((int)c.Side); }
        internal static WallCoord Wc(string s)
        {
            var p = (s ?? "").Split(',');
            var c = new WallCoord(new GridCoord(BuildNet.I(p.Length > 0 ? p[0] : ""), BuildNet.I(p.Length > 1 ? p[1] : "")), (GridDirection)BuildNet.I(p.Length > 2 ? p[2] : ""));
            c.Side = (WallCustomisationSide)BuildNet.I(p.Length > 3 ? p[3] : "");
            return c;
        }
        internal static string Cells(Il2CppSystem.Collections.Generic.List<GridCoord> cells)
        {
            var sb = new StringBuilder();
            if (cells != null) foreach (var c in cells) { if (sb.Length > 0) sb.Append(';'); sb.Append(BuildNet.G(c)); }
            return sb.ToString();
        }
        internal static Il2CppSystem.Collections.Generic.List<GridCoord> Cells(string s)
        {
            var l = new Il2CppSystem.Collections.Generic.List<GridCoord>();
            if (!string.IsNullOrEmpty(s)) foreach (var part in s.Split(';')) l.Add(BuildNet.G(part));
            return l;
        }

        // ---- handlers

        static bool ApplyTiles(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            var fa = BuildNet.Area(BuildNet.L(a.Get("area")));
            if (fa == null || fa.TileMaterials == null) { refuse = "no floor area " + a.Get("area"); return false; }
            var mat = BuildNet.Def<FloorAreaTileMaterialDefinition>(BuildNet.L(a.Get("mat")));
            if (mat == null) { refuse = "unknown floor material " + a.Get("mat"); return false; }
            int n = 0;
            var tm = fa.TileMaterials;
            // batch 29a: corners, anchor and mask from a peer are checked first; the game walks every tile between the corners
            if (!TilesInputOk(a, out refuse)) return false;
            if (!replay && (a.Get("kind") == "rect" || a.Get("kind") == "diag"))
            {
                // batch 40a: warn only; whether the cursor can hand over a drag that runs past the area's grid is not known
                GridCoord c1 = BuildNet.G(a.Get("a")), c2 = BuildNet.G(a.Get("b"));
                try
                {
                    if (Math.Min(c1.X, c2.X) < 0 || Math.Min(c1.Y, c2.Y) < 0 || Math.Max(c1.X, c2.X) >= tm.Width || Math.Max(c1.Y, c2.Y) >= tm.Height)
                        Geom.Warn("floor tiles " + a.Get("a") + " to " + a.Get("b") + " outside area " + a.Get("area") + "'s " + tm.Width + "x" + tm.Height + " grid");
                }
                catch (Exception) { }
            }
            switch (a.Get("kind"))
            {
                case "rect": tm.ModifyRectangle(BuildNet.G(a.Get("a")), BuildNet.G(a.Get("b")), mat, out n); break;
                case "diag": tm.ModifyRectangleDiagonal(BuildNet.G(a.Get("a")), BuildNet.G(a.Get("b")), BuildNet.G(a.Get("anchor")), BuildNet.Tiles(a.Get("mask")), mat, out n); break;
                case "tri": tm.ModifyTileTriangle(BuildNet.I(a.Get("shift")), BuildNet.G(a.Get("anchor")), mat, out n); break;
                case "flood":
                    {
                        TPS.Core.Grid.NativeGridArray<int> res;
                        if (tm.FloodFillDiagonalsAndWalls(fa, BuildNet.G(a.Get("anchor")), BuildNet.I(a.Get("shift")), mat, out res, out n, a.Get("same") == "1"))
                        {
                            try { tm.ApplyFloodMaterialChanges(fa, res, mat); } finally { try { res.Dispose(); } catch (Exception) { } }
                        }
                        break;
                    }
                default: refuse = "unknown tiles kind " + a.Get("kind"); return false;
            }
            try { fa.OnTilesChanged(true, true, false, false); } catch (Exception ex) { CoopPlugin.Error("tiles refresh", ex); }
            if (!replay) BuildNet.Charge((long)mat.Cost * n, FinanceManager.BudgetType.Building);
            return true;
        }

        /// <summary>itemwp: item, def (0 = erase), left, fill, x, y, z. Wallpaper on a procedural item (a built wall piece):
        /// CursorModeWallpaper.AddItemWallpaper calls item.ProceduralBuilder.SetWallpaper(def or null in bulldoze mode, isLeftSide,
        /// wallPosition, isFill, 2.0) and charges the cost [asm 0x2da3ea0]. It was never shared.</summary>
        static bool ApplyItemWallpaper(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            var item = BuildNet.Item(BuildNet.L(a.Get("item")));
            var pb = item != null ? item.ProceduralBuilder : null;
            if (pb == null) { refuse = "no such wall item " + a.Get("item"); return false; }
            FloorAreaWallpaperDefinition def = null;
            long d = BuildNet.L(a.Get("def"));
            if (d != 0)
            {
                def = BuildNet.Def<FloorAreaWallpaperDefinition>(d);
                if (def == null) { refuse = "unknown wallpaper " + a.Get("def"); return false; }
            }
            var pos = new V3(BuildNet.Fl(a.Get("x")), BuildNet.Fl(a.Get("y")), BuildNet.Fl(a.Get("z")));
            int n = pb.SetWallpaper(def, a.Get("left") == "1", pos, a.Get("fill") == "1", 2f);
            if (!replay && def != null) BuildNet.Charge((long)def.Cost * n, FinanceManager.BudgetType.Building);
            return true;
        }

        static bool ApplyWallpaper(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            var fa = BuildNet.Area(BuildNet.L(a.Get("area")));
            if (fa == null || fa.Wallpaper == null) { refuse = "no floor area " + a.Get("area"); return false; }
            var kind = a.Get("kind");
            FloorAreaWallpaperDefinition def = null;
            if (kind != "remove")
            {
                def = BuildNet.Def<FloorAreaWallpaperDefinition>(BuildNet.L(a.Get("def")));
                if (def == null) { refuse = "unknown wallpaper " + a.Get("def"); return false; }
            }
            var wc = Wc(a.Get("wc"));
            int sideN = BuildNet.I(a.Get("side"));
            // batch 29a: wall coordinate and enums from a peer
            if (!BuildNet.GridOk(wc.Position, "wallpaper") || (int)wc.Rotation < 0 || (int)wc.Rotation >= (int)GridDirection.Max || !Sys.Ok<WallCustomisationSide>((int)wc.Side)
                || !Sys.Ok<WallCustomisationSide>(sideN))
            { refuse = "bad wall coordinate " + a.Get("wc") + " side " + a.Get("side"); Sys.Bad(refuse); return false; }
            var side = (WallCustomisationSide)sideN;
            bool inside = a.Get("int") == "1";
            int n = 0;
            var wp = fa.Wallpaper;
            switch (kind)
            {
                case "add": wp.Add(ref wc, def, out n, side, inside); break;
                case "single": wp.AddSingle(ref wc, def, out n, side, fa, inside); break;
                case "fill": wp.ModifyFill(fa.Walls, wc, def, out n, side, fa, inside); break;
                case "remove": wp.Remove(ref wc, out n, inside); break;
                default: refuse = "unknown wallpaper kind " + kind; return false;
            }
            try { FloorAreaWallpaper.Rebuild(fa); } catch (Exception ex) { CoopPlugin.Error("wallpaper rebuild", ex); }
            if (!replay && def != null) BuildNet.Charge((long)def.Cost * n, FinanceManager.BudgetType.Building);
            return true;
        }

        static bool ApplyLandscape(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            var fa = BuildNet.Area(BuildNet.L(a.Get("area")));
            if (fa == null) { refuse = "no floor area " + a.Get("area"); return false; }
            var l = a.Get("main") == "1" ? fa.LandscapeMain : fa.Landscape;
            if (l == null) { refuse = "that area has no landscape"; return false; }
            bool list = a.Args.ContainsKey("cells");
            var cells = list ? Cells(a.Get("cells")) : null;
            var s = BuildNet.G(a.Get("a"));
            var e = BuildNet.G(a.Get("b"));
            // batch 29a: cells and corners from a peer are in range before the game walks them
            if (list ? !CellsOk(cells) : !BuildNet.RectOk(s, e, "landscape")) { refuse = "landscape cells out of range"; return false; }
            int count = list ? cells.Count : (Math.Abs(e.X - s.X) + 1) * (Math.Abs(e.Y - s.Y) + 1);
            switch (a.Get("kind"))
            {
                case "splat":
                {
                    var def = BuildNet.Def<LandscapeBrushDefinition>(BuildNet.L(a.Get("def")));
                    if (def == null) { refuse = "unknown landscape brush " + a.Get("def"); return false; }
                    int brush = BuildNet.I(a.Get("brush"));
                    if (list) l.Splat(def, brush, cells); else l.Splat(def, brush, s, e);
                    if (!replay) BuildNet.Charge((long)def.Cost * count, FinanceManager.BudgetType.Building);
                    try { l.RaiseLandscapeModifiedEvent(s, e, count, def); } catch (Exception) { }
                    break;
                }
                case "attr":
                {
                    var add = (LandscapeCellAttributeMap.Attributes)BuildNet.I(a.Get("add"));
                    var rem = (LandscapeCellAttributeMap.Attributes)BuildNet.I(a.Get("rem"));
                    bool rt = a.Get("rt") == "1", rp = a.Get("rp") == "1";
                    if (list) l.SplatAttribute(cells, add, rem, rt, rp); else l.SplatAttribute(s, e, add, rem, rt, rp);
                    break;
                }
                case "dozeTerrain": if (list) l.BulldozeTerrain(cells); else l.BulldozeTerrain(s, e); break;
                case "dozeObject": if (list) l.BulldozeLandscapeObject(cells); else l.BulldozeLandscapeObject(s, e); break;
                case "dozeVis": if (list) l.BulldozeTerrainVisibility(cells); else l.BulldozeTerrainVisibility(s, e); break;
                default: refuse = "unknown landscape kind " + a.Get("kind"); return false;
            }
            return true;
        }

        // ---- peer input checks (batch 29a)

        static bool CellsOk(Il2CppSystem.Collections.Generic.List<GridCoord> cells)
        {
            if (cells == null) return false;
            if (cells.Count > BuildNet.MaxRectTiles) { Sys.Bad("landscape list of " + cells.Count + " cells"); return false; }
            for (int i = 0; i < cells.Count; i++) if (!BuildNet.GridOk(cells[i], "landscape cell")) return false;
            return true;
        }

        static bool TilesInputOk(PlayerAction a, out string refuse)
        {
            refuse = null;
            string kind = a.Get("kind");
            bool ok = true;
            if (kind == "rect" || kind == "diag") ok = BuildNet.RectOk(BuildNet.G(a.Get("a")), BuildNet.G(a.Get("b")), "floor tiles");
            if (ok && kind != "rect") ok = BuildNet.GridOk(BuildNet.G(a.Get("anchor")), "floor tiles anchor");
            if (ok && kind == "diag" && !string.IsNullOrEmpty(a.Get("mask")) && BuildNet.Tiles(a.Get("mask")) == null) ok = false;
            if (!ok) refuse = "floor tile edit out of range";
            return ok;
        }

        // ---- shared intercept body

        /// <summary>Prefix body: client sends and blocks, host remembers to report in the postfix. Only the outermost call.</summary>
        internal static bool Gate(bool modeActive, Func<PlayerAction> build, out PlayerAction state)
        {
            state = null;
            bool outer = Depth == 0;
            Depth++;
            if (!outer || !modeActive) return true;
            try
            {
                if (BuildNet.HostCapture) { state = build(); return true; }
                if (!BuildNet.ClientGate) return true;
                var a = build();
                if (a == null) return true;
                return !BuildNet.Request(a);
            }
            catch (Exception ex) { CoopPlugin.Error("decor gate", ex); return true; }
        }

        internal static void Done(PlayerAction state, int changed = 1)
        {
            Depth--;
            if (Depth < 0) Depth = 0;
            if (state != null && changed > 0) BuildNet.Report(state);
        }
    }

    // ---- floor tiles

    [HarmonyPatch(typeof(FloorAreaTileMaterials), nameof(FloorAreaTileMaterials.ModifyRectangle))]
    static class Tiles_Rect
    {
        static bool Prefix(FloorAreaTileMaterials __instance, GridCoord min, GridCoord max, FloorAreaTileMaterialDefinition tileMaterial, ref int numChanged, out PlayerAction __state)
        {
            numChanged = 0;
            return Decor.Gate(Decor.TilesMode, () =>
            {
                var fa = Decor.TilesOwner(__instance);
                if (fa == null) return null;
                var a = BuildNet.Op("tiles");
                a.Args["kind"] = "rect"; a.Args["area"] = GameIds.Str(fa); a.Args["mat"] = BuildNet.S(BuildNet.DefId(tileMaterial));
                a.Args["a"] = BuildNet.G(min); a.Args["b"] = BuildNet.G(max);
                return a;
            }, out __state);
        }
        static void Finalizer(ref int numChanged, PlayerAction __state) { Decor.Done(__state, numChanged); }
    }

    [HarmonyPatch(typeof(FloorAreaTileMaterials), nameof(FloorAreaTileMaterials.ModifyRectangleDiagonal))]
    static class Tiles_Diag
    {
        static bool Prefix(FloorAreaTileMaterials __instance, GridCoord point1, GridCoord point2, GridCoord gridAnchor, GridArray<bool> area, FloorAreaTileMaterialDefinition tileMaterial, ref int numChanged, out PlayerAction __state)
        {
            numChanged = 0;
            return Decor.Gate(Decor.TilesMode, () =>
            {
                var fa = Decor.TilesOwner(__instance);
                if (fa == null) return null;
                var a = BuildNet.Op("tiles");
                a.Args["kind"] = "diag"; a.Args["area"] = GameIds.Str(fa); a.Args["mat"] = BuildNet.S(BuildNet.DefId(tileMaterial));
                a.Args["a"] = BuildNet.G(point1); a.Args["b"] = BuildNet.G(point2); a.Args["anchor"] = BuildNet.G(gridAnchor);
                a.Args["mask"] = BuildNet.Tiles(area);
                return a;
            }, out __state);
        }
        static void Finalizer(ref int numChanged, PlayerAction __state) { Decor.Done(__state, numChanged); }
    }

    [HarmonyPatch(typeof(FloorAreaTileMaterials), nameof(FloorAreaTileMaterials.ModifyTileTriangle))]
    static class Tiles_Tri
    {
        static bool Prefix(FloorAreaTileMaterials __instance, int triangleShift, GridCoord gridAnchor, FloorAreaTileMaterialDefinition tileMaterial, ref int numChanged, out PlayerAction __state)
        {
            numChanged = 0;
            return Decor.Gate(Decor.TilesMode, () =>
            {
                var fa = Decor.TilesOwner(__instance);
                if (fa == null) return null;
                var a = BuildNet.Op("tiles");
                a.Args["kind"] = "tri"; a.Args["area"] = GameIds.Str(fa); a.Args["mat"] = BuildNet.S(BuildNet.DefId(tileMaterial));
                a.Args["shift"] = BuildNet.S(triangleShift); a.Args["anchor"] = BuildNet.G(gridAnchor);
                return a;
            }, out __state);
        }
        static void Finalizer(ref int numChanged, PlayerAction __state) { Decor.Done(__state, numChanged); }
    }

    /// <summary>The floor tool's fill (bucket) mode: CursorModeFloorTiles.OnDragEnd calls FloodFillDiagonalsAndWalls and, when it
    /// finds tiles, ApplyFloodMaterialChanges. Neither went through the rect/diag/tri hooks, so fills were never shared. The gate sits
    /// on the flood search: a blocked client returns false, so the caller applies and charges nothing.</summary>
    [HarmonyPatch(typeof(FloorAreaTileMaterials), nameof(FloorAreaTileMaterials.FloodFillDiagonalsAndWalls))]
    static class Tiles_Flood
    {
        static bool Prefix(FloorAreaInstance area, GridCoord tile, int hitShift, FloorAreaTileMaterialDefinition tileMaterial, ref int numChanged, bool allowSameMaterial, ref bool __result, out PlayerAction __state)
        {
            numChanged = 0;
            bool run = Decor.Gate(Decor.TilesMode, () =>
            {
                if (area == null) return null;
                var a = BuildNet.Op("tiles");
                a.Args["kind"] = "flood"; a.Args["area"] = GameIds.Str(area); a.Args["mat"] = BuildNet.S(BuildNet.DefId(tileMaterial));
                a.Args["shift"] = BuildNet.S(hitShift); a.Args["anchor"] = BuildNet.G(tile); a.Args["same"] = allowSameMaterial ? "1" : "0";
                return a;
            }, out __state);
            if (!run) __result = false;
            return run;
        }
        static void Postfix(ref int numChanged, bool __result, PlayerAction __state) { Decor.Done(__state, __result ? Math.Max(numChanged, 1) : 0); }
    }

    // ---- wallpaper

    static class WpArgs
    {
        public static PlayerAction Make(string kind, FloorAreaInstance fa, WallCoord wc, FloorAreaWallpaperDefinition def, WallCustomisationSide side, bool isInternal)
        {
            if (fa == null) return null;
            var a = BuildNet.Op("wallpaper");
            a.Args["kind"] = kind; a.Args["area"] = GameIds.Str(fa); a.Args["wc"] = Decor.Wc(wc);
            if (def != null) a.Args["def"] = BuildNet.S(BuildNet.DefId(def));
            a.Args["side"] = BuildNet.S((int)side); a.Args["int"] = isInternal ? "1" : "0";
            return a;
        }
    }

    [HarmonyPatch(typeof(FloorAreaWallpaper), nameof(FloorAreaWallpaper.Add))]
    static class Wallpaper_Add
    {
        static bool Prefix(FloorAreaWallpaper __instance, ref WallCoord wallCoord, FloorAreaWallpaperDefinition wallpaper, ref int numChanged, WallCustomisationSide side, bool isInternal, out PlayerAction __state)
        {
            numChanged = 0;
            var wc = wallCoord;
            return Decor.Gate(Decor.WallpaperMode, () => WpArgs.Make("add", Decor.WallpaperOwner(__instance), wc, wallpaper, side, isInternal), out __state);
        }
        static void Finalizer(ref int numChanged, PlayerAction __state) { Decor.Done(__state, numChanged); }
    }

    [HarmonyPatch(typeof(FloorAreaWallpaper), nameof(FloorAreaWallpaper.AddSingle))]
    static class Wallpaper_AddSingle
    {
        static bool Prefix(FloorAreaWallpaper __instance, ref WallCoord wallCoord, FloorAreaWallpaperDefinition wallpaper, ref int numChanged, WallCustomisationSide side, FloorAreaInstance floorArea, bool isInternal, out PlayerAction __state)
        {
            numChanged = 0;
            var wc = wallCoord;
            return Decor.Gate(Decor.WallpaperMode, () => WpArgs.Make("single", floorArea ?? Decor.WallpaperOwner(__instance), wc, wallpaper, side, isInternal), out __state);
        }
        static void Finalizer(ref int numChanged, PlayerAction __state) { Decor.Done(__state, numChanged); }
    }

    [HarmonyPatch(typeof(FloorAreaWallpaper), nameof(FloorAreaWallpaper.ModifyFill))]
    static class Wallpaper_Fill
    {
        static bool Prefix(FloorAreaWallpaper __instance, WallCoord wallCoord, FloorAreaWallpaperDefinition wallpaper, ref int totalChanged, WallCustomisationSide startSide, FloorAreaInstance floorArea, bool isInternal, out PlayerAction __state)
        {
            totalChanged = 0;
            return Decor.Gate(Decor.WallpaperMode, () => WpArgs.Make("fill", floorArea ?? Decor.WallpaperOwner(__instance), wallCoord, wallpaper, startSide, isInternal), out __state);
        }
        static void Finalizer(ref int totalChanged, PlayerAction __state) { Decor.Done(__state, totalChanged); }
    }

    [HarmonyPatch(typeof(FloorAreaWallpaper), nameof(FloorAreaWallpaper.Remove))]
    static class Wallpaper_Remove
    {
        static bool Prefix(FloorAreaWallpaper __instance, ref WallCoord wallCoord, ref int numChanged, bool isInternal, out PlayerAction __state)
        {
            numChanged = 0;
            var wc = wallCoord;
            return Decor.Gate(Decor.WallpaperMode, () => WpArgs.Make("remove", Decor.WallpaperOwner(__instance), wc, null, WallCustomisationSide.None, isInternal), out __state);
        }
        static void Finalizer(ref int numChanged, PlayerAction __state) { Decor.Done(__state, numChanged); }
    }

    /// <summary>The wallpaper cursor's erase. In remove mode (LandscapeManager.PlaceMode == 1) CursorModeWallpaper.AddWallpaper
    /// removes the wall's paper itself: FloorAreaWallpaper.Remove (a one-line Dictionary.Remove) was inlined there, so
    /// Wallpaper_Remove never fires for the player. isInternal is the cursor's _floorAreaFocus != null, as in the game's code.
    /// Paint mode is left to the AddSingle hook.</summary>
    [HarmonyPatch(typeof(CursorModeWallpaper), nameof(CursorModeWallpaper.AddWallpaper))]
    static class Wallpaper_CursorErase
    {
        public sealed class St { public PlayerAction A; }

        static bool Prefix(CursorModeWallpaper __instance, FloorAreaInstance floorArea, ref WallCoord wallCoord, out St __state)
        {
            __state = null;
            try
            {
                var lm = LandscapeManager.Instance;
                if (lm == null || (int)lm.PlaceMode != 1 || floorArea == null) return true;
                var wc = wallCoord;
                bool inside = __instance._floorAreaFocus != null;
                __state = new St();
                return Decor.Gate(Decor.WallpaperMode, () => WpArgs.Make("remove", floorArea, wc, null, WallCustomisationSide.None, inside), out __state.A);
            }
            catch (Exception ex) { CoopPlugin.Error("wallpaper erase", ex); return true; }
        }
        static void Finalizer(St __state) { if (__state != null) Decor.Done(__state.A, 1); }
    }

    [HarmonyPatch(typeof(CursorModeWallpaper), nameof(CursorModeWallpaper.AddItemWallpaper))]
    static class Wallpaper_Item
    {
        static bool Prefix(CursorModeWallpaper __instance, GameItemInstance item, bool isLeftSide, Unity.Mathematics.float3 wallPosition, bool isFill, out PlayerAction __state)
        {
            var pos = wallPosition;
            return Decor.Gate(Decor.WallpaperMode, () =>
            {
                long id = item != null ? GameIds.HostId(item) : 0;
                if (id == 0) return null;
                var lm = LandscapeManager.Instance;
                bool erase = lm != null && (int)lm.PlaceMode == 1;
                var def = erase ? null : __instance.Wallpaper;
                var a = BuildNet.Op("itemwp");
                a.Args["item"] = BuildNet.S(id); a.Args["def"] = BuildNet.S(def != null ? BuildNet.DefId(def) : 0);
                a.Args["left"] = isLeftSide ? "1" : "0"; a.Args["fill"] = isFill ? "1" : "0";
                a.Args["x"] = BuildNet.F(pos.x); a.Args["y"] = BuildNet.F(pos.y); a.Args["z"] = BuildNet.F(pos.z);
                return a;
            }, out __state);
        }
        static void Finalizer(PlayerAction __state) { Decor.Done(__state, 1); }
    }

    // ---- landscaping (the cursor mode's own methods: they only run for the player)

    static class LsArgs
    {
        public static PlayerAction Make(string kind, Landscape l, GridCoord? s, GridCoord? e, Il2CppSystem.Collections.Generic.List<GridCoord> cells)
        {
            int main;
            var fa = Decor.LandscapeOwner(l, out main);
            if (fa == null) return null;
            var a = BuildNet.Op("landscape");
            a.Args["kind"] = kind; a.Args["area"] = GameIds.Str(fa); a.Args["main"] = main == 1 ? "1" : "0";
            if (cells != null) a.Args["cells"] = Decor.Cells(cells);
            if (s.HasValue) a.Args["a"] = BuildNet.G(s.Value);
            if (e.HasValue) a.Args["b"] = BuildNet.G(e.Value);
            return a;
        }
        public static PlayerAction Brush(PlayerAction a, LandscapeBrush brush)
        {
            if (a == null || brush == null) return null;
            a.Args["def"] = BuildNet.S(BuildNet.DefId(brush.Definition));
            a.Args["brush"] = BuildNet.S(brush.BrushID);
            return a;
        }
    }

    [HarmonyPatch(typeof(CursorModeLandscaping), nameof(CursorModeLandscaping.Splat), new[] { typeof(Landscape), typeof(LandscapeBrush), typeof(GridCoord), typeof(GridCoord) })]
    static class Land_SplatRect
    {
        static bool Prefix(Landscape landscape, LandscapeBrush brush, GridCoord start, GridCoord end, out PlayerAction __state)
        { return Decor.Gate(true, () => LsArgs.Brush(LsArgs.Make("splat", landscape, start, end, null), brush), out __state); }
        static void Finalizer(PlayerAction __state) { Decor.Done(__state); }
    }

    [HarmonyPatch(typeof(CursorModeLandscaping), nameof(CursorModeLandscaping.Splat), new[] { typeof(Landscape), typeof(LandscapeBrush), typeof(Il2CppSystem.Collections.Generic.List<GridCoord>) })]
    static class Land_SplatCells
    {
        static bool Prefix(Landscape landscape, LandscapeBrush brush, Il2CppSystem.Collections.Generic.List<GridCoord> cells, out PlayerAction __state)
        { return Decor.Gate(true, () => LsArgs.Brush(LsArgs.Make("splat", landscape, null, null, cells), brush), out __state); }
        static void Finalizer(PlayerAction __state) { Decor.Done(__state); }
    }

    [HarmonyPatch(typeof(CursorModeLandscaping), nameof(CursorModeLandscaping.SplatAttribute), new[] { typeof(Landscape), typeof(GridCoord), typeof(GridCoord), typeof(LandscapeCellAttributeMap.Attributes), typeof(LandscapeCellAttributeMap.Attributes), typeof(bool), typeof(bool) })]
    static class Land_AttrRect
    {
        static bool Prefix(Landscape landscape, GridCoord start, GridCoord end, LandscapeCellAttributeMap.Attributes attributeToAdd, LandscapeCellAttributeMap.Attributes attributeToRemove, bool rebuildTerrain, bool rebuildPaths, out PlayerAction __state)
        {
            return Decor.Gate(true, () =>
            {
                var a = LsArgs.Make("attr", landscape, start, end, null);
                if (a == null) return null;
                a.Args["add"] = BuildNet.S((int)attributeToAdd); a.Args["rem"] = BuildNet.S((int)attributeToRemove);
                a.Args["rt"] = rebuildTerrain ? "1" : "0"; a.Args["rp"] = rebuildPaths ? "1" : "0";
                return a;
            }, out __state);
        }
        static void Finalizer(PlayerAction __state) { Decor.Done(__state); }
    }

    [HarmonyPatch(typeof(CursorModeLandscaping), nameof(CursorModeLandscaping.SplatAttribute), new[] { typeof(Landscape), typeof(Il2CppSystem.Collections.Generic.List<GridCoord>), typeof(LandscapeCellAttributeMap.Attributes), typeof(LandscapeCellAttributeMap.Attributes), typeof(bool), typeof(bool) })]
    static class Land_AttrCells
    {
        static bool Prefix(Landscape landscape, Il2CppSystem.Collections.Generic.List<GridCoord> cells, LandscapeCellAttributeMap.Attributes attributeToAdd, LandscapeCellAttributeMap.Attributes attributeToRemove, bool rebuildTerrain, bool rebuildPaths, out PlayerAction __state)
        {
            return Decor.Gate(true, () =>
            {
                var a = LsArgs.Make("attr", landscape, null, null, cells);
                if (a == null) return null;
                a.Args["add"] = BuildNet.S((int)attributeToAdd); a.Args["rem"] = BuildNet.S((int)attributeToRemove);
                a.Args["rt"] = rebuildTerrain ? "1" : "0"; a.Args["rp"] = rebuildPaths ? "1" : "0";
                return a;
            }, out __state);
        }
        static void Finalizer(PlayerAction __state) { Decor.Done(__state); }
    }

    [HarmonyPatch(typeof(CursorModeLandscaping), nameof(CursorModeLandscaping.BulldozeTerrain), new[] { typeof(Landscape), typeof(GridCoord), typeof(GridCoord) })]
    static class Land_DozeTerrainRect
    {
        static bool Prefix(Landscape landscape, GridCoord start, GridCoord end, out PlayerAction __state) { return Decor.Gate(true, () => LsArgs.Make("dozeTerrain", landscape, start, end, null), out __state); }
        static void Finalizer(PlayerAction __state) { Decor.Done(__state); }
    }

    [HarmonyPatch(typeof(CursorModeLandscaping), nameof(CursorModeLandscaping.BulldozeTerrain), new[] { typeof(Landscape), typeof(Il2CppSystem.Collections.Generic.List<GridCoord>) })]
    static class Land_DozeTerrainCells
    {
        static bool Prefix(Landscape landscape, Il2CppSystem.Collections.Generic.List<GridCoord> cells, out PlayerAction __state) { return Decor.Gate(true, () => LsArgs.Make("dozeTerrain", landscape, null, null, cells), out __state); }
        static void Finalizer(PlayerAction __state) { Decor.Done(__state); }
    }

    [HarmonyPatch(typeof(CursorModeLandscaping), nameof(CursorModeLandscaping.BulldozeLandscapeObject), new[] { typeof(Landscape), typeof(GridCoord), typeof(GridCoord) })]
    static class Land_DozeObjectRect
    {
        static bool Prefix(Landscape landscape, GridCoord start, GridCoord end, out PlayerAction __state) { return Decor.Gate(true, () => LsArgs.Make("dozeObject", landscape, start, end, null), out __state); }
        static void Finalizer(PlayerAction __state) { Decor.Done(__state); }
    }

    [HarmonyPatch(typeof(CursorModeLandscaping), nameof(CursorModeLandscaping.BulldozeLandscapeObject), new[] { typeof(Landscape), typeof(Il2CppSystem.Collections.Generic.List<GridCoord>) })]
    static class Land_DozeObjectCells
    {
        static bool Prefix(Landscape landscape, Il2CppSystem.Collections.Generic.List<GridCoord> cells, out PlayerAction __state) { return Decor.Gate(true, () => LsArgs.Make("dozeObject", landscape, null, null, cells), out __state); }
        static void Finalizer(PlayerAction __state) { Decor.Done(__state); }
    }

    [HarmonyPatch(typeof(CursorModeLandscaping), nameof(CursorModeLandscaping.BulldozeTerrainVisibility), new[] { typeof(Landscape), typeof(GridCoord), typeof(GridCoord) })]
    static class Land_DozeVisRect
    {
        static bool Prefix(Landscape landscape, GridCoord start, GridCoord end, out PlayerAction __state) { return Decor.Gate(true, () => LsArgs.Make("dozeVis", landscape, start, end, null), out __state); }
        static void Finalizer(PlayerAction __state) { Decor.Done(__state); }
    }

    [HarmonyPatch(typeof(CursorModeLandscaping), nameof(CursorModeLandscaping.BulldozeTerrainVisibility), new[] { typeof(Landscape), typeof(Il2CppSystem.Collections.Generic.List<GridCoord>) })]
    static class Land_DozeVisCells
    {
        static bool Prefix(Landscape landscape, Il2CppSystem.Collections.Generic.List<GridCoord> cells, out PlayerAction __state) { return Decor.Gate(true, () => LsArgs.Make("dozeVis", landscape, null, null, cells), out __state); }
        static void Finalizer(PlayerAction __state) { Decor.Done(__state); }
    }
}
