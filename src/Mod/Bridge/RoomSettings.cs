using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using TH20;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Probes;

namespace TwoPointCoop.Mod.Bridge
{
    // Room settings that had no chokepoint (docs/FEATURES.md G3, G4): inspector open/close (OpenCloseRoom), janitor high-priority jobs,
    // extra staff slots, diagnosis/treatment use type, time-tunnel era use, patient queue order. One kind, RoomSetting:
    //   room = room NetId, setting = high | extra | diag | treat | era.pre | era.med | era.pres | queue, value = ABSOLUTE value
    //   (0/1, the extra-staff count, or the queue index); queue also carries patient = NetId.
    // Client: the prefix raises the request and skips the local change; host: native + done=1 broadcast; replay writes the same value.

    public sealed partial class GameBridge
    {

        internal static int MaxExtraJobs(RoomExtraStaffJobsComponent c) { try { return (int)Refl.Get(c, "_maxExtraJobs"); } catch (Exception) { return 0; } }

        bool ApplyRoomSetting(PlayerAction a, out string refuse)
        {
            refuse = null;
            Room room = Find<Room>(a.Get("room"));
            if (room == null || room.HasBeenDestroyed()) { refuse = "unknown room " + a.Get("room"); return false; }
            if (room.Definition != null && (room.Definition.IsHospitalOrBay || room.Definition.IsHospitalUnbuilt)) { refuse = "not a room"; return false; }
            string setting = a.Get("setting");
            int v = Inv.I(a.Get("value"), -1);
            switch (setting)
            {
                case "high":
                    if (v < 0 || v > 1) { refuse = "bad value"; return false; }
                    if (room.HighPriorityJobs != (v == 1)) room.SetHighPriorityJobs(v == 1);
                    return true;
                case "extra":
                {
                    var c = room.GetComponent<RoomExtraStaffJobsComponent>();
                    if (c == null) { refuse = "room has no extra staff slots"; return false; }
                    if (v < 0 || v > MaxExtraJobs(c)) { refuse = "extra staff out of range"; return false; }
                    for (int i = 0; i < 64 && c.NumExtraStaff < v; i++) c.AddJob();
                    for (int i = 0; i < 64 && c.NumExtraStaff > v; i++) c.RemoveJob();
                    return true;
                }
                case "diag":
                case "treat":
                {
                    var c = room.GetComponent<RoomUseTypeComponent>();
                    if (c == null) { refuse = "room has no use type"; return false; }
                    if (v < 0 || v > 1) { refuse = "bad value"; return false; }
                    if (setting == "diag") { if (c.Diagnosis != (v == 1)) c.Diagnosis = v == 1; }
                    else if (c.Treatment != (v == 1)) c.Treatment = v == 1;
                    return true;
                }
                case "era.pre":
                case "era.med":
                case "era.pres":
                {
                    var c = room.GetComponent<RoomUseEraComponent>();
                    if (c == null) { refuse = "room has no era use"; return false; }
                    if (v < 0 || v > 1) { refuse = "bad value"; return false; }
                    bool on = v == 1;
                    if (setting == "era.pre") { if (c.EraPrehistory != on) c.EraPrehistory = on; }
                    else if (setting == "era.med") { if (c.EraMedieval != on) c.EraMedieval = on; }
                    else if (c.EraPresent != on) c.EraPresent = on;
                    return true;
                }
                case "queue":
                {
                    Character ch = Find<Character>(a.Get("patient"));
                    if (ch == null) { refuse = "unknown patient " + a.Get("patient"); return false; }
                    if (!room.IsOpen || ch.QueuingAtRoom != room) { if (Role == Core.Coop.Role.Host) { refuse = "patient is not queuing there"; return false; } return true; }
                    if (v < 0 || v >= room.QueueLength) { refuse = "bad queue index"; return false; }
                    room.AddToQueue(ch, v);
                    return true;
                }
                default: refuse = "unknown room setting " + setting; return false;
            }
        }

        /// <summary>world.roomsettings: hash of every built room's synced settings, keyed by NetId. Follows the action stream only.</summary>
        /// <summary>Sweep 36 (S36-S2): who-can-use membership as 0/1 per member, groups split by '|'. RoomWhoCanUse is request-first (client
        /// toggles are blocked, Bridge_WhoCanUseToggle) and nothing else writes it (ToggleMember's only callers are the two room menus), so it
        /// follows the stream like the other settings here; a refused or lost toggle used to drift with no key.</summary>
        static string WhoCanUseLine(WhoCanUseRoom w)
        {
            if (w == null || w.Definition == null) return "";
            var groups = new List<bool[]>();
            for (int g = 0; g < w.Definition.Length; g++)
            {
                var def = w.Definition[g]; int n = def == null || def.Members == null ? 0 : def.Members.Length;
                var flags = new bool[n];
                for (int m = 0; m < n; m++) flags[m] = w.IsMember(g, m);
                groups.Add(flags);
            }
            return DigestLines.Groups(groups);
        }

