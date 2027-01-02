using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Core;
using TwoPointCoop.Mod.Probes;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    // Sweep 29 (docs/GAPS-REVIEW.md S29-P1, S29-P3): the treatment outcome is rolled early on the host, and patient departures that
    // each copy decided on its own clock are the host's. [IL] only: built from the decompile, never run in the game yet.
    //
    // Treatment (S29-P1, corrected in sweep 32 S32-2). In 1.30.0 the game rolls in two places: SetupStaffPatientInteraction.OnUpdate
    // (TH20.BTA, :53-57) rolls when the staff and patient interactions are found, sets Patient.PendingTreatmentOutcome and the two
    // interactions' "TreatmentOutcome" animation variables (the setup roll, early); DiagnosisTreatmentComponent.ProcessTreatment
    // (DTC.cs:121) rolls at the END only when PendingTreatmentOutcome is still Unknown (no setup ran). DoctorSeePatient (TH20.BTA) runs the
    // whole treatment: OnStart notes the start time, OnUpdate returns Running until the illness's treatment duration has passed, then
    // adds/initialises the DiagnosisTreatmentComponent and returns Success; OnEnd runs Process -> ProcessTreatment -> Treated. The host's
    // outcome therefore used to reach a client only after the host's own end, so the client rolled first (TreatmentBook "local first")
    // and ran its own outcome's side effects. Now:
    //   * host: a setup roll is reported (ptreat) like any real roll and drops a kept early roll of ours. When no setup roll came
    //     (PendingTreatmentOutcome still Unknown) while its DoctorSeePatient runs a treatment (a known doctor, the patient in its interaction), it rolls
    //     once with the same call and inputs ProcessTreatment uses (GameAlgorithms.CalculateTreatmentOutcome(patient, doctor, room),
    //     so the odds and the ToughLuckBalancer draws per treatment are unchanged), which emits ptreat right away (the roll's postfix),
    //     and keeps it in EarlyRolls. ProcessTreatment's own call then returns the kept outcome for the same patient, doctor and room
    //     (no second draw, no second ptreat); another doctor or room (an interrupted treatment done again elsewhere) rolls afresh.
    //   * client: when its DoctorSeePatient's duration is up and the host's outcome has not arrived, the end is held (the start time
    //     moved so the duration is not up yet) for at most HoldSeconds of game time; the host's ptreat then sets PendingTreatmentOutcome
    //     and the game applies the host's outcome. After the timeout the old path runs (local roll, corrected later). A host outcome
    //     counts for this only when it arrived after the patient's previous treatment session here ended (Treated ran, or a session
    //     with another start was seen: an interrupted treatment done again), so a re-treatment does not reuse the earlier one (S32-1).
    //     No hold either when the pending outcome came with the host's save (a join or resync: the book knows nothing of the patient,
    //     S32-3).
    //
    // Catch-up (sweep 35, S35-T1). PC run 282 (0.14.70 marathon): the client applied 11 ptreat decisions but its Patient.Treated never
    // ran once (all treatment counters 0); the host despawned every one of those patients while the client's copy was still queuing,
    // walking or in a treatment session that had started later (ward sessions are long, and in 0.14.70 a client's staff inside a room
    // were still snapped to the host's position, S31-A1, which restarts DoctorSeePatient). Treatment has one end in 1.30.0 for every kind
    // (ward, pharmacy, psych, clinics): DoctorSeePatient -> DiagnosisTreatmentComponent.Process (OnEnd, or the patient's
    // ProcessDiagnosisTreatment task when the tree does not discharge at once) -> ProcessTreatment -> Patient.Treated. Now the host's
    // entity frames carry "tdn" (the outcome, at once) for a treated patient; a client whose session is running when it sees that
    // makes the session due now (it ends with the host's outcome, counted "caught up"), and a patient the host despawns after its
    // treatment ended that was never treated here is counted "ended by the host first" (one log line per room kind, first 5 with
    // the patient's state).
    //
    // Departures (S29-P3). Patient.LeaveHospital (Patient.cs:749) is also called by per-copy causes: no diagnosis room left (:613), a
    // challenge patient running out of time (ChallengeEarthquakePatients/ChallengeSpecialPatient), an alien (AlienComponent). On a
    // client these are blocked for host-numbered patients and the host's "pleave" decision (patient, reason) makes them leave. Left
    // alone on every copy: leaves after Treated (TreatmentOutcome set), from a running mode change (send home, rage quit, death: those
    // have their own decisions/actions), a patient already leaving or re-leaving with its saved reason (Patient.FixupMissingBehaviour),
    // and our own replays.

    public sealed partial class GameBridge
    {
        sealed class EarlyRoll { public Staff Doctor; public Room Room; public Treatment.Outcome Outcome; }

        /// <summary>Host: the treatment outcome rolled early, per patient, until ProcessTreatment takes it.</summary>
        readonly Dictionary<Patient, EarlyRoll> _earlyRolls = new Dictionary<Patient, EarlyRoll>();
        /// <summary>Client: game time (GameTime.time) at which a treatment end started waiting for the host's outcome, per patient NetId.</summary>
        readonly Dictionary<int, float> _treatHolds = new Dictionary<int, float>();
        sealed class TreatSession { public float Start, Seen; }
        /// <summary>Client: the treatment session seen last per patient NetId (DoctorSeePatient's start, last update), and when the
        /// patient's previous session here ended (game time). A host outcome that arrived before that end is an earlier session's.</summary>
        readonly Dictionary<int, TreatSession> _treatSessions = new Dictionary<int, TreatSession>();
        readonly Dictionary<int, float> _treatEnded = new Dictionary<int, float>();
        /// <summary>Client: patients the host's frames show as treated now ("tdn"), with the host's outcome (S35-T1).</summary>
        readonly Dictionary<int, int> _hostDone = new Dictionary<int, int>();
        readonly HashSet<string> _treatKindsSeen = new HashSet<string>(), _endedKindsSeen = new HashSet<string>(), _caughtKindsSeen = new HashSet<string>();
        int _sessionsSeen, _hostDoneFirst, _caughtUp, _endedByHost, _treatedHere;
        internal static bool EarlyRolling;
        internal const float TreatHoldSeconds = 20f;
        int _rollEarly, _rollEarlyUsed, _rollSetup, _rollAtEnd, _holds, _holdsGot, _holdsTimedOut;

        internal string TreatFlowReport()
        {
            return Role == Core.Coop.Role.Host
                ? "treatment rolls: early " + (_rollSetup + _rollEarly) + " (game setup " + _rollSetup + ", ours " + _rollEarly + ", used " + _rollEarlyUsed + "), at the end " + _rollAtEnd
                : "treatment holds: " + _holds + " (host outcome came " + _holdsGot + ", timed out " + _holdsTimedOut + "); treatment sessions seen here " + _sessionsSeen + ", host's ended first " + _hostDoneFirst + " (caught up " + _caughtUp + ", gone before treated here " + _endedByHost + "); treated digest rows from the host's outcome " + _txFromHost.Count;
        }

        void TreatFlowReset()
        {
            _earlyRolls.Clear(); _treatHolds.Clear(); _treatSessions.Clear(); _treatEnded.Clear(); _hostDone.Clear(); EarlyRolling = false;
            _hostTx.Clear(); _sdTx.Clear(); _txSeen.Clear(); _txFromHost.Clear();
        }

        /// <summary>Host, inside DoctorSeePatient.OnUpdate: roll this treatment's outcome now (once) and report it.</summary>
        internal void HostEarlyRoll(Patient p, Staff doctor, Room room, float start)
        {
            if (p == null || room == null || p.ReasonUsingRoom != ReasonUseRoom.Treatment) return;
            if (p.TreatmentOutcome != Treatment.Outcome.Unknown || p.PendingTreatmentOutcome != Treatment.Outcome.Unknown) return;
            if (doctor == null)
            {
                // no doctor set on the task: the game picks one of the room's staff at the end; with one only, that is the one
                EarlyRoll e0;
                if (_earlyRolls.TryGetValue(p, out e0) && ReferenceEquals(e0.Room, room)) return;
                List<Staff> working = room.StaffWorkingInRoom;
                if (working == null || working.Count != 1) return;
                doctor = working[0];
            }
            // ProcessTreatment's roll reads the interaction's item: wait until the patient is in it (or 2 s, for a treatment without one)
            if (p.Interaction == null && GameTime.time - start < 2f) return;
            if (Ids.IdOf(p) == 0) return;
            EarlyRoll e;
            if (_earlyRolls.TryGetValue(p, out e) && ReferenceEquals(e.Doctor, doctor) && ReferenceEquals(e.Room, room)) return;
            if (_earlyRolls.Count > 256) PruneEarlyRolls();
            Treatment.Outcome o;
            EarlyRolling = true;
            try { o = GameAlgorithms.CalculateTreatmentOutcome(p, doctor, room); }   // the postfix emits ptreat
            finally { EarlyRolling = false; }
            _earlyRolls[p] = new EarlyRoll { Doctor = doctor, Room = room, Outcome = o };
            _rollEarly++;
            if (_rollEarly <= 5) Log.Write("BRIDGE sim: treatment of net=" + Ids.IdOf(p) + " rolled early on the host: " + TreatOutcome.Name((int)o));
        }

        /// <summary>Host, in the game's roll: the early outcome for this patient, doctor and room (taken once) when it is
        /// ProcessTreatment's roll. A roll without the DiagnosisTreatmentComponent (added just before ProcessTreatment) is the game's
        /// setup roll (SetupStaffPatientInteraction): a fresh draw, reported, and any kept early roll of ours is dropped (S32-2).</summary>
        internal bool TakeEarlyRoll(Patient p, Staff doctor, Room room, out Treatment.Outcome o)
        {
            o = Treatment.Outcome.Unknown;
            if (p != null && p.GetComponent<DiagnosisTreatmentComponent>() == null) { _earlyRolls.Remove(p); _rollSetup++; return false; }
            EarlyRoll e;
            if (p == null || !_earlyRolls.TryGetValue(p, out e)) { _rollAtEnd++; return false; }
            _earlyRolls.Remove(p);
            if (!ReferenceEquals(e.Doctor, doctor) || !ReferenceEquals(e.Room, room))
            {
                _rollAtEnd++;
                Log.Write("BRIDGE sim: treatment of net=" + Ids.IdOf(p) + " ended with another doctor or room than the early roll: rolled again");
                return false;
            }
            o = e.Outcome; _rollEarlyUsed++;
            return true;
        }

        void PruneEarlyRolls()
        {
            var gone = new List<Patient>();
            foreach (var kv in _earlyRolls)
                if (kv.Key == null || kv.Key.HasBeenDestroyed() || kv.Key.TreatmentOutcome != Treatment.Outcome.Unknown) gone.Add(kv.Key);
            foreach (Patient p in gone) _earlyRolls.Remove(p);
        }

        /// <summary>Client, inside DoctorSeePatient.OnUpdate: true while the treatment end must wait for the host's outcome.
        /// When it must, the start is moved so the duration is just not up (the game's own check is "start + duration < now").</summary>
        internal bool HoldTreatmentEnd(Patient p, Room room, ref float start)
        {
            if (p == null || room == null || p.ReasonUsingRoom != ReasonUseRoom.Treatment || p.TreatmentOutcome != Treatment.Outcome.Unknown) return false;
            int id = Ids.IdOf(p);
            if (id == 0) return false;
            NoteTreatSession(id, start, p, room);
            float since;
            bool holding = _treatHolds.TryGetValue(id, out since);
            bool fromSave = p.PendingTreatmentOutcome != Treatment.Outcome.Unknown && Sim.Treatments.RolledOutcome(id) < 0 && Sim.Treatments.HostOutcome(id) < 0;
            if (_hostDone.ContainsKey(id) && p.Illness != null && FreshHostOutcome(id) >= 0)
            {
                // the host's treatment already ended (its patient walks out): end this session now with the host's outcome (S35-T1)
                float dur = p.Illness.GetTreatmentDuration(room, p.Level.ResearchManager), at = GameTime.time;
                if (holding) { _treatHolds.Remove(id); _holdsGot++; }
                if (start + dur >= at)
                {
                    // S36-R1: this session's setup may have rolled here (a session that restarted after the host's ptreat came); the
                    // end applies PendingTreatmentOutcome, so it must be the host's
                    int ho = FreshHostOutcome(id);
                    if ((int)p.PendingTreatmentOutcome != ho) { p.PendingTreatmentOutcome = (Treatment.Outcome)ho; SetTreatmentAnimation(p, ho); }
                    start = at - dur - 0.05f;
                    _treatSessions[id].Start = start;   // our own move, not a new session
                    Sim.Treatments.MarkCaughtUp(id); _caughtUp++;
                    string kind = TreatKind(p, room);
                    if (_caughtUp <= 5 || _caughtKindsSeen.Add(kind))
                    {
                        _caughtKindsSeen.Add(kind);
                        Log.Write("BRIDGE sim: treatment of net=" + id + " (" + kind + ") ended on the host first; this copy's session ends now with the host's " + TreatOutcome.Name(FreshHostOutcome(id)));
                    }
                }
                return false;
            }
            if (FreshHostOutcome(id) >= 0 || fromSave)
            {
                if (holding)
                {
                    _treatHolds.Remove(id); _holdsGot++;
                    if (_holdsGot <= 5) Log.Write("BRIDGE sim: treatment of net=" + id + " held " + (GameTime.time - since).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s (game) for the host's outcome; it came");
                }
                return false;
            }
            if (p.Illness == null) return false;
            float now = GameTime.time;
            if (start + p.Illness.GetTreatmentDuration(room, p.Level.ResearchManager) >= now)
            {
                if (holding && now - since > TreatHoldSeconds) _treatHolds.Remove(id);   // left from an interrupted treatment
                return false;   // not due yet
            }
            if (!holding)
            {
                _treatHolds[id] = since = now; _holds++;
                if (_holds <= 5) Log.Write("BRIDGE sim: treatment of net=" + id + " is due here before the host's outcome; holding up to " + TreatHoldSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " s (game)");
            }
            if (now - since < TreatHoldSeconds)
            {
                start = now - p.Illness.GetTreatmentDuration(room, p.Level.ResearchManager) + 0.05f;
                _treatSessions[id].Start = start;   // our own move, not a new session
                return true;
            }
            _treatHolds.Remove(id); _holdsTimedOut++;
            Log.Write("BRIDGE sim: treatment of net=" + id + " waited " + TreatHoldSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " s (game) for the host's outcome; rolled here (corrected when it comes)");
            return false;
        }

        /// <summary>Client: a DoctorSeePatient start other than the one seen last is a new session; the previous one ended when it was
        /// last seen.</summary>
        void NoteTreatSession(int id, float start, Patient p, Room room)
        {
            float now = GameTime.time;
            TreatSession s;
            if (!_treatSessions.TryGetValue(id, out s)) { _treatSessions[id] = new TreatSession { Start = start, Seen = now }; NewTreatSession(id, p, room); return; }
            if (Math.Abs(s.Start - start) > 0.001f) { TreatSessionEnded(id, s.Seen); s.Start = start; NewTreatSession(id, p, room); }
            s.Seen = now;
        }

        /// <summary>Client diagnostics (S35-T1): the first 5 treatment sessions, and the first of each room kind.</summary>
        void NewTreatSession(int id, Patient p, Room room)
        {
            _sessionsSeen++;
            string kind = TreatKind(p, room);
            if (!_treatKindsSeen.Add(kind) && _sessionsSeen > 5) return;
            int h = FreshHostOutcome(id);
            Log.Write("BRIDGE sim: treatment session of net=" + id + " running here (" + kind + "; host outcome " + (h < 0 ? "not yet" : TreatOutcome.Name(h)) + (_hostDone.ContainsKey(id) ? ", host's treatment already ended" : "") + ")");
        }

        /// <summary>The treatment's kind for the logs: the room's definition (Ward, Pharmacy, Psychiatry...), else the illness.</summary>
        static string TreatKind(Patient p, Room room)
        {
            try
            {
                Room r = room ?? p.RoomUsing ?? p.GoingToRoom ?? p.QueuingAtRoom;
                if (r != null && r.Definition != null && !r.Definition.IsHospitalOrBay) return Defs.Name(r.Definition);
                return p.Illness != null ? "illness " + Defs.Name(p.Illness) : "no room";
            }
            catch (Exception) { return "unknown"; }
        }

        /// <summary>A client patient's state for the logs.</summary>
        string TreatState(Patient p, int id)
        {
            try
            {
                Room r = p.RoomUsing ?? p.GoingToRoom ?? p.QueuingAtRoom;
                TreatSession s;
                string sess = _treatSessions.TryGetValue(id, out s) ? "session seen " + (GameTime.time - s.Seen).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s (game) ago" : "no treatment session seen";
                return p.CurrentMode + ", " + p.ReasonUsingRoom + (r == null ? ", no room" : ", " + (ReferenceEquals(r, p.RoomUsing) ? "in " : ReferenceEquals(r, p.GoingToRoom) ? "going to " : "queuing at ") + Defs.Name(r.Definition)) + ", " + sess;
            }
            catch (Exception) { return "unknown"; }
        }

        /// <summary>Client (inside ApplyEntities): the host's frame shows this patient treated ("tdn", S35-T1).</summary>
        internal void NoteHostTreatedNow(Patient p, Dictionary<string, string> props)
        {
            string v; int o;
            if (!props.TryGetValue("tdn", out v) || !int.TryParse(v, out o)) return;
            int id = Ids.IdOf(p);
            if (id == 0 || _hostDone.ContainsKey(id)) return;
            _hostDone[id] = o;
            Sim.Treatments.HostDone(id, o);   // S36-R1: final, also for a session here that restarted after the host's ptreat came
            if (p.TreatmentOutcome != Treatment.Outcome.Unknown) return;   // treated here already
            _hostDoneFirst++;
            if (_hostDoneFirst <= 5)
                Log.Write("BRIDGE sim: host's treatment of net=" + id + " (" + TreatKind(p, null) + ") ended (" + TreatOutcome.Name(o) + ") before this copy's; here: " + TreatState(p, id) + "; host outcome here " + (FreshHostOutcome(id) < 0 ? "not yet" : "known"));
        }

        /// <summary>Client, before the host's despawn destroys a patient: one whose treatment ended on the host but never here counts as
        /// "ended by the host first" (S35-T1).</summary>
        internal void TreatDespawnCheck(int id)
        {
            if (!_hostDone.ContainsKey(id)) return;
            Patient p = Find<Patient>(id);
            if (p == null || p.TreatmentOutcome != Treatment.Outcome.Unknown) return;
            Sim.Treatments.EndedByHost(id); _endedByHost++;
            string kind = TreatKind(p, null);
            if (_endedByHost <= 5 || _endedKindsSeen.Add(kind))
            {
                _endedKindsSeen.Add(kind);
                Log.Write("BRIDGE sim: patient net=" + id + " (" + kind + ") despawned by the host before its treatment ended here; here: " + TreatState(p, id));
            }
        }

        /// <summary>Client diagnostics (S35-T1): Patient.Treated ran here (first 5).</summary>
        internal void NoteTreatedHere(int id, int outcome)
        {
            _treatedHere++;
            if (_treatedHere > 5) return;
            int h = Sim.Treatments.HostOutcome(id);
            Log.Write("BRIDGE sim: net=" + id + " treated here: " + TreatOutcome.Name(outcome) + " (host's " + (h < 0 ? "not yet" : TreatOutcome.Name(h)) + (_hostDone.ContainsKey(id) ? ", host's treatment had ended" : "") + ")");
        }

        /// <summary>Client: a treatment session of this patient ended here (Patient.Treated ran, or it was interrupted).</summary>
        internal void TreatSessionEnded(int id, float at)
        {
            float was;
            if (!_treatEnded.TryGetValue(id, out was) || at > was) _treatEnded[id] = at;
        }

        /// <summary>Client: the host's outcome for this patient's current treatment session, or -1 (none, or an earlier session's).</summary>
        internal int FreshHostOutcome(int id)
        {
            float ended;
            return Sim.Treatments.HostOutcomeSince(id, _treatEnded.TryGetValue(id, out ended) ? ended : -1);
        }

        internal void TreatFlowForget(int id) { _treatHolds.Remove(id); _treatSessions.Remove(id); _treatEnded.Remove(id); _hostTx.Remove(id); _hostDone.Remove(id); }

        // ---- departures (S29-P3) ------------------------------------------------------------------------------------------

        /// <summary>A leave that belongs to something else: a treatment outcome, a running mode change (send home, rage quit, death), a
        /// patient already leaving, or a re-leave with its saved reason (FixupMissingBehaviour sets the mode back to Normal first).</summary>
        internal static bool LeaveIsOwnedElsewhere(Patient p, Character.ReasonForLeavingHospital reason)
        {
            if (p.TreatmentOutcome != Treatment.Outcome.Unknown) return true;
            if (p.IsLeavingHospital()) return true;
            if (p.IsThinkingAboutGoingHome() || p.IsThinkingAboutRageQuitting() || p.IsThinkingAboutDying()) return true;
            if (reason != Character.ReasonForLeavingHospital.None && p.ReasonForLeaving == reason) return true;
            return false;
        }

        // pleave: patient NetId, reason (Character.ReasonForLeavingHospital as int)
        internal void EmitLeave(Patient p, Character.ReasonForLeavingHospital reason)
        {
            int id = Nid(p); if (id == 0) return;
            SimGate.HostEmit(SimLeave.Domain, "p", new W().I(id).I((int)reason).ToArray());
        }

        void ApplyLeaveDecision(byte[] payload)
        {
            var r = new R(payload);
            int id = r.I(), reason = r.I();
            Patient p = Find<Patient>(id);
            var why = (Character.ReasonForLeavingHospital)reason;
            if (p == null || Sim.Departures.IsParked(id) || Dying(p) || LeaveIsOwnedElsewhere(p, why))
            {
                Sim.Counters.Skipped(SimLeave.Domain);
                if (Sim.Counters.Count(SimLeave.Domain, 2) <= 5) Log.Write("BRIDGE sim: host leave of net=" + id + " (" + why + ") skipped here (" + (p == null ? "unknown" : Sim.Departures.IsParked(id) ? "parked" : p.CurrentMode + ", outcome " + p.TreatmentOutcome) + ")");
                return;
            }
            p.LeaveHospital(why);
            Sim.Counters.Applied(SimLeave.Domain);
            if (Sim.Counters.Count(SimLeave.Domain, 1) <= 5) Log.Write("BRIDGE sim: patient net=" + id + " leaves on the host's decision (" + why + ")");
        }

        // ---- digest: treated patients (S29-P5) ----------------------------------------------------------------------------

        /// <summary>Client: patients the host's entity frames show as treated ("tx"), with the host's outcome.</summary>
        readonly Dictionary<int, int> _hostTx = new Dictionary<int, int>();
        readonly LineHasher _sdTxHash = new LineHasher();
        readonly List<string> _sdTx = new List<string>();
        /// <summary>Client: patients whose treated digest row used the host's outcome, not treated here (S51-1), for the report.</summary>
        readonly HashSet<int> _txFromHost = new HashSet<int>();

        /// <summary>Host: when each patient was first seen treated (real time). A treatment counts in slow.treated (and is shown to
        /// clients as "tx") only TxSettleSeconds later, so a client a few seconds behind never reads as different.</summary>
        readonly Dictionary<int, float> _txSeen = new Dictionary<int, float>();
        internal const float TxSettleSeconds = 15f;

        internal bool HostTreatedSettled(Patient p)
        {
            if (p == null || p.TreatmentOutcome == Treatment.Outcome.Unknown) return false;
            int id = Ids.IdOf(p);
            if (id == 0) return false;
            float now = Time.realtimeSinceStartup, at;
            if (!_txSeen.TryGetValue(id, out at))
            {
                if (_txSeen.Count > 1024) PruneTxSeen();
                _txSeen[id] = now;
                return false;
            }
            return now - at >= TxSettleSeconds;
        }

        void PruneTxSeen()
        {
            var cm = Game.Level == null ? null : Game.Level.CharacterManager;
            var live = new HashSet<int>();
            if (cm != null) foreach (Patient p in cm.Patients) { int id = Ids.IdOf(p); if (id != 0) live.Add(id); }
            var gone = new List<int>();
            foreach (int id in _txSeen.Keys) if (!live.Contains(id)) gone.Add(id);
            foreach (int id in gone) _txSeen.Remove(id);
        }

        internal void NoteHostTreated(Patient p, Dictionary<string, string> props)
        {
            string v; int o;
            int id = Ids.IdOf(p);
            if (id == 0 || !props.TryGetValue("tx", out v) || !int.TryParse(v, out o)) return;
            _hostTx[id] = o;
        }

        /// <summary>slow.treated: "NetId:outcome" of the stream patients treated here. The host lists those treated at least
        /// TxSettleSeconds ago; a client lists only those the host's frames show as such ("tx"), so it never runs ahead of the host and a
        /// copy a little behind catches up to a value the host had (SlowKeys). A client that has not treated a patient the host treated
        /// long ago, or applied another outcome, differs.</summary>
        void TreatedDigest(IDictionary<string, string> d, CharacterManager cm)
        {
            _sdTx.Clear();
            var dying = Refl.TryGet<List<Character>>(cm, "_destroyedCharacters");
            bool client = Role == Core.Coop.Role.Client;
            foreach (Patient p in cm.Patients)
            {
                if (p == null || (dying != null && dying.Contains(p))) continue;
                if (!client && p.TreatmentOutcome == Treatment.Outcome.Unknown) continue;
                int id = Ids.IdOf(p);
                if (id == 0 || Sim.FrameMade.Contains(id)) continue;
                int o;
                if (client)
                {
                    // S51-1: a patient the host counts whose treatment did not end here (the host's ended first and this copy had no
                    // session, or its session has not ended yet) lists the host's outcome (TreatmentBook.DigestOutcome)
                    int shown;
                    o = TreatmentBook.DigestOutcome((int)p.TreatmentOutcome, _hostTx.TryGetValue(id, out shown) ? shown : -1);
                    if (o < 0) continue;
                    if (p.TreatmentOutcome == Treatment.Outcome.Unknown) _txFromHost.Add(id);
                }
                else
                {
                    if (!HostTreatedSettled(p)) continue;
                    o = (int)p.TreatmentOutcome;
                }
                _sdTx.Add(Inv.S(id) + ":" + o);
            }
            _sdTx.Sort(StringComparer.Ordinal);
            d[Core.Coop.SlowKeys.Prefix + "treated"] = _sdTxHash.Hash(_sdTx);
        }

        internal string TreatedDigestRows() { return _sdTx.Count + ": " + string.Join(" ", _sdTx.ToArray()); }
    }

    internal static class SimLeave { public const string Domain = "pleave"; }

    /// <summary>DoctorSeePatient (TH20.BTA, a Behavior Designer task this build does not reference: reached by reflection) runs a
    /// diagnosis or treatment session. Host: roll a treatment's outcome early. Client: hold a treatment's end until the host's outcome.</summary>
    [HarmonyPatch] static class Bridge_SimDoctorSeePatient
    {
        internal static readonly Type TaskType = typeof(App).Assembly.GetType("TH20.BTA.DoctorSeePatient");
        static readonly BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static readonly FieldInfo PatientField = TaskType == null ? null : TaskType.GetField("_patient", F);
        static readonly FieldInfo DoctorField = TaskType == null ? null : TaskType.GetField("_doctor", F);
        static readonly FieldInfo RoomField = TaskType == null ? null : TaskType.GetField("_room", F);
        static readonly Dictionary<Type, PropertyInfo> GetProps = new Dictionary<Type, PropertyInfo>();

        static bool Prepare() { return TaskType != null && PatientField != null && DoctorField != null && RoomField != null; }
        static MethodBase TargetMethod() { return P.Find(TaskType, "OnUpdate"); }

        /// <summary>SharedObjectRef&lt;R, T&gt;.Get of a shared variable, or null when it holds nothing.</summary>
        internal static object RefGet(object shared)
        {
            if (shared == null) return null;
            Type t = shared.GetType();
            PropertyInfo pi;
            if (!GetProps.TryGetValue(t, out pi))
            {
                for (Type b = t; b != null && pi == null; b = b.BaseType)
                    if (b.IsGenericType && b.GetGenericTypeDefinition().Name == "SharedObjectRef`2") pi = b.GetProperty("Get", F | BindingFlags.DeclaredOnly);
                GetProps[t] = pi;
            }
            if (pi == null) return null;
            try { return pi.GetValue(shared, null); }
            catch (TargetInvocationException) { return null; }   // no Value (SharedObjectRef.Get reads Value.Get)
        }

        static void Prefix(object __instance, ref float ____seePatientStart)
        {
            try
            {
                bool host = SimGate.HostReports, client = !host && SimGate.ClientBlocks;
                if (!host && !client) return;
                var p = RefGet(PatientField.GetValue(__instance)) as Patient;
                if (p == null || p.ReasonUsingRoom != ReasonUseRoom.Treatment) return;
                var room = RefGet(RoomField.GetValue(__instance)) as Room;
                if (room == null) return;
                var b = GameBridge.Instance;
                if (host) { b.HostEarlyRoll(p, RefGet(DoctorField.GetValue(__instance)) as Staff, room, ____seePatientStart); return; }
                b.HoldTreatmentEnd(p, room, ref ____seePatientStart);
            }
            catch (Exception ex) { Log.Error("Bridge_SimDoctorSeePatient", ex); }
        }
    }

    /// <summary>Patient.LeaveHospital (S29-P3). Client: a per-copy leave of a host-numbered patient is blocked (the host's "pleave"
    /// decision makes it leave). Host: such a leave is reported.</summary>
    [HarmonyPatch] static class Bridge_SimLeaveHospital
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Patient), "LeaveHospital"); }

        static bool Prefix(Patient __instance, Character.ReasonForLeavingHospital reason, out bool __state)
        {
            __state = false;
            try
            {
                if (__instance == null) return true;
                if (SimGate.HostReports) { __state = !GameBridge.LeaveIsOwnedElsewhere(__instance, reason); return true; }
                if (!SimGate.ClientBlocks || GameBridge.Instance.Ids.IdOf(__instance) == 0 || GameBridge.LeaveIsOwnedElsewhere(__instance, reason)) return true;
                SimGate.Blocked(SimLeave.Domain, "patient net=" + GameBridge.Instance.Ids.IdOf(__instance) + " " + reason);
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimLeaveHospital", ex); return true; }
        }

        static void Postfix(Patient __instance, Character.ReasonForLeavingHospital reason, bool __state)
        {
            try
            {
                if (!__state || !SimGate.HostReports || !__instance.IsLeavingHospital()) return;
                GameBridge.Instance.EmitLeave(__instance, reason);
                if (GameBridge.Instance.Sim.Counters.Count(SimLeave.Domain, 3) <= 5)
                    Log.Write("BRIDGE sim: host patient net=" + GameBridge.Instance.Ids.IdOf(__instance) + " leaves (" + reason + "); sent");
            }
            catch (Exception ex) { Log.Error("Bridge_SimLeaveHospital post", ex); }
        }
    }
}
