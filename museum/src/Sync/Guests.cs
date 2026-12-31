extern alias unitycore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using HarmonyLib;
using TPS.Core.Entities;
using TPS.Game;
using TwoPointCoop.Core.Net;
using V3 = unitycore::UnityEngine.Vector3;
using Q = unitycore::UnityEngine.Quaternion;

namespace TpmCoop
{
    /// <summary>
    /// Guest (visitor) sync, "option A" of museum/README.md: the host owns every guest, clients show puppets.
    ///
    /// Why this shape: guest AI runs in ECS/Burst jobs (ESAction*, *ScoreJob, *UpdateJob) that Harmony cannot patch and whose
    /// randomness the decision channel cannot reach, so the client cannot simulate the host's guests. What is managed [IL, build
    /// 12.1.249096 signatures]: the spawn chokepoints on <c>GuestsManager</c> (<c>SpawnGuest()</c> timer, <c>TryCreateGroup</c>,
    /// <c>SpawnGuest(GuestInstance, Vector3, Quaternion, bool)</c>, <c>SpawnGuestAdvanced</c>), the lists on
    /// <c>CharacterManager</c> (<c>GuestInstances</c>, <c>SpawnedGuestInstances</c>, <c>SpawnedStaffInstances</c>), and per character
    /// <c>Position</c>, <c>Rotation</c>, <c>Warp(Vector3)</c>, <c>SetActionsEnabled(bool)</c>, <c>NavAgent.RotateTowards</c>,
    /// <c>CharacterManager.DestroyCharacter</c>, <c>ECActionEvaluatorExtensions.GetCurrentActionType(ManagedEntity)</c>. No ECS
    /// component is read or written from here (EntityManager.GetComponentData&lt;T&gt; is generic over structs: avoided).
    ///
    /// Host (<see cref="Read"/>, from MuseumBridge.ReadEntities at SessionOptions.EntityHz): one EntityState per guest in
    /// CharacterManager.GuestInstances, NetId = the game's ManagedEntity.ID (level ids are small counters; ids over int.MaxValue are
    /// skipped and counted), Kind "g", position (spawned guests) and Props: r = yaw in 5-degree steps, arch = archetype definition
    /// id, grp = group id, a = current ActionType, u = 1 while the guest exists but is not spawned yet (scheduled arrival).
    /// Spawned staff go as Kind "s" (position only). NetId 0 / Kind "meta" says "this host syncs guests" (Props g = 1, n = count);
    /// a frame without it (sync off on the host, older build) leaves the client's guests alone and lets them spawn locally.
    ///
    /// Client (<see cref="Apply"/>, from MuseumBridge.ApplyEntities):
    /// * a host guest the client has (same id: from the join save, or a group replayed under GameIds.Pin, GuestSpawn.cs) becomes
    ///   a puppet: its actions are switched off (SetActionsEnabled(false), re-asserted every 2 s because a GOOSE graph task can
    ///   switch them back on [guess: that is what ESExecuteTaskSetActionsEnabled does]) and it is moved to the host's position,
    ///   interpolated over the frame interval by a per-frame Warp (guest_move=lerp, default) or snapped (guest_move=snap);
    ///   anything more than 6 m off is snapped at once;
    /// * a host guest missing here for 3 s is created as a fallback (new GuestInstance(archetype) + GuestsManager.SpawnGuest at the
    ///   host's position) with a client-range id, and mapped hostId -> local id; if the real one turns up later (a late replay) the
    ///   fallback is destroyed;
    /// * a client guest the host does not list (left on the host, or a local spawn that slipped through) is destroyed after 1.5 s;
    /// * staff more than 8 m from the host's position are warped (staff AI keeps running on clients: their work is local).
    ///
    /// coop.cfg (read here, all optional): guest_sync=1 (0: host sends nothing, client keeps option B), guest_ai=0 (1: client
    /// guests keep their own AI and are only snapped when 4 m off), guest_move=lerp|snap, guest_fallback=1, staff_snap=1.
    /// </summary>
    public static class GuestSync
    {
        public const string KindGuest = "g", KindStaff = "s", KindMeta = "meta";
        const float SnapMetres = 6f, AiSnapMetres = 4f, StaffSnapMetres = 8f;
        const double MissingGrace = 3, StrayGrace = 1.5, UnspawnedGrace = 8, AssertEvery = 2, StaffCooldown = 5;
        const int MaxCreatesPerFrame = 4, MaxDestroysPerFrame = 12, MaxWarpsPerTick = 200;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // ---- config

        public static class Cfg
        {
            public static bool Sync = true, Ai, Lerp = true, Fallback = true, StaffSnap = true, Refuse = true, Block = true, ReloadMenu;
            static bool _read;

