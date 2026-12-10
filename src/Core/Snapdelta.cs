using System;
using System.Collections.Generic;
using System.IO;
using TwoPointCoop.Core.Net;

namespace TwoPointCoop.Core
{
    /// <summary>One snapshot as a numbered whole: what the host made (keyframe) or what a delta rebuilds.</summary>
    public sealed class SnapFrame
    {
        public int Seq;
        public string Area = "";
        public double HostTime, GameHours;
        public List<EntityState> Entities = new List<EntityState>();
        // Make's NetId map of this frame as a base, kept for the next player and snapshot that use it (the same list, the
        // same count: entities of a kept frame are not changed in place). Null Index with IndexOf set: a duplicate NetId.
        internal Dictionary<int, EntityState> Index;
        internal List<EntityState> IndexOf;
        internal int IndexCount = -1;
    }

    /// <summary>One entity in a delta: which fields follow (Mask) and their values. A NetId the base lacks carries every field.</summary>
    public sealed class DeltaEntity
    {
        public int NetId;
        public byte Mask;
        /// <summary>For FProps: the property names that are gone.</summary>
        public List<string> RemovedProps = new List<string>();
        /// <summary>The values of the fields in Mask (Make: the current frame's entity; ReadBody: a partial one: Props holds only the changed ones).</summary>
        public EntityState Values;
    }

    /// <summary>The body of a SnapDelta message: NetIds of the base frame that are gone, entities changed or new.</summary>
    public sealed class DeltaBody
    {
        public List<int> Removed = new List<int>();
        public List<DeltaEntity> Entities = new List<DeltaEntity>();
    }

    /// <summary>
    /// Snapshots as a baseline plus the changes since it. Game-free.
    ///
    /// The host numbers each snapshot (Seq). A keyframe is a Snapshot message with a trailing Seq block. A delta
    /// (MsgType.SnapDelta) names the frame it is based on (BaseSeq): one the joined copy acknowledged. It lists the
    /// base frame's NetIds that are gone, and the entities whose fields changed (NetId, field mask, the changed
    /// fields) or are new (every field). The joined copy rebuilds the full list from its copy of the base frame, so
    /// the game layer never sees a delta.
    ///
    /// The host keeps, per player, the frames exactly as that player will rebuild them (it decodes and merges its own
    /// delta with the same code), so thresholds never add up: a moving entity's position is at most PosMetres off, and
    /// an entity that stands still is always exact.
    /// </summary>
    public static class Snapdelta
    {
        /// <summary>Game-message topics for the acknowledgement (Values["s"] = the frame number) and the request for a keyframe.</summary>
        public const string AckTopic = "snapack", KeyTopic = "snapkey";
        /// <summary>Tag of the optional Snapshot block that carries the keyframe's number.</summary>
        public const byte SeqBlockTag = 0x53;
        /// <summary>A moving entity's position is resent when it is more than this far (m) from what the joined copy has.</summary>
        public const float PosMetres = 0.02f;
        /// <summary>A keyframe at least this often (s), whatever happens.</summary>
        public const double KeyEverySeconds = 10;
        /// <summary>No acknowledgement for this long (s) while sending: the next one is a keyframe.</summary>
        public const double AckWindowSeconds = 2;
        /// <summary>Frames each side keeps per player.</summary>
        public const int KeepFrames = 64;
        /// <summary>A delta that changes at least this share of the entities goes as a keyframe.</summary>
        public const double KeyShare = 0.9;

        public const byte FPos = 1, FKind = 2, FProps = 4;
        /// <summary>Set on an entity the base does not have; the other fields follow in full.</summary>
        public const byte FNew = 8;
        const byte AllFields = FPos | FKind | FProps | FNew;

        // ---------------------------------------------------------------- comparing

        static bool SameProps(Dictionary<string, string> a, Dictionary<string, string> b)
        {
            if (a.Count != b.Count) return false;
            foreach (var kv in a)
            {
                string v;
                if (!b.TryGetValue(kv.Key, out v) || v != kv.Value) return false;
            }
            return true;
        }

