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
    // Training room follow-ups (docs/BRIDGE.md TrainStaff). [IL] only: built from the decompile, never run.
    //
    // * Cancel course: the public, parameterless RoomLogicTrainingRoom.CancelTraining() (RoomLogicTrainingRoom.cs:703) is only called by
    //   the UI (InspectorSubDataRoomTraining.OnButtonPressed :55, SelectMenuTraining's cancel button :53-57); the sim uses the private
    //   CancelTraining(bool) overload. It is TrainStaff with cancel=1, room: client request, host native + broadcast, replay everywhere.
    //   The host adds "pts" (pupil NetId:training points, for the pupils of the course whose slot is not complete on the host), so a client
    //   pupil whose points ran ahead (held just under the total by Bridge_SimQualification, Objectives.cs) does not stay "almost done"
    //   waiting for a "squal" the host will never send. A pupil the host already completed keeps its pending squal (it completes anywhere).
    // * Pupil drop when a training room loses capacity: RemoveExtraPupils (:310-341, a trainee desk removed) and OnRoomOpened (:229-249,
    //   a saved session reopened in a smaller room) drop pupils with UnityEngine.Random (RandomItem), and RemoveExtraPupils prefers the
    //   pupils that are not at a desk yet, which is this copy's own sim state. Room edits and item sales are replayed from the host, but
    //   each copy's random state and pupil positions differ, so the copies could drop different pupils. Now the host's drop is decision
    //   "tdrop" (room NetId, staff NetId), emitted while the host's edit/sale is applied, so it reaches clients before that action's replay.
    //   A client never runs RemoveExtraPupils (also not inside a replay); it removes the host's pupil from the live course or from the saved
    //   session of a closed room, so the reopen finds the room's capacity already met and draws nothing. Only if a reopen still finds too
    //   many pupils (a decision lost or late) does the vanilla random draw run, with a log line.

    public sealed partial class GameBridge
    {
        internal const string TrainDropDomain = "tdrop";

        /// <summary>Host: "pupil:points,..." for the pupils of the course in this room whose qualification is not complete yet.</summary>
        internal string TrainingPoints(RoomLogicTrainingRoom logic)
        {
            var q = logic == null ? null : logic.Qualification;
            var pupils = logic == null ? null : logic.Pupils;
            if (q == null || pupils == null) return "";
            var parts = new List<string>();
            foreach (Staff s in pupils)
            {
                var slot = s == null ? null : QualSlot(s, q);
                int id = Nid(s);
                if (slot == null || id == 0 || slot.IsComplete()) continue;
                parts.Add(Inv.S(id) + ":" + Inv.S(slot.TrainingPoints));
            }
            return string.Join(",", parts.ToArray());
        }

        /// <summary>TrainStaff cancel=1. Host: refuses a room with no course (another player cancelled first), records the pupils' points,
        /// cancels. Client replay: cancels its copy, then brings the pupils' points to the host's.</summary>
        bool ApplyTrainingCancel(PlayerAction a, out string refuse)
        {
            refuse = null;
            Room room = Find<Room>(a.Get("room"));
            var logic = room == null ? null : room.GetComponent<RoomLogicTrainingRoom>();
            if (logic == null) { refuse = "unknown training room " + a.Get("room"); return false; }
            var q = logic.Qualification;
            if (Role != CoopRole.Client)
            {
                if (logic.IsAvailable && q == null) { refuse = "no course is running in that room"; return false; }
                a.Args["pts"] = TrainingPoints(logic);
                if (q != null) a.Args["course"] = Defs.Name(q);
            }
            logic.CancelTraining();
            if (Role == CoopRole.Client) SetPupilPoints(Defs.Find<QualificationDefinition>(a.Get("course")), a.Get("pts"));
            return true;
        }

        void SetPupilPoints(QualificationDefinition q, string pts)
        {
            if (q == null || string.IsNullOrEmpty(pts)) return;
            foreach (string part in pts.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int c = part.IndexOf(':'); if (c <= 0) continue;
                Staff s = Find<Staff>(part.Substring(0, c));
                var slot = s == null ? null : QualSlot(s, q);
                if (slot == null || slot.IsComplete()) continue;   // completed here: the host's squal already arrived
                float host = Inv.F(part.Substring(c + 1), -1f);
                if (host < 0f) continue;
                float held = q.TrainingPoints - Math.Max(0.01f, q.TrainingPoints * 0.001f);   // never complete it here: that is the host's squal
                float now = Math.Min(host, held);
                if (now != slot.TrainingPoints) Refl.SetProp(slot, "TrainingPoints", now);
            }
        }

        // tdrop: room NetId, staff NetId
        internal void EmitTrainingDrop(Room room, Staff s)
        {
            int rid = Nid(room), sid = Nid(s);
            if (rid == 0 || sid == 0) return;
            SimGate.HostEmit(TrainDropDomain, "d", new W().I(rid).I(sid).ToArray());
        }

        /// <summary>Client (under the apply flag): the host dropped this pupil from the course (or the saved session) of this room.</summary>
        internal bool ApplyTrainingDecision(string domain, byte[] payload)
        {
            if (domain != TrainDropDomain) return ApplyLevelMessageDecision(domain, payload);   // src/Mod/Bridge/LevelMessages.cs
            var r = new R(payload);
            int rid = r.I(), sid = r.I();
            Room room = Find<Room>(rid); Staff s = Find<Staff>(sid);
            var logic = room == null ? null : room.GetComponent<RoomLogicTrainingRoom>();
            if (logic == null || s == null) { Sim.Counters.Skipped(TrainDropDomain); return true; }
            var saved = Refl.Get(logic, "_savedSession");
            var savedPupils = saved == null ? null : Refl.Get(saved, "Pupils") as List<Staff>;
            var pupils = Refl.Get(logic, "_pupils") as List<Staff>;
            bool hit = false;
            List<Staff> held;
            bool aside = TrainingDrops.Held.TryGetValue(logic, out held) && held.Remove(s);
            if (savedPupils != null && savedPupils.Contains(s)) { savedPupils.Remove(s); hit = true; }
            if (pupils != null && pupils.Contains(s)) hit = true;
            if (hit || aside) Refl.Call(logic, "RemovePupil", s);   // what OnRoomOpened / RemoveExtraPupils do with their pick
            // The room reopened here before this drop arrived and set other pupils aside: the host kept one of those, so it takes this place.
            if (hit && pupils != null && pupils.Contains(s) == false && held != null && held.Count > 0 && logic.Qualification != null)
            {
                Staff back = held[0]; held.RemoveAt(0);
                if (back != null && !back.HasBeenDestroyed() && !back.HasBeenFired()) Refl.Call(logic, "AddPupil", back);
            }
            hit |= aside;
            if (hit) Sim.Counters.Applied(TrainDropDomain); else Sim.Counters.Skipped(TrainDropDomain);
            Log.Write("BRIDGE sim: pupil net=" + sid + " dropped from training room net=" + rid + " (host)" + (hit ? "" : ": not a pupil here"));
            return true;
        }
    }

    /// <summary>The training room's "cancel course" (inspector button, training select menu). Client: request; host: native + broadcast.</summary>
    [HarmonyPatch] static class Bridge_TrainingCancel
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomLogicTrainingRoom), "CancelTraining", Type.EmptyTypes); }
        static bool Prefix(RoomLogicTrainingRoom __instance)
        {
            try
            {
                if (!GameBridge.Active || !GameBridge.Instance.InLevel) return true;
                var b = GameBridge.Instance;
                var room = Refl.Get(__instance, "_room") as Room;
                int rid = b.Nid(room);
                if (rid == 0) return !GameBridge.IsClient;
                var args = Intercepts.Args("room", Intercepts.S(rid), "cancel", "1");
                if (GameBridge.IsHost)
                {
                    args["pts"] = b.TrainingPoints(__instance);
                    if (__instance.Qualification != null) args["course"] = Defs.Name(__instance.Qualification);
                }
                return !GameBridge.Gate(ActionKind.TrainStaff, args);
            }
            catch (Exception ex) { Log.Error("Bridge_TrainingCancel", ex); return true; }
        }
    }

    /// <summary>A trainee desk was removed: the pupils over capacity are dropped at random (RoomLogicTrainingRoom.cs:310-341). Host: report
    /// each dropped pupil. Client: never draws (also not inside a replay); the host's "tdrop" removes the same pupil.</summary>
    [HarmonyPatch] static class Bridge_TrainingRemoveExtraPupils
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomLogicTrainingRoom), "RemoveExtraPupils"); }
        static bool Prefix(RoomLogicTrainingRoom __instance, out List<Staff> __state)
        {
            __state = null;
            try
            {
                var b = GameBridge.Instance;
                if (b == null || !b.InLevel) return true;
                var room = Refl.Get(__instance, "_room") as Room;
                if (b.Role == CoopRole.Client && b.Ids.IdOf(room) != 0) { SimGate.Blocked(GameBridge.TrainDropDomain, "room net=" + b.Ids.IdOf(room)); return false; }
                if (SimGate.HostReports) __state = new List<Staff>(Refl.Get(__instance, "_pupils") as List<Staff> ?? new List<Staff>());
                return true;
            }
            catch (Exception ex) { Log.Error("Bridge_TrainingRemoveExtraPupils", ex); return true; }
        }
        static void Postfix(RoomLogicTrainingRoom __instance, List<Staff> __state) { TrainingDrops.Report(__instance, __state); }
    }

    /// <summary>A closed training room with a saved session reopens: pupils over the (new) capacity are dropped at random
    /// (RoomLogicTrainingRoom.cs:229-249). Host: report them. Client: the host's drops normally arrived first (they are emitted while the
    /// host applies the edit); when too many pupils are still left, the vanilla draw runs and is logged.</summary>
    [HarmonyPatch] static class Bridge_TrainingRoomOpened
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomLogicTrainingRoom), "OnRoomOpened"); }
        static void Prefix(RoomLogicTrainingRoom __instance, Room room, out List<Staff> __state)
        {
            __state = null;
            try
            {
                var b = GameBridge.Instance;
                var own = Refl.Get(__instance, "_room") as Room;
                if (b == null || !b.InLevel || b.Role == CoopRole.Solo || room != own || own == null || own.FloorPlan == null) return;
                var saved = Refl.Get(__instance, "_savedSession");
                var pupils = saved == null ? null : Refl.Get(saved, "Pupils") as List<Staff>;
                int cap = own.FloorPlan.MaxCapacity;
                if (pupils == null || pupils.Count <= cap || Refl.Get(saved, "Teacher") == null) return;
                if (SimGate.HostReports) { __state = new List<Staff>(pupils); return; }
                if (b.Role != CoopRole.Client || b.Ids.IdOf(own) == 0) return;
                // No host drop yet (its decision comes after this replay): set the extra pupils aside instead of drawing; the host's
                // "tdrop" then drops the right ones (TrainingDrops.Held).
                var held = TrainingDrops.Held.GetOrCreateValue(__instance);
                while (pupils.Count > cap) { Staff s = pupils[pupils.Count - 1]; pupils.RemoveAt(pupils.Count - 1); if (s != null) held.Add(s); }
                TrainingDrops.NoteHeld(__instance, own);
                Log.Write("BRIDGE training: room net=" + b.Ids.IdOf(own) + " reopens before the host's pupil drop arrived: " + held.Count + " pupil(s) set aside");
            }
            catch (Exception ex) { Log.Error("Bridge_TrainingRoomOpened", ex); }
        }
        static void Postfix(RoomLogicTrainingRoom __instance, List<Staff> __state) { TrainingDrops.Report(__instance, __state); }
    }

    static class TrainingDrops
    {
        /// <summary>Client: pupils a reopened room set aside (too many for its places) until the host's "tdrop" says which ones go.</summary>
        public static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RoomLogicTrainingRoom, List<Staff>> Held =
            new System.Runtime.CompilerServices.ConditionalWeakTable<RoomLogicTrainingRoom, List<Staff>>();

        /// <summary>Client: when each room with set-aside pupils started waiting. The host's tdrop normally comes within the same
        /// replay batch; after <see cref="HeldSeconds"/> without it (lost, or the host's room drew nobody) the set-aside pupils are
        /// removed from the course as the vanilla draw would have done, so they do not wait forever.</summary>
        static readonly Dictionary<RoomLogicTrainingRoom, float> HeldSince = new Dictionary<RoomLogicTrainingRoom, float>();
        static readonly Dictionary<RoomLogicTrainingRoom, int> HeldRoom = new Dictionary<RoomLogicTrainingRoom, int>();
        public const float HeldSeconds = 30f;
        static float _next;

        public static void NoteHeld(RoomLogicTrainingRoom logic, Room room)
        {
            if (logic == null || HeldSince.ContainsKey(logic)) return;
            HeldSince[logic] = UnityEngine.Time.realtimeSinceStartup;
            var b = GameBridge.Instance;
            HeldRoom[logic] = b == null ? 0 : b.Ids.IdOf(room);
        }

        /// <summary>Client, every frame (checked once a second).</summary>
        public static void Tick()
        {
            if (HeldSince.Count == 0) return;
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now < _next) return;
            _next = now + 1f;
            var done = new List<RoomLogicTrainingRoom>();
            foreach (var kv in HeldSince)
            {
                List<Staff> held;
                bool any = Held.TryGetValue(kv.Key, out held) && held.Count > 0;
                if (any && now - kv.Value < HeldSeconds) continue;
                done.Add(kv.Key);
                if (!any) continue;
                int n = 0;
                foreach (Staff s in held.ToArray())
                {
                    try { if (s != null && !s.HasBeenDestroyed()) { Refl.Call(kv.Key, "RemovePupil", s); n++; } }
                    catch (Exception ex) { Log.Error("TrainingDrops timeout", ex); }
                }
                held.Clear();
                int rid; HeldRoom.TryGetValue(kv.Key, out rid);
                Log.Write("BRIDGE training: room net=" + rid + ": no host pupil drop in " + HeldSeconds + " s; " + n + " pupil(s) set aside are removed from the course");
            }
            foreach (var l in done) { HeldSince.Remove(l); HeldRoom.Remove(l); Held.Remove(l); }
        }

        /// <summary>A level reset (session end, new epoch, bind): nothing set aside is kept.</summary>
        public static void Reset()
        {
            foreach (var l in HeldSince.Keys) Held.Remove(l);
            HeldSince.Clear(); HeldRoom.Clear();
        }

        /// <summary>Host: the pupils in <paramref name="before"/> that are no longer pupils of the room.</summary>
        public static void Report(RoomLogicTrainingRoom logic, List<Staff> before)
        {
            try
            {
                if (before == null || before.Count == 0 || !SimGate.HostReports) return;
                var room = Refl.Get(logic, "_room") as Room;
                var now = Refl.Get(logic, "_pupils") as List<Staff> ?? new List<Staff>();
                foreach (Staff s in before) if (s != null && !now.Contains(s)) GameBridge.Instance.EmitTrainingDrop(room, s);
            }
            catch (Exception ex) { Log.Error("TrainingDrops", ex); }
        }
    }

    /// <summary>The set-aside pupils' timeout check (a MainScript.Update postfix, next to Bridge_Pump).</summary>
    [HarmonyPatch] static class Bridge_TrainingHeldTick
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MainScript), "Update"); }
        static void Postfix() { int fb = FrameBudget.Enter(FrameBudget.S.Sim); try { TrainingDrops.Tick(); } catch (Exception ex) { Log.Error("Bridge_TrainingHeldTick", ex); } finally { FrameBudget.Exit(fb); } }
    }
}