            public static void Load()
            {
                if (_read) return;
                _read = true;
                try
                {
                    var c = CoopCfg.Current;
                    if (c == null || string.IsNullOrEmpty(c.Path) || !File.Exists(c.Path)) return;
                    foreach (var raw in File.ReadAllLines(c.Path))
                    {
                        var line = raw.Trim();
                        int h = line.IndexOf('#'); if (h >= 0) line = line.Substring(0, h).Trim();
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = line.Substring(0, eq).Trim().ToLowerInvariant(), v = line.Substring(eq + 1).Trim().ToLowerInvariant();
                        switch (k)
                        {
                            case "guest_sync": Sync = v != "0"; break;
                            case "guest_ai": Ai = v == "1"; break;
                            case "guest_move": Lerp = v != "snap"; break;
                            case "guest_fallback": Fallback = v != "0"; break;
                            case "staff_snap": StaffSnap = v != "0"; break;
                            case "reload": ReloadMenu = v == "menu"; break;   // menu: a resync leaves via the main menu (JoinFlow)
                            case "guest_block": Block = v != "0"; break;     // 0: the client generates its own guests too (strays go)
                            case "guest_refuse": Refuse = v != "0"; break;   // 0: local guests spawn, then go as strays (round 19e)
                        }
                    }
                    CoopPlugin.Say("[coop] guests: sync=" + Sync + " ai=" + Ai + " move=" + (Lerp ? "lerp" : "snap") + " fallback=" + Fallback + " staff_snap=" + StaffSnap + " refuse=" + Refuse + " block=" + Block + " reload=" + (ReloadMenu ? "menu" : "inplace"));
                }
                catch (Exception ex) { CoopPlugin.Error("guest cfg", ex); }
            }
        }

        /// <summary>Client: null until the first entity frame, then whether the host syncs guests (its frames carry the meta entry).</summary>
        public static bool? HostSyncs;

        /// <summary>True on a client while the host owns guests: local guest generation is blocked (GuestSpawn.cs).</summary>
        public static bool BlockClientSpawns
        {
            get { return Cfg.Sync && Cfg.Block && HostSyncs != false && DecisionHub.BlockLocal; }
        }

        /// <summary>>0 while this client itself spawns a host guest (fallback / forced spawn): the spawn intercepts let it through.</summary>
        public static int Factory;

        public static void Register()
        {
            Cfg.Load();
            GuestSpawn.Register();
        }

        // ==================================================================== host

        static int _skippedIds, _actionTypeFailures;

        // Batch 28b: Read runs at EntityHz and Apply for every host entity frame; their working sets are kept and cleared rather
        // than allocated each time (main thread only). The wrapper-holding map is emptied after each Apply so no guest wrapper
        // outlives the call.
        static readonly HashSet<long> _readSpawned = new HashSet<long>();
        static readonly Dictionary<long, GuestInstance> _applyLocal = new Dictionary<long, GuestInstance>();
        static readonly HashSet<long> _applySpawned = new HashSet<long>(), _applyHostIds = new HashSet<long>(), _applyKeep = new HashSet<long>();
        static readonly List<long> _applyDrop = new List<long>();

        public static void Read(List<EntityState> list)
        {
            Cfg.Load();
            if (!Cfg.Sync) return;
            var cm = CharacterManager.Instance;
            if (cm == null) return;
            int n = 0;
            try
            {
                var spawned = _readSpawned;
                spawned.Clear();
                var sg = cm.SpawnedGuestInstances;
                if (sg != null) for (int i = 0; i < sg.Count; i++) { var g = sg[i]; if (g != null) spawned.Add(g.ID); }
                var all = cm.GuestInstances;
                if (all != null)
                    for (int i = 0; i < all.Count; i++)
                    {
                        var g = all[i];
                        if (g == null) continue;
                        long id = g.ID;
                        if (id <= 0 || id > int.MaxValue) { if (_skippedIds++ < 5) CoopPlugin.Say("[coop] guests: id " + id + " does not fit a NetId, not synced"); continue; }
                        if (g.IsDestroying) continue;
                        var e = new EntityState((int)id, KindGuest);
                        if (spawned.Contains(id))
                        {
                            V3 p = g.Position;
                            e.X = p.x; e.Y = p.y; e.Z = p.z;
                            e.Moving = true;
                            e.Props["r"] = Yaw5(g.Rotation).ToString(Inv);
                        }
                        else e.Props["u"] = "1";
                        long arch = Sys.DefId(g.Archetype);
                        if (arch != 0) e.Props["arch"] = arch.ToString(Inv);
                        var grp = g.Group;
                        if (grp != null) e.Props["grp"] = grp.ID.ToString(Inv);
                        if (_actionTypeFailures < 3)
                        {
                            try { e.Props["a"] = ((int)ECActionEvaluatorExtensions.GetCurrentActionType(g)).ToString(Inv); }
                            catch (Exception ex) { if (++_actionTypeFailures == 3) CoopPlugin.Error("guests: GetCurrentActionType (off from now)", ex); }
                        }
                        list.Add(e);
                        n++;
                    }
                var st = cm.SpawnedStaffInstances;
                if (st != null)
                    for (int i = 0; i < st.Count; i++)
                    {
                        var s = st[i];
                        if (s == null) continue;
                        long id = s.ID;
                        if (id <= 0 || id > int.MaxValue || s.IsDestroying) continue;
                        V3 p = s.Position;
                        list.Add(new EntityState((int)id, KindStaff) { X = p.x, Y = p.y, Z = p.z, Moving = true });
                    }
            }
            catch (Exception ex) { CoopPlugin.Error("guests: read", ex); }
            var meta = new EntityState(0, KindMeta);
            meta.Props["g"] = "1";
            meta.Props["n"] = n.ToString(Inv);
            list.Add(meta);
        }