        /// <summary>The fields of c that differ from b (what the joined copy has).</summary>
        public static byte Diff(EntityState b, EntityState c)
        {
            byte m = 0;
            if (b.X != c.X || b.Y != c.Y || b.Z != c.Z || b.Moving != c.Moving)
            {
                float dx = b.X - c.X, dy = b.Y - c.Y, dz = b.Z - c.Z;
                if (b.Moving != c.Moving || !c.Moving || dx * dx + dy * dy + dz * dz > PosMetres * PosMetres || float.IsNaN(dx + dy + dz)) m |= FPos;
            }
            if ((b.Kind ?? "") != (c.Kind ?? "")) m |= FKind;
            if (!SameProps(b.Props, c.Props)) m |= FProps;
            return m;
        }

        // ---------------------------------------------------------------- the wire (called from Protocol)

        static void WriteFields(BinaryWriter w, byte mask, EntityState e, List<string> removed)
        {
            if ((mask & FPos) != 0) { w.Write(e.X); w.Write(e.Y); w.Write(e.Z); w.Write(e.Moving); }
            if ((mask & FKind) != 0) w.Write(e.Kind ?? "");
            if ((mask & FProps) != 0)
            {
                // a new entity carries all its properties; a changed one only the set or changed ones, then the gone names
                w.Write((ushort)e.Props.Count);
                foreach (var kv in e.Props) { w.Write(kv.Key ?? ""); w.Write(kv.Value ?? ""); }
                w.Write((ushort)removed.Count);
                foreach (string k in removed) w.Write(k ?? "");
            }
        }

        static void ReadFields(BinaryReader r, byte mask, DeltaEntity du, Func<string> readText)
        {
            EntityState e = du.Values;
            if ((mask & FPos) != 0) { e.X = r.ReadSingle(); e.Y = r.ReadSingle(); e.Z = r.ReadSingle(); e.Moving = r.ReadBoolean(); }
            if ((mask & FKind) != 0) e.Kind = readText();
            if ((mask & FProps) != 0)
            {
                int n = r.ReadUInt16();
                for (int i = 0; i < n; i++) { string k = readText(); e.Props[k] = readText(); }
                int gone = r.ReadUInt16();
                for (int i = 0; i < gone; i++) du.RemovedProps.Add(readText());
            }
        }

        public static void WriteBody(BinaryWriter w, DeltaBody d)
        {
            w.Write(d.Removed.Count);
            foreach (int id in d.Removed) w.Write(id);
            w.Write(d.Entities.Count);
            foreach (DeltaEntity du in d.Entities)
            {
                w.Write(du.NetId);
                byte mask = (du.Mask & FNew) != 0 ? AllFields : du.Mask;
                w.Write(mask);
                WriteFields(w, mask, du.Values, du.RemovedProps);
            }
        }

        const int MaxBody = 100000;

        public static DeltaBody ReadBody(BinaryReader r, Func<string> readText)
        {
            var d = new DeltaBody();
            int removed = r.ReadInt32();
            if (removed < 0 || removed > MaxBody) throw new InvalidDataException("Bad list length " + removed);
            for (int i = 0; i < removed; i++) d.Removed.Add(r.ReadInt32());
            int n = r.ReadInt32();
            if (n < 0 || n > MaxBody) throw new InvalidDataException("Bad list length " + n);
            for (int i = 0; i < n; i++)
            {
                var du = new DeltaEntity { NetId = r.ReadInt32() };
                du.Mask = r.ReadByte();
                if ((du.Mask & ~AllFields) != 0) throw new InvalidDataException("Unknown snapshot delta fields " + du.Mask);
                du.Values = new EntityState { NetId = du.NetId };
                ReadFields(r, du.Mask, du, readText);
                d.Entities.Add(du);
            }
            return d;
        }

        // ---------------------------------------------------------------- making and merging

