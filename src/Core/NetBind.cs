using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TwoPointCoop.Core
{
    /// <summary>One synced object as the host saw it when it made the snapshot: its NetId plus what survives a save/load round trip.</summary>
    public sealed class BindEntry
    {
        public int NetId;
        /// <summary>"room", "item", "staff" or "patient".</summary>
        public string Kind = "";
        /// <summary>The game's own Entity.ID. It is a serialized field and the counter is saved too, so a client that loads the
        /// host's save bytes sees the same value on the same object (see docs/BRIDGE.md). 0 = unknown.</summary>
        public int GameId;
        /// <summary>Definition name (rooms, items, staff, patients); "" = do not compare.</summary>
        public string Def = "";
        public float X, Y, Z;
    }

    /// <summary>A job applicant (no Entity.ID) as the host keyed it: staff type, index in that type's pool when the snapshot was made,
    /// the key, and everything the game needs to build the same applicant (null in an old manifest).</summary>
    public sealed class BindApplicant
    {
        public string Type = "";
        public int Index;
        public string Key = "";
        public ApplicantData Data;
    }

    /// <summary>Everything random about a JobApplicant that the hire menu shows or the hired Staff inherits: staff definition, sex,
    /// rank, happiness, experience, recruitment fee percentage, name (localisation terms + player rename), traits and qualification
    /// slots. Salary and fee are derived from these by the game (JobApplicant.Salary / RecruitmentFee). Looks (skin, hair, modules)
    /// are not carried: the client rolls them locally for the carried sex. Game-free so it can be tested.</summary>
    public sealed class ApplicantData
    {
        public sealed class Qual { public string Def = ""; public bool Complete; public float Points; }

        public string Def = "";
        public int Sex, Rank;
        public float Happiness, Experience, FeePct;
        public string First = "", Last = "", User = "", Flavour = "";
        public readonly List<string> Traits = new List<string>();
        public readonly List<Qual> Quals = new List<Qual>();

        public void Write(BinaryWriter w)
        {
            w.Write(Def ?? ""); w.Write(Sex); w.Write(Rank); w.Write(Happiness); w.Write(Experience); w.Write(FeePct);
            w.Write(First ?? ""); w.Write(Last ?? ""); w.Write(User ?? ""); w.Write(Flavour ?? "");
            w.Write(Traits.Count); foreach (string t in Traits) w.Write(t ?? "");
            w.Write(Quals.Count); foreach (Qual q in Quals) { w.Write(q.Def ?? ""); w.Write(q.Complete); w.Write(q.Points); }
        }

        public static ApplicantData Read(BinaryReader r)
        {
            var d = new ApplicantData { Def = r.ReadString(), Sex = r.ReadInt32(), Rank = r.ReadInt32(), Happiness = r.ReadSingle(), Experience = r.ReadSingle(), FeePct = r.ReadSingle() };
            d.First = r.ReadString(); d.Last = r.ReadString(); d.User = r.ReadString(); d.Flavour = r.ReadString();
            int nt = r.ReadInt32(); if (nt < 0 || nt > 64) throw new InvalidDataException("bad trait count " + nt);
            for (int i = 0; i < nt; i++) d.Traits.Add(r.ReadString());
            int nq = r.ReadInt32(); if (nq < 0 || nq > 64) throw new InvalidDataException("bad qualification count " + nq);
            for (int i = 0; i < nq; i++) d.Quals.Add(new Qual { Def = r.ReadString(), Complete = r.ReadBoolean(), Points = r.ReadSingle() });
            return d;
        }

        public byte[] Encode() { var ms = new MemoryStream(); var w = new BinaryWriter(ms); Write(w); w.Flush(); return ms.ToArray(); }
        public static ApplicantData Decode(byte[] data) { return Read(new TwoPointCoop.Core.Net.SafeReader(new MemoryStream(data))); }

        /// <summary>Identity of an applicant for matching a loaded pool against the host's list: definition, sex, rank, name and
        /// experience (to 0.01). Two applicants with the same fingerprint are interchangeable for a hire.</summary>
        public string Fingerprint()
        {
            return Def + "|" + Sex.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + Rank.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + First + "|" + Last + "|" + User + "|" + Math.Round(Experience, 2).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        public override string ToString() { return Def + " rank " + Rank + " " + First + "/" + Last + (User.Length > 0 ? " \"" + User + "\"" : "") + ", " + Traits.Count + " traits, " + Quals.Count + " quals"; }
    }

    /// <summary>One hospital plot (WorldState.HospitalPlots index) as the host has it.</summary>
    public sealed class BindPlot
    {
        public int Index;
        public bool Bought, Built;
    }

    /// <summary>The list of host NetIds that travels in the snapshot, after the save bytes.</summary>
    public sealed class BindManifest
    {
        public int Epoch;
        public readonly List<BindEntry> Entries = new List<BindEntry>();
        /// <summary>The host's applicant keys (assigned once when the applicant appeared, never renumbered).</summary>
        public readonly List<BindApplicant> Applicants = new List<BindApplicant>();
        /// <summary>The host's plot ownership (index in WorldState.HospitalPlots). Empty in an old manifest.</summary>
        public readonly List<BindPlot> Plots = new List<BindPlot>();
        /// <summary>The host metagame's kudosh (Metagame.TotalSilver); -1 = not sent.</summary>
        public int HostSilver = -1;
        /// <summary>S38-J1: NetIds of rooms in the host's blueprint edit that were closed before the edit. The loading copy's load-time
        /// cancel opens them (LeaveCurrentState :378); the client closes them again after the bind. Empty in an older manifest.</summary>
        public readonly List<int> ClosedInEdit = new List<int>();

        const int TailMagic = 0x32444E42;   // "BND2": applicant data, plots, silver follow the v1 layout

        public byte[] Encode()
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(Epoch); w.Write(Entries.Count);
            foreach (BindEntry e in Entries)
            {
                w.Write(e.NetId); w.Write(e.Kind ?? ""); w.Write(e.GameId); w.Write(e.Def ?? ""); w.Write(e.X); w.Write(e.Y); w.Write(e.Z);
            }
            w.Write(Applicants.Count);
            foreach (BindApplicant a in Applicants) { w.Write(a.Type ?? ""); w.Write(a.Index); w.Write(a.Key ?? ""); }
            w.Write(TailMagic);
            foreach (BindApplicant a in Applicants) { w.Write(a.Data != null); if (a.Data != null) a.Data.Write(w); }
            w.Write(Plots.Count);
            foreach (BindPlot p in Plots) { w.Write(p.Index); w.Write(p.Bought); w.Write(p.Built); }
            w.Write(HostSilver);
            w.Write(ClosedInEdit.Count);
            foreach (int id in ClosedInEdit) w.Write(id);
            w.Flush();
            return ms.ToArray();
        }

        /// <summary>Throws on truncated or absurd data (the caller treats that as a bad snapshot).</summary>
        public static BindManifest Decode(byte[] data)
        {
            var r = new TwoPointCoop.Core.Net.SafeReader(new MemoryStream(data));
            var m = new BindManifest { Epoch = r.ReadInt32() };
            int n = r.ReadInt32();
            if (n < 0 || n > 5000000) throw new InvalidDataException("bad manifest count " + n);
            for (int i = 0; i < n; i++)
                m.Entries.Add(new BindEntry { NetId = r.ReadInt32(), Kind = r.ReadString(), GameId = r.ReadInt32(), Def = r.ReadString(), X = r.ReadSingle(), Y = r.ReadSingle(), Z = r.ReadSingle() });
            int na = r.ReadInt32();
            if (na < 0 || na > 5000000) throw new InvalidDataException("bad applicant count " + na);
            for (int i = 0; i < na; i++) m.Applicants.Add(new BindApplicant { Type = r.ReadString(), Index = r.ReadInt32(), Key = r.ReadString() });
            if (r.BaseStream.Position >= r.BaseStream.Length) return m;   // v1 manifest: keys only
            if (r.ReadInt32() != TailMagic) throw new InvalidDataException("bad manifest tail");
            foreach (BindApplicant a in m.Applicants) if (r.ReadBoolean()) a.Data = ApplicantData.Read(r);
            int np = r.ReadInt32();
            if (np < 0 || np > 4096) throw new InvalidDataException("bad plot count " + np);
            for (int i = 0; i < np; i++) m.Plots.Add(new BindPlot { Index = r.ReadInt32(), Bought = r.ReadBoolean(), Built = r.ReadBoolean() });
            m.HostSilver = r.ReadInt32();
            if (r.BaseStream.Position >= r.BaseStream.Length) return m;   // before S38-J1: no rooms closed in edit
            int nc = r.ReadInt32();
            if (nc < 0 || nc > 4096) throw new InvalidDataException("bad closed-in-edit count " + nc);
            for (int i = 0; i < nc; i++) m.ClosedInEdit.Add(r.ReadInt32());
            return m;
        }
    }

    /// <summary>A local object the client could bind (what the mod found in the freshly loaded level).</summary>
    public sealed class BindCandidate<T> where T : class
    {
        public T Obj;
        public string Kind = "";
        public int GameId;
        public string Def = "";
        public float X, Y, Z;
    }

    public sealed class BindResult<T> where T : class
    {
        public readonly List<KeyValuePair<int, T>> Matched = new List<KeyValuePair<int, T>>();
        /// <summary>The host has these, this copy does not (cannot be fixed by destroying; ask for a resync).</summary>
        public readonly List<BindEntry> MissingLocal = new List<BindEntry>();
        /// <summary>This copy has these, the host does not (destroy or ignore: a mismatch must never be bound silently).</summary>
        public readonly List<BindCandidate<T>> Extra = new List<BindCandidate<T>>();
        public int ById, ByPosition;
        public bool Clean { get { return MissingLocal.Count == 0 && Extra.Count == 0; } }
        public string Summary()
        {
            return "matched " + Matched.Count + " (" + ById + " by game id, " + ByPosition + " by position), host-only " + MissingLocal.Count + ", client-only " + Extra.Count;
        }
    }

    /// <summary>
    /// Client-side matching of local objects to the host's NetIds. Game-free.
    /// Pass 1: same Kind, same GameId and a compatible Def (the normal case: Entity.ID survives the save).
    /// Pass 2: what is left, same Kind and Def, nearest first within <c>tolerance</c> metres (a save that renumbered ids).
    /// Nothing else is bound; leftovers go to MissingLocal / Extra. Each entry and each candidate is used at most once.
    /// </summary>
    public static class NetBinder
    {
        /// <summary>
        /// Host: one entry per live synced object for the snapshot manifest. Ids are assigned once per entity for the whole
        /// session (<see cref="NetIds{T}.Assign"/> keeps an existing id): a join or resync never renumbers, so clients already
        /// playing keep targeting the right objects. Only new objects get new ids; ids of objects no longer present are dropped
        /// (and never reused: the counter only goes up within an epoch). Entries are in candidate order.
        /// </summary>
        public static List<BindEntry> HostSync<T>(NetIds<T> ids, IList<BindCandidate<T>> live) where T : class
        {
            var entries = new List<BindEntry>(live.Count);
            var present = new HashSet<T>(live.Select(c => c.Obj));
            ids.Prune(o => !present.Contains(o));
            foreach (BindCandidate<T> c in live)
                entries.Add(new BindEntry { NetId = ids.Assign(c.Obj), Kind = c.Kind, GameId = c.GameId, Def = c.Def, X = c.X, Y = c.Y, Z = c.Z });
            return entries;
        }

        static bool DefOk(string a, string b) { return string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || string.Equals(a, b, StringComparison.Ordinal); }

        public static BindResult<T> Resolve<T>(BindManifest manifest, IList<BindCandidate<T>> candidates, float tolerance = 0.75f) where T : class
        {
            var res = new BindResult<T>();
            var freeE = new List<BindEntry>();
            var used = new bool[candidates.Count];
            var byKey = new Dictionary<string, List<int>>();
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates[i].GameId == 0) continue;
                string k = candidates[i].Kind + "#" + candidates[i].GameId;
                List<int> l; if (!byKey.TryGetValue(k, out l)) byKey[k] = l = new List<int>();
                l.Add(i);
            }
            var seenNet = new HashSet<int>();
            foreach (BindEntry e in manifest.Entries)
            {
                if (e.NetId <= 0 || !seenNet.Add(e.NetId)) continue;   // a bad or duplicate id is ignored, never bound twice
                int hit = -1;
                List<int> l;
                if (e.GameId != 0 && byKey.TryGetValue(e.Kind + "#" + e.GameId, out l))
                    foreach (int i in l) if (!used[i] && DefOk(e.Def, candidates[i].Def)) { hit = i; break; }
                if (hit >= 0) { used[hit] = true; res.Matched.Add(new KeyValuePair<int, T>(e.NetId, candidates[hit].Obj)); res.ById++; }
                else freeE.Add(e);
            }

            // Pass 2: nearest pairs first, so two identical neighbours do not cross over.
            var pairs = new List<KeyValuePair<float, int[]>>();
            for (int a = 0; a < freeE.Count; a++)
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (used[i] || candidates[i].Kind != freeE[a].Kind || !DefOk(freeE[a].Def, candidates[i].Def)) continue;
                    float dx = candidates[i].X - freeE[a].X, dy = candidates[i].Y - freeE[a].Y, dz = candidates[i].Z - freeE[a].Z;
                    float d = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (d <= tolerance) pairs.Add(new KeyValuePair<float, int[]>(d, new[] { a, i }));
                }
            var takenE = new bool[freeE.Count];
            foreach (var p in pairs.OrderBy(p => p.Key).ThenBy(p => freeE[p.Value[0]].NetId))
            {
                int a = p.Value[0], i = p.Value[1];
                if (takenE[a] || used[i]) continue;
                takenE[a] = true; used[i] = true;
                res.Matched.Add(new KeyValuePair<int, T>(freeE[a].NetId, candidates[i].Obj)); res.ByPosition++;
            }
            for (int a = 0; a < freeE.Count; a++) if (!takenE[a]) res.MissingLocal.Add(freeE[a]);
            for (int i = 0; i < candidates.Count; i++) if (!used[i]) res.Extra.Add(candidates[i]);
            return res;
        }
    }
    /// <summary>A local job applicant the client could key: its pool type, index in that pool, and its fingerprint.</summary>
    public sealed class ApplicantCandidate<T> where T : class
    {
        public T Obj;
        public string Type = "";
        public int Index;
        public string Fingerprint = "";
    }

    public sealed class ApplicantMatch<T> where T : class
    {
        /// <summary>Host entry -> local applicant.</summary>
        public readonly List<KeyValuePair<BindApplicant, T>> Matched = new List<KeyValuePair<BindApplicant, T>>();
        /// <summary>The host has these and this copy does not: create them from <see cref="BindApplicant.Data"/>.</summary>
        public readonly List<BindApplicant> MissingLocal = new List<BindApplicant>();
        /// <summary>This copy has these and the host does not: remove them (they could never be hired through the host).</summary>
        public readonly List<ApplicantCandidate<T>> Extra = new List<ApplicantCandidate<T>>();
        public int ByIndex, ByFingerprint;
        public string Summary(int hostCount)
        {
            return "applicants host " + hostCount + ": matched " + Matched.Count + " (" + ByIndex + " by pool index, " + ByFingerprint + " by data), host-only " + MissingLocal.Count + ", client-only " + Extra.Count;
        }
    }

    /// <summary>Plot ownership difference between the host's manifest and this copy (game-free).</summary>
    public sealed class PlotDiff
    {
        /// <summary>Plots the host owns and this copy does not.</summary>
        public readonly List<int> BuyHere = new List<int>();
        /// <summary>Plots this copy owns and the host does not (not repaired: the host's save never sells, only logged).</summary>
        public readonly List<int> OnlyHere = new List<int>();
        /// <summary>Same ownership, different build state (a plot still being built on one side).</summary>
        public readonly List<int> BuildState = new List<int>();
        public bool Clean { get { return BuyHere.Count == 0 && OnlyHere.Count == 0 && BuildState.Count == 0; } }

        public static PlotDiff Compare(IList<BindPlot> host, IList<BindPlot> local)
        {
            var d = new PlotDiff();
            var here = new Dictionary<int, BindPlot>();
            foreach (BindPlot p in local) here[p.Index] = p;
            foreach (BindPlot h in host)
            {
                BindPlot l;
                if (!here.TryGetValue(h.Index, out l)) { if (h.Bought) d.BuyHere.Add(h.Index); continue; }
                if (h.Bought && !l.Bought) d.BuyHere.Add(h.Index);
                else if (!h.Bought && l.Bought) d.OnlyHere.Add(h.Index);
                else if (h.Built != l.Built) d.BuildState.Add(h.Index);
            }
            return d;
        }

        /// <summary>"0,1,3" for the bought plots in a list (for logs).</summary>
        public static string Owned(IList<BindPlot> plots)
        {
            var s = plots.Where(p => p.Bought).Select(p => p.Index.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            return s.Length == 0 ? "none" : string.Join(",", s);
        }
    }

    /// <summary>
    /// Client-side keying of the loaded job applicant pools against the host's manifest. Game-free.
    /// Pass 1: same type and pool index, and the fingerprint agrees (or the host sent no data: an old manifest keys by index).
    /// Pass 2: what is left, same type and fingerprint anywhere in the pool. Leftovers: host-only (create from data), client-only.
    /// </summary>
    public static class ApplicantMatcher
    {
        public static ApplicantMatch<T> Match<T>(IList<BindApplicant> host, IList<ApplicantCandidate<T>> local) where T : class
        {
            var res = new ApplicantMatch<T>();
            var used = new bool[local.Count];
            var left = new List<BindApplicant>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (BindApplicant h in host)
            {
                if (string.IsNullOrEmpty(h.Key) || !seen.Add(h.Key)) continue;
                int hit = -1;
                for (int i = 0; i < local.Count; i++)
                    if (!used[i] && local[i].Type == h.Type && local[i].Index == h.Index && (h.Data == null || h.Data.Fingerprint() == local[i].Fingerprint)) { hit = i; break; }
                if (hit >= 0) { used[hit] = true; res.Matched.Add(new KeyValuePair<BindApplicant, T>(h, local[hit].Obj)); res.ByIndex++; }
                else left.Add(h);
            }
            foreach (BindApplicant h in left)
            {
                int hit = -1;
                if (h.Data != null)
                {
                    string fp = h.Data.Fingerprint();
                    for (int i = 0; i < local.Count; i++) if (!used[i] && local[i].Type == h.Type && local[i].Fingerprint == fp) { hit = i; break; }
                }
                if (hit >= 0) { used[hit] = true; res.Matched.Add(new KeyValuePair<BindApplicant, T>(h, local[hit].Obj)); res.ByFingerprint++; }
                else res.MissingLocal.Add(h);
            }
            for (int i = 0; i < local.Count; i++) if (!used[i]) res.Extra.Add(local[i]);
            return res;
        }
    }
}
