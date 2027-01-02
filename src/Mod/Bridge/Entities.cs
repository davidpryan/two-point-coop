using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using TH20;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using UnityEngine;
using NetEntityState = TwoPointCoop.Core.Net.EntityState;

namespace TwoPointCoop.Mod.Bridge
{
    public sealed partial class GameBridge
    {
        // ---- NetIds ---------------------------------------------------------------------------------------------
        // Rooms, room items, staff and patients get host-assigned NetIds. The host numbers them when it makes the snapshot
        // (HostNumber) and ships a BindManifest (NetId, kind, Entity.ID, definition, position) after the save bytes. The client
        // loads the same save and matches its own objects to the manifest (ClientBind): first by Entity.ID, which the game
        // serializes (Entity._ID and EntityManager._currentID are saved fields), then by kind + definition + nearest position.
        // Nothing is bound by list order, so lists that diverge cannot mismatch; leftovers are reported and resolved.
        // Later objects get their id from host messages (Args "room", "items", "staff", decisions). Cursor-preview items are
        // never numbered: nothing walks them (they are not in a FloorPlan).

        readonly ConditionalWeakTable<JobApplicant, string> _applicantKeys = new ConditionalWeakTable<JobApplicant, string>();
        int _applicantCounter;

        /// <summary>Raised on a client when binding found a difference it cannot repair (host objects missing here); the runner asks the host for a resync.</summary>
        public event Action<string> ResyncWanted;
        /// <summary>Client: ask the runner for a resync (ResyncWanted) for a reason other than binding.</summary>
        internal void WantResync(string why)
        {
            Log.Write("BRIDGE resync wanted: " + why);
            var h = ResyncWanted; if (h != null) h(why);
        }
        int _bindFailures;
        /// <summary>Summary of the last client bind, for logs and tests.</summary>
        public string LastBindSummary = "";

        /// <summary>Every synced object in the loaded level with what survives a save/load round trip.</summary>
        List<BindCandidate<Entity>> CollectSynced()
        {
            var list = new List<BindCandidate<Entity>>();
            var ws = Game.WorldState; var lv = Game.Level;
            if (ws != null)
                foreach (Room r in SyncedRooms(ws, lv))
                {
                    Vector3 rp = r.FloorPlan != null ? r.FloorPlan.GetAnchorWorldPos() : Vector3.zero;
                    list.Add(new BindCandidate<Entity> { Obj = r, Kind = "room", GameId = r.ID, Def = Defs.Name(r.Definition), X = rp.x, Y = rp.y, Z = rp.z });
                    if (r.FloorPlan != null)
                        foreach (RoomItem it in r.FloorPlan.Items.ToArray())
                        {
                            // Transient clutter (vomit, litter) is local sim (docs/BRIDGE.md, G1): each copy's janitors and loads decide which
                            // exist (a room in blueprint edit loses it on the joiner), so it never gets a NetId; the edit-room join log showed
                            // host item #215 Item_Vomit_1 "has no local match" and two pointless resyncs.
                            if (!SimItems.Persistent(it)) continue;
                            Vector3 p = it.WorldPosition;
                            list.Add(new BindCandidate<Entity> { Obj = it, Kind = "item", GameId = it.ID, Def = Defs.Name(it.Definition), X = p.x, Y = p.y, Z = p.z });
                        }
                }
            if (lv != null && lv.CharacterManager != null)
            {
                foreach (Staff s in lv.CharacterManager.StaffMembers.ToArray())
                {
                    if (IsUnhiredPickup(s)) continue;   // a new hire still on a cursor (or its leftover in a loaded save) is not a synced object yet
                    Vector3 p = s.Position; list.Add(new BindCandidate<Entity> { Obj = s, Kind = "staff", GameId = s.ID, Def = Defs.Name(s.Definition), X = p.x, Y = p.y, Z = p.z }); }
                foreach (Patient pt in lv.CharacterManager.Patients.ToArray())
                { Vector3 p = pt.Position; list.Add(new BindCandidate<Entity> { Obj = pt, Kind = "patient", GameId = pt.ID, Def = Defs.Name(pt.Definition), X = p.x, Y = p.y, Z = p.z }); }
            }
            return list;
        }

        object _numberedLevel;

        /// <summary>Host: manifest for the snapshot. Ids are stable for the whole session: an object keeps its NetId (and an applicant its
        /// key) across joins and resyncs, only new objects are numbered, and the epoch changes only when the level itself is replaced.
        /// Clients already in the game are therefore not affected by another player's join or a resync of someone else.</summary>
        internal BindManifest HostNumber()
        {
            object lv = Game.Level;
            if (Ids.Epoch == 0 || !ReferenceEquals(lv, _numberedLevel)) { if (Ids.Epoch != 0) ResetLevelState("the host's level was replaced"); Ids.NewEpoch(null); _numberedLevel = lv; }
            var m = new BindManifest { Epoch = Ids.Epoch };
            try
            {
                m.Entries.AddRange(NetBinder.HostSync(Ids, CollectSynced()));
                SimSpawned.Dirty = true;   // the joining/resynced copy gets the host's sim item definitions after the save (SimSpawned.cs)
                VipResend = true;   // S28-C3: and the "vip" binding of a visit already under way (SimChallenges.cs)
                KeyNewApplicants();
                foreach (StaffDefinition.Type t in StaffDefinition.AllTypes)
                {
                    JobApplicantPool pool = Game.Level.JobApplicantManager.GetJobApplicantPool(t);
                    for (int i = 0; i < pool.Applicants.Count; i++)
                    {
                        JobApplicant a = pool.Applicants[i];
                        ApplicantData d = null;
                        try { d = CaptureApplicant(a); } catch (Exception ex) { Log.Error("HostNumber: applicant data", ex); }
                        m.Applicants.Add(new BindApplicant { Type = t.ToString(), Index = i, Key = ApplicantKey(a) ?? "", Data = d });
                    }
                }
                m.Plots.AddRange(LocalPlots());
                if (Game.Level != null && Game.Level.Metagame != null) m.HostSilver = Game.Level.Metagame.TotalSilver();
                try
                {   // S38-J1: a room closed before the host's blueprint edit (the loading copy's load-time cancel opens it)
                    var bl = Game.Level == null ? null : Game.Level.BuildingLogic;
                    Room edited = bl != null && bl.CurrentState == BuildingLogic.State.EditRoomBlueprint ? EditSync.EditedRoom(bl) : null;
                    if (EditOpenState.ClosedBeforeEdit(edited)) { int rid = Ids.IdOf(edited); if (rid > 0) m.ClosedInEdit.Add(rid); }
                }
                catch (Exception ex) { Log.Error("HostNumber: rooms closed in edit", ex); }
                Log.Write("BRIDGE NetIds epoch " + Ids.Epoch + ": " + Ids.Count + " objects, " + m.Applicants.Count + " applicants (" + m.Applicants.Count(x => x.Data != null) + " with data), plots bought "
                    + PlotDiff.Owned(m.Plots) + " of " + m.Plots.Count + ", kudosh " + m.HostSilver + " (host, stable)");
            }
            catch (Exception ex) { Log.Error("HostNumber", ex); }
            return m;
        }