        static Dictionary<int, EntityState> IndexOfFrame(SnapFrame b)
        {
            if (!ReferenceEquals(b.IndexOf, b.Entities) || b.IndexCount != b.Entities.Count)
            {
                var map = new Dictionary<int, EntityState>(b.Entities.Count);
                bool dup = false;
                for (int i = 0; i < b.Entities.Count && !dup; i++) { int id = b.Entities[i].NetId; if (map.ContainsKey(id)) dup = true; else map[id] = b.Entities[i]; }
                b.Index = dup ? null : map; b.IndexOf = b.Entities; b.IndexCount = b.Entities.Count;
            }
            return b.Index;
        }

        /// <summary>
        /// Host: the delta that turns base (as the joined copy has it) into cur, or null when a NetId is twice in either
        /// frame (then a keyframe goes instead).
        /// </summary>
        public static DeltaBody Make(SnapFrame b, SnapFrame cur)
        {
            Dictionary<int, EntityState> baseIx = IndexOfFrame(b);
            if (baseIx == null) return null;   // a NetId twice in the base
            var d = new DeltaBody();
            var seen = new HashSet<int>();
            foreach (EntityState c in cur.Entities)
            {
                if (!seen.Add(c.NetId)) return null;
                EntityState old;
                if (baseIx.TryGetValue(c.NetId, out old))
                {
                    byte mask = Diff(old, c);
                    if (mask == 0) continue;
                    var du = new DeltaEntity { NetId = c.NetId, Mask = mask, Values = c };
                    if ((mask & FProps) != 0)
                    {
                        // only the changed or new properties travel; the gone ones are named
                        var part = new EntityState { NetId = c.NetId, Kind = c.Kind, X = c.X, Y = c.Y, Z = c.Z, Moving = c.Moving };
                        foreach (var kv in c.Props) { string ov; if (!old.Props.TryGetValue(kv.Key, out ov) || ov != kv.Value) part.Props[kv.Key] = kv.Value; }
                        foreach (var kv in old.Props) if (!c.Props.ContainsKey(kv.Key)) du.RemovedProps.Add(kv.Key);
                        du.Values = part;
                    }
                    d.Entities.Add(du);
                }
                else d.Entities.Add(new DeltaEntity { NetId = c.NetId, Mask = AllFields, Values = c });
            }
            foreach (EntityState e in b.Entities) if (!seen.Contains(e.NetId)) d.Removed.Add(e.NetId);
            return d;
        }

        /// <summary>
        /// Both sides: the full list a delta makes of base (base order, then new entities in delta order). Throws on a
        /// NetId the base does not have (removed or changed). Unchanged entities are the same objects as in base.
        /// </summary>
        public static List<EntityState> Merge(SnapFrame b, DeltaBody d)
        {
            Dictionary<int, EntityState> baseIx = IndexOfFrame(b);
            if (baseIx == null) throw new InvalidDataException("Duplicate NetId in the base frame");
            var removed = new HashSet<int>();
            foreach (int id in d.Removed) { if (!baseIx.ContainsKey(id)) throw new InvalidDataException("Bad removed NetId " + id + " in snapshot delta"); removed.Add(id); }
            var changed = new Dictionary<int, DeltaEntity>();
            var added = new List<DeltaEntity>();
            foreach (DeltaEntity du in d.Entities)
            {
                if ((du.Mask & FNew) != 0) { if (baseIx.ContainsKey(du.NetId)) throw new InvalidDataException("NetId " + du.NetId + " is not new in snapshot delta"); added.Add(du); }
                else { if (!baseIx.ContainsKey(du.NetId) || removed.Contains(du.NetId)) throw new InvalidDataException("Bad NetId " + du.NetId + " in snapshot delta"); changed[du.NetId] = du; }
            }
            var result = new List<EntityState>(b.Entities.Count + added.Count);
            foreach (EntityState e in b.Entities)
            {
                if (removed.Contains(e.NetId)) continue;
                DeltaEntity du;
                if (!changed.TryGetValue(e.NetId, out du)) { result.Add(e); continue; }
                EntityState u = e.Copy();
                EntityState v = du.Values;
                if ((du.Mask & FPos) != 0) { u.X = v.X; u.Y = v.Y; u.Z = v.Z; u.Moving = v.Moving; }
                if ((du.Mask & FKind) != 0) u.Kind = v.Kind;
                if ((du.Mask & FProps) != 0)
                {
                    foreach (string k in du.RemovedProps) u.Props.Remove(k);
                    foreach (var kv in v.Props) u.Props[kv.Key] = kv.Value;
                }
                result.Add(u);
            }
            foreach (DeltaEntity du in added) result.Add(du.Values);
            return result;
        }