        static int Yaw5(Q q)
        {
            float y = q.eulerAngles.y;
            int r = (int)Math.Round(y / 5f) * 5;
            return ((r % 360) + 360) % 360;
        }

        // ==================================================================== client

        sealed class Puppet
        {
            public GuestInstance G;
            public V3 From, To;
            public double T0, Dur;
            public float Yaw;
            public bool Done = true;
            public double Asserted = -100;
            public long SeenTick;
            public NavMeshAgentWrapper Nav;   // cached NavAgent (read again every 2 s and after a failure)
            public double NavAt = -100;
        }

        static readonly Dictionary<long, Puppet> _puppets = new Dictionary<long, Puppet>();   // by local id
        static readonly Dictionary<long, long> _fallback = new Dictionary<long, long>();      // host id -> local id
        static readonly Dictionary<long, double> _missingSince = new Dictionary<long, double>();
        static readonly Dictionary<long, double> _straySince = new Dictionary<long, double>();
        static readonly Dictionary<long, double> _unspawnedSince = new Dictionary<long, double>();
        static readonly Dictionary<long, double> _staffSnapped = new Dictionary<long, double>();
        static double _lastApply;
        static long _tick;
        static IntPtr _level;
        static int _fallbackFailures, _warpFailures, _rotateFailures, _freezeFailures;
        static bool _loggedFirst;

        static IntPtr _purgedLevel;

        /// <summary>Before this copy leaves a museum (main menu, reload): undo what the client did to guests while the level is still
        /// whole. Live rounds 15-19: a client died (-36863) at "scene changed to Main" on every exit with guest sync on, and never
        /// with guest_sync=0 (round 19, R2 vs R3), and every dying exit left client-range guests in the id directory. So: puppets get
        /// their actions back, and every client-range guest (fallbacks, refused local spawns) is destroyed the game's own way
        /// (CharacterManager.DestroyCharacter). Once per level; a no-op on hosts and solo copies (no client-range ids).</summary>
        /// <summary>Client-range guests still registered in the level's id directory (0 on hosts and solo copies).</summary>
        public static int ClientGuestsInDirectory()
        {
            int n = 0;
            try
            {
                var dir = ManagedEntityDirectory._lookupLevel;
                if (dir == null) return 0;
                foreach (var kv in dir)
                    if (kv.Key >= GameIds.ClientLocalBase && kv.Value != null && kv.Value.TryCast<GuestInstance>() != null) n++;
            }
            catch (Exception) { }
            return n;
        }

        /// <summary>Round 19g: DestroyCharacter only queues (CharacterManager processes the queue later) and did nothing for these
        /// guests in 5 s: fallbacks (spawned, no group) and guests of replayed groups whose id pin failed (client-range group,
        /// never spawned, not in CharacterManager). So whatever is still registered after the hold is destroyed directly
        /// (ManagedEntity.Destroy through GuestInstance/GuestGroup.Destroy), groups after their guests.</summary>
        public static int ForceDestroyLeftovers()
        {
            int done = 0, failed = 0;
            try
            {
                var dir = ManagedEntityDirectory._lookupLevel;
                if (dir == null) return 0;
                var guests = new List<GuestInstance>();
                var groups = new List<GuestGroup>();
                // Live 2026-12-15 (L2, M1): host-range guests the level teardown does not reach (not in CharacterManager.GuestInstances)
                // were left too, and dropping them from the directory at VerifyOnLevelExit did not save the client: destroy them here.
                var listed = new HashSet<IntPtr>();
                var cm = CharacterManager.Instance;
                var gl = cm != null ? cm.GuestInstances : null;
                if (gl != null) for (int i = 0; i < gl.Count; i++) if (gl[i] != null) listed.Add(gl[i].Pointer);
                int hostRange = 0;
                foreach (var kv in dir)
                {
                    if (kv.Value == null) continue;
                    if (kv.Key < GameIds.ClientLocalBase)
                    {
                        if (gl == null) continue;
                        var hg = kv.Value.TryCast<GuestInstance>();
                        if (hg != null && !listed.Contains(hg.Pointer)) { guests.Add(hg); hostRange++; }
                        continue;
                    }
                    var g = kv.Value.TryCast<GuestInstance>();
                    if (g != null) { guests.Add(g); continue; }
                    var gr = kv.Value.TryCast<GuestGroup>();
                    if (gr != null) groups.Add(gr);
                }
                Factory++;
                try
                {
                    foreach (var g in guests) { try { _puppets.Remove(g.ID); g.Destroy(); done++; } catch (Exception ex) { if (failed++ < 3) CoopPlugin.Say("[coop] guests: direct destroy failed: " + ex.Message); } }
                    var gmgr = GuestsManager.Instance;
                    var gset = gmgr != null ? gmgr._groups : null;
                    // live 2026-12-15 (J1): the level teardown (GuestsManager.Destroy) destroyed the group again ("being destroyed
                    // twice"), since a group stays in GuestsManager._groups after its own Destroy
                    foreach (var gr in groups) { try { gr.Destroy(); done++; try { if (gset != null) gset.Remove(gr); } catch (Exception) { } } catch (Exception ex) { if (failed++ < 3) CoopPlugin.Say("[coop] guests: group destroy failed: " + ex.Message); } }
                }
                finally { Factory--; }
                CoopPlugin.Say("[coop] guests: destroyed " + guests.Count + " guest(s) (" + hostRange + " unlisted in the host's range) and " + groups.Count + " client group(s) directly, " + failed + " failed; "
                    + ClientGuestsInDirectory() + " client guest(s) left in the id directory");
            }
            catch (Exception ex) { CoopPlugin.Error("guests: direct destroy", ex); }
            return done;
        }

