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

    /// <summary>A job applicant (no Entity.ID) as the host keyed it: staff type, index in that type's pool when the snapshot was made, and the key.</summary>
    public sealed class BindApplicant
    {
        public string Type = "";
        public int Index;
        public string Key = "";
    }

    /// <summary>The list of host NetIds that travels in the snapshot, after the save bytes.</summary>
    public sealed class BindManifest
    {
        public int Epoch;
        public readonly List<BindEntry> Entries = new List<BindEntry>();
        /// <summary>The host's applicant keys (assigned once when the applicant appeared, never renumbered).</summary>
        public readonly List<BindApplicant> Applicants = new List<BindApplicant>();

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
            w.Flush();
            return ms.ToArray();
        }

        /// <summary>Throws on truncated or absurd data (the caller treats that as a bad snapshot).</summary>
        public static BindManifest Decode(byte[] data)
        {
            var r = new BinaryReader(new MemoryStream(data));
            var m = new BindManifest { Epoch = r.ReadInt32() };
            int n = r.ReadInt32();
            if (n < 0 || n > 5000000) throw new InvalidDataException("bad manifest count " + n);
            for (int i = 0; i < n; i++)
                m.Entries.Add(new BindEntry { NetId = r.ReadInt32(), Kind = r.ReadString(), GameId = r.ReadInt32(), Def = r.ReadString(), X = r.ReadSingle(), Y = r.ReadSingle(), Z = r.ReadSingle() });
            int na = r.ReadInt32();
            if (na < 0 || na > 5000000) throw new InvalidDataException("bad applicant count " + na);
            for (int i = 0; i < na; i++) m.Applicants.Add(new BindApplicant { Type = r.ReadString(), Index = r.ReadInt32(), Key = r.ReadString() });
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
}
