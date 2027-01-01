using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using System.Reflection;
using TH20;
using TwoPointCoop.Mod.Probes;
using CoopRole = TwoPointCoop.Core.Coop.Role;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using UnityEngine;
using NetEntityState = TwoPointCoop.Core.Net.EntityState;

namespace TwoPointCoop.Mod.Bridge
{
    // Host-authoritative simulation outcomes (docs/BRIDGE.md, "Sim outcomes"). Every copy runs its own sim; the outcomes that change
    // what exists or what is counted are decided by the host and sent through the ordered decision stream:
    //   * Client: the chokepoint prefix blocks the local outcome (SimGate.ClientBlocks) and the host's arrives in ApplySimDecision.
    //   * Host: the chokepoint postfix reports what happened (SimGate.HostEmit -> GameBridge.Decide).
    // Player choices on sim objects (send a patient home, vaccinate) are actions (ApplySimAction). Slowly drifting numbers (staff and
    // patient stats, reputation, hospital level) are mirrored through entity frames and HostState.Extra at low rate.
    // Everything here is [IL]: built from the decompile, never run in the game.

    /// <summary>The two halves of every sim chokepoint.</summary>
    internal static class SimGate
    {
        /// <summary>Client, live in a level, not inside our own replay: the local sim's outcome must not run.</summary>
        public static bool ClientBlocks
        {
            get { var b = GameBridge.Instance; return b != null && b.Role == CoopRole.Client && !GameBridge.Applying && b.InLevel; }
        }

        /// <summary>Host, live in a level: report outcomes.</summary>
        public static bool HostReports
        {
            get { var b = GameBridge.Instance; return b != null && b.Role == CoopRole.Host && b.InLevel && GameBridge.DecisionSink != null; }   // also inside Apply: a client's action can cause an outcome
        }

        public static void HostEmit(string domain, string subject, byte[] payload)
        {
            try
            {
                GameBridge.Instance.Decide(domain, subject, payload);
                GameBridge.Instance.Sim.Counters.Emitted(domain);
            }
            catch (Exception ex) { Log.Error("SimGate.HostEmit " + domain, ex); }
        }

        /// <summary>Client: count a blocked local outcome, log the first few of each domain.</summary>
        public static void Blocked(string domain, string what)
        {
            var s = GameBridge.Instance.Sim;
            s.Counters.Blocked(domain);
            if (s.Counters.Count(domain, 0) <= 5) Log.Write("BRIDGE sim: local " + domain + " blocked (" + what + "); the host decides");
        }
    }

    /// <summary>Per-session state of the sim-authority layer.</summary>
    /// <summary>A patient released while the host still has it: what the entity frame needs to bring it back as it was.</summary>
    internal sealed class ReturningPatient { public int Sex = -1; public string First, Last, User; public byte[] Seed; public int Absent; }

    internal sealed class SimState
    {
        public readonly TreatmentBook Treatments = new TreatmentBook();
        public readonly DepartureBook Departures = new DepartureBook();
        public readonly SimCounters Counters = new SimCounters();
        /// <summary>Client: patients an entity frame created before their spawn decision arrived (not yet part of the stream).</summary>
        public readonly HashSet<int> FrameMade = new HashSet<int>();
        /// <summary>Client: parked characters by NetId (hidden, behaviour stopped), waiting for the host's despawn.</summary>
        public readonly Dictionary<int, Character> Parked = new Dictionary<int, Character>();
        /// <summary>Client: the host's spawn seed of each stream patient (Random state of its patient decision), so a patient that is
        /// released while the host still has it comes back from the entity frames with the same look.</summary>
        public readonly Dictionary<int, byte[]> SpawnSeeds = new Dictionary<int, byte[]>();
        /// <summary>Client: patients released after parking too long while the host still listed them, waiting for an entity frame to
        /// recreate them with their identity (sex, names, seed).</summary>
        public readonly Dictionary<int, ReturningPatient> Returning = new Dictionary<int, ReturningPatient>();
        public float NextReport, NextMirrorRead, NextParkTick;
        /// <summary>Host: the game year last seen (awards are emitted when it changes). Client: the host's award results and their year.</summary>
        public int LastYear = -1, AwardsYear = -1;
        /// <summary>Client: the level (Config.UniqueId) of the host's award results in <see cref="Awards"/>.</summary>
        public string AwardsLevel;
        public readonly Dictionary<int, KeyValuePair<bool, int>> Awards = new Dictionary<int, KeyValuePair<bool, int>>();
        public readonly Dictionary<string, string> MirrorCache = new Dictionary<string, string>(StringComparer.Ordinal);
        // second wave (SimRouting.cs, SimChallenges.cs, SimEmergency.cs, SimStats.cs)
        public readonly RouteBook Routes = new RouteBook();
        public readonly SentBook Sent = new SentBook();
        public readonly AmbulanceLoads Loads = new AmbulanceLoads();
        public readonly PendingStats PendingStats = new PendingStats();
        /// <summary>Client: the host's VIP NetId and name per challenge key, for a VIP that has not arrived on this copy yet.</summary>
        public readonly Dictionary<string, byte[]> PendingVip = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        /// <summary>Host: the room in blueprint limbo (NetId), 0 = none. Client: room NetId -> it was open before the host's limbo closed it.</summary>
        public int LimboRoom;
        public readonly Dictionary<int, bool> LimboHere = new Dictionary<int, bool>();
        public float NextChState, NextStats;
        /// <summary>ObjKey of each challenge (its config: fixed for the challenge's life).</summary>
        public readonly Dictionary<Challenge, string> ChallengeKeys = new Dictionary<Challenge, string>();
        /// <summary>Host: the last challenge instance tag given (SimChallenges.cs ChallengeInstanceTag); kept for the session.</summary>
        public int ChallengeSeq;
    }