        /// <summary>Client, right after the host's save loaded: adopt the host's epoch and bind local objects to the host's NetIds.
        /// Differences are reported: client-only patients are destroyed, anything the host has and we lack asks for a resync.</summary>
        internal void ClientBind(BindManifest m)
        {
            ResetLevelState("bind");
            Ids.NewEpoch(m.Epoch);
            try
            {
                BindResult<Entity> res = NetBinder.Resolve(m, CollectSynced());
                foreach (var kv in res.Matched) Ids.Bind(kv.Key, kv.Value);
                string apps = KeyApplicantsFromManifest(m);
                string plots = SyncPlots(m);
                CloseRoomsClosedInEdit(m);
                LastBindSummary = res.Summary();
                Log.Write("BRIDGE NetIds epoch " + Ids.Epoch + ": " + LastBindSummary + "; " + apps + "; " + plots);
                if (res.Clean) { _bindFailures = 0; return; }
                foreach (BindEntry e in res.MissingLocal) Log.Write("BRIDGE bind: host " + e.Kind + " #" + e.NetId + " " + e.Def + " at " + e.X + "," + e.Z + " has no local match");
                int destroyed = 0;
                foreach (BindCandidate<Entity> c in res.Extra)
                {
                    Log.Write("BRIDGE bind: local " + c.Kind + " " + c.Def + " (game id " + c.GameId + ") at " + c.X + "," + c.Z + " is not on the host");
                    var pt = c.Obj as Patient;
                    if (pt != null && Game.Level != null) { ApplyDepth++; try { Game.Level.CharacterManager.DestroyCharacter(pt); destroyed++; } catch (Exception ex) { Log.Error("destroy extra patient", ex); } finally { ApplyDepth--; } }
                }
                bool unrepaired = res.MissingLocal.Count > 0 || res.Extra.Count > destroyed;
                if (!unrepaired) return;
                if (++_bindFailures > 2) { Log.Write("BRIDGE bind: still different after " + (_bindFailures - 1) + " resyncs; carrying on, the digest will show it"); return; }
                var h = ResyncWanted;
                if (h != null) h("bind: " + LastBindSummary);
            }
            catch (Exception ex) { Log.Error("ClientBind", ex); }
        }

        /// <summary>Client, after the bind (S38-J1): close the rooms the host had closed before its blueprint edit. The save holds them in
        /// the edit, and this copy's load-time cancel (BuildingLogic.LeaveCurrentState :378) opened them; the host reports them closed
        /// (slow.roomopen, EditOpenState.Reported), so each join or resync during such an edit differed, and the resync repeated it.</summary>
        void CloseRoomsClosedInEdit(BindManifest m)
        {
            foreach (int id in m.ClosedInEdit)
            {
                Room r = Find<Room>(id);
                if (r == null || !r.IsOpen) continue;
                ApplyDepth++;
                try { r.Close(); Log.Write("BRIDGE bind: room " + id + " closed (closed before the host's blueprint edit)"); }
                catch (Exception ex) { Log.Error("CloseRoomsClosedInEdit", ex); }
                finally { ApplyDepth--; }
            }
        }

        /// <summary>Host: key applicants that have none yet (the ones the level started with); existing keys are never changed.</summary>
        void KeyNewApplicants()
        {
            var jam = Game.Level == null ? null : Game.Level.JobApplicantManager;
            if (jam == null) return;
            foreach (StaffDefinition.Type t in StaffDefinition.AllTypes)
                foreach (JobApplicant a in jam.GetJobApplicantPool(t).Applicants)
                    if (ApplicantKey(a) == null) SetApplicantKey(a, NewApplicantKey());
        }

        string NewApplicantKey() { return "h" + Ids.Epoch + "." + (++_applicantCounter); }

