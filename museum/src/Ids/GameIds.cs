extern alias unitycore;
using System;
using System.Collections.Generic;
using System.Globalization;
using Il2CppInterop.Runtime;
using TPS.Core.Entities;
using TPS.Core.Serialisation;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>
    /// Persistent object ids in Two Point Museum, and how co-op keeps them equal on every copy.
    ///
    /// How the game numbers things [IL: TPS.Core.Utils / TPS.Game signatures, build 12.1.249096]:
    /// * Rooms (RoomInstance, plots included), floor areas (FloorAreaInstance), items (GameItemInstance), every character
    ///   (CharacterInstance : GOOSE.Actor : GOOSE.Node; StaffInstance, VisitorInstance, GuestInstance), groups and objectives
    ///   all derive from TPS.Core.Entities.ManagedEntity, whose <c>long ID</c> is the persistent id.
    /// * New ids come from one counter per context: <c>ManagedEntityDirectory.GetNextID(EManagedEntityContext)</c> reads
    ///   <c>ManagedEntityDirectory.NextLevelID</c> (level objects) or <c>NextMetagameID</c> (map/career objects); both have
    ///   public setters. Constructors take <c>Nullable&lt;long&gt; savedID</c>: a restore passes the saved id, a new object passes
    ///   null and draws from the counter [guess: GetNextID returns the counter and increments it].
    /// * The level counter is saved: <c>LevelSaveData.NextManagedEntityID</c>, so a client that loads the host's save starts
    ///   with the host's counter and the host's ids for everything in the save.
    /// * Lookup by id: <c>ManagedEntityDirectory.TryGetReference(long, out ManagedEntity, bool)</c> (non-generic overload;
    ///   the dictionary is <c>_lookupLevel</c>).
    /// * Not ManagedEntity: staff jobs (<c>StaffJobInstance</c>, int ids from the static <c>StaffJobInstanceNextID.NextID</c>,
    ///   reset by OnBoot, restored with savedID). Refer to them by (room id, job definition) in actions, never by job id.
    ///
    /// Drift: after the join both counters are equal, but anything spawned on one copy only (visitors on the host, cosmetic
    /// visitors on a client, a refused or failed replay) moves one counter and not the other, and the next shared object would
    /// get different ids. Strategy:
    /// 1. Host, before applying any action that creates objects: <see cref="HostStamp"/> writes the counter into the action
    ///    (Args["nid"]); the host's own apply draws ids from there.
    /// 2. Client, replaying it: <c>using (GameIds.Pin(a)) { ...same game call... }</c> sets the counter to the host's value for
    ///    the duration, so the replay creates the same ids, then restores the client's own counter.
    /// 3. Client-local spawns (cosmetic visitors and anything else the host never sees) draw from a separate range:
    ///    <see cref="EnterClientRange"/> moves the client's counter to <see cref="ClientLocalBase"/> + host counter after the
    ///    join, so a local id can never equal a host id. Pin always sets the host value explicitly, so the ranges never mix.
    /// 4. Safety net: <see cref="Rebind"/> re-keys one object to a given id (RemoveReference, set the backing field,
    ///    AddReference) for a replay that created an object through a path Pin did not cover; <see cref="Check"/> logs drift.
    /// The host also publishes its counter in HostState (Extra["nid"]) so clients can see how far ahead it is.
    ///
    /// This is the ONLY id service: BuildNet's and Sys's id/definition helpers forward here (the old StaffIds name map is gone). Actions always carry the
    /// host's id (<see cref="HostId"/>); handlers resolve it with <see cref="Ent"/>/<see cref="Room"/>/<see cref="Staff"/>... which go
    /// through the exception map (<see cref="Map"/>; identity for nearly everything). Staff hired during a session get the host's id
    /// on clients through <see cref="PinCounter"/> (Staff.cs: the client's hire waits for the host's staff.hire decision).
    /// </summary>
    public static class GameIds
    {
        /// <summary>Client-local ids start this far above the host's (2^40; level ids in a save are small counters) [guess: the
        /// metagame range is elsewhere; checked at runtime with IsMetagameID before use].</summary>
        public const long ClientLocalBase = 1L << 40;
        public const string ArgKey = "nid";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Latest level counter the host reported (HostState Extra["nid"]); 0 = unknown.</summary>
        public static long HostCounter;
        /// <summary>True on a client after EnterClientRange (its own spawns use the high range).</summary>
        public static bool InClientRange;
        static int _drift;

        // ---- lookup. Every id in an action is the HOST's id. On almost every object it is also this copy's id (replays create
        // objects with the host's id: savedID or Pin); the map below only holds the exceptions.

        /// <summary>Raw lookup: the live level entity whose id on THIS copy is <paramref name="id"/>.</summary>
        public static ManagedEntity Find(long id)
        {
            if (id == 0) return null;
            try
            {
                ManagedEntity e;
                return ManagedEntityDirectory.TryGetReference(id, out e, false) ? e : null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>The live level entity the host calls <paramref name="hostId"/> (through the exception map).</summary>
        public static ManagedEntity Ent(long hostId) { return hostId == 0 ? null : Find(Local(hostId)); }

        public static RoomInstance Room(long hostId) { var e = Ent(hostId); return e == null ? null : e.TryCast<RoomInstance>(); }
        public static FloorAreaInstance FloorArea(long hostId) { var e = Ent(hostId); return e == null ? null : e.TryCast<FloorAreaInstance>(); }
        public static GameItemInstance Item(long hostId) { var e = Ent(hostId); return e == null ? null : e.TryCast<GameItemInstance>(); }
        public static CharacterInstance Character(long hostId) { var e = Ent(hostId); return e == null ? null : e.TryCast<CharacterInstance>(); }
        public static StaffInstance Staff(long hostId) { var e = Ent(hostId); return e == null ? null : e.TryCast<StaffInstance>(); }

        /// <summary>Any level entity type by host id (non-interop-generic: TryCast on the managed side only).</summary>
        public static T Get<T>(long hostId) where T : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
        {
            var e = Ent(hostId);
            if (e == null) return null;
            try { return e.TryCast<T>(); } catch (Exception) { return null; }
        }

        /// <summary>This copy's id of an entity.</summary>
        public static long Id(ManagedEntity e)
        {
            try { return e == null ? 0 : e.ID; } catch (Exception) { return 0; }
        }

        /// <summary>The host's id of an entity on this copy: what an action must carry.</summary>
        public static long HostId(ManagedEntity e) { return HostOf(Id(e)); }

        public static string Str(ManagedEntity e) { return HostId(e).ToString(Inv); }
        public static long Parse(string s) { long v; return long.TryParse(s, NumberStyles.Integer, Inv, out v) ? v : 0; }

        // ---- the exception map: host id <-> local id, only for objects that could not get the host's id on this copy
        // (the id was already taken here, or a deferred game path created the object outside a Pin). Cleared on every level load.

        static readonly Dictionary<long, long> _toLocal = new Dictionary<long, long>();
        static readonly Dictionary<long, long> _toHost = new Dictionary<long, long>();

        public static void Map(long hostId, long localId) { Map(hostId, localId, true); }

        public static void Map(long hostId, long localId, bool say)
        {
            if (hostId == 0 || localId == 0) return;
            long old;
            if (_toLocal.TryGetValue(hostId, out old)) _toHost.Remove(old);
            if (hostId == localId) { _toLocal.Remove(hostId); _toHost.Remove(localId); return; }
            _toLocal[hostId] = localId; _toHost[localId] = hostId;
            if (say) CoopPlugin.Say("[coop] ids: host " + hostId + " = local " + localId);
        }

        public static long Local(long hostId) { long v; return _toLocal.TryGetValue(hostId, out v) ? v : hostId; }
        public static long HostOf(long localId) { long v; return _toHost.TryGetValue(localId, out v) ? v : localId; }
        public static int MappedCount { get { return _toLocal.Count; } }
        public static void ResetMap() { _toLocal.Clear(); _toHost.Clear(); }

        /// <summary>The savedID to create an object with on this copy: the host's id when it is free here, else null (fresh id,
        /// mapped afterwards with <see cref="Bind"/>).</summary>
        public static Il2CppSystem.Nullable<long> SavedId(long hostId)
        {
            if (hostId == 0 || Find(hostId) != null) return new Il2CppSystem.Nullable<long>();
            return new Il2CppSystem.Nullable<long>(hostId);
        }

        /// <summary>After creating an object for host id <paramref name="hostId"/>: record the mapping if it got another id, and
        /// keep this copy's id counter past the host's id so later local objects never reuse it [guess: savedID does not
        /// advance NextLevelID].</summary>
        public static void Bind(long hostId, ManagedEntity made)
        {
            if (made == null || hostId == 0) return;
            long got = Id(made);
            Map(hostId, got);
            try { if (ManagedEntityDirectory.NextLevelID <= got) ManagedEntityDirectory.NextLevelID = got + 1; }
            catch (Exception) { }
        }

        /// <summary>Every live level entity of type T (scan of the directory). Not cheap: player actions and the 1 s digest only.</summary>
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

        // ---- ECS entities: perks, breaks and other systems name their target by Unity.Entities.Entity
        // [IL: TPS.Core.Entities.ManagedEntityQueries.GetManagedID(Entity) / TryGetEntity(ManagedEntityID, out Entity, bool)]

        /// <summary>The host's id of the managed entity behind an ECS entity (0 if none).</summary>
        public static long HostIdOfEntity(Unity.Entities.Entity e)
        {
            try { long id = ManagedEntityQueries.GetManagedID(e); return id == 0 ? 0 : HostOf(id); }
            catch (Exception) { return 0; }
        }

        /// <summary>The ECS entity of the object the host calls <paramref name="hostId"/>.</summary>
        public static bool TryEntity(long hostId, out Unity.Entities.Entity ent)
        {
            ent = default(Unity.Entities.Entity);
            var me = Ent(hostId);
            if (me == null) return false;
            try { ent = me.Entity; return ent.Index != 0 || ent.Version != 0; } catch (Exception) { return false; }
        }

        // ---- definitions (ScriptableObjectWithID.ID, save-stable)

        static readonly Dictionary<Type, Dictionary<long, ScriptableObjectWithID>> _defs = new Dictionary<Type, Dictionary<long, ScriptableObjectWithID>>();
        static readonly Dictionary<Type, float> _defScanAt = new Dictionary<Type, float>();
        static readonly Dictionary<Type, float> _defScanLen = new Dictionary<Type, float>();
        static readonly Dictionary<Type, HashSet<long>> _defMissed = new Dictionary<Type, HashSet<long>>();

        public static long DefId(ScriptableObjectWithID d) { try { return d == null ? 0 : d.ID; } catch (Exception) { return 0; } }

        public static void ClearDefs() { _defs.Clear(); _defScanAt.Clear(); _defScanLen.Clear(); _defMissed.Clear(); }

        /// <summary>A loaded definition asset by id: game items, rooms and floor areas through the level's DefinitionsDatabase [IL],
        /// anything else by scanning the loaded assets of type T (Resources.FindObjectsOfTypeAll, cached per type; a miss rescans
        /// at most every 2 s) [guess: the asset is loaded on both copies whenever a player could pick it].</summary>
        public static T Def<T>(long id) where T : ScriptableObjectWithID
        {
            if (id == 0) return null;
            Type key = typeof(T);
            Dictionary<long, ScriptableObjectWithID> map;
            ScriptableObjectWithID hit;
            if (!_defs.TryGetValue(key, out map)) { map = new Dictionary<long, ScriptableObjectWithID>(); _defs[key] = map; }
            if (map.TryGetValue(id, out hit) && hit != null) { var t0 = hit.TryCast<T>(); if (t0 != null) return t0; }
            try
            {
                var db = TPS.Game.Save.LevelSaveDataCreator.DefinitionsDatabase;
                if (db != null)
                {
                    if (key == typeof(GameItemDefinition) && db.GameItemDefinitionDatabase != null)
                    {
                        GameItemDefinition g;
                        if (db.GameItemDefinitionDatabase.TryGetValue(id, out g) && g != null) { map[id] = g; return g.TryCast<T>(); }
                    }
                    if (key == typeof(RoomDefinition) && db.RoomDefinitionDatabase != null)
                    {
                        RoomDefinition r;
                        if (db.RoomDefinitionDatabase.TryGetValue(id, out r) && r != null) { map[id] = r; return r.TryCast<T>(); }
                    }
                    if (key == typeof(FloorAreaDefinition) && db.FloorAreaDefinitionDatabase != null)
                    {
                        FloorAreaDefinition f;
                        if (db.FloorAreaDefinitionDatabase.TryGetValue(id, out f) && f != null) { map[id] = f; return f.TryCast<T>(); }
                    }
                    // live 2026-12-15 (K1): reading 9 applicants took 62 s, each trait or qualification miss rescanning every asset
                    ScriptableObjectWithID d = null;
                    if (key == typeof(StaffDefinition) && db.StaffDefinitionDatabase != null) { StaffDefinition x; if (db.StaffDefinitionDatabase.TryGetValue(id, out x)) d = x; }
                    else if (key == typeof(QualificationDefinition) && db.QualificationDefinitionDatabase != null) { QualificationDefinition x; if (db.QualificationDefinitionDatabase.TryGetValue(id, out x)) d = x; }
                    else if (key == typeof(CharacterDefinition) && db.CharacterDefinitionDatabase != null) { CharacterDefinition x; if (db.CharacterDefinitionDatabase.TryGetValue(id, out x)) d = x; }
                    else if (key == typeof(GameItemUpgradeDefinition) && db.GameItemUpgradeDefinitionDatabase != null) { GameItemUpgradeDefinition x; if (db.GameItemUpgradeDefinitionDatabase.TryGetValue(id, out x)) d = x; }
                    else if (key == typeof(CharacterTraitDefinition) && db.CharacterTraitDefinitionDatabase != null) d = db.CharacterTraitDefinitionDatabase.GetDefinitionFromID(id, TPS.Game.Save.PermissiveMode.AllowMissingAssets);
                    else if (key == typeof(GuestGroupDefinition) && db.GuestGroupDefinitionDatabase != null) d = db.GuestGroupDefinitionDatabase.GetDefinitionFromID(id, TPS.Game.Save.PermissiveMode.AllowMissingAssets);
                    if (d != null) { map[id] = d; var td = d.TryCast<T>(); if (td != null) return td; }
                }
            }
            catch (Exception ex) { CoopPlugin.Error("definitions database", ex); }
            // A miss rescans all loaded assets of T, at most every 2 s, or 20 times the last scan's length if that is longer,
            // counted from the end of the last scan, and never twice for an id that was missing at the last scan of T
            // (the scan can take seconds: J1/K1 froze a client for over a minute when every miss rescanned).
            float now = unitycore::UnityEngine.Time.realtimeSinceStartup, last, len;
            HashSet<long> missed;
            if (!_defMissed.TryGetValue(key, out missed)) { missed = new HashSet<long>(); _defMissed[key] = missed; }
            if (_defScanAt.TryGetValue(key, out last) && now >= last)
            {
                if (missed.Contains(id) && now - last < 30f) return null;
                _defScanLen.TryGetValue(key, out len);
                if (now - last < Math.Max(2f, 20f * len)) return null;
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                missed.Clear();
                var all = unitycore::UnityEngine.Resources.FindObjectsOfTypeAll(Il2CppType.Of<T>());
                if (all != null)
                    foreach (var o in all)
                    {
                        var s = o == null ? null : o.TryCast<ScriptableObjectWithID>();
                        if (s != null) map[s.ID] = s;
                    }
                if (map.TryGetValue(id, out hit) && hit != null) return hit.TryCast<T>();
                missed.Add(id);
            }
            catch (Exception ex) { CoopPlugin.Error("find definition " + key.Name + " " + id, ex); }
            finally
            {
                float took = (float)sw.Elapsed.TotalSeconds;
                _defScanLen[key] = took;
                _defScanAt[key] = unitycore::UnityEngine.Time.realtimeSinceStartup;
                if (took > 0.5f) CoopPlugin.Say("[coop] ids: scanning loaded " + key.Name + " assets took " + took.ToString("0.0", Inv) + " s (id " + id + (map.ContainsKey(id) ? " found" : " missing") + ")");
            }
            return null;
        }

        // ---- the counter

        public static long Next
        {
            get { try { return ManagedEntityDirectory.NextLevelID; } catch (Exception) { return 0; } }
            set { try { ManagedEntityDirectory.NextLevelID = value; } catch (Exception ex) { CoopPlugin.Error("set NextLevelID", ex); } }
        }

        /// <summary>Host: record the id the next level object will get, before applying an action that creates objects.</summary>
        public static void HostStamp(PlayerAction a)
        {
            if (a == null) return;
            a.Args[ArgKey] = Next.ToString(Inv);
        }

        /// <summary>Client: while the returned token lives, new level objects get the host's ids (from Args["nid"]). Dispose
        /// restores the client's own counter. No "nid" in the action: does nothing.</summary>
        public static IDisposable Pin(PlayerAction a)
        {
            long hostNext = a == null ? 0 : Parse(a.Get(ArgKey));
            return new PinToken(hostNext);
        }

        /// <summary>Client: while the token lives, new level objects draw from the host's counter value <paramref name="hostNext"/>
        /// (for deferred game paths whose counter the host reports in a decision, e.g. staff hires).</summary>
        public static IDisposable PinCounter(long hostNext) { return new PinToken(hostNext); }

        static int _takenLogs;

        /// <summary>The game type of a level entity, for logs.</summary>
        public static string KindOf(ManagedEntity e)
        {
            try { return e == null ? "null" : e.GetIl2CppType().Name; }
            catch (Exception) { return "?"; }
        }

        /// <summary>Level entities whose id lies in [from, to): count per type, with the lowest and highest id. For logs.</summary>
        public static string Census(long from, long to)
        {
            var per = new SortedDictionary<string, int>(StringComparer.Ordinal);
            long lo = long.MaxValue, hi = 0; int n = 0;
            try
            {
                var d = ManagedEntityDirectory._lookupLevel;
                if (d == null) return "no directory";
                foreach (var kv in d)
                {
                    var e = kv.Value; if (e == null) continue;
                    long id = Id(e);
                    if (id < from || id >= to) continue;
                    n++; if (id < lo) lo = id; if (id > hi) hi = id;
                    string k = KindOf(e); int c; per.TryGetValue(k, out c); per[k] = c + 1;
                }
            }
            catch (Exception ex) { return "scan failed: " + ex.Message; }
            if (n == 0) return "none";
            var parts = new List<string>(); foreach (var kv in per) parts.Add(kv.Value + " " + kv.Key);
            return n + " (ids " + lo + "-" + hi + "): " + string.Join(", ", parts.ToArray());
        }

        static long _outerSaved;

        /// <summary>Inside a pin, run client-only object creation on the client's own counter (run V: re-creating a missing applicant
        /// inside a hire.place replay took the host's next id, so the staff member it hired got the id after it ("drift on staff:
        /// host 5766, here 5767") and the host's next guest group found its id taken).</summary>
        public static IDisposable Unpinned() { return new UnpinToken(); }

        sealed class UnpinToken : IDisposable
        {
            readonly long _keep; readonly bool _on;
            public UnpinToken()
            {
                if (_pins <= 0 || !InClientRange) return;
                _on = true; _keep = Next;
                Next = Math.Max(_outerSaved, ClientLocalBase);
            }
            public void Dispose()
            {
                if (!_on) return;
                _outerSaved = Math.Max(_outerSaved, Next);
                Next = _keep;
            }
        }

        /// <summary>True while a pin is active (the counter is the host's).</summary>
        public static bool Pinned { get { return _pins > 0; } }
        static int _pins;

        /// <summary>Pins nest: an inner pin (a replay inside a replay) only moves the counter to its own host value, and only the
        /// outermost one restores the client's counter, so an inner Dispose never jumps to the client range in the middle of the
        /// outer replay.</summary>
        sealed class PinToken : IDisposable
        {
            readonly long _saved; readonly bool _on, _outer;
            public PinToken(long hostNext)
            {
                if (hostNext <= 0) return;
                // batch 29a: a level counter is never in the game's metagame id range; a bad one from a peer would hand out ids there
                bool meta = false;
                try { meta = ManagedEntityDirectory.IsMetagameID(hostNext); } catch (Exception) { }
                if (meta) { Sys.Bad("id counter " + hostNext + " is in the metagame range; not pinned"); return; }
                if (_pins > 0)
                {
                    _on = true;
                    if (Next != hostNext && Find(hostNext) == null) Next = hostNext;
                    _pins++;
                    return;
                }
                var holder = Find(hostNext);
                if (holder != null)
                {
                    // which object holds it (round 19q: 141 clashes, every other host id, cause unknown)
                    if (_takenLogs++ < 40 || _takenLogs % 50 == 0)
                        CoopPlugin.Say("[coop] ids: host counter " + hostNext + " is taken here by a " + KindOf(holder) + " (host counter seen " + HostCounter + ", next " + Next + "); not pinned");
                    return;
                }
                _saved = Next; _on = true; _outer = true;
                _pins++;
                _outerSaved = _saved;
                Next = hostNext;
            }
            public void Dispose()
            {
                if (!_on) return;
                if (_pins > 0) _pins--;
                if (!_outer) return;
                long after = Next;
                if (after > HostCounter) HostCounter = after;
                long saved = Math.Max(_saved, _outerSaved);   // Unpinned work inside this pin advanced the client counter
                Next = InClientRange ? Math.Max(saved, ClientLocalBase + after) : Math.Max(saved, after);
            }
        }

        /// <summary>Client, right after the host's save is up: move local spawns to the high range.</summary>
        public static void EnterClientRange()
        {
            try
            {
                long cur = Next;
                if (cur >= ClientLocalBase)   // already moved while the save loaded (JoinFlow.EarlyClientRange)
                {
                    InClientRange = true;
                    CoopPlugin.Say("[coop] ids: host counter " + HostCounter + ", client-local spawns from " + cur + " (moved while loading)");
                    return;
                }
                HostCounter = Math.Max(HostCounter, cur);
                long target = ClientLocalBase + cur;
                if (ManagedEntityDirectory.IsMetagameID(target)) { CoopPlugin.Say("[coop] ids: " + target + " is in the metagame range; client-local ids stay in the host range"); return; }
                Next = target;
                InClientRange = true;
                CoopPlugin.Say("[coop] ids: host counter " + cur + ", client-local spawns from " + target);
            }
            catch (Exception ex) { CoopPlugin.Error("ids: client range", ex); }
        }

        public static void Reset() { HostCounter = 0; InClientRange = false; _drift = 0; _pins = 0; ResetMap(); ClearDefs(); }

        /// <summary>Re-key one object: it is looked up under <paramref name="id"/> from now on. For replays that made an object with the
        /// wrong id. Refuses when another object already holds the id. Not for characters or anything with an ECS entity that is already
        /// created: the entity's ECManagedEntityRef keeps the old id [IL: ECManagedEntityRef._ID], so entity -> object lookups would
        /// break; use <see cref="Map"/> for those.</summary>
        public static bool Rebind(ManagedEntity e, long id)
        {
            if (e == null || id == 0) return false;
            try
            {
                if (e.ID == id) return true;
                var other = Find(id);
                if (other != null) { CoopPlugin.Say("[coop] ids: cannot rebind " + e.ID + " to " + id + ": taken by " + other.ToString()); return false; }
                ManagedEntityDirectory.RemoveReference(e);
                e._ID_k__BackingField = id;
                ManagedEntityDirectory.AddReference(e);
                return true;
            }
            catch (Exception ex) { CoopPlugin.Error("ids: rebind", ex); return false; }
        }

        /// <summary>Log (first few times) when a replay produced a different id than the host's.</summary>
        public static bool Check(string what, long hostId, ManagedEntity made)
        {
            long got = Id(made);
            if (hostId == 0 || got == hostId) return true;
            if (_drift++ < 20) CoopPlugin.Say("[coop] ids: drift on " + what + ": host " + hostId + ", here " + got);
            return false;
        }

        // ---- HostState

        public static void WriteHostState(HostState s) { s.Extra[ArgKey] = Next.ToString(Inv); }

        public static void ReadHostState(HostState s)
        {
            string v;
            if (s.Extra.TryGetValue(ArgKey, out v)) { long n = Parse(v); if (n > HostCounter) HostCounter = n; }
        }
    }
}