        public static void PurgeForLevelExit(string why) { PurgeForLevelExit(why, false); }

        /// <param name="direct">Destroy client guests at once (ManagedEntity.Destroy) instead of queueing them on CharacterManager:
        /// for an in-place reload, which gives no frame for a queue and no hold.</param>
        public static void PurgeForLevelExit(string why, bool direct)
        {
            IntPtr lv = IntPtr.Zero;
            try { var lm = LevelManager.Instance; if (lm != null && lm.Level != null) lv = lm.Level.Pointer; } catch (Exception) { }
            if (lv == IntPtr.Zero || lv == _purgedLevel) return;
            _purgedLevel = lv;
            int unfrozen = 0, destroyed = 0, failed = 0, unlisted = 0;
            try
            {
                foreach (var p in _puppets.Values)
                {
                    try { if (p.G != null && !p.G.IsDestroying) { p.G.SetActionsEnabled(true); unfrozen++; } } catch (Exception) { }
                }
                var cm = CharacterManager.Instance;
                var dir = ManagedEntityDirectory._lookupLevel;
                if (direct)
                {
                    _puppets.Clear(); _fallback.Clear();
                    CoopPlugin.Say("[coop] guests: leaving the level (" + why + "): " + unfrozen + " puppet(s) unfrozen");
                    ForceDestroyLeftovers();
                    return;
                }
                if (cm != null && dir != null)
                {
                    var listed = new HashSet<IntPtr>();
                    var gl = cm.GuestInstances;
                    if (gl != null) for (int i = 0; i < gl.Count; i++) if (gl[i] != null) listed.Add(gl[i].Pointer);
                    var victims = new List<GuestInstance>();
                    foreach (var kv in dir)
                    {
                        if (kv.Key < GameIds.ClientLocalBase || kv.Value == null) continue;
                        var g = kv.Value.TryCast<GuestInstance>();
                        if (g == null) continue;
                        victims.Add(g);
                        if (!listed.Contains(g.Pointer)) unlisted++;
                    }
                    var spawned = new HashSet<IntPtr>();
                    var sl = cm.SpawnedGuestInstances;
                    if (sl != null) for (int i = 0; i < sl.Count; i++) if (sl[i] != null) spawned.Add(sl[i].Pointer);
                    int shown = 0;
                    foreach (var g in victims)
                    {
                        if (shown++ >= 15) break;
                        string grp = "?";
                        try { grp = g.Group == null ? "none" : g.Group.ID.ToString(); } catch (Exception) { }
                        CoopPlugin.Say("[coop] guests: client guest " + g.ID + " listed " + listed.Contains(g.Pointer) + ", spawned " + spawned.Contains(g.Pointer)
                            + ", destroying " + g.IsDestroying + ", group " + grp);
                    }
                    foreach (var g in victims)
                    {
                        try
                        {
                            if (g.IsDestroying) continue;
                            _puppets.Remove(g.ID);
                            Factory++;
                            try { cm.DestroyCharacter(g); } finally { Factory--; }
                            destroyed++;
                        }
                        catch (Exception ex) { if (failed++ < 3) CoopPlugin.Say("[coop] guests: purge destroy failed: " + ex.Message); }
                    }
                }
            }
            catch (Exception ex) { CoopPlugin.Error("guests: purge for level exit", ex); }
            _puppets.Clear(); _fallback.Clear();
            if (unfrozen + destroyed + failed > 0)
                CoopPlugin.Say("[coop] guests: leaving the level (" + why + "): " + unfrozen + " puppet(s) unfrozen, " + destroyed
                    + " client guest(s) destroyed (" + unlisted + " not in CharacterManager), " + failed + " failed");
        }