        void RoomSettingsDigest(IDictionary<string, string> d)
        {
            var ws = Game.WorldState; if (ws == null) return;
            var lines = new List<string>();
            // SyncedRooms: AllRooms plus a room this copy has in blueprint edit (out of AllRooms on the editor's copy, in it on a copy that
            // loaded the save during the edit: the host counted 0 rooms and the joiner 1, three mismatches and a resync on the PC)
            foreach (Room r in SyncedRooms(ws, Game.Level))
            {
                if (r.Definition == null || r.Definition.IsHospitalOrBay || r.Definition.IsHospitalUnbuilt) continue;
                int id = Ids.IdOf(r); if (id == 0) continue;
                var sb = new StringBuilder().Append(Inv.S(id)).Append(':').Append(r.HighPriorityJobs ? 1 : 0);
                var x = r.GetComponent<RoomExtraStaffJobsComponent>(); sb.Append(',').Append(Inv.S(x == null ? -1 : x.NumExtraStaff));   // Inv: some cultures write -1 with U+2212 (sweep 22, S22-L1)
                var u = r.GetComponent<RoomUseTypeComponent>(); sb.Append(',').Append(Inv.S(u == null ? -1 : (u.Diagnosis ? 1 : 0) + (u.Treatment ? 2 : 0)));
                var e = r.GetComponent<RoomUseEraComponent>(); sb.Append(',').Append(Inv.S(e == null ? -1 : (e.EraPrehistory ? 1 : 0) + (e.EraMedieval ? 2 : 0) + (e.EraPresent ? 4 : 0)));
                sb.Append(',').Append(WhoCanUseLine(r.WhoCanUse));   // S36-S2: RoomWhoCanUse is request-first too
                lines.Add(sb.ToString());
            }
            lines.Sort(StringComparer.Ordinal);
            uint h = 2166136261;
            foreach (string s in lines) { foreach (char c in s) h = (h ^ c) * 16777619; h = (h ^ '\n') * 16777619; }
            d["world.roomsettings"] = h.ToString("x8") + "/" + lines.Count;
        }
    }

    static class RoomSettingGate
    {
        /// <summary>Raise a RoomSetting for a room. True = skip the game's own change (client; or the host's lock refused).</summary>
        public static bool Raise(Room room, string setting, int value, params string[] extra)
        {
            try
            {
                if (room == null || !GameBridge.Active || !GameBridge.Instance.InLevel) return false;
                int id = GameBridge.Instance.Nid(room); if (id == 0) return GameBridge.IsClient;
                var args = Intercepts.Args("room", Intercepts.S(id), "setting", setting, "value", Intercepts.S(value));
                for (int i = 0; i + 1 < extra.Length; i += 2) args[extra[i]] = extra[i + 1];
                return GameBridge.Gate(ActionKind.RoomSetting, args);
            }
            catch (Exception ex) { Log.Error("RoomSettingGate " + setting, ex); return false; }
        }
    }

    static class RoomStepGate
    {
        /// <summary>A +1/-1 room setting (extra staff). True = skip the game's own change. Quick clicks on a client build on the target
        /// already sent (GameBridge.Steps); out of range = nothing to ask (the game refuses too), but never a local change while a target travels.</summary>
        public static bool Step(Room room, string setting, int current, int delta, int min, int max)
        {
            try
            {
                if (room == null || !GameBridge.Active || !GameBridge.Instance.InLevel) return false;
                int id = GameBridge.Instance.Nid(room); if (id == 0) return GameBridge.IsClient;
                string key = setting + "." + Intercepts.S(id);
                int from = GameBridge.StepBase(key, current), target = from + delta;
                if (target < min || target > max) return from != current;
                bool blocked = RoomSettingGate.Raise(room, setting, target);
                if (blocked) GameBridge.StepSent(key, target);
                return blocked;
            }
            catch (Exception ex) { Log.Error("RoomStepGate " + setting, ex); return false; }
        }
    }

    // ---- G3: inspector open / close (the room menu's button is Bridge_OpenCloseRoom) -------------------------------------------

    static class InspectorOpenClose
    {
        static readonly FieldInfo RoomField = AccessTools.Field(typeof(InspectorDataRoom), "_room");
        public static bool Run(object inst, bool open)
        {
            try
            {
                if (!GameBridge.Active) return true;
                var room = RoomField == null ? null : RoomField.GetValue(inst) as Room; if (room == null) return true;
                if (room.IsOpen == open) return true;
                if (open && !GameBridge.IsClient && !room.CanBeOpened()) return true;   // the game refuses: nothing to share
                int id = GameBridge.Instance.Nid(room); if (id == 0) return !GameBridge.IsClient;
                return !GameBridge.Gate(ActionKind.OpenCloseRoom, Intercepts.Args("room", Intercepts.S(id), "open", open ? "1" : "0", "nm", Intercepts.RoomLabel(room)));
            }
            catch (Exception ex) { Log.Error("InspectorOpenClose", ex); return true; }
        }
    }

