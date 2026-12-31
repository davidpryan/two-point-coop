using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Mod.Probes;
using TwoPointCoop.Core;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    // Staff breaks and staff positions (Sweep 31, S31-A1/A2). [IL] only: built from the decompile, never run in the game.
    //
    // A2, breaks: each copy sent its own staff on break (Energy.LessThan -> Staff.TakeBreak, Staff.cs:453; Idle -> TakeBreak, :706;
    // WorkLifeBalanceManager.SendLowestEnergyStaffMemberOnBreak picks who goes from this copy's energy order and break quota) and ended
    // it on its own clock (Staff.IsFitForWork after BreakTimeOver, :806, then the job scheduler's StartWork or Idle). The host's "mode"
    // entity prop was not used. Now the host decides both ends: "sbreak" (staff NetId, 1 = on / 0 = off).
    //   * Host: TakeBreakModeChange.Update that puts a staff member on break reports "on"; StartWork / Idle that take one off break
    //     report "off".
    //   * Client: a non-forced TakeBreakModeChange (energy low, the break quota's pick) of a host-numbered staff member ends without a
    //     break; forced ones (ForceOnBreak: player actions, staff dropped in a staff room, load fix-up) run as before. "on" applies
    //     ForceOnBreak, as ApplyStaffBreak "break" does. A client's staff member on break is not fit for work (no job, so the break
    //     does not end) until the host's "off" released it; "off" puts its break time up so this copy's scheduler ends it at once, and
    //     cancels a break request still pending here.
    //   * Join / resync and a lost decision: the save carries modes and break start times; entity frames carry the host's "mode". A
    //     staff member whose mode (on break or not) differs from the host's frames for FrameGraceSeconds is brought to the host's
    //     ("from the host's frames" in the log).
    // Chosen over only applying the frame "mode": the frames come twice a second, out of order with the decisions that fire, hire or
    // train the same staff member; the ordered decision keeps a break start/end next to those. The frame check is the safety net.
    //
    // A1, positions: ApplyEntities snapped every staff member more than 4 m from the host's position, so a client's doctor on a break,
    // at a drinks machine or toilet, mid-treatment or inside a room was pulled to the host's spot. KeepLocalStaff leaves those alone
    // (like KeepLocalWalk for patients); the host's "busy" prop marks a staff member satisfying a need or in an interaction there.

    internal static class SimBreaks
    {
        public const string Domain = "sbreak";
        /// <summary>Client: real seconds a frame-shown break state may differ before the frames' state is applied.</summary>
        public const float FrameGraceSeconds = 10f;
    }

    public sealed partial class GameBridge
    {
        /// <summary>Client: staff (NetId) the host took off break; their break here may end.</summary>
        readonly HashSet<int> _breakReleased = new HashSet<int>();
        /// <summary>Client: staff whose break state differs from the host's frames, since when (real time).</summary>
        readonly Dictionary<int, float> _breakDiffSince = new Dictionary<int, float>();
        /// <summary>Client: staff held on break after their time here was up (logged once per break).</summary>
        readonly HashSet<int> _breakHeldLogged = new HashSet<int>();
        int _breakLines;

        void BreakReset() { _breakReleased.Clear(); _breakDiffSince.Clear(); _breakHeldLogged.Clear(); _breakLines = 0; }

        bool BreakLog() { return ++_breakLines <= 40; }

        internal bool BreakReleased(int id) { return _breakReleased.Contains(id); }

        internal void NoteBreakHeld(int id)
        {
            if (_breakHeldLogged.Add(id) && BreakLog()) Log.Write("BRIDGE sim: staff net=" + id + " break time up here; held on break until the host's sbreak off");
        }

        // sbreak: staff NetId, 1 = on break / 0 = off break
        internal void EmitBreak(Staff s, bool on, string how)
        {
            int id = Nid(s); if (id == 0) return;
            SimGate.HostEmit(SimBreaks.Domain, on ? "on" : "off", new W().I(id).I(on ? 1 : 0).ToArray());
            if (Sim.Counters.Count(SimBreaks.Domain, 3) <= 10) Log.Write("BRIDGE sim: host staff net=" + id + " break " + (on ? "on" : "off") + " (" + how + "); sent");
        }

        void ApplyBreakDecision(byte[] payload)
        {
            var r = new R(payload);
            int id = r.I(); bool on = r.I() != 0;
            Staff s = Find<Staff>(id);
            if (s == null || IsLeaving(s)) { Sim.Counters.Skipped(SimBreaks.Domain); if (BreakLog()) Log.Write("BRIDGE sim: host break " + (on ? "on" : "off") + " for net=" + id + " skipped (" + (s == null ? "unknown" : "leaving") + ")"); return; }
            _breakDiffSince.Remove(id);
            string what = on ? BreakOn(s, id) : BreakOff(s, id);
            if (what == null) { Sim.Counters.Skipped(SimBreaks.Domain); return; }
            Sim.Counters.Applied(SimBreaks.Domain);
            if (Sim.Counters.Count(SimBreaks.Domain, 1) <= 20) Log.Write("BRIDGE sim: staff net=" + id + " break " + (on ? "on" : "off") + " on the host's decision (" + what + ")");
        }

        /// <summary>Send this copy's staff member on break as the host's did (ForceOnBreak, as ApplyStaffBreak). Null when already.</summary>
        string BreakOn(Staff s, int id)
        {
            _breakReleased.Remove(id); _breakHeldLogged.Remove(id);
            if (s.CurrentMode == Staff.Mode.Break || s.IsRequestingABreak()) return null;
            Staff.Mode was = s.CurrentMode;
            s.ForceOnBreak();
            return was != Staff.Mode.Work ? "not working here (" + was + "): no break" : s.IsRequestingABreak() || s.CurrentMode == Staff.Mode.Break ? "break requested" : "request refused here";
        }

        /// <summary>Let this copy's break end (break time up now) or drop a break request still pending here. Null when not on break.</summary>
        string BreakOff(Staff s, int id)
        {
            _breakHeldLogged.Remove(id);
            if (s.CurrentMode != Staff.Mode.Break)
            {
                if (!s.IsRequestingABreak()) return null;
                s.CancelModeChange();
                return "pending request cancelled";
            }
            _breakReleased.Add(id);
            try
            {
                float len = (float)Refl.Call(s, "GetBreakLength");
                Refl.Set(s, "_timeBreakStarted", GameTime.time - len - 1f);
            }
            catch (Exception ex) { Log.Error("break off: break time", ex); }
            return "released, break time up";
        }

        /// <summary>Client, from each entity frame (under the apply flag): the host's frames show a break state this copy has not had
        /// for FrameGraceSeconds (a decision lost across a join or resync): bring it to the host's. Also drops stale releases.</summary>
        internal void NoteHostStaffMode(Staff s, Dictionary<string, string> props)
        {
            string mode;
            if (!props.TryGetValue("mode", out mode) || IsLeaving(s)) return;
            int id = Ids.IdOf(s); if (id == 0) return;
            bool hostBreak = mode == "Break";
            bool localBreak = s.CurrentMode == Staff.Mode.Break, requesting = s.IsRequestingABreak();
            if (!localBreak && !requesting && _breakReleased.Remove(id)) _breakHeldLogged.Remove(id);
            // in step, or on the way there (a request pending here, a release this copy's scheduler has not acted on yet)
            if (hostBreak == localBreak || (hostBreak && requesting) || (!hostBreak && _breakReleased.Contains(id))) { _breakDiffSince.Remove(id); return; }
            float now = Time.realtimeSinceStartup, since;
            if (!_breakDiffSince.TryGetValue(id, out since)) { _breakDiffSince[id] = now; return; }
            if (now - since < SimBreaks.FrameGraceSeconds) return;
            _breakDiffSince[id] = now;   // once per grace period at most
            string what = hostBreak ? (s.CurrentMode == Staff.Mode.Work ? BreakOn(s, id) : null) : BreakOff(s, id);
            if (what != null && BreakLog()) Log.Write("BRIDGE sim: staff net=" + id + " break " + (hostBreak ? "on" : "off") + " from the host's frames after " + SimBreaks.FrameGraceSeconds.ToString("0") + " s (" + what + ")");
        }

        // ---- positions (S31-A1) ----------------------------------------------------------------------------------------------

        /// <summary>Host: "busy" = satisfying a need or in an interaction (a client does not snap it then). Always sent ("0"/"1").</summary>
        static void StaffBusyProp(Staff s, Dictionary<string, string> props)
        {
            var sn = s.SatisfyNeedsComponent;
            props["busy"] = (sn != null && sn.SatisfyingNeed) || s.Interaction != null ? "1" : "0";
        }

        /// <summary>Client: a staff member whose position is not snapped to the host's: on break (or asking for one) on either copy,
        /// satisfying a need or in an interaction on either copy, or inside a room that is not the corridor (using one here, or
        /// standing in one here or at the host's position). Snapped again once it is back in the corridor and free.</summary>
        internal bool KeepLocalStaff(Staff s, Vector3 hostPos, Dictionary<string, string> props)
        {
            try
            {
                string v;
                if (s.CurrentMode == Staff.Mode.Break || s.IsRequestingABreak() || (props.TryGetValue("mode", out v) && v == "Break")) return true;
                if (props.TryGetValue("busy", out v) && v == "1") return true;
                var sn = s.SatisfyNeedsComponent;
                if ((sn != null && sn.SatisfyingNeed) || s.Interaction != null) return true;
                Room using_ = s.RoomUsing;
                if (using_ != null && using_.Definition != null && !using_.Definition.IsHospitalOrBay) return true;
                var ws = Game.Level == null ? null : Game.Level.WorldState;
                if (ws == null) return false;
                return ws.GetRoomAtWorldCoord(s.Position, false, true) != null || ws.GetRoomAtWorldCoord(hostPos, false, true) != null;
            }
            catch (Exception) { return false; }   // no transform (being removed): the snap skips it too
        }
    }

    /// <summary>Staff.TakeBreakModeChange.Update puts a staff member on break once it can leave its job. Host: a staff member that
    /// goes on break is reported ("sbreak on"). Client: a non-forced request (energy low, the break quota's pick) of a host-numbered
    /// staff member ends here without a break; forced ones (ForceOnBreak, also the host's "on") run.</summary>
    [HarmonyPatch] static class Bridge_SimBreakStart
    {
        static MethodBase TargetMethod() { return P.Find(AccessTools.Inner(typeof(Staff), "TakeBreakModeChange"), "Update"); }

        static bool Prefix(Staff ____staff, bool ____forceOnBreak, ref bool __result, out bool __state)
        {
            __state = false;
            try
            {
                if (____staff == null) return true;
                if (SimGate.HostReports) { __state = ____staff.CurrentMode != Staff.Mode.Break; return true; }
                if (!SimGate.ClientBlocks || ____forceOnBreak) return true;
                int id = GameBridge.Instance.Ids.IdOf(____staff);
                if (id == 0) return true;
                SimGate.Blocked(SimBreaks.Domain, "break start, staff net=" + id);
                __result = true;   // the request is over (still working); the host's "sbreak on" sends this staff member on break
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimBreakStart", ex); return true; }
        }

        static void Postfix(Staff ____staff, bool ____forceOnBreak, bool __state)
        {
            try
            {
                if (!__state || ____staff == null || !SimGate.HostReports || ____staff.CurrentMode != Staff.Mode.Break) return;
                GameBridge.Instance.EmitBreak(____staff, true, ____forceOnBreak ? "forced" : "energy / quota");
            }
            catch (Exception ex) { Log.Error("Bridge_SimBreakStart post", ex); }
        }
    }

    /// <summary>Staff.StartWork (a job for a staff member, also one on break). Host: a break it ends is reported ("sbreak off").</summary>
    [HarmonyPatch] static class Bridge_SimBreakEndWork
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Staff), "StartWork"); }
        static void Prefix(Staff __instance, out bool __state)
        {
            __state = false;
            try { __state = __instance != null && SimGate.HostReports && __instance.CurrentMode == Staff.Mode.Break; }
            catch (Exception ex) { Log.Error("Bridge_SimBreakEndWork", ex); }
        }
        static void Postfix(Staff __instance, bool __state)
        {
            try { if (__state && __instance.CurrentMode != Staff.Mode.Break) GameBridge.Instance.EmitBreak(__instance, false, "job"); }
            catch (Exception ex) { Log.Error("Bridge_SimBreakEndWork post", ex); }
        }
    }

    /// <summary>Staff.Idle (back to work mode without a job). Host: a break it ends is reported ("sbreak off").</summary>
    [HarmonyPatch] static class Bridge_SimBreakEndIdle
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Staff), "Idle"); }
        static void Prefix(Staff __instance, out bool __state)
        {
            __state = false;
            try { __state = __instance != null && SimGate.HostReports && __instance.CurrentMode == Staff.Mode.Break; }
            catch (Exception ex) { Log.Error("Bridge_SimBreakEndIdle", ex); }
        }
        static void Postfix(Staff __instance, bool __state)
        {
            try { if (__state && __instance.CurrentMode != Staff.Mode.Break) GameBridge.Instance.EmitBreak(__instance, false, "idle"); }
            catch (Exception ex) { Log.Error("Bridge_SimBreakEndIdle post", ex); }
        }
    }

    /// <summary>Staff.IsFitForWork (job scheduler, WorkLifeBalanceManager.Update: a staff member on break whose time is up). Client: a
    /// host-numbered staff member on break stays unfit (on break) until the host's "sbreak off" released it.</summary>
    [HarmonyPatch] static class Bridge_SimBreakFit
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Staff), "IsFitForWork"); }
        static void Postfix(Staff __instance, ref bool __result)
        {
            if (!__result) return;
            try
            {
                if (!SimGate.ClientBlocks || __instance.CurrentMode != Staff.Mode.Break) return;
                var b = GameBridge.Instance;
                int id = b.Ids.IdOf(__instance);
                if (id == 0 || b.BreakReleased(id)) return;
                __result = false;
                b.NoteBreakHeld(id);
            }
            catch (Exception ex) { Log.Error("Bridge_SimBreakFit", ex); }
        }
    }
}
