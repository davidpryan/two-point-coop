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
    // [IL] only.

    public sealed partial class GameBridge
    {
        readonly LineHasher _sdObjHash = new LineHasher(), _sdQualHash = new LineHasher(), _sdCampHash = new LineHasher(), _sdOpenHash = new LineHasher(), _sdAppHash = new LineHasher(), _sdResHash = new LineHasher();
        readonly List<string> _sdObj = new List<string>(), _sdQual = new List<string>(), _sdCamp = new List<string>(), _sdClosed = new List<string>(), _sdApp = new List<string>(), _sdRes = new List<string>();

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