    public sealed partial class GameBridge
    {
        internal readonly SimState Sim = new SimState();
        static readonly FieldInfo StuckField = AccessTools.Field(typeof(Patient), "_timeStuck");
        /// <summary>Client: the host's score of the challenge whose end is being replayed (ChallengeReward.FindRewardForScore uses it).</summary>
        internal static int? HostChallengeScore;
        /// <summary>Client: the host's completion type of that challenge end (Bridge_SimChallengeResult puts it back after a local re-derivation).</summary>
        internal static Objective.CompletionType? HostChallengeResult;
        internal static Challenge HostChallengeEnding;

        /// <summary>A new level/bind or the end of a session: nothing about the old objects is kept.</summary>
        internal void SimReset(string why)
        {
            _condBook.Clear(); _upgSent.Clear(); _nextCond = 0f; ResearchMirrorReset(); CampaignEnding = false;
            if (Sim.Parked.Count > 0 || Sim.Treatments.Count > 0) Log.Write("BRIDGE sim: reset (" + why + "); " + Sim.Departures.Report() + "; " + Sim.Treatments.Report());
            Sim.Parked.Clear(); Sim.FrameMade.Clear(); Sim.MirrorCache.Clear(); Sim.SpawnSeeds.Clear(); Sim.Returning.Clear();
            Sim.Departures.Clear(); Sim.Treatments.Clear(); Sim.ChallengeKeys.Clear();
            Sim.LastYear = -1;
            // The host's award results survive a client's resync/bind (the same host, the same year: HostAward checks the year and the
            // level, so a held yearly review still gets them); they go when the session ends or this copy hosts.
            if (Role != CoopRole.Client) { Sim.AwardsYear = -1; Sim.AwardsLevel = null; Sim.Awards.Clear(); }
            HostChallengeScore = null; HostChallengeResult = null; HostChallengeEnding = null; LastGhost = null;
            SimMoreReset();
            PestReset();   // SimPests.cs
            TreatFlowReset();   // SimTreatFlow.cs
            BreakReset();   // SimStaffBreaks.cs
        }

        // ---- decisions -------------------------------------------------------------------------------------------------------

