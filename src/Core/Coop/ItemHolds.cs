using System.Collections.Generic;
using System.Linq;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>Host-side table of "which client is moving which placed item" (an item on a player's cursor, lifted off its floor plan by
    /// BuildEvents.StartItemEdit). Without it two clients could hold the same item at once: the second one's drop or cancel (vanilla cancel
    /// = sell) went through after the first one's move, on top of an item the first player was still carrying. One item per player (a new
    /// pickup releases the old one); a hold ends with that player's move or sell of the item, an explicit release, the player leaving,
    /// or after <see cref="MaxSeconds"/> (a lost release must not block the item for good). The host's own pickups are not in the table
    /// (the bridge reads the host's cursor directly). Game-free: items are NetIds, players are peer indexes.</summary>
    public sealed class ItemHolds
    {
        sealed class Hold { public int Player; public double Since; }
        readonly Dictionary<int, Hold> _holds = new Dictionary<int, Hold>();
        public double MaxSeconds = 180;

        public int Count { get { return _holds.Count; } }

        /// <summary>The player holding the item, or -1 (none, or the hold expired: then it is dropped).</summary>
        public int HolderOf(int item, double now)
        {
            Hold h;
            if (!_holds.TryGetValue(item, out h)) return -1;
            if (now - h.Since > MaxSeconds || now < h.Since) { _holds.Remove(item); return -1; }
            return h.Player;
        }

        /// <summary>True when the player now holds the item; false when another player does (holder says who).</summary>
        public bool TryAcquire(int item, int player, double now, out int holder)
        {
            holder = HolderOf(item, now);
            if (holder >= 0 && holder != player) return false;
            foreach (int i in _holds.Where(kv => kv.Value.Player == player && kv.Key != item).Select(kv => kv.Key).ToList()) _holds.Remove(i);
            _holds[item] = new Hold { Player = player, Since = now };
            holder = player;
            return true;
        }

        /// <summary>Releases the item if (and only if) the player holds it.</summary>
        public bool Release(int item, int player)
        {
            Hold h;
            if (!_holds.TryGetValue(item, out h) || h.Player != player) return false;
            _holds.Remove(item);
            return true;
        }

        /// <summary>Drops every hold of a player (left, disconnected). Returns the items freed.</summary>
        public List<int> ReleaseAll(int player)
        {
            var freed = _holds.Where(kv => kv.Value.Player == player).Select(kv => kv.Key).ToList();
            foreach (int i in freed) _holds.Remove(i);
            return freed;
        }

        /// <summary>The items held now with their holders (a copy; expired holds included until next asked about).</summary>
        public List<KeyValuePair<int, int>> All { get { return _holds.Select(kv => new KeyValuePair<int, int>(kv.Key, kv.Value.Player)).ToList(); } }

        public void Forget(int item) { _holds.Remove(item); }
        public void Clear() { _holds.Clear(); }
    }
}