        /// <summary>The Snapshot message that carries a frame whole (a keyframe), or a frame rebuilt from a delta.</summary>
        public static Message AsSnapshot(SnapFrame f)
        {
            return new Message { Type = MsgType.Snapshot, Area = f.Area, Entities = f.Entities, HasClock = true, HostTime = f.HostTime, HostGameHours = f.GameHours, Seq = f.Seq };
        }
    }

    /// <summary>
    /// Host side of the delta protocol: one link per connection. A keyframe goes to a player who never acknowledged one (an older build,
    /// switch off there), after ForceKey (join, after its load, when it asks), when its base is unknown or in another area,
    /// without an acknowledgement for AckWindowSeconds, and every KeyEverySeconds.
    /// </summary>
    public sealed class SnapdeltaHost
    {
        sealed class Link
        {
            public bool Capable, ForceKey = true;
            public int Base = -1;
            public double LastAckAt, LastKeyAt = double.MinValue;
            public readonly SortedDictionary<int, SnapFrame> Sent = new SortedDictionary<int, SnapFrame>();
        }

        readonly Dictionary<int, Link> _links = new Dictionary<int, Link>();
        int _seq;
        int _keyDecodedSeq = -1;
        SnapFrame _keyDecoded;
        public int Keys, Deltas, Acks, KeysAsked, AckWindowKeys;
        public long KeyBytes, DeltaBytes;

        public int NextSeq() { return ++_seq; }

        Link L(int conn) { Link l; if (!_links.TryGetValue(conn, out l)) _links[conn] = l = new Link(); return l; }

        public void Drop(int conn) { _links.Remove(conn); }
        public void Clear() { _links.Clear(); }
        public void ForceKey(int conn) { L(conn).ForceKey = true; }
        public void AskedKey(int conn) { KeysAsked++; L(conn).ForceKey = true; }
        public bool Capable(int conn) { Link l; return _links.TryGetValue(conn, out l) && l.Capable; }

        /// <summary>The player has frame seq: it becomes the base of the next delta.</summary>
        public void Ack(int conn, int seq, double now)
        {
            Link l = L(conn);
            Acks++;
            l.Capable = true;
            l.LastAckAt = now;
            if (seq <= l.Base || !l.Sent.ContainsKey(seq)) return;
            l.Base = seq;
            var old = new List<int>();
            foreach (int s in l.Sent.Keys) { if (s >= seq) break; old.Add(s); }
            foreach (int s in old) l.Sent.Remove(s);
        }

