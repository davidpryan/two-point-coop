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
    /// ScriptableObjectWithID.ID [IL; RoomSaveData.DefinitionID uses the same ids].
    /// TODO(unify): move the id lookups into worker C's museum/src/Ids/GameIds.cs once it exists.</summary>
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
                Log("request", a);
                Runner.Session.Submit(a);
                return true;
            }
            catch (Exception ex) { CoopPlugin.Error("request " + a.Kind, ex); return false; }
        }

        /// <summary>Host: broadcast something the game already did natively.</summary>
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

        static readonly List<Action> _later = new List<Action>();
        public static void Later(Action a) { lock (_later) _later.Add(a); }

        internal static void RunLater()
        {
            Action[] todo;
            lock (_later) { if (_later.Count == 0) return; todo = _later.ToArray(); _later.Clear(); }
            Suppress++;
            try { foreach (var a in todo) { try { a(); } catch (Exception ex) { CoopPlugin.Error("build deferred", ex); } } }
            finally { Suppress--; }
        }

        // ---- ids

        /// <summary>host id -> local id, only for objects that could not get the host's id on this copy.</summary>
        static readonly Dictionary<long, long> _map = new Dictionary<long, long>();
        static readonly Dictionary<long, long> _back = new Dictionary<long, long>();
        public static void Map(long hostId, long localId) { if (hostId != localId && hostId != 0) { _map[hostId] = localId; _back[localId] = hostId; } }
        public static long Local(long hostId) { long l; return _map.TryGetValue(hostId, out l) ? l : hostId; }
        public static long HostOf(long localId) { long h; return _back.TryGetValue(localId, out h) ? h : localId; }
        /// <summary>Forget the id map (a new level or a resync from the host's save makes all ids equal again).</summary>
        public static void ResetIds() { _map.Clear(); _back.Clear(); _defs.Clear(); }

        public static long Id(ManagedEntity e) { return e == null ? 0 : e.ID; }
        public static string S(long v) { return v.ToString(Inv); }
        public static string S(int v) { return v.ToString(Inv); }
        public static string F(float v) { return v.ToString("R", Inv); }
        public static long L(string s) { long v; return long.TryParse(s, NumberStyles.Integer, Inv, out v) ? v : 0; }
        public static int I(string s, int d = 0) { int v; return int.TryParse(s, NumberStyles.Integer, Inv, out v) ? v : d; }
        public static float Fl(string s) { float v; return float.TryParse(s, NumberStyles.Float, Inv, out v) ? v : 0f; }

        public static string V(V3 v) { return F(v.x) + "," + F(v.y) + "," + F(v.z); }
        public static V3 V(string s)
        {
            var p = (s ?? "").Split(',');
            return p.Length == 3 ? new V3(Fl(p[0]), Fl(p[1]), Fl(p[2])) : new V3(0, 0, 0);
        }
        public static string G(GridCoord c) { return S(c.X) + "," + S(c.Y); }
        public static GridCoord G(string s)
        {
            var p = (s ?? "").Split(',');
            return new GridCoord(p.Length > 0 ? I(p[0]) : 0, p.Length > 1 ? I(p[1]) : 0);
        }

        /// <summary>The live level entity with this (host) id, or null.</summary>
        public static ManagedEntity Ent(long hostId)
        {
            if (hostId == 0) return null;
            try
            {
                ManagedEntity me;
                return ManagedEntityDirectory.TryGetReference(Local(hostId), out me, false) ? me : null;
            }
            catch (Exception) { return null; }
        }
        public static GameItemInstance Item(long id) { var e = Ent(id); return e == null ? null : e.TryCast<GameItemInstance>(); }
        public static FloorAreaInstance Area(long id) { var e = Ent(id); return e == null ? null : e.TryCast<FloorAreaInstance>(); }
        public static RoomInstance Room(long id) { var e = Ent(id); return e == null ? null : e.TryCast<RoomInstance>(); }

        /// <summary>The savedID to create an object with on this copy: the host's id when it is free here, else null (fresh id,
        /// mapped afterwards with <see cref="Bind"/>).</summary>
        public static Il2CppSystem.Nullable<long> SavedId(long hostId)
        {
            if (hostId == 0 || Ent(hostId) != null) return new Il2CppSystem.Nullable<long>();
            return new Il2CppSystem.Nullable<long>(hostId);
        }

        /// <summary>After creating an object for host id <paramref name="hostId"/>: record the mapping if it got another id, and
        /// keep this copy's id counter past the host's id so later local objects never reuse it [guess: savedID does not
        /// advance NextLevelID].</summary>
        public static void Bind(long hostId, ManagedEntity made)
        {
            if (made == null || hostId == 0) return;
            Map(hostId, made.ID);
            try { if (ManagedEntityDirectory.NextLevelID <= made.ID) ManagedEntityDirectory.NextLevelID = made.ID + 1; }
            catch (Exception) { }
        }

        /// <summary>Every live level entity of type T (scan of the directory; for reverse lookups such as "which floor area owns
        /// this tile-material object"). Not cheap: call on player actions only.</summary>
        public static List<T> All<T>() where T : ManagedEntity
        {
            var res = new List<T>();
            try
            {
                var d = ManagedEntityDirectory._lookupLevel;
                if (d == null) return res;
                foreach (var kv in d)
                {
                    var t = kv.Value == null ? null : kv.Value.TryCast<T>();
                    if (t != null) res.Add(t);
                }
            }
            catch (Exception ex) { CoopPlugin.Error("scan entities", ex); }
            return res;
        }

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

        // ---- definitions (ScriptableObjectWithID.ID)

        static readonly Dictionary<long, ScriptableObjectWithID> _defs = new Dictionary<long, ScriptableObjectWithID>();

        public static long DefId(ScriptableObjectWithID d) { return d == null ? 0 : d.ID; }

        /// <summary>A loaded definition asset by id: game items and rooms through the level's DefinitionsDatabase [IL], anything
        /// else by scanning loaded assets of type T (Resources.FindObjectsOfTypeAll) [guess: the asset is loaded on both
        /// copies whenever a player could pick it].</summary>
        public static T Def<T>(long id) where T : ScriptableObjectWithID
        {
            if (id == 0) return null;
            ScriptableObjectWithID hit;
            if (_defs.TryGetValue(id, out hit) && hit != null)
            {
                var t0 = hit.TryCast<T>();
                if (t0 != null) return t0;
            }
            try
            {
                var db = TPS.Game.Save.LevelSaveDataCreator.DefinitionsDatabase;
                if (db != null)
                {
                    if (typeof(T) == typeof(GameItemDefinition) && db.GameItemDefinitionDatabase != null)
                    {
                        GameItemDefinition g;
                        if (db.GameItemDefinitionDatabase.TryGetValue(id, out g) && g != null) { _defs[id] = g; return g.TryCast<T>(); }
                    }
                    if (typeof(T) == typeof(RoomDefinition) && db.RoomDefinitionDatabase != null)
                    {
                        RoomDefinition r;
                        if (db.RoomDefinitionDatabase.TryGetValue(id, out r) && r != null) { _defs[id] = r; return r.TryCast<T>(); }
                    }
                    if (typeof(T) == typeof(FloorAreaDefinition) && db.FloorAreaDefinitionDatabase != null)
                    {
                        FloorAreaDefinition f;
                        if (db.FloorAreaDefinitionDatabase.TryGetValue(id, out f) && f != null) { _defs[id] = f; return f.TryCast<T>(); }
                    }
                }
            }
            catch (Exception ex) { CoopPlugin.Error("definitions database", ex); }
            try
            {
                var all = unitycore::UnityEngine.Resources.FindObjectsOfTypeAll(Il2CppType.Of<T>());
                if (all != null)
                    foreach (var o in all)
                    {
                        var s = o == null ? null : o.TryCast<ScriptableObjectWithID>();
                        if (s == null) continue;
                        _defs[s.ID] = s;
                    }
                if (_defs.TryGetValue(id, out hit) && hit != null) return hit.TryCast<T>();
            }
            catch (Exception ex) { CoopPlugin.Error("find definition " + typeof(T).Name + " " + id, ex); }
            return null;
        }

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
            var bits = Convert.FromBase64String(p[2]);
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
        static void Postfix() { BuildNet.ResetIds(); Decor.ResetCache(); Items.InRoomOp = 0; Decor.Depth = 0; }
    }

    /// <summary>Runs <see cref="BuildNet.Later"/> work once per frame (a second postfix on the same per-frame method the
    /// session pump uses).</summary>
    [HarmonyPatch(typeof(GameApp), nameof(GameApp.Update))]
    static class Build_LaterPump
    {
        static void Postfix() { BuildNet.RunLater(); }
    }
}
