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
    /// items have none]), n.staff (StaffManager.Staff less fired staff walking out, batch 35b), n.exped (ExpeditionManager._expeditions), n.loans (active loans),
    /// n.research (rooms with an active research project, foreign ones included: Research.Foreign). [IL names]
    ///
    /// Cost: one pass over the level's entity directory for rooms and items; cached for at most 1 s and recomputed after any applied
    /// action or decision (<see cref="Invalidate"/>, called by MuseumBridge.Apply / ApplyDecision), so host and client compare values
    /// computed after the same actions. Invalidate only sets a flag: Compute runs inside <see cref="Write"/>, i.e. only when a
    /// digest is taken (host every SessionOptions.DigestSeconds, client once per host digest it answers, the bot's digest
    /// steps), so a burst of applied actions costs one Compute at the next digest, not one per action (batch 28b review). Off with coop.cfg digest_counts=0 (e.g. if a sim-driven count keeps resyncing a client).</summary>
    public static class DigestCounts
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly Dictionary<string, string> _cache = new Dictionary<string, string>(StringComparer.Ordinal);
        static float _at = -10f;
        static bool _dirty = true;
        static int _errors;

        /// <summary>coop.cfg digest_counts (default on).</summary>
        public static bool Enabled = true;

        /// <summary>coop.cfg digest_slow (default on): the slow.* keys below.</summary>
        public static bool Slow = true;

        /// <summary>"slow.*" keys (Core SlowKeys.cs): host-decided progress that only reaches a client through a decision
        /// (exped.stage/complete, objective.add), so a lost or refused decision left the copies apart for good with no digest key
        /// noticing (the bot-only key exped). Each copy applies these a little apart, so Core counts a difference only once it has
        /// lasted SessionOptions.SlowKeySeconds (30 s), and stops resyncing for a key a resync did not fix (each player's own
        /// career data, say). Keys: slow.exped (POI id:stage per expedition), slow.objectives (active/ended objective counts),
        /// slow.sci (science material id:amount: ScienceMaterialManager.ModifyAmount runs from expedition rewards, workshop projects
        /// and mulching on each copy; mulching is not a synced action, so a client's own mulch left its materials apart).
        /// slow.staff.lv (host staff id:qualification id=level for every qualification, batch 26c: clients no longer gain XP on
        /// their own (Lvl_Up blocks Qualifications.Increase outside an apply), so levels change only through the host's staff.level
        /// decision and the AttrSync qualification snapshot; a lost one now shows up here).
        /// Batch 33b: slow.upgrades (upgrade level:count over the placed items n.items counts, level 0 left out: levels change only
        /// through the host's upgrade.done decision; a histogram, not per id, so an upgrade that replaces the item cannot differ by
        /// id mapping alone) and slow.staff.ex (host staff id:excluded StaffJobType ids, staff with none left out: only op staff.jobs
        /// changes them).</summary>
        static void SlowKeys()
        {
            var em = ExpeditionManager.Instance;
            if (em != null && em._expeditions != null)
            {
                var parts = new List<string>();
                foreach (var kv in em._expeditions)
                {
                    var e = kv.Value;
                    if (e != null) parts.Add((e.POI != null ? e.POI.ID : 0).ToString(Inv) + ":" + e.Stage);
                }
                parts.Sort(StringComparer.Ordinal);
                _cache["slow.exped"] = parts.Count == 0 ? "-" : string.Join(",", parts.ToArray());
            }
            var sci = ScienceMaterialManager.Instance;
            if (sci != null && sci._materials != null)
            {
                var parts = new List<string>();
                foreach (var kv in sci._materials) parts.Add(kv.Key._id.ToString(Inv) + ":" + kv.Value.Amount.ToString(Inv));
                parts.Sort(StringComparer.Ordinal);
                _cache["slow.sci"] = parts.Count == 0 ? "-" : string.Join(",", parts.ToArray());
            }
            var lo = LevelObjectivesManager.Instance;
            if (lo != null)
            {
                int act = lo._objectives != null ? lo._objectives.Count : 0, ended = lo._savedEndedObjectives != null ? lo._savedEndedObjectives.Count : 0;
                _cache["slow.objectives"] = act.ToString(Inv) + "/" + ended.ToString(Inv);
            }
            var sm = StaffManager.Instance;
            if (sm != null && sm.Staff != null)
            {
                var parts = new List<string>();
                var ex = new List<string>();
                var one = new List<long>();
                foreach (var st in sm.Staff)
                {
                    if (!StaffSync.Counted(st)) continue;   // batch 35b: as n.staff, walkers leave at each copy's own pace
                    long id = GameIds.HostId(st);
                    foreach (var q in StaffExtras.AllQuals(st))
                        if (q.Definition != null) parts.Add(id.ToString(Inv) + ":" + GameIds.DefId(q.Definition).ToString(Inv) + "=" + StaffSync.QualLevel(q, 0).ToString(Inv));
                    // batch 33b: job exclusions change only through op staff.jobs (a player's choice) and travel in the join save.
                    // Batch 38b checked: the only writers of StaffInstance.JobExclusions (+0x178) are the StaffInstance save ctor
                    // (load) and StaffUtils.ModifyStaffJobAssignment [asm 0x308b910: HashSet<long>.AddIfNotPresent/Remove on +0x178,
                    // the only raiser of JobExclusionChanged], whose callers are the two UI toggles only [calls.tsv]. The other
                    // HashSet<long> add/remove callers among staff types, CharacterModifier_CannotWorkStaffJobs.Apply/Stop
                    // (traits, status effects), write JobBlockingModifiers (+0x180), not exclusions. So no hire, qualification,
                    // training or room path changes them by itself: the key stays a session key.
                    one.Clear();
                    try { var set = st.JobExclusions; if (set != null) foreach (var j in set) one.Add(j); } catch (Exception) { }
                    if (one.Count == 0) continue;
                    one.Sort();
                    var js = new string[one.Count];
                    for (int i = 0; i < js.Length; i++) js[i] = one[i].ToString(Inv);
                    ex.Add(id.ToString(Inv) + ":" + string.Join("+", js));
                }
                parts.Sort(StringComparer.Ordinal);
                _cache["slow.staff.lv"] = parts.Count == 0 ? "-" : string.Join(",", parts.ToArray());
                ex.Sort(StringComparer.Ordinal);
                _cache["slow.staff.ex"] = ex.Count == 0 ? "-" : string.Join(",", ex.ToArray());
            }
        }


        public static void Invalidate() { _dirty = true; }

        static float _dumpAt = -100f;

        /// <summary>Creatures counted at the last Compute (not in the session digest; the autotest digest shows it as n.creatures).</summary>
        public static int Creatures;

        /// <summary>Animals, fish, ghosts and birds are items whose numbers the simulation changes on each copy by itself (breeding,
        /// deaths, escapes), so n.items leaves them out: a resync cannot fix a count the simulation moves again right after the
        /// load (run AN: 5 resyncs for n.items, "out of step again after its resync"). [guess: creature items carry one of these
        /// components; the n.items item dump marks them "~" to check]</summary>
        internal static bool Creature(GameItemInstance it)
        {
            try
            {
                // litter (run AP: the client had an Item_Litter_Puddle_Water of its own) comes from guests, whom clients
                // only show as puppets: simulation output like the creatures
                var d = it.Definition;
                if (d != null && d.name != null && d.name.StartsWith("Item_Litter", StringComparison.Ordinal)) return true;
                var e = it.Entity;
                return UiActions.Has<ECWildlifeAnimal>(e) || UiActions.Has<ECFish>(e) || UiActions.Has<ECGhost>(e)
                    || UiActions.Has<ECHabitatAnimal>(e) || UiActions.Has<ECTerrariumAnimal>(e) || UiActions.Has<ECAngryBird>(e);
            }
            catch (Exception) { return false; }
        }

        /// <summary>Run AN: the host resynced the client 5 times for n.items ("out of step again after its resync"). On an n.items
        /// mismatch each copy writes its placed items (host id, class, definition; "*" = not added to the world yet) to the trace,
        /// at most every 30 s, so the two lists name the exact extra items.</summary>
        public static void Hook()
        {
            TwoPointCoop.Core.Coop.DigestDiffHook.OnDiff = (who, keys) =>
            {
                if (keys == null) return;
                if (keys.Contains("n.rooms")) RoomDump(who);
                if (!keys.Contains("n.items")) return;
                if (who == "host") ItemRepair.HostSend();   // targeted repair before the resync limit is reached (throttled)
                float now = 0f;
                try { now = unitycore::UnityEngine.Time.realtimeSinceStartup; } catch (Exception) { }
                if (now - _dumpAt < 30f && now >= _dumpAt) return;
                _dumpAt = now;
                Testing.Bot.Trace("[coop] n.items differs (" + who + "): items here: " + ItemList());
            };
        }

        static float _roomDumpAt = -100f;

        /// <summary>Run gaps-edges (map 1, mode 1): the client lacked one of the host's 32 rooms after its join and after both
        /// resyncs (141 notices). On an n.rooms mismatch each copy writes its rooms (host id, definition, floor area id, flags)
        /// to the trace, at most every 30 s, so the two lists name the missing room.</summary>
        static void RoomDump(string who)
        {
            float now = 0f;
            try { now = unitycore::UnityEngine.Time.realtimeSinceStartup; } catch (Exception) { }
            if (now - _roomDumpAt < 30f && now >= _roomDumpAt) return;
            _roomDumpAt = now;
            var all = new List<string>();
            try
            {
                var dir = ManagedEntityDirectory._lookupLevel;
                if (dir != null)
                    foreach (var kv in dir)
                    {
                        var r = kv.Value != null ? kv.Value.TryCast<RoomInstance>() : null;
                        if (r == null) continue;
                        string def = "?", fa = "?", flags = "";
                        try { def = r.Definition != null ? r.Definition.name : "?"; } catch (Exception) { }
                        try { fa = r.FloorArea != null ? GameIds.HostId(r.FloorArea).ToString(Inv) : "none"; } catch (Exception) { }
                        try { if (!r.IsOpen) flags += "c"; } catch (Exception) { }
                        // run AY gaps-edges: plot room 652 (area 651) was on the host only, and gone from the host too after its
                        // quickload, so it may be a plot the save does not keep: b = being built, u = buildable upon (owned)
                        try { var pl = r.FloorArea != null ? r.FloorArea.TryCast<FloorAreaPlotInstance>() : null; if (pl != null) { if (pl.IsBeingBuilt) flags += "b"; if (pl.IsBuildableUpon) flags += "u"; } } catch (Exception) { }
                        try { if (r.FloorArea != null && r.FloorArea.UsesConstructionOverTime) flags += "t"; } catch (Exception) { }
                        all.Add(GameIds.HostId(r) + ":" + def + "@" + fa + (flags.Length > 0 ? "/" + flags : ""));
                    }
            }
            catch (Exception ex) { all.Add("error " + ex.GetType().Name); }
            all.Sort(StringComparer.Ordinal);
            Testing.Bot.Trace("[coop] n.rooms differs (" + who + "): rooms here: " + all.Count + " [" + string.Join(" ", all.ToArray()) + "]");
        }

        internal static string ItemList()
        {
            var all = new List<string>();
            try
            {
                var dir = ManagedEntityDirectory._lookupLevel;
                if (dir != null)
                    foreach (var kv in dir)
                    {
                        var it = kv.Value != null ? kv.Value.TryCast<GameItemInstance>() : null;
                        if (it == null || it.FloorArea == null) continue;
                        string def = "?";
                        try { def = it.Definition != null ? it.Definition.name : "?"; } catch (Exception) { }
                        bool inWorld = true;
                        try { inWorld = it.AddedToWorld; } catch (Exception) { }
                        all.Add(GameIds.HostId(it) + ":" + it.GetIl2CppType().Name + ":" + def + (inWorld ? "" : "*") + (Creature(it) ? "~" : ""));
                    }
            }
            catch (Exception ex) { all.Add("error " + ex.GetType().Name); }
            all.Sort(StringComparer.Ordinal);
            return all.Count + " [" + string.Join(" ", all.ToArray()) + "]";
        }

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

        /// <summary>Batch 33b: upgrade level -> placed items at that level (level 0 left out), filled in Compute's single pass.</summary>
        static readonly SortedDictionary<int, int> _lv = new SortedDictionary<int, int>();

        const byte KindOther = 0, KindRoom = 1, KindItem = 2;
        static readonly Dictionary<IntPtr, byte> _kinds = new Dictionary<IntPtr, byte>();

        /// <summary>Batch 28b: room, item or other, by the object's IL2CPP class (an object's class never changes, so the first
        /// TryCast answer for a class holds for every object of it). Saves the RoomInstance wrapper each room cost just to be
        /// counted, and the two failed casts per guest, staff member and floor area, on every Compute.</summary>
        static byte KindOf(ManagedEntity e)
        {
            IntPtr cls = Il2CppInterop.Runtime.IL2CPP.il2cpp_object_get_class(e.Pointer);
            byte k;
            if (cls != IntPtr.Zero && _kinds.TryGetValue(cls, out k)) return k;
            k = e.TryCast<RoomInstance>() != null ? KindRoom : e.TryCast<GameItemInstance>() != null ? KindItem : KindOther;
            if (cls != IntPtr.Zero) _kinds[cls] = k;
            return k;
        }

        static void Compute()
        {
            _cache.Clear();
            try
            {
                int rooms = 0, items = 0, creatures = 0;
                _lv.Clear();
                var dir = ManagedEntityDirectory._lookupLevel;
                if (dir != null)
                    foreach (var kv in dir)
                    {
                        var e = kv.Value;
                        if (e == null) continue;
                        byte k = KindOf(e);
                        if (k == KindRoom) { rooms++; continue; }
                        if (k != KindItem) continue;
                        var it = e.TryCast<GameItemInstance>();
                        if (it == null || it.FloorArea == null) continue;
                        if (Creature(it)) { creatures++; continue; }
                        items++;
                        if (Slow) { int lv = 0; try { lv = it.UpgradeLevel; } catch (Exception) { } if (lv > 0) { int c; _lv.TryGetValue(lv, out c); _lv[lv] = c + 1; } }
                    }
                _cache["n.rooms"] = rooms.ToString(Inv);
                _cache["n.items"] = items.ToString(Inv);
                Creatures = creatures;
                if (Slow)
                {
                    var parts = new List<string>();
                    foreach (var kv in _lv) parts.Add(kv.Key.ToString(Inv) + ":" + kv.Value.ToString(Inv));
                    _cache["slow.upgrades"] = parts.Count == 0 ? "-" : string.Join(",", parts.ToArray());
                }
            }
            catch (Exception ex) { if (_errors++ < 3) CoopPlugin.Error("digest rooms/items", ex); }
            try
            {
                var sm = StaffManager.Instance;
                if (sm != null && sm.Staff != null)
                {
                    // batch 35b: staff walking out after a fire leave the list at each copy's own pace; count only staff kept
                    int n = 0;
                    foreach (var st in sm.Staff) if (StaffSync.Counted(st)) n++;
                    _cache["n.staff"] = n.ToString(Inv);
                }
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
            if (Slow) try { SlowKeys(); } catch (Exception ex) { if (_errors++ < 3) CoopPlugin.Error("digest slow keys", ex); }
        }
    }
}
