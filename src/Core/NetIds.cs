using System;
using System.Collections.Generic;
using System.Linq;

namespace TwoPointCoop.Core
{
    /// <summary>
    /// Network ids for live game objects. The game's own Entity.ID is one per-session counter, so the two copies of a
    /// level do not agree on it. Instead the host hands out small int NetIds (starting at 1, 0 means none) and the client
    /// binds each NetId to its own local object (found by the mod through position, kind or save order).
    /// Ids belong to an epoch: a new level, a load or a resync starts a new epoch (<see cref="NewEpoch"/>), which
    /// forgets every binding, so a stale message that names an old id never lands on a new object.
    /// Game-free: T is whatever the mod uses (Entity, a room, an item); objects are compared by reference.
    /// Not thread-safe: call from the game's main thread.
    /// </summary>
    public sealed class NetIds<T> where T : class
    {
        readonly Dictionary<int, T> _byId = new Dictionary<int, T>();
        readonly Dictionary<T, int> _byObj = new Dictionary<T, int>(ReferenceComparer.Instance);
        int _next = 1;

        /// <summary>Which generation of ids this is. Messages carry it; one from another epoch is ignored.</summary>
        public int Epoch { get; private set; }
        public int Count { get { return _byId.Count; } }

        /// <summary>Starts a new epoch (all bindings gone, ids count from 1 again), or adopts the host's epoch number on a client.</summary>
        public void NewEpoch(int? epoch = null)
        {
            Epoch = epoch ?? Epoch + 1;
            _byId.Clear(); _byObj.Clear(); _next = 1;
        }

        /// <summary>Host: the NetId of obj, giving it a new one the first time (the same object always gets the same id within an epoch).</summary>
        public int Assign(T obj)
        {
            if (obj == null) throw new ArgumentNullException("obj");
            int id;
            if (_byObj.TryGetValue(obj, out id)) return id;
            id = _next++;
            _byId[id] = obj; _byObj[obj] = id;
            return id;
        }

        /// <summary>Client: records that the host's id is this local object. Rebinding an id or an object replaces the older binding.</summary>
        public void Bind(int netId, T obj)
        {
            if (obj == null) throw new ArgumentNullException("obj");
            if (netId <= 0) throw new ArgumentOutOfRangeException("netId");
            T old;
            if (_byId.TryGetValue(netId, out old)) _byObj.Remove(old);
            int oldId;
            if (_byObj.TryGetValue(obj, out oldId)) _byId.Remove(oldId);
            _byId[netId] = obj; _byObj[obj] = netId;
            if (netId >= _next) _next = netId + 1;
        }

        public bool TryGet(int netId, out T obj) { return _byId.TryGetValue(netId, out obj); }

        /// <summary>The object of an id from a message of the given epoch; false for another epoch or an unknown id.</summary>
        public bool TryGet(int epoch, int netId, out T obj)
        {
            obj = null;
            return epoch == Epoch && _byId.TryGetValue(netId, out obj);
        }

        /// <summary>The NetId of an object, or 0 when it has none.</summary>
        public int IdOf(T obj)
        {
            int id;
            return obj != null && _byObj.TryGetValue(obj, out id) ? id : 0;
        }

        public bool Remove(int netId)
        {
            T obj;
            if (!_byId.TryGetValue(netId, out obj)) return false;
            _byId.Remove(netId); _byObj.Remove(obj);
            return true;
        }

        public bool Remove(T obj)
        {
            int id;
            return obj != null && _byObj.TryGetValue(obj, out id) && Remove(id);
        }

        /// <summary>Forgets every object for which isGone says so (destroyed in the game); returns the removed ids.</summary>
        public List<int> Prune(Func<T, bool> isGone)
        {
            var gone = _byId.Where(kv => isGone(kv.Value)).Select(kv => kv.Key).OrderBy(x => x).ToList();
            foreach (int id in gone) Remove(id);
            return gone;
        }

        /// <summary>Same, but isGone also gets the id and sees every binding once (no sorted copy of the table, unlike All(); S33-6).
        /// It must not change the table; the removed ids come back in id order.</summary>
        public List<int> Prune(Func<int, T, bool> isGone)
        {
            var gone = new List<int>();
            foreach (var kv in _byId) if (isGone(kv.Key, kv.Value)) gone.Add(kv.Key);
            gone.Sort();
            foreach (int id in gone) Remove(id);
            return gone;
        }

        /// <summary>Every binding in id order (a sorted copy: for rare or test use; per-tick walks use Prune(id, obj)).</summary>
        public IEnumerable<KeyValuePair<int, T>> All() { return _byId.OrderBy(kv => kv.Key).ToList(); }

        sealed class ReferenceComparer : IEqualityComparer<T>
        {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();
            public bool Equals(T a, T b) { return ReferenceEquals(a, b); }
            public int GetHashCode(T o) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o); }
        }
    }
}
