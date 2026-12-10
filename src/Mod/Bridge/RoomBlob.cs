using System;
using System.Collections.Generic;
using FullInspector;
using TH20;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    /// <summary>Compact, game-free-looking form of a room blueprint: room definition, footprint bitmap, the items
    /// inside (definition name, local position, rotation, flags) and the wall/floor overrides. Used for BuildRoom and
    /// EditRoom. [IL] built from FloorPlan / RoomTemplateFloorPlan code reading; never run.</summary>
    internal sealed class RoomPlan
    {
        public const int Magic = 0x52503031;   // "RP01"
        public string RoomDef = "";
        public int AnchorX, AnchorY, Width, Height;
        public bool[,] Tiles;
        public string WallOverride = "", FloorOverride = "";
        public List<ItemPlan> Items = new List<ItemPlan>();

        public sealed class ItemPlan
        {
            public string Def = "";
            public Vector3 Pos;
            public float Rot;
            public bool Window, Purchased;
        }

        /// <summary>Reads a FloorPlan (a blueprint before accept, or the final plan of a built room).</summary>
        public static RoomPlan Capture(FloorPlan fp, object wall, object floor)
        {
            var p = new RoomPlan();
            p.RoomDef = Defs.Name(fp.Definition);
            p.AnchorX = fp.Anchor.X; p.AnchorY = fp.Anchor.Y;
            p.Width = fp.Width(); p.Height = fp.Height();
            p.Tiles = new bool[p.Width, p.Height];
            for (int y = 0; y < p.Height; y++) for (int x = 0; x < p.Width; x++) p.Tiles[x, y] = fp[x, y];
            p.WallOverride = Defs.AssetName(wall); p.FloorOverride = Defs.AssetName(floor);
            foreach (RoomItem it in fp.Items)
            {
                RoomItemDefinition d = it.Definition as RoomItemDefinition;
                if (d == null) continue;   // UGC item: not synced
                p.Items.Add(new ItemPlan { Def = Defs.Name(d), Pos = it.LocalPosition, Rot = it.Rotation, Window = it.IsHospitalWindow, Purchased = it.HasBeenPurchased });
            }
            return p;
        }

        public byte[] ToBytes()
        {
            var w = new W().I(Magic).S(RoomDef).I(AnchorX).I(AnchorY).I(Width).I(Height);
            byte[] bits = new byte[(Width * Height + 7) / 8];
            for (int y = 0; y < Height; y++) for (int x = 0; x < Width; x++) if (Tiles[x, y]) { int i = y * Width + x; bits[i >> 3] |= (byte)(1 << (i & 7)); }
            w.Bytes(bits).S(WallOverride).S(FloorOverride).I(Items.Count);
            foreach (ItemPlan it in Items) w.S(it.Def).V3(it.Pos).F(it.Rot).B(it.Window).B(it.Purchased);
            return w.ToArray();
        }

        public static RoomPlan FromBytes(byte[] data)
        {
            var r = new R(data);
            if (r.I() != Magic) throw new FormatException("room blob magic");
            var p = new RoomPlan { RoomDef = r.S(), AnchorX = r.I(), AnchorY = r.I(), Width = r.I(), Height = r.I() };
            if (p.Width < 0 || p.Height < 0 || p.Width > 256 || p.Height > 256) throw new FormatException("room blob size");
            byte[] bits = r.Bytes();
            p.Tiles = new bool[p.Width, p.Height];
            for (int y = 0; y < p.Height; y++) for (int x = 0; x < p.Width; x++) { int i = y * p.Width + x; p.Tiles[x, y] = (bits[i >> 3] & (1 << (i & 7))) != 0; }
            p.WallOverride = r.S(); p.FloorOverride = r.S();
            int n = r.I();
            if (n < 0 || n > 4096) throw new FormatException("room blob items");
            for (int i = 0; i < n; i++) p.Items.Add(new ItemPlan { Def = r.S(), Pos = r.V3(), Rot = r.F(), Window = r.B(), Purchased = r.B() });
            return p;
        }

        /// <summary>Builds a FloorPlan (not yet in the world) through FloorPlan(RoomTemplateFloorPlan,...), the game's
        /// own template constructor. Items keep blob order. Throws with a reason if a definition is unknown.</summary>
        public FloorPlan Build(Level level, Room owner, out string refuse)
        {
            refuse = null;
            RoomDefinition def = Defs.Find<RoomDefinition>(RoomDef);
            if (def == null) { refuse = "unknown room definition " + RoomDef; return null; }
            var t = new RoomTemplateFloorPlan();
            Refl.Set(t, "_tiles", new BoolArray2D { Values = (bool[,])Tiles.Clone() });
            t.Definition = def;
            t.Anchor = new GridCoord(AnchorX, AnchorY);
            t.Walls = null;
            t.Items = new List<RoomTemplateItem>();
            foreach (ItemPlan ip in Items)
            {
                object wrapper = Defs.Wrapper(typeof(RoomItemDefinition), ip.Def);
                if (wrapper == null) { refuse = "unknown item definition " + ip.Def; return null; }
                t.Items.Add(new RoomTemplateItem { Definition = (SharedInstance<RoomItemDefinition>)wrapper, Position = ip.Pos, Rotation = ip.Rot, IsHospitalWindow = ip.Window });
            }
            // The plot the room stands on, found the way CursorRoomBuild does for the first tile of a blueprint:
            // WorldState.GetHospitalMapAtWorldPosition (built hospital maps). GetHospitalPlotAtWorldPosition is a different lookup
            // (only the *unbuilt* maps, for the plot-purchase picker) and returns null on any bought, built plot.
            HospitalMap map = null;
            GridCoord probe = new GridCoord(AnchorX, AnchorY);
            for (int y = 0; y < Height && map == null; y++)
                for (int x = 0; x < Width && map == null; x++)
                {
                    if (!Tiles[x, y]) continue;
                    probe = new GridCoord(AnchorX + x, AnchorY + y);
                    map = level.WorldState.GetHospitalMapAtWorldPosition(probe);
                }
            if (map == null) { refuse = "no built hospital plot under the footprint (first tile " + probe.X + "," + probe.Y + ", " + Width + "x" + Height + ")"; return null; }
            var fp = new FloorPlan(t, level, map);
            fp.OwningRoom = owner;
            fp.RecalculateWalls();
            for (int i = 0; i < Items.Count && i < fp.Items.Count; i++) fp.Items[i].HasBeenPurchased = Items[i].Purchased;
            return fp;
        }
    }
}
