using System;
using System.Collections.Generic;
using System.Globalization;

namespace TwoPointCoop.Core
{
    // Game-free bookkeeping of the post-spawn follow-ups, the time tunnel era mirror and the challenge reward research picks
    // (src/Mod/Bridge/Sim/SimSpawnFollowups.cs). Tests: tests/SpawnFollowupsTest.cs.

    /// <summary>What a host arrival callback did to a new patient after CreatePatient (the "pspawn" decision's flags).</summary>
    [Flags]
    public enum SpawnFollowup
    {
        None = 0,
        /// <summary>AliensManager.SpawnAlienOnArrival: AliensManager.OnArrival (Add, AlienComponent.Setup).</summary>
        Alien = 1,
        /// <summary>AnachronisticManager.SpawnPatientOnArrival: AnachronisticManager.OnArrival (Add, era Setup).</summary>
        Anachronistic = 2,
        /// <summary>CharacterManager.TimePortalPatientSpawned: a PatientTimePortalComponent.</summary>
        TimePortal = 4,
    }

    /// <summary>Client: follow-ups per patient NetId. One is pending until its patient exists here (the decision can come before the
    /// patient: an entity frame or a late bind), then applied once per patient object. A patient recreated from the entity frames is a
    /// new object and is due again, but as a re-registration only (<see cref="IsRecreate"/>: the caller skips the one-time setup rolls
    /// and the owner's side effects, and can read the last state from <see cref="Previous"/>). Pending entries expire after
    /// <see cref="PendingTtl"/> seconds, applied ones once the patient has been gone for <see cref="GoneTtl"/> seconds.</summary>
    public sealed class FollowupBook
    {
        sealed class Entry { public byte[] Payload; public double Since; public object AppliedTo; public double GoneSince = -1; }
        readonly Dictionary<int, Entry> _e = new Dictionary<int, Entry>();
        public double PendingTtl = 120, GoneTtl = 30;
        public int Applied, Expired;

        public void Add(int id, byte[] payload, double now)
        {
            if (id <= 0) return;
            _e[id] = new Entry { Payload = payload, Since = now };
        }

        /// <summary>The ids worth a look this tick: not applied yet, or applied to another object than <paramref name="current"/> gives.</summary>
        public List<KeyValuePair<int, byte[]>> Due(Func<int, object> current, double now)
        {
            var due = new List<KeyValuePair<int, byte[]>>();
            var drop = new List<int>();
            foreach (var kv in _e)
            {
                Entry e = kv.Value;
                object cur = current(kv.Key);
                if (cur == null)
                {
                    if (e.AppliedTo == null) { if (now - e.Since > PendingTtl) drop.Add(kv.Key); continue; }
                    if (e.GoneSince < 0) e.GoneSince = now;
                    else if (now - e.GoneSince > GoneTtl) drop.Add(kv.Key);
                    continue;
                }
                e.GoneSince = -1;
                if (!ReferenceEquals(cur, e.AppliedTo)) due.Add(new KeyValuePair<int, byte[]>(kv.Key, e.Payload));
            }
            foreach (int id in drop) { if (_e[id].AppliedTo == null) Expired++; _e.Remove(id); }
            return due;
        }

        public void MarkApplied(int id, object to)
        {
            Entry e;
            if (_e.TryGetValue(id, out e)) { e.AppliedTo = to; e.GoneSince = -1; Applied++; }
        }

        /// <summary>The object the follow-up was last applied to (a recreated patient's old object), or null when never applied.</summary>
        public object Previous(int id) { Entry e; return _e.TryGetValue(id, out e) ? e.AppliedTo : null; }
        /// <summary>True when the follow-up already ran on another object of this NetId: <paramref name="to"/> is a recreation.</summary>
        public bool IsRecreate(int id, object to) { object prev = Previous(id); return prev != null && !ReferenceEquals(prev, to); }

        public bool IsAppliedTo(int id, object to) { Entry e; return _e.TryGetValue(id, out e) && e.AppliedTo != null && ReferenceEquals(e.AppliedTo, to); }
        public void Forget(int id) { _e.Remove(id); }
        public int PendingCount { get { int n = 0; foreach (var e in _e.Values) if (e.AppliedTo == null) n++; return n; } }
        public int Count { get { return _e.Count; } }
        public void Clear() { _e.Clear(); }
    }

    /// <summary>Time tunnel era (RoomTimeTunnelComponent._eraType, _eraSwitchTimer): what a client writes from the host's values.
    /// The timer runs down on every copy; only a change of era or of "switching or not" is sent, so the host's timer is the value
    /// at sending time.</summary>
    public static class TunnelMirror
    {
        /// <summary>The change key the host compares (the timer itself is not part of it).</summary>
        public static string Key(int era, float timer) { return era.ToString(CultureInfo.InvariantCulture) + (timer > 0f ? "s" : ""); }

        /// <returns>True when the local values must change (then <paramref name="era"/>, <paramref name="timer"/> are the new ones).</returns>
        public static bool Merge(int localEra, float localTimer, int hostEra, float hostTimer, out int era, out float timer)
        {
            era = localEra; timer = localTimer;
            bool hostSwitching = hostTimer > 0f, localSwitching = localTimer > 0f;
            if (hostEra != localEra) { era = hostEra; timer = hostSwitching ? hostTimer : 0f; return true; }
            if (hostSwitching == localSwitching) return false;
            timer = hostSwitching ? hostTimer : 0f;   // the host finished (or started) a switch to the same era
            return true;
        }
    }

    /// <summary>Client: the host's picks for random research point rewards (RewardResearchPoints without a project), oldest first,
    /// each tagged with the reward scope it was made in: the objective/challenge key whose rewards were being given, or a research
    /// completion / award scope; "" when the host had none. A reward here takes only a pick of its own scope, so a pick for an end this
    /// copy never replays (an objective not active here, a skipped chend) cannot shift every later reward. <see cref="Drop"/> ends a
    /// scope: its unused picks go. At most <see cref="Max"/> picks are kept (the oldest go first).</summary>
    public sealed class ResearchPicks
    {
        sealed class Pick { public string Scope, Project; public float Points; }
        readonly List<Pick> _q = new List<Pick>();
        public int Max = 16;
        public int Dropped;

        public void Add(string scope, string project, float points)
        {
            _q.Add(new Pick { Scope = scope ?? "", Project = project ?? "", Points = points });
            while (_q.Count > Max) { _q.RemoveAt(0); Dropped++; }
        }

        /// <summary>The oldest pick of <paramref name="scope"/> and the points the host gave it, or null when none is queued.</summary>
        public string Take(string scope, out float points)
        {
            points = 0f;
            scope = scope ?? "";
            for (int i = 0; i < _q.Count; i++)
            {
                if (_q[i].Scope != scope) continue;
                var p = _q[i];
                _q.RemoveAt(i);
                points = p.Points;
                return p.Project;
            }
            return null;
        }

        /// <summary>A scope ended (its replay ran or was skipped): its picks that were not taken are stale. Returns how many went.</summary>
        public int Drop(string scope)
        {
            scope = scope ?? "";
            int n = _q.RemoveAll(p => p.Scope == scope);
            Dropped += n;
            return n;
        }

        public int CountOf(string scope) { scope = scope ?? ""; int n = 0; foreach (var p in _q) if (p.Scope == scope) n++; return n; }
        public int Count { get { return _q.Count; } }
        public void Clear() { _q.Clear(); }
    }
}
