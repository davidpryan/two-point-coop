using System;
using System.Collections.Generic;
using System.Linq;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>Host-side table of "who is editing which room" (the room blueprint editor and the room-objects editor). One holder
    /// per room; one room per player. Game-free: rooms are NetIds, players are peer indexes (0 = host). The bridge asks it before it
    /// starts an edit for a player, before it applies an action that touches a room, and releases from it on cancel, accept
    /// and when a player leaves.</summary>
    public sealed class EditLocks
    {
        readonly Dictionary<int, int> _holder = new Dictionary<int, int>();   // room -> player

        public int Count { get { return _holder.Count; } }

        /// <summary>The player editing the room, or -1.</summary>
        public int HolderOf(int room) { int p; return _holder.TryGetValue(room, out p) ? p : -1; }

        /// <summary>The room the player is editing, or 0.</summary>
        public int RoomOf(int player) { foreach (var kv in _holder) if (kv.Value == player) return kv.Key; return 0; }

        /// <summary>True when the player now holds the room (new or already). False when another player holds it (holder says who).
        /// A player holds one room at a time: a new room releases the old one.</summary>
        public bool TryAcquire(int room, int player, out int holder)
        {
            holder = HolderOf(room);
            if (holder >= 0 && holder != player) return false;
            foreach (int r in _holder.Where(kv => kv.Value == player && kv.Key != room).Select(kv => kv.Key).ToList()) _holder.Remove(r);
            _holder[room] = player; holder = player;
            return true;
        }

        /// <summary>Releases the room if (and only if) the player holds it.</summary>
        public bool Release(int room, int player)
        {
            int p;
            if (!_holder.TryGetValue(room, out p) || p != player) return false;
            _holder.Remove(room); return true;
        }

        /// <summary>Drops everything a player holds (cancel, disconnect). Returns the rooms freed.</summary>
        public List<int> ReleaseAll(int player)
        {
            var freed = _holder.Where(kv => kv.Value == player).Select(kv => kv.Key).ToList();
            foreach (int r in freed) _holder.Remove(r);
            return freed;
        }

        /// <summary>The room was deleted or the level reloaded.</summary>
        public void Forget(int room) { _holder.Remove(room); }
        public void Clear() { _holder.Clear(); }

        /// <summary>The rooms held now (a copy).</summary>
        public List<int> Rooms { get { return new List<int>(_holder.Keys); } }

        /// <summary>The first refusal over several rooms an action touches (its room, queue room, items' rooms, a drop spot), or null.</summary>
        public string CheckAny(IEnumerable<int> rooms, int player, Func<int, string> nameOf)
        {
            if (rooms == null || _holder.Count == 0) return null;
            foreach (int r in rooms) { if (r <= 0) continue; string why = Check(r, player, nameOf); if (why != null) return why; }
            return null;
        }

        /// <summary>Null when the player may act on the room; otherwise the refusal ("Ann is editing this room").</summary>
        public string Check(int room, int player, Func<int, string> nameOf)
        {
            int h = HolderOf(room);
            if (h < 0 || h == player) return null;
            string n = nameOf == null ? null : nameOf(h);
            if (string.IsNullOrEmpty(n)) n = h == 0 ? "the host" : "player " + (h + 1);
            return n + " is editing this room";
        }
    }
}