        /// <summary>Client: a host sim outcome. False for a domain this layer does not know.</summary>
        internal bool ApplySimDecision(string domain, string subject, byte[] payload)
        {
            switch (domain)
            {
                case SimDomains.Treat: ApplyTreatDecision(payload); return true;
                case SimLeave.Domain: ApplyLeaveDecision(payload); return true;   // SimTreatFlow.cs
                case SimDomains.Death: ApplyPatientModeDecision(payload, true); return true;
                case SimDomains.RageQuit: ApplyPatientModeDecision(payload, false); return true;
                case SimDomains.Ghost: ApplyGhostDecision(payload); return true;
                case SimDomains.Resign: ApplyResignDecision(payload); return true;
                case SimDomains.StaffChallenge: ApplyStaffChallengeDecision(payload); return true;
                case ThreatDomain.Name: ApplyThreatDecision(payload); return true;   // SimStaff.cs: resignation threats
                case SimBreaks.Domain: ApplyBreakDecision(payload); return true;   // SimStaffBreaks.cs: staff breaks (S31-A2)
                case SimDomains.Research: ApplyResearchDecision(payload); return true;
                case SimDomains.ChallengeEnd: ApplyChallengeEndDecision(payload); return true;
                case SimDomains.Objective: ApplyObjectiveDecision(payload); return true;
                case SimDomains.Star: ApplyStarDecision(payload); return true;
                case SimDomains.Awards: ApplyAwardsDecision(payload); return true;
                case SimDomains.ItemCond: ApplyItemCondDecision(payload); return true;
                case SimDomains.ItemFire: ApplyItemFireDecision(payload); return true;
                case SimDomains.ItemExplode: ApplyItemExplodeDecision(payload); return true;
                case SimDomains.ItemWreck: ApplyItemWreckDecision(payload); return true;
                case SimSpawned.Domain: ApplySpawnedDecision(payload); return true;   // SimSpawned.cs
                case SimMirrorDomains.ResearchPoints: case SimMirrorDomains.CampaignDays: case SimMirrorDomains.CampaignEnd: return ApplyMirrorDecision(domain, payload);   // SimResearchMirror.cs
                default: return ApplyMoreSimDecision(domain, subject, payload);   // SimChallenges.cs, SimEmergency.cs, SimStats.cs
            }
        }

        /// <summary>Host apply / client replay of a sim action (player choices on sim objects). False with a reason when unknown.</summary>
        bool ApplySimAction(PlayerAction a, bool replay, out string refuse)
        {
            switch (a.Kind)
            {
                case ActionKind.PatientSendHome: return ApplySendHome(a, out refuse);
                case ActionKind.Vaccinate: return ApplyVaccinate(a, out refuse);
                default: refuse = "not implemented: " + a.Kind; return false;
            }
        }

        // ---- entity frames: stats mirror and departures ------------------------------------------------------------------

        /// <summary>Host: extra per-character values for the entity frame (quantised so unchanged characters cost nothing in deltas).</summary>
        internal void SimProps(Character c, Dictionary<string, string> props)
        {
            try
            {
                if (c.Happiness != null) props["hap"] = StatMirror.Q(c.Happiness.Value(), 1f);
                var st = c as Staff;
                if (st != null)
                {
                    if (st.Energy != null) props["nrg"] = StatMirror.Q(st.Energy.Value(), 1f);
                    if (st.XP != null) props["xp"] = StatMirror.Q(st.XP.Value(), 1f);
                    props["rdy"] = st.IsReadyForPromotion ? Inv.S(st.Rank) : "-";   // ready for promotion at this rank (SimPromotion.cs)
                    NeedProps(st, props);   // hunger, thirst, toilet (S31-A3)
                    StaffBusyProp(st, props);   // satisfying a need or in an interaction: not snapped (S31-A1, SimStaffBreaks.cs)
                }
                var pt = c as Patient;
                if (pt != null)
                {
                    if (pt.Health != null) props["hp"] = StatMirror.Q(pt.Health.Value(), 1f);
                    props["dx"] = StatMirror.Q(pt.DiagnosisCertainty, 1f);
                    RouteProps(pt, props);   // SimRouting.cs
                    if (pt.IsLeavingHospital()) props["lv"] = "1";   // leaving here: a client does not snap it (S29-P2)
                    if (HostTreatedSettled(pt)) props["tx"] = Inv.S((int)pt.TreatmentOutcome);   // slow.treated (S29-P5, SimTreatFlow.cs)
                    if (pt.TreatmentOutcome != Treatment.Outcome.Unknown) props["tdn"] = Inv.S((int)pt.TreatmentOutcome);   // treated now: a client's session catches up (S35-T1)
                }
            }
            catch (Exception ex) { Log.Error("SimProps", ex); }
        }

