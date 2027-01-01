extern alias unitycore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using HarmonyLib;
using Il2CppInterop.Runtime;
using TPS.Core.Entities;
using TPS.Core.Grid;
using TPS.Core.Serialisation;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using V3 = unitycore::UnityEngine.Vector3;

namespace TpmCoop
{
    /// <summary>Shared plumbing for the building and item actions (Items.cs, Building.cs, Decor.cs).
    ///
    /// Contract (same as Hospital's GameBridge.Gate, see src/Mod/Bridge/GameBridge.cs):
    ///  * Solo, or our own Apply (MuseumBridge.Applying): intercepts let the game run, nothing is sent.
    ///  * Client: the prefix builds a PlayerAction and <see cref="Request"/>s it, then skips the game's code; the host's
    ///    confirmed copy comes back through the registered handler with replay=true.
    ///  * Host: the game runs natively; a postfix <see cref="Report"/>s what happened with Args["done"]="1" so the session
    ///    only broadcasts it. Handlers return true at once for done=1 when replay=false (it already happened).
    ///  * When the host applies a client's request, the handler writes the resulting ids into a.Args/a.Blob before
    ///    returning: CoopSession serialises the action AFTER Apply, so clients replay with the host's ids.
    ///
    /// Ids: objects are named by the game's own ManagedEntity.ID (long). They are written to saves
    /// (RoomSaveData.Id / FloorAreaId, ItemSaveData) and the GameItemInstance/FloorAreaInstance/RoomInstance constructors
    /// take a savedID [IL], so a replay creates its objects with the host's ids: save-stable [IL]. If an id is already used
    /// locally by something else (a client-only visitor), the object is created with a fresh id and the pair is kept in
    /// <see cref="Map"/> [guess: should be rare once visitors are host-owned]. Definitions are named by
    /// ScriptableObjectWithID.ID [IL; RoomSaveData.DefinitionID uses the same ids]. The id and definition helpers here forward to
    /// GameIds (src/Ids/GameIds.cs), the single id service.</summary>
    public static class BuildNet
    {
        public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Set while the bridge itself drives game code from an intercept's deferred work (e.g. cancelling the
        /// client's cursor after a request) so our own intercepts ignore it.</summary>
        public static int Suppress;

        static bool Live
        {
            get
            {
                var b = MuseumBridge.Instance;
                return Runner.Session != null && b != null && b.InLevel;
            }
        }

        /// <summary>Client: this local action must become a request (and the game's code be skipped).</summary>
        public static bool ClientGate { get { return !MuseumBridge.Applying && Suppress == 0 && Runner.IsClient && Live; } }

        /// <summary>Host: this native action must be reported to clients after it ran.</summary>
        public static bool HostCapture { get { return !MuseumBridge.Applying && Suppress == 0 && Runner.IsHost && Live; } }

        public static PlayerAction New(ActionKind kind) { return new PlayerAction { Kind = kind }; }
        public static PlayerAction Op(string op) { return ActionRegistry.Op(op); }

        /// <summary>Client: send the request. Returns true when sent (caller skips the game's code).</summary>
        public static bool Request(PlayerAction a)
        {
            if (!ClientGate) return false;
            try
            {
                var b = MuseumBridge.Instance;
                a.Player = b.LocalPlayer;
                if (ClientRequests.Repeat(a)) return true;   // batch 30c: a double click's second request is not sent
                string deny = ClientRequests.LocalDeny(a);   // batch 41b: the host would refuse it; say so now and keep the game's code off
                if (deny != null) { ClientRequests.OnRefused(a, deny); return true; }
                Log("request", a);
                Runner.Session.Submit(a);
                return true;
            }
            catch (Exception ex) { CoopPlugin.Error("request " + a.Kind, ex); return false; }
        }

        /// <summary>Host prefix of an intercept whose native run creates objects: the id counter before that run. Keep it (e.g. in
        /// __state) and pass it to <see cref="Report(PlayerAction, long)"/>; the handler replays under GameIds.Pin(a).</summary>
        public static long Stamp() { return GameIds.Next; }

        /// <summary>Host: broadcast something the game already did natively, with the id counter <paramref name="nid"/> taken in the
        /// prefix (<see cref="Stamp"/>), so the clients' replay creates the same ids. A report built in a postfix cannot stamp itself
        /// (the counter has moved by then), and MuseumBridge.Apply returns for done=1 before it would stamp.</summary>
        public static void Report(PlayerAction a, long nid)
        {
            if (nid > 0 && !a.Args.ContainsKey(GameIds.ArgKey)) a.Args[GameIds.ArgKey] = S(nid);
            Report(a);
        }

