using System;
using System.Collections.Generic;
using System.Globalization;
using TwoPointCoop.Core.Coop;

namespace TpcCoop
{
    /// <summary>The game's persistent object-id counter and lookup, as the id service needs them (game side: by name once
    /// confirmed; tests: a fake). Hospital and Museum both draw new ids for rooms, items and characters from one level
    /// counter that is saved with the level, so a client that loads the host's save starts with the host's counter.</summary>
    public interface IIdCounter
    {
        /// <summary>The next id the game will hand out (read and write).</summary>
        long Next { get; set; }
        /// <summary>An object with this id exists on this copy.</summary>
        bool Exists(long id);
    }

    /// <summary>
    /// Keeps object ids equal on every copy, game-free (Museum's Ids/GameIds.cs strategy, tested in campus/tests/IdsTest.cs).
    ///
    /// After a join the counters are equal, but anything created on one copy only (host-only spawns, a client's cosmetic
    /// object, a refused replay) moves one counter and not the other, and the next shared object would get different ids.
    /// 1. Host: before applying an action that may create objects, <see cref="HostStamp"/> writes its counter into the
    ///    action (Args["nid"]). The bridge does this for every host action.
    /// 2. Client, replaying it: <c>using (ids.Pin(a)) { same game call }</c> sets the counter to the host's value for the
    ///    call, so the replay creates the host's ids, then puts the client's own counter back (and past anything the replay
    ///    used).
    /// 3. Client-local objects draw from a separate range: <see cref="EnterClientRange"/> moves the client's counter to
    ///    <see cref="ClientLocalBase"/> + host counter after the join, so a local id never equals a host id.
    /// 4. Exceptions: when the host's id is already taken here, the object gets another id and <see cref="Map"/> records
    ///    host id = local id. Actions always carry host ids; handlers resolve them with <see cref="Local"/>.
    /// The host publishes its counter in HostState.Extra["nid"] so clients can tell how far ahead it is.
    /// </summary>
    public sealed class CampusIds
    {
        public const long ClientLocalBase = 1L << 40;
        public const string ArgKey = "nid";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        IIdCounter _counter;
        readonly Dictionary<long, long> _toLocal = new Dictionary<long, long>();
        readonly Dictionary<long, long> _toHost = new Dictionary<long, long>();

        /// <summary>Latest counter the host reported (0 = unknown).</summary>
        public long HostCounter { get; private set; }
        public bool InClientRange { get; private set; }

        public CampusIds(IIdCounter counter = null) { _counter = counter; }

        /// <summary>Set or replace the game counter (null until the names are confirmed: everything here is then a no-op).</summary>
        public IIdCounter Counter { get { return _counter; } set { _counter = value; } }

        long Read() { try { return _counter == null ? 0 : _counter.Next; } catch (Exception) { return 0; } }
        void Write(long v) { try { if (_counter != null) _counter.Next = v; } catch (Exception ex) { CampusLog.Error("id counter write", ex); } }

        // ---- host

        public void HostStamp(PlayerAction a)
        {
            if (_counter == null || a == null || a.Args.ContainsKey(ArgKey)) return;
            a.Args[ArgKey] = Read().ToString(Inv);
        }

        public void WriteHostState(HostState s) { if (_counter != null) s.Extra[ArgKey] = Read().ToString(Inv); }

        // ---- client

        public void ReadHostState(HostState s)
        {
            string v; long n;
            if (s != null && s.Extra.TryGetValue(ArgKey, out v) && long.TryParse(v, NumberStyles.Integer, Inv, out n)) HostCounter = n;
        }

        /// <summary>After the client loaded the host's save: its own objects use the high range from now on.</summary>
        public void EnterClientRange()
        {
            if (_counter == null) return;
            long cur = Read();
            if (cur >= ClientLocalBase) { InClientRange = true; return; }
            Write(ClientLocalBase + cur);
            InClientRange = true;
        }

        /// <summary>Back to solo / a new level: forget the exception map and the range (the level's own counter is in its save).</summary>
        public void Reset() { _toLocal.Clear(); _toHost.Clear(); InClientRange = false; HostCounter = 0; }

        /// <summary>Replay under the host's counter. Dispose restores this copy's own counter, moved past what the replay used
        /// when the replay ran in the same range.</summary>
        public IDisposable Pin(PlayerAction a)
        {
            string v; long hostNext;
            if (a == null || !a.Args.TryGetValue(ArgKey, out v) || !long.TryParse(v, NumberStyles.Integer, Inv, out hostNext))
                return new Restore(null, 0, 0);
            return Pin(hostNext);
        }

        /// <summary>The host's counter value when known (from a seeded decision); -1 or no counter = no pin.</summary>
        public long HostNextOrNone() { return _counter == null ? -1 : Read(); }

        /// <summary>Replay under the host's counter value <paramref name="hostNext"/> (negative = nothing to pin).</summary>
        public IDisposable Pin(long hostNext)
        {
            if (_counter == null || hostNext < 0) return new Restore(null, 0, 0);
            long mine = Read();
            Write(hostNext);
            return new Restore(this, mine, hostNext);
        }

        sealed class Restore : IDisposable
        {
            readonly CampusIds _ids; readonly long _mine, _from; bool _done;
            public Restore(CampusIds ids, long mine, long from) { _ids = ids; _mine = mine; _from = from; }
            public void Dispose()
            {
                if (_done || _ids == null) return;
                _done = true;
                long used = _ids.Read();
                // a client in its own range keeps its own counter; a copy still sharing the host's range must not hand out an
                // id the replay just used
                _ids.Write(_mine >= ClientLocalBase ? _mine : Math.Max(_mine, used));
                if (used < _from) CampusLog.Say("[coop] ids: the counter went backwards during a replay (" + _from + " -> " + used + ")");
            }
        }

        // ---- exception map

        public void Map(long hostId, long localId)
        {
            if (hostId == 0 || localId == 0) return;
            long old;
            if (_toLocal.TryGetValue(hostId, out old)) _toHost.Remove(old);
            if (hostId == localId) { _toLocal.Remove(hostId); _toHost.Remove(localId); return; }
            _toLocal[hostId] = localId; _toHost[localId] = hostId;
            CampusLog.Say("[coop] ids: host " + hostId + " = local " + localId);
        }

        public long Local(long hostId) { long v; return _toLocal.TryGetValue(hostId, out v) ? v : hostId; }
        public long HostOf(long localId) { long v; return _toHost.TryGetValue(localId, out v) ? v : localId; }
        public int MappedCount { get { return _toLocal.Count; } }

        /// <summary>The id to create an object with here: the host's id when it is free on this copy, else 0 (take a fresh id
        /// and <see cref="Bind"/> it afterwards).</summary>
        public long SavedId(long hostId)
        {
            if (hostId == 0) return 0;
            try { return _counter != null && _counter.Exists(hostId) ? 0 : hostId; } catch (Exception) { return 0; }
        }

        /// <summary>After creating an object for <paramref name="hostId"/> that got <paramref name="localId"/>: map it if they
        /// differ, and keep this copy's counter past it unless the copy is in its own range.</summary>
        public void Bind(long hostId, long localId)
        {
            if (hostId == 0 || localId == 0) return;
            Map(hostId, localId);
            long cur = Read();
            if (cur < ClientLocalBase && cur <= localId) Write(localId + 1);
        }
    }
}
