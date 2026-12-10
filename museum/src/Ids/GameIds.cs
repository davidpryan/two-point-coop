using System;
using System.Globalization;
using TPS.Core.Entities;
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

        // ---- lookup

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

        public static RoomInstance Room(long id) { var e = Find(id); return e == null ? null : e.TryCast<RoomInstance>(); }
        public static FloorAreaInstance FloorArea(long id) { var e = Find(id); return e == null ? null : e.TryCast<FloorAreaInstance>(); }
        public static GameItemInstance Item(long id) { var e = Find(id); return e == null ? null : e.TryCast<GameItemInstance>(); }
        public static CharacterInstance Character(long id) { var e = Find(id); return e == null ? null : e.TryCast<CharacterInstance>(); }
        public static StaffInstance Staff(long id) { var e = Find(id); return e == null ? null : e.TryCast<StaffInstance>(); }

        public static long Id(ManagedEntity e)
        {
            try { return e == null ? 0 : e.ID; } catch (Exception) { return 0; }
        }

        public static string Str(ManagedEntity e) { return Id(e).ToString(Inv); }
        public static long Parse(string s) { long v; return long.TryParse(s, NumberStyles.Integer, Inv, out v) ? v : 0; }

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

        sealed class PinToken : IDisposable
        {
            readonly long _saved; readonly bool _on;
            public PinToken(long hostNext)
            {
                if (hostNext <= 0) return;
                _saved = Next; _on = true;
                Next = hostNext;
            }
            public void Dispose()
            {
                if (!_on) return;
                long after = Next;
                if (after > HostCounter) HostCounter = after;
                Next = InClientRange ? Math.Max(_saved, ClientLocalBase + after) : Math.Max(_saved, after);
            }
        }

        /// <summary>Client, right after the host's save is up: move local spawns to the high range.</summary>
        public static void EnterClientRange()
        {
            try
            {
                long cur = Next;
                HostCounter = Math.Max(HostCounter, cur);
                long target = ClientLocalBase + cur;
                if (ManagedEntityDirectory.IsMetagameID(target)) { CoopPlugin.Say("[coop] ids: " + target + " is in the metagame range; client-local ids stay in the host range"); return; }
                Next = target;
                InClientRange = true;
                CoopPlugin.Say("[coop] ids: host counter " + cur + ", client-local spawns from " + target);
            }
            catch (Exception ex) { CoopPlugin.Error("ids: client range", ex); }
        }

        public static void Reset() { HostCounter = 0; InClientRange = false; _drift = 0; }

        /// <summary>Re-key one object: it is looked up under <paramref name="id"/> from now on. For replays that made an object with the
        /// wrong id. Refuses when another object already holds the id.</summary>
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
