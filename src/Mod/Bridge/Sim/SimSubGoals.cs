using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TH20;
using TwoPointCoop.Core;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Bridge
{
    // Objective progress bars (docs/GAPS-REVIEW.md, Sweep 6). A level objective's or staff challenge's end is the host's ("objective"
    // decision), but its sub-goals count on every copy from that copy's own events: SubGoalEarnMoney adds each OnMoneyEarned (on a client the
    // ModifyBalance prefix still raises it for its own charges, vending machines and drinks included, which are local sim), SubGoalCureRate
    // keeps a ring of its own cure results, SubGoalCharacterUseItem counts local item uses, SubGoalMaintenanceJob local handyman jobs, and so
    // on (ObjectiveSubGoal subclasses, saved private counters such as SubGoalEarnMoney._earnedAmount). So a client's objective panel could
    // read "Done" for minutes while the host was short of it (the client's Finish is blocked, it just waits), or the reverse.
    //
    // Now the host sends, every 2 s when they changed, each live objective's sub-goal counters ("sgoal": ObjKey, then per sub-goal its type
    // name and FieldBlob of the saved simple fields declared on the sub-goal class and its bases below LevelObjectiveSubGoal; [DontSave]
    // caches and references are left out). A client writes them onto the same objective and re-applies the last values every second (its own
    // events keep adding in between), and calls UpdateProgress so the panel and "sub-goal complete" follow. Sub-goals that recompute every
    // frame from their own copy's world (OnUpdate overrides: SubGoalHospitalAttractiveness, SubGoalThermalComfort) are not sent, and neither is
    // SubGoalHygieneRating (no OnUpdate, but its _currentRating is recomputed from this copy's hygiene map on every map update; mirroring it
    // made a client's rating jump between the host's and its own, S31-B2). [IL] only.

    internal static class SubGoalFields
    {
        static readonly Dictionary<Type, string[]> Cache = new Dictionary<Type, string[]>();
        /// <summary>Sub-goals recomputed from this copy's own world by an event rather than an OnUpdate override: never mirrored.</summary>
        static readonly HashSet<Type> LocalOnly = new HashSet<Type> { typeof(SubGoalHygieneRating) };

        /// <summary>The counter fields mirrored for a sub-goal type (empty when its value is recomputed every frame).</summary>
        public static string[] Of(Type t)
        {
            string[] f;
            if (Cache.TryGetValue(t, out f)) return f;
            var names = new List<string>();
            MethodInfo upd = t.GetMethod("OnUpdate", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(float), typeof(float) }, null);
            if (!LocalOnly.Contains(t) && (upd == null || upd.DeclaringType == typeof(ObjectiveSubGoal)))
                for (Type c = t; c != null && c != typeof(LevelObjectiveSubGoal) && c != typeof(ObjectiveSubGoal) && c != typeof(object); c = c.BaseType)
                    foreach (FieldInfo fi in c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        if (fi.IsInitOnly || fi.IsLiteral || !FieldBlob.Supported(fi.FieldType)) continue;
                        if (fi.IsDefined(typeof(DontSaveAttribute), true)) continue;
                        if (!names.Contains(fi.Name)) names.Add(fi.Name);
                    }
            f = names.ToArray();
            Cache[t] = f;
            return f;
        }
    }

    public sealed partial class GameBridge
    {
        internal const string SubGoalDomain = "sgoal";

        sealed class HostSubGoals { public Objective Target; public string[] Types; public string[] Blobs; public float LookUntil; }
        readonly SentBook _sgSent = new SentBook();
        readonly Dictionary<string, HostSubGoals> _sgHost = new Dictionary<string, HostSubGoals>(StringComparer.Ordinal);
        float _sgNext;

        void SubGoalReset() { _sgSent.Clear(); _sgHost.Clear(); _sgNext = 0f; }

        IEnumerable<KeyValuePair<string, LevelObjective>> LiveObjectives()
        {
            var lsm = Game.Level == null ? null : Game.Level.LevelScriptManager;
            if (lsm == null) yield break;
            foreach (LevelObjective o in lsm.ActiveObjectives.Concat(lsm.StaffChallenges.Cast<LevelObjective>()).ToArray())
            {
                if (o == null || o.State != Objective.ObjectiveState.Active || o.SubGoals == null || o.SubGoals.Count == 0) continue;
                string k = ObjKey(o);
                if (k != null) yield return new KeyValuePair<string, LevelObjective>(k, o);
            }
        }

        /// <summary>Host every 2 s: send changed sub-goal counters. Client every 1 s: put the host's last values back.</summary>
        void SubGoalTick(float now)
        {
            if (now < _sgNext) return;
            try
            {
                if (Role == CoopRole.Host && SimGate.HostReports)
                {
                    _sgNext = now + 2f;
                    var live = new HashSet<string>();
                    foreach (var kv in LiveObjectives())
                    {
                        var w = new W().S(kv.Key).I(kv.Value.SubGoals.Count);
                        var sb = new System.Text.StringBuilder();
                        foreach (ObjectiveSubGoal sg in kv.Value.SubGoals)
                        {
                            string blob = sg == null ? "" : FieldBlob.Encode(sg, SubGoalFields.Of(sg.GetType()));
                            string type = sg == null ? "" : sg.GetType().Name;
                            w.S(type).S(blob); sb.Append(type).Append('\u0001').Append(blob).Append('\u0002');
                        }
                        // keyed by the objective object too: a later objective of the same key starts with a fresh send
                        string sk = kv.Key + "#" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(kv.Value);
                        live.Add(sk);
                        if (_sgSent.Changed(sk, sb.ToString())) SimGate.HostEmit(SubGoalDomain, kv.Key, w.ToArray());
                    }
                    _sgSent.Keep(live);
                }
                else if (Role == CoopRole.Client)
                {
                    _sgNext = now + 1f;
                    foreach (var kv in _sgHost.ToArray())
                    {
                        // sweep 9: the counters came before this copy's level script added the objective; look again for a while
                        if (kv.Value.Target == null && now < kv.Value.LookUntil) kv.Value.Target = FindObjective(kv.Key);
                        if (kv.Value.Target == null && now < kv.Value.LookUntil) continue;
                        if (kv.Value.Target == null || kv.Value.Target.State != Objective.ObjectiveState.Active) { _sgHost.Remove(kv.Key); continue; }
                        ApplySubGoals(kv.Value);
                    }
                }
            }
            catch (Exception ex) { Log.Error("SubGoalTick", ex); }
        }

        // sgoal: key, n, (sub-goal type name, FieldBlob)*n
        void ApplySubGoalDecision(byte[] payload)
        {
            var r = new R(payload);
            string key = r.S(); int n = r.I();
            var h = new HostSubGoals { Types = new string[n], Blobs = new string[n] };
            for (int i = 0; i < n; i++) { h.Types[i] = r.S(); h.Blobs[i] = r.S(); }
            h.Target = FindObjective(key);
            // Sweep 9: objectives are added by each copy's own level script, so the host's first counters can come before this copy
            // has the objective. Only changes are sent, so dropping them left the panel on this copy's own counts until the next
            // change on the host. Kept for 30 s and looked up again by the 1 s tick.
            if (h.Target == null) { h.LookUntil = UnityEngine.Time.realtimeSinceStartup + 30f; _sgHost[key] = h; Sim.Counters.Skipped(SubGoalDomain); return; }
            if (h.Target.State != Objective.ObjectiveState.Active) { _sgHost.Remove(key); Sim.Counters.Skipped(SubGoalDomain); return; }
            _sgHost[key] = h;
            if (ApplySubGoals(h) > 0) Sim.Counters.Applied(SubGoalDomain);
        }

        static readonly MethodInfo UpdateProgressM = HarmonyLib.AccessTools.Method(typeof(ObjectiveSubGoal), "UpdateProgress");   // protected

        int ApplySubGoals(HostSubGoals h)
        {
            var list = h.Target.SubGoals;
            if (list == null || list.Count != h.Types.Length) return 0;
            int changed = 0;
            for (int i = 0; i < list.Count; i++)
            {
                ObjectiveSubGoal sg = list[i];
                if (sg == null || sg.GetType().Name != h.Types[i] || string.IsNullOrEmpty(h.Blobs[i])) continue;
                if (FieldBlob.Apply(sg, h.Blobs[i]) == 0) continue;
                changed++;
                try { if (UpdateProgressM != null) UpdateProgressM.Invoke(sg, null); } catch (Exception ex) { Log.Error("sgoal UpdateProgress", ex); }
            }
            return changed;
        }
    }
}
