extern alias unitycore;
using System;
using System.Collections.Generic;
using HarmonyLib;
using TPS.Game;
using TPS.Game.UI;
using TwoPointCoop.Core.Coop;
using Il2Gen = Il2CppSystem.Collections.Generic;

namespace TpmCoop
{
    /// <summary>Staff: applicant pools (host-only generation, mirrored by decisions), hire, reject, job adverts, fire, salary and
    /// pay rises, training, zone assignment and job exclusions.
    ///
    /// Ids: staff are named by the HOST's ManagedEntity id (GameIds); a staff member hired during the session is created on clients
    /// with the host's id (see "staff ids after a hire" below), so the exception map is only a fallback.
    /// Applicants have no id: they are named by (pool index in JobApplicantManager.Pools, list 0=Applicants / 1=_jobAdvertApplicants,
    /// index in that list, name key). Client pools change only through host decisions, so the indices agree [guess: Pools are
    /// created in config order on every copy].
    ///
    /// Actions (Kind / op: args):
    ///   HireStaff: pool, list, idx, name                      (HireMenuCVUI.OnHire)
    ///   op staff.reject: pool, list, idx, name                (HireMenuCVUI.OnReject)
    ///   op staff.advert: pool, spec (QualificationDefinition id) (JobApplicantPool.RequestJobAdvert)
    ///   FireStaff: staff                                      (InspectorMenuStaff fire confirmation lambda)
    ///   SetSalary: staff, salary, silent                      (StaffInstance.SetSalary)
    ///   op staff.payrise: staff                               (StaffInstance.GivePayrise)
    ///   TrainStaff: staff, qual                               (WidgetStaffQualificationUI / WidgetQualificationUI.TrainStaff)
    ///   op staff.traincancel: staff                           (InspectorMenuStaff cancel-training confirmation lambda)
    ///   AssignStaffJob: staff, zone                           (StaffInstance.AssignZoneID)
    ///   op staff.jobs: staff, ex (comma list of excluded StaffJobType ids) (StaffJobAssignmentUI.OnJobExclusionChanged)
    ///   op zone.destroy: zone                                 (StaffZonesManager.DestroyZone)
    /// Decisions: applicant.add, applicant.remove, applicant.clear, staff.hire (host id counter for a hire), staff.hired (check).</summary>
    public static class StaffSync
    {
        public static void Register()
        {
            ActionRegistry.On(ActionKind.HireStaff, Sys.H(HirePlace.ApplyHire));   // two-step hire: see HirePlace
            HirePlace.Register();
            ActionRegistry.OnOp("staff.reject", Sys.H(ApplyReject));
            ActionRegistry.OnOp("staff.advert", Sys.H(ApplyAdvert));
            ActionRegistry.On(ActionKind.FireStaff, Sys.H(ApplyFire));
            ActionRegistry.OnOp("staff.leaving", Sys.H(ApplyLeaving));
            Sys.OnTick(WatchSession);
            ActionRegistry.On(ActionKind.SetSalary, Sys.H(ApplySalary));
            ActionRegistry.OnOp("staff.payrise", Sys.H(ApplyPayrise));
            ActionRegistry.On(ActionKind.TrainStaff, Sys.H(ApplyTrain));
            ActionRegistry.OnOp("staff.traincancel", Sys.H(ApplyTrainCancel));
            ActionRegistry.On(ActionKind.AssignStaffJob, Sys.H(ApplyZone));
            ActionRegistry.OnOp("staff.jobs", Sys.H(ApplyJobs));
            ActionRegistry.OnOp("zone.destroy", Sys.H(ApplyZoneDestroy));

            DecisionHub.On("applicant.add", OnApplicantAdd);
            DecisionHub.On("applicant.remove", OnApplicantRemove);
            DecisionHub.On("applicant.clear", OnApplicantClear);
            DecisionHub.On("staff.hire", OnStaffHire);
            DecisionHub.On("staff.hired", OnStaffHired);
            DecisionHub.On("applicant.full", OnApplicantFull);
            ActionRegistry.OnOp("applicant.resync", Sys.H((PlayerAction a, bool replay, out string refuse) =>
            {
                refuse = null;
                if (!replay) EmitFull();
                return true;
            }));
        }

        // ================================================================ applicants

        public static int PoolIndex(JobApplicantPool p)
        {
            var m = JobApplicantManager.Instance;
            if (m == null || m.Pools == null || p == null) return -1;
            for (int i = 0; i < m.Pools.Count; i++) if (m.Pools[i].Pointer == p.Pointer) return i;
            return -1;
        }

        public static JobApplicantPool Pool(int i)
        {
            var m = JobApplicantManager.Instance;
            return m != null && m.Pools != null && i >= 0 && i < m.Pools.Count ? m.Pools[i] : null;
        }

        static Il2Gen.List<JobApplicant> List(JobApplicantPool p, int list) { return p == null ? null : list == 1 ? p._jobAdvertApplicants : p.Applicants; }

        public static string NameKey(CharacterName n)
        {
            try
            {
                if (n == null) return "";
                string user = n._userSpecifiedName;
                if (!string.IsNullOrEmpty(user)) return "u:" + user;
                return (n.FirstName != null ? n.FirstName.Term : "") + "|" + (n.LastName != null ? n.LastName.Term : "");
            }
            catch (Exception) { return ""; }
        }

        /// <summary>Finds where an applicant sits: pool, list, index. False if it is in no pool (e.g. a Twitch applicant).</summary>
        public static bool Locate(JobApplicant a, out int pool, out int list, out int idx)
        {
            pool = list = idx = -1;
            var m = JobApplicantManager.Instance;
            if (m == null || m.Pools == null || a == null) return false;
            for (int p = 0; p < m.Pools.Count; p++)
                for (int l = 0; l < 2; l++)
                {
                    var ls = List(m.Pools[p], l);
                    if (ls == null) continue;
                    for (int i = 0; i < ls.Count; i++)
                        if (ls[i].Pointer == a.Pointer) { pool = p; list = l; idx = i; return true; }
                }
            return false;
        }

        static string[] ApplicantArgs(JobApplicant a)
        {
            int p, l, i;
            if (!Locate(a, out p, out l, out i)) return null;
            return new[] { "pool", Sys.S(p), "list", Sys.S(l), "idx", Sys.S(i), "name", NameKey(a.Name) };
        }

        /// <summary>The applicant an action names; checks the name so a stale index never picks someone else.</summary>
        internal static JobApplicant FindApplicant(PlayerAction a, out string refuse)
        {
            refuse = null;
            var ls = List(Pool(Sys.I(a.Get("pool"), -1)), Sys.I(a.Get("list")));
            int i = Sys.I(a.Get("idx"), -1);
            if (ls != null && i >= 0 && i < ls.Count && NameKey(ls[i].Name) == a.Get("name")) return ls[i];
            if (ls != null)   // the index moved (an earlier removal): match by name in that list
                for (int k = 0; k < ls.Count; k++) if (NameKey(ls[k].Name) == a.Get("name")) return ls[k];
            // the pools drifted (live round 17: the applicant sat in another list or pool here): match by name anywhere
            var m = JobApplicantManager.Instance;
            string want = a.Get("name");
            if (m != null && m.Pools != null && !string.IsNullOrEmpty(want))
                for (int p = 0; p < m.Pools.Count; p++)
                    for (int l = 0; l < 2; l++)
                    {
                        var other = List(m.Pools[p], l);
                        if (other == null) continue;
                        for (int k = 0; k < other.Count; k++) if (NameKey(other[k].Name) == want) return other[k];
                    }
            refuse = "that applicant is no longer available";
            return null;
        }

        // ---- host: observe generation and removal

        internal static void EmitAdd(JobApplicantPool pool, bool jobAdvert)
        {
            if (!DecisionHub.HostLive) return;
            int p = PoolIndex(pool); if (p < 0) return;
            int list = 0;
            var ls = pool.Applicants;
            if (jobAdvert && pool._jobAdvertApplicants != null && pool._jobAdvertApplicants.Count > 0) { ls = pool._jobAdvertApplicants; list = 1; }
            if (ls == null || ls.Count == 0) return;
            var a = ls[ls.Count - 1];
            var w = new Sys.W().I(p).I(list).B(jobAdvert);
            WriteApplicant(w, a);
            DecisionHub.Emit("applicant.add", Sys.S(GameIds.DefId(a.Definition)), w.ToArray());
        }

        static void WriteApplicant(Sys.W w, JobApplicant a)
        {
            var n = a.Name;
            w.L(GameIds.DefId(a.Definition)).D(a.ApplicationTime).I(a.Salary).I((int)a.Sex);
            w.S(n != null && n.FirstName != null ? n.FirstName.Term : "").S(n != null && n.LastName != null ? n.LastName.Term : "").S(n != null ? n._userSpecifiedName : "");
            var traits = new List<long>();
            try { if (a.Traits != null && a.Traits.Traits != null) foreach (var t in a.Traits.Traits) traits.Add(GameIds.DefId(t)); } catch (Exception) { }
            w.I(traits.Count); foreach (var t in traits) w.L(t);
            var q = a.Qualifications;
            Qualification spec = q != null ? q.Specialisation : null;
            WriteQual(w, spec);
            var list = new List<Qualification>();
            try { if (q != null && q._qualifications != null) foreach (var x in q._qualifications) if (x != null && (spec == null || x.Pointer != spec.Pointer)) list.Add(x); } catch (Exception) { }
            w.I(list.Count); foreach (var x in list) WriteQual(w, x);
            var attrs = a.GenericAttributes;
            int na = attrs != null ? attrs.Count : 0;
            w.I(na);
            for (int i = 0; i < na; i++) { var t = attrs[i]; w.L(t.Item1.ID).F(t.Item2); }
        }