        /// <summary>Client (under the apply flag): bring this copy's stats to the host's. Values that would trigger an outcome the
        /// host decides itself (health or happiness 0 = death or rage quit) are held at 1; those arrive as decisions.</summary>
        internal void ApplySimProps(Character c, Dictionary<string, string> props)
        {
            try
            {
                Mirror(c.Happiness, props, "hap", 2f, 1f);
                var st = c as Staff;
                if (st != null)
                {
                    Mirror(st.Energy, props, "nrg", 2f, float.NegativeInfinity); Mirror(st.XP, props, "xp", 1f, float.NegativeInfinity); ApplyPromotionReady(st, props);
                    ApplyNeedProps(st, props);   // S31-A3
                    NoteHostStaffMode(st, props);   // S31-A2 (SimStaffBreaks.cs): breaks the host's decisions did not bring
                }
                var pt = c as Patient;
                if (pt != null)
                {
                    Mirror(pt.Health, props, "hp", 2f, 1f);
                    string v; float host;
                    if (props.TryGetValue("dx", out v) && StatMirror.TryParse(v, out host) && Math.Abs(host - pt.DiagnosisCertainty) >= 1f)
                        Refl.SetProp(pt, "DiagnosisCertainty", Mathf.Clamp(host, 0f, 100f));
                    ApplyRouteProps(pt, props);   // SimRouting.cs
                    NoteHostTreated(pt, props);   // SimTreatFlow.cs: slow.treated
                    NoteHostTreatedNow(pt, props);   // SimTreatFlow.cs: the host's treatment ended (S35-T1)
                }
            }
            catch (Exception ex) { Log.Error("ApplySimProps", ex); }
        }

        // ---- staff needs (S31-A3) -----------------------------------------------------------------------------------------
        // Character.Init rolls each need's start value from RandomUtils.GlobalRandomInstance (Character.cs:598), which a hire replay does
        // not share with the host, so a client's staff got hungry, thirsty or needed the toilet at other times than the host's (walks to
        // other machines, other break-room use). The host's values are mirrored like happiness and energy, with a wider tolerance (they
        // rise steadily and drop fast when satisfied); not while this copy's staff member is satisfying a need (its value is falling there).

        static readonly CharacterAttributes.Type[] MirroredNeeds = { CharacterAttributes.Type.Hunger, CharacterAttributes.Type.Thirst, CharacterAttributes.Type.Toilet };
        static readonly string[] NeedKeys = { "hu", "th", "to" };
        internal const float NeedTolerance = 5f;

        static void NeedProps(Staff st, Dictionary<string, string> props)
        {
            var attrs = st.GetCharacterAttributes();
            if (attrs == null) return;
            for (int i = 0; i < MirroredNeeds.Length; i++)
            {
                AttributeFloat a = attrs.GetAttribute(MirroredNeeds[i]);
                if (a != null) props[NeedKeys[i]] = StatMirror.Q(a.Value(), 1f);
            }
        }

        static void ApplyNeedProps(Staff st, Dictionary<string, string> props)
        {
            var sn = st.SatisfyNeedsComponent;
            if (sn != null && sn.SatisfyingNeed) return;
            var attrs = st.GetCharacterAttributes();
            if (attrs == null) return;
            for (int i = 0; i < MirroredNeeds.Length; i++) Mirror(attrs.GetAttribute(MirroredNeeds[i]), props, NeedKeys[i], NeedTolerance, float.NegativeInfinity);
        }

        static void Mirror(AttributeFloat a, Dictionary<string, string> props, string key, float tol, float floor)
        {
            string v; float host;
            if (a == null || !props.TryGetValue(key, out v) || !StatMirror.TryParse(v, out host)) return;
            float d = StatMirror.Delta(a.Value(), host, tol, floor);
            if (d != 0f) a.Modify(d, 1f);
        }

        /// <summary>Client: the host's whole entity frame was applied; release parked characters the host no longer has.</summary>
        internal void SimHostFrame(IList<NetEntityState> host)
        {
            if (Sim.Departures.ParkedCount == 0 && Sim.Returning.Count == 0) return;
            var ids = new HashSet<int>();
            foreach (var e in host) ids.Add(e.NetId);
            // a returning patient the host's whole frames have not listed 3 times in a row is gone there too (its despawn was missed;
            // SimDespawned forgets it otherwise): stop counting it (S45-1)
            if (Sim.Returning.Count > 0)
            {
                List<int> gone = null;
                foreach (var kv in Sim.Returning)
                {
                    if (ids.Contains(kv.Key)) kv.Value.Absent = 0;
                    else if (++kv.Value.Absent >= Sim.Departures.AbsentFrames) (gone ?? (gone = new List<int>())).Add(kv.Key);
                }
                if (gone != null) foreach (int rid in gone) Sim.Returning.Remove(rid);
            }
            if (Sim.Departures.ParkedCount == 0) return;
            var release = Sim.Departures.HostFrame(ids, Time.realtimeSinceStartup);
            foreach (int id in release)
            {
                if (ids.Contains(id))
                {
                    // the host still has it: show it again where the host has it, with its state kept (S29-P4); destroying it made the
                    // next frame recreate it as a fresh patient that started its visit over
                    NetEntityState he = null;
                    foreach (var e in host) if (e.NetId == id) { he = e; break; }
                    if (he == null || !UnparkInPlace(id, new Vector3(he.X, he.Y, he.Z), "parked too long while the host still has it"))
                        ReleaseParked(id, "parked too long while the host still has it", true);
                }
                else ReleaseParked(id, "the host's frames no longer list it");
            }
        }