        /// <summary>Client: key the loaded pools with the host's applicant keys. Matched by type + pool index when the data agrees,
        /// else by data anywhere in the pool (ApplicantMatcher, game-free). Host applicants this copy lacks are created from the
        /// manifest's data; local ones the host lacks are removed (nobody could hire them through the host). Then each pool is put
        /// in the host's order. Returns a summary for the bind log line.</summary>
        string KeyApplicantsFromManifest(BindManifest m)
        {
            var jam = Game.Level == null ? null : Game.Level.JobApplicantManager;
            if (jam == null) return "applicants: no JobApplicantManager";
            _goneApplicants.Clear();
            var local = new List<ApplicantCandidate<JobApplicant>>();
            foreach (StaffDefinition.Type t in StaffDefinition.AllTypes)
            {
                JobApplicantPool pool = jam.GetJobApplicantPool(t);
                for (int i = 0; i < pool.Applicants.Count; i++)
                {
                    string fp = "";
                    try { fp = CaptureApplicant(pool.Applicants[i]).Fingerprint(); } catch (Exception ex) { Log.Error("applicant fingerprint", ex); }
                    local.Add(new ApplicantCandidate<JobApplicant> { Obj = pool.Applicants[i], Type = t.ToString(), Index = i, Fingerprint = fp });
                }
            }
            ApplicantMatch<JobApplicant> res = ApplicantMatcher.Match(m.Applicants, local);
            foreach (var kv in res.Matched) SetApplicantKey(kv.Value, kv.Key.Key);
            int created = 0, removed = 0;
            ApplyDepth++;
            try
            {
                foreach (BindApplicant h in res.MissingLocal)
                {
                    if (h.Data == null) { Log.Write("BRIDGE bind: host applicant " + h.Key + " (" + h.Type + " #" + h.Index + ") is not here and the host sent no data"); continue; }
                    string why;
                    JobApplicant a = MakeApplicant(h.Data, h.Key, out why);
                    if (a != null) { created++; Log.Write("BRIDGE bind: host applicant " + h.Key + " (" + h.Type + " #" + h.Index + ") was not in the loaded pool; created " + h.Data); }
                    else Log.Write("BRIDGE bind: host applicant " + h.Key + " could not be created: " + why);
                }
                // Remove local-only applicants only when the host's manifest is whole (plots are written after the applicants, so an
                // old manifest or a host that failed half-way has none); otherwise keep them under a local fallback key.
                bool whole = m.Plots.Count > 0;
                foreach (ApplicantCandidate<JobApplicant> c in res.Extra)
                {
                    JobApplicantPool pool = jam.GetJobApplicantPool(c.Obj.Definition._type);
                    if (whole && pool.Applicants.Contains(c.Obj))
                    {
                        Log.Write("BRIDGE bind: local applicant " + c.Type + " #" + c.Index + " (" + c.Fingerprint + ") is not on the host; removed");
                        pool.RemoveApplicant(c.Obj); removed++;
                    }
                    else SetApplicantKey(c.Obj, "e" + Ids.Epoch + "." + c.Type + "." + c.Index);
                }
                // host order (JobApplicantPool.Update removes Applicants[0] on the host; the hire menu lists in pool order)
                var order = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (BindApplicant h in m.Applicants) if (!string.IsNullOrEmpty(h.Key)) order[h.Key] = h.Index;
                foreach (StaffDefinition.Type t in StaffDefinition.AllTypes)
                {
                    List<JobApplicant> list = jam.GetJobApplicantPool(t).Applicants;
                    var sorted = list.OrderBy(a => { int ix; string k = ApplicantKey(a); return k != null && order.TryGetValue(k, out ix) ? ix : int.MaxValue; }).ToList();
                    list.Clear(); list.AddRange(sorted);
                }
            }
            catch (Exception ex) { Log.Error("KeyApplicantsFromManifest", ex); }
            finally { ApplyDepth--; }
            return res.Summary(m.Applicants.Count) + (created + removed > 0 ? " (created " + created + ", removed " + removed + ")" : "");
        }

        /// <summary>Every hospital plot of the loaded level: ownership and build state.</summary>
        static List<BindPlot> LocalPlots()
        {
            var list = new List<BindPlot>();
            var ws = Game.WorldState; if (ws == null) return list;
            for (int i = 0; i < ws.HospitalPlots.Count; i++) list.Add(new BindPlot { Index = i, Bought = ws.HospitalPlots[i].Bought, Built = ws.HospitalPlots[i].Built });
            return list;
        }

        /// <summary>Client: make this copy's plot ownership the host's. Plot state is part of the level save (HospitalPlot._bought,
        /// _state, _hospitalMap are saved fields), so normally nothing differs; a plot the host owns and this copy does not is bought
        /// the way SandboxSettings.Apply does for "all plots" (SetBoughtNoBuild + WorldState.SetBoughtHospitalMap, no charge).
        /// Also matches the host's kudosh (the client's fresh sandbox metagame has none). Returns a summary for the bind line.</summary>
        string SyncPlots(BindManifest m)
        {
            var ws = Game.WorldState;
            if (ws == null) return "plots: no world";
            List<BindPlot> here = LocalPlots();
            if (m.Plots.Count == 0) return "plots here " + PlotDiff.Owned(here) + " (host sent none)";
            PlotDiff d = PlotDiff.Compare(m.Plots, here);
            int fixedN = 0;
            if (d.BuyHere.Count > 0)
            {
                ApplyDepth++;
                try
                {
                    foreach (int i in d.BuyHere)
                    {
                        if (i < 0 || i >= ws.HospitalPlots.Count) continue;
                        HospitalPlot p = ws.HospitalPlots[i];
                        p.SetBoughtNoBuild();
                        if (p.HospitalMap != null)
                        {
                            ws.SetBoughtHospitalMap(p.HospitalMap);
                            if (p.HospitalMap.HasMergedPlots) p.HospitalMap.RebuildWalls();
                        }
                        fixedN++;
                    }
                    ws.UpdateNavigation();
                }
                catch (Exception ex) { Log.Error("SyncPlots", ex); }
                finally { ApplyDepth--; }
            }
            foreach (int i in d.OnlyHere) Log.Write("BRIDGE bind: plot " + i + " is bought here and not on the host (left as is)");
            foreach (int i in d.BuildState) Log.Write("BRIDGE bind: plot " + i + " build state differs (host built=" + m.Plots.First(p => p.Index == i).Built + ")");
            string silver = "";
            var mg = Game.Level == null ? null : Game.Level.Metagame;
            if (m.HostSilver >= 0 && mg != null && _join != null && _join.Sandbox && ReferenceEquals(mg, _joinMetagame))
            {
                int diff = m.HostSilver - mg.TotalSilver();
                int had = mg.TotalSilver();
                if (diff != 0) mg.AwardSilver(diff);
                silver = ", kudosh " + had + " here before, " + (diff >= 0 ? "+" : "") + diff + ", now " + mg.TotalSilver() + " (host " + m.HostSilver + (mg.TotalSilver() == m.HostSilver ? ", equal" : ", NOT equal") + "; set to the host's, not added)";
            }
            return "plots bought host " + PlotDiff.Owned(m.Plots) + ", here " + PlotDiff.Owned(LocalPlots()) + (fixedN > 0 ? " (bought " + fixedN + " here)" : "") + silver;
        }