        public static void Reset()
        {
            _puppets.Clear(); _fallback.Clear(); _missingSince.Clear(); _straySince.Clear(); _unspawnedSince.Clear(); _staffSnapped.Clear();
            _lastApply = 0; _tick = 0; HostSyncs = null; _loggedFirst = false;
            _fallbackFailures = _warpFailures = _rotateFailures = _freezeFailures = 0;
        }

        /// <summary>Batch 26b: a level load (resync, join, new level). CheckLevel only notices a new Level object by its pointer, and
        /// the purge marks the level it ran for the same way; a new Level allocated at the old one's address would keep the old
        /// puppets (their GuestInstances from the torn-down level) and skip the next exit's purge. So both start over here.</summary>
        public static void OnLevelLoad()
        {
            _level = IntPtr.Zero;
            _purgedLevel = IntPtr.Zero;
            Reset();
        }

        static void CheckLevel()
        {
            IntPtr lv = IntPtr.Zero;
            try { var lm = LevelManager.Instance; if (lm != null && lm.Level != null) lv = lm.Level.Pointer; } catch (Exception) { }
            if (lv != _level) { _level = lv; Reset(); }
        }

        static int _badPos;

        public static void Apply(IList<EntityState> host)
        {
            Cfg.Load();
            CheckLevel();
            if (host == null) return;
            EntityState meta = null;
            for (int i = 0; i < host.Count; i++) if (host[i] != null && host[i].NetId == 0 && host[i].Kind == KindMeta) { meta = host[i]; break; }
            HostSyncs = meta != null && Cfg.Sync;
            if (HostSyncs != true) return;

            double now = Runner.Now;
            double dur = _lastApply > 0 ? Math.Max(0.1, Math.Min(2.0, now - _lastApply)) : 0.5;
            _lastApply = now;
            _tick++;
            var cm = CharacterManager.Instance;
            if (cm == null) return;

            int moved = 0, snapped = 0, created = 0, destroyed = 0, missing = 0, forced = 0;
            try
            {
                var local = _applyLocal; local.Clear();
                var spawned = _applySpawned; spawned.Clear();
                var all = cm.GuestInstances;
                if (all != null) for (int i = 0; i < all.Count; i++) { var g = all[i]; if (g != null) local[g.ID] = g; }
                var sg = cm.SpawnedGuestInstances;
                if (sg != null) for (int i = 0; i < sg.Count; i++) { var g = sg[i]; if (g != null) spawned.Add(g.ID); }

                var hostIds = _applyHostIds; hostIds.Clear();
                var keepLocal = _applyKeep; keepLocal.Clear();
                foreach (var e in host)
                {
                    if (e == null || e.Props == null) continue;
                    // batch 29a: a NaN, infinite or far-off position from the stream never reaches Warp, SpawnGuest or the nav agent
                    bool posOk = Sys.Pos(e.X, e.Y, e.Z);
                    if (!posOk && _badPos++ % 200 == 0) Sys.Bad("entity " + e.NetId + " position " + e.X + "," + e.Y + "," + e.Z + " (" + _badPos + " so far)");
                    if (e.Kind == KindStaff) { if (Cfg.StaffSnap && posOk) SnapStaff(e, now); continue; }
                    if (e.Kind != KindGuest) continue;
                    long id = e.NetId;
                    hostIds.Add(id);
                    bool hostUnspawned = e.Props.ContainsKey("u");
                    if (!posOk)   // kept as it is (not a stray), not moved, made or spawned this frame
                    {
                        GuestInstance keep; long kfb;
                        if (local.TryGetValue(id, out keep)) keepLocal.Add(keep.ID);
                        else if (_fallback.TryGetValue(id, out kfb)) keepLocal.Add(kfb);
                        continue;
                    }

                    GuestInstance g;
                    long fb;
                    if (local.TryGetValue(id, out g))
                    {
                        if (_fallback.TryGetValue(id, out fb))   // the real one arrived after a fallback was made: the fallback goes
                        {
                            _fallback.Remove(id);
                            GuestInstance dup;
                            if (fb != id && local.TryGetValue(fb, out dup)) { Destroy(cm, dup); destroyed++; local.Remove(fb); }
                        }
                    }
                    else if (_fallback.TryGetValue(id, out fb))
                    {
                        if (!local.TryGetValue(fb, out g)) { _fallback.Remove(id); g = null; }
                    }
                    if (g == null)
                    {
                        missing++;
                        if (hostUnspawned) continue;   // not in the world on the host either: nothing to show yet
                        double since;
                        if (!_missingSince.TryGetValue(id, out since)) { _missingSince[id] = now; continue; }
                        if (now - since < MissingGrace || created >= MaxCreatesPerFrame) continue;
                        var made = CreateFallback(cm, e);
                        if (made != null) { _fallback[id] = made.ID; keepLocal.Add(made.ID); local[made.ID] = made; spawned.Add(made.ID); created++; _missingSince.Remove(id); }
                        else _missingSince[id] = now;   // try again after another grace period
                        continue;
                    }
                    _missingSince.Remove(id);
                    long lid = g.ID;
                    keepLocal.Add(lid);
                    if (hostUnspawned) continue;
                    if (!spawned.Contains(lid))
                    {
                        double since;
                        if (!_unspawnedSince.TryGetValue(lid, out since)) { _unspawnedSince[lid] = now; continue; }
                        if (now - since < UnspawnedGrace) continue;
                        if (ForceSpawn(g, e)) { forced++; _unspawnedSince.Remove(lid); }
                        else _unspawnedSince[lid] = now;
                        continue;
                    }
                    _unspawnedSince.Remove(lid);
                    if (Drive(g, lid, e, now, dur)) snapped++; else moved++;
                }

                // strays: client guests the host does not have
                foreach (var kv in local)
                {
                    if (hostIds.Contains(kv.Key) || keepLocal.Contains(kv.Key)) { _straySince.Remove(kv.Key); continue; }
                    double since;
                    if (!_straySince.TryGetValue(kv.Key, out since)) { _straySince[kv.Key] = now; continue; }
                    if (now - since < StrayGrace || destroyed >= MaxDestroysPerFrame) continue;
                    if (Destroy(cm, kv.Value)) destroyed++;
                    _straySince.Remove(kv.Key);
                }

                // forget what is gone
                Prune(_straySince, local);
                Prune(_unspawnedSince, local);
                var dropHost = _applyDrop; dropHost.Clear();
                foreach (var k in _missingSince.Keys) if (!hostIds.Contains(k)) dropHost.Add(k);
                foreach (var k in _fallback.Keys) if (!hostIds.Contains(k)) dropHost.Add(k);
                foreach (var k in dropHost)
                {
                    _missingSince.Remove(k);
                    long fb;
                    if (_fallback.TryGetValue(k, out fb)) _fallback.Remove(k);   // the fallback itself is now a stray and goes next frame
                }
                var dropP = _applyDrop; dropP.Clear();
                foreach (var kv in _puppets) if (kv.Value.SeenTick != _tick) dropP.Add(kv.Key);
                foreach (var k in dropP) _puppets.Remove(k);
            }
            catch (Exception ex) { CoopPlugin.Error("guests: apply", ex); }
            finally { _applyLocal.Clear(); }

            if (!_loggedFirst || created + destroyed + forced > 0)
            {
                _loggedFirst = true;
                string hn; meta.Props.TryGetValue("n", out hn);
                CoopPlugin.Say("[coop] guests: host " + hn + ", puppets " + _puppets.Count + ", moved " + moved + ", snapped " + snapped + ", missing " + missing
                    + ", created " + created + ", spawned late " + forced + ", removed " + destroyed);
            }
        }