        // ---- host state: reputation, hospital level ------------------------------------------------------------------------

        /// <summary>Host: mirrored totals, refreshed once a second (ReadHostState runs every frame).</summary>
        internal void SimReadState(HostState s)
        {
            float now = Time.realtimeSinceStartup;
            if (now >= Sim.NextMirrorRead)
            {
                Sim.NextMirrorRead = now + 1f;
                Sim.MirrorCache.Clear();
                try
                {
                    var rep = Game.Level == null ? null : Game.Level.ReputationTracker;
                    if (rep != null) foreach (string f in RepFields) Sim.MirrorCache["rep." + f] = StatMirror.Q((float)Refl.Get(rep, f), 0.01f);
                    if (rep != null) Sim.MirrorCache["rep.ill"] = IllnessRepText(rep);
                    var pr = Game.Level == null ? null : Game.Level.PrestigeTracker;
                    if (pr != null) Sim.MirrorCache["prestige"] = StatMirror.Q((float)Refl.Get(pr, "_totalPoints"), 0.1f);
                }
                catch (Exception ex) { Log.Error("SimReadState", ex); }
            }
            foreach (var kv in Sim.MirrorCache) s.Extra[kv.Key] = kv.Value;
        }

        /// <summary>Host: the per-illness reputations ("def:value;..."; values near 0 left out). ReputationTracker.Update rebuilds the medical
        /// total from these every frame, so mirroring only the total had no effect on a client (S27-M3).</summary>
        static string IllnessRepText(ReputationTracker rep)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var kv in rep.IllnessReputations)
            {
                if (kv.Key == null || kv.Value == null || Math.Abs(kv.Value.Reputation) < 0.005f) continue;
                string n = Defs.Name(kv.Key);
                if (n.Length == 0 || n.IndexOf(':') >= 0 || n.IndexOf(';') >= 0) continue;
                if (sb.Length > 0) sb.Append(';');
                sb.Append(n).Append(':').Append(StatMirror.Q(kv.Value.Reputation, 0.01f));
            }
            return sb.ToString();
        }

        /// <summary>Client: put the host's per-illness reputations on this copy's records (missing ones added, others zeroed); the game's
        /// next Update recomputes each record's normalised value and the medical total from them. True when something changed.</summary>
        static bool ApplyIllnessRep(ReputationTracker rep, string text)
        {
            var host = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (string part in text.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int c = part.LastIndexOf(':'); float v;
                if (c > 0 && StatMirror.TryParse(part.Substring(c + 1), out v)) host[part.Substring(0, c)] = v;
            }
            bool changed = false;
            var recs = rep.IllnessReputations;
            foreach (var kv in recs)
            {
                if (kv.Key == null || kv.Value == null) continue;
                float v; if (!host.TryGetValue(Defs.Name(kv.Key), out v)) v = 0f;
                if (Math.Abs(kv.Value.Reputation - v) >= 0.01f) { kv.Value.Reputation = v; changed = true; }
            }
            foreach (var kv in host)
            {
                var def = Defs.Find<IllnessDefinition>(kv.Key);
                if (def == null || recs.ContainsKey(def)) continue;
                recs.Add(def, new ReputationTracker.IllnessRecord { Reputation = kv.Value });
                changed = true;
            }
            return changed;
        }

        static readonly string[] RepFields = { "_totalMedicalReputation", "_totalPatientReputation", "_desiredTotalPatientReputation", "_totalStaffReputation", "_desiredTotalStaffReputation", "_totalPricesReputation", "_totalSpecialReputation", "_normalisedMedicalReputation", "_normalisedStaffReputation" };

        /// <summary>Client (under the apply flag): the host's reputation totals and hospital level points.</summary>
        internal void SimApplyState(HostState s)
        {
            try
            {
                var rep = Game.Level == null ? null : Game.Level.ReputationTracker;
                if (rep != null)
                {
                    bool changed = false;
                    foreach (string f in RepFields)
                    {
                        string v; float host;
                        if (!s.Extra.TryGetValue("rep." + f, out v) || !StatMirror.TryParse(v, out host)) continue;
                        if (Math.Abs((float)Refl.Get(rep, f) - host) >= 0.01f) { Refl.Set(rep, f, host); changed = true; }
                    }
                    string ill;
                    if (s.Extra.TryGetValue("rep.ill", out ill) && ApplyIllnessRep(rep, ill ?? "")) changed = true;
                    if (changed) Refl.Call(rep, "CalculateOverallHospitalReputation");   // fires OnReputationChangedEvent when the overall value moved
                }
                var pr = Game.Level == null ? null : Game.Level.PrestigeTracker;
                string pv; float hp;
                if (pr != null && s.Extra.TryGetValue("prestige", out pv) && StatMirror.TryParse(pv, out hp))
                {
                    float d = StatMirror.Delta((float)Refl.Get(pr, "_totalPoints"), hp, 0.5f);
                    if (d != 0f) Refl.Call(pr, "Modify", d);   // recomputes the level, fires OnPrestigeChangedEvent (and the level-up sound)
                }
            }
            catch (Exception ex) { Log.Error("SimApplyState", ex); }
        }

        // ---- digest ------------------------------------------------------------------------------------------------------

        /// <summary>Patients that follow the ordered stream: created by a spawn decision (or bound at the join), not yet despawned by
        /// one. Patients being destroyed this frame (the game defers it) and ones an entity frame made early are left out.</summary>
        internal int StreamPatientCount()
        {
            var cm = Game.Level == null ? null : Game.Level.CharacterManager;
            if (cm == null) return 0;
            var dying = Refl.TryGet<List<Character>>(cm, "_destroyedCharacters");
            var live = new List<int>();
            foreach (Patient p in cm.Patients)
            {
                if (dying != null && dying.Contains(p)) continue;
                int id = Ids.IdOf(p);
                if (id != 0) live.Add(id);
            }
            // a released parked patient the host still has counts until the host's frames bring it back (Core StreamPatients, S45-1)
            return StreamPatients.Count(live, Sim.FrameMade, Sim.Returning.Keys);
        }

        // ---- per frame ---------------------------------------------------------------------------------------------------

        /// <summary>Every frame (MainScript.Update postfix): keep parked characters parked, release expired ones, log a summary.</summary>
        internal void SimTick()
        {
            if (Role == CoopRole.Solo || !InLevel) return;
            float now = Time.realtimeSinceStartup;
            if (Role == CoopRole.Client && Sim.Parked.Count > 0 && now >= Sim.NextParkTick)
            {
                // twice a second is plenty (the stuck timer needs 120 s); every frame this copied the dictionary and ran a LINQ query
                Sim.NextParkTick = now + 0.5f;
                foreach (var kv in Sim.Parked)
                {
                    var pt = kv.Value as Patient;
                    if (pt != null) { try { StuckField.SetValue(pt, 0f); } catch (Exception) { } }   // Patient.Update re-enables a stuck behaviour after 120 s
                }
                foreach (int id in Sim.Departures.Expired(now)) ReleaseParked(id, "parked too long");
            }
            if (Role == CoopRole.Host) { SimHostYearWatch(); SimItemsTick(now); SimResearchMirrorTick(now); SimSpawnedTick(); SimVipResendTick(); }
            SimMoreTick(now);   // SimChallenges.cs: challenge counters, limbo rooms, stats, ambulance loads
            if (now >= Sim.NextReport)
            {
                Sim.NextReport = now + 120f;
                string c = Sim.Counters.Report();
                if (c.Length > 0) Log.Write("BRIDGE sim summary: " + c + "; " + TreatFlowReport() + (Role == CoopRole.Client ? "; " + Sim.Treatments.Report() + "; " + Sim.Departures.Report() + "; " + Sim.Routes.Report() + "; " + Sim.Loads.Report() : ""));
            }
        }
    }

    internal static class SimDomains
    {
        public const string Treat = "ptreat", Death = "pdeath", RageQuit = "pragequit", Ghost = "ghost", Resign = "resign", StaffChallenge = "staffch",
            Research = "research", ChallengeEnd = "chend", Objective = "objective", Star = "star", Awards = "awards",
            ItemCond = "icond", ItemFire = "ifire", ItemExplode = "iexpl", ItemWreck = "iwreck";
    }

    [HarmonyPatch] static class Bridge_SimTick
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MainScript), "Update"); }
        static void Postfix() { int fb = FrameBudget.Enter(FrameBudget.S.Sim); try { var b = GameBridge.Instance; if (b != null) b.SimTick(); } catch (Exception ex) { Log.Error("SimTick", ex); } finally { FrameBudget.Exit(fb); } }
    }
}