        internal void SetApplicantKey(JobApplicant a, string key) { _applicantKeys.Remove(a); _applicantKeys.Add(a, key); }
        /// <summary>Bot digest "applicants": every pool's applicant keys in pool order, "Doctor:h1.3,h1.5 Nurse:..." (a pool with no
        /// key-less applicant shows "?" for it). Host and client must agree once the host's adds and removes have arrived.</summary>
        internal static string ApplicantDigest()
        {
            var l = Game.Level; if (l == null || Instance == null) return "";
            var sb = new System.Text.StringBuilder();
            foreach (StaffDefinition.Type t in StaffDefinition.AllTypes)
            {
                var pool = l.JobApplicantManager.GetJobApplicantPool(t);
                if (pool == null) continue;
                sb.Append(sb.Length > 0 ? " " : "").Append(t).Append(':');
                sb.Append(string.Join(",", pool.Applicants.Select(a => Instance.ApplicantKey(a) ?? "?").ToArray()));
            }
            return sb.ToString();
        }

        internal string ApplicantKey(JobApplicant a) { string k; return a != null && _applicantKeys.TryGetValue(a, out k) ? k : null; }

        /// <summary>Client: applicants the host removed (ApplyApplicantRemove), kept briefly by key so a HireStaff that arrives after
        /// the removal (the host's pool lost the applicant before the hire was broadcast) still finds the same object.</summary>
        readonly Dictionary<string, JobApplicant> _goneApplicants = new Dictionary<string, JobApplicant>(StringComparer.Ordinal);

        /// <summary>Host: applicants the game's own expiry timer dropped a moment ago (S61-1). A client's hire or reject that crossed
        /// the drop on the wire is still honoured (Core ApplicantExpiry; TakeExpiredApplicant).</summary>
        internal readonly ApplicantExpiry<JobApplicant> ExpiredApplicants = new ApplicantExpiry<JobApplicant>();

        /// <summary>Host, RemoveApplicant postfix: the pool dropped <paramref name="a"/> outside a hire or a hire-menu reject (the expiry
        /// timer of JobApplicantPool.Update, or the host bot's reject).</summary>
        internal void NoteApplicantDropped(JobApplicant a)
        {
            string key = ApplicantKey(a);
            if (key == null) return;
            ExpiredApplicants.Note(key, a, Time.realtimeSinceStartup);
            Log.Write("BRIDGE applicant " + key + " (" + a.Definition._type + ") left the host's pool (expired)");
        }

        /// <summary>Host: the applicant a client's request names, if the host's pool dropped it within the window; null otherwise.</summary>
        internal JobApplicant TakeExpiredApplicant(string key) { return ExpiredApplicants.Take(key, Time.realtimeSinceStartup); }

        internal JobApplicant FindApplicant(string key)
        {
            var jam = Game.Level == null ? null : Game.Level.JobApplicantManager;
            if (jam == null || key == null) return null;
            foreach (StaffDefinition.Type t in StaffDefinition.AllTypes)
                foreach (JobApplicant a in jam.GetJobApplicantPool(t).Applicants) if (ApplicantKey(a) == key) return a;
            return null;
        }

        /// <summary>NetId of an object. The host numbers it on first sight; a client only knows what the host told it (0 = unknown).</summary>
        internal int Nid(Entity e)
        {
            if (e == null) return 0;
            int id = Ids.IdOf(e);
            if (id == 0 && Role == Core.Coop.Role.Host) { id = Ids.Assign(e); var room = e as Room; if (room != null) AnnounceRoomId(room, id); }   // src/Mod/Bridge/RoomIds.cs
            return id;
        }

        internal T Find<T>(string netId) where T : Entity { return Find<T>(Inv.I(netId)); }
        internal T Find<T>(int netId) where T : Entity { Entity e; return netId > 0 && Ids.TryGet(netId, out e) ? e as T : null; }

        internal void Forget(Room r)
        {
            if (r == null) return;
            Ids.Remove(r);
            if (r.FloorPlan != null) foreach (RoomItem it in r.FloorPlan.Items) Ids.Remove(it);
        }

        // ---- entities (staff and patients) ---------------------------------------------------------------------------

        // S33-8: one list reused every call (the host session copies each entry at once, CoopSession.Host EntitiesTick, and keeps
        // nothing of it); it keeps the size of the biggest frame so far
        readonly List<NetEntityState> _entityList = new List<NetEntityState>(64);

        public IList<NetEntityState> ReadEntities()
        {
            int fb = FrameBudget.Enter(FrameBudget.S.Entities);   // S35-F1
            try { return ReadEntitiesBody(); }
            finally { FrameBudget.Exit(fb); }
        }

        IList<NetEntityState> ReadEntitiesBody()
        {
            var list = _entityList;
            list.Clear();
            try
            {
                var cm = Game.Level == null ? null : Game.Level.CharacterManager;
                if (cm == null) return list;
                Staff held = HeldNewHire();   // host's new hire still on the cursor: not hired, not synced yet
                foreach (Staff s in cm.StaffMembers)
                {
                    if (ReferenceEquals(s, held)) continue;
                    int id = Nid(s); if (id == 0) continue;
                    var e = new NetEntityState(id, "staff");
                    Vector3 p = s.Position; e.X = p.x; e.Y = p.y; e.Z = p.z;
                    e.Moving = true;
                    e.Props["mode"] = ModeName(s.CurrentMode);
                    e.Props["def"] = Defs.Name(s.Definition);
                    SimProps(s, e.Props);
                    list.Add(e);
                }
                foreach (Patient pt in cm.Patients)
                {
                    int id = Nid(pt); if (id == 0) continue;
                    var e = new NetEntityState(id, "patient");
                    Vector3 p = pt.Position; e.X = p.x; e.Y = p.y; e.Z = p.z;
                    e.Moving = true;
                    e.Props["illness"] = Defs.Name(pt.Illness);
                    e.Props["def"] = Defs.Name(pt.Definition);
                    SimProps(pt, e.Props);
                    list.Add(e);
                }
                SimVisitorEntities(cm, list);   // VIPs the host numbered (Sim/SimChallenges.cs)
            }
            catch (Exception ex) { Log.Error("ReadEntities", ex); }
            return list;
        }