        /// <summary>Host: broadcast something the game already did natively. Actions whose replay creates objects must carry the
        /// counter from before the native run: use <see cref="Report(PlayerAction, long)"/>.</summary>
        public static void Report(PlayerAction a)
        {
            if (!HostCapture) return;
            try
            {
                a.Args["done"] = "1";
                a.Player = 0;
                Log("report", a);
                Runner.Session.Submit(a);
            }
            catch (Exception ex) { CoopPlugin.Error("report " + a.Kind, ex); }
        }

        /// <summary>First line of every handler: the host's own native action needs no apply.</summary>
        public static bool AlreadyDone(PlayerAction a, bool replay) { return !replay && a.Get("done") == "1"; }

        static void Log(string what, PlayerAction a)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var kv in a.Args) { if (sb.Length > 0) sb.Append(' '); sb.Append(kv.Key).Append('=').Append(kv.Value.Length > 60 ? kv.Value.Substring(0, 60) + "…" : kv.Value); }
            CoopPlugin.Say("[coop] build " + what + " " + a.Kind + " " + sb + (a.Blob != null ? " blob=" + a.Blob.Length + "b" : ""));
        }

        // ---- deferred work: run on the next frame from our own GameApp.Update postfix (never inside the game method
        // that was just intercepted)

        // Batch 26b: each piece of work carries the level epoch it was queued in. A level load or exit starts a new epoch, and work
        // from an older one (or any work while no level is up) is dropped: it names objects or ids of a level that is gone (a
        // payrise salary, a queue lane to restore, a staff.jobs retry chain, a reno capture).
        struct LaterWork { public Action A; public int Epoch; }
        static readonly List<LaterWork> _later = new List<LaterWork>();
        static int _epoch;
        public static void Later(Action a) { Later(a, _epoch); }
        static void Later(Action a, int epoch) { if (a == null) return; lock (_later) _later.Add(new LaterWork { A = a, Epoch = epoch }); }

        /// <summary>A level was loaded or is being left: queued work from before is dropped.</summary>
        internal static void NewLevel(string why)
        {
            int n;
            lock (_later) { _epoch++; n = _later.Count; _later.Clear(); }
            ItemsExtra.ProcCancelPending = 0;   // batch 29c: its reset lived in the dropped work; left raised, no later proc cancel was queued
            ClientRequests.Reset();   // batch 30c
            if (n > 0) CoopPlugin.Say("[coop] deferred: " + n + " piece(s) of work from before the " + why + " dropped");
        }

        /// <summary>Frames seen by our GameApp.Update postfix (after the game's GameSystems.Update ran its delayed events).</summary>
        public static int Frame;

        /// <summary>Run after the game's delayed events of the next <paramref name="frames"/> frames have been processed.</summary>
        public static void LaterFrames(int frames, Action a) { LaterFrames(frames, a, _epoch); }

        static void LaterFrames(int frames, Action a, int epoch)
        {
            if (frames <= 1) { Later(a, epoch); return; }
            Later(() => LaterFrames(frames - 1, a, epoch), epoch);
        }

        internal static void RunLater()
        {
            Frame++;
            LaterWork[] todo;
            lock (_later) { if (_later.Count == 0) return; todo = _later.ToArray(); _later.Clear(); }
            bool up = Sys.LevelUp;
            int stale = 0;
            // Batch 29c: work of the current epoch waits (is queued again) while no level is up instead of being dropped. Work queued
            // by load listeners after Build_LevelLoad's NewLevel (still LoadingLevel) belongs to the new level and must run once it is
            // up; anything left from before is cleared by the next NewLevel (every load and exit calls it).
            if (!up)
            {
                lock (_later)
                {
                    var keep = new List<LaterWork>();
                    foreach (var w in todo) { if (w.Epoch == _epoch) keep.Add(w); else stale++; }
                    _later.InsertRange(0, keep);
                }
                if (stale > 0) CoopPlugin.Say("[coop] deferred: " + stale + " piece(s) of work dropped (queued for an older level)");
                return;
            }
            Suppress++;
            try
            {
                foreach (var w in todo)
                {
                    if (w.Epoch != _epoch) { stale++; continue; }
                    try { w.A(); } catch (Exception ex) { CoopPlugin.Error("build deferred", ex); }
                }
            }
            finally { Suppress--; }
            if (stale > 0) CoopPlugin.Say("[coop] deferred: " + stale + " piece(s) of work dropped (queued for an older level)");
        }

        // ---- ids: thin forwarders to GameIds (the single id service, src/Ids/GameIds.cs)

        public static void Map(long hostId, long localId) { GameIds.Map(hostId, localId); }
        public static long Local(long hostId) { return GameIds.Local(hostId); }
        public static long HostOf(long localId) { return GameIds.HostOf(localId); }
        /// <summary>Forget the id map and definition caches (a new level or a resync from the host's save makes all ids equal again).</summary>
        public static void ResetIds() { GameIds.ResetMap(); GameIds.ClearDefs(); }

        /// <summary>The host's id of an object (what goes on the wire; on the host the same as its own id). Live 2026-12-15 (run S):
        /// the client's ids of museum objects from the host's save differ from the host's (IdAlign), so a client must send host ids.</summary>
        public static long Id(ManagedEntity e) { return GameIds.HostId(e); }
        public static string S(long v) { return v.ToString(Inv); }
        public static string S(int v) { return v.ToString(Inv); }
        public static string F(float v) { return v.ToString("R", Inv); }
        public static long L(string s) { long v; return long.TryParse(s, NumberStyles.Integer, Inv, out v) ? v : 0; }
        public static int I(string s, int d = 0) { int v; return int.TryParse(s, NumberStyles.Integer, Inv, out v) ? v : d; }
        /// <summary>Batch 29a: "NaN" and "Infinity" parse; from a peer they read as 0 like any other unreadable number.</summary>
        public static float Fl(string s) { float v; return float.TryParse(s, NumberStyles.Float, Inv, out v) && Sys.Finite(v) ? v : 0f; }

        public static string V(V3 v) { return F(v.x) + "," + F(v.y) + "," + F(v.z); }
        /// <summary>A position from a peer. Batch 29a: a component past Sys.MaxCoord (a float that would overflow a grid cast in game
        /// code) makes it (0,0,0), the same as an unreadable one, and is logged.</summary>
        public static V3 V(string s)
        {
            var p = (s ?? "").Split(',');
            if (p.Length != 3) return new V3(0, 0, 0);
            float x = Fl(p[0]), y = Fl(p[1]), z = Fl(p[2]);
            if (!Sys.Pos(x, y, z)) { Sys.Bad("position " + s); return new V3(0, 0, 0); }
            return new V3(x, y, z);
        }

        /// <summary>Largest grid coordinate (either sign) and tile grid side a peer may name; a level is a few hundred tiles across.</summary>
        /// Batch 29c: loosened from 4096 / 2^20. Landscape edits count in cells (cLandscapeCellsPerTile per tile side, value not
        /// read), so a big level's landscape rectangle can be several times its tile size; these stay far below int overflow.
        public const int MaxGrid = 16384;
        /// <summary>Most tiles one rectangle edit may cover (a wedge guard: game code walks every tile of it).</summary>
        public const long MaxRectTiles = 1L << 24;

        /// <summary>Batch 29a: a grid coordinate from a peer is within <see cref="MaxGrid"/>; logs and returns false otherwise.</summary>
        public static bool GridOk(GridCoord c, string what)
        {
            if (c.X >= -MaxGrid && c.X <= MaxGrid && c.Y >= -MaxGrid && c.Y <= MaxGrid) return true;
            Sys.Bad(what + " grid coordinate " + c.X + "," + c.Y);
            return false;
        }

        /// <summary>Both corners in range and at most <see cref="MaxRectTiles"/> tiles between them.</summary>
        public static bool RectOk(GridCoord a, GridCoord b, string what)
        {
            if (!GridOk(a, what) || !GridOk(b, what)) return false;
            long n = (long)(Math.Abs(b.X - a.X) + 1) * (Math.Abs(b.Y - a.Y) + 1);
            if (n <= MaxRectTiles) return true;
            Sys.Bad(what + " rectangle of " + n + " tiles");
            return false;
        }
        public static string G(GridCoord c) { return S(c.X) + "," + S(c.Y); }
        public static GridCoord G(string s)
        {
            var p = (s ?? "").Split(',');
            return new GridCoord(p.Length > 0 ? I(p[0]) : 0, p.Length > 1 ? I(p[1]) : 0);
        }

        /// <summary>The live level entity with this (host) id, or null.</summary>
        public static ManagedEntity Ent(long hostId) { return GameIds.Ent(hostId); }
        public static GameItemInstance Item(long id) { return GameIds.Item(id); }
        public static FloorAreaInstance Area(long id) { return GameIds.FloorArea(id); }
        public static RoomInstance Room(long id) { return GameIds.Room(id); }
        public static Il2CppSystem.Nullable<long> SavedId(long hostId) { return GameIds.SavedId(hostId); }
        public static void Bind(long hostId, ManagedEntity made) { GameIds.Bind(hostId, made); }
        public static List<T> All<T>() where T : ManagedEntity { return GameIds.All<T>(); }

        /// <summary>Walk an interop collection through reflection (for collection types from assemblies we do not reference).</summary>
        public static IEnumerable<object> Enumerate(object coll)
        {
            if (coll == null) yield break;
            var e = coll.GetType().GetMethod("GetEnumerator", Type.EmptyTypes).Invoke(coll, null);
            if (e == null) yield break;
            var t = e.GetType();
            var move = t.GetMethod("MoveNext", Type.EmptyTypes);
            var cur = t.GetProperty("Current");
            while ((bool)move.Invoke(e, null)) yield return cur.GetValue(e);
        }

        // ---- definitions (ScriptableObjectWithID.ID): forwarders to GameIds

        public static long DefId(ScriptableObjectWithID d) { return GameIds.DefId(d); }
        public static T Def<T>(long id) where T : ScriptableObjectWithID { return GameIds.Def<T>(id); }

        // ---- tile grids (GridArray<bool>) as text "w,h,base64bits"

        public static string Tiles(GridArray<bool> g)
        {
            if (g == null) return "";
            int w = g.Width, h = g.Height;
            var bits = new byte[(w * h + 7) / 8];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (g[x, y]) { int i = y * w + x; bits[i >> 3] |= (byte)(1 << (i & 7)); }
            return S(w) + "," + S(h) + "," + Convert.ToBase64String(bits);
        }

        public static GridArray<bool> Tiles(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            var p = s.Split(new[] { ',' }, 3);
            if (p.Length < 3) return null;
            int w = I(p[0]), h = I(p[1]);
            // batch 29a: the size comes from a peer; a negative or huge one must not reach the game's native array allocation, and a
            // bad base64 tail is a refusal, not a throw into the handler's caller
            if (w < 0 || h < 0 || w > MaxGrid || h > MaxGrid || (long)w * h > MaxRectTiles) { Sys.Bad("tile grid " + w + "x" + h); return null; }
            byte[] bits;
            try { bits = Convert.FromBase64String(p[2]); }
            catch (FormatException) { Sys.Bad("tile grid bits are not base64"); return null; }
            var g = new GridArray<bool>(w, h);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    g[x, y] = (i >> 3) < bits.Length && (bits[i >> 3] & (1 << (i & 7))) != 0;
                }
            return g;
        }

        public static bool SameTiles(GridArray<bool> a, GridArray<bool> b)
        {
            if (a == null || b == null) return a == b;
            return Tiles(a) == Tiles(b);
        }

        // ---- money: the host charges for work it builds on a client's behalf when no game code did [guess]

        public static void Charge(long amount, FinanceManager.BudgetType type)
        {
            if (amount <= 0 || !Runner.IsHost) return;
            try
            {
                var fm = FinanceManager.Instance;
                if (fm != null) fm.ModifyBalance(-amount, type, new Il2CppSystem.Nullable<V3>(), null, null);
            }
            catch (Exception ex) { CoopPlugin.Error("charge " + amount, ex); }
        }
    }

    /// <summary>A new level: ids and definition caches start over.</summary>
    [HarmonyPatch(typeof(BuildLogic), nameof(BuildLogic.OnLevelLoad))]
    static class Build_LevelLoad
    {
        static void Postfix() { BuildNet.NewLevel("level load"); BuildNet.ResetIds(); Decor.ResetCache(); Items.InRoomOp = 0; Decor.Depth = 0; }
    }

    /// <summary>Runs <see cref="BuildNet.Later"/> work once per frame (a second postfix on the same per-frame method the
    /// session pump uses).</summary>
    [HarmonyPatch(typeof(GameApp), nameof(GameApp.Update))]
    static class Build_LaterPump
    {
        static void Postfix() { BuildNet.RunLater(); }
    }
}
