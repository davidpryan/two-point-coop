using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Mod.Probes;
using CoopRole = TwoPointCoop.Core.Coop.Role;
using TwoPointCoop.Core;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    // Post-spawn follow-ups, the time tunnel era and random research rewards (docs/BRIDGE.md, "Sim outcomes"). [IL] only.
    //   * Post-spawn follow-ups ("pspawn"): every arrival callback runs CreatePatient and then a follow-up the client never ran, because
    //     a client's patient comes from the host's patient decision (CreatePatient only):
    //       CharacterManager.SpawnPatientOnArrival.OnArrived (CharacterManager.cs:125) -> IPatientSpawned.OnPatientSpawned;
    //       AliensManager.SpawnAlienOnArrival.OnArrived (AliensManager.cs:85) -> AliensManager.OnArrival (Add: _aliens, AlienComponent.Setup);
    //       AnachronisticManager.SpawnPatientOnArrival.OnArrived (AnachronisticManager.cs:72) -> OnArrival (Add :199-215: era Setup);
    //       CharacterManager.TimePortalPatientSpawned (CharacterManager.cs:71-88) wraps the owner and adds PatientTimePortalComponent.
    //     Without them a client's challenge patients were never in their challenge's _patients (ChallengeSpecialPatient.cs:164,
    //     ChallengeEarthquakePatients.cs:164, ChallengeHorde.cs:222, ChallengeWaveObjectivesHorde.cs:291), aliens were not set up nor in
    //     AliensManager._aliens, anachronistic patients had era None (Room.CanPatientBeAccepted, Room.cs:510, and
    //     RoomUseEraComponent.CanBeUsedFor refused them) and portal patients had no time-portal component. The host now reports what its
    //     callback did (patient NetId, SpawnFollowup flags, the owner challenge's ObjKey, the AlienComponent's rolled fields) right after
    //     the callback (its "patient" decision came first, from inside CreatePatient), and the client runs the same follow-up on its copy:
    //     OnArrival of the alien/anachronistic manager, the alien's rolls overwritten with the host's, the portal component, the owner's
    //     OnPatientSpawned. A decision whose patient is not here yet waits (FollowupBook, retried twice a second, 120 s); a patient that
    //     an entity frame recreates later (a new object) is registered again only (_aliens with the old object's alien state, the era,
    //     the portal component, the owner's _patients), without the rolls and OnPatientSpawned's side effects.
    //   * Time tunnel era ("ttunnel"): RoomTimeTunnelComponent.Initialise (:15-19) rolls the era with unseeded UnityEngine.Random and
    //     AttemptRoomPreparation switches it (_eraType, _eraSwitchTimer). The host sends each time tunnel's era (room NetId) when the era
    //     or "switching or not" changes (checked once a second); the client writes it (TunnelMirror).
    //   * Random research rewards ("rpick"): RewardResearchPoints.Apply (:21) without a project calls ResearchManager.AwardResearchPoints
    //     (points, null), which picks GetAllProjectsForLevel().RandomItem() with UnityEngine.Random (ResearchManager.cs:313); a client
    //     replaying the end (chend / objective) put the points on another project. The host makes the same pick itself (one
    //     Random.Range over the same list, as RandomItem does), passes it to the original and sends it first, tagged with its reward
    //     scope (RewardScope: the objective/challenge whose rewards RewardUtils.GiveAllRewards is giving, a research completion, a
    //     yearly award). A client's reward takes only a pick of the same scope, and the scope's unused picks are dropped when it ends
    //     there (and when the objective / chend replay for that key ran or was skipped), so a pick for an end the client never replays
    //     no longer goes to the next reward. A reward of an objective no copy can name (ObjKey null: the client finishes it itself) is
    //     not sent: each copy picks.

    internal static class SimFollowDomains
    {
        public const string Spawn = "pspawn", Horde = "horde", Tunnel = "ttunnel", ResearchPick = "rpick";
    }

    internal sealed class SimFollowState
    {
        public readonly FollowupBook Book = new FollowupBook();
        public readonly SentBook TunnelSent = new SentBook();
        public readonly ResearchPicks Picks = new ResearchPicks();
        public float NextBook, NextTunnel;
        public void Clear() { Book.Clear(); TunnelSent.Clear(); Picks.Clear(); RewardScope.Clear(); NextBook = 0f; NextTunnel = 0f; }
    }

    public sealed partial class GameBridge
    {
        internal readonly SimFollowState Follow = new SimFollowState();
        int _unsyncedOwners;

        /// <summary>Client: a decision of this file. False for a domain it does not know (called from ApplyMoreSimDecision).</summary>
        bool ApplyFollowupDecision(string domain, string subject, byte[] payload)
        {
            switch (domain)
            {
                case SimFollowDomains.Spawn: ApplySpawnFollowupDecision(payload); return true;
                case SimFollowDomains.Horde: ApplyHordeDecision(payload); return true;   // SimChallenges.cs
                case SimFollowDomains.Tunnel: ApplyTunnelDecision(payload); return true;
                case SimFollowDomains.ResearchPick: ApplyResearchPickDecision(payload); return true;
                default: return false;
            }
        }

        void SimFollowTick(float now)
        {
            if (Role == CoopRole.Host && SimGate.HostReports)
            {
                if (now >= Follow.NextTunnel) { Follow.NextTunnel = now + 1f; SimTunnelTick(); }
            }
            else if (Role == CoopRole.Client && Follow.Book.Count > 0 && now >= Follow.NextBook)
            {
                Follow.NextBook = now + 0.5f;
                SimFollowupRetry(now);
            }
        }

        // ---- post-spawn follow-ups ------------------------------------------------------------------------------------------

        // the AlienComponent fields AlienComponent.Setup rolls (UnityEngine.Random, RandomUtils.GlobalRandomInstance)
        static readonly string[] AlienFields = { "_daysRemaining", "_daysToNextAlienAppearance", "_bReceptionByPassPending" };

        /// <summary>Host: an arrival callback finished. <paramref name="owner"/> is its IPatientSpawned with a time portal wrapper taken off.</summary>
        internal void EmitSpawnFollowup(Patient p, SpawnFollowup kind, IPatientSpawned owner)
        {
            int id = Ids.IdOf(p);
            if (id == 0) return;   // CreatePatient's postfix numbers every host patient; none means it was not reported at all
            var ch = owner as Challenge;
            string key = ch == null ? null : ObjKey(ch);
            if (owner != null && key == null && _unsyncedOwners++ < 5)
                Log.Write("BRIDGE sim: patient net=" + id + " spawned for a " + owner.GetType().Name + " (not synced: only challenges are)");
            if (kind == SpawnFollowup.None && key == null) return;
            string alien = "";
            if ((kind & SpawnFollowup.Alien) != 0) { var ac = p.GetComponent<AlienComponent>(); if (ac != null) alien = FieldBlob.Encode(ac, AlienFields); }
            SimGate.HostEmit(SimFollowDomains.Spawn, key ?? kind.ToString(), new W().I(id).I((int)kind).S(key ?? "").S(alien).ToArray());
        }

        // pspawn: patient NetId, SpawnFollowup flags, owner challenge key ("" = none), AlienComponent FieldBlob ("" = none)
        void ApplySpawnFollowupDecision(byte[] payload)
        {
            int id = new R(payload).I();
            Follow.Book.Add(id, payload, Time.realtimeSinceStartup);
            Patient p = Find<Patient>(id);
            if (p == null) { Log.Write("BRIDGE sim: follow-up for patient net=" + id + " waits for the patient"); return; }
            RunSpawnFollowup(id, p, payload);
        }

        void SimFollowupRetry(float now)
        {
            foreach (var kv in Follow.Book.Due(id => Find<Patient>(id), now))
            {
                Patient p = Find<Patient>(kv.Key);
                if (p == null) continue;
                ApplyDepth++;
                try { RunSpawnFollowup(kv.Key, p, kv.Value); }
                finally { ApplyDepth--; }
            }
        }

        /// <summary>Client (under the apply flag): the host's arrival follow-up on this copy's patient, in the host's order.</summary>
        void RunSpawnFollowup(int id, Patient p, byte[] payload)
        {
            if (Follow.Book.IsAppliedTo(id, p)) return;
            // A patient the entity frames recreated (a new object for a NetId whose follow-up already ran) is only registered again:
            // no setup rolls kept, no owner side effects (diagnosis, sent to treatment), no alien clock reset (review of PR #54).
            object prev = Follow.Book.Previous(id);
            bool recreated = Follow.Book.IsRecreate(id, p);
            Follow.Book.MarkApplied(id, p);   // first: a throw below must not make the retry run it again every tick
            var r = new R(payload);
            r.I(); var kind = (SpawnFollowup)r.I(); string key = r.S(), alien = r.S();
            var notes = new List<string>();
            if (recreated) notes.Add("recreated: registered again only");
            CharacterManager cm = Game.Level.CharacterManager;
            try
            {
                if ((kind & SpawnFollowup.Alien) != 0)
                {
                    AliensManager am = cm.GetAliensManager();
                    if (am == null) notes.Add("no aliens manager here");
                    else if (!am.Aliens.Contains(p))
                    {
                        var oldP = prev as Patient;
                        if (recreated)
                        {
                            // Add, not OnArrival: the arrival was counted down (_numAlienSpawnsPending, AliensManager.cs:285) the first time.
                            // Add still runs Setup (AliensManager.cs:231: RegisterEvents, the rolls), so the rolls are overwritten below.
                            if (oldP != null) am.Remove(oldP);
                            am.Add(p);
                        }
                        else am.OnArrival(p);   // Add: _aliens, AlienComponent.Setup (rolls), advisor triggers
                        var ac = p.GetComponent<AlienComponent>();
                        // the latest state: the old object's component (its days counted down here since the host's rolls), else the rolls
                        string blob = alien;
                        if (recreated && oldP != null)
                        {
                            try { var oldAc = oldP.GetComponent<AlienComponent>(); if (oldAc != null) blob = FieldBlob.Encode(oldAc, AlienFields); }
                            catch (Exception) { blob = alien; }
                        }
                        if (ac != null && blob.Length > 0) FieldBlob.Apply(ac, blob);
                        notes.Add(ac == null ? "alien (no AlienComponent here)" : "alien");
                    }
                }
                if ((kind & SpawnFollowup.Anachronistic) != 0)
                {
                    AnachronisticManager an = cm.GetAnachronisticManager();
                    if (an == null) notes.Add("no anachronistic manager here");
                    else if (!an.Patients.Contains(p)) { an.OnArrival(p); notes.Add("anachronistic"); }
                }
                if ((kind & SpawnFollowup.TimePortal) != 0 && p.GetComponent<PatientTimePortalComponent>() == null)
                {
                    p.AddComponent<PatientTimePortalComponent>();
                    notes.Add("time portal");
                }
                if (key.Length > 0)
                {
                    var owner = FindObjective(key) as IPatientSpawned;
                    var list = owner == null ? null : Refl.TryGet<List<Patient>>(owner, "_patients");
                    if (owner == null) notes.Add("owner " + key + " is not active here");
                    else if (list != null && list.Contains(p)) notes.Add("owner already has it");
                    else if (recreated && list != null) { ReRegisterWithOwner(owner, list, p, prev as Patient); notes.Add("owner " + key + " (registered)"); }
                    else { owner.OnPatientSpawned(p); notes.Add("owner " + key); }
                }
                Sim.Counters.Applied(SimFollowDomains.Spawn);
            }
            catch (Exception ex) { Log.Error("RunSpawnFollowup net=" + id, ex); }
            if (Sim.Counters.Count(SimFollowDomains.Spawn, 1) <= 20 || notes.Any(n => n.Contains("not")))
                Log.Write("BRIDGE sim: patient net=" + id + " follow-up (host): " + string.Join(", ", notes.ToArray()));
        }

        /// <summary>Client: a recreated challenge patient goes back on its owner's _patients without OnPatientSpawned's one-time side
        /// effects: ChallengeSpecialPatient (:164-180) and ChallengeEarthquakePatients (:164-172) would set the diagnosis again and send
        /// the patient to treatment at once; ChallengeWaveObjectivesHorde (:291-298) would count a pending spawn down again. The special
        /// patient's siren / VIP component (part of the patient, not a side effect) is added when the new object lacks it.</summary>
        static void ReRegisterWithOwner(IPatientSpawned owner, List<Patient> list, Patient p, Patient old)
        {
            if (old != null) list.Remove(old);
            var sp = owner as ChallengeSpecialPatient;
            if (sp != null)
            {
                bool timed = false;
                try { timed = sp.Definition != null && sp.Definition.IsTimed; } catch (Exception) { }
                if (timed)
                {
                    if (p.GetComponent<SirenCharacterComponent>() == null)
                    {
                        var cfg = Refl.TryGet<ChallengeSpecialPatientConfig>(sp, "_config");
                        var siren = cfg == null ? null : cfg.SirenCharacterComponentConfig;
                        if (siren != null) p.AddComponent<SirenCharacterComponent>().Setup(siren);
                    }
                }
                else if (p.GetComponent<SpecialVIPCharacterComponent>() == null) p.AddComponent<SpecialVIPCharacterComponent>();
            }
            list.Add(p);
        }

        // ---- time tunnel era ----------------------------------------------------------------------------------------------

        void SimTunnelTick()
        {
            var ws = Game.WorldState;
            if (ws == null) return;
            var live = new HashSet<string>();
            foreach (Room room in SyncedRooms(ws, Game.Level))
            {
                if (room == null || room.Definition == null || room.Definition._type != RoomDefinition.Type.TimeTunnel) continue;
                var tc = room.GetComponent<RoomTimeTunnelComponent>();
                int id = Ids.IdOf(room);
                if (tc == null || id == 0) continue;
                int era = (int)(IllnessEraType)Refl.Get(tc, "_eraType");
                float timer = (float)Refl.Get(tc, "_eraSwitchTimer");
                if (era == (int)IllnessEraType.None) continue;   // not initialised yet (its first Tick rolls it)
                string k = "tt:" + id;
                live.Add(k);
                if (Follow.TunnelSent.Changed(k, TunnelMirror.Key(era, timer)))
                    SimGate.HostEmit(SimFollowDomains.Tunnel, "room", new W().I(id).I(era).F(timer).ToArray());
            }
            Follow.TunnelSent.Keep(live);
        }

        // ttunnel: room NetId, era (IllnessEraType), switch timer (seconds left when sent)
        void ApplyTunnelDecision(byte[] payload)
        {
            var r = new R(payload);
            int id = r.I(), hostEra = r.I(); float hostTimer = r.F();
            Room room = Find<Room>(id);
            var tc = room == null ? null : room.GetComponent<RoomTimeTunnelComponent>();
            if (tc == null) { Sim.Counters.Skipped(SimFollowDomains.Tunnel); return; }
            int era; float timer;
            if (!TunnelMirror.Merge((int)(IllnessEraType)Refl.Get(tc, "_eraType"), (float)Refl.Get(tc, "_eraSwitchTimer"), hostEra, hostTimer, out era, out timer)) return;
            Refl.Set(tc, "_eraType", (IllnessEraType)era);
            Refl.Set(tc, "_eraSwitchTimer", timer);
            Sim.Counters.Applied(SimFollowDomains.Tunnel);
            if (Sim.Counters.Count(SimFollowDomains.Tunnel, 1) <= 10) Log.Write("BRIDGE sim: time tunnel net=" + id + " era " + (IllnessEraType)era + (timer > 0f ? " (switching, " + timer.ToString("0.0") + " s)" : "") + " (host)");
        }

        // ---- random research reward ---------------------------------------------------------------------------------------

        // rpick: project definition, points, reward scope (RewardScope.Key)
        internal void EmitResearchPick(ResearchProjectDefinition d, float points, string scope)
        {
            string def = Defs.Name(d);
            if (def == "") return;
            SimGate.HostEmit(SimFollowDomains.ResearchPick, def, new W().S(def).F(points).S(scope ?? "").ToArray());
        }

        void ApplyResearchPickDecision(byte[] payload)
        {
            var r = new R(payload);
            string def = r.S(); float points = r.F(); string scope = r.S();
            Follow.Picks.Add(scope, def, points);
            Sim.Counters.Applied(SimFollowDomains.ResearchPick);
        }

        /// <summary>Client: the host's random reward project for this reward scope, or null (none queued: the vanilla pick runs).</summary>
        internal ResearchProjectDefinition TakeResearchPick(string scope, float points)
        {
            float hostPoints;
            string def = Follow.Picks.Take(scope, out hostPoints);
            if (def == null) { Log.Write("BRIDGE sim: random research reward of " + points + " points (" + RewardScope.Describe(scope) + ") with no host pick queued (this copy picks)"); return null; }
            var d = Defs.Find<ResearchProjectDefinition>(def);
            if (d == null) Log.Write("BRIDGE sim: the host's research reward project " + def + " is unknown here (this copy picks)");
            else if (Math.Abs(hostPoints - points) > 0.01f) Log.Write("BRIDGE sim: research reward pick " + def + " was for " + hostPoints + " points, this reward gives " + points);
            return d;
        }

        /// <summary>Client: a reward scope ended here (its rewards were given, or its objective / chend replay ran or was skipped): the
        /// host's picks for it that were not taken are stale and must not reach a later reward of the same key.</summary>
        internal void EndResearchPickScope(string scope)
        {
            if (string.IsNullOrEmpty(scope)) return;
            int n = Follow.Picks.Drop(scope);
            if (n > 0) Log.Write("BRIDGE sim: " + n + " host research reward pick(s) for " + scope + " not used here (dropped)");
        }
    }

    /// <summary>Where a reward is being given (host and client alike): the innermost of RewardUtils.GiveAllRewards with an objective
    /// (its ObjKey, null when the objective has none), ResearchManager.CompleteResearchProject ("research:" + project) and
    /// HospitalAwardsManager.GiveReward ("award:" + year + ":" + type). Outside all of them the scope is "" (untagged).</summary>
    internal static class RewardScope
    {
        internal struct Entry { public bool Synced, Own; public string Key; }
        static readonly Stack<Entry> Stack = new Stack<Entry>();

        /// <summary>False inside the rewards of an objective that has no key (each copy finishes it itself: its picks are local).</summary>
        public static bool Current(out string key)
        {
            if (Stack.Count == 0) { key = ""; return true; }
            var e = Stack.Peek(); key = e.Key ?? ""; return e.Synced;
        }

        /// <summary>Opens a scope; <paramref name="key"/> null means "an objective no copy can name".</summary>
        public static void Push(string key) { Stack.Push(new Entry { Synced = key != null, Own = true, Key = key }); }
        /// <summary>A GiveAllRewards without an objective: keeps the enclosing scope (pushed so the finalizer can pop symmetrically).</summary>
        public static void Inherit()
        {
            var e = Stack.Count == 0 ? new Entry { Synced = true, Key = "" } : Stack.Peek();
            e.Own = false; Stack.Push(e);
        }
        public static void Pop()
        {
            if (Stack.Count == 0) return;
            var e = Stack.Pop();
            var b = GameBridge.Instance;
            if (e.Own && e.Synced && b != null && b.Role == CoopRole.Client) b.EndResearchPickScope(e.Key);
        }
        public static void Clear() { Stack.Clear(); }
        public static string Describe(string key) { return string.IsNullOrEmpty(key) ? "no reward scope" : key; }
    }

    // ---- patches -------------------------------------------------------------------------------------------------------

    /// <summary>Host side of the three arrival callbacks: what the callback's owner is (before: a TimePortalPatientSpawned forgets its
    /// inner owner once called) and what it did (after).</summary>
    internal static class SpawnArrival
    {
        internal sealed class State { public IPatientSpawned Owner; public bool Portal; }
        static readonly Type PortalWrapper = AccessTools.Inner(typeof(CharacterManager), "TimePortalPatientSpawned");

        public static State Before(object callback)
        {
            if (!SimGate.HostReports || callback == null) return null;
            var s = new State();
            var on = Refl.TryGet<IPatientSpawned>(callback, "_onSpawned");
            for (int guard = 0; on != null && PortalWrapper != null && on.GetType() == PortalWrapper && guard < 4; guard++)
            {
                s.Portal = true;
                on = Refl.TryGet<IPatientSpawned>(on, "_onSpawned");
            }
            s.Owner = on;
            return s;
        }

        public static void After(Character result, State s, SpawnFollowup kind)
        {
            var p = result as Patient;
            if (s == null || p == null || !SimGate.HostReports) return;
            if (s.Portal) kind |= SpawnFollowup.TimePortal;
            GameBridge.Instance.EmitSpawnFollowup(p, kind, s.Owner);
        }
    }

    [HarmonyPatch] static class Bridge_SimArrivalPatient
    {
        static MethodBase TargetMethod() { return P.Find(AccessTools.Inner(typeof(CharacterManager), "SpawnPatientOnArrival"), "OnArrived"); }
        static void Prefix(object __instance, out SpawnArrival.State __state)
        {
            __state = null;
            try { __state = SpawnArrival.Before(__instance); } catch (Exception ex) { Log.Error("Bridge_SimArrivalPatient", ex); }
        }
        static void Postfix(Character __result, SpawnArrival.State __state)
        {
            try { SpawnArrival.After(__result, __state, SpawnFollowup.None); } catch (Exception ex) { Log.Error("Bridge_SimArrivalPatient post", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_SimArrivalAlien
    {
        static MethodBase TargetMethod() { return P.Find(AccessTools.Inner(typeof(AliensManager), "SpawnAlienOnArrival"), "OnArrived"); }
        static void Prefix(object __instance, out SpawnArrival.State __state)
        {
            __state = null;
            try { __state = SpawnArrival.Before(__instance); } catch (Exception ex) { Log.Error("Bridge_SimArrivalAlien", ex); }
        }
        static void Postfix(Character __result, SpawnArrival.State __state)
        {
            try { SpawnArrival.After(__result, __state, SpawnFollowup.Alien); } catch (Exception ex) { Log.Error("Bridge_SimArrivalAlien post", ex); }
        }
    }

    /// <summary>Host only: a client skips this callback altogether (Bridge_AnachronisticArrival in Intercepts.cs); its follow-up comes
    /// from the host's pspawn decision.</summary>
    [HarmonyPatch] static class Bridge_SimArrivalAnachronistic
    {
        static MethodBase TargetMethod() { return P.Find(AccessTools.Inner(typeof(AnachronisticManager), "SpawnPatientOnArrival"), "OnArrived"); }
        static void Prefix(object __instance, out SpawnArrival.State __state)
        {
            __state = null;
            try { __state = SpawnArrival.Before(__instance); } catch (Exception ex) { Log.Error("Bridge_SimArrivalAnachronistic", ex); }
        }
        static void Postfix(Character __result, SpawnArrival.State __state)
        {
            try { SpawnArrival.After(__result, __state, SpawnFollowup.Anachronistic); } catch (Exception ex) { Log.Error("Bridge_SimArrivalAnachronistic post", ex); }
        }
    }

    /// <summary>Random research reward (RewardResearchPoints without a project). Host: picks the project the way the original would
    /// (one Random.Range over GetAllProjectsForLevel) and hands it to the original, then reports it with its reward scope. Client: the
    /// host's pick of the same scope.</summary>
    [HarmonyPatch] static class Bridge_SimResearchReward
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ResearchManager), "AwardResearchPoints"); }
        static void Prefix(ResearchManager __instance, float points, ref ResearchProjectDefinition definition)
        {
            try
            {
                if (definition != null) return;
                var b = GameBridge.Instance;
                string scope;
                if (!RewardScope.Current(out scope)) return;   // an objective the clients finish themselves: each copy picks
                if (SimGate.HostReports)
                {
                    var level = Refl.TryGet<Level>(__instance, "_level") ?? Game.Level;
                    List<ResearchProject> all = __instance.GetAllProjectsForLevel(level);
                    if (all.Count == 0) return;
                    ResearchProject pick = all[UnityEngine.Random.Range(0, all.Count)];   // ArrayUtils.RandomItem (ArrayUtils.cs:154)
                    definition = pick.Definition;
                    b.EmitResearchPick(definition, points, scope);
                }
                else if (b != null && b.Role == CoopRole.Client && b.InLevel)
                {
                    var d = b.TakeResearchPick(scope, points);
                    if (d != null) definition = d;
                }
            }
            catch (Exception ex) { Log.Error("Bridge_SimResearchReward", ex); }
        }
    }

    /// <summary>Reward scope of an objective's rewards (RewardUtils.cs:41; LevelObjective.GiveRewards :233, StaffChallenge :160,
    /// MetagameObjective :214, and with a null objective ResearchManager.CompleteResearchProject :191 and
    /// HospitalAwardsManager.GiveReward :612). Every copy.</summary>
    [HarmonyPatch] static class Bridge_SimRewardScopeObjective
    {
        static MethodBase TargetMethod()
        {
            return P.Find(typeof(RewardUtils), "GiveAllRewards", new[] { typeof(Objective), typeof(IReward[]), typeof(Metagame), typeof(Character) });
        }
        static void Prefix(Objective objective, out bool __state)
        {
            __state = true;   // pushed: the finalizer pops exactly what this prefix pushed
            try
            {
                var b = GameBridge.Instance;
                if (objective == null || b == null) RewardScope.Inherit();
                else RewardScope.Push(b.ObjKey(objective));
            }
            catch (Exception ex) { RewardScope.Inherit(); Log.Error("Bridge_SimRewardScopeObjective", ex); }
        }
        static void Finalizer(bool __state) { if (__state) RewardScope.Pop(); }
    }

    /// <summary>Reward scope of a research completion's rewards (host: its own; client: the "research" decision's replay).</summary>
    [HarmonyPatch] static class Bridge_SimRewardScopeResearch
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ResearchManager), "CompleteResearchProject"); }
        static void Prefix(ResearchProject project, out bool __state)
        {
            __state = true;
            string def = "";
            try { def = project == null || project.Definition == null ? "" : Defs.Name(project.Definition); } catch (Exception) { }
            RewardScope.Push("research:" + def);
        }
        static void Finalizer(bool __state) { if (__state) RewardScope.Pop(); }
    }

    /// <summary>Reward scope of a yearly award's hospital rewards (HospitalAwardsManager.GiveReward, :605).</summary>
    [HarmonyPatch] static class Bridge_SimRewardScopeAward
    {
        static MethodBase TargetMethod() { return P.Find(typeof(HospitalAwardsManager), "GiveReward"); }
        static void Prefix(HospitalAwardsManager.AwardType awardType, out bool __state)
        {
            __state = true;
            int y = -1;
            try { var tm = Game.TimelineManager; if (tm != null) y = tm.TotalGameYearsPassed; } catch (Exception) { }
            RewardScope.Push("award:" + y + ":" + (int)awardType);
        }
        static void Finalizer(bool __state) { if (__state) RewardScope.Pop(); }
    }
}
