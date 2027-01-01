using System;
using System.Collections.Generic;

namespace TwoPointCoop.Core
{
    /// <summary>
    /// Item condition mirror (docs/BRIDGE.md, "Sim outcomes", machine breakdown). Every copy ticks its own item condition
    /// (RoomItem.MaintenanceLevel, 0 = new, 100 = exploded), so the copies drift (repairs, fire damage, earthquakes). The host sends the
    /// values that moved since the last send; a client corrects a value only when the difference is worth it, and never lets the mirror
    /// carry an item that can explode to the explosion point: the host's explode decision does that.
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

        /// <summary>Client: the amount to add to <paramref name="local"/> to follow the host's value, 0 when within tolerance. For an item
        /// that explodes at 100 (<paramref name="capped"/>: it has a flammable component), a host value of 100 or more is held at
        /// <see cref="Cap"/>, and one already under the cap that the local copy has passed is pulled back too: the host's explode decision
        /// takes it the rest of the way. Any other item follows the host to 100, so its breakdown (RoomItem's Equals(100) callback) happens
        /// on the client when it happened on the host.</summary>
        public static float Delta(float local, float host, bool capped = true)
        {
            float max = capped ? Cap : 100f;
            float target = host > max ? max : host;
            if (target < 0f) target = 0f;
            float d = target - local;
            if (!capped && target >= 100f && local < 100f && d != 0f) return d;   // a breakdown is never left to the tolerance
            return Math.Abs(d) < Tolerance ? 0f : d;
        }
    }

    /// <summary>Which items count in the digest (world.items, world.hospital-items) and which the condition mirror follows.
    /// Transient clutter (litter, vomit, medical waste, ectoplasm, ghost capture items) is what a janitor clears (maintenance
    /// description Litter, MedicalWaste or Ghost) or what the level caps by spawn category; the condition mirror skips only that.
    /// The digest is stricter: an item counts only when its definition has a build price (players buy it; props, debris, splats and
    /// clutter cost nothing) and it was never seen coming out of RoomItemAlgorithms.SpawnItem (<see cref="SpawnedDefs"/>), because
    /// every SpawnItem caller but machine wreckage is each copy's own sim (animation-event props, explosion and earthquake debris,
    /// splats, racoon litter, ghost items) and those items appear and vanish at different times on each copy. All of it is decided
    /// from the definition, which is the same on every copy and survives a save load. HasBeenPurchased is not usable: loading a save
    /// sets it on every item (RoomItem.RestoreFromSave), so a copy that joined or resynced counted all its clutter and pre-placed
    /// level items while the host did not, and resynced forever.</summary>
    public static class ItemRules
    {
        public static bool IsClutter(string maintenanceDescription, bool spawnLimited)
        {
            return spawnLimited || maintenanceDescription == "Litter" || maintenanceDescription == "MedicalWaste" || maintenanceDescription == "Ghost";
        }

        /// <summary>The condition mirror: every item but janitor clutter.</summary>
        public static bool Persistent(string maintenanceDescription, bool spawnLimited) { return !IsClutter(maintenanceDescription, spawnLimited); }

        /// <summary>The digest: not clutter, has a build price, and not a definition SpawnItem produces.</summary>
        public static bool CountsInDigest(string maintenanceDescription, bool spawnLimited, int cost, bool simSpawned)
        {
            return !IsClutter(maintenanceDescription, spawnLimited) && cost > 0 && !simSpawned;
        }

        /// <summary>A move that puts an item back exactly where it stands: the same world spot (within 5 cm, by world offset, since the
        /// request may name another floor plan than the one the item is on) on the same map, facing the same way (angles compared
        /// modulo 360: rotation is stored "% 360", so -90 and 270 are the same facing). The host accepts it without validating the
        /// spot again (PC run 347, coop-contest: a client's cursor put a bench back where it stood but on the neighbouring pharmacy's
        /// floor plan; the host refused with "Invalid start location(s)").</summary>
        public static bool SamePlace(bool sameMap, float dx, float dy, float dz, float fromRot, float toRot)
        {
            if (!sameMap) return false;
            if (dx * dx + dy * dy + dz * dz >= 0.0025f) return false;
            float d = (toRot - fromRot) % 360f; if (d < 0) d += 360f; if (d > 180f) d = 360f - d;
            return d < 0.5f;
        }
    }

    /// <summary>Item definitions seen coming out of RoomItemAlgorithms.SpawnItem (the sim's own items), by definition key. Each copy
    /// learns from its own spawns, and a client also merges the host's set (HostState "spawned"), so a client that loaded the host's
    /// save holding such items excludes them the way the host does even before its own sim spawned one. Kept for the whole process:
    /// definitions do not change between levels, and a resync must not forget them.</summary>
    public sealed class SpawnedDefs
    {
        readonly HashSet<string> _names = new HashSet<string>(StringComparer.Ordinal);

        public int Count { get { return _names.Count; } }

        /// <summary>True when the key is new (empty keys are ignored).</summary>
        public bool Add(string name) { return !string.IsNullOrEmpty(name) && _names.Add(name); }

        public bool Contains(string name) { return !string.IsNullOrEmpty(name) && _names.Contains(name); }

        /// <summary>The set as text: keys sorted, one per line (the same set always gives the same text).</summary>
        public string Pack()
        {
            var l = new List<string>(_names);
            l.Sort(StringComparer.Ordinal);
            return string.Join("\n", l.ToArray());
        }

        /// <summary>Adds every key of a <see cref="Pack"/> text; returns the keys that were new.</summary>
        public List<string> Merge(string packed)
        {
            var added = new List<string>();
            if (string.IsNullOrEmpty(packed)) return added;
            foreach (string n in packed.Split('\n')) if (Add(n.Trim())) added.Add(n.Trim());
            return added;
        }

        public void Clear() { _names.Clear(); }
    }
}