        static void Prune(Dictionary<long, double> d, Dictionary<long, GuestInstance> local)
        {
            if (d.Count == 0) return;
            var drop = new List<long>();
            foreach (var k in d.Keys) if (!local.ContainsKey(k)) drop.Add(k);
            foreach (var k in drop) d.Remove(k);
        }

        /// <summary>Puppet one host guest towards the host's position. True when it was snapped.</summary>
        static bool Drive(GuestInstance g, long lid, EntityState e, double now, double dur)
        {
            Puppet p;
            if (!_puppets.TryGetValue(lid, out p) || p.G == null || p.G.Pointer != g.Pointer) { p = new Puppet { G = g }; _puppets[lid] = p; }
            p.SeenTick = _tick;
            string r;
            if (e.Props.TryGetValue("r", out r)) p.Yaw = Sys.F(r, p.Yaw);
            var to = new V3(e.X, e.Y, e.Z);

            if (!Cfg.Ai && now - p.Asserted >= AssertEvery && _freezeFailures < 5)
            {
                p.Asserted = now;
                try { g.SetActionsEnabled(false); }
                catch (Exception ex) { if (++_freezeFailures == 5) CoopPlugin.Error("guests: SetActionsEnabled (puppets keep their AI from now)", ex); }
            }

            V3 cur;
            try { cur = g.Position; } catch (Exception) { return false; }
            float dx = cur.x - to.x, dy = cur.y - to.y, dz = cur.z - to.z;
            float d2 = dx * dx + dy * dy + dz * dz;
            if (Cfg.Ai)   // own AI: only big corrections
            {
                p.Done = true;
                if (d2 > AiSnapMetres * AiSnapMetres) { Warp(g, to); return true; }
                return false;
            }
            if (d2 > SnapMetres * SnapMetres || !Cfg.Lerp)
            {
                p.Done = true;
                if (d2 > 0.0004f) { Warp(g, to); Rotate(p, p.Yaw, 1f); }
                return d2 > SnapMetres * SnapMetres;
            }
            p.From = cur; p.To = to; p.T0 = now; p.Dur = dur; p.Done = d2 < 0.0004f;
            return false;
        }