        static void WriteQual(Sys.W w, Qualification q)
        {
            w.B(q != null);
            if (q == null) return;
            int level = 1;
            level = QualLevel(q, 1);
            long fc = 0;
            try { fc = q.FantasyClass.ID; } catch (Exception) { }
            w.L(GameIds.DefId(q.Definition)).I(level).L(fc);
        }

        const int MaxQualLevel = 20;
        static int _badLevels;

        /// <summary>A qualification's level, read through the struct (SpecialisationXPLevel) where possible. Live 2026-12-15 (M2):
        /// making each applicant's qualifications on a client took about 20 s; the game's XP setup loops once per level
        /// (SpecialisationXPLevel.CalculateTotalXPFromLevel [disasm]), so the level read through the IXPLevelReadonly
        /// interface wrapper was likely garbage [guess]. Values outside 0..20 are logged and replaced by <paramref name="fallback"/>.</summary>
        internal static int QualLevel(Qualification q, int fallback)
        {
            int lv = int.MinValue;
            try
            {
                var xp = q != null ? q.XP : null;
                if (xp != null)
                {
                    SpecialisationXPLevel sx = null;
                    try { sx = xp.TryCast<SpecialisationXPLevel>(); } catch (Exception) { }
                    lv = sx != null ? sx.Level : xp.Level;
                }
            }
            catch (Exception) { }
            return SaneLevel(lv, fallback, "read");
        }

        internal static int SaneLevel(int lv, int fallback, string where)
        {
            if (lv >= 0 && lv <= MaxQualLevel) return lv;
            if (lv != int.MinValue && _badLevels++ < 5) CoopPlugin.Say("[coop] applicant: qualification level " + lv + " (" + where + ") is out of range; using " + fallback);
            return fallback;
        }

        static Qualification ReadQual(Sys.R r)
        {
            if (!r.B()) return null;
            long def = r.L(); int level = SaneLevel(r.I(), 1, "received"); long fc = r.L();
            var d = GameIds.Def<QualificationDefinition>(def);
            if (d == null) { CoopPlugin.Say("[coop] applicant: unknown qualification " + def); return null; }
            return new Qualification(d, level, new StaffFantasyClassDefinitionID(fc));
        }

        // ---- client: apply

        static void OnApplicantAdd(string subject, int occ, byte[] payload)
        {
            var r = new Sys.R(payload);
            int p = r.I(), list = r.I(); bool advert = r.B();
            var pool = Pool(p);
            if (pool == null) { CoopPlugin.Say("[coop] applicant.add: no pool " + p); return; }
            AddFrom(pool, list, advert, r);
        }

        /// <summary>One applicant as the host wrote it (WriteApplicant), read before anything is added.</summary>
        sealed class QRaw { public long Def; public int Level; public long Fc; }

        /// <summary>One applicant as the host wrote it (WriteApplicant): read as plain values; game objects are only made
        /// (<see cref="Resolve"/>) for an applicant that is actually added. Live 2026-12-15 (K1, M1): making them while reading
        /// took over 60 s for 9 applicants on a client soon after joining (not definition scans: none were logged).</summary>
        sealed class Rec
        {
            public long DefId; public double T; public int Salary, Sex; public string First, Last, User;
            public List<long> TraitIds = new List<long>(); public QRaw Spec; public List<QRaw> Quals = new List<QRaw>();
            public List<long> AttrIds = new List<long>(); public List<float> AttrVals = new List<float>();
            public string Key { get { return !string.IsNullOrEmpty(User) ? "u:" + User : First + "|" + Last; } }
            // resolved
            public Il2Gen.List<CharacterTraitDefinition> Traits; public Qualification RSpec; public Il2Gen.List<Qualification> RQuals;
            public Il2Gen.List<Il2CppSystem.ValueTuple<GenericAttributeDefinitionID, float>> Attrs;
        }

        static QRaw ReadQRaw(Sys.R r)
        {
            if (!r.B()) return null;
            long def = r.L(); int lv = SaneLevel(r.I(), 1, "received"); long fc = r.L();
            return new QRaw { Def = def, Level = lv, Fc = fc };
        }

        static Qualification MakeQual(QRaw q)
        {
            if (q == null) return null;
            var d = GameIds.Def<QualificationDefinition>(q.Def);
            if (d == null) { CoopPlugin.Say("[coop] applicant: unknown qualification " + q.Def); return null; }
            return new Qualification(d, q.Level, new StaffFantasyClassDefinitionID(q.Fc));
        }

        /// <summary>Fewest bytes one applicant record can take (WriteApplicant: 2 longs/doubles, 2 ints, 3 strings, 3 counts, a flag).</summary>
        const int MinRecBytes = 8 + 8 + 4 + 4 + 3 + 4 + 1 + 4 + 4;

        static Rec ReadRec(Sys.R r)
        {
            var x = new Rec();
            x.DefId = r.L(); x.T = r.D(); x.Salary = r.I(); x.Sex = r.I();
            x.First = r.S(); x.Last = r.S(); x.User = r.S();
            // batch 29a: counts are checked against what is left before they size anything; bad values are refused or defaulted
            int nt = r.Count(8, 256, "applicant traits");
            for (int i = 0; i < nt; i++) x.TraitIds.Add(r.L());
            x.Spec = ReadQRaw(r);
            int nq = r.Count(1, 256, "applicant qualifications");
            for (int i = 0; i < nq; i++) { var q = ReadQRaw(r); if (q != null) x.Quals.Add(q); }
            int na = r.Count(12, 1024, "applicant attributes");
            for (int i = 0; i < na; i++) { long id = r.L(); float v = r.F(); if (Sys.Finite(v)) { x.AttrIds.Add(id); x.AttrVals.Add(v); } }
            if (double.IsNaN(x.T) || double.IsInfinity(x.T)) { Sys.Bad("applicant application time " + x.T); x.T = 0; }
            if (!Sys.Ok<ESex>(x.Sex)) { Sys.Bad("applicant sex " + x.Sex); x.Sex = 0; }
            if (x.Salary < 0) { Sys.Bad("applicant salary " + x.Salary); x.Salary = 0; }
            return x;
        }

        static void Resolve(Rec x)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            x.Traits = new Il2Gen.List<CharacterTraitDefinition>();
            foreach (var id in x.TraitIds) { var td = GameIds.Def<CharacterTraitDefinition>(id); if (td != null) x.Traits.Add(td); }
            double tTraits = sw.Elapsed.TotalMilliseconds;
            x.RSpec = MakeQual(x.Spec);
            x.RQuals = new Il2Gen.List<Qualification>();
            foreach (var q in x.Quals) { var rq = MakeQual(q); if (rq != null) x.RQuals.Add(rq); }
            double tQuals = sw.Elapsed.TotalMilliseconds;
            x.Attrs = new Il2Gen.List<Il2CppSystem.ValueTuple<GenericAttributeDefinitionID, float>>();
            for (int i = 0; i < x.AttrIds.Count; i++)
            {
                try { x.Attrs.Add(new Il2CppSystem.ValueTuple<GenericAttributeDefinitionID, float>(new GenericAttributeDefinitionID(x.AttrIds[i]), x.AttrVals[i])); } catch (Exception) { }
            }
            double all = sw.Elapsed.TotalMilliseconds;
            if (all > 200) CoopPlugin.Say("[coop] applicant " + x.Key + ": making its game objects took " + all.ToString("0") + " ms (traits " + tTraits.ToString("0")
                + ", qualifications " + (tQuals - tTraits).ToString("0") + ", attributes " + (all - tQuals).ToString("0") + ")");
        }

        static void AddFrom(JobApplicantPool pool, int list, bool advert, Sys.R r) { AddRec(pool, list, advert, ReadRec(r)); }

        /// <summary>The applicant's full record (WriteApplicant), base64, for a hire.place that may reach a copy whose pool lost it.</summary>
        internal static string Pack(JobApplicant a)
        {
            try { var w = new Sys.W(); WriteApplicant(w, a); return Convert.ToBase64String(w.ToArray()); } catch (Exception) { return ""; }
        }

        /// <summary>Adds a packed applicant to pool p, list l on this copy. Live 2026-12-15 (L2): the host's hire.place named an
        /// applicant this client's pool no longer had (pools drift), the replay failed and the client was resynced.</summary>
        internal static bool Unpack(int p, int l, string packed)
        {
            if (string.IsNullOrEmpty(packed)) return false;
            var pool = Pool(p);
            if (pool == null) return false;
            try { AddRec(pool, l, l == 1, ReadRec(new Sys.R(Convert.FromBase64String(packed)))); return true; }
            catch (Exception ex) { CoopPlugin.Error("applicant unpack", ex); return false; }
        }

