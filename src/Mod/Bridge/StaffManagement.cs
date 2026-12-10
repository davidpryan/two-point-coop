using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Probes;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    // Workstream W4, staff management (docs/FEATURES.md 1.4, gaps G6 G7 G8 G9 G12 and the staff part of G16). [IL] only.
    //   StaffJobs        job exclusions of a staff member (Jobs view toggles), absolute list of job keys, optimistic like policies
    //   StaffWorkLife    work-life balance slider (staff type, rank), absolute value, optimistic + coalesced while dragging
    //   RejectApplicant  a client's reject in the hire menu; the host removes the applicant (its postfix emits applicant.remove)
    //   StaffBreak       the inspector's break button (work / cancel / break), a request like fire
    //   StaffOutfit      customisation option of one staff member or of a whole type, optimistic
    // Host decisions (sim pattern, src/Mod/Bridge/Sim): "autopromote" (Staff.AutoPromote) and "qualify" (training completion,
    // Staff.IncreaseLearning). Clients block the local outcome and apply the host's.

    public sealed partial class GameBridge
    {
        // ---- job keys ----------------------------------------------------------------------------------------------------------

        static string DefKey(object def)
        {
            if (def == null) return "";
            string n = Defs.Name(def);
            if (n == "") n = Defs.AssetName(def);
            if (n == "") n = def.ToString();
            return n.Replace('|', '/');
        }

        static string RequiredKey(StaffRequired r)
        {
            if (r == null) return "";
            string q = ""; try { q = DefKey(r.QualificationInstance); } catch (Exception) { }
            return DefKey(r.Definition) + "+" + q;
        }

        /// <summary>A key that names a job description the same way on every copy (descriptions are rebuilt by the game, compared by Equals).</summary>
        internal static string JobKey(JobDescription j)
        {
            var room = j as JobRoomDescription; if (room != null) return "room:" + DefKey(room.Room) + ":" + RequiredKey(room.StaffRequired);
            var maint = j as JobMaintenanceDescription; if (maint != null) return "maint:" + maint.Description;
            var amb = j as JobAmbulanceDescription; if (amb != null) return "amb:" + DefKey(amb.ItemDefinition) + ":" + RequiredKey(amb.StaffRequired);
            var item = j as JobItemDescription; if (item != null) return "item:" + DefKey(item.ItemDefinition) + ":" + RequiredKey(item.StaffRequired);
            return j == null ? "" : j.GetType().Name;   // fire, ghost, upgrade: one per kind
        }

        internal static string ExclusionCsv(Staff s)
        {
            var keys = new SortedSet<string>(StringComparer.Ordinal);
            foreach (JobDescription j in s.JobExclusions) { string k = JobKey(j); if (k != "") keys.Add(k); }
            return string.Join("|", keys.ToArray());
        }

        /// <summary>Digest key people.staffjobs: FNV-1a over (NetId, rank, exclusion keys) of every staff member that has a NetId, in NetId order.</summary>
        internal string StaffJobsDigest()
        {
            var cm = Game.Level == null ? null : Game.Level.CharacterManager; if (cm == null) return "0";
            var rows = new List<KeyValuePair<int, string>>();
            foreach (Staff s in cm.StaffMembers)
            {
                int id = Ids.IdOf(s); if (id == 0) continue;
                rows.Add(new KeyValuePair<int, string>(id, id + ":" + s.Rank + ":" + ExclusionCsv(s)));
            }
            rows.Sort((a, b) => a.Key.CompareTo(b.Key));
            uint h = 2166136261u;
            foreach (var r in rows) foreach (char c in r.Value + ";") { h ^= c; h *= 16777619u; }
            return rows.Count + "/" + h.ToString("x8");
        }

        // ---- apply -------------------------------------------------------------------------------------------------------------

        bool ApplyStaffManagement(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            switch (a.Kind)
            {
                case ActionKind.StaffJobs: return ApplyStaffJobs(a, out refuse);
                case ActionKind.StaffWorkLife: return ApplyWorkLife(a, out refuse);
                case ActionKind.RejectApplicant: return ApplyReject(a, out refuse);
                case ActionKind.StaffBreak: return ApplyStaffBreak(a, out refuse);
                case ActionKind.StaffOutfit: return ApplyStaffOutfit(a, out refuse);
                default: refuse = "not a staff management action: " + a.Kind; return false;
            }
        }

        bool ApplyStaffJobs(PlayerAction a, out string refuse)
        {
            refuse = null;
            Staff s = Find<Staff>(a.Get("staff"));
            if (s == null) { refuse = "unknown staff " + a.Get("staff"); return false; }
            var want = new HashSet<string>(a.Get("excl").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
            var lvl = Game.Level;
            var candidates = RoomAlgorithms.GetAllJobs(lvl.Metagame, lvl.WorldState, s.Definition._type);
            var next = new List<JobDescription>();
            foreach (JobDescription j in candidates)
            {
                string k = JobKey(j);
                if (want.Remove(k)) next.Add(j);
            }
            // exclusions the game lists for this staff member but that are not offered right now (e.g. a locked room) stay as they were
            foreach (JobDescription j in s.JobExclusions.ToArray())
            {
                string k = JobKey(j);
                if (k != "" && !candidates.Any(c => JobKey(c) == k) && want.Remove(k)) next.Add(j);
            }
            if (want.Count > 0) Log.Write("BRIDGE StaffJobs: " + want.Count + " job key(s) unknown here (" + string.Join(",", want.Take(3).ToArray()) + ")");
            s.JobExclusions.Clear();
            foreach (JobDescription j in next) s.JobExclusions.AddUnique(j);
            return true;
        }

        bool ApplyWorkLife(PlayerAction a, out string refuse)
        {
            refuse = null;
            var mgr = Game.Level == null ? null : Game.Level.WorkLifeBalanceManager;
            if (mgr == null) { refuse = "no work-life balance manager"; return false; }
            int type = Inv.I(a.Get("type"), -1), rank = Inv.I(a.Get("rank"), -1);
            if (type < 0 || type >= StaffDefinition.AllTypes.Length) { refuse = "bad staff type " + a.Get("type"); return false; }
            float v = Mathf.Clamp01(Inv.F(a.Get("value"), 0.5f));
            if (mgr.GetBalanceData((StaffDefinition.Type)type, rank) == null) { refuse = "no work-life category " + type + "/" + rank; return false; }
            mgr.SetWorkLifeBalance((StaffDefinition.Type)type, rank, v);
            return true;
        }

        bool ApplyReject(PlayerAction a, out string refuse)
        {
            refuse = null;
            if (Role == Core.Coop.Role.Client) return true;   // the host's applicant.remove decision removes it from the pool
            JobApplicant app = FindApplicant(a.Get("applicant"));
            if (app == null) { refuse = "unknown applicant " + a.Get("applicant"); return false; }
            foreach (StaffDefinition.Type t in StaffDefinition.AllTypes)
            {
                var pool = Game.Level.JobApplicantManager.GetJobApplicantPool(t);
                if (pool.Applicants.Contains(app)) { pool.RemoveApplicant(app); return true; }   // its postfix emits applicant.remove
            }
            refuse = "applicant not in a pool"; return false;
        }

        bool ApplyStaffBreak(PlayerAction a, out string refuse)
        {
            refuse = null;
            Staff s = Find<Staff>(a.Get("staff"));
            if (s == null) { refuse = "unknown staff " + a.Get("staff"); return false; }
            switch (a.Get("mode"))
            {
                case "work": if (s.CurrentMode == Staff.Mode.Break) s.StartWork(null); break;
                case "cancel": if (s.IsRequestingABreak()) s.CancelModeChange(); break;
                case "break": if (s.CurrentMode != Staff.Mode.Break && !s.IsRequestingABreak()) s.ForceOnBreak(); break;
                default: refuse = "unknown break mode " + a.Get("mode"); return false;
            }
            return true;
        }

        bool ApplyStaffOutfit(PlayerAction a, out string refuse)
        {
            refuse = null;
            string name = a.Get("option");
            CustomisationOption opt = name == "" ? null : Defs.AssetByName<CustomisationOption>(name);
            if (name != "" && opt == null) { refuse = "unknown outfit " + name; return false; }
            if (a.Args.ContainsKey("type"))
            {
                var type = (StaffDefinition.Type)Inv.I(a.Get("type"));
                var cm = Game.Level.CharacterManager;
                foreach (Staff s in cm.StaffMembers.ToArray()) if (s.Definition._type == type) s.Visual.SetCustomisationOption(opt, s);
                switch (type)
                {
                    case StaffDefinition.Type.Doctor: cm.DefaultDoctorCustomisationOption = opt; break;
                    case StaffDefinition.Type.Nurse: cm.DefaultNurseCustomisationOption = opt; break;
                    case StaffDefinition.Type.Assistant: cm.DefaultAssistantCustomisationOption = opt; break;
                    case StaffDefinition.Type.Janitor: cm.DefaultJanitorCustomisationOption = opt; break;
                }
                return true;
            }
            Staff one = Find<Staff>(a.Get("staff"));
            if (one == null) { refuse = "unknown staff " + a.Get("staff"); return false; }
            one.Visual.SetCustomisationOption(opt, one);
            return true;
        }

        // ---- host decisions: auto-promote and training completion -----------------------------------------------------------------

        internal const string DomAutoPromote = "autopromote", DomQualify = "qualify";

        /// <summary>Client: a staff decision of the host. False for a domain that is not ours.</summary>
        internal bool ApplyStaffDecision(string domain, byte[] payload)
        {
            switch (domain)
            {
                case DomAutoPromote: ApplyAutoPromoteDecision(payload); return true;
                case DomQualify: ApplyQualifyDecision(payload); return true;
                default: return false;
            }
        }

        // autopromote: staff NetId, new rank, new salary
        void ApplyAutoPromoteDecision(byte[] payload)
        {
            var r = new R(payload);
            int id = r.I(), rank = r.I(), salary = r.I();
            Staff s = Find<Staff>(id);
            if (s == null || s.Rank >= rank) { Sim.Counters.Skipped(DomAutoPromote); return; }
            Refl.SetProp(s, "IsReadyForPromotion", true);
            s.Promote(salary);   // runs under Nested (Bridge_PromoteScope): its SetSalary is not sent back
            Sim.Counters.Applied(DomAutoPromote);
            Log.Write("BRIDGE sim: staff net=" + id + " auto-promoted to rank " + s.Rank + " (host)");
        }

        // qualify: staff NetId, qualification definition name
        void ApplyQualifyDecision(byte[] payload)
        {
            var r = new R(payload);
            int id = r.I(); string defName = r.S();
            Staff s = Find<Staff>(id);
            var def = Defs.Find<QualificationDefinition>(defName);
            if (s == null || def == null) { Sim.Counters.Skipped(DomQualify); return; }
            QualificationSlot slot = s.Qualifications.FirstOrDefault(q => q.Definition == def);
            if (slot == null || slot.IsComplete()) { Sim.Counters.Skipped(DomQualify); return; }
            if (!s.IncreaseLearning(def, def.TrainingPoints)) { Sim.Counters.Skipped(DomQualify); return; }   // the apply flag keeps our block off
            Staff teacher = null;
            foreach (Room room in Game.WorldState.AllRooms)
            {
                var logic = room.GetComponent<RoomLogicTrainingRoom>();
                if (logic == null || logic.Pupils == null || !logic.Pupils.Contains(s)) continue;
                teacher = logic.Teacher;
                Refl.Call((RoomLogicTrainingRoom)logic, "RemovePupil", s);
                room.OnUnitProcessed();
                break;
            }
            Game.Level.CharacterEvents.OnStaffQualificationComplete.InvokeSafe(s, def, teacher);
            Sim.Counters.Applied(DomQualify);
        }
    }

    // ---- G6: job assignment toggles ------------------------------------------------------------------------------------------

    /// <summary>Every UI path that edits Staff.JobExclusions: the per-job toggle, a job column, a staff row, the alternative (right click)
    /// toggle. Snapshot of every staff member's exclusion keys before, diff after, one StaffJobs per changed member. Optimistic: the local
    /// change stays, the host's replay repeats it (absolute list).</summary>
    static class JobsGate
    {
        public static Dictionary<Staff, string> Snap()
        {
            try
            {
                if (!GameBridge.Active) return null;
                var cm = Game.Level == null ? null : Game.Level.CharacterManager; if (cm == null) return null;
                var d = new Dictionary<Staff, string>();
                foreach (Staff s in cm.StaffMembers) d[s] = GameBridge.ExclusionCsv(s);
                return d;
            }
            catch (Exception ex) { Log.Error("JobsGate.Snap", ex); return null; }
        }

        public static void Diff(Dictionary<Staff, string> before)
        {
            try
            {
                if (before == null || !GameBridge.Active) return;
                foreach (var kv in before)
                {
                    string now = GameBridge.ExclusionCsv(kv.Key);
                    if (now == kv.Value) continue;
                    int id = GameBridge.Instance.Nid(kv.Key); if (id == 0) continue;
                    GameBridge.Gate(ActionKind.StaffJobs, Intercepts.Args("staff", Intercepts.S(id), "excl", now));
                }
            }
            catch (Exception ex) { Log.Error("JobsGate.Diff", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_JobToggle
    {
        static MethodBase TargetMethod() { return P.Find(typeof(StaffJobToggle), "OnToggled"); }
        static void Prefix(out Dictionary<Staff, string> __state) { __state = JobsGate.Snap(); }
        static void Postfix(Dictionary<Staff, string> __state) { JobsGate.Diff(__state); }
    }

    [HarmonyPatch] static class Bridge_JobColumn
    {
        static MethodBase TargetMethod() { return P.Find(typeof(StaffMenuRowProvider), "OnColumnPressed"); }
        static void Prefix(out Dictionary<Staff, string> __state) { __state = JobsGate.Snap(); }
        static void Postfix(Dictionary<Staff, string> __state) { JobsGate.Diff(__state); }
    }

    [HarmonyPatch] static class Bridge_JobRow
    {
        static MethodBase TargetMethod() { return P.Find(typeof(StaffMenuRowProvider), "OnRowPressed"); }
        static void Prefix(out Dictionary<Staff, string> __state) { __state = JobsGate.Snap(); }
        static void Postfix(Dictionary<Staff, string> __state) { JobsGate.Diff(__state); }
    }

    [HarmonyPatch] static class Bridge_JobAltToggle
    {
        static MethodBase TargetMethod() { return P.Find(typeof(StaffMenuRowProvider), "OnAlternativeTogglePressed"); }
        static void Prefix(out Dictionary<Staff, string> __state) { __state = JobsGate.Snap(); }
        static void Postfix(Dictionary<Staff, string> __state) { JobsGate.Diff(__state); }
    }

    // ---- G7: work-life balance sliders ---------------------------------------------------------------------------------------

    /// <summary>The slider fires on every drag step: the last value per (type, rank) is sent once it has been quiet for a moment.
    /// Optimistic: the local write stays (the slider UI needs it), the host's replay repeats the absolute value.</summary>
    [HarmonyPatch] static class Bridge_WorkLife
    {
        sealed class Pending { public int Type, Rank; public float Value, At; }
        static readonly Dictionary<string, Pending> Waiting = new Dictionary<string, Pending>(StringComparer.Ordinal);

        static MethodBase TargetMethod() { return P.Find(typeof(WorkLifeBalanceManager), "SetWorkLifeBalance"); }

        static void Prefix(WorkLifeBalanceManager __instance, StaffDefinition.Type staffType, int rank, float value)
        {
            try
            {
                if (!GameBridge.Active || Game.Level == null || !ReferenceEquals(Game.Level.WorkLifeBalanceManager, __instance)) return;
                var bd = __instance.GetBalanceData(staffType, rank);
                if (bd != null && Math.Abs(bd.Value - value) < 0.0001f) return;
                Waiting[(int)staffType + "/" + rank] = new Pending { Type = (int)staffType, Rank = rank, Value = value, At = Time.realtimeSinceStartup };
            }
            catch (Exception ex) { Log.Error("Bridge_WorkLife", ex); }
        }

        public static void Flush(bool force)
        {
            if (Waiting.Count == 0) return;
            if (!GameBridge.Active) { Waiting.Clear(); return; }
            float now = Time.realtimeSinceStartup;
            foreach (string k in Waiting.Keys.ToArray())
            {
                var p = Waiting[k];
                if (!force && now - p.At < 0.3f) continue;
                Waiting.Remove(k);
                GameBridge.Gate(ActionKind.StaffWorkLife, Intercepts.Args("type", Intercepts.S(p.Type), "rank", Intercepts.S(p.Rank), "value", Inv.S(p.Value)));
            }
        }
    }

    [HarmonyPatch] static class Bridge_WorkLifeFlush
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MainScript), "Update"); }
        static void Postfix() { try { Bridge_WorkLife.Flush(false); } catch (Exception ex) { Log.Error("Bridge_WorkLifeFlush", ex); } }
    }

    // ---- G8: reject applicant ------------------------------------------------------------------------------------------------

    static class RejectGate
    {
        /// <summary>True when the RemoveApplicant call comes from the hire menu's reject buttons (lambdas of RibbonMenuHireState).</summary>
        static bool FromHireMenu()
        {
            var st = new StackTrace(2, false);
            int n = Math.Min(st.FrameCount, 6);
            for (int i = 0; i < n; i++)
            {
                MethodBase m = st.GetFrame(i).GetMethod();
                for (Type t = m == null ? null : m.DeclaringType; t != null; t = t.DeclaringType)
                    if (t == typeof(RibbonMenuHireState)) return true;
            }
            return false;
        }

        /// <summary>Client prefix of JobApplicantPool.RemoveApplicant: a UI reject becomes a request; any other local removal stays blocked.</summary>
        public static void Client(JobApplicant applicant)
        {
            try
            {
                if (!GameBridge.IsClient || GameBridge.Applying || !GameBridge.Instance.InLevel) return;
                string key = GameBridge.Instance.ApplicantKey(applicant);
                if (key == null || !FromHireMenu()) return;
                GameBridge.Instance.Raise(ActionKind.RejectApplicant, Intercepts.Args("applicant", key), null, false);
            }
            catch (Exception ex) { Log.Error("RejectGate", ex); }
        }
    }

    // ---- G9, G12: host-owned auto-promote and training completion ---------------------------------------------------------------

    [HarmonyPatch] static class Bridge_AutoPromote
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Staff), "AutoPromote"); }
        static bool Prefix(Staff __instance, out int __state)
        {
            __state = __instance.Rank;
            try
            {
                if (!SimGate.ClientBlocks || GameBridge.Instance.Ids.IdOf(__instance) == 0) return true;
                SimGate.Blocked(GameBridge.DomAutoPromote, "staff net=" + GameBridge.Instance.Ids.IdOf(__instance));
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_AutoPromote", ex); return true; }
        }
        static void Postfix(Staff __instance, int __state)
        {
            try
            {
                if (!SimGate.HostReports || __instance.Rank <= __state) return;
                int id = GameBridge.Instance.Nid(__instance); if (id == 0) return;
                SimGate.HostEmit(GameBridge.DomAutoPromote, "s", new W().I(id).I(__instance.Rank).I(__instance.GetSalary()).ToArray());
            }
            catch (Exception ex) { Log.Error("Bridge_AutoPromote post", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_Qualify
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Staff), "IncreaseLearning"); }
        static bool Prefix(Staff __instance, QualificationDefinition definition, float points, ref bool __result, out bool __state)
        {
            __state = false;
            try
            {
                QualificationSlot slot = __instance.Qualifications.FirstOrDefault(q => q.Definition == definition);
                if (slot == null || slot.IsComplete()) return true;
                float total = definition.TrainingPoints;
                if (SimGate.ClientBlocks && GameBridge.Instance.Ids.IdOf(__instance) != 0 && slot.TrainingPoints + points >= total)
                {
                    // progress shows up to the last sliver; the host's decision completes it
                    float cap = total - 0.01f;
                    if (slot.TrainingPoints < cap)
                    {
                        SimGate.Blocked(GameBridge.DomQualify, "staff net=" + GameBridge.Instance.Ids.IdOf(__instance));
                        Refl.SetProp(slot, "TrainingPoints", cap);
                    }
                    __result = false;
                    return false;
                }
                __state = true;
            }
            catch (Exception ex) { Log.Error("Bridge_Qualify", ex); }
            return true;
        }
        static void Postfix(Staff __instance, QualificationDefinition definition, bool __result, bool __state)
        {
            try
            {
                if (!__state || !__result || !SimGate.HostReports) return;
                int id = GameBridge.Instance.Nid(__instance); string def = Defs.Name(definition);
                if (id != 0 && def != "") SimGate.HostEmit(GameBridge.DomQualify, "s", new W().I(id).S(def).ToArray());
            }
            catch (Exception ex) { Log.Error("Bridge_Qualify post", ex); }
        }
    }

    // ---- G16: break toggle and outfits -----------------------------------------------------------------------------------------

    [HarmonyPatch] static class Bridge_StaffBreak
    {
        static MethodBase TargetMethod() { return P.Find(typeof(InspectorDataStaff), "ToggleBreakMode"); }
        static bool Prefix(object __instance)
        {
            try
            {
                if (!GameBridge.Active) return true;
                var staff = Refl.Get(__instance, "_staff") as Staff; if (staff == null) return true;
                int id = GameBridge.Instance.Nid(staff); if (id == 0) return !GameBridge.IsClient;
                string mode = staff.CurrentMode == Staff.Mode.Break ? "work" : staff.IsRequestingABreak() ? "cancel" : "break";
                return !GameBridge.Gate(ActionKind.StaffBreak, Intercepts.Args("staff", Intercepts.S(id), "mode", mode));
            }
            catch (Exception ex) { Log.Error("Bridge_StaffBreak", ex); return true; }
        }
    }

    /// <summary>SetCustomisationOption also runs when staff are spawned, loaded or held. Only writes made from the customisation menu's
    /// own handlers are actions (SelectRow: one staff member; ApplyToAllStaffType: one request for the type).</summary>
    static class OutfitGate
    {
        public static int Row, All;
        public static void Raise(string k1, string v1, string option)
        {
            try { GameBridge.Gate(ActionKind.StaffOutfit, Intercepts.Args(k1, v1, "option", option)); }
            catch (Exception ex) { Log.Error("OutfitGate", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_OutfitSelectRow
    {
        static MethodBase TargetMethod() { return P.Find(typeof(StaffCustomisationMenu), "SelectRow"); }
        static void Prefix(out bool __state) { OutfitGate.Row++; __state = true; }
        static void Postfix(bool __state) { if (__state && OutfitGate.Row > 0) OutfitGate.Row--; }
    }

    [HarmonyPatch] static class Bridge_OutfitApplyAll
    {
        static MethodBase TargetMethod() { return P.Find(typeof(StaffCustomisationMenu), "ApplyToAllStaffType"); }
        static void Prefix(object __instance, out string __state)
        {
            __state = null;
            try
            {
                OutfitGate.All++;
                var staff = Refl.Get(__instance, "<InspectedStaff>k__BackingField") as Staff;
                if (staff == null) staff = Refl.Prop(__instance.GetType(), "InspectedStaff").GetValue(__instance, null) as Staff;
                if (staff == null) return;
                object opt = Refl.Get(__instance, "_currentCustomisationOption");
                string name = opt == null ? "" : Defs.AssetName(opt);
                if (opt != null && name == "") { Log.Write("BRIDGE outfit skipped: UGC/unnamed option"); return; }
                __state = ((int)staff.Definition._type).ToString() + "\n" + name;
            }
            catch (Exception ex) { Log.Error("Bridge_OutfitApplyAll", ex); }
        }
        static void Postfix(string __state)
        {
            if (OutfitGate.All > 0) OutfitGate.All--;
            if (__state == null) return;
            string[] p = __state.Split('\n');
            OutfitGate.Raise("type", p[0], p.Length > 1 ? p[1] : "");
        }
    }

    [HarmonyPatch] static class Bridge_OutfitSet
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterVisual), "SetCustomisationOption"); }
        static void Postfix(CustomisationOption newCustomisationOption, Character character, bool bForce)
        {
            try
            {
                if (OutfitGate.Row <= 0 || OutfitGate.All > 0 || bForce || !GameBridge.Active) return;
                var staff = character as Staff; if (staff == null) return;
                int id = GameBridge.Instance.Nid(staff); if (id == 0) return;
                string name = newCustomisationOption == null ? "" : Defs.AssetName(newCustomisationOption);
                if (newCustomisationOption != null && name == "") { Log.Write("BRIDGE outfit skipped: UGC/unnamed option"); return; }
                OutfitGate.Raise("staff", Intercepts.S(id), name);
            }
            catch (Exception ex) { Log.Error("Bridge_OutfitSet", ex); }
        }
    }
}
