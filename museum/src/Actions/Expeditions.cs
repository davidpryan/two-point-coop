using System;
using System.Collections.Generic;
using HarmonyLib;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>Expeditions: launch, dilemma answers, and the host's random outcomes (dilemma pick, reward pick).
    /// An expedition is named by its POI definition id [IL: ExpeditionManager.TryGetExpeditionForLocation(WorldMapLocationPOIDefinition)].
    ///
    /// Actions:
    ///   op exped.start: loc (WorldMapLocationDefinition id), poi (POI definition id), item (GameItemInstanceID), approach, cargo,
    ///                   exhibit (ExhibitDefinitionID), type, staff (comma list of host staff ids, one per AssignedStaff slot, 0 = empty)
    ///                                                              (ExpeditionManager.AddExpedition)
    ///   op exped.dilemma: poi, choice                              (Expedition.SetDilemmaChoice)
    ///   op exped.cancel: poi                                       (Expedition.Cancel, the player's recall) [IL names]
    ///   op exped.claim: poi, reward (RewardID), idx (index in Expedition.Rewards), inv (move to inventory), art (ArtSync.cs)
    ///                                                              (ExpeditionManager.OnRewardClaimed, the RewardClaimed listener) [IL
    ///                                                              names; guess: the claim is that listener, it creates the reward item,
    ///                                                              so the replay runs under GameIds.Pin]
    /// Decisions:
    ///   exped.dilemma: poi, host Random seed, chosen dilemma id    (Expedition.UpdateDilemma, inlining ExpeditionManager.ChooseDilemma)
    ///   exped.reward: poi, host Random seed, reward id             (covered by exped.complete: WorldMapLocationPOI.SelectReward runs inside OnExpeditionComplete)
    /// Both are called by each copy's own expedition sim at about the same game time. A client that reaches the call after the
    /// host's decision arrived runs it under the host's Random state (same pick [guess]); one that gets there first runs it
    /// locally, and for dilemmas the host's id then overwrites Expedition.DilemmaID (UpdateDilemma's only effect is that one
    /// field store [asm 0x30d3b50: Random.value against the dilemma chance, ChooseRandomDilemma, then DilemmaID], so both copies
    /// end the same). Reward picks: ExpeditionManager.SelectReward has no callers [xref: CallerCount 0], so Exp_SelectReward and
    /// exped.reward never run; the reward is picked by WorldMapLocationPOI.SelectReward inside OnExpeditionComplete, which a
    /// client only runs under the host's exped.complete seed (held until it arrives).</summary>
    public static class Expeditions
    {
        public static void Register()
        {
            ActionRegistry.OnOp("exped.start", Sys.H(ApplyStart));
            ActionRegistry.OnOp("exped.dilemma", Sys.H((PlayerAction a, bool replay, out string refuse) =>
            {
                var e = Find(Sys.L(a.Get("poi")), out refuse);
                if (e == null) return false;
                // Batch 30b: both players see the dilemma and either may answer. The host takes the first answer; a later one (the
                // other player's click still in flight, or a second click while the request was pending) is refused, not applied over it.
                if (!replay && !e.IsWaitingForDilemmaChoice()) { refuse = "that expedition dilemma was already answered"; return false; }
                e.SetDilemmaChoice(Sys.I(a.Get("choice")));
                return true;
            }));
            ActionRegistry.OnOp("exped.cancel", Sys.H((PlayerAction a, bool replay, out string refuse) =>
            {
                var e = Find(Sys.L(a.Get("poi")), out refuse);
                if (e == null) return false;
                if (!replay && !e.CanCancel()) { refuse = "that expedition can no longer be recalled"; return false; }
                e.Cancel();
                return true;
            }));
            ActionRegistry.OnOp("exped.claim", Sys.H(ApplyClaim));
            DecisionHub.On("exped.stage", OnStageDecision);
            DecisionHub.On("exped.dilemma", OnDilemmaDecision);
            DecisionHub.On("exped.reward", OnRewardDecision);
            DecisionHub.On("exped.complete", OnCompleteDecision);
        }

        // ---- completion: ExpeditionManager.OnExpeditionComplete (the Complete listener) shuffles the crew, picks staff with
        // ArrayUtils.RandomItem for status effects and kills (ExpeditionImpact_Kill -> AddMIAStaff), applies incident effects and
        // picks the reward [asm 0x30eed40]. Host: seeded decision exped.complete (seed record, then long poi). Client: its own call
        // waits for the host's seed (held by POI) and runs under it; if the seed came first, the call runs under it at once.

        internal static readonly Dictionary<long, Expedition> HeldComplete = new Dictionary<long, Expedition>();
        // Batch 27b: the host's seed record with its id counter (HostOnly.SeedWithCounter). Before, a completion that ran later than
        // the decision (held seed) used the host's Random state but not its id counter, so whatever the completion created got
        // client ids, and generators nested in it were skipped (BlockLocal: not Applying) though the host never emitted them.
        sealed class HostSeed { public byte[] Seed; public long Nid; }
        static readonly Dictionary<long, HostSeed> _completeSeed = new Dictionary<long, HostSeed>();

        /// <summary>Client: run <paramref name="call"/> as a seeded replay of the host's completion: its Random state, its id counter,
        /// Applying on (so nested host-only generators run, as on the host, where they were not emitted).</summary>
        static void UnderHost(HostSeed h, Action call)
        {
            byte[] mine = HostOnly.Seed();
            bool was = MuseumBridge.Applying;
            HostOnly.SetSeed(h.Seed);
            MuseumBridge.Applying = true;
            try { using (HostOnly.EnterReplay(h.Nid)) call(); }
            finally { MuseumBridge.Applying = was; HostOnly.SetSeed(mine); }
        }
        internal static bool ReplayingComplete;

        // Deferred completions (Expedition type, not studio): Expedition.Update raised Complete into the GameEvents queue; Exp_Complete
        // takes it out (EventStash) and it is raised here, on the next tick (not inside ExpeditionManager's expedition loop, since the
        // listener removes the expedition). Host: under a seed it reports. Client: under the host's seed, held until it arrives.
        sealed class Queued { public TPS.Core.GameEvents.IDelayedGameEvent Ev; public long Poi; }
        static readonly List<Queued> _queued = new List<Queued>();
        static bool _queueTick;

        internal static void QueueComplete(long poi, TPS.Core.GameEvents.IDelayedGameEvent ev)
        {
            if (!_queueTick) { _queueTick = true; Sys.OnTick(RunQueued); }
            _queued.Add(new Queued { Ev = ev, Poi = poi });
        }

        static void RunQueued()
        {
            if (_queued.Count == 0) return;
            // Batch 26b: during a load (resync, join, leave) ClientLive and HostLive are both false, which used to fall through to
            // "the session ended" and raise the old level's stashed Complete event into the teardown. Wait; the load clears the queue.
            if (!Sys.LevelUp) return;
            for (int i = 0; i < _queued.Count; i++)
            {
                var q = _queued[i];
                if (DecisionHub.HostLive)
                {
                    HostOnly.St h;
                    HostOnly.Pre(out h);
                    try { EventStash.Fire(q.Ev); HostOnly.Post(h, "exped.complete", Sys.S(q.Poi), new Sys.W().L(q.Poi)); }
                    finally { HostOnly.End(h); }
                }
                else if (DecisionHub.ClientLive)
                {
                    HostSeed seed;
                    if (!_completeSeed.TryGetValue(q.Poi, out seed)) continue;   // held for the host's outcome
                    _completeSeed.Remove(q.Poi);
                    var ev = q.Ev;
                    UnderHost(seed, () => EventStash.Fire(ev));
                }
                else EventStash.Fire(q.Ev);   // the session ended: run it as the game would
                _queued.RemoveAt(i--);
            }
        }

        static void OnCompleteDecision(string subject, int occ, byte[] payload)
        {
            var r = new Sys.R(payload);
            var h = new HostSeed { Seed = HostOnly.ReadSeed(r) };
            h.Nid = r.L();
            long poi = r.L();
            for (int i = 0; i < _queued.Count; i++)
            {
                if (_queued[i].Poi != poi) continue;
                var q = _queued[i];
                _queued.RemoveAt(i);
                UnderHost(h, () => EventStash.Fire(q.Ev));
                return;
            }
            Expedition e;
            if (!HeldComplete.TryGetValue(poi, out e) || e == null)
            {
                // the client's expedition has not finished yet: run its completion under this seed when it does
                if (_completeSeed.Count >= MaxHeld) { Sys.Bad("exped.complete: " + _completeSeed.Count + " held seeds"); _completeSeed.Clear(); }   // batch 29a
                _completeSeed[poi] = h;
                return;
            }
            HeldComplete.Remove(poi);
            UnderHost(h, () => RunComplete(e));
        }

        /// <summary>A held studio completion (raised immediately, so its Update was skipped): only the ExpeditionManager listener
        /// runs, called directly.</summary>
        static void RunComplete(Expedition e)
        {
            var em = ExpeditionManager.Instance;
            if (em == null || e == null) return;
            var ev = new TPS.Game.GameEvent.ExpeditionEvent.Complete();
            ev.Expedition = e;
            ReplayingComplete = true;
            try { em.OnExpeditionComplete(ref ev); }
            finally { ReplayingComplete = false; }
        }

        /// <summary>Client prefix body: true = run now (a replay, or the host's seed is already here and has been set; the caller
        /// restores <paramref name="saved"/>), false = hold until the host's decision.</summary>
        internal static bool ClientComplete(Expedition e, out byte[] saved, out IDisposable replay, out bool applyingWas)
        {
            saved = null; replay = null; applyingWas = MuseumBridge.Applying;
            if (ReplayingComplete) return true;
            long poi = e != null ? GameIds.DefId(e.POI) : 0;
            if (poi == 0) return true;
            HostSeed seed;
            if (_completeSeed.TryGetValue(poi, out seed))
            {
                _completeSeed.Remove(poi);
                saved = HostOnly.Seed();
                HostOnly.SetSeed(seed.Seed);
                MuseumBridge.Applying = true;   // the caller's finalizer puts it back and disposes the replay
                replay = HostOnly.EnterReplay(seed.Nid);
                return true;
            }
            HeldComplete[poi] = e;
            CoopPlugin.Say("[coop] expedition " + poi + ": completion held for the host's outcome");
            return false;
        }

        internal static Expedition Find(long poiDefId, out string refuse)
        {
            refuse = null;
            var em = ExpeditionManager.Instance;
            var def = GameIds.Def<WorldMapLocationPOIDefinition>(poiDefId);
            Expedition e;
            if (em != null && def != null && em.TryGetExpeditionForLocation(def, out e) && e != null) return e;
            refuse = "no expedition at that location";
            return null;
        }

        static bool ApplyStart(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var em = ExpeditionManager.Instance;
            var wm = WorldMap.Instance;
            var loc = GameIds.Def<WorldMapLocationDefinition>(Sys.L(a.Get("loc")));
            WorldMapLocationPOI poi = null;
            if (em == null || wm == null || loc == null || !wm.GetWorldMapLocationPOI(new WorldMapLocationPOIDefinitionID(Sys.L(a.Get("poi"))), out poi) || poi == null)
            { refuse = "unknown expedition location"; return false; }
            Expedition existing;
            if (!replay && em.TryGetExpeditionForLocation(poi, out existing) && existing != null) { refuse = "an expedition is already there"; return false; }
            // the helipad by host id (run AW: the client sent its own id; the host's staff never boarded a helicopter that was
            // not there, so the host's expedition stayed Loading while the client's flew)
            var pad = GameIds.Item(Sys.L(a.Get("item")));
            if (pad == null) { refuse = "that helipad is not here"; if (!replay) return false; }
            if (!Sys.Ok<EExpeditionApproach>(Sys.I(a.Get("approach"))) || !Sys.Ok<EExpeditionType>(Sys.I(a.Get("type"))))   // batch 29a
            { refuse = "bad expedition approach or type"; Sys.Bad(refuse + " " + a.Get("approach") + "/" + a.Get("type")); return false; }
            var s = new ExpeditionSettings(loc, poi, new GameItemInstanceID(pad != null ? GameIds.Id(pad) : Sys.L(a.Get("item"))));
            s.Approach = (EExpeditionApproach)Sys.I(a.Get("approach"));
            s.CargoModule = new ExpeditionBonusModuleID(Sys.L(a.Get("cargo")));
            s.ChosenExhibit = new ExhibitDefinitionID(Sys.L(a.Get("exhibit")));
            s.ExpeditionType = (EExpeditionType)Sys.I(a.Get("type"));
            var ids = a.Get("staff").Split(new[] { ',' }, StringSplitOptions.None);
            var slots = s.AssignedStaff;
            if (slots != null)
                for (int i = 0; i < slots.Length && i < ids.Length; i++)
                {
                    long host = Sys.L(ids[i]);
                    if (host == 0 || slots[i] == null) continue;
                    var st = GameIds.Staff(host);
                    if (st == null) { refuse = "an assigned staff member is gone"; if (!replay) return false; continue; }
                    slots[i].Staff = new StaffInstanceID(GameIds.Id(st));
                }
            em.AddExpedition(s);
            return true;
        }

        static bool ApplyClaim(PlayerAction a, bool replay, out string refuse)
        {
            var e = Find(Sys.L(a.Get("poi")), out refuse);
            if (e == null) return false;
            var em = ExpeditionManager.Instance;
            IExpeditionRewardInstance reward = null;
            long rid = Sys.L(a.Get("reward"));
            int idx = Sys.I(a.Get("idx"), -1);
            var list = e.Rewards;
            if (list != null)
            {
                for (int i = 0; i < list.Count && reward == null; i++)
                {
                    try { if (list[i] != null && list[i].RewardID == rid) reward = list[i]; } catch (Exception) { }
                }
                if (reward == null && idx >= 0 && idx < list.Count) reward = list[idx];
            }
            if (reward == null) { refuse = "that expedition reward is not here (yet)"; return false; }
            if (!mineCopy(a)) ArtSync.Apply(reward, a.Get("art"));
            var ev = new TPS.Game.GameEvent.ExpeditionEvent.RewardClaimed();
            ev.Expedition = e;
            ev.Reward = reward;
            // "place now" puts the exhibit on the cursor of the copy that runs it: only the claiming player's own copy may do that.
            // Every other copy stores it, and the placement arrives later as MoveItem inv=1 (InventoryPlace.cs finds the stored
            // record by exhibit and seed). Before, a replay took over the other player's cursor.
            bool mine = MuseumBridge.Instance != null && a.Player == MuseumBridge.Instance.LocalPlayer;
            ev.MoveToInventory = Sys.B(a.Get("inv")) || !mine;
            using (GameIds.Pin(a)) em.OnRewardClaimed(ref ev);
            return true;
        }

        static bool mineCopy(PlayerAction a) { var b = MuseumBridge.Instance; return b != null && a.Player == b.LocalPlayer; }

        internal static string[] ClaimArgs(TPS.Game.GameEvent.ExpeditionEvent.RewardClaimed ev)
        {
            var e = ev.Expedition;
            if (e == null || e.POI == null) return null;
            long rid = 0; int idx = -1;
            var r = ev.Reward;
            try { if (r != null) rid = r.RewardID; } catch (Exception) { }
            var list = e.Rewards;
            if (list != null && r != null) for (int i = 0; i < list.Count; i++) if (list[i] != null && list[i].Pointer == r.Pointer) { idx = i; break; }
            string art = ArtSync.Of(r);   // art the reward scene generated on this copy only (ArtSync.cs)
            if (art != null)
                return new[] { "op", "exped.claim", "poi", Sys.S(GameIds.DefId(e.POI)), "reward", Sys.S(rid), "idx", Sys.S(idx), "inv", Sys.S(ev.MoveToInventory), "art", art };
            return new[] { "op", "exped.claim", "poi", Sys.S(GameIds.DefId(e.POI)), "reward", Sys.S(rid), "idx", Sys.S(idx), "inv", Sys.S(ev.MoveToInventory) };
        }

        // ---- host outcomes

        /// <summary>Most held host seeds per kind (batch 29a: one per expedition location in a sound game; a bad peer must not grow them).</summary>
        const int MaxHeld = 256;
        static readonly Dictionary<long, byte[]> _dilemmaSeed = new Dictionary<long, byte[]>();
        static readonly Dictionary<long, byte[]> _rewardSeed = new Dictionary<long, byte[]>();
        static readonly Dictionary<long, long> _dilemmaId = new Dictionary<long, long>();
        internal static readonly HashSet<long> RanLocally = new HashSet<long>();
        internal static readonly Dictionary<long, long> LastDilemma = new Dictionary<long, long>();

        /// <summary>A level load (a new level, a join or a resync): everything above is keyed by POI definition id, which is the
        /// same in every level and save, so without this a completion held for the old level (its Expedition object gone with
        /// that level), a stashed Complete event, a host seed or a "ran locally" mark carried over and met the next expedition to
        /// the same POI: the stale event would be raised, the next host dilemma or reward skipped as "picked locally", or an old
        /// seed used for a new outcome. After a load the copy holds the host's own save, so nothing here is still owed.</summary>
        internal static void Reset()
        {
            HeldComplete.Clear(); _completeSeed.Clear(); _queued.Clear(); ReplayingComplete = false;
            _dilemmaSeed.Clear(); _rewardSeed.Clear(); _dilemmaId.Clear(); RanLocally.Clear(); LastDilemma.Clear();
        }

        /// <summary>Client: the host's expedition moved to a new stage (Exp_Stage). Run AW: each copy moved its own expedition on
        /// (staff boarding, travel) and they split: the host's stayed Loading while the client's flew and came back. Clients now
        /// only move an expedition when the host does.</summary>
        static void OnStageDecision(string subject, int occ, byte[] payload)
        {
            var r = new Sys.R(payload);
            long poi = r.L(); int stageN = r.I();
            if (!Sys.Ok<EExpeditionStage>(stageN)) { Sys.Bad("exped.stage " + poi + " -> " + stageN); return; }   // batch 29a
            var stage = (EExpeditionStage)stageN;
            string refuse;
            var e = Find(poi, out refuse);
            if (e == null) { CoopPlugin.Say("[coop] exped.stage: " + refuse + " (" + poi + " -> " + stage + ")"); return; }
            if (e.Stage == stage) return;
            Testing.Bot.Trace("[coop] exped.stage " + poi + ": " + e.Stage + " -> " + stage);
            try { e.UpdateStage(stage); } catch (Exception ex) { CoopPlugin.Error("exped.stage " + poi, ex); }
        }

        static void OnDilemmaDecision(string subject, int occ, byte[] payload)
        {
            var r = new Sys.R(payload);
            long poi = r.L(); byte[] seed = HostOnly.ReadSeed(r); long dilemma = r.L();
            if (RanLocally.Remove(poi))
            {
                string why;
                var e = Find(poi, out why);
                if (e != null && e.DilemmaID.ID != dilemma) { e.DilemmaID = new ExpeditionDilemmaID(dilemma); CoopPlugin.Say("[coop] expedition " + poi + ": dilemma set to the host's " + dilemma); }
                return;
            }
            if (_dilemmaSeed.Count >= MaxHeld) { Sys.Bad("exped.dilemma: " + _dilemmaSeed.Count + " held seeds"); _dilemmaSeed.Clear(); _dilemmaId.Clear(); }   // batch 29a
            _dilemmaSeed[poi] = seed;
            _dilemmaId[poi] = dilemma;
        }

        static void OnRewardDecision(string subject, int occ, byte[] payload)
        {
            var r = new Sys.R(payload);
            long poi = r.L(); byte[] seed = HostOnly.ReadSeed(r); long reward = r.L();
            if (RanLocally.Remove(-poi)) { CoopPlugin.Say("[coop] expedition " + poi + ": reward picked locally before the host's (" + reward + ")"); return; }
            if (_rewardSeed.Count >= MaxHeld) { Sys.Bad("exped.reward: " + _rewardSeed.Count + " held seeds"); _rewardSeed.Clear(); }   // batch 29a
            _rewardSeed[poi] = seed;
        }

        /// <summary>Client prefix (also during our own replays: an exped.start or exped.dilemma replay can reach the pick, and the
        /// host's decision must be used by that pick, not left for a later one): swap in the host's Random state if its decision is
        /// here. Returns the state to restore; <paramref name="hostId"/> = the host's pick (dilemmas), 0 if unknown.</summary>
        internal static byte[] UseSeed(bool reward, long poi, out long hostId)
        {
            hostId = 0;
            var map = reward ? _rewardSeed : _dilemmaSeed;
            byte[] seed;
            if (!map.TryGetValue(poi, out seed)) { RanLocally.Add(reward ? -poi : poi); return null; }
            map.Remove(poi);
            if (!reward && _dilemmaId.TryGetValue(poi, out hostId)) _dilemmaId.Remove(poi);
            byte[] saved = HostOnly.Seed();
            HostOnly.SetSeed(seed);
            return saved;
        }
    }

    [HarmonyPatch(typeof(ExpeditionManager), nameof(ExpeditionManager.AddExpedition))]
    static class Exp_Add
    {
        static bool Prefix(ExpeditionSettings settings, out bool __state)
        {
            __state = false;
            if (settings == null) return true;
            try
            {
                var poi = settings.POI;
                var staff = new List<string>();
                var slots = settings.AssignedStaff;
                if (slots != null) for (int i = 0; i < slots.Length; i++) staff.Add(slots[i] != null ? Sys.S(GameIds.HostOf(slots[i].Staff.ID)) : "0");
                return Sys.RunOp(out __state, "exped.start",
                    "loc", Sys.S(GameIds.DefId(settings.Location)), "poi", Sys.S(poi != null ? GameIds.DefId(poi.Definition) : 0), "item", Sys.S(GameIds.HostOf(settings.ItemID.ID)),
                    "approach", Sys.S((int)settings.Approach), "cargo", Sys.S(settings.CargoModule.ID), "exhibit", Sys.S(settings.ChosenExhibit.ID),
                    "type", Sys.S((int)settings.ExpeditionType), "staff", string.Join(",", staff));
            }
            catch (Exception ex) { CoopPlugin.Error("expedition start intercept", ex); return true; }
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    /// <summary>Stage changes are the host's (Expeditions.OnStageDecision): the host sends each one, a client's own are blocked.</summary>
    [HarmonyPatch(typeof(Expedition), nameof(Expedition.UpdateStage))]
    static class Exp_Stage
    {
        static bool Prefix(Expedition __instance, EExpeditionStage newStage, out EExpeditionStage __state)
        {
            __state = EExpeditionStage.Idle;
            try { __state = __instance.Stage; } catch (Exception) { }
            return !DecisionHub.BlockLocal;
        }
        static void Postfix(Expedition __instance, EExpeditionStage newStage, EExpeditionStage __state)
        {
            if (!DecisionHub.HostLive || newStage == __state) return;
            try
            {
                long poi = __instance.POI != null ? GameIds.DefId(__instance.POI) : 0;
                if (poi != 0) DecisionHub.Emit("exped.stage", Sys.S(poi), new Sys.W().L(poi).I((int)newStage).ToArray());
            }
            catch (Exception ex) { CoopPlugin.Error("expedition stage", ex); }
        }
    }

    [HarmonyPatch(typeof(ExpeditionManager), nameof(ExpeditionManager.RemoveExpedition))]
    static class Exp_Removed
    {
        static void Postfix(Expedition expedition)
        {
            try { if (expedition != null && expedition.POI != null) Expeditions.LastDilemma.Remove(GameIds.DefId(expedition.POI)); } catch (Exception) { }
        }
    }

    [HarmonyPatch(typeof(Expedition), nameof(Expedition.SetDilemmaChoice))]
    static class Exp_Dilemma
    {
        static bool Prefix(Expedition __instance, int choiceIndex)
        {
            if (__instance.POI == null) return true;
            return !Sys.Op("exped.dilemma", "poi", Sys.S(GameIds.DefId(__instance.POI)), "choice", Sys.S(choiceIndex));
        }
    }

    /// <summary>The dilemma pick. ExpeditionManager.ChooseDilemma has no callers in the build: the compiler inlined it into
    /// Expedition.UpdateDilemma (called from the Expedition constructor, i.e. inside AddExpedition), so the seed swap sits here.</summary>
    [HarmonyPatch(typeof(Expedition), nameof(Expedition.UpdateDilemma))]
    static class Exp_ChooseDilemma
    {
        public sealed class St { public byte[] Seed; public long HostId; public long Poi; }

        static void Prefix(Expedition __instance, out St __state)
        {
            __state = null;
            long poi = 0;
            try { if (__instance.POI != null) poi = GameIds.DefId(__instance.POI); } catch (Exception) { }
            if (poi == 0) return;
            if (DecisionHub.HostLive) { __state = new St { Seed = HostOnly.Seed(), Poi = poi }; return; }
            if (!DecisionHub.ClientLive) return;   // not BlockLocal: replays (Applying) must use the host's pick too
            long hostId;
            var saved = Expeditions.UseSeed(false, poi, out hostId);
            if (saved != null) __state = new St { Seed = saved, HostId = hostId, Poi = poi };
        }
        static void Postfix(Expedition __instance, St __state)
        {
            if (__state == null || __state.Seed == null) return;
            try
            {
                long picked = __instance.DilemmaID.ID;
                if (DecisionHub.HostLive)
                {
                    // Batch 27c: every pick is announced. UpdateDilemma's only direct caller is the Expedition constructor [xref], so
                    // this runs once per expedition; the old "announce changes only" skipped a second expedition to the same POI with
                    // the same pick (often 0, no dilemma), which left the client's own pick standing and a stale RanLocally mark that
                    // made it drop the host's next dilemma for that POI.
                    Expeditions.LastDilemma[__state.Poi] = picked;
                    var w = new Sys.W().L(__state.Poi);
                    HostOnly.WriteSeed(w, __state.Seed);
                    DecisionHub.Emit("exped.dilemma", Sys.S(__state.Poi), w.L(picked).ToArray());
                    return;
                }
                HostOnly.SetSeed(__state.Seed);   // give the client its own Random state back
                // the host's pick wins even if the seeded run picked differently here (inputs that differ between copies)
                if (__state.HostId != 0 && picked != __state.HostId)
                {
                    CoopPlugin.Say("[coop] expedition " + __state.Poi + ": dilemma " + picked + " replaced by the host's " + __state.HostId);
                    __instance.DilemmaID = new ExpeditionDilemmaID(__state.HostId);
                }
            }
            catch (Exception ex) { CoopPlugin.Error("expedition dilemma pick", ex); }
        }
    }

    /// <summary>Completion is raised only from Expedition.Update in the DropStaff stage [asm 0x30d3fe0]: a studio expedition raises
    /// it immediately (its listeners run inside this call), a field expedition queues it once the last staff member is dropped.
    /// The listener, ExpeditionManager.OnExpeditionComplete, takes a ref-struct event, which breaks a native hook, so this wraps its
    /// raiser instead: around the call for the immediate case, and by taking the queued event (Expeditions.QueueComplete).</summary>
    [HarmonyPatch(typeof(Expedition), nameof(Expedition.Update))]
    static class Exp_Complete
    {
        public sealed class St { public HostOnly.St H; public byte[] Saved; public long Poi; public bool Immediate; public Sys.Tap Tap; public IDisposable Replay; public bool ApplyingWas; }

        static bool Prefix(Expedition __instance, out St __state)
        {
            __state = null;
            try
            {
                if (!DecisionHub.HostLive && !DecisionHub.ClientLive) return true;
                if (__instance.Stage != EExpeditionStage.DropStaff) return true;
                long poi = __instance.POI != null ? GameIds.DefId(__instance.POI) : 0;
                if (poi == 0) return true;
                __state = new St { Poi = poi };
                if (__instance.ExpeditionType == EExpeditionType.StudioRoom)
                {
                    __state.Immediate = true;
                    if (DecisionHub.HostLive) return HostOnly.Pre(out __state.H);
                    return Expeditions.ClientComplete(__instance, out __state.Saved, out __state.Replay, out __state.ApplyingWas);   // false: held, this Update is skipped
                }
                __state.Tap = Sys.Mark();
                return true;
            }
            catch (Exception exn) { CoopPlugin.Error("expedition complete", exn); return true; }
        }

        static void Postfix(Expedition __instance, St __state)
        {
            if (__state == null) return;
            try
            {
                if (__state.Immediate)
                {
                    if (__state.Saved != null) { HostOnly.SetSeed(__state.Saved); return; }
                    if (DecisionHub.HostLive) HostOnly.Post(__state.H, "exped.complete", Sys.S(__state.Poi), new Sys.W().L(__state.Poi));
                    return;
                }
                if (__instance.Stage == EExpeditionStage.DropStaff) return;   // staff still being dropped
                var ev = EventStash.TakeLast(__state.Tap, "ExpeditionEvent+Complete");
                if (ev != null) Expeditions.QueueComplete(__state.Poi, ev);
            }
            catch (Exception ex) { CoopPlugin.Error("expedition complete", ex); }
        }

        static void Finalizer(St __state)
        {
            if (__state == null || !__state.Immediate) return;
            HostOnly.End(__state.H);
            if (__state.Replay != null)
            {
                MuseumBridge.Applying = __state.ApplyingWas;
                __state.Replay.Dispose();
                __state.Replay = null;
                if (__state.Saved != null) HostOnly.SetSeed(__state.Saved);   // also when Update threw (the postfix did not run)
            }
        }
    }

    [HarmonyPatch(typeof(ExpeditionManager), nameof(ExpeditionManager.SelectReward))]
    static class Exp_SelectReward
    {
        static void Prefix(WorldMapLocationPOI poi, out byte[] __state)
        {
            __state = null;
            long id = poi != null ? GameIds.DefId(poi.Definition) : 0;
            if (DecisionHub.HostLive) { __state = HostOnly.Seed(); return; }
            if (!DecisionHub.ClientLive || id == 0) return;   // not BlockLocal: replays (Applying) must use the host's seed too
            long unused;
            __state = Expeditions.UseSeed(true, id, out unused);
        }
        static void Postfix(WorldMapLocationPOI poi, IExpeditionRewardInstance __result, byte[] __state)
        {
            if (__state == null) return;
            long id = poi != null ? GameIds.DefId(poi.Definition) : 0;
            if (DecisionHub.HostLive)
            {
                var w = new Sys.W().L(id);
                HostOnly.WriteSeed(w, __state);
                long rid = 0;
                try { if (__result != null) rid = __result.RewardID; } catch (Exception) { }
                DecisionHub.Emit("exped.reward", Sys.S(id), w.L(rid).ToArray());
                return;
            }
            HostOnly.SetSeed(__state);
        }
    }

    /// <summary>The player recalls an expedition.</summary>
    [HarmonyPatch(typeof(Expedition), nameof(Expedition.Cancel))]
    static class Exp_Cancel
    {
        static bool Prefix(Expedition __instance, out bool __state)
        {
            __state = false;
            if (__instance.POI == null) return true;
            return Sys.RunOp(out __state, "exped.cancel", "poi", Sys.S(GameIds.DefId(__instance.POI)));
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    /// <summary>The player claims an expedition reward. The reward scene's exit coroutine raises RewardClaimed when claimReward is
    /// set, and ExpeditionManager.OnRewardClaimed applies it; that listener takes a ref-struct event (no native hook), so the claim
    /// is taken where the coroutine is made. The claim then runs at once through the op (host: its native run, under the nest;
    /// client: a request, applied by the host's replay), and the coroutine is told not to claim [guess: claimReward only gates
    /// the raise; the fade back to the level still runs].</summary>
    [HarmonyPatch(typeof(TPS.Game.ExpeditionRewards.ExpeditionRewardScene), nameof(TPS.Game.ExpeditionRewards.ExpeditionRewardScene.TransitionBackToLevel))]
    static class Exp_Claim
    {
        static void Prefix(ref bool claimReward, bool claimedMoveToInventory, Expedition claimedExpedition, IExpeditionRewardInstance claimedReward)
        {
            if (!claimReward || !Sys.Active || claimedExpedition == null || claimedReward == null) return;
            try
            {
                var ev = new TPS.Game.GameEvent.ExpeditionEvent.RewardClaimed();
                ev.Expedition = claimedExpedition;
                ev.Reward = claimedReward;
                ev.MoveToInventory = claimedMoveToInventory;
                var args = Expeditions.ClaimArgs(ev);
                if (args == null) return;
                bool nest;
                if (!Sys.Run(out nest, ActionKind.GameSpecific, args)) { claimReward = false; return; }   // client: requested
                try
                {
                    var em = ExpeditionManager.Instance;
                    if (em != null) { em.OnRewardClaimed(ref ev); claimReward = false; }
                }
                finally { Sys.Unnest(nest); }
            }
            catch (Exception ex) { CoopPlugin.Error("expedition claim intercept", ex); }
        }
    }
}