        /// <summary>Per frame on a client: move the puppets along (guest_move=lerp).</summary>
        public static void Frame()
        {
            if (_puppets.Count == 0 || !Runner.IsClient || Cfg.Ai || !Cfg.Lerp) return;
            var b = MuseumBridge.Instance;
            if (b == null || !b.InLevel) return;
            CheckLevel();   // a reload (resync) replaced the level: the puppets are gone with it
            if (_puppets.Count == 0) return;
            double now = Runner.Now;
            float dt;
            try { dt = unitycore::UnityEngine.Time.unscaledDeltaTime; } catch (Exception) { dt = 0.016f; }
            int warps = 0;
            foreach (var p in _puppets.Values)
            {
                if (p.Done || p.G == null) continue;
                if (warps++ >= MaxWarpsPerTick) break;
                double t = p.Dur > 0 ? (now - p.T0) / p.Dur : 1;
                if (t >= 1) { t = 1; p.Done = true; }
                float f = (float)t;
                var pos = new V3(p.From.x + (p.To.x - p.From.x) * f, p.From.y + (p.To.y - p.From.y) * f, p.From.z + (p.To.z - p.From.z) * f);
                Warp(p.G, pos);
                Rotate(p, p.Yaw, dt, now);
            }
        }

        static void Warp(CharacterInstance c, V3 pos)
        {
            if (_warpFailures >= 20) return;
            try { if (!c.IsDestroying) c.Warp(pos); }
            catch (Exception ex) { if (++_warpFailures == 20) CoopPlugin.Error("guests: Warp (puppets stop moving)", ex); }
        }

        /// <summary>[guess] NavMeshAgentWrapper.RotateTowards turns the agent (and the character) towards a direction.</summary>
        /// Batch 29b: the per-frame call reuses the puppet's NavAgent wrapper (read again every 2 s, and at once after a failure),
        /// instead of a native getter call and a new wrapper per puppet per frame; the turn itself is unchanged.
        static void Rotate(Puppet p, float yawDeg, float dt, double now = -1)
        {
            if (_rotateFailures >= 5 || p.G == null) return;
            bool cached = false;
            try
            {
                NavMeshAgentWrapper nav;
                if (now >= 0 && p.Nav != null && now - p.NavAt < 2 && now >= p.NavAt) { nav = p.Nav; cached = true; }
                else { nav = p.G.NavAgent; p.Nav = nav; p.NavAt = now >= 0 ? now : -100; }
                if (nav == null) return;
                double rad = yawDeg * Math.PI / 180.0;
                nav.RotateTowards(new V3((float)Math.Sin(rad), 0f, (float)Math.Cos(rad)), Math.Max(dt, 0.001f));
            }
            catch (Exception ex)
            {
                p.Nav = null;
                if (cached) { Rotate(p, yawDeg, dt); return; }   // a stale cached wrapper: retry once with a fresh read
                if (++_rotateFailures == 5) CoopPlugin.Error("guests: RotateTowards (off from now)", ex);
            }
        }

        static bool Destroy(CharacterManager cm, GuestInstance g)
        {
            try
            {
                if (g == null || g.IsDestroying) return false;
                _puppets.Remove(g.ID);
                Factory++;
                try { cm.DestroyCharacter(g); }
                finally { Factory--; }
                return true;
            }
            catch (Exception ex) { CoopPlugin.Error("guests: destroy", ex); return false; }
        }

        static Q Rot(EntityState e)
        {
            string r;
            float yaw = e.Props.TryGetValue("r", out r) ? Sys.F(r) : 0f;
            return Q.Euler(0f, yaw, 0f);
        }

        /// <summary>A host guest this client never got: make one from its archetype at the host's position [guess: the
        /// (archetype, lastNameTerm, override) constructor plus GuestsManager.SpawnGuest is enough for a puppet; it has no group].
        /// Needs the client id range, so its id can never take a host id.</summary>
        static GuestInstance CreateFallback(CharacterManager cm, EntityState e)
        {
            if (!Cfg.Fallback || _fallbackFailures >= 5 || !GameIds.InClientRange) return null;
            string a;
            var arch = e.Props.TryGetValue("arch", out a) ? Sys.Def<GuestArchetypeDefinition>(Sys.L(a)) : null;
            var gm = GuestsManager.Instance;
            if (arch == null || gm == null) return null;
            Factory++;
            bool was = MuseumBridge.Applying;
            MuseumBridge.Applying = true;
            try
            {
                var g = new GuestInstance(arch, null, null);
                if (!cm.GuestInstances.Contains(g)) cm.AddCharacter(g);
                gm.SpawnGuest(g, new V3(e.X, e.Y, e.Z), Rot(e), true);
                return g;
            }
            catch (Exception ex)
            {
                if (++_fallbackFailures == 5) CoopPlugin.Error("guests: fallback create (off from now)", ex);
                else CoopPlugin.Say("[coop] guests: fallback create failed: " + ex.Message);
                return null;
            }
            finally { MuseumBridge.Applying = was; Factory--; }
        }

