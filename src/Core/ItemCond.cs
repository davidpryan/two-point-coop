using System;
using System.Collections.Generic;

namespace TwoPointCoop.Core
{
    /// <summary>
    /// Item condition mirror (docs/BRIDGE.md, "Sim outcomes", machine breakdown). Every copy ticks its own item condition
    /// (RoomItem.MaintenanceLevel, 0 = new, 100 = exploded), so the copies drift (repairs, fire damage, earthquakes). The host sends the
    /// values that moved since the last send; a client corrects a value only when the difference is worth it, and never lets the mirror
    /// carry a value to the explosion point: the host's explode decision does that.
    /// </summary>
    public sealed class ItemCondBook
    {
        public const float Step = 2f, Tolerance = 3f, Cap = 99f;
        readonly Dictionary<int, int> _sent = new Dictionary<int, int>();

        /// <summary>Host: true when the item's condition moved enough since the last time it was sent (and records it as sent).</summary>
        public bool Changed(int id, float value)
        {
            int q = (int)Math.Round(value / Step);
            int old;
            if (_sent.TryGetValue(id, out old) && old == q) return false;
            _sent[id] = q;
            return true;
        }

        public static float Decode(int q) { return q * Step; }
        public static int Encode(float v) { return (int)Math.Round(v / Step); }

        /// <summary>Host: forget ids that are gone (so a re-used id is sent again).</summary>
        public void Keep(ISet<int> alive)
        {
            var gone = new List<int>();
            foreach (int id in _sent.Keys) if (!alive.Contains(id)) gone.Add(id);
            foreach (int id in gone) _sent.Remove(id);
        }

        public void Clear() { _sent.Clear(); }
        public int Count { get { return _sent.Count; } }

        /// <summary>Client: the amount to add to <paramref name="local"/> to follow the host's value, 0 when within tolerance. A host value
        /// of 100 or more (about to explode) is held at <see cref="Cap"/>; one already under the cap that the local copy has passed is
        /// pulled back too.</summary>
        public static float Delta(float local, float host)
        {
            float target = host > Cap ? Cap : host;
            if (target < 0f) target = 0f;
            float d = target - local;
            return Math.Abs(d) < Tolerance ? 0f : d;
        }
    }

    /// <summary>What counts as a persistent item for the digest and the condition mirror. Transient clutter (litter, vomit,
    /// medical waste, ectoplasm, ghost capture items, debris, splats) is what a janitor clears (maintenance description Litter,
    /// MedicalWaste or Ghost) or what the level caps by spawn category. It is decided from the item's definition, which is the same
    /// on every copy. HasBeenPurchased is not usable: loading a save sets it on every item (RoomItem.RestoreFromSave), so a copy
    /// that joined or resynced counted all its clutter and pre-placed level items while the host did not, and resynced forever.</summary>
    public static class ItemRules
    {
        public static bool IsClutter(string maintenanceDescription, bool spawnLimited)
        {
            return spawnLimited || maintenanceDescription == "Litter" || maintenanceDescription == "MedicalWaste" || maintenanceDescription == "Ghost";
        }
        public static bool CountsInDigest(string maintenanceDescription, bool spawnLimited) { return !IsClutter(maintenanceDescription, spawnLimited); }
    }
}
