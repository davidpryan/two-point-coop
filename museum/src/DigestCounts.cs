extern alias unitycore;
using System;
using System.Collections.Generic;
using System.Globalization;
using TPS.Core.Entities;
using TPS.Game;

namespace TpmCoop
{
    /// <summary>Counts that must be equal on every copy once both have applied the same stream position, added to
    /// MuseumBridge.Digest so drift shows up in the digest compare (and, after SessionOptions.DesyncLimit mismatches in a row,
    /// triggers the host's resync of that client).
    ///
    /// Keys: n.rooms (RoomInstance, plots included), n.items (GameItemInstance placed in a floor area [guess: carried or inventory
    /// items have none]), n.staff (StaffManager.Staff), n.exped (ExpeditionManager._expeditions), n.loans (active loans),
    /// n.research (rooms with an active research project, foreign ones included: Research.Foreign). [IL names]
    ///
    /// Cost: one pass over the level's entity directory for rooms and items; cached for at most 1 s and recomputed after any applied
    /// action or decision (<see cref="Invalidate"/>, called by MuseumBridge.Apply / ApplyDecision), so host and client compare values
    /// computed after the same actions. Off with coop.cfg digest_counts=0 (e.g. if a sim-driven count keeps resyncing a client).</summary>
    public static class DigestCounts
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly Dictionary<string, string> _cache = new Dictionary<string, string>(StringComparer.Ordinal);
        static float _at = -10f;
        static bool _dirty = true;
        static int _errors;

        /// <summary>coop.cfg digest_counts (default on).</summary>
        public static bool Enabled = true;

        public static void Invalidate() { _dirty = true; }

        public static void Write(IDictionary<string, string> d)
        {
            if (!Enabled || d == null) return;
            float now = 0f;
            try { now = unitycore::UnityEngine.Time.realtimeSinceStartup; } catch (Exception) { }
            if (_dirty || now - _at >= 1f || now < _at) { Compute(); _at = now; _dirty = false; }
            foreach (var kv in _cache) d[kv.Key] = kv.Value;
            // n.staff counts hires in flight too (not cached: reservations change between applied actions as copies drop)
            string sv; int staff;
            if (d.TryGetValue("n.staff", out sv) && int.TryParse(sv, NumberStyles.Integer, Inv, out staff))
            {
                int fl = 0;
                try { fl = HirePlace.InFlight(); } catch (Exception) { }
                if (fl > 0) d["n.staff"] = (staff + fl).ToString(Inv);
            }
        }

        static void Compute()
        {
            _cache.Clear();
            try
            {
                int rooms = 0, items = 0;
                var dir = ManagedEntityDirectory._lookupLevel;
                if (dir != null)
                    foreach (var kv in dir)
                    {
                        var e = kv.Value;
                        if (e == null) continue;
                        if (e.TryCast<RoomInstance>() != null) { rooms++; continue; }
                        var it = e.TryCast<GameItemInstance>();
                        if (it != null && it.FloorArea != null) items++;
                    }
                _cache["n.rooms"] = rooms.ToString(Inv);
                _cache["n.items"] = items.ToString(Inv);
            }
            catch (Exception ex) { if (_errors++ < 3) CoopPlugin.Error("digest rooms/items", ex); }
            try
            {
                var sm = StaffManager.Instance;
                if (sm != null && sm.Staff != null) _cache["n.staff"] = sm.Staff.Count.ToString(Inv);
                var em = ExpeditionManager.Instance;
                if (em != null && em._expeditions != null) _cache["n.exped"] = em._expeditions.Count.ToString(Inv);
                var lm = LoanManager.Instance;
                if (lm != null && lm.Offers != null)
                {
                    int n = 0;
                    foreach (var l in lm.Offers) if (l != null && l.Active) n++;
                    _cache["n.loans"] = n.ToString(Inv);
                }
                _cache["n.research"] = Research.ActiveCount().ToString(Inv);
            }
            catch (Exception ex) { if (_errors++ < 3) CoopPlugin.Error("digest counts", ex); }
        }
    }
}