        static void AddRec(JobApplicantPool pool, int list, bool advert, Rec x)
        {
            if (pool == null) return;   // the payload was read; nothing to add it to
            Resolve(x);
            long defId = x.DefId; double t = x.T; int salary = x.Salary; int sex = x.Sex;
            string first = x.First, last = x.Last, user = x.User;
            var traits = x.Traits; var spec = x.RSpec; var quals = x.RQuals; var attrs = x.Attrs;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var def = GameIds.Def<StaffDefinition>(defId) ?? pool.StaffDefinition;
            double tDef = sw.Elapsed.TotalMilliseconds;
            pool.AddApplicant(def, spec, quals.Cast<Il2Gen.IReadOnlyList<Qualification>>(), advert, attrs);
            double tAdd = sw.Elapsed.TotalMilliseconds;
            var ls = List(pool, list);
            if (ls == null || ls.Count == 0) { CoopPlugin.Say("[coop] applicant.add: nothing was added"); return; }
            var a = ls[ls.Count - 1];
            try
            {
                a.Name = !string.IsNullOrEmpty(user) ? new CharacterName(user) : new CharacterName(first, last);
                a.Sex = (ESex)sex;
                a.Salary = salary;
                a.ApplicationTime = t;
                a.Qualifications = new Qualifications(spec, quals.Cast<Il2Gen.IReadOnlyList<Qualification>>());
                a.Traits = new CharacterTraits(traits.Cast<Il2Gen.IEnumerable<CharacterTraitDefinition>>());
                double tId = sw.Elapsed.TotalMilliseconds;
                a.SetAppearance();   // [guess] regenerates the look for the host's sex; the look itself stays random per copy
                double all = sw.Elapsed.TotalMilliseconds;
                if (all > 200) CoopPlugin.Say("[coop] applicant " + x.Key + ": adding took " + all.ToString("0") + " ms (definition " + tDef.ToString("0")
                    + ", AddApplicant " + (tAdd - tDef).ToString("0") + ", identity " + (tId - tAdd).ToString("0") + ", SetAppearance " + (all - tId).ToString("0") + ")");
            }
            catch (Exception ex) { CoopPlugin.Error("applicant.add identity", ex); }
        }

        // ---- full pool resync: a client whose pools differ from the host's fingerprint asks; the host sends every pool

        /// <summary>FNV-1a over every applicant's name key, pool by pool (HostState.Extra["pools"]).</summary>
        public static string Fingerprint()
        {
            var m = JobApplicantManager.Instance;
            if (m == null || m.Pools == null) return "";
            uint h = 2166136261;
            var keys = _fpKeys;
            int pools = m.Pools.Count;
            for (int p = 0; p < pools; p++)
            {
                var pool = m.Pools[p];
                for (int l = 0; l < 2; l++)
                {
                    var ls = List(pool, l);
                    // sorted: the order of a list is not compared (a diff-applied resync adds at the end)
                    keys.Clear();
                    if (ls != null) for (int i = 0; i < ls.Count; i++) keys.Add(NameKey(ls[i].Name));
                    keys.Sort(StringComparer.Ordinal);
                    // batch 28b: hashes the same characters as p + "/" + l + ":" + string.Join(";", keys) + ";" without building it
                    FnvAdd(ref h, Sys.S(p)); FnvAdd(ref h, "/"); FnvAdd(ref h, Sys.S(l)); FnvAdd(ref h, ":");
                    for (int i = 0; i < keys.Count; i++) { if (i > 0) FnvAdd(ref h, ";"); FnvAdd(ref h, keys[i]); }
                    FnvAdd(ref h, ";");
                }
            }
            keys.Clear();
            return h.ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
        }

        static readonly List<string> _fpKeys = new List<string>();

        static void FnvAdd(ref uint h, string s)
        {
            if (s == null) return;
            for (int i = 0; i < s.Length; i++) { h ^= s[i]; h *= 16777619; }
        }

        static void EmitFull()
        {
            var m = JobApplicantManager.Instance;
            if (m == null || m.Pools == null || !DecisionHub.HostLive) return;
            var w = new Sys.W().I(m.Pools.Count);
            for (int p = 0; p < m.Pools.Count; p++)
                for (int l = 0; l < 2; l++)
                {
                    var ls = List(m.Pools[p], l);
                    int n = ls != null ? ls.Count : 0;
                    w.I(n);
                    for (int i = 0; i < n; i++) WriteApplicant(w, ls[i]);
                }
            DecisionHub.Emit("applicant.full", "all", w.ToArray());
        }

