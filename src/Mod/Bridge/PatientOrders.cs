using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Probes;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Bridge
{
    // Patient orders (docs/BRIDGE.md "Patient orders and letters", FEATURES G10). [IL] only: built from the decompile, never run.
    //
    // * Send for treatment (inspector button): action PatientOrder order=treat (host native + broadcast, client request). The sim's
    //   own SendToTreatmentRoom calls are not touched (only InspectorDataPatient.SendForTreatment is gated).
    // * Decision letters (diagnosis stalled: send home / wait / treat anyway; treatment room missing: send home / wait) are the host's:
    //   - a client never shows the letters its own sim raises (Notifications.Send suppressed for those types),
    //   - the host's letter reaches every client as decision "letter" (patient NetId), its removal as "letter.rm",
    //   - an answer on a client is a request (order=diag / order=treatdec, choice); the host answers its own letter with it, every copy
    //     then does the same choice to its own patient. A client's letter that times out does nothing (the host's own time-out decides).
    //   - the host's own answer (click or time-out) is broadcast the same way; its inner SendHome is not a second action (Nested).
    // * Queue moves (patient menu and inspector +/-, drag in the room queue list, drag a patient to another room of the same type):
    //   optimistic like policies: the local move stays, the order goes to the host, every copy repeats it (idempotent: the absolute
    //   position is sent). Queues are local sim, so this aligns intent; a patient that is not in that queue on a copy is left alone.
    // Send home (PatientSendHome) and vaccinate stay where they are (src/Mod/Bridge/Sim/SimPatients.cs).

    internal static class OrderDomains
    {
        public const string Letter = "letter", LetterGone = "letter.rm";
    }

    public sealed partial class GameBridge
    {
        /// <summary>>0 while the bridge itself sends a mirrored letter on a client (not suppressed).</summary>
        internal static int LetterMirror;
        /// <summary>>0 inside Notifications.Update: a letter answered here has timed out (not a player's click).</summary>
        internal static int LetterTimeout;
        /// <summary>Client: optional objective offers this copy's own level script made (suppressed), by letter key. A fallback for the
        /// host's offer when its message definition has no name here.</summary>
        readonly Dictionary<string, NotificationMessage> _ownOffers = new Dictionary<string, NotificationMessage>(StringComparer.Ordinal);
        int _lettersLogged;

        /// <summary>Level/session change: forget the suppressed offers (they belong to the old level).</summary>
        void OrdersReset()
        {
            foreach (var m in _ownOffers.Values) { try { if (!m.HasBeenDestroyed()) m.Destroy(); } catch (Exception) { } }
            _ownOffers.Clear();
            LetterMirror = 0; LetterTimeout = 0;
            ObjectiveNameOverride = null;
        }

        // ---- letter keys --------------------------------------------------------------------------------------------------

        /// <summary>The letters the host owns: patient decision letters and optional objective offers.</summary>
        internal static bool IsSharedLetter(NotificationMessage m)
        {
            return m is NotificationDiagnosisDecision || m is NotificationTreatmentDecision || m is NotificationOptionalObjective;
        }

        /// <summary>The name of a shared letter on every copy: "d"/"t" + patient NetId, "o" + offer name | objective definition. Null = none.</summary>
        internal string LetterKey(NotificationMessage m)
        {
            if (m is NotificationDiagnosisDecision || m is NotificationTreatmentDecision)
            {
                var p = m.GetCharacter() as Patient;
                int id = p == null ? 0 : Nid(p);
                return id == 0 ? null : (m is NotificationDiagnosisDecision ? "d" : "t") + Inv.S(id);
            }
            var o = m as NotificationOptionalObjective;
            if (o != null) return OfferKey(Refl.Get(o, "_objectiveName") as string, Refl.Get(o, "_objectiveDefinition") as ObjectiveDefinition);
            return null;
        }

        internal static string OfferKey(string name, ObjectiveDefinition def)
        {
            string d = Defs.Name(def);
            return d.Length == 0 ? null : "o" + (name ?? "") + "|" + d;
        }

        /// <summary>The shared letter with this key in this copy's inbox, popups or open message; null when there is none.</summary>
        internal NotificationMessage FindLetter(string key)
        {
            var n = Game.Level == null ? null : Game.Level.Notifications;
            if (n == null || key == null) return null;
            var all = new List<NotificationMessage>(n.NotificationMessages);
            var pop = Refl.Get(n, "_popupMessages") as List<NotificationMessage>;
            if (pop != null) all.AddRange(pop);
            if (n.OpenMessage != null) all.Add(n.OpenMessage);
            foreach (NotificationMessage m in all)
                if (m != null && !m.HasBeenDestroyed() && IsSharedLetter(m) && LetterKey(m) == key) return m;
            return null;
        }

        // ---- host: the letters go out --------------------------------------------------------------------------------------

        // letter: key, kind (diag / treat / opt), patient NetId, flag "new illness" (treat), offer name, objective def, message def
        internal void EmitLetter(NotificationMessage m)
        {
            string key = LetterKey(m); if (key == null) return;
            var p = m.GetCharacter() as Patient;
            var o = m as NotificationOptionalObjective;
            string kind = m is NotificationDiagnosisDecision ? "diag" : m is NotificationTreatmentDecision ? "treat" : "opt";
            bool fresh = false;
            try { fresh = m is NotificationTreatmentDecision && ReferenceEquals(m.Definition, Game.Level.Notifications.MessageDefinitions._treatmentNewIllnessMessage); } catch (Exception) { }
            var w = new W().S(key).S(kind).I(p == null ? 0 : Nid(p)).B(fresh);
            w.S(o == null ? "" : (Refl.Get(o, "_objectiveName") as string ?? "")).S(o == null ? "" : Defs.Name(Refl.Get(o, "_objectiveDefinition"))).S(Defs.Name(m.Definition));
            Decide(OrderDomains.Letter, kind, w.ToArray());
        }

        internal void EmitLetterGone(string key)
        {
            if (key != null) Decide(OrderDomains.LetterGone, key.Substring(0, 1), new W().S(key).ToArray());
        }

        // ---- client: the host's letters ----------------------------------------------------------------------------------

        /// <summary>Client (under the apply flag): a patient-order / letter decision. False for a domain this file does not know.</summary>
        internal bool ApplyOrderDecision(string domain, string subject, byte[] payload)
        {
            switch (domain)
            {
                case OrderDomains.Letter: ApplyLetterDecision(payload); return true;
                case OrderDomains.LetterGone: RemoveLetter(new R(payload).S(), "the host's letter is gone"); return true;
                default: return ApplyQualificationDecision(domain, payload);   // src/Mod/Bridge/Objectives.cs
            }
        }

        void ApplyLetterDecision(byte[] payload)
        {
            var r = new R(payload);
            string key = r.S(), kind = r.S(); int pid = r.I(); bool fresh = r.B();
            string offer = r.S(), objDef = r.S(), msgDef = r.S();
            if (FindLetter(key) != null) return;
            var level = Game.Level; var defs = level.Notifications.MessageDefinitions;
            NotificationMessage m = null;
            if (kind == "opt")
            {
                var od = Defs.Find<ObjectiveDefinition>(objDef);
                var md = Defs.Find<NotificationMessages.Definition>(msgDef);
                NotificationMessage own;
                _ownOffers.TryGetValue(key, out own);
                _ownOffers.Remove(key);
                if (od != null && md != null) m = new NotificationOptionalObjective(md, offer, level.LevelScriptManager, od, level);
                else if (own != null && !own.HasBeenDestroyed()) m = own;   // this copy's own offer for the same objective (its definition has no name here)
                if (own != null && !ReferenceEquals(own, m) && !own.HasBeenDestroyed()) own.Destroy();
                if (m == null) { Log.Write("BRIDGE letter: the host's objective offer " + key + " cannot be shown here (definition " + msgDef + " / " + objDef + " unknown); the host's players can still answer it"); return; }
            }
            else
            {
                Patient p = Find<Patient>(pid);
                if (p == null || Sim.Departures.IsParked(pid)) { Log.Write("BRIDGE letter: " + key + " for a patient that is not here (net=" + pid + ")"); return; }
                if (kind == "diag") m = new NotificationDiagnosisDecision(defs._diagnosisMessage, p);
                else m = new NotificationTreatmentDecision(fresh ? defs._treatmentNewIllnessMessage : defs._treatmentMessage, p);
            }
            LetterMirror++;
            try { level.Notifications.Send(m); }
            finally { LetterMirror--; }
            if (_lettersLogged++ < 10) Log.Write("BRIDGE letter: the host's " + kind + " letter " + key + " shown here");
        }

        void RemoveLetter(string key, string why)
        {
            NotificationMessage m = FindLetter(key);
            if (m == null) return;
            Game.Level.Notifications.Remove(m);
            if (_lettersLogged++ < 10) Log.Write("BRIDGE letter: " + key + " removed (" + why + ")");
        }

        // ---- actions -------------------------------------------------------------------------------------------------------

        /// <summary>Host: apply a player's order (a client's request); client: replay the host's. order = treat, diag, treatdec, queue, requeue.</summary>
        bool ApplyPatientOrder(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            Patient p = Find<Patient>(a.Get("patient"));
            if (p == null) { refuse = "unknown patient " + a.Get("patient"); return false; }
            bool host = Role == CoopRole.Host;
            string order = a.Get("order");
            switch (order)
            {
                case "treat":
                    if (host && (p.IsLeavingHospital() || p.CurrentMode == Patient.Mode.Dead)) { refuse = "the patient is leaving"; return false; }
                    p.SendToTreatmentRoom(p.Illness.GetTreatmentRoom(p, Game.Level.ResearchManager), true);
                    return true;
                case "diag":
                case "treatdec":
                {
                    int choice = Inv.I(a.Get("choice"));
                    string key = (order == "diag" ? "d" : "t") + a.Get("patient");
                    NotificationMessage letter = FindLetter(key);
                    if (letter == null && host) { refuse = "that letter was already answered"; return false; }
                    // S39-I1: "send home" on a patient the game will not send home here (dying / storming out pending): the host's letter
                    // is answered (its removal goes out as letter.rm) but the order is refused, not broadcast - a client whose patient is
                    // not dying yet would send it home on that copy only
                    string noHome = host && choice == 0 ? SendHomeRefusal(p) : null;
                    if (letter != null)
                    {
                        Game.Level.Notifications.Remove(letter);   // what the inbox does before it calls the answer
                        if (letter.Delegate != null)
                        {
                            if (noHome != null) { Nested++; try { letter.Delegate(choice); } finally { Nested--; } refuse = noHome; return false; }
                            letter.Delegate(choice); return true;
                        }
                    }
                    if (noHome != null) { refuse = noHome; return false; }
                    LetterChoice(p, order == "diag", choice);   // client: the mirror was already removed (letter.rm) - same effect directly
                    return true;
                }
                case "queue": return ApplyQueueOrder(p, a);
                case "requeue": return ApplyRequeue(p, a);
                default: refuse = "unknown patient order " + order; return false;
            }
        }

        /// <summary>The letters' own answers (NotificationDiagnosisDecision.OnDiagnosisDecision, NotificationTreatmentDecision.OnTreatmentDecision).</summary>
        static void LetterChoice(Patient p, bool diagnosis, int choice)
        {
            if (choice == 0) { p.SendHome(); return; }
            if (diagnosis)
            {
                if (choice == 1) p.WaitForDiagnosisRoomToBeBuilt(GameAlgorithms.Config.PatientWaitForNewRoomTime);
                else if (choice == 2) p.SendToTreatmentRoom(p.Illness.GetTreatmentRoom(p, Game.Level.ResearchManager), false);
                return;
            }
            if (choice == 1) p.WaitForTreatmentRoomToBeBuilt(p.Illness.GetTreatmentRoom(p, Game.Level.ResearchManager), GameAlgorithms.Config.PatientWaitForNewRoomTime);
        }

        bool ApplyQueueOrder(Patient p, PlayerAction a)
        {
            int idx = Inv.I(a.Get("index"), -1);
            if (a.Args.ContainsKey("recep"))
            {
                RoomItem item = Find<RoomItem>(a.Get("recep"));
                var rc = item == null ? null : item.GetComponent<RoomItemReceptionComponent>();
                int pos = rc == null ? -1 : rc.GetQueuePosition(p);
                if (pos < 0 || idx < 0 || idx >= rc.QueueLength) { QueueSkip(a, "not in that reception queue here"); return true; }
                if (pos != idx) rc.ChangeQueuePosition(p, idx);
                return true;
            }
            Room room = Find<Room>(a.Get("qroom"));
            int at = room == null ? -1 : room.PositionInQueue(p);
            if (at < 0 || idx < 0 || idx >= room.QueueLength) { QueueSkip(a, "not in that room's queue here"); return true; }
            if (at != idx) room.AddToQueue(p, idx);
            return true;
        }

        bool ApplyRequeue(Patient p, PlayerAction a)
        {
            Room to = Find<Room>(a.Get("qroom"));
            Room from = p.QueuingAtRoom;
            if (to == null) { QueueSkip(a, "unknown room"); return true; }
            if (ReferenceEquals(from, to)) return true;
            if (from == null || from.Definition == null || to.Definition == null || from.Definition._type != to.Definition._type) { QueueSkip(a, "not queuing for a room of that type here"); return true; }
            if (!to.IsOpen) { QueueSkip(a, "that room is closed here"); return true; }   // S47-3: AddToQueue would drop it, leaving it in no queue
            from.RemoveFromQueue(p);
            to.AddToQueue(p);
            return true;
        }

        /// <summary>Test bot: a patient order the way the UI makes it (treat = the inspector button, queue = move to the front of its room
        /// queue; requeue = move to another room of the same type's queue). Host: native + broadcast; client: request (queue: optimistic). False = nothing sent (solo, no NetId, nothing to move).</summary>
        public static bool RequestPatientOrder(Patient p, string order)
        {
            try
            {
                if (!Active || p == null) return false;
                int id = Instance.Nid(p); if (id == 0) return false;
                if (order == "treat")
                {
                    if (!Gate(ActionKind.PatientOrder, Intercepts.Args("order", "treat", "patient", Intercepts.S(id))))
                        p.SendToTreatmentRoom(p.Illness.GetTreatmentRoom(p, Game.Level.ResearchManager), true);
                    return true;
                }
                if (order == "queue")
                {
                    // a reception queue first (where patients wait most in a young hospital), then a room's queue
                    var ci = p.GetComponent<CharacterCheckInComponent>();
                    var rc = ci == null ? null : ci.Reception;
                    if (rc != null && rc.GetQueuePosition(p) > 0)
                    {
                        QueueSpot b0 = QueueSpot.Of(p);
                        rc.ChangeQueuePosition(p, 0);
                        QueueSpot.RaiseIfMoved(b0);
                        return true;
                    }
                    Room room = p.QueuingAtRoom;
                    if (room == null || room.PositionInQueue(p) <= 0) return false;
                    QueueSpot before = QueueSpot.Of(p);
                    room.AddToQueue(p, 0);
                    QueueSpot.RaiseIfMoved(before);
                    return true;
                }
                if (order == "requeue")
                {
                    // to another room of the same type, as dragging the patient onto that room's queue does (UI: native move, then
                    // RaiseIfMoved sends "requeue"; optimistic on a client)
                    Room from = p.QueuingAtRoom;
                    if (from == null || from.Definition == null) return false;
                    QueueSpot before = QueueSpot.Of(p);
                    if (before.Recep != null) return false;
                    // S47-3: an open room only. Room.AddToQueue does nothing at a closed room (_isOpen), and the patient had already left
                    // its queue: it stood in no queue on this copy, and with no queue spot RaiseIfMoved sent nothing (no local action line,
                    // the other copies kept it in the first queue).
                    Room to = null;
                    foreach (Room r in Game.WorldState.AllRooms)
                        if (!ReferenceEquals(r, from) && r.IsOpen && r.Definition != null && r.Definition._type == from.Definition._type && Instance.Nid(r) != 0) { to = r; break; }
                    if (to == null) { Log.Write("BRIDGE patient order requeue for net=" + Instance.Nid(p) + ": no other open " + from.Definition._type + " room"); return false; }
                    from.RemoveFromQueue(p);
                    to.AddToQueue(p);
                    if (!ReferenceEquals(p.QueuingAtRoom, to))
                    {
                        Log.Write("BRIDGE patient order requeue for net=" + Instance.Nid(p) + ": room net=" + Instance.Nid(to) + " did not take the patient; back in its queue");
                        from.AddToQueue(p, Math.Max(0, before.Pos));
                        return false;
                    }
                    return QueueSpot.RaiseIfMoved(before);
                }
                return false;
            }
            catch (Exception ex) { Log.Error("RequestPatientOrder", ex); return false; }
        }

        int _queueSkips;
        void QueueSkip(PlayerAction a, string why)
        {
            if (_queueSkips++ < 10) Log.Write("BRIDGE patient order " + a.Get("order") + " net=" + a.Get("patient") + " left alone: " + why + " (queues follow each copy's own sim)");
        }
    }

    // ---- patches ----------------------------------------------------------------------------------------------------------

    /// <summary>Client: letters of the shared kinds that this copy's own sim (or a replay) raises are not shown; the host's arrive as
    /// "letter" decisions. Host: each one it sends goes to the clients.</summary>
    [HarmonyPatch] static class Bridge_LetterSend
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Notifications), "Send"); }
        static bool Prefix(NotificationMessage message)
        {
            try
            {
                var b = GameBridge.Instance;
                if (b == null || b.Role != CoopRole.Client || GameBridge.LetterMirror > 0 || !b.InLevel || !GameBridge.IsSharedLetter(message)) return true;
                b.SuppressOwnLetter(message);
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_LetterSend", ex); return true; }
        }
        static void Postfix(NotificationMessage message)
        {
            try { if (SimGate.HostReports && GameBridge.IsSharedLetter(message)) GameBridge.Instance.EmitLetter(message); }
            catch (Exception ex) { Log.Error("Bridge_LetterSend post", ex); }
        }
    }

    public sealed partial class GameBridge
    {
        int _suppressedLogged;
        internal void SuppressOwnLetter(NotificationMessage m)
        {
            string key = null;
            try { key = LetterKey(m); } catch (Exception) { }
            if (m is NotificationOptionalObjective && key != null)
            {
                NotificationMessage old;
                if (_ownOffers.TryGetValue(key, out old) && !old.HasBeenDestroyed()) old.Destroy();
                _ownOffers[key] = m;
            }
            else m.Destroy();   // unregisters the events its constructor registered
            if (_suppressedLogged++ < 10) Log.Write("BRIDGE letter: this copy's own " + m.GetType().Name + " " + (key ?? "(no key)") + " not shown; the host's letter is the one to answer");
        }
    }

    /// <summary>Host: a shared letter leaves the inbox (answered, timed out, patient gone, room built): the clients' copies go too.</summary>
    [HarmonyPatch] static class Bridge_LetterRemove
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Notifications), "Remove"); }
        static void Prefix(NotificationMessage message, out string __state)
        {
            __state = null;
            try { if (SimGate.HostReports && message != null && !message.HasBeenDestroyed() && GameBridge.IsSharedLetter(message)) __state = GameBridge.Instance.LetterKey(message); }
            catch (Exception ex) { Log.Error("Bridge_LetterRemove", ex); }
        }
        static void Postfix(string __state)
        {
            try { if (__state != null && SimGate.HostReports) GameBridge.Instance.EmitLetterGone(__state); }
            catch (Exception ex) { Log.Error("Bridge_LetterRemove post", ex); }
        }
    }

    /// <summary>Time-outs answer letters from inside Notifications.Update: on a client that answer is not a player's.</summary>
    [HarmonyPatch] static class Bridge_LetterTimeoutScope
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Notifications), "Update"); }
        static void Prefix(out bool __state) { GameBridge.LetterTimeout++; __state = true; }
        static void Finalizer(bool __state) { if (__state && GameBridge.LetterTimeout > 0) GameBridge.LetterTimeout--; }
    }

    /// <summary>The answer to a patient decision letter. Client: a request to the host (a time-out does nothing: the host's letter times
    /// out by itself). Host: native, broadcast; its inner SendHome is part of this order, not a PatientSendHome of its own.</summary>
    static class LetterAnswer
    {
        public static bool Prefix(Patient p, string order, int choice, out bool nested)
        {
            nested = false;
            if (!GameBridge.Active || p == null || !GameBridge.Instance.InLevel) return true;
            var b = GameBridge.Instance;
            int id = b.Nid(p);
            if (id == 0) return !GameBridge.IsClient;
            if (GameBridge.IsClient && GameBridge.LetterTimeout > 0)
            {
                Log.Write("BRIDGE letter " + order + " for net=" + id + " timed out here; the host's letter decides");
                return false;
            }
            string noHome = !GameBridge.IsClient && choice == 0 ? GameBridge.SendHomeRefusal(p) : null;
            if (noHome != null)
            {
                // S39-I1: the host's own "send home" answer on a patient the game will not send home: answered here, not broadcast
                Log.Write("BRIDGE host letter " + order + " for net=" + id + " not sent: " + noHome);
                return true;
            }
            if (GameBridge.Gate(ActionKind.PatientOrder, Intercepts.Args("order", order, "patient", Intercepts.S(id), "choice", Intercepts.S(choice)))) return false;
            GameBridge.Nested++; nested = true;
            return true;
        }
        public static void Postfix(bool nested) { if (nested && GameBridge.Nested > 0) GameBridge.Nested--; }
    }

    [HarmonyPatch] static class Bridge_DiagnosisLetterAnswer
    {
        static MethodBase TargetMethod() { return P.Find(typeof(NotificationDiagnosisDecision), "OnDiagnosisDecision"); }
        static bool Prefix(NotificationDiagnosisDecision __instance, int choice, out bool __state)
        {
            __state = false;
            try
            {
                var p = Refl.Get(__instance, "_patient") as Patient;
                return LetterAnswer.Prefix(p, "diag", choice, out __state);
            }
            catch (Exception ex) { Log.Error("Bridge_DiagnosisLetterAnswer", ex); return true; }
        }
        static void Finalizer(bool __state) { LetterAnswer.Postfix(__state); }
    }

    [HarmonyPatch] static class Bridge_TreatmentLetterAnswer
    {
        static MethodBase TargetMethod() { return P.Find(typeof(NotificationTreatmentDecision), "OnTreatmentDecision"); }
        static bool Prefix(NotificationTreatmentDecision __instance, int choice, out bool __state)
        {
            __state = false;
            try
            {
                var p = Refl.Get(__instance, "_patient") as Patient;
                return LetterAnswer.Prefix(p, "treatdec", choice, out __state);
            }
            catch (Exception ex) { Log.Error("Bridge_TreatmentLetterAnswer", ex); return true; }
        }
        static void Finalizer(bool __state) { LetterAnswer.Postfix(__state); }
    }

    /// <summary>The inspector's "send for treatment" button (the sim's own SendToTreatmentRoom calls are not player actions).</summary>
    [HarmonyPatch] static class Bridge_SendForTreatment
    {
        static MethodBase TargetMethod() { return P.Find(typeof(InspectorDataPatient), "SendForTreatment"); }
        static bool Prefix(InspectorDataPatient __instance)
        {
            try
            {
                if (!GameBridge.Active || !GameBridge.Instance.InLevel) return true;
                var p = Refl.Get(__instance, "_patient") as Patient;
                int id = GameBridge.Instance.Nid(p);
                if (id == 0) return !GameBridge.IsClient;
                return !GameBridge.Gate(ActionKind.PatientOrder, Intercepts.Args("order", "treat", "patient", Intercepts.S(id)));
            }
            catch (Exception ex) { Log.Error("Bridge_SendForTreatment", ex); return true; }
        }
    }

    // ---- queue moves (optimistic) -------------------------------------------------------------------------------------------

    /// <summary>Where a patient queues: a reception desk's queue, else a room's queue, and the position there.</summary>
    sealed class QueueSpot
    {
        public Patient P; public Room Room; public RoomItemReceptionComponent Recep; public int Pos = -1;

        public static QueueSpot Of(Patient p)
        {
            if (p == null) return null;
            var s = new QueueSpot { P = p };
            var ci = p.GetComponent<CharacterCheckInComponent>();
            var rc = ci == null ? null : ci.Reception;
            if (rc != null && rc.GetQueuePosition(p) >= 0) { s.Recep = rc; s.Pos = rc.GetQueuePosition(p); return s; }
            s.Room = p.QueuingAtRoom;
            s.Pos = s.Room == null ? -1 : s.Room.PositionInQueue(p);
            return s;
        }

        /// <summary>After the game's own handler ran: send what changed (absolute position, or the new room).</summary>
        /// <returns>True when an order was raised.</returns>
        public static bool RaiseIfMoved(QueueSpot before)
        {
            try
            {
                if (before == null || !GameBridge.Active) return false;
                var b = GameBridge.Instance;
                QueueSpot now = Of(before.P);
                int pid = b.Nid(before.P); if (pid == 0 || now == null || now.Pos < 0) return false;
                if (now.Recep != null)
                {
                    if (ReferenceEquals(now.Recep, before.Recep) && now.Pos == before.Pos) return false;
                    int item = b.Nid(now.Recep.GetOwner<RoomItem>()); if (item == 0) return false;
                    GameBridge.Gate(ActionKind.PatientOrder, Intercepts.Args("order", "queue", "patient", Intercepts.S(pid), "recep", Intercepts.S(item), "index", Intercepts.S(now.Pos)));
                    return true;
                }
                if (now.Room == null) return false;
                int room = b.Nid(now.Room); if (room == 0) return false;
                if (ReferenceEquals(now.Room, before.Room))
                {
                    if (now.Pos == before.Pos) return false;
                    GameBridge.Gate(ActionKind.PatientOrder, Intercepts.Args("order", "queue", "patient", Intercepts.S(pid), "qroom", Intercepts.S(room), "index", Intercepts.S(now.Pos)));
                }
                else GameBridge.Gate(ActionKind.PatientOrder, Intercepts.Args("order", "requeue", "patient", Intercepts.S(pid), "qroom", Intercepts.S(room)));
                return true;
            }
            catch (Exception ex) { Log.Error("QueueSpot.RaiseIfMoved", ex); return false; }
        }
    }

    [HarmonyPatch] static class Bridge_QueueSelectMenu
    {
        static MethodBase TargetMethod() { return P.Find(typeof(SelectMenuPatient), "ChangeQueuePositionButton"); }
        static void Prefix(SelectMenuPatient __instance, out QueueSpot __state)
        {
            __state = null;
            try { if (GameBridge.Active) __state = QueueSpot.Of(Refl.Get(__instance, "_patient") as Patient); } catch (Exception ex) { Log.Error("Bridge_QueueSelectMenu", ex); }
        }
        static void Postfix(QueueSpot __state) { QueueSpot.RaiseIfMoved(__state); }
    }

    [HarmonyPatch] static class Bridge_QueueInspector
    {
        static MethodBase TargetMethod() { return P.Find(typeof(InspectorSubItemPatientInfo), "ChangeQueuePositionButton"); }
        static void Prefix(InspectorSubItemPatientInfo __instance, out QueueSpot __state)
        {
            __state = null;
            try { if (GameBridge.Active) __state = QueueSpot.Of(Refl.Get(__instance, "_patient") as Patient); } catch (Exception ex) { Log.Error("Bridge_QueueInspector", ex); }
        }
        static void Postfix(QueueSpot __state) { QueueSpot.RaiseIfMoved(__state); }
    }

    [HarmonyPatch] static class Bridge_QueueDragInRoom
    {
        static MethodBase TargetMethod() { return P.Find(typeof(InspectorSubItemRoomQueue), "OnQueueItemDragEnd"); }
        static void Prefix(InspectorSubItemRoomQueue __instance, out QueueSpot __state)
        {
            __state = null;
            try
            {
                if (!GameBridge.Active) return;
                var row = Refl.Get(__instance, "_rowBeingDragged") as InspectorRoomQueueRow;
                if (row != null) __state = QueueSpot.Of(row.Character as Patient);
            }
            catch (Exception ex) { Log.Error("Bridge_QueueDragInRoom", ex); }
        }
        static void Postfix(QueueSpot __state) { QueueSpot.RaiseIfMoved(__state); }
    }

    /// <summary>Dragging a patient onto another room of the same type (CursorMovePatientToQueue, runs every frame while the cursor is up).</summary>
    [HarmonyPatch] static class Bridge_QueueMoveCursor
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CursorMovePatientToQueue), "CursorUpdate"); }
        static void Prefix(CursorMovePatientToQueue __instance, out QueueSpot __state)
        {
            __state = null;
            try { if (GameBridge.Active) __state = QueueSpot.Of(Refl.Get(__instance, "_patient") as Patient); } catch (Exception ex) { Log.Error("Bridge_QueueMoveCursor", ex); }
        }
        static void Postfix(QueueSpot __state)
        {
            if (__state == null || __state.P == null || ReferenceEquals(__state.P.QueuingAtRoom, __state.Room)) return;
            QueueSpot.RaiseIfMoved(__state);
        }
    }
}
