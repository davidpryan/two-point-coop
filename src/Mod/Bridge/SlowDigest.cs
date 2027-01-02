using System;
using System.Collections.Generic;
using TH20;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;

namespace TwoPointCoop.Mod.Bridge
{
    // Sweep 17 (S15-2): digest keys for state that each copy changes on its own clock but must end up the same ("slow.*", compared
    // by the client only once a difference has lasted SessionOptions.SlowKeySeconds, src/Core/Coop/SlowKeys.cs).
    //
    //   slow.objectives  the live level objectives and staff challenges: type and sub-goal types, sorted, no progress. Each copy's level
    //                    script creates them when it gets there (clock), the host ends them ("objective" decision). A copy left an
    //                    objective behind for good (PC coop-career 906, 0.14.45) is now resynced instead of drifting unnoticed.
    //   slow.quals       completed qualifications per staff member with a NetId (sorted definition names). Hires bring them (action),
    //                    a finished course is the host's "squal" decision; a course in progress is left out (trainees reach the
    //                    training room on each copy's own sim). Leaving staff and the host's held new hire are left out, as for salaries.
    //   slow.campaigns   running marketing campaigns: item NetId, campaign, days remaining (S29-R2). Days count on each copy's sim
    //                    (only while staff work in the room); the host's "cdays" every 10 s and its "cend" keep them together.
    //   slow.roomopen    the NetIds of built rooms that are closed (S36-S1). Open/close is an action (OpenCloseRoom), but rooms also
    //                    close or open on a copy's own sim (an electricity blackout, a training course reopening its room) and a blueprint
    //                    edit closes the room on the editor's copy only: that room reports its state from before the edit (EditOpenState).
    //   slow.applicants  the hire menu's applicant pools: staff type and the host's applicant key (S37-S1). Clients never add or remove
    //                    applicants themselves (Bridge_AddApplicant/RemoveApplicant): the host's "applicant"/"applicant.remove" decisions
    //                    and hire/reject replays do. A lost removal (S13-2, a client's rejected applicant that stayed) was only seen when
    //                    a later hire named it; now a pool that stays different resyncs. Slow because a hire held on the host's cursor
    //                    can keep the pools apart for a moment.
    //   slow.research    the level's completed non-repeatable research projects (sorted definition names; S54-1). Completed research is
    //                    career data each copy loads from its own metagame; a client follows the host's set (CareerMirror,
    //                    SyncCompletedResearch, on every metagame message) and the host's "research" decisions. Slow because the
    //                    metagame message comes after the level has loaded and then every few seconds.
    //   slow.policy      the hospital policy menu (HospitalPolicy's six settings) and the work-life balance sliders (WorkLifeBalanceManager,
    //                    per staff type/rank) (S56-1). Both change only through optimistic requests (HospitalPolicy, StaffWorkLife): the
    //                    local write stays, the host's replay repeats the value, a refusal puts it back. No session key compared them (only
    //                    the bot's "policy" key), so a lost or misapplied request left a copy diagnosing, queueing or sending staff on
    //                    breaks by other settings with no resync. A value this copy has a request open for counts as the last one the host
    //                    confirmed (OptimisticChain, like people.staffjobs). Slow because a slider drag is coalesced for 0.3 s before it is
    //                    sent (Bridge_WorkLife), so the local value leads the request. Both are saved with the level (join snapshot).
    // [IL] only.

    public sealed partial class GameBridge
    {
        readonly LineHasher _sdObjHash = new LineHasher(), _sdQualHash = new LineHasher(), _sdCampHash = new LineHasher(), _sdOpenHash = new LineHasher(), _sdAppHash = new LineHasher(), _sdResHash = new LineHasher(), _sdPolHash = new LineHasher();
        readonly List<string> _sdObj = new List<string>(), _sdQual = new List<string>(), _sdCamp = new List<string>(), _sdClosed = new List<string>(), _sdApp = new List<string>(), _sdRes = new List<string>(), _sdPol = new List<string>();