    [HarmonyPatch] static class Bridge_InspectorCloseRoom
    {
        static MethodBase TargetMethod() { return P.Find(typeof(InspectorDataRoom), "CloseRoom"); }
        static bool Prefix(object __instance) { return InspectorOpenClose.Run(__instance, false); }
    }

    [HarmonyPatch] static class Bridge_InspectorOpenRoom
    {
        static MethodBase TargetMethod() { return P.Find(typeof(InspectorDataRoom), "OpenRoom"); }
        static bool Prefix(object __instance) { return InspectorOpenClose.Run(__instance, true); }
    }

    // ---- G4 ----------------------------------------------------------------------------------------------------------------------

    /// <summary>Room.SetHighPriorityJobs: only the inspector's job-priority button calls it.</summary>
    [HarmonyPatch] static class Bridge_RoomHighPriority
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Room), "SetHighPriorityJobs"); }
        static bool Prefix(Room __instance, bool highPriority)
        {
            if (__instance.HighPriorityJobs == highPriority) return true;
            return !RoomSettingGate.Raise(__instance, "high", highPriority ? 1 : 0);
        }
    }

    [HarmonyPatch] static class Bridge_ExtraStaffAdd
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomExtraStaffJobsComponent), "AddJob"); }
        static bool Prefix(RoomExtraStaffJobsComponent __instance)
        {
            // a prefix must not throw into the game (the reflection read was outside any try)
            return !RoomStepGate.Step(__instance.GetOwner<Room>(), "extra", __instance.NumExtraStaff, 1, 0, GameBridge.MaxExtraJobs(__instance));
        }
    }

    [HarmonyPatch] static class Bridge_ExtraStaffRemove
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomExtraStaffJobsComponent), "RemoveJob"); }
        static bool Prefix(RoomExtraStaffJobsComponent __instance)
        {
            return !RoomStepGate.Step(__instance.GetOwner<Room>(), "extra", __instance.NumExtraStaff, -1, 0, int.MaxValue);
        }
    }

    [HarmonyPatch] static class Bridge_UseTypeDiagnosis
    {
        static MethodBase TargetMethod() { return AccessTools.PropertySetter(typeof(RoomUseTypeComponent), "Diagnosis"); }
        static bool Prefix(RoomUseTypeComponent __instance, bool value) { return __instance.Diagnosis == value || !RoomSettingGate.Raise(__instance.GetOwner<Room>(), "diag", value ? 1 : 0); }
    }

    [HarmonyPatch] static class Bridge_UseTypeTreatment
    {
        static MethodBase TargetMethod() { return AccessTools.PropertySetter(typeof(RoomUseTypeComponent), "Treatment"); }
        static bool Prefix(RoomUseTypeComponent __instance, bool value) { return __instance.Treatment == value || !RoomSettingGate.Raise(__instance.GetOwner<Room>(), "treat", value ? 1 : 0); }
    }

    [HarmonyPatch] static class Bridge_UseEraPrehistory
    {
        static MethodBase TargetMethod() { return AccessTools.PropertySetter(typeof(RoomUseEraComponent), "EraPrehistory"); }
        static bool Prefix(RoomUseEraComponent __instance, bool value) { return __instance.EraPrehistory == value || !RoomSettingGate.Raise(__instance.GetOwner<Room>(), "era.pre", value ? 1 : 0); }
    }

    [HarmonyPatch] static class Bridge_UseEraMedieval
    {
        static MethodBase TargetMethod() { return AccessTools.PropertySetter(typeof(RoomUseEraComponent), "EraMedieval"); }
        static bool Prefix(RoomUseEraComponent __instance, bool value) { return __instance.EraMedieval == value || !RoomSettingGate.Raise(__instance.GetOwner<Room>(), "era.med", value ? 1 : 0); }
    }

    [HarmonyPatch] static class Bridge_UseEraPresent
    {
        static MethodBase TargetMethod() { return AccessTools.PropertySetter(typeof(RoomUseEraComponent), "EraPresent"); }
        static bool Prefix(RoomUseEraComponent __instance, bool value) { return __instance.EraPresent == value || !RoomSettingGate.Raise(__instance.GetOwner<Room>(), "era.pres", value ? 1 : 0); }
    }

    // Queue reorder is handled at the UI chokepoints in PatientOrders.cs (Bridge_Queue*); the RoomSetting "queue" apply stays for
    // compatibility but nothing raises it (a Room.AddToQueue prefix here would also catch PatientOrders' own replays).
}