        /// <summary>Client: snap characters that drifted more than 4 m from the host's position, and create (up to 5 per call)
        /// patients the host has and we do not. Staff we do not have are only counted (hires arrive as actions).</summary>
        public void ApplyEntities(IList<NetEntityState> host)
        {
            int fb = FrameBudget.Enter(FrameBudget.S.Entities);   // S35-F1
            try { ApplyEntitiesBody(host); }
            finally { FrameBudget.Exit(fb); }
        }

        void ApplyEntitiesBody(IList<NetEntityState> host)
        {
            if (host == null || Role == Core.Coop.Role.Host || !InLevel) return;
            int snapped = 0, created = 0, missing = 0, held = 0;
            ApplyDepth++;
            try
            {
                var cm = Game.Level.CharacterManager;
                foreach (NetEntityState e in host)
                {
                    Character c = Find<Character>(e.NetId);
                    var pos = new Vector3(e.X, e.Y, e.Z);
                    if (c != null)
                    {
                        if (Sim.Departures.IsParked(e.NetId)) continue;   // left here first: hidden until the host's despawn
                        ApplySimProps(c, e.Props);
                        // never yank a character the local player is carrying (CursorStaffHeld drives its position every frame)
                        if (c is Staff && c.GetComponent<StaffPickedUpState>() != null) continue;
                        // a patient walking out, or inside a room (diagnosis, treatment, ward) on either copy: its own walk or interaction
                        // here is left alone; a snap twice a second fought it (S29-P2). It is snapped again once it is back in the corridor.
                        var pt = c as Patient;
                        if (pt != null && KeepLocalWalk(pt, pos, e.Props)) { held++; continue; }
                        // a staff member on a break, at a need, in an interaction or inside a room on either copy: the same (S31-A1)
                        var st = c as Staff;
                        if (st != null && KeepLocalStaff(st, pos, e.Props)) { held++; continue; }
                        // a character being torn down (despawn, walking out) has no transform left: skip it, not the rest of the list
                        // (PC run 0.14.27 coop-suite: one NullReferenceException in set_Position ended the whole apply)
                        try { if ((c.Position - pos).sqrMagnitude > 16f) { c.Position = pos; snapped++; } }
                        catch (NullReferenceException) { Log.Write("BRIDGE entities: skipped " + e.NetId + " (no transform: being removed)"); }
                        continue;
                    }
                    missing++;
                    if (Sim.Departures.IsTombstoned(e.NetId)) continue;   // a frame older than the host's despawn
                    if (e.Kind == "patient" && created < 5)
                    {
                        string ill, def;
                        e.Props.TryGetValue("illness", out ill); e.Props.TryGetValue("def", out def);
                        var illness = Defs.Find<IllnessDefinition>(ill);
                        if (illness == null) continue;
                        Patient p;
                        ReturningPatient back;
                        Sim.Returning.TryGetValue(e.NetId, out back);
                        object prevSeed = back != null ? RandSeed.Set(back.Seed) : null;   // the host's spawn seed: the same look again
                        PatientFactory++;
                        try { p = cm.CreatePatient(illness, pos, Defs.Find<PatientDefinition>(def), false, false, -1, ""); }
                        finally { PatientFactory--; if (back != null) RandSeed.Restore(prevSeed); }
                        if (p == null) continue;
                        Ids.Bind(e.NetId, p); created++;
                        if (back == null) { Sim.FrameMade.Add(e.NetId); continue; }
                        // a stream patient this copy released after parking it too long: it stays a stream patient (digest), same name
                        Sim.Returning.Remove(e.NetId);
                        if (back.Seed != null) Sim.SpawnSeeds[e.NetId] = back.Seed;
                        Log.Write("BRIDGE patient net=" + e.NetId + " back from the host's frames after parking: " + ForceIdentity(p, back.Sex, back.First, back.Last, back.User));
                    }
                }
            }
            catch (Exception ex) { Log.Error("ApplyEntities", ex); }
            finally { ApplyDepth--; }
            try { SimHostFrame(host); } catch (Exception ex) { Log.Error("SimHostFrame", ex); }
            // once per 10 s with totals (it was a line per entity frame, S23-G4); a frame that created characters is logged at once
            if (snapped + created > 0)
            {
                _snapFrames++; _snapTotal += snapped;
                float t = Time.realtimeSinceStartup;
                if (created > 0 || t >= _snapLogAt)
                {
                    Log.Write("BRIDGE ApplyEntities snapped=" + snapped + " created=" + created + " missing=" + missing + " not snapped (leaving, busy or in a room)=" + held + " (" + _snapFrames + " frame(s), " + _snapTotal + " snapped since the last line)");
                    _snapFrames = 0; _snapTotal = 0; _snapLogAt = t + 10f;
                }
            }
        }
        int _snapFrames, _snapTotal; float _snapLogAt;

        /// <summary>Client: a patient whose position is not snapped to the host's: leaving on either copy ("lv" from the host), or
        /// inside a room that is not the corridor (using one here, or standing in one here or at the host's position).</summary>
        bool KeepLocalWalk(Patient p, Vector3 hostPos, Dictionary<string, string> props)
        {
            try
            {
                string lv;
                if (p.IsLeavingHospital() || (props.TryGetValue("lv", out lv) && lv == "1")) return true;
                Room using_ = p.RoomUsing;
                if (using_ != null && using_.Definition != null && !using_.Definition.IsHospitalOrBay) return true;
                var ws = Game.Level == null ? null : Game.Level.WorldState;
                if (ws == null) return false;
                return ws.GetRoomAtWorldCoord(p.Position, false, true) != null || ws.GetRoomAtWorldCoord(hostPos, false, true) != null;
            }
            catch (Exception) { return false; }   // no transform (being removed): the snap below skips it too
        }

        // ---- host-only randomness: decisions ---------------------------------------------------------------------------

        readonly Dictionary<string, int> _occ = new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>Host: report one random outcome to the session (DecisionSink). Occurrence counts per (domain, subject).</summary>
        internal void Decide(string domain, string subject, byte[] payload)
        {
            var sink = DecisionSink;
            if (sink == null) return;
            string key = domain + "\u0001" + subject;
            int n; _occ.TryGetValue(key, out n); _occ[key] = n + 1;
            try { sink(domain, subject, n, payload); } catch (Exception ex) { Log.Error("DecisionSink", ex); }
        }