        /// <summary>Client: make every pool hold what the host's do. Live 2026-12-15 (J1): wiping and re-adding every applicant
        /// froze the client's main thread for 91 s (RemoveAllApplicants alone took 25 s), so only the differences are applied now,
        /// and each phase is timed.</summary>
        static void OnApplicantFull(string subject, int occ, byte[] payload)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var r = new Sys.R(payload);
            int pools = r.Count(8, 256, "applicant pools");   // batch 29a: two list counts per pool; a bad count must not size the array
            var jm = JobApplicantManager.Instance;
            int here = jm != null && jm.Pools != null ? jm.Pools.Count : -1;
            if (here != pools) CoopPlugin.Say("[coop] applicant.full: the host has " + pools + " pool(s), this copy " + here + " (missing pools stay different)");
            var host = new List<Rec>[pools, 2];
            for (int p = 0; p < pools; p++)
                for (int l = 0; l < 2; l++)
                {
                    int n = r.Count(MinRecBytes, 4096, "applicants"); host[p, l] = new List<Rec>(n);
                    for (int i = 0; i < n; i++) host[p, l].Add(ReadRec(r));
                }
            double readMs = sw.Elapsed.TotalMilliseconds;
            int removed = 0, added = 0, kept = 0;
            double removeMs = 0, addMs = 0;
            for (int p = 0; p < pools; p++)
            {
                var pool = Pool(p);
                if (pool == null) continue;
                for (int l = 0; l < 2; l++)
                {
                    var ls = List(pool, l);
                    if (ls == null) continue;
                    var want = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (var x in host[p, l]) { int c; want.TryGetValue(x.Key, out c); want[x.Key] = c + 1; }
                    var t0 = sw.Elapsed.TotalMilliseconds;
                    for (int i = ls.Count - 1; i >= 0; i--)
                    {
                        var a = ls[i]; string k = NameKey(a.Name); int c;
                        if (want.TryGetValue(k, out c) && c > 0) { want[k] = c - 1; kept++; continue; }
                        if (l == 1) ls.RemoveAt(i);   // the advert list was cleared directly before too (no game events)
                        else pool.RemoveApplicant(a);
                        removed++;
                    }
                    var t1 = sw.Elapsed.TotalMilliseconds; removeMs += t1 - t0;
                    foreach (var x in host[p, l])
                    {
                        int c;
                        if (!want.TryGetValue(x.Key, out c) || c <= 0) continue;
                        want[x.Key] = c - 1;
                        AddRec(pool, l, l == 1, x);
                        added++;
                    }
                    addMs += sw.Elapsed.TotalMilliseconds - t1;
                }
            }
            _lastResyncAsk = UnityTime();   // a slow apply must not count as time waited for the next ask
            _mismatchSince = -1;
            CoopPlugin.Say("[coop] applicant pools resynced from the host (" + Fingerprint() + "; " + PoolSizes() + "): kept " + kept + ", removed " + removed
                           + " in " + removeMs.ToString("0") + " ms, added " + added + " in " + addMs.ToString("0") + " ms, read " + readMs.ToString("0") + " ms"
                           + (sw.ElapsedMilliseconds > 1000 ? " (SLOW: " + sw.ElapsedMilliseconds + " ms in all)" : ""));
        }

        static string PoolSizes()
        {
            var m = JobApplicantManager.Instance;
            if (m == null || m.Pools == null) return "no pools";
            var parts = new List<string>();
            for (int p = 0; p < m.Pools.Count; p++) { var a = List(m.Pools[p], 0); var b = List(m.Pools[p], 1); parts.Add((a != null ? a.Count : 0) + "+" + (b != null ? b.Count : 0)); }
            return "pools " + string.Join(" ", parts);
        }

        static double _lastResyncAsk = -1e9, _mismatchSince = -1;
        static int _failedResyncs;
        const int MaxFailedResyncs = 2;   // live 2026-12-14: three resyncs in a row did not fix it, and the client froze for minutes after
        // Live 2026-12-14 20:xx: the pools matched for a moment after each resync and then drifted again, so the in-a-row cap never
        // tripped and the client asked about 40 times in 20 minutes. A rolling cap as well: at most this many asks per window.
        const int MaxAsksPerWindow = 3; const double AskWindow = 600;
        static readonly List<double> _asks = new List<double>();
        static bool _askCapSaid;

        /// <summary>Client, from ApplyHostState: ask for a full pool resync after a lasting fingerprint mismatch (at most every 20 s).</summary>
        public static void CheckFingerprint(string host)
        {
            if (!Runner.IsClient || string.IsNullOrEmpty(host)) return;
            double now = UnityTime();
            if (Fingerprint() == host) { _mismatchSince = -1; _failedResyncs = 0; return; }
            if (_mismatchSince < 0) { _mismatchSince = now; return; }
            if (now - _mismatchSince < 3 || now - _lastResyncAsk < 20) return;
            if (_failedResyncs >= MaxFailedResyncs)
            {
                if (_failedResyncs++ == MaxFailedResyncs)
                    CoopPlugin.Say("[coop] applicant pools still differ after " + MaxFailedResyncs + " full resyncs (host " + host + ", here " + Fingerprint() + "; " + PoolSizes() + "); not asking again until they match");
                return;
            }
            _asks.RemoveAll(t => now - t > AskWindow || t > now);
            if (_asks.Count >= MaxAsksPerWindow)
            {
                if (!_askCapSaid) { _askCapSaid = true; CoopPlugin.Say("[coop] applicant pools keep drifting from the host's (" + PoolSizes() + "); at most " + MaxAsksPerWindow + " resyncs per " + AskWindow + " s"); }
                return;
            }
            _askCapSaid = false;
            _asks.Add(now);
            _failedResyncs++;
            _lastResyncAsk = now;
            bool was = MuseumBridge.Applying;
            MuseumBridge.Applying = false;   // ApplyHostState runs with Applying set; this request is ours, not a replay
            try { Sys.Op("applicant.resync"); }
            finally { MuseumBridge.Applying = was; }
        }

        static double UnityTime() { return unitycore::UnityEngine.Time.realtimeSinceStartupAsDouble; }

        internal static void EmitRemove(JobApplicantPool pool, JobApplicant a)
        {
            if (!DecisionHub.HostLive || a == null) return;
            int p, l, i;
            if (!Locate(a, out p, out l, out i)) return;
            DecisionHub.Emit("applicant.remove", Sys.S(p), new Sys.W().I(p).I(l).I(i).S(NameKey(a.Name)).ToArray());
        }

        static void OnApplicantRemove(string subject, int occ, byte[] payload)
        {
            var r = new Sys.R(payload);
            int p = r.I(), l = r.I(), i = r.I(); string name = r.S();
            var pool = Pool(p); var ls = List(pool, l);
            if (ls == null) return;
            JobApplicant hit = null;
            if (i >= 0 && i < ls.Count && NameKey(ls[i].Name) == name) hit = ls[i];
            else for (int k = 0; k < ls.Count; k++) if (NameKey(ls[k].Name) == name) { hit = ls[k]; break; }
            if (hit == null) { CoopPlugin.Say("[coop] applicant.remove: " + name + " not found (already gone)"); return; }
            pool.RemoveApplicant(hit);
        }

        /// <summary>Client: the host refused our hire because the applicant is gone there (run AS: the client pressed the same
        /// stale applicant three times, 219/239/302, refused each time). The applicant is removed here too, and the pools are
        /// compared again through the throttled resync check.</summary>
        internal static void OnRefused(PlayerAction a, string reason)
        {
            if (a == null || a.Kind != ActionKind.HireStaff || reason == null || reason.IndexOf("no longer available", StringComparison.Ordinal) < 0) return;
            try
            {
                string why;
                var ap = FindApplicant(a, out why);
                if (ap == null) return;
                var pool = Pool(Sys.I(a.Get("pool"), -1));
                if (pool == null) return;
                bool was = MuseumBridge.Applying;
                MuseumBridge.Applying = true;
                try { pool.RemoveApplicant(ap); }
                finally { MuseumBridge.Applying = was; }
                HirePlace.Unreserve(ApplicantKey(ap));
                Testing.Bot.Trace("[coop] hire refused: " + a.Get("name") + " is gone on the host; removed here too");
            }
            catch (Exception ex) { CoopPlugin.Error("hire refused", ex); }
        }

        static void OnApplicantClear(string subject, int occ, byte[] payload)
        {
            var pool = Pool(new Sys.R(payload).I());
            if (pool != null) pool.RemoveAllApplicants();
        }

        // ================================================================ hire / reject / advert

        internal static void RaiseHire(JobApplicant a)
        {
            var e = new TPS.Game.GameEvent.Staff.Hire(); e.JobApplicant = a;
            GameEv.Raise(e);
        }

        static bool ApplyReject(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (replay) return true;   // the removal reaches the clients as an applicant.remove decision
            var ap = FindApplicant(a, out refuse);
            if (ap == null) return false;
            var e = new TPS.Game.GameEvent.Staff.Reject(); e.JobApplicant = ap;
            GameEv.Raise(e);
            return true;
        }

        static bool ApplyAdvert(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var pool = Pool(Sys.I(a.Get("pool"), -1));
            if (pool == null) { refuse = "no such applicant pool"; return false; }
            pool.RequestJobAdvert(GameIds.Def<QualificationDefinition>(Sys.L(a.Get("spec"))));
            return true;
        }

        // ---- staff ids after a hire: the client creates the staff member with the host's id
        //
        // The game creates the StaffInstance when it handles the queued Staff/Hire event (CharacterLogic.OnStaffHire [IL], static),
        // so a Pin around the replayed action would not cover it. Instead:
        //  * Host, CharacterLogic.OnStaffHire: the id counter before the call and the applicant's name key go out as decision
        //    staff.hire; StaffManager.AddStaff: the real id goes out as staff.hired (check).
        //  * Client, CharacterLogic.OnStaffHire: runs only under the host's counter (GameIds.PinCounter). If the staff.hire decision
        //    is not here yet, the event is held (the applicant is kept) and re-run when it arrives; after HoldSeconds it runs unpinned.
        //  * Client, staff.hired: if the copy's staff member with that name key has another id, GameIds.Map pairs them (fallback).

        const float HoldSeconds = 10f;
        static readonly Dictionary<string, long> _hireNid = new Dictionary<string, long>(StringComparer.Ordinal);      // key -> host counter
        static readonly Dictionary<string, long> _expect = new Dictionary<string, long>(StringComparer.Ordinal);       // key -> host staff id
        sealed class Held { public string Key; public JobApplicant Applicant; public float At; public TPS.Core.GameEvents.IDelayedGameEvent Ev; }
        static readonly List<Held> _held = new List<Held>();
        static bool _rerun, _tick;
        static IDisposable _openPin;

        internal static string StaffKey(StaffInstance s)
        {
            try { return NameKey(s.CharacterName); } catch (Exception) { return ""; }
        }

        internal static string ApplicantKey(JobApplicant a) { try { return a == null ? "" : NameKey(a.Name); } catch (Exception) { return ""; } }

        /// <summary>CharacterLogic.OnStaffHire prefix. Returns false to hold the hire (client, host counter not known yet).</summary>
        internal static bool HirePrefix(JobApplicant ap, out IDisposable pin, out long hostNext)
        {
            pin = null; hostNext = 0;
            if (DecisionHub.HostLive) { hostNext = GameIds.Next; return true; }
            if (!DecisionHub.BlockLocal || _rerun || ap == null) return true;
            string key = ApplicantKey(ap);
            long nid;
            if (!_tick) { _tick = true; Sys.OnTick(ReleaseHeld); }
            if (_hireNid.TryGetValue(key, out nid)) { _hireNid.Remove(key); Testing.Bot.Trace("[coop] hire ids: " + key + " created under the host's counter " + nid); pin = _openPin = GameIds.PinCounter(nid); return true; }
            _held.Add(new Held { Key = key, Applicant = ap, At = Sys.Now });
            Testing.Bot.Trace("[coop] hire ids: " + key + " held until the host's staff id arrives");
            return false;
        }

        internal static void HirePostfix(JobApplicant ap, IDisposable pin, long hostNext)
        {
            if (pin != null) { _openPin = null; try { pin.Dispose(); } catch (Exception ex) { CoopPlugin.Error("hire unpin", ex); } }
            if (hostNext > 0 && DecisionHub.HostLive && ap != null)
            {
                string key = ApplicantKey(ap);
                DecisionHub.Emit("staff.hire", key, new Sys.W().L(hostNext).S(key).ToArray());
            }
        }

        static void RunHire(Held h, long nid)
        {
            bool was = MuseumBridge.Applying;
            _rerun = true; MuseumBridge.Applying = true;
            try
            {
                using (nid != 0 ? GameIds.PinCounter(nid) : null)
                {
                    if (h.Ev != null) EventStash.Fire(h.Ev);   // the held Staff/Hire event: every listener runs now
                    else { var e = new TPS.Game.GameEvent.Staff.Hire(); e.JobApplicant = h.Applicant; CharacterLogic.OnStaffHire(ref e); }
                }
            }
            catch (Exception ex) { CoopPlugin.Error("held hire", ex); }
            finally { _rerun = false; MuseumBridge.Applying = was; }
        }

        /// <summary>HireMenuCVUI.OnHire postfix body: the Staff/Hire event it queued is taken out and raised here, under the host's
        /// id counter (client) or with the counter reported (host), or held until the host's counter arrives. Replaces a hook on the
        /// listener CharacterLogic.OnStaffHire, whose ref-struct event parameter breaks a native hook.</summary>
        internal static void HireQueued(JobApplicant ap, TPS.Core.GameEvents.IDelayedGameEvent ev)
        {
            if (ev == null) return;
            IDisposable pin; long nid;
            if (!HirePrefix(ap, out pin, out nid))
            {
                if (_held.Count > 0) { _held[_held.Count - 1].Ev = ev; return; }   // HirePrefix has just added it
                EventStash.Fire(ev);
                return;
            }
            try { EventStash.Fire(ev); }
            finally { try { HirePostfix(ap, pin, nid); } catch (Exception ex) { CoopPlugin.Error("hire created", ex); } }
        }

        static void OnStaffHire(string subject, int occ, byte[] payload)
        {
            var r = new Sys.R(payload);
            long nid = r.L(); string key = r.S();
            Testing.Bot.Trace("[coop] hire ids: staff.hire " + key + " counter " + nid + (_held.Exists(h => h.Key == key) ? " (releases the held hire)" : " (kept for the hire to come)"));
            for (int i = 0; i < _held.Count; i++)
                if (_held[i].Key == key)
                {
                    var h = _held[i]; _held.RemoveAt(i);
                    RunHire(h, nid);
                    return;
                }
            _hireNid[key] = nid;
            if (_hireNid.Count > 64) _hireNid.Clear();
        }

        /// <summary>Client tick: a held hire whose decision never came runs unpinned (ids paired later by staff.hired).</summary>
        static void ReleaseHeld()
        {
            if (_openPin != null)   // the hire threw before its postfix: give this copy its own id counter back
            {
                var p = _openPin; _openPin = null;
                CoopPlugin.Say("[coop] hire: id pin left open, released");
                try { p.Dispose(); } catch (Exception) { }
            }
            if (_held.Count == 0) return;
            if (!Runner.IsClient || MuseumBridge.Instance == null || !MuseumBridge.Instance.InLevel) { _held.Clear(); return; }   // left the museum
            float now = Sys.Now;
            for (int i = _held.Count - 1; i >= 0; i--)
            {
                var h = _held[i];
                if (now - h.At < HoldSeconds && now >= h.At) continue;
                _held.RemoveAt(i);
                Testing.Bot.Trace("[coop] hire ids: " + h.Key + ": no id from the host in " + HoldSeconds + " s, created with a local id");
                RunHire(h, 0);
            }
        }

        internal static void OnStaffAdded(StaffInstance s)
        {
            long id = GameIds.Id(s);
            if (id == 0) return;
            string key = StaffKey(s);
            if (DecisionHub.HostLive) { DecisionHub.Emit("staff.hired", key, new Sys.W().L(id).S(key).L(GameIds.DefId(s.Definition)).ToArray()); return; }
            if (!Runner.IsClient) return;
            Testing.Bot.Trace("[coop] hire ids: staff " + id + " added here (" + key + ")");
            long hostId;
            if (_expect.TryGetValue(key, out hostId)) { _expect.Remove(key); Pair(hostId, s); }
        }

        static void Pair(long hostId, StaffInstance local)
        {
            long id = GameIds.Id(local);
            if (id == hostId) return;
            Testing.Bot.Trace("[coop] hire ids: paired host staff " + hostId + " with local " + id + " (" + StaffKey(local) + ")");
            GameIds.Check("staff " + StaffKey(local), hostId, local);
            GameIds.Map(hostId, id);
        }

        static void OnStaffHired(string subject, int occ, byte[] payload)
        {
            var r = new Sys.R(payload);
            long hostId = r.L(); string key = r.S();
            var same = GameIds.Staff(hostId);
            if (same != null && StaffKey(same) == key) return;   // same id here (the normal case)
            Testing.Bot.Trace("[coop] hire ids: staff.hired " + hostId + " " + key + ": " + (same != null ? "that id here is " + StaffKey(same) : "no staff with that id here")
                + (GameIds.Find(hostId) != null && same == null ? " (the id is taken by another object)" : ""));
            var sm = StaffManager.Instance;
            if (sm != null && sm.Staff != null)
                foreach (var st in sm.Staff)
                    // runs AQ/AR: the host's hires come out one id above the host's here, so the host id is often taken by the
                    // previous new staff member; requiring it free left the staff member unpaired when it was added before this
                    // decision arrived (a local id at 2x salary, 3519 missing, firing it refused). An unmapped staff member with
                    // this name is ours to pair whatever holds the id here: the map redirects the host id to it.
                    if (st != null && StaffKey(st) == key && GameIds.HostOf(GameIds.Id(st)) == GameIds.Id(st) && (same == null || StaffKey(same) != key)) { Pair(hostId, st); return; }
            _expect[key] = hostId;
            if (_expect.Count > 64) _expect.Clear();
        }

        internal static void ResetHires() { _fired.Clear(); _asks.Clear(); _failedResyncs = 0; _mismatchSince = -1; _hireNid.Clear(); _expect.Clear(); _held.Clear(); _rerun = false; HirePlace.Reset(); }

        /// <summary>The host's id counter for this applicant's hire (decision staff.hire), once; 0 if it has not arrived.</summary>
        internal static long TakeHostCounter(string key)
        {
            long nid;
            if (key == null || !_hireNid.TryGetValue(key, out nid)) return 0;
            _hireNid.Remove(key);
            return nid;
        }

        // ================================================================ fire

        /// <summary>Staff members already fired this session (host ids). Run AS: both players fired the same staff member 20 ms
        /// apart (staff-ops 157), both fires were applied, and the staff member never left (n.staff -1 never came, every run
        /// since AM2): a second Staff/Fire on someone already leaving seems to undo the first [guess]. The second is refused as
        /// "already leaving" (CoopText.IsSilentRefusal: no toast) and skipped in replays.</summary>
        static readonly HashSet<long> _fired = new HashSet<long>();

        // Batch 29b: a new CoopSession (Runner.Start makes one per session) on the level that is already up loads nothing, so
        // ResetHires (level load) does not run; the fired marks of the last session would refuse fires of those ids now.
        static object _session;
        static void WatchSession()
        {
            var s = Runner.Session;
            if (ReferenceEquals(s, _session)) return;
            _session = s;
            if (s != null && _fired.Count > 0) { CoopPlugin.Say("[coop] new session: " + _fired.Count + " fired-staff marks cleared"); _fired.Clear(); }
        }

        internal static void MarkFired(long hostId) { if (hostId != 0 && _fired.Add(hostId)) DigestCounts.Invalidate(); }
        internal static bool IsFired(long hostId) { return _fired.Contains(hostId); }

        /// <summary>Batch 35b: a staff member the digest and the bot's staff keys count: not destroyed and not fired. A fired staff
        /// member stays in StaffManager.Staff while walking out and leaves it only when the game destroys them at the exit
        /// (StaffManager.OnStaffDestroyed), which each copy's own walk decides, and a resync load did not bring the walkers back.
        /// Run BG (staff-ops): B lost 3 at once and n.staff host=5 here=3 lasted 33 digests through resyncs. The fire op itself is
        /// stream-ordered, so a staff member drops out of n.staff at the same stream position on every copy.</summary>
        internal static bool Counted(StaffInstance st)
        {
            if (st == null) return false;
            try { if (st.IsDestroying) return false; } catch (Exception) { }
            if (Leaving(st)) return false;
            return !_fired.Contains(GameIds.HostId(st));
        }

        /// <summary>Run BH: after a resync load the client counted the host's fired walkers again (n.staff host=6 here=7 right
        /// after every resync, 3 resyncs in a row did not help): the fired marks are not in the save and staff.leaving is only
        /// re-sent on a join. The game's own mark is in the save: LeaveLevel enables EECLeaving on the walker (an enableable,
        /// serialised component), so a copy that loaded the save sees it too. Falls back to the marks if the lookup throws.</summary>
        static bool Leaving(StaffInstance st)
        {
            if (_leavingBroken) return false;
            try
            {
                var e = st.Entity;
                return TPS.Core.Entities.EntityManager.Exists(e) && TPS.Core.Entities.EntityManager.HasComponent<EECLeaving>(e)
                    && TPS.Core.Entities.EntityManager.IsComponentEnabled<EECLeaving>(e);
            }
            catch (Exception ex) { _leavingBroken = true; CoopPlugin.Say("[coop] staff leaving check unavailable (" + ex.GetType().Name + "); using fired marks only"); return false; }
        }
        static bool _leavingBroken;

        /// <summary>Batch 35b, host, Session.PlayerJoined: the fired marks are cleared by a copy's level load (ResetHires), so a
        /// joiner or a resynced client would count the host's walkers again if the save carries them. Like hire.hold, the host
        /// re-sends the fired staff still in its list (staff.leaving). Returns how many went out (-1 when not a live host).</summary>
        internal static int ResendLeaving()
        {
            if (!Runner.IsHost || !Sys.Active || _fired.Count == 0) return Runner.IsHost && Sys.Active ? 0 : -1;
            var sm = StaffManager.Instance;
            if (sm == null || sm.Staff == null) return 0;
            var ids = new List<string>();
            foreach (var st in sm.Staff)
            {
                if (st == null) continue;
                long hid = GameIds.HostId(st);
                if (_fired.Contains(hid)) ids.Add(Sys.S(hid));
            }
            if (ids.Count == 0) return 0;
            Sys.Op("staff.leaving", "ids", string.Join(",", ids.ToArray()));
            return ids.Count;
        }

        static bool ApplyLeaving(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (!replay) { refuse = "only the host sends leaving staff"; return false; }   // the host's own goes out done (never applied there)
            int n = 0;
            foreach (var part in (a.Get("ids") ?? "").Split(','))
            {
                long hid = Sys.L(part);
                if (hid == 0 || _fired.Contains(hid)) continue;
                _fired.Add(hid); n++;
            }
            if (n > 0) { DigestCounts.Invalidate(); Testing.Bot.Trace("[coop] staff.leaving: " + n + " fired staff member(s) marked as leaving"); }
            return true;
        }

        static bool ApplyFire(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            long hid = Sys.L(a.Get("staff"));
            var s = GameIds.Staff(hid);
            if (s == null) { refuse = "no such staff member"; return false; }
            if (_fired.Contains(hid))
            {
                Testing.Bot.Trace("[coop] fire of staff " + hid + " from player " + (a.Player + 1) + ": already leaving, " + (replay ? "skipped" : "refused"));
                if (replay) return true;
                refuse = "that staff member is already leaving"; return false;
            }
            _fired.Add(hid);
            DigestCounts.Invalidate();
            var e = new TPS.Game.GameEvent.Staff.Fire(); e.Staff = s;
            GameEv.Raise(e);
            return true;
        }

        // ================================================================ salary

        static bool ApplySalary(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var s = GameIds.Staff(Sys.L(a.Get("staff")));
            if (s == null) { refuse = "no such staff member"; return false; }
            s.SetSalary(Sys.I(a.Get("salary"), s.Salary), Sys.B(a.Get("silent")));
            return true;
        }

        static bool ApplyPayrise(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var s = GameIds.Staff(Sys.L(a.Get("staff")));
            if (s == null) { refuse = "no such staff member"; return false; }
            s.GivePayrise();
            if (!replay && Runner.IsHost) HostSalarySoon(s);   // a client's payrise: the host's result is the one every copy keeps
            return true;
        }

        /// <summary>Host: after a payrise, send the salary it produced as a silent SetSalary. Run AM2: a replayed payrise on the
        /// client added 2205 more than the host's (the client runs career-mode salary rules, see HirePlace.HostSalary), so
        /// sum.salary drifted by thousands after a few payrises.</summary>
        internal static void HostSalarySoon(StaffInstance s)
        {
            if (s == null || !Runner.IsHost) return;
            BuildNet.Later(() =>
            {
                try { if (GameIds.Staff(GameIds.HostId(s)) != null) Sys.Capture(ActionKind.SetSalary, "staff", Sys.S(GameIds.HostId(s)), "salary", Sys.S(s.Salary), "silent", "1"); }
                catch (Exception ex) { CoopPlugin.Error("payrise: host salary", ex); }
            });
        }

        // ================================================================ training

        /// <summary>[guess] What the qualification widget's TrainStaff does is not visible (IL2CPP, no bodies): the host performs
        /// it as AddTrainingQualification + a StartTraining request event. Needs a check in a running game.</summary>
        static bool ApplyTrain(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            long hid = Sys.L(a.Get("staff"));
            var s = GameIds.Staff(hid);
            var q = GameIds.Def<QualificationDefinition>(Sys.L(a.Get("qual")));
            if (s == null || q == null) { refuse = "no such staff member or qualification"; return false; }
            if (!replay && _fired.Contains(hid)) { refuse = "that staff member is already leaving"; return false; }   // fired by the other player meanwhile
            if (s.Qualifications == null) { refuse = "staff has no qualifications"; return false; }
            if (!replay)
            {
                // Batch 30a: two players pressing Train on the same staff member at once (conflicts): the second request would add a
                // second training qualification and raise StartTraining again (charged twice). AddTrainingQualification is immediate,
                // so the first one is already visible here.
                if (TrainingOf(s) != null) { Refused("TrainStaff", hid, "already in training"); refuse = "that staff member is already in training"; return false; }
                bool has = false;
                try { foreach (var x in StaffExtras.AllQuals(s)) if (x.Definition != null && GameIds.DefId(x.Definition) == GameIds.DefId(q)) has = true; } catch (Exception) { }
                if (has) { Refused("TrainStaff", hid, "already has that qualification"); refuse = "that staff member already has that qualification"; return false; }
            }
            s.Qualifications.AddTrainingQualification(q);
            var e = new TPS.Game.GameEvent.Staff.StartTraining(); e.Staff = s; e.Qualification = q;
            GameEv.Raise(e);
            return true;
        }

        /// <summary>The qualification this staff member is training in, or null.</summary>
        static QualificationDefinition TrainingOf(StaffInstance s)
        {
            try { if (s.Qualifications != null && s.Qualifications._qualifications != null) foreach (var x in s.Qualifications._qualifications) if (x != null && x.IsTraining) return x.Definition; } catch (Exception) { }
            return null;
        }

        static void Refused(string what, long hid, string why) { CoopPlugin.Say("[coop] " + what + " of staff " + hid + " refused: " + why); }

        static bool ApplyTrainCancel(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            long hid = Sys.L(a.Get("staff"));
            var s = GameIds.Staff(hid);
            if (s == null) { refuse = "no such staff member"; return false; }
            QualificationDefinition training = TrainingOf(s);
            // Batch 30a: both players cancelling the same training at once: the second cancel found nothing in training and still
            // raised TrainingCancelled (a second refund [guess]). Replays still run (the host already decided).
            if (!replay && training == null) { Refused("staff.traincancel", hid, "not in training"); refuse = "that staff member is not in training"; return false; }
            if (s.Qualifications != null) s.Qualifications.RemoveTrainingQualification();
            var e = new TPS.Game.GameEvent.Staff.TrainingCancelled(); e.Staff = s; e.Qualification = training;
            GameEv.Raise(e);
            return true;
        }

        // ================================================================ zones and jobs

        static bool ApplyZone(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var s = GameIds.Staff(Sys.L(a.Get("staff")));
            if (s == null) { refuse = "no such staff member"; return false; }
            s.AssignZoneID(Sys.I(a.Get("zone")), true);
            return true;
        }

        static bool ApplyJobs(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var s = GameIds.Staff(Sys.L(a.Get("staff")));
            if (s == null && replay)
            {
                // run AJ1: the host's hire sets the new staff member's jobs (StaffUtils.ModifyStaffJobAssignment) before its
                // hire.place reaches the client, so the replay found no such staff member and forced a resync. Try again a
                // few times over the next frames; hire.place makes the staff member meanwhile.
                RetryJobs(a, 1);
                return true;
            }
            if (s == null) { refuse = "no such staff member"; return false; }
            SetJobs(s, a, replay);
            return true;
        }

        static void RetryJobs(PlayerAction a, int attempt)
        {
            BuildNet.LaterFrames(15, () =>
            {
                var s = GameIds.Staff(Sys.L(a.Get("staff")));
                if (s != null)
                {
                    try { SetJobs(s, a, true); CoopPlugin.Say("[coop] staff.jobs for " + a.Get("staff") + " applied late (try " + attempt + ")"); }
                    catch (Exception ex) { CoopPlugin.Error("staff.jobs late", ex); }
                    return;
                }
                if (attempt < 20) RetryJobs(a, attempt + 1);
                else CoopPlugin.Say("[coop] staff.jobs: staff member " + a.Get("staff") + " never arrived; dropped");
            });
        }

        static void SetJobs(StaffInstance s, PlayerAction a, bool replay)
        {
            var set = s.JobExclusions;
            if (set == null) { set = new Il2Gen.HashSet<long>(); s.JobExclusions = set; }
            set.Clear();
            foreach (var part in a.Get("ex").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) set.Add(Sys.L(part));
            if (!replay || Runner.IsClient)
            {
                var e = new TPS.Game.GameEvent.Staff.JobExclusionChanged(); e.Staff = s;
                // refreshes the job UI and job scoring [guess]. Captures come from StaffUtils.ModifyStaffJobAssignment (Ui_JobAssignment),
                // which this does not call, so the event cannot loop back as a request
                GameEv.Raise(e);
            }
        }

        internal static string JobsEchoKey(StaffInstance s) { return "staff.jobs:" + Sys.S(GameIds.Id(s)); }

        internal static string JobsCsv(StaffInstance s)
        {
            var parts = new List<string>();
            try { if (s.JobExclusions != null) foreach (var id in s.JobExclusions) parts.Add(Sys.S(id)); } catch (Exception) { }
            parts.Sort(StringComparer.Ordinal);
            return string.Join(",", parts);
        }

        static bool ApplyZoneDestroy(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var zm = StaffZonesManager.Instance;
            if (zm == null) { refuse = "no staff zones"; return false; }
            StaffZone z;
            if (!zm.TryGetZone(Sys.I(a.Get("zone")), out z) || z == null) { refuse = "no such zone"; return false; }
            zm.DestroyZone(z);
            return true;
        }
    }

    // ==================================================================== intercepts

    // ---- applicant pools: clients never generate or drop applicants themselves; the host's changes arrive as decisions

    [HarmonyPatch(typeof(JobApplicantPool), nameof(JobApplicantPool.Update))]
    static class Staff_PoolUpdate { static bool Prefix() { return !DecisionHub.BlockLocal; } }

    [HarmonyPatch(typeof(JobApplicantPool), nameof(JobApplicantPool.Fill))]
    static class Staff_PoolFill { static bool Prefix() { return !DecisionHub.BlockLocal; } }

    [HarmonyPatch(typeof(JobApplicantPool), nameof(JobApplicantPool.GenerateApplicant))]
    static class Staff_PoolGenerate { static bool Prefix(ref bool __result) { if (!DecisionHub.BlockLocal) return true; __result = false; return false; } }

    [HarmonyPatch(typeof(JobApplicantManager), nameof(JobApplicantManager.RefillAllPools))]
    static class Staff_RefillAll { static bool Prefix() { return !DecisionHub.BlockLocal; } }

    [HarmonyPatch(typeof(JobApplicantPool), nameof(JobApplicantPool.AddApplicant))]
    static class Staff_PoolAdd
    {
        internal static int Emits;   // EmitAdd calls so far (Staff_ExpertAdd: a base call already emitted)
        static bool Prefix() { return !DecisionHub.BlockLocal; }
        static void Postfix(JobApplicantPool __instance, bool jobAdvertApplicant)
        {
            Emits++;
            try { StaffSync.EmitAdd(__instance, jobAdvertApplicant); } catch (Exception ex) { CoopPlugin.Error("applicant add", ex); }
        }
    }

    // The expert pool (expedition staff) overrides AddApplicant and GenerateApplicant with its own native code, which the base
    // patches above do not cover (the Twitch pool's overrides are empty stubs shared with thousands of methods: not hooked). Run AV: the client's pool 0 (experts) generated its own applicants and missed the host's, so
    // the applicants scenario found pool 0 different from the start and both copies' "same applicant" hire took different
    // people (conflicts 91, n.staff +2).

    [HarmonyPatch(typeof(JobApplicantPoolExpert), nameof(JobApplicantPoolExpert.AddApplicant))]
    static class Staff_ExpertAdd
    {
        static bool Prefix(out int __state) { __state = Staff_PoolAdd.Emits; return !DecisionHub.BlockLocal; }
        static void Postfix(JobApplicantPool __instance, bool jobAdvertApplicant, int __state)
        {
            if (Staff_PoolAdd.Emits != __state) return;   // its native code called the base AddApplicant, which emitted
            try { StaffSync.EmitAdd(__instance, jobAdvertApplicant); } catch (Exception ex) { CoopPlugin.Error("expert applicant add", ex); }
        }
    }

    [HarmonyPatch(typeof(JobApplicantPoolExpert), nameof(JobApplicantPoolExpert.GenerateApplicant))]
    static class Staff_ExpertGenerate { static bool Prefix(ref bool __result) { if (!DecisionHub.BlockLocal) return true; __result = false; return false; } }

    [HarmonyPatch(typeof(JobApplicantPool), nameof(JobApplicantPool.RemoveApplicant))]
    static class Staff_PoolRemove
    {
        static bool Prefix(JobApplicantPool __instance, JobApplicant applicant)
        {
            if (DecisionHub.BlockLocal) return false;
            try { StaffSync.EmitRemove(__instance, applicant); } catch (Exception ex) { CoopPlugin.Error("applicant remove", ex); }
            return true;
        }
    }

    /// <summary>Native code shared with JobApplicantPoolTwitch.OnTwitchViewerStaffStartRaffle (museum/tools/patchcheck): this prefix
    /// also runs for a raffle start, so it must stay argument-free and correct for both.</summary>
    [HarmonyPatch(typeof(JobApplicantPool), nameof(JobApplicantPool.RemoveAllApplicants))]
    static class Staff_PoolClear
    {
        static bool Prefix(JobApplicantPool __instance)
        {
            if (DecisionHub.BlockLocal) return false;
            if (DecisionHub.HostLive) { int p = StaffSync.PoolIndex(__instance); if (p >= 0) DecisionHub.Emit("applicant.clear", Sys.S(p), new Sys.W().I(p).ToArray()); }
            return true;
        }
    }

    [HarmonyPatch(typeof(JobApplicantPool), nameof(JobApplicantPool.RequestJobAdvert))]
    static class Staff_JobAdvert
    {
        static bool Prefix(JobApplicantPool __instance, QualificationDefinition specialisation)
        {
            int p = StaffSync.PoolIndex(__instance);
            if (p < 0) return true;
            return !Sys.Op("staff.advert", "pool", Sys.S(p), "spec", Sys.S(GameIds.DefId(specialisation)));
        }
    }

    // ---- hire / reject (the CV panel's buttons; the game raises Staff/Hire and Staff/Reject from them)

    [HarmonyPatch(typeof(HireMenuCVUI), nameof(HireMenuCVUI.OnHire))]
    static class Staff_Hire
    {
        static bool Prefix(HireMenuCVUI __instance)
        {
            if (!Sys.Active) return true;
            try
            {
                var a = __instance.JobApplicant;
                var args = a != null ? StaffSync_Args(a) : null;
                int by = a != null ? HirePlace.ReservedBy(StaffSync.ApplicantKey(a)) : -1;
                var br = MuseumBridge.Instance;
                if (by >= 0 && br != null && by != br.LocalPlayer)
                {
                    Ui.CoopUi.Toast("Another player is placing that applicant", ToastKind.Warn);
                    Testing.Bot.Trace("[coop] hire of " + StaffSync.ApplicantKey(a) + " blocked here: player " + (by + 1) + " is placing it");
                    return false;
                }
                if (args == null)
                {
                    // an applicant in no shared pool (Twitch viewer staff, or one this copy made itself): it exists on this copy only
                    if (Runner.IsClient)
                    {
                        Ui.CoopUi.Toast("Only the host can hire this applicant in co-op (Twitch or local-only applicant)", ToastKind.Warn);
                        return false;
                    }
                    CoopPlugin.Say("[coop] host hired an applicant that is in no shared pool (Twitch?): clients will not get this staff member");
                    return true;
                }
                if (Runner.IsClient && br != null && by == br.LocalPlayer && OnOwnCursor(StaffSync.ApplicantKey(a)))
                {
                    // batch 30c: the host took this player's hire already and the applicant is on our cursor; a second press went out as
                    // a second HireStaff, which the host accepts for the same player (ApplyHire only refuses another player's), so the
                    // replay raised a second hire of the same applicant
                    Testing.Bot.Trace("[coop] hire of " + StaffSync.ApplicantKey(a) + ": already on this cursor, not asked again");
                    return false;
                }
                bool skip = Sys.Capture(ActionKind.HireStaff, args);
                Testing.Bot.Trace("[coop] hire press " + string.Join(",", args) + (skip ? ": request sent to the host" : ": hiring here"));
                if (!skip && Runner.IsHost && br != null) HirePlace.Reserve(StaffSync.ApplicantKey(a), br.LocalPlayer);   // on our cursor until dropped
                return !skip;
            }
            catch (Exception ex) { CoopPlugin.Error("hire intercept", ex); return true; }
        }
        static bool OnOwnCursor(string key)
        {
            try { var cm = CursorManager.Instance; return cm != null && HirePlace.FindMode(cm, key, false) != null; }
            catch (Exception) { return false; }
        }
        internal static string[] StaffSync_Args(JobApplicant a)
        {
            int p, l, i;
            if (!StaffSync.Locate(a, out p, out l, out i)) return null;
            return new[] { "pool", Sys.S(p), "list", Sys.S(l), "idx", Sys.S(i), "name", StaffSync.NameKey(a.Name) };
        }
    }

    [HarmonyPatch(typeof(HireMenuCVUI), nameof(HireMenuCVUI.OnReject))]
    static class Staff_Reject
    {
        static bool Prefix(HireMenuCVUI __instance)
        {
            if (!Sys.Active) return true;
            try
            {
                var a = __instance.JobApplicant;
                var args = a != null ? Staff_Hire.StaffSync_Args(a) : null;
                if (args == null) return true;
                var all = new List<string> { "op", "staff.reject" }; all.AddRange(args);
                return !Sys.Capture(ActionKind.GameSpecific, all.ToArray());
            }
            catch (Exception ex) { CoopPlugin.Error("reject intercept", ex); return true; }
        }
    }

    /// <summary>The CV's hire button queues Staff/Hire; its listener CharacterLogic.OnStaffHire creates the StaffInstance and its id
    /// [IL]. That listener cannot be hooked (ref-struct event), so the queued event is taken here and raised by StaffSync.HireQueued
    /// under the host's id counter.</summary>
    [HarmonyPatch(typeof(TPS.Game.UI.HireMenuCVUI), nameof(TPS.Game.UI.HireMenuCVUI.OnHire))]
    static class Staff_HireCreate
    {
        // Run BA: "hire create" named no applicant, because OnHire clears the panel's JobApplicant before the postfix. With a null
        // applicant the host sent no staff.hire (clients then created the staff member under their own id after 10 s: one extra
        // n.staff on the client) and CheckOwnHire returned at once. The applicant is now taken in the prefix.
        static JobApplicant _ap;
        const int HireRaiseFrames = 3;
        static void Prefix(TPS.Game.UI.HireMenuCVUI __instance, out Sys.Tap __state)
        {
            __state = Runner.Session != null ? Sys.Mark() : default(Sys.Tap);
            try { _ap = __state.Valid ? __instance.JobApplicant : null; } catch (Exception) { _ap = null; }
        }
        static void Postfix(TPS.Game.UI.HireMenuCVUI __instance, Sys.Tap __state)
        {
            if (!__state.Valid) return;
            try
            {
                JobApplicant ap = _ap; _ap = null;
                try { if (ap == null) ap = __instance.JobApplicant; } catch (Exception) { }
                var ev = EventStash.TakeLast(__state, "Staff+Hire", "HireCompleted");
                if (Runner.IsHost) Testing.Bot.Trace("[coop] hire create: OnHire on the host " + (ev != null ? "queued its Staff/Hire" : "queued nothing") + " (applicant " + StaffSync.ApplicantKey(ap) + ", applying " + MuseumBridge.Applying + ", cursor " + HirePlace.CursorReport() + ")");
                if (ev != null && Runner.IsHost)
                {
                    // Runs BD-BG: the game aborted the host's own pickup (AbortPickup from OnHUDFocusChanged/CursorUpdate) within ms
                    // of the press: the stashed Staff/Hire was raised inside OnHire, so the place cursor was pushed while the CV menu
                    // was still open and closing. In the game the event is processed later. Raise it a few frames later, as the
                    // game's own queue would, after the menu's focus has settled.
                    BuildNet.LaterFrames(HireRaiseFrames, () =>
                    {
                        try { StaffSync.HireQueued(ap, ev); HirePlace.CheckOwnHire(ap); }
                        catch (Exception ex) { CoopPlugin.Error("hire create (deferred)", ex); }
                    });
                }
                else if (ev != null) StaffSync.HireQueued(ap, ev);
                else if (Runner.IsHost && Sys.Active) Testing.Bot.Trace("[coop] hire: OnHire queued no Staff/Hire event here (applicant " + StaffSync.ApplicantKey(ap) + ")");
            }
            catch (Exception ex) { CoopPlugin.Error("hire create", ex); }
        }
    }

    /// <summary>Host: every staff member added during a session is announced (staff.hired) so clients check their copy has the same id
    /// (and map it if not). Load-time adds happen before a session is live, so they are not announced [guess].</summary>
    [HarmonyPatch(typeof(StaffManager), nameof(StaffManager.AddStaff))]
    static class Staff_Added
    {
        static void Postfix(StaffInstance staff)
        {
            if (Runner.Session == null || staff == null) return;
            try { StaffSync.OnStaffAdded(staff); } catch (Exception ex) { CoopPlugin.Error("staff added", ex); }
        }
    }

    // ---- fire: the confirmation lambda. Whether the answer was "yes" is not visible, so the intercept lets it run and looks at
    // what it raised: a queued Staff/Fire means confirmed. Client: drop the queued events and request; host: broadcast as done.

    [HarmonyPatch(typeof(InspectorMenuStaff.__c__DisplayClass47_0), nameof(InspectorMenuStaff.__c__DisplayClass47_0._OnFired_b__0))]
    static class Staff_FireConfirm
    {
        static void Prefix(out Sys.Tap __state) { __state = Sys.Active ? Sys.Mark() : default(Sys.Tap); }
        static void Postfix(InspectorMenuStaff.__c__DisplayClass47_0 __instance, Sys.Tap __state)
        {
            if (!__state.Valid) return;
            try
            {
                var s = __instance.staff;
                if (s == null) return;
                if (Runner.IsClient) { if (Sys.DropSince(__state) == 0) return; }
                else if (Sys.Mark().Deferred == __state.Deferred && Sys.Mark().Immediate == __state.Immediate) return;
                else if (StaffSync.IsFired(GameIds.HostId(s)))
                {
                    // a client fired this staff member first (applied here): a second Staff/Fire on someone already leaving
                    // seems to undo the first [guess, run AS], so drop what the host's own confirmation queued
                    int n = Sys.DropSince(__state);
                    CoopPlugin.Say("[coop] fire of staff " + GameIds.HostId(s) + " by the host: already leaving, dropped " + n + " event(s)");
                    return;
                }
                Sys.Capture(ActionKind.FireStaff, "staff", Sys.S(GameIds.HostId(s)));
                if (Runner.IsHost) StaffSync.MarkFired(GameIds.HostId(s));   // the host's own fire ran natively: a later one is a repeat
            }
            catch (Exception ex) { CoopPlugin.Error("fire intercept", ex); }
        }
    }

    // ---- salary

    [HarmonyPatch(typeof(StaffInstance), nameof(StaffInstance.SetSalary))]
    static class Staff_SetSalary
    {
        static bool Prefix(StaffInstance __instance, int salary, bool silent)
        {
            try
            {
                if (salary == __instance.Salary) return true;
                return !Sys.Capture(ActionKind.SetSalary, "staff", Sys.S(GameIds.HostId(__instance)), "salary", Sys.S(salary), "silent", Sys.S(silent));
            }
            catch (Exception ex) { CoopPlugin.Error("salary intercept", ex); return true; }
        }
    }

    [HarmonyPatch(typeof(StaffInstance), nameof(StaffInstance.GivePayrise))]
    static class Staff_Payrise
    {
        static bool Prefix(StaffInstance __instance, out bool __state)
        {
            __state = false;
            try
            {
                if (Sys.Op("staff.payrise", "staff", Sys.S(GameIds.HostId(__instance)))) return false;
                if (Runner.IsHost && Sys.Active) { Sys.SimDepth++; __state = true; }   // the nested SetSalary is part of this action
            }
            catch (Exception ex) { CoopPlugin.Error("payrise intercept", ex); }
            return true;
        }
        static void Finalizer(StaffInstance __instance, bool __state)
        {
            if (!__state) return;
            if (Sys.SimDepth > 0) Sys.SimDepth--;
            try { StaffSync.HostSalarySoon(__instance); }   // the host's own payrise: its resulting salary follows the broadcast
            catch (Exception ex) { CoopPlugin.Error("payrise salary", ex); }
        }
    }

    /// <summary>Rank recalculation and save restore set salaries as part of the simulation, not as a player action.</summary>
    [HarmonyPatch(typeof(StaffInstance), nameof(StaffInstance.CalculateRank))]
    static class Staff_RankScope
    {
        static void Prefix() { Sys.SimDepth++; }
        static void Finalizer() { if (Sys.SimDepth > 0) Sys.SimDepth--; }
    }

    // ---- training

    [HarmonyPatch(typeof(WidgetStaffQualificationUI), nameof(WidgetStaffQualificationUI.TrainStaff))]
    static class Staff_TrainA
    {
        static bool Prefix(WidgetStaffQualificationUI __instance)
        {
            try
            {
                var s = __instance._staff; var q = __instance._qualification;
                if (s == null || q == null) return true;
                return !Sys.Capture(ActionKind.TrainStaff, "staff", Sys.S(GameIds.HostId(s)), "qual", Sys.S(GameIds.DefId(q.Definition)));
            }
            catch (Exception ex) { CoopPlugin.Error("train intercept", ex); return true; }
        }
    }

    [HarmonyPatch(typeof(WidgetQualificationUI), nameof(WidgetQualificationUI.TrainStaff))]
    static class Staff_TrainB
    {
        static bool Prefix(WidgetQualificationUI __instance)
        {
            try
            {
                var s = __instance._staff; var q = __instance._qualification;
                if (s == null || q == null) return true;
                return !Sys.Capture(ActionKind.TrainStaff, "staff", Sys.S(GameIds.HostId(s)), "qual", Sys.S(GameIds.DefId(q.Definition)));
            }
            catch (Exception ex) { CoopPlugin.Error("train intercept", ex); return true; }
        }
    }

    /// <summary>Cancel-training confirmation (InspectorMenuStaff.OnToggleTraining's lambda): same "did it raise anything" test as fire.</summary>
    [HarmonyPatch(typeof(InspectorMenuStaff), nameof(InspectorMenuStaff._OnToggleTraining_b__48_0))]
    static class Staff_TrainCancel
    {
        static void Prefix(out Sys.Tap __state) { __state = Sys.Active ? Sys.Mark() : default(Sys.Tap); }
        static void Postfix(InspectorMenuStaff __instance, Sys.Tap __state)
        {
            if (!__state.Valid) return;
            try
            {
                var s = __instance.Inspected();
                if (s == null) return;
                if (Runner.IsClient) { if (Sys.DropSince(__state) == 0) return; }
                else if (Sys.Mark().Deferred == __state.Deferred) return;
                Sys.Op("staff.traincancel", "staff", Sys.S(GameIds.HostId(s)));
            }
            catch (Exception ex) { CoopPlugin.Error("train cancel intercept", ex); }
        }
    }

    static class InspectorExt
    {
        /// <summary>The staff member an inspector shows [IL: InspectorMenuStaff._staff].</summary>
        public static StaffInstance Inspected(this InspectorMenuStaff m)
        {
            try { var e = m._staff; return e; } catch (Exception) { return null; }
        }
    }

    // ---- zones and job exclusions

    [HarmonyPatch(typeof(StaffInstance), nameof(StaffInstance.AssignZoneID))]
    static class Staff_AssignZone
    {
        static bool Prefix(StaffInstance __instance, int zoneID)
        {
            try
            {
                if (zoneID == __instance.ZoneID) return true;
                return !Sys.Capture(ActionKind.AssignStaffJob, "staff", Sys.S(GameIds.HostId(__instance)), "zone", Sys.S(zoneID));
            }
            catch (Exception ex) { CoopPlugin.Error("zone assign intercept", ex); return true; }
        }
    }

    [HarmonyPatch(typeof(StaffZonesManager), nameof(StaffZonesManager.DestroyZone))]
    static class Staff_DestroyZone
    {
        static bool Prefix(StaffZone zone, out bool __state)
        {
            __state = false;
            if (zone == null) return true;
            try { return Sys.RunOp(out __state, "zone.destroy", "zone", Sys.S(zone.ZoneID)); }   // the staff it unassigns are part of it
            catch (Exception ex) { CoopPlugin.Error("zone destroy intercept", ex); return true; }
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

}