        /// <summary>What to send this player for frame f: a delta, or the keyframe (made once by key for everyone).</summary>
        public byte[] For(int conn, SnapFrame f, Func<byte[]> key, double now, out bool isKey)
        {
            Link l = L(conn);
            SnapFrame b = null;
            bool sendKey = !l.Capable || l.ForceKey || l.Base < 0 || !l.Sent.TryGetValue(l.Base, out b) || b.Area != f.Area
                || now - l.LastKeyAt >= Snapdelta.KeyEverySeconds;
            if (!sendKey && now - l.LastAckAt > Snapdelta.AckWindowSeconds) { sendKey = true; AckWindowKeys++; l.LastAckAt = now; }
            byte[] data = null;
            SnapFrame keep = f;
            if (!sendKey)
            {
                DeltaBody d = Snapdelta.Make(b, f);
                if (d == null || d.Entities.Count >= Math.Max(1, f.Entities.Count * Snapdelta.KeyShare)) sendKey = true;
                else
                {
                    data = Protocol.Encode(new Message { Type = MsgType.SnapDelta, Area = f.Area, HasClock = true, HostTime = f.HostTime, HostGameHours = f.GameHours, Seq = f.Seq, BaseSeq = b.Seq, Delta = d });
                    // what the player will have: the same decode and merge it runs, so the two never drift apart
                    Message back = Protocol.Decode(data);
                    keep = new SnapFrame { Seq = f.Seq, Area = f.Area, HostTime = f.HostTime, GameHours = back.HostGameHours, Entities = Snapdelta.Merge(b, back.Delta) };
                }
            }
            if (sendKey)
            {
                data = key();
                // what the player will have: the keyframe as it decodes
                if (_keyDecodedSeq != f.Seq) { Message back = Protocol.Decode(data); _keyDecodedSeq = f.Seq; _keyDecoded = new SnapFrame { Seq = f.Seq, Area = back.Area ?? "", HostTime = back.HostTime, GameHours = back.HostGameHours, Entities = back.Entities }; }
                keep = _keyDecoded;
                l.ForceKey = false; l.LastKeyAt = now;
                Keys++; KeyBytes += data.Length;
            }
            else { Deltas++; DeltaBytes += data.Length; }
            isKey = sendKey;
            l.Sent[f.Seq] = keep;
            int cap = l.Capable ? Snapdelta.KeepFrames : 4;
            while (l.Sent.Count > cap) { int first = -1; foreach (int s in l.Sent.Keys) { first = s; break; } l.Sent.Remove(first); if (first == l.Base) l.Base = -1; }
            return data;
        }

        public string Stats()
        {
            return "keyframes " + Keys + " (" + KeyBytes / 1024 + " KB), deltas " + Deltas + " (" + DeltaBytes / 1024 + " KB"
                + (Deltas > 0 ? ", avg " + DeltaBytes / Deltas + " B" : "") + "), acks " + Acks + ", keys asked " + KeysAsked + ", keys after a missed ack " + AckWindowKeys;
        }
    }

    /// <summary>Joined side: keeps the frames it rebuilt, merges deltas onto the one named, says what to acknowledge.</summary>
    public sealed class SnapdeltaClient
    {
        readonly SortedDictionary<int, SnapFrame> _frames = new SortedDictionary<int, SnapFrame>();
        int _newest = -1;
        public int Keys, Deltas, Stale, MissingBase;

        public void Clear() { _frames.Clear(); _newest = -1; }

        void Keep(SnapFrame f)
        {
            _frames[f.Seq] = f;
            if (f.Seq > _newest) _newest = f.Seq;
            while (_frames.Count > Snapdelta.KeepFrames) { int first = -1; foreach (int s in _frames.Keys) { first = s; break; } _frames.Remove(first); }
        }

        /// <summary>A keyframe (a Snapshot with a Seq): kept as a base. False when an older one than the newest kept.</summary>
        public bool OnKey(Message m)
        {
            if (m.Seq <= 0) return false;
            if (m.Seq <= _newest && _newest - m.Seq <= 2 * Snapdelta.KeepFrames) { Stale++; return false; }
            if (m.Seq < _newest) Clear();   // far behind the newest: the host started counting again
            Keys++;
            Keep(new SnapFrame { Seq = m.Seq, Area = m.Area ?? "", HostTime = m.HostTime, GameHours = m.HostGameHours, Entities = m.Entities });
            return true;
        }

        /// <summary>A delta: the rebuilt frame, or null (older than the newest: dropped; base unknown: ask for a keyframe).</summary>
        public SnapFrame OnDelta(Message m, out bool askKey)
        {
            askKey = false;
            if (m.Seq <= _newest) { Stale++; return null; }
            SnapFrame b;
            if (!_frames.TryGetValue(m.BaseSeq, out b) || b.Area != (m.Area ?? "")) { MissingBase++; askKey = true; return null; }
            
            var f = new SnapFrame { Seq = m.Seq, Area = m.Area ?? "", HostTime = m.HostTime, GameHours = m.HostGameHours, Entities = Snapdelta.Merge(b, m.Delta) };
            Deltas++;
            Keep(f);
            return f;
        }

        public string Stats() { return "keyframes " + Keys + ", deltas " + Deltas + ", stale " + Stale + ", base missing " + MissingBase; }
    }
}