        public void ApplyDecision(string domain, string subject, int occurrence, byte[] payload)
        {
            int fb = FrameBudget.Enter(FrameBudget.S.Decide);   // S35-F1
            try { FrameBudget.NoteDecision(domain); ApplyDecisionBody(domain, subject, occurrence, payload); }
            finally { FrameBudget.Exit(fb); }
        }

        void ApplyDecisionBody(string domain, string subject, int occurrence, byte[] payload)
        {
            if (Role == Core.Coop.Role.Host || !InLevel) return;
            ApplyDepth++;
            try
            {
                switch (domain)
                {
                    case "patient": ApplyPatientDecision(payload); break;
                    case "despawn": ApplyDespawnDecision(payload); break;
                    case "applicant": ApplyApplicantDecision(payload); break;
                    case "applicant.remove": ApplyApplicantRemove(payload); break;
                    case "challenge": ApplyChallengeDecision(subject, payload); break;
                    default: if (!ApplyStaffDecision(domain, payload) && !ApplySimDecision(domain, subject, payload) && !ApplyOrderDecision(domain, subject, payload)) Log.Write("BRIDGE ApplyDecision: unknown domain " + domain); break;
                }
            }
            catch (Exception ex) { Log.Error("ApplyDecision " + domain + "/" + subject + "#" + occurrence, ex); }
            finally { ApplyDepth--; }
        }

        /// <summary>UnityEngine.Random state the host captured just before the creation now being reported (patient/applicant).</summary>
        internal static byte[] PendingSeed;

        /// <summary>>0 while this client itself makes a host patient (spawn decision, entity frame). Any other patient creation on a
        /// client is blocked, also inside the replay of an action or decision (a challenge or plot objective the replay starts must not
        /// spawn patients of its own next to the host's, which arrive as patient decisions).</summary>
        internal static int PatientFactory;
        internal static bool ClientNoPatients { get { return IsClient && PatientFactory == 0; } }

        static byte[] TakeSeed() { byte[] s = PendingSeed; PendingSeed = null; return s ?? new byte[0]; }

        // patient: netId, illness, patientDef, pos, ambulanceId, emergencyId, navDisabled, delayedVisual, then the identity:
        // sex, first/last name term, user name, host character id, random-state seed
        internal void EmitPatient(Patient p, int ambulanceId, string emergencyId, bool nav, bool delayed)
        {
            int id = Nid(p); if (id == 0) return;
            CharacterName n = p.CharacterName;
            byte[] pl = new W().I(id).S(Defs.Name(p.Illness)).S(Defs.Name(p.Definition)).V3(p.Position).I(ambulanceId).S(emergencyId).B(nav).B(delayed)
                .I((int)p.Gender).S(n.FirstName.Term ?? "").S(n.LastName.Term ?? "").S(n.GetUserSpecifiedName() ?? "").I(p.ID).Bytes(TakeSeed()).ToArray();
            Log.Write("BRIDGE patient emit net=" + id + " charId=" + p.ID + " name=" + p.Name + " sex=" + p.Gender + " illness=" + Defs.Name(p.Illness));
            Decide("patient", Defs.Name(p.Illness), pl);
        }

        /// <summary>Make a client patient the host's: sex cannot change after the visuals exist (logged), the name is overwritten.</summary>
        static string ForceIdentity(Patient p, int sex, string first, string last, string user)
        {
            var notes = new List<string>();
            if ((int)p.Gender != sex) notes.Add("sex differs (host " + (Character.Sex)sex + ", here " + p.Gender + "; body not rebuilt)");
            CharacterName cur = p.CharacterName;
            if ((cur.FirstName.Term ?? "") != first || (cur.LastName.Term ?? "") != last || (cur.GetUserSpecifiedName() ?? "") != user)
            {
                var name = new CharacterName { FirstName = new LocalisedString(first), LastName = new LocalisedString(last) };
                if (!string.IsNullOrEmpty(user)) name.SetUserSpecifiedName(user);
                Refl.Set(p, "_name", name);
                notes.Add("name forced");
            }
            return notes.Count == 0 ? "identity matched" : string.Join("; ", notes.ToArray());
        }

        void ApplyPatientDecision(byte[] payload)
        {
            var r = new R(payload);
            int id = r.I(); string ill = r.S(), def = r.S(); Vector3 pos = r.V3(); int amb = r.I(); string emerg = r.S(); bool nav = r.B(), delayed = r.B();
            var illness = Defs.Find<IllnessDefinition>(ill);
            if (illness == null) { Log.Write("BRIDGE patient decision: unknown illness " + ill); return; }
            int sex = -1, hostCharId = 0; string first = null, last = null, user = null; byte[] seed = null;
            if (r.More) { sex = r.I(); first = r.S(); last = r.S(); user = r.S(); hostCharId = r.I(); seed = r.Bytes(); }
            Sim.FrameMade.Remove(id);   // from now on it is part of the stream (counted in the digest)
            Patient existing = Find<Patient>(id);
            if (existing != null)   // already created (ApplyEntities) or duplicate: still make it the host's patient
            {
                if (sex >= 0) Log.Write("BRIDGE patient net=" + id + " (made by entity frame) " + ForceIdentity(existing, sex, first, last, user) + " name=" + existing.Name);
                return;
            }
            object prev = RandSeed.Set(seed);
            Patient p;
            PatientFactory++;
            try { p = Game.Level.CharacterManager.CreatePatient(illness, pos, Defs.Find<PatientDefinition>(def), nav, delayed, amb, emerg ?? ""); }
            finally { PatientFactory--; RandSeed.Restore(prev); }
            if (p == null) return;
            Ids.Bind(id, p);
            if (seed != null && seed.Length > 0) Sim.SpawnSeeds[id] = seed;   // kept until its despawn: see ReleaseParked
            if (sex >= 0)
                Log.Write("BRIDGE patient net=" + id + " seeded=" + (prev != null) + " " + ForceIdentity(p, sex, first, last, user) + " name=" + p.Name + " charId here " + p.ID + " (host " + hostCharId + "; game counters differ by design)");
        }

