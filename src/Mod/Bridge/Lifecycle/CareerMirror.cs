using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TH20;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using UnityEngine;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Bridge
{
    // The host's metagame progress as the authority while connected (docs/LIFECYCLE.md, "Career and metagame"). The host reads its
    // Metagame (kudosh, silver unlock tokens = rooms/items/upgrades/customisation bought or researched, completed and available
    // research, each hospital's visible/unlocked/playable/played flags and stars) into a CareerState; the session sends it when it
    // changes. A client applies it to the Metagame its host level was loaded into, IN MEMORY ONLY:
    //  * the client's own career file is never written while this metagame is current (SavesBlocked: HostDataLoaded covers the metagame
    //    that played the host's level, after the session too), and leaving co-op quits to the menu without saving, so the career on disk
    //    is exactly what it was before joining;
    //  * a sandbox host's later unlocks (research completed, kudosh shop) arrive the same way.
    public sealed partial class GameBridge : ILifecycleBridge
    {
        static readonly Type[] TokenTypes =
        {
            typeof(RoomDefinition), typeof(RoomItemDefinition), typeof(RoomItemUpgradeDefinition), typeof(LevelConfig),
            typeof(CustomisationOption), typeof(WallVisualOverrideDefinition),
        };
        Dictionary<string, UnityEngine.Object> _assetCache;
        readonly HashSet<string> _assetMiss = new HashSet<string>(StringComparer.Ordinal);
        string _lastMetaSummary = "";
        int _unresolvedLogged;

        static string TokenName(object t)
        {
            if (t == null) return null;
            string n = Defs.Name(t);
            if (n.Length == 0) { var u = t as UnityEngine.Object; if (u != null && !string.IsNullOrEmpty(u.name)) n = u.name; }
            return n.Length == 0 ? null : t.GetType().Name + "|" + n;
        }

        object ResolveToken(string key)
        {
            int bar = key.IndexOf('|');
            if (bar <= 0) return null;
            string tn = key.Substring(0, bar), name = key.Substring(bar + 1);
            Type type = TokenTypes.FirstOrDefault(x => x.Name == tn);
            if (type == null) return null;
            if (typeof(UnityEngine.Object).IsAssignableFrom(type))
            {
                if (_assetCache == null) _assetCache = new Dictionary<string, UnityEngine.Object>(StringComparer.Ordinal);
                UnityEngine.Object o;
                if (_assetCache.TryGetValue(key, out o) && o != null) return o;
                if (_assetMiss.Contains(key)) return null;   // FindObjectsOfTypeAll is a full scan: an unknown token (UGC) is looked for once
                foreach (UnityEngine.Object c in Resources.FindObjectsOfTypeAll(type))
                    if (c != null && c.name == name) { _assetCache[key] = c; return c; }
                _assetMiss.Add(key);
                return null;
            }
            return Defs.Find(type, name);
        }

        /// <summary>Host: the current metagame as bytes (canonical order, so equal progress is equal bytes), or null with no metagame.</summary>
        public byte[] ReadMeta()
        {
            try
            {
                var app = Game.App; Metagame mg = app == null ? null : app.Metagame;
                if (mg == null) return null;
                var s = new CareerState { Sandbox = SandboxSaveManager.CurrentSettings != null, Silver = mg.TotalSilver(), SilverCumulative = mg.TotalSilverCumulative() };
                foreach (ISilverUnlockToken t in mg.SilverUnlockables) { string n = TokenName(t); if (n != null) s.Unlocks.Add(n); }
                foreach (ResearchProjectDefinition d in mg.CompletedResearchProjects) { string n = Defs.Name(d); if (n.Length > 0) s.Research.Add(n); }
                var avail = Refl.Get(mg, "_availableResearchProjects") as IDictionary;
                if (avail != null) foreach (object k in avail.Keys) { string n = Defs.Name(k); if (n.Length > 0) s.Available.Add(n); }
                var recs = Refl.Get(mg, "_hospitalRecordsByLevelID") as Dictionary<string, MetagameHospitalRecord>;
                if (recs != null)
                    foreach (var kv in recs)
                    {
                        MetagameHospitalRecord r = kv.Value; if (r == null) continue;
                        s.Hospitals.Add(new HospitalMark
                        {
                            Id = kv.Key, Visible = r.IsVisible(), Unlocked = r.IsUnlocked(), Playable = r.IsPlayable(), HasPlayed = r.HasPlayed(),
                            RemixBadge = r.HasRemixBadgeBeenAwarded(), Star1 = r.HasStarBeenAwarded(0), Star2 = r.HasStarBeenAwarded(1), Star3 = r.HasStarBeenAwarded(2),
                        });
                    }
                s.Unlocks.Sort(StringComparer.Ordinal); s.Research.Sort(StringComparer.Ordinal); s.Available.Sort(StringComparer.Ordinal);
                s.Hospitals.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
                return s.Encode();
            }
            catch (Exception ex) { Log.Error("ReadMeta", ex); return null; }
        }

        /// <summary>Client: make the metagame this copy loaded the host's level into equal to the host's progress. Never saved.</summary>
        public void ApplyMeta(byte[] meta)
        {
            if (Role != CoopRole.Client) return;
            var app = Game.App; Metagame mg = app == null ? null : app.Metagame;
            if (mg == null || _hostMetagame == null || !ReferenceEquals(mg, _hostMetagame)) return;   // only the metagame the host's level was loaded into
            CareerState s = CareerState.Decode(meta);
            if (s == null) { Log.Write("BRIDGE career: the host's progress did not decode"); return; }
            if (s.Sandbox != (SandboxSaveManager.CurrentSettings != null)) { Log.Write("BRIDGE career: host and this copy disagree on sandbox/career; progress not applied"); return; }
            var changes = new List<string>();
            ApplyDepth++;
            try
            {
                // kudosh: AwardSilver keeps the OnSilverAwarded event (menus), the cumulative total is set to the host's
                int diff = s.Silver - mg.TotalSilver();
                if (diff != 0) { mg.AwardSilver(diff); changes.Add("kudosh " + (diff > 0 ? "+" : "") + diff); }
                if (mg.TotalSilverCumulative() != s.SilverCumulative) Refl.Set(mg, "_totalSilverCumulative", s.SilverCumulative);

                // unlocks: the host's set, by name. Unlock through the game's own call (events refresh the menus, level progression
                // follows); a career client's extra unlocks are dropped from its in-memory list (host build requests decide anyway)
                var mine = new List<string>();
                foreach (ISilverUnlockToken t in mg.SilverUnlockables) { string n = TokenName(t); if (n != null) mine.Add(n); }
                int added = 0, unresolved = 0;
                foreach (string key in CareerState.Missing(s.Unlocks, mine))
                {
                    var u = ResolveToken(key) as ISilverUnlockable;
                    if (u == null) { unresolved++; continue; }
                    mg.UnlockItem(u, false, false); added++;
                }
                int removed = 0;
                if (!s.Sandbox)
                {
                    var drop = new HashSet<string>(CareerState.Missing(mine, s.Unlocks), StringComparer.Ordinal);
                    if (drop.Count > 0) removed = mg.SilverUnlockables.RemoveAll(t => { string n = TokenName(t); return n != null && drop.Contains(n); });
                }
                if (added > 0 || removed > 0) changes.Add("unlocks +" + added + (removed > 0 ? " -" + removed : ""));
                if (unresolved > 0 && _unresolvedLogged++ < 3) Log.Write("BRIDGE career: " + unresolved + " host unlock(s) have no counterpart here (UGC or another install); skipped");

                // research the host completed (S54-1: exactly the host's set, for this session only) or has available
                var avail = Refl.Get(mg, "_availableResearchProjects") as IDictionary;
                SyncCompletedResearch(mg, s.Research, avail, changes);
                int research = 0;
                if (avail != null)
                {
                    var have = new List<string>(); foreach (object k in avail.Keys) have.Add(Defs.Name(k));
                    foreach (string n in CareerState.Missing(s.Available, have))
                    {
                        var def = Defs.Find<ResearchProjectDefinition>(n);
                        if (def != null) { mg.UnlockResearchProject(def); research++; }
                    }
                }
                if (research > 0) changes.Add("research available +" + research);

                // hospitals: visible / unlocked / playable / played, stars. Only records this copy has.
                var recs = Refl.Get(mg, "_hospitalRecordsByLevelID") as Dictionary<string, MetagameHospitalRecord>;
                int marks = 0;
                if (recs != null)
                    foreach (HospitalMark h in s.Hospitals)
                    {
                        MetagameHospitalRecord r;
                        if (!recs.TryGetValue(h.Id, out r) || r == null) continue;
                        // the level being played: a star the host has and this copy lacks is awarded the game's way (what the Sim "star"
                        // decision does), not only flagged, so the star UI and level progression run here too. Writing the flag first
                        // made a later star decision see it as already awarded and skip it.
                        if (Game.Level != null && Game.Level.Config != null && Game.Level.Config.UniqueId == h.Id)
                        {
                            bool[] want = { h.Star1, h.Star2, h.Star3 };
                            for (int i = 0; i < 3; i++)
                                if (want[i] && !r.HasStarBeenAwarded(i))
                                {
                                    try { mg.AwardStar((MetagameHospitalRecord.StarIndex)i, Game.Level.Config, false); changes.Add("star " + i); }
                                    catch (Exception ex) { Log.Error("ApplyMeta star", ex); }
                                }
                        }
                        var cur = new HospitalMark { Id = h.Id, Visible = r.IsVisible(), Unlocked = r.IsUnlocked(), Playable = r.IsPlayable(), HasPlayed = r.HasPlayed(), RemixBadge = r.HasRemixBadgeBeenAwarded(), Star1 = r.HasStarBeenAwarded(0), Star2 = r.HasStarBeenAwarded(1), Star3 = r.HasStarBeenAwarded(2) };
                        if (cur.Equals(h)) continue;
                        Refl.Set(r, "_visible", h.Visible); Refl.Set(r, "_unlocked", h.Unlocked); Refl.Set(r, "_playable", h.Playable); Refl.Set(r, "_hasPlayed", h.HasPlayed);
                        // HasStarBeenAwarded / HasRemixBadgeBeenAwarded read the replay copies while this record is being replayed:
                        // write what they read, or the record never matches the host's and is rewritten on every update
                        bool replaying = Refl.Get(r, "_replaying") as bool? == true;
                        Refl.Set(r, replaying ? "_remixBadgeReplay" : "_remixBadgeAwarded", h.RemixBadge);
                        var stars = Refl.Get(r, replaying ? "_starsReplay" : "_stars") as bool[];
                        if (stars != null && stars.Length >= 3) { stars[0] = h.Star1; stars[1] = h.Star2; stars[2] = h.Star3; }
                        marks++;
                    }
                if (marks > 0) changes.Add(marks + " hospital record(s)");
                // S28-K2: AwardStar above runs UpdateLevelProgression, which queues "hospital unlocked/visible/playable" entries that
                // the next star popup (StarAwardNotificationUI) shows: stale ones from this mirror pass (the join-time catch-up).
                // Drop them, as the game's own debug AwardStar does.
                if (changes.Any(c => c.StartsWith("star ", StringComparison.Ordinal)))
                {
                    try { mg.GetAndClearNewlyVisibleLevels(); mg.GetAndClearNewlyUnlockedLevels(); mg.GetAndClearNewlyPlayableLevels(); }
                    catch (Exception ex) { Log.Error("ApplyMeta clear level unlocks", ex); }
                }
                try { mg.ClearUnsavedChangesFlags(); } catch (Exception) { }
            }
            catch (Exception ex) { Log.Error("ApplyMeta", ex); }
            finally { ApplyDepth--; }
            if (changes.Count > 0)
            {
                string line = "BRIDGE career: mirrored the host's progress in memory (" + s.Summary() + "): " + string.Join(", ", changes.ToArray());
                if (line != _lastMetaSummary) { _lastMetaSummary = line; Log.Write(line); }
            }
        }

        // S54-1: completed research is career data. Each copy built its level's projects from its own metagame when the level loaded
        // (ResearchManager.AddAllProjects: HasCompletedResearchProject -> SetComplete, else the career's points), so a client that had
        // researched more or less than the host had other cures and diagnoses (IllnessDefinition reads ResearchProject.IsComplete) and
        // qualifications (QualificationDefinition reads Metagame.HasCompletedResearchProject). Here both follow the host's set:
        //  * the metagame list: the host's missing ones added, this copy's extra ones removed (in memory only: this metagame is never
        //    saved, SavesBlocked, and "Keep playing solo" writes only an empty career slot), so a resync's reload builds the same;
        //  * the level's non-repeatable projects: the host's done ones SetComplete (no rewards: the host earned them in its career, and
        //    its unlocks come with the unlock mirror above), this copy's extra ones put back to 0 points (the host's "rpts" mirror then
        //    sends its real progress; the career's points entry is lowered too, or AddAllProjects on a reload would complete it again).
        // A project a host "research" decision completed here is never taken back (ResearchSync).
        readonly HashSet<string> _researchDecided = new HashSet<string>(StringComparer.Ordinal);
        // R60: level projects this mirror completed here (SetComplete, no rewards). The host's completion goes out both as its "research"
        // decision and in the next metagame message; when the message is applied first, the decision found the project complete and was
        // skipped, so this copy never got the completion's rewards, notification and objective event. Such a decision still replays.
        readonly HashSet<string> _researchMirrored = new HashSet<string>(StringComparer.Ordinal);
        Metagame _researchDecidedFor;

        /// <summary>Client: this project is complete here only because the career mirror completed it (no rewards given yet).</summary>
        internal bool ResearchMirroredHere(ResearchProjectDefinition d)
        {
            var app = Game.App; Metagame mg = app == null ? null : app.Metagame;
            if (!ReferenceEquals(mg, _researchDecidedFor)) return false;
            return _researchMirrored.Contains(Defs.Name(d));
        }

        /// <summary>Client: a host "research" decision completed this project here (ApplyResearchDecision).</summary>
        internal void ResearchDecidedHere(ResearchProjectDefinition d)
        {
            var app = Game.App; Metagame mg = app == null ? null : app.Metagame;
            if (!ReferenceEquals(mg, _researchDecidedFor)) { _researchDecided.Clear(); _researchMirrored.Clear(); _researchDecidedFor = mg; }
            string n = Defs.Name(d); if (n.Length > 0) { _researchDecided.Add(n); _researchMirrored.Remove(n); }
        }

        void SyncCompletedResearch(Metagame mg, List<string> host, IDictionary avail, List<string> changes)
        {
            if (!ReferenceEquals(mg, _researchDecidedFor)) { _researchDecided.Clear(); _researchMirrored.Clear(); _researchDecidedFor = mg; }
            int added = 0, removed = 0, done = 0, undone = 0;
            List<string> plus, minus;
            ResearchSync.Plan(host, mg.CompletedResearchProjects.Where(d => d != null).Select(d => Defs.Name(d)), _researchDecided, out plus, out minus);
            foreach (string n in plus)
            {
                var def = Defs.Find<ResearchProjectDefinition>(n);
                if (def != null && !mg.CompletedResearchProjects.Contains(def)) { mg.CompletedResearchProjects.Add(def); added++; }
            }
            if (minus.Count > 0)
            {
                var drop = new HashSet<string>(minus, StringComparer.Ordinal);
                removed = mg.CompletedResearchProjects.RemoveAll(d => d != null && drop.Contains(Defs.Name(d)));
            }

            var rm = Game.Level == null ? null : Game.Level.ResearchManager;
            var projects = rm == null ? null : Refl.Get(rm, "_projects") as Dictionary<ResearchProjectDefinition, ResearchProject>;
            if (projects != null)
            {
                var mine = new List<string>();
                foreach (var kv in projects)
                    if (kv.Key != null && kv.Value != null && !kv.Key.Repeatable && kv.Value.IsComplete()) mine.Add(Defs.Name(kv.Key));
                var hostSet = host.Where(n => { var d = Defs.Find<ResearchProjectDefinition>(n); return d != null && !d.Repeatable; });
                ResearchSync.Plan(hostSet, mine, _researchDecided, out plus, out minus);
                foreach (string n in plus)
                {
                    var def = Defs.Find<ResearchProjectDefinition>(n);
                    ResearchProject p = def == null ? null : rm.GetProject(def);
                    if (p == null || p.IsComplete()) continue;
                    while (p.Assigned.Count != 0) rm.RemoveResearchProject(p, p.Assigned[0]);   // as CompleteResearchProject does
                    p.SetComplete(); done++;
                    _researchMirrored.Add(n);
                }
                foreach (string n in minus)
                {
                    var def = Defs.Find<ResearchProjectDefinition>(n);
                    ResearchProject p = def == null ? null : rm.GetProject(def);
                    if (p == null || !p.IsComplete()) continue;
                    p.ResearchedPoints = 0f; undone++;
                    _researchMirrored.Remove(n);
                    if (avail != null && avail.Contains(def)) { object v = avail[def]; if (v is float && (float)v >= def.ResearchPoints * ResearchHold.Cap) avail[def] = 0f; }
                }
            }
            if (added > 0 || removed > 0) changes.Add("research done +" + added + (removed > 0 ? " -" + removed : ""));
            if (done > 0 || undone > 0) changes.Add("level research +" + done + (undone > 0 ? " -" + undone : ""));
        }
    }
}