        void SlowDigest(IDictionary<string, string> d)
        {
            Level lv = Game.Level;
            if (lv == null) return;
            var lsm = lv.LevelScriptManager;
            if (lsm != null)
            {
                _sdObj.Clear();
                foreach (LevelObjective o in lsm.ActiveObjectives) AddObjectiveLine(o);
                foreach (LevelObjective o in lsm.StaffChallenges) AddObjectiveLine(o);
                d[SlowKeys.Prefix + "objectives"] = _sdObjHash.Hash(_sdObj);
            }
            var rm = lv.ResearchManager;
            var projects = rm == null ? null : Refl.Get(rm, "_projects") as Dictionary<ResearchProjectDefinition, ResearchProject>;
            if (projects != null)
            {
                _sdRes.Clear();
                foreach (var kv in projects)
                    if (kv.Key != null && kv.Value != null && !kv.Key.Repeatable && kv.Value.IsComplete()) { string n = Defs.Name(kv.Key); if (n.Length > 0) _sdRes.Add(n); }
                d[SlowKeys.Prefix + "research"] = _sdResHash.Hash(_sdRes);
            }
            var cm = lv.CharacterManager;
            if (cm != null)
            {
                _sdQual.Clear();
                Staff newHire = HeldNewHire();
                foreach (Staff s in cm.StaffMembers)
                {
                    if (s == null || ReferenceEquals(s, newHire) || IsLeaving(s) || s.Qualifications == null) continue;
                    int id = Ids.IdOf(s); if (id == 0) continue;
                    var names = new List<string>();
                    foreach (QualificationSlot q in s.Qualifications)
                        if (q != null && q.Definition != null && q.IsComplete()) names.Add(Defs.Name(q.Definition));
                    if (names.Count == 0) continue;
                    names.Sort(StringComparer.Ordinal);
                    _sdQual.Add(Inv.S(id) + ":" + string.Join(",", names.ToArray()));
                }
                d[SlowKeys.Prefix + "quals"] = _sdQualHash.Hash(_sdQual);
            }
            if (lv.WorldState != null)
            {
                _sdCamp.Clear();
                foreach (Room r in SyncedRooms(lv.WorldState, lv))
                {
                    if (r.FloorPlan == null) continue;
                    foreach (RoomItem it in r.FloorPlan.Items)
                    {
                        var c = it.GetComponent<MarketingCampaignComponent>();
                        if (c == null || c.ActiveCampaign == null) continue;
                        int id = Ids.IdOf(it); if (id == 0) continue;
                        _sdCamp.Add(Inv.S(id) + ":" + Defs.Name(c.ActiveCampaign) + ":" + Inv.S(c.TimeRemainingInDays));
                    }
                }
                _sdCamp.Sort(StringComparer.Ordinal);
                d[SlowKeys.Prefix + "campaigns"] = _sdCampHash.Hash(_sdCamp);
                _sdClosed.Clear();
                foreach (Room r in SyncedRooms(lv.WorldState, lv))
                {
                    if (r.Definition == null || r.Definition.IsHospitalOrBay || r.Definition.IsHospitalUnbuilt) continue;
                    int id = Ids.IdOf(r); if (id == 0) continue;
                    if (!EditOpenState.Reported(r)) _sdClosed.Add(Inv.S(id));
                }
                _sdClosed.Sort(StringComparer.Ordinal);
                d[SlowKeys.Prefix + "roomopen"] = _sdOpenHash.Hash(_sdClosed);
            }
            var jam = lv.JobApplicantManager;
            if (jam != null)
            {
                _sdApp.Clear();
                foreach (StaffDefinition.Type t in StaffDefinition.AllTypes)
                {
                    JobApplicantPool pool;
                    try { pool = jam.GetJobApplicantPool(t); } catch (KeyNotFoundException) { continue; }   // a type with no pool
                    if (pool == null || pool.Applicants == null) continue;
                    string tn = t.ToString();
                    foreach (JobApplicant a in pool.Applicants) if (a != null) _sdApp.Add(DigestLines.Applicant(tn, ApplicantKey(a)));
                }
                d[SlowKeys.Prefix + "applicants"] = _sdAppHash.Hash(_sdApp);
            }
            PolicyDigest(lv, d);
        }

        /// <summary>slow.policy (S56-1): policy settings and work-life balance sliders, see the header.</summary>
        void PolicyDigest(Level lv, IDictionary<string, string> d)
        {
            var p = lv.HospitalPolicy;
            WorkLifeBalanceManager wlb = lv.WorkLifeBalanceManager;
            if (p == null && wlb == null) return;
            _sdPol.Clear();
            double now = UnityEngine.Time.realtimeSinceStartup;
            if (p != null)
            {
                AddPolicyLine("DiagnosisCertainty", Q3(Inv.S(p.DiagnosisCertainty)), now, true);
                AddPolicyLine("QueueWarningLength", Inv.S(p.QueueWarningLength), now);
                AddPolicyLine("AutoSendForTreatment", p.AutoSendForTreatment ? "1" : "0", now);
                AddPolicyLine("StaffLeaveRooms", p.StaffLeaveRooms ? "1" : "0", now);
                AddPolicyLine("StaffTrainingRequests", p.StaffTrainingRequests ? "1" : "0", now);
                AddPolicyLine("StaffPromotion", p.StaffPromotion ? "1" : "0", now);
            }
            var data = wlb == null ? null : Refl.Get(wlb, "_balanceData") as List<WorkLifeBalanceManager.BalanceData>;
            if (data != null)
                foreach (var bd in data)
                {
                    if (bd == null || bd.Category == null) continue;
                    int type = (int)bd.Category.StaffType, rank = bd.Category.StaffRank;
                    // OptimisticKey's text for a StaffWorkLife request: kind, then the args but value/was sorted by name (Actions.cs)
                    string open = Optimistic.ConfirmedWhileOpen("StaffWorkLife|rank=" + Inv.S(rank) + "|type=" + Inv.S(type), now);
                    _sdPol.Add(DigestLines.WorkLife(type, rank, Q3(Inv.S(bd.Value)), open == null ? null : Q3(open)));
                }
            d[SlowKeys.Prefix + "policy"] = _sdPolHash.Hash(_sdPol);
        }

        void AddPolicyLine(string name, string local, double now, bool slider = false)
        {
            string open = Optimistic.ConfirmedWhileOpen("HospitalPolicy|name=" + name, now);
            _sdPol.Add(DigestLines.Setting(name, local, slider && open != null ? Q3(open) : open));
        }

        /// <summary>R60-2: a slider value to 3 decimals. Changes under 0.0001 are never sent (Intercepts/StaffManagement), so an exact
        /// compare could differ between copies for a drag no one sees; 3 decimals is far finer than either slider's steps.</summary>
        static string Q3(string v)
        {
            float f;
            if (!float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f)) return v;
            return Inv.S((float)Math.Round(f, 3));
        }

        void AddObjectiveLine(LevelObjective o)
        {
            if (o == null || o.State != Objective.ObjectiveState.Active) return;
            var sb = new System.Text.StringBuilder(o.GetType().Name).Append('[');
            var subs = new List<string>();
            if (o.SubGoals != null) foreach (ObjectiveSubGoal sg in o.SubGoals) if (sg != null) subs.Add(sg.GetType().Name);
            subs.Sort(StringComparer.Ordinal);
            sb.Append(string.Join(";", subs.ToArray())).Append(']');
            _sdObj.Add(sb.ToString());
        }
    }
}