        // S23-G1: staff (and any other character) NetIds were never released: fired or resigned staff walk out and are destroyed on
        // each copy on its own (no despawn decision), so their bindings piled up for the whole session. Every 30 s, forget characters
        // the game destroyed, but only once they were seen destroyed on two passes in a row (so a decision or key computed around the
        // destroy still finds the id), never a parked patient (hidden, not destroyed) and never a staff member a live staff challenge
        // or resignation threat still names (its key carries the staff id: ObjKey, Sim/SimProgress.cs).
        float _nextIdPrune;
        HashSet<int> _idPruneCandidates = new HashSet<int>();

        internal void PruneIdsTick()
        {
            float now = Time.realtimeSinceStartup;
            if (_nextIdPrune == 0f) _nextIdPrune = now + 7f;   // S33-5: off the 10 s item/research ticks
            if (now < _nextIdPrune) return;
            _nextIdPrune = now + 30f;
            if (Role == Core.Coop.Role.Solo || !InLevel) { _idPruneCandidates.Clear(); return; }
            try
            {
                var keep = new HashSet<Entity>();
                foreach (var c in Sim.Parked.Values) if (c != null) keep.Add(c);
                var lsm = Game.Level.LevelScriptManager;
                if (lsm != null)
                {
                    foreach (var sc in lsm.StaffChallenges) if (sc != null && sc.Staff != null) keep.Add(sc.Staff);
                    foreach (LevelObjective o in lsm.ActiveObjectives) { var rs = o as StaffChallengeResignation; if (rs != null && rs.Staff != null) keep.Add(rs.Staff); }
                }
                // S33-6: one walk of the table (was a sorted copy from Ids.All() plus a second pass): note each destroyed character,
                // release the ones already noted on the last pass
                var now2 = new HashSet<int>();
                var prev = _idPruneCandidates;
                var gone = Ids.Prune((id, e) =>
                {
                    var ch = e as Character;
                    if (ch == null || keep.Contains(ch) || !ch.HasBeenDestroyed()) return false;
                    now2.Add(id);
                    return prev.Contains(id);
                });
                foreach (int id in gone) now2.Remove(id);
                _idPruneCandidates = now2;
                if (gone.Count > 0) Log.Write("BRIDGE ids: released " + gone.Count + " destroyed character id(s); " + Ids.Count + " bound");
            }
            catch (Exception ex) { Log.Error("PruneIdsTick", ex); }
        }

        // S23-G6: Enum.ToString allocates (and reflects) per staff member per entity frame; the names are cached
        static readonly Dictionary<int, string> ModeNames = new Dictionary<int, string>();
        static string ModeName(Staff.Mode m)
        {
            string n;
            if (!ModeNames.TryGetValue((int)m, out n)) { n = m.ToString(); ModeNames[(int)m] = n; }
            return n;
        }

        // despawn: kind, netId
        internal void EmitDespawn(Character c)
        {
            int id = Ids.IdOf(c); if (id == 0) return;
            Decide("despawn", c is Patient ? "patient" : c is Staff ? "staff" : "other", new W().I(id).ToArray());
            Ids.Remove(c);
        }

        void ApplyDespawnDecision(byte[] payload)
        {
            int id = new R(payload).I();
            SimDespawned(id);   // never parked again, never recreated by a late entity frame
            Character c = Find<Character>(id);
            if (c == null) return;
            Ids.Remove(id);
            Game.Level.CharacterManager.DestroyCharacter(c);
        }

        /// <summary>The host's applicant as game-free data (what EmitApplicant, the manifest and HireStaff carry).</summary>
        internal static ApplicantData CaptureApplicant(JobApplicant a)
        {
            var d = new ApplicantData { Def = Defs.Name(a.Definition), Sex = (int)a.Sex, Rank = a.Rank, Happiness = a.Happiness, Experience = a.Experience };
            d.FeePct = (float)Refl.Get(a, "_recruitmentFeePercentage");
            CharacterName n = a.Name;   // a struct
            d.First = n.FirstName.Term ?? "";
            d.Last = n.LastName.Term ?? "";
            d.User = n.GetUserSpecifiedName() ?? "";
            if (a.Traits != null)
            {
                d.Flavour = (string)Refl.Get(a.Traits, "_flavourTraits") ?? "";
                var traits = (List<CharacterTraitDefinition>)Refl.Get(a.Traits, "_traits");
                if (traits != null) foreach (var t in traits) d.Traits.Add(Defs.Name(t));
            }
            if (a.Qualifications != null)
                foreach (QualificationSlot q in a.Qualifications)
                    d.Quals.Add(new ApplicantData.Qual { Def = Defs.Name(q.Definition), Complete = q.IsComplete(), Points = q.TrainingPoints });
            return d;
        }

