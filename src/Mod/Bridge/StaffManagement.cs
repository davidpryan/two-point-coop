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
    //   RejectApplicant  a client's reject in the hire menu; the host removes the applicant and emits applicant.remove itself
    //   StaffBreak       the inspector's break button (work / cancel / break), a request like fire
    //   StaffOutfit      customisation option of one staff member or of a whole type, optimistic
    // Host decisions (sim pattern, src/Mod/Bridge/Sim): "autopromote" (Staff.AutoPromote); training completion is
    // "squal" (Objectives.cs). Clients block the local outcome and apply the host's.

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
                int id = Ids.IdOf(s); if (id == 0 || IsLeaving(s)) continue;   // walking out: gone at different moments on each copy
                // an exclusion change this client sent and the host has not answered yet is optimistic: compare the last confirmed list
                string excl = Optimistic.ConfirmedWhileOpen("StaffJobs|staff=" + id, UnityEngine.Time.realtimeSinceStartup) ?? ExclusionCsv(s);
                rows.Add(new KeyValuePair<int, string>(id, Inv.S(id) + ":" + Inv.S((int)s.Rank) + ":" + excl));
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
            if (app == null && TakeExpiredApplicant(a.Get("applicant")) != null)
            {
                // S61-1: the pool's expiry timer dropped it while the reject was on the way (applicant.remove already sent): what the
                // player asked for has happened, so accept rather than toast "that no longer exists"
                Log.Write("BRIDGE reject: applicant " + a.Get("applicant") + " had just left the host's pool (expired); accepted");
                return true;
            }
            if (app == null) { refuse = "unknown applicant " + a.Get("applicant"); return false; }
            // the host's player holds this applicant on the cursor (still in the pool until the drop): rejecting it now left the host's
            // drop hiring someone every other copy had removed (same check as ApplyHire) (S27-S4)
            if (ReferenceEquals(HeldNewApplicant(), app)) { refuse = "the host is placing that applicant"; return false; }
            foreach (StaffDefinition.Type t in StaffDefinition.AllTypes)
            {
                var pool = Game.Level.JobApplicantManager.GetJobApplicantPool(t);
                if (pool.Applicants.Contains(app))
                {
                    // The RemoveApplicant postfix emits only while GameBridge.Active, which is false inside Apply (ApplyDepth > 0): without
                    // this the client that rejected kept the applicant at the front of its pool, and its next hire named it (run 92:
                    // "unknown applicant h1.13").
                    pool.RemoveApplicant(app);
                    EmitApplicantRemoved(app);
                    return true;
                }
            }
            refuse = "applicant not in a pool"; return false;
        }

        bool ApplyStaffBreak(PlayerAction a, out string refuse)
        {
            refuse = null;
            Staff s = Find<Staff>(a.Get("staff"));
            if (s == null) { refuse = "unknown staff " + a.Get("staff"); return false; }
            if (Role != Core.Coop.Role.Client && IsLeaving(s)) { refuse = "that staff member is already leaving"; return false; }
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
                foreach (Staff s in cm.StaffMembers.ToArray())
                    if (s.Definition._type == type && VisualLive(s))
                    {
                        // one staff member whose visual is going (walking out after a fire) must not stop the rest (PC run: NRE in ApplyModularAssets)
                        try { s.Visual.SetCustomisationOption(opt, s); }
                        catch (Exception ex) { Log.Write("BRIDGE outfit: skipped " + s.Name + " (" + ex.GetType().Name + ")"); }
                    }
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
            if (one == null)
            {
                // client replay of the host's outfit change on a staff member who already walked out here (S58-1): nothing to dress
                if (Role == Core.Coop.Role.Client && CoopText.GoneCharacterReplayIsHarmless(a.Kind, a.Args)) { Log.Write("BRIDGE outfit replay: staff " + a.Get("staff") + " already gone here"); return true; }
                refuse = "that staff member has left"; return false;
            }
            // a client replays what the host already did (the host's own outfit change on a leaving staff member is allowed natively):
            // never refuse it there, only skip dressing a model that is gone (PC run 0.14.35: the replay refusal forced a resync)
            bool replay = Role == Core.Coop.Role.Client;
            if (!replay && (IsLeaving(one) || !VisualLive(one))) { refuse = "that staff member is leaving"; return false; }
            if (!VisualLive(one)) return true;
            try { one.Visual.SetCustomisationOption(opt, one); }
            catch (NullReferenceException)
            {
                // the character's model is being torn down (PC run coop-random: a janitor just fired); nothing to dress
                if (replay) return true;
                refuse = "that staff member is leaving"; return false;
            }
            return true;
        }

        /// <summary>The staff member still has a model to dress (a despawning character's visual or its GameObject is gone).</summary>
        static bool VisualLive(Staff s)
        {
            try { return s != null && s.Visual != null && s.Visual.CharacterGameObject != null && s.Visual.RigGameObject != null; } catch (Exception) { return false; }
        }

        // ---- outfits: a refused change is put back ----------------------------------------------------------------------------

        /// <summary>An outfit's name on the wire: "" for none, "?" for one with no asset name (UGC), never put back.</summary>
        internal static string OutfitName(CustomisationOption o) { if (o == null) return ""; string n = Defs.AssetName(o); return n == "" ? "?" : n; }

        internal static CustomisationOption DefaultOutfit(CharacterManager cm, StaffDefinition.Type t)
        {
            switch (t)
            {
                case StaffDefinition.Type.Doctor: return cm.DefaultDoctorCustomisationOption;
                case StaffDefinition.Type.Nurse: return cm.DefaultNurseCustomisationOption;
                case StaffDefinition.Type.Assistant: return cm.DefaultAssistantCustomisationOption;
                case StaffDefinition.Type.Janitor: return cm.DefaultJanitorCustomisationOption;
                default: return null;
            }
        }

        static void SetDefaultOutfit(CharacterManager cm, StaffDefinition.Type t, CustomisationOption opt)
        {
            switch (t)
            {
                case StaffDefinition.Type.Doctor: cm.DefaultDoctorCustomisationOption = opt; break;
                case StaffDefinition.Type.Nurse: cm.DefaultNurseCustomisationOption = opt; break;
                case StaffDefinition.Type.Assistant: cm.DefaultAssistantCustomisationOption = opt; break;
                case StaffDefinition.Type.Janitor: cm.DefaultJanitorCustomisationOption = opt; break;
            }
        }

        static bool OutfitByName(string name, out CustomisationOption opt)
        {
            opt = null;
            if (name == null || name == "?") return false;
            if (name == "") return true;
            opt = Defs.AssetByName<CustomisationOption>(name);
            return opt != null;
        }

        /// <summary>Client, a refused StaffOutfit: put back what still shows the refused outfit. One staff member: its outfit before
        /// (<paramref name="backTo"/>, the chain's last confirmed one). A whole type: the type's default before, and each staff member
        /// listed in "wasstaff" (net=name;...) that still wears the refused outfit.</summary>
        void RevertOutfit(PlayerAction a, string backTo)
        {
            string want = a.Get("option");
            var cm = Game.Level.CharacterManager;
            CustomisationOption opt;
            if (!a.Args.ContainsKey("type"))
            {
                Staff s = Find<Staff>(a.Get("staff"));
                if (s == null || s.Visual == null) return;
                if (OutfitName(s.Visual.CustomisationOption) != want) { Log.Write("BRIDGE StaffOutfit refused, but it was changed again since: left as it is"); return; }
                if (!OutfitByName(backTo, out opt)) { Log.Write("BRIDGE StaffOutfit refused: the outfit before (" + backTo + ") is not known here, left as it is"); return; }
                s.Visual.SetCustomisationOption(opt, s, true);
                Log.Write("BRIDGE StaffOutfit refused: staff " + a.Get("staff") + " put back to " + (backTo == "" ? "none" : backTo));
                return;
            }
            var type = (StaffDefinition.Type)Inv.I(a.Get("type"));
            int n = 0;
            foreach (string pair in a.Get("wasstaff").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('='); if (eq <= 0) continue;
                Staff s = Find<Staff>(pair.Substring(0, eq));
                if (s == null || s.Visual == null || OutfitName(s.Visual.CustomisationOption) != want) continue;
                if (!OutfitByName(pair.Substring(eq + 1), out opt)) continue;
                s.Visual.SetCustomisationOption(opt, s, true); n++;
            }
            if (OutfitName(DefaultOutfit(cm, type)) == want && OutfitByName(backTo, out opt)) SetDefaultOutfit(cm, type, opt);
            Log.Write("BRIDGE StaffOutfit refused: " + n + " " + type + " outfit(s) and the type's default put back");
        }

        // ---- host decisions: auto-promote and training completion -----------------------------------------------------------------

        internal const string DomAutoPromote = "autopromote";

        /// <summary>Client: a staff decision of the host. False for a domain that is not ours.</summary>
        internal bool ApplyStaffDecision(string domain, byte[] payload)
        {
            switch (domain)
            {
                case DomAutoPromote: ApplyAutoPromoteDecision(payload); return true;
                default: return false;
            }
        }

        /// <summary>Client, after replaying something that sets a salary (promotion, hire): the host's GetSalary is final. A copy that
        /// computed it itself (GameAlgorithms.CalculateDesiredSalary: float maths on XP, traits and qualifications, truncated) can land $1
        /// off, and people.salaries then resyncs (PC run 383, Sweep 62). Sets the host's value exactly, nested so the client's SetSalary
        /// intercept (Bridge_SetSalary) does not send it back, and silent (no second pay-rise event). Negative = host sent none.</summary>
        internal void TakeHostSalary(Staff s, int salary, string why)
        {
            if (s == null || salary < 0 || Role != Core.Coop.Role.Client) return;
            int was = s.GetSalary();
            if (was == salary) return;
            Nested++;
            try { s.SetSalary(salary, true); } finally { if (Nested > 0) Nested--; }
            Log.Write("BRIDGE staff net=" + Ids.IdOf(s) + " salary after the host's " + why + " " + was + " -> " + salary + " (host's value)");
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
            // PC run 383 (0.14.98): Promote(salary) left this copy $1 off the host's GetSalary (22146 vs 22145; people.salaries resync).
            TakeHostSalary(s, salary, "auto-promotion");
            Sim.Counters.Applied(DomAutoPromote);
            Log.Write("BRIDGE sim: staff net=" + id + " auto-promoted to rank " + s.Rank + " (host)");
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
                    GameBridge.Gate(ActionKind.StaffJobs, Intercepts.Args("staff", Intercepts.S(id), "excl", now, "was", kv.Value));   // was: put back if refused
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
        sealed class Pending { public int Type, Rank; public float Value, At, Was; }
        static readonly Dictionary<string, Pending> Waiting = new Dictionary<string, Pending>(StringComparer.Ordinal);

        static MethodBase TargetMethod() { return P.Find(typeof(WorkLifeBalanceManager), "SetWorkLifeBalance"); }

        static void Prefix(WorkLifeBalanceManager __instance, StaffDefinition.Type staffType, int rank, float value)
        {
            try
            {
                if (!GameBridge.Active || Game.Level == null || !ReferenceEquals(Game.Level.WorkLifeBalanceManager, __instance)) return;
                var bd = __instance.GetBalanceData(staffType, rank);
                if (bd != null && Math.Abs(bd.Value - value) < 0.0001f) return;
                // O64 (R60-4): ask by the category's own rank. GetBalanceData matches an every-rank category (StaffRank -1) for any rank,
                // so a request by rank r on such a category (or -1 on it) would carry a key slow.policy's line for that category never
                // looks up, and the optimistic value would be compared while the request is open.
                if (bd != null && bd.Category != null) rank = bd.Category.StaffRank;
                string key = (int)staffType + "/" + rank; Pending old;
                float was = Waiting.TryGetValue(key, out old) ? old.Was : (bd != null ? bd.Value : value);   // the value before this drag
                Waiting[key] = new Pending { Type = (int)staffType, Rank = rank, Value = value, At = Time.realtimeSinceStartup, Was = was };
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
                GameBridge.Gate(ActionKind.StaffWorkLife, Intercepts.Args("type", Intercepts.S(p.Type), "rank", Intercepts.S(p.Rank), "value", Inv.S(p.Value), "was", Inv.S(p.Was)));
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
        internal static bool FromHireMenu()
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

    // Training completion is host-decided by Bridge_SimQualification in Objectives.cs ("squal" decision). The old "qualify"
    // domain (nothing emitted it) was removed in sweep 16 (T11).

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
        public static void Raise(string k1, string v1, string option, string was, string wasStaff = null)
        {
            try
            {
                var args = Intercepts.Args(k1, v1, "option", option);
                // a refusal puts it back (GameBridge.RevertOutfit); an unnamed (UGC) outfit cannot be named on the wire, so then no "was"
                // and a refusal asks for the host's state instead (RestorePolicy)
                bool unnamed = was == "?" || (wasStaff != null && wasStaff.Contains("=?;"));
                if (was != null && !unnamed) { args["was"] = was; if (wasStaff != null) args["wasstaff"] = wasStaff; }
                GameBridge.Gate(ActionKind.StaffOutfit, args);
            }
            catch (Exception ex) { Log.Error("OutfitGate", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_OutfitSelectRow
    {
        static MethodBase TargetMethod() { return P.Find(typeof(StaffCustomisationMenu), "SelectRow"); }
        static void Prefix(out bool __state) { OutfitGate.Row++; __state = true; }
        static void Finalizer(bool __state) { if (__state && OutfitGate.Row > 0) OutfitGate.Row--; }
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
                // what the type wore before, so a refusal can put it back: the type's default and each staff member's own outfit
                string was = "", wasStaff = "";
                if (GameBridge.IsClient && GameBridge.Active)
                {
                    var cm = Game.Level.CharacterManager;
                    was = GameBridge.OutfitName(GameBridge.DefaultOutfit(cm, staff.Definition._type));
                    var sb = new System.Text.StringBuilder();
                    foreach (Staff s in cm.StaffMembers)
                    {
                        if (s.Definition._type != staff.Definition._type || s.Visual == null) continue;
                        int id = GameBridge.Instance.Ids.IdOf(s); if (id == 0) continue;
                        sb.Append(id).Append('=').Append(GameBridge.OutfitName(s.Visual.CustomisationOption)).Append(';');
                    }
                    wasStaff = sb.ToString();
                }
                __state = ((int)staff.Definition._type).ToString() + "\n" + name + "\n" + was + "\n" + wasStaff;
            }
            catch (Exception ex) { Log.Error("Bridge_OutfitApplyAll", ex); }
        }
        static void Finalizer() { if (OutfitGate.All > 0) OutfitGate.All--; }
        static void Postfix(string __state)
        {
            if (__state == null) return;
            string[] p = __state.Split('\n');
            OutfitGate.Raise("type", p[0], p.Length > 1 ? p[1] : "", p.Length > 2 ? p[2] : null, p.Length > 3 ? p[3] : null);
        }
    }

    [HarmonyPatch] static class Bridge_OutfitSet
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterVisual), "SetCustomisationOption"); }
        static void Prefix(CharacterVisual __instance, out string __state)
        {
            __state = null;
            try { if (OutfitGate.Row > 0 && OutfitGate.All <= 0) __state = GameBridge.OutfitName(__instance.CustomisationOption); }   // the outfit before (put back on a refusal)
            catch (Exception ex) { Log.Error("Bridge_OutfitSet pre", ex); }
        }
        static void Postfix(CustomisationOption newCustomisationOption, Character character, bool bForce, string __state)
        {
            try
            {
                if (OutfitGate.Row <= 0 || OutfitGate.All > 0 || bForce || !GameBridge.Active) return;
                var staff = character as Staff; if (staff == null) return;
                int id = GameBridge.Instance.Nid(staff); if (id == 0) return;
                string name = newCustomisationOption == null ? "" : Defs.AssetName(newCustomisationOption);
                if (newCustomisationOption != null && name == "") { Log.Write("BRIDGE outfit skipped: UGC/unnamed option"); return; }
                OutfitGate.Raise("staff", Intercepts.S(id), name, GameBridge.IsClient ? __state : null);
            }
            catch (Exception ex) { Log.Error("Bridge_OutfitSet", ex); }
        }
    }
}
