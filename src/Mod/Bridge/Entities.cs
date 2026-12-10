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
        int _bindFailures;
        /// <summary>Summary of the last client bind, for logs and tests.</summary>
        public string LastBindSummary = "";

        /// <summary>Every synced object in the loaded level with what survives a save/load round trip.</summary>
        List<BindCandidate<Entity>> CollectSynced()
        {
            var list = new List<BindCandidate<Entity>>();
            var ws = Game.WorldState; var lv = Game.Level;
            if (ws != null)
                foreach (Room r in ws.AllRooms.ToArray())
                {
                    Vector3 rp = r.FloorPlan != null ? r.FloorPlan.GetAnchorWorldPos() : Vector3.zero;
                    list.Add(new BindCandidate<Entity> { Obj = r, Kind = "room", GameId = r.ID, Def = Defs.Name(r.Definition), X = rp.x, Y = rp.y, Z = rp.z });
                    if (r.FloorPlan != null)
                        foreach (RoomItem it in r.FloorPlan.Items.ToArray())
                        {
                            Vector3 p = it.WorldPosition;
                            list.Add(new BindCandidate<Entity> { Obj = it, Kind = "item", GameId = it.ID, Def = Defs.Name(it.Definition), X = p.x, Y = p.y, Z = p.z });
                        }
                }
            if (lv != null && lv.CharacterManager != null)
            {
                foreach (Staff s in lv.CharacterManager.StaffMembers.ToArray())
                { Vector3 p = s.Position; list.Add(new BindCandidate<Entity> { Obj = s, Kind = "staff", GameId = s.ID, Def = Defs.Name(s.Definition), X = p.x, Y = p.y, Z = p.z }); }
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
            if (Ids.Epoch == 0 || !ReferenceEquals(lv, _numberedLevel)) { Ids.NewEpoch(null); _numberedLevel = lv; }
            var m = new BindManifest { Epoch = Ids.Epoch };
            try
            {
                m.Entries.AddRange(NetBinder.HostSync(Ids, CollectSynced()));
                KeyNewApplicants();
                foreach (StaffDefinition.Type t in StaffDefinition.AllTypes)
                {
                    JobApplicantPool pool = Game.Level.JobApplicantManager.GetJobApplicantPool(t);
                    for (int i = 0; i < pool.Applicants.Count; i++) m.Applicants.Add(new BindApplicant { Type = t.ToString(), Index = i, Key = ApplicantKey(pool.Applicants[i]) ?? "" });
                }
                Log.Write("BRIDGE NetIds epoch " + Ids.Epoch + ": " + Ids.Count + " objects, " + m.Applicants.Count + " applicants (host, stable)");
            }
            catch (Exception ex) { Log.Error("HostNumber", ex); }
            return m;
        }

        /// <summary>Client, right after the host's save loaded: adopt the host's epoch and bind local objects to the host's NetIds.
        /// Differences are reported: client-only patients are destroyed, anything the host has and we lack asks for a resync.</summary>
        internal void ClientBind(BindManifest m)
        {
            Ids.NewEpoch(m.Epoch);
            try
            {
                BindResult<Entity> res = NetBinder.Resolve(m, CollectSynced());
                foreach (var kv in res.Matched) Ids.Bind(kv.Key, kv.Value);
                KeyApplicantsFromManifest(m);
                LastBindSummary = res.Summary();
                Log.Write("BRIDGE NetIds epoch " + Ids.Epoch + ": " + LastBindSummary);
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

        /// <summary>Client: take the host's applicant keys (type + pool index in the loaded save); any applicant the manifest lacks gets a local fallback key.</summary>
        void KeyApplicantsFromManifest(BindManifest m)
        {
            var jam = Game.Level == null ? null : Game.Level.JobApplicantManager;
            if (jam == null) return;
            foreach (StaffDefinition.Type t in StaffDefinition.AllTypes)
            {
                JobApplicantPool pool = jam.GetJobApplicantPool(t);
                string ts = t.ToString();
                for (int i = 0; i < pool.Applicants.Count; i++)
                {
                    BindApplicant ba = m.Applicants.FirstOrDefault(x => x.Index == i && x.Type == ts && x.Key.Length > 0);
                    SetApplicantKey(pool.Applicants[i], ba != null ? ba.Key : "e" + Ids.Epoch + "." + ts + "." + i);
                }
            }
        }

        internal void SetApplicantKey(JobApplicant a, string key) { _applicantKeys.Remove(a); _applicantKeys.Add(a, key); }
        internal string ApplicantKey(JobApplicant a) { string k; return a != null && _applicantKeys.TryGetValue(a, out k) ? k : null; }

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
            if (id == 0 && Role == Core.Coop.Role.Host) id = Ids.Assign(e);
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

        public IList<NetEntityState> ReadEntities()
        {
            var list = new List<NetEntityState>();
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
                    e.Props["mode"] = s.CurrentMode.ToString();
                    e.Props["def"] = Defs.Name(s.Definition);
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
                    list.Add(e);
                }
            }
            catch (Exception ex) { Log.Error("ReadEntities", ex); }
            return list;
        }

        /// <summary>Client: snap characters that drifted more than 4 m from the host's position, and create (up to 5 per call)
        /// patients the host has and we do not. Staff we do not have are only counted (hires arrive as actions).</summary>
        public void ApplyEntities(IList<NetEntityState> host)
        {
            if (host == null || Role == Core.Coop.Role.Host || !InLevel) return;
            int snapped = 0, created = 0, missing = 0;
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
                        // never yank a character the local player is carrying (CursorStaffHeld drives its position every frame)
                        if (c is Staff && c.GetComponent<StaffPickedUpState>() != null) continue;
                        if ((c.Position - pos).sqrMagnitude > 16f) { c.Position = pos; snapped++; }
                        continue;
                    }
                    missing++;
                    if (e.Kind == "patient" && created < 5)
                    {
                        string ill, def;
                        e.Props.TryGetValue("illness", out ill); e.Props.TryGetValue("def", out def);
                        var illness = Defs.Find<IllnessDefinition>(ill);
                        if (illness == null) continue;
                        Patient p = cm.CreatePatient(illness, pos, Defs.Find<PatientDefinition>(def), false, false, -1, "");
                        if (p != null) { Ids.Bind(e.NetId, p); created++; }
                    }
                }
            }
            catch (Exception ex) { Log.Error("ApplyEntities", ex); }
            finally { ApplyDepth--; }
            if (snapped + created > 0) Log.Write("BRIDGE ApplyEntities snapped=" + snapped + " created=" + created + " missing=" + missing);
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
                    default: Log.Write("BRIDGE ApplyDecision: unknown domain " + domain); break;
                }
            }
            catch (Exception ex) { Log.Error("ApplyDecision " + domain + "/" + subject + "#" + occurrence, ex); }
            finally { ApplyDepth--; }
        }

        // patient: netId, illness, patientDef, pos, ambulanceId, emergencyId, navDisabled, delayedVisual
        internal void EmitPatient(Patient p, int ambulanceId, string emergencyId, bool nav, bool delayed)
        {
            int id = Nid(p); if (id == 0) return;
            byte[] pl = new W().I(id).S(Defs.Name(p.Illness)).S(Defs.Name(p.Definition)).V3(p.Position).I(ambulanceId).S(emergencyId).B(nav).B(delayed).ToArray();
            Decide("patient", Defs.Name(p.Illness), pl);
        }

        void ApplyPatientDecision(byte[] payload)
        {
            var r = new R(payload);
            int id = r.I(); string ill = r.S(), def = r.S(); Vector3 pos = r.V3(); int amb = r.I(); string emerg = r.S(); bool nav = r.B(), delayed = r.B();
            var illness = Defs.Find<IllnessDefinition>(ill);
            if (illness == null) { Log.Write("BRIDGE patient decision: unknown illness " + ill); return; }
            Patient existing = Find<Patient>(id);
            if (existing != null) return;   // already created (ApplyEntities) or duplicate
            Patient p = Game.Level.CharacterManager.CreatePatient(illness, pos, Defs.Find<PatientDefinition>(def), nav, delayed, amb, emerg ?? "");
            if (p != null) Ids.Bind(id, p);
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
            Character c = Find<Character>(id);
            if (c == null) return;
            Ids.Remove(id);
            Game.Level.CharacterManager.DestroyCharacter(c);
        }

        // applicant: key, staffDef, sex, rank, happiness, experience, feePct, firstTerm, lastTerm, userName, flavourTraits, traits[], quals[(def, complete, points)]
        internal void EmitApplicant(JobApplicantPool pool, JobApplicant a)
        {
            string key = NewApplicantKey();
            SetApplicantKey(a, key);
            var w = new W().S(key).S(Defs.Name(a.Definition)).I((int)a.Sex).I(a.Rank).F(a.Happiness).F(a.Experience);
            w.F((float)Refl.Get(a, "_recruitmentFeePercentage"));
            CharacterName n = a.Name;
            w.S(n.FirstName.Term).S(n.LastName.Term).S(n.GetUserSpecifiedName());
            w.S((string)Refl.Get(a.Traits, "_flavourTraits"));
            var traits = (List<CharacterTraitDefinition>)Refl.Get(a.Traits, "_traits");
            w.I(traits.Count); foreach (var t in traits) w.S(Defs.Name(t));
            w.I(a.Qualifications.Count);
            foreach (QualificationSlot q in a.Qualifications) w.S(Defs.Name(q.Definition)).B(q.IsComplete()).F(q.TrainingPoints);
            Decide("applicant", Defs.Name(a.Definition), w.ToArray());
        }

        void ApplyApplicantDecision(byte[] payload)
        {
            var r = new R(payload);
            string key = r.S(), defName = r.S(); int sex = r.I(), rank = r.I(); float happy = r.F(), exp = r.F(), fee = r.F();
            string first = r.S(), last = r.S(), user = r.S(), flavour = r.S();
            var staffDef = Defs.Find<StaffDefinition>(defName);
            if (staffDef == null) { Log.Write("BRIDGE applicant: unknown staff def " + defName); return; }
            if (FindApplicant(key) != null) return;
            var traits = new List<CharacterTraitDefinition>();
            int nt = r.I(); for (int i = 0; i < nt; i++) { var t = Defs.Find<CharacterTraitDefinition>(r.S()); if (t != null) traits.Add(t); }
            var quals = new List<QualificationSlot>();
            int nq = r.I();
            for (int i = 0; i < nq; i++)
            {
                var qd = Defs.Find<QualificationDefinition>(r.S()); bool complete = r.B(); float pts = r.F();
                if (qd != null) { var slot = new QualificationSlot(qd, complete); Refl.SetProp(slot, "TrainingPoints", pts); quals.Add(slot); }
            }

            // Let the game's own pool make the applicant (random), then overwrite every random field with the host's values.
            var jam = Game.Level.JobApplicantManager;
            JobApplicantPool pool = jam.GetJobApplicantPool(staffDef._type);
            var cfg = Refl.Get(jam, "_config");
            float[] fees = (float[])Refl.Get(cfg, "RecruitmentFeePercentage");
            pool.AddApplicant(fees, (WeightedList<QualificationDefinition>)Refl.Get(jam, "_qualifications"), (CharacterTraitsManager)Refl.Get(jam, "_characterTraitsManager"), Game.Level.Metagame, Game.Level);
            JobApplicant a = pool.Applicants[pool.Applicants.Count - 1];
            Refl.SetProp(a, "Sex", (Character.Sex)sex);
            Refl.SetProp(a, "Rank", rank);
            Refl.SetProp(a, "Happiness", happy);
            Refl.SetProp(a, "Experience", exp);
            Refl.Set(a, "_recruitmentFeePercentage", fee);
            var name = new CharacterName { FirstName = new LocalisedString(first), LastName = new LocalisedString(last) };
            if (!string.IsNullOrEmpty(user)) name.SetUserSpecifiedName(user);
            Refl.SetProp(a, "Name", name);
            Refl.SetProp(a, "Traits", new CharacterTraits(traits, flavour));
            Refl.SetProp(a, "Qualifications", quals);
            SetApplicantKey(a, key);
        }

        internal void EmitApplicantRemoved(JobApplicant a)
        {
            string key = ApplicantKey(a); if (key == null) return;
            Decide("applicant.remove", "all", new W().S(key).ToArray());
        }

        void ApplyApplicantRemove(byte[] payload)
        {
            JobApplicant a = FindApplicant(new R(payload).S());
            if (a == null) return;
            foreach (StaffDefinition.Type t in StaffDefinition.AllTypes)
            {
                var pool = Game.Level.JobApplicantManager.GetJobApplicantPool(t);
                if (pool.Applicants.Contains(a)) { pool.RemoveApplicant(a); return; }
            }
        }

        // challenge: config name (CreateNewChallenge) or active challenge type name (ChallengeSchedule.Play)
        internal void EmitChallenge(string kind, string name) { Decide("challenge", kind, new W().S(name).ToArray()); }

        void ApplyChallengeDecision(string subject, byte[] payload)
        {
            string name = new R(payload).S();
            if (subject != "config") { Log.Write("BRIDGE challenge decision (not replayed): " + subject + " " + name); return; }
            var cfg = Defs.Find<ChallengeConfig>(name);
            if (cfg == null) { Log.Write("BRIDGE challenge: unknown config " + name); return; }
            Game.Level.ChallengeManager.CreateNewChallenge(cfg);
        }
    }
}