        /// <summary>Client: put the host's applicant in this copy's pool under its key. The pool's own AddApplicant makes it (random),
        /// then every field the hire menu shows or the Staff inherits is overwritten with the host's values, and the looks are rolled
        /// again for the host's sex (JobApplicant.SetupVisuals) so the body matches. Caller holds the apply flag.</summary>
        JobApplicant MakeApplicant(ApplicantData d, string key, out string why, byte[] seed = null)
        {
            why = null;
            var staffDef = Defs.Find<StaffDefinition>(d.Def);
            if (staffDef == null) { why = "unknown staff definition " + d.Def; return null; }
            var traits = new List<CharacterTraitDefinition>();
            foreach (string tn in d.Traits) { var t = Defs.Find<CharacterTraitDefinition>(tn); if (t != null) traits.Add(t); else Log.Write("BRIDGE applicant " + key + ": unknown trait " + tn + " (skipped)"); }
            var quals = new List<QualificationSlot>();
            foreach (ApplicantData.Qual q in d.Quals)
            {
                var qd = Defs.Find<QualificationDefinition>(q.Def);
                if (qd == null) { Log.Write("BRIDGE applicant " + key + ": unknown qualification " + q.Def + " (skipped)"); continue; }
                var slot = new QualificationSlot(qd, q.Complete); Refl.SetProp(slot, "TrainingPoints", q.Points); quals.Add(slot);
            }

            var jam = Game.Level.JobApplicantManager;
            JobApplicantPool pool = jam.GetJobApplicantPool(staffDef._type);
            var cfg = Refl.Get(jam, "_config");
            float[] fees = (float[])Refl.Get(cfg, "RecruitmentFeePercentage");
            int before = pool.Applicants.Count;
            ApplyDepth++;
            object prevSeed = RandSeed.Set(seed);   // same rolls as the host's AddApplicant: looks included
            try { pool.AddApplicant(fees, (WeightedList<QualificationDefinition>)Refl.Get(jam, "_qualifications"), (CharacterTraitsManager)Refl.Get(jam, "_characterTraitsManager"), Game.Level.Metagame, Game.Level); }
            finally { RandSeed.Restore(prevSeed); ApplyDepth--; }
            if (pool.Applicants.Count <= before) { why = "the pool did not add an applicant"; return null; }
            JobApplicant a = pool.Applicants[pool.Applicants.Count - 1];
            Character.Sex rolled = a.Sex;
            Refl.SetProp(a, "Sex", (Character.Sex)d.Sex);
            Refl.SetProp(a, "Rank", d.Rank);
            Refl.SetProp(a, "Happiness", d.Happiness);
            Refl.SetProp(a, "Experience", d.Experience);
            Refl.Set(a, "_recruitmentFeePercentage", d.FeePct);
            var name = new CharacterName { FirstName = new LocalisedString(d.First), LastName = new LocalisedString(d.Last) };
            if (!string.IsNullOrEmpty(d.User)) name.SetUserSpecifiedName(d.User);
            Refl.SetProp(a, "Name", name);
            Refl.SetProp(a, "Traits", new CharacterTraits(traits, d.Flavour));
            Refl.SetProp(a, "Qualifications", quals);
            if (rolled != (Character.Sex)d.Sex)
            {
                try { Refl.Call(a, "SetupVisuals", staffDef); }
                catch (Exception ex) { Log.Error("applicant visuals", ex); }
            }
            SetApplicantKey(a, key);
            _goneApplicants.Remove(key);
            return a;
        }

        // applicant: key, ApplicantData (see NetBind.cs)
        internal void EmitApplicant(JobApplicantPool pool, JobApplicant a)
        {
            string key = NewApplicantKey();
            SetApplicantKey(a, key);
            Decide("applicant", Defs.Name(a.Definition), new W().S(key).Bytes(CaptureApplicant(a).Encode()).Bytes(TakeSeed()).ToArray());
        }

        void ApplyApplicantDecision(byte[] payload)
        {
            var r = new R(payload);
            string key = r.S();
            ApplicantData d = ApplicantData.Decode(r.Bytes());
            byte[] seed = r.More ? r.Bytes() : null;
            if (FindApplicant(key) != null) return;
            string why;
            if (MakeApplicant(d, key, out why, seed) == null) Log.Write("BRIDGE applicant " + key + " not created: " + why);
        }

        internal void EmitApplicantRemoved(JobApplicant a)
        {
            string key = ApplicantKey(a); if (key == null) return;
            Decide("applicant.remove", "all", new W().S(key).ToArray());
        }

        void ApplyApplicantRemove(byte[] payload)
        {
            string key = new R(payload).S();
            JobApplicant a = FindApplicant(key);
            if (a == null) return;
            if (_goneApplicants.Count >= 64) _goneApplicants.Clear();
            _goneApplicants[key] = a;
            foreach (StaffDefinition.Type t in StaffDefinition.AllTypes)
            {
                var pool = Game.Level.JobApplicantManager.GetJobApplicantPool(t);
                if (pool.Applicants.Contains(a)) { pool.RemoveApplicant(a); return; }
            }
        }

        /// <summary>Client, HireStaff replay: the host's applicant by key. In the pool; or removed a moment ago by an
        /// applicant.remove decision that overtook the hire; or rebuilt from the data the host put in the action's Blob.</summary>
        JobApplicant ResolveHireApplicant(PlayerAction a, out string how)
        {
            string key = a.Get("applicant");
            how = "pool";
            JobApplicant app = FindApplicant(key);
            if (app != null) return app;
            if (key.Length > 0 && _goneApplicants.TryGetValue(key, out app)) { _goneApplicants.Remove(key); how = "recently removed by the host"; return app; }
            if (a.Blob == null || a.Blob.Length == 0) { how = "not here and the host sent no applicant data"; return null; }
            ApplicantData d;
            try { d = ApplicantData.Decode(a.Blob); }
            catch (Exception ex) { how = "bad applicant data: " + ex.Message; return null; }
            string why;
            app = MakeApplicant(d, key, out why);
            how = app != null ? "created from the host's data (" + d + ")" : "could not be created: " + why;
            return app;
        }

        // challenge: config name (CreateNewChallenge) or active challenge type name (ChallengeSchedule.Play)
        // (config: config name, then the host's UnityEngine.Random state; sched: see Sim/SimChallenges.cs EmitSchedulePlay)
        // (then the instance tag when another challenge of that config was live: SimChallenges.cs ChallengeInstanceTag)
        internal void EmitChallenge(string kind, string name, Challenge made)
        {
            byte[] seed = TakeChallengeSeed();
            Decide("challenge", kind, new W().S(name).Bytes(seed).S(ChallengeInstanceTag(made)).ToArray());
        }

        void ApplyChallengeDecision(string subject, byte[] payload)
        {
            var r = new R(payload);
            string name = r.S();
            if (subject == "sched") { string sched = r.S(); byte[] ss = r.More ? r.Bytes() : null; ApplySchedulePlay(name, sched, ss, r.More ? r.S() : null); return; }
            if (subject != "config") { Log.Write("BRIDGE challenge decision (not replayed): " + subject + " " + name); return; }
            var cfg = Defs.Find<ChallengeConfig>(name);
            if (cfg == null) { Log.Write("BRIDGE challenge: unknown config " + name); return; }
            byte[] seed = r.More ? r.Bytes() : null; string tag = r.More ? r.S() : null;
            object prev = RandSeed.Set(seed);   // the challenge's constructor rolls (an emergency's patient count...)
            try { Game.Level.ChallengeManager.CreateNewChallenge(cfg); }
            finally { RandSeed.Restore(prev); }
            if (!string.IsNullOrEmpty(tag)) SetChallengeInstance(NewestManagedChallenge(), tag);
        }
    }
}