        /// <summary>A host guest this client has but never spawned (its arrival did not happen here): spawn it where the host has it.</summary>
        static bool ForceSpawn(GuestInstance g, EntityState e)
        {
            var gm = GuestsManager.Instance;
            if (gm == null) return false;
            Factory++;
            bool was = MuseumBridge.Applying;
            MuseumBridge.Applying = true;
            try { gm.SpawnGuest(g, new V3(e.X, e.Y, e.Z), Rot(e), true); return true; }
            catch (Exception ex) { CoopPlugin.Say("[coop] guests: late spawn failed: " + ex.Message); return false; }
            finally { MuseumBridge.Applying = was; Factory--; }
        }

        static void SnapStaff(EntityState e, double now)
        {
            try
            {
                var s = Sys.Staff(e.NetId);
                if (s == null || s.IsDestroying) return;
                double last;
                if (_staffSnapped.TryGetValue(e.NetId, out last) && now - last < StaffCooldown) return;
                V3 cur = s.Position;
                float dx = cur.x - e.X, dy = cur.y - e.Y, dz = cur.z - e.Z;
                if (dx * dx + dy * dy + dz * dz <= StaffSnapMetres * StaffSnapMetres) return;
                _staffSnapped[e.NetId] = now;
                Warp(s, new V3(e.X, e.Y, e.Z));
            }
            catch (Exception ex) { CoopPlugin.Error("guests: staff snap", ex); }
        }
    }

    /// <summary>Per-frame puppet movement on clients (a second postfix on the same pump as Patches.Pump_GameAppUpdate).</summary>
    [HarmonyPatch(typeof(GameApp), nameof(GameApp.Update))]
    static class GuestSync_Frame
    {
        static void Postfix()
        {
            try { GuestSync.Frame(); } catch (Exception ex) { CoopPlugin.Error("guests: frame", ex); }
        }
    }

    /// <summary>Every switch out of a level goes through App.SetNextGameMode (GameApp.SwitchGameModeToFrontEnd, the client's
    /// leave via Debug_QuitToMenuDontSave, Quit to Menu): purge first, and hold the switch until the destroys have gone through.
    /// Round 19c: DestroyCharacter is deferred, and with the switch right behind it every destroyed guest was still in the id
    /// directory at VerifyOnLevelExit and the client still died. Round 19d: the leave path never reached a SwitchGameModeToFrontEnd
    /// hook. So the first call is skipped while client guests remain; a tick re-issues it with the same config once the directory
    /// has none (or after HoldSeconds).</summary>
    [HarmonyPatch(typeof(TPS.Core.App), nameof(TPS.Core.App.SetNextGameMode))]
    static class Guests_PurgeOnModeSwitch
    {
        const float HoldSeconds = 5f;
        static bool _pass, _ticking;
        static float _heldAt = -1;
        static TPS.Core.App _app;
        static TPS.Core.GameModeConfig _cfg;

        static bool Prefix(TPS.Core.App __instance, TPS.Core.GameModeConfig config)
        {
            if (_pass) return true;
            if (_heldAt >= 0) { _app = __instance; _cfg = config; return false; }   // holding: the latest request wins
            if (GuestSync.ClientGuestsInDirectory() == 0) { GuestSync.PurgeForLevelExit("game mode switch"); return true; }
            GuestSync.PurgeForLevelExit("game mode switch");
            _app = __instance; _cfg = config;
            _heldAt = Sys.Now;
            if (!_ticking) { _ticking = true; Sys.OnTick(Tick); }
            CoopPlugin.Say("[coop] guests: holding the game mode switch until the client guests are gone");
            return false;
        }

        static void Tick()
        {
            if (_heldAt < 0) return;
            int left = GuestSync.ClientGuestsInDirectory();
            float waited = Sys.Now - _heldAt;
            if (left > 0 && waited < HoldSeconds && waited >= 0) return;
            CoopPlugin.Say("[coop] guests: switching game mode after " + waited.ToString("0.00") + " s; " + left + " client guest(s) still in the id directory");
            if (left > 0) GuestSync.ForceDestroyLeftovers();
            _heldAt = -1;
            var app = _app; var cfg = _cfg; _app = null; _cfg = null;
            if (app == null) return;
            _pass = true;
            try { app.SetNextGameMode(cfg); }
            catch (Exception ex) { CoopPlugin.Error("guests: SetNextGameMode after the purge", ex); }
            finally { _pass = false; }
        }
    }
}
