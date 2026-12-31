using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace TwoPointCoop.Core.Net
{
    /// <summary>
    /// Wire message types. Numbers are kept from the Kingmaker co-op mod where the meaning survived; the numbers of
    /// dropped types (Command 5, Inventory 11, LootTake 12, Equip 13, Bot 16) stay unused so a stray one is refused.
    /// Game-specific traffic (host requests, decisions, mirrored state) travels as <see cref="Game"/>: a topic in Text
    /// and string key/value pairs in Values.
    /// </summary>
    public enum MsgType : byte { Hello = 1, Welcome = 2, Reject = 3, Lobby = 4, Pause = 6, Snapshot = 7, SaveBegin = 8, SaveChunk = 9, SaveEnd = 10, Resync = 14, Digest = 15, Ready = 17, Flags = 18, Game = 19,
        /// <summary>Goodbye: the sender is leaving on purpose (Text = why). Optional: a peer that never says it is noticed by silence or by the transport.</summary>
        Bye = 20,
        /// <summary>A snapshot as the changes since a frame the player acknowledged (Snapdelta).
        /// Sent only to a player whose copy acknowledged a numbered snapshot.</summary>
        SnapDelta = 21,
        /// <summary>Host to a new connection when the game has a password: Text = a one-time challenge (hex) that the joiner's
        /// Hello must answer (SessionAuth). Protocol 3.</summary>
        Challenge = 22 }

    public class PlayerInfo
    {
        public int Id;
        public string Name = "";
    }

    /// <summary>
    /// One networked object (patient, staff member, room, item...) in a snapshot: the host-assigned NetId (see NetIds),
    /// a free kind label, a position, and named string properties. Game-free: the mod fills Props from the game object.
    /// </summary>
    public class EntityState
    {
        public int NetId;
        public string Kind = "";
        public float X, Y, Z;
        /// <summary>The object is moving: small position changes (under Snapdelta.PosMetres) are not worth a delta.</summary>
        public bool Moving;
        public Dictionary<string, string> Props = new Dictionary<string, string>(8, StringComparer.Ordinal);   // a character carries 5-8 properties: sized once, never rehashed

        public EntityState() { }
        public EntityState(int netId, string kind) { NetId = netId; Kind = kind ?? ""; }

        static Dictionary<string, string> CopyProps(Dictionary<string, string> from)
        {
            var d = new Dictionary<string, string>(Math.Max(from.Count, 4), StringComparer.Ordinal);
            foreach (var kv in from) d[kv.Key] = kv.Value;
            return d;
        }

        public EntityState Copy()
        {
            return new EntityState { NetId = NetId, Kind = Kind, X = X, Y = Y, Z = Z, Moving = Moving, Props = CopyProps(Props) };
        }
    }

    public class Message
    {
        public MsgType Type;

        // Hello / Welcome / Reject
        public int ProtocolVersion;
        public string Text = "";      // player name (Hello), reason (Reject), topic (Game)
        public int PlayerId;          // Welcome, Pause (who paused)
        public string GameVersion = "";              // Hello
        public List<string> Mods = new List<string>();  // Hello: the other mods this player runs ("id version")
        /// <summary>Hello, optional and last: this co-op mod's version and the DLC enabled in this copy (sorted).
        /// HasFingerprint is false when the sender's build did not send them.</summary>
        public bool HasFingerprint;
        public string ModVersion = "";
        public List<string> Dlcs = new List<string>();
        /// <summary>Hello: who this player is across reconnects (Steam id, or ""), so a returning player gets their state back.</summary>
        public string PlayerKey = "";
        /// <summary>Hello, optional: the player id this copy had in the session it is reconnecting to, or 0 on a first join.</summary>
        public int RejoinOf;
        /// <summary>Hello, optional and after RejoinOf: JoinCheck.Encode's text (system, both-copies switches), or "".</summary>
        public string JoinFacts = "";

        // Lobby / Snapshot
        public string Area = "";      // the level or scope the snapshot belongs to
        public List<PlayerInfo> Players = new List<PlayerInfo>();
        public List<EntityState> Entities = new List<EntityState>();

        // Pause
        public bool Paused;

        // SaveBegin (Text = file name, Size = total bytes) / SaveChunk (Bytes)
        public long Size;
        public byte[] Bytes;
        /// <summary>SaveChunk from DecodeSaveChunkView: the piece is Bytes[BytesOffset .. BytesOffset + BytesCount), inside the received
        /// packet, not copied. -1 (as Decode makes it): the piece is the whole of Bytes.</summary>
        public int BytesOffset, BytesCount = -1;
        public int PieceLength { get { return BytesCount >= 0 ? BytesCount : (Bytes != null ? Bytes.Length : 0); } }
        /// <summary>SaveBegin: the host asks clients to load this save as soon as it arrives.</summary>
        public bool AutoLoad;

        // Game / Flags / Digest: named string values
        public Dictionary<string, string> Values = new Dictionary<string, string>();
        /// <summary>Digest: sent right after something notable happened on the host, so a client that differs should not wait.</summary>
        public bool Urgent;
        /// <summary>Reject, optional and last: the refusal is for now only (the host is loading or saving its level): try again
        /// later. Readers before it stop at Text and take every refusal as final.</summary>
        public bool Retry;

        // Snapshot / Digest, optional and last: when the host made it, on its session clock (seconds),
        // and its game clock (hours). HasClock is false when the sender's build did not write them.
        public bool HasClock;
        public double HostTime, HostGameHours;
        /// <summary>Digest, after the clock: keys whose value changed on the host recently, with how many seconds before
        /// the digest was made (keys not listed have been stable for longer, or the sender did not say).</summary>
        public Dictionary<string, float> Ages = new Dictionary<string, float>();

        /// <summary>Snapshot (optional block, 0 when absent) and SnapDelta: the host's snapshot number.</summary>
        public int Seq;
        /// <summary>SnapDelta: the acknowledged frame the delta is based on, and the changes.</summary>
        public int BaseSeq;
        public DeltaBody Delta;
    }

    /// <summary>
    /// A BinaryReader for bytes off the wire (SecurityTest): a string or byte block longer than what is left in the message
    /// is refused before anything is allocated. The plain reader allocates from the length prefix first, so a 12-byte
    /// packet claiming a 2 GB string made the game try to allocate gigabytes.
    /// </summary>
    public sealed class SafeReader : BinaryReader
    {
        public SafeReader(Stream s) : base(s, Encoding.UTF8) { }
        long Left { get { return BaseStream.Length - BaseStream.Position; } }
        public override string ReadString()
        {
            int len = 0, shift = 0;
            while (true)
            {
                if (shift > 28) throw new InvalidDataException("Bad string length");
                byte b = ReadByte();
                len |= (b & 0x7f) << shift; shift += 7;
                if ((b & 0x80) == 0) break;
            }
            if (len < 0 || len > Left) throw new InvalidDataException("String of " + len + " bytes past the end of the message");
            return len == 0 ? "" : Encoding.UTF8.GetString(base.ReadBytes(len));
        }
        public override byte[] ReadBytes(int count)
        {
            if (count < 0 || count > Left) throw new InvalidDataException("Block of " + count + " bytes past the end of the message");
            return base.ReadBytes(count);
        }
        public override char[] ReadChars(int count)
        {
            if (count < 0 || count > Left) throw new InvalidDataException("Block of " + count + " chars past the end of the message");
            return base.ReadChars(count);
        }
    }

    public static class Protocol
    {
        /// <summary>2: compact entity frames (EntityWire, quantised deltas), the snapshot may travel deflated (join.info "z"). A protocol 1 peer is refused with the usual version text.</summary>
        /// <summary>3: lobby passwords (Challenge, a Hello's "pw" join fact).</summary>
        /// <summary>4: Steam P2P packets carry a per-peer sequence number (P2PTransport.HeaderBytes 9, S34-N1), so a protocol 3 joiner is refused at the lobby.</summary>
        public const int Version = 4;

        // Issue #50 / #121: the words for a refused join, shared by the host's answer to a Hello (Session) and the
        // joiner's own reading of the Steam lobby (P2PTransport), so both say the same thing.
        public static string ShownVersion(string v) { return string.IsNullOrEmpty(v) ? "(unknown)" : v; }

        /// <summary>The joiner runs another version of the mod than the host (same protocol).</summary>
        public static string ModVersionRefusalText(string hostVersion, string joinerVersion)
        {
            return "the host runs co-op mod " + hostVersion + ", you run " + ShownVersion(joinerVersion) + ": install the same version on both computers, then join again. (The host can let other versions in: \"Let a player with another version of this mod join\" in the host's mod window. Things will then go out of step in places.)";
        }

        /// <summary>
        /// The joiner's network protocol is not the host's: the two builds cannot talk at all, whatever the host
        /// allows. Versions may be "" (an older build sends none); the protocol numbers are always known.
        /// </summary>
        public static string ProtocolRefusalText(string hostVersion, int hostProtocol, string joinerVersion, int joinerProtocol)
        {
            return "the host runs co-op mod " + (string.IsNullOrEmpty(hostVersion) ? "" : hostVersion + " ") + "(protocol " + hostProtocol + "), your copy "
                + (string.IsNullOrEmpty(joinerVersion) ? "" : "is " + joinerVersion + " ") + "(protocol " + joinerProtocol + "), " + (joinerProtocol < hostProtocol ? "an older" : "a newer")
                + " build that cannot talk to it: install the same zip on both computers, then join again.";
        }
        public const int DefaultPort = 7777;
        public const int MaxMessageBytes = 1 << 20;
        public const int SaveChunkBytes = 256 * 1024;
        public const long MaxSaveBytes = 512L * 1024 * 1024;


        /// <summary>Bytes a SaveChunk message adds to its piece: the type and the length.</summary>
        public const int SaveChunkHeaderBytes = 5;

        /// <summary>
        /// #154: the same bytes as Encode of a SaveChunk holding the next count bytes of source, read straight into
        /// the message (one array of the piece's size, no copies). Throws when source ends early.
        /// </summary>
        public static byte[] EncodeSaveChunk(Stream source, int count)
        {
            if (count < 0 || count > SaveChunkBytes) throw new ArgumentOutOfRangeException("count");
            var data = new byte[SaveChunkHeaderBytes + count];
            data[0] = (byte)MsgType.SaveChunk;
            data[1] = (byte)count; data[2] = (byte)(count >> 8); data[3] = (byte)(count >> 16); data[4] = (byte)(count >> 24);
            int at = SaveChunkHeaderBytes;
            while (at < data.Length)
            {
                int n = source.Read(data, at, data.Length - at);
                if (n <= 0) throw new EndOfStreamException("the file ended " + (data.Length - at) + " bytes early");
                at += n;
            }
            return data;
        }

        // Design docs/design/efficiency.md stage 3: one stream and writer per thread for every message but a save piece,
        // reused (cleared) instead of a new MemoryStream growing by doubling and a new BinaryWriter per message. Only the
        // final ToArray allocates. Not re-entrant: EncodeInto never calls Encode. A stream that grew past PooledMax
        // after a large message is let go.
        [ThreadStatic] static MemoryStream _encStream;
        [ThreadStatic] static BinaryWriter _encWriter;
        [ThreadStatic] static bool _encBusy;
        const int PooledMax = 1 << 20;

        public static byte[] Encode(Message m)
        {
            // #154: a save piece gets its final size at once instead of doubling up to it
            if ((m.Type == MsgType.SaveChunk && m.Bytes != null) || _encBusy)
            {
                using (var ms = m.Type == MsgType.SaveChunk && m.Bytes != null ? new MemoryStream(m.Bytes.Length + 16) : new MemoryStream())
                using (var w = new BinaryWriter(ms, Encoding.UTF8))
                    return EncodeInto(m, ms, w);
            }
            if (_encStream == null) { _encStream = new MemoryStream(4096); _encWriter = new BinaryWriter(_encStream, Encoding.UTF8); }
            _encBusy = true;
            try
            {
                _encStream.SetLength(0);
                return EncodeInto(m, _encStream, _encWriter);
            }
            catch
            {
                _encStream = null; _encWriter = null;   // a half-written writer is not reused
                throw;
            }
            finally
            {
                _encBusy = false;
                if (_encStream != null && _encStream.Capacity > PooledMax) { _encStream = null; _encWriter = null; }
            }
        }


        static void WriteValues(BinaryWriter w, Dictionary<string, string> values)
        {
            w.Write(values.Count);
            foreach (var kv in values) { w.Write(kv.Key ?? ""); w.Write(kv.Value ?? ""); }
        }

        static void ReadValues(BinaryReader r, int max, Dictionary<string, string> into)
        {
            int n = ReadCount(r, max);
            for (int i = 0; i < n; i++) { string key = r.ReadString(); into[key] = r.ReadString(); }
        }

        /// <summary>One entity, whole (keyframes), in the compact form of EntityWire (protocol 2): id (as the difference from the previous one),
        /// kind, position, moving flag, properties.</summary>
        internal static void WriteEntity(BinaryWriter w, EntityState e, ref int prevId, Dictionary<string, int> table)
        {
            EntityWire.WriteId(w, e.NetId, ref prevId);
            EntityWire.WriteWord(w, e.Kind);
            w.Write(e.X); w.Write(e.Y); w.Write(e.Z);
            w.Write(e.Moving);
            EntityWire.WriteProps(w, e.Props, table);
        }

        static byte[] EncodeInto(Message m, MemoryStream ms, BinaryWriter w)
        {
            w.Write((byte)m.Type);
            switch (m.Type)
            {
                case MsgType.Hello:
                    w.Write(m.ProtocolVersion);
                    w.Write(m.Text ?? "");
                    w.Write(m.GameVersion ?? "");
                    w.Write(m.Mods.Count);
                    foreach (string mod in m.Mods) w.Write(mod ?? "");
                    w.Write(m.Area ?? "");   // where the joiner already is, or "" at the menu
                    if (m.HasFingerprint || !string.IsNullOrEmpty(m.PlayerKey) || m.RejoinOf > 0 || !string.IsNullOrEmpty(m.JoinFacts))   // the player key comes after it, so it is written when that is
                    {
                        w.Write(m.ModVersion ?? "");
                        var dlcs = (m.Dlcs ?? new List<string>()).Select(x => x ?? "").Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
                        w.Write(dlcs.Count);
                        foreach (string dlc in dlcs) w.Write(dlc);
                        w.Write(m.PlayerKey ?? "");   // optional: older builds stop before it
                        if (m.RejoinOf > 0 || !string.IsNullOrEmpty(m.JoinFacts)) w.Write(m.RejoinOf);   // optional: a reconnect writes it, or 0 before the join facts
                        if (!string.IsNullOrEmpty(m.JoinFacts)) w.Write(m.JoinFacts);   // optional and last
                    }
                    break;
                case MsgType.Bye:
                    w.Write(m.Text ?? "");
                    break;
                case MsgType.Challenge:
                    w.Write(m.Text ?? "");
                    break;
                case MsgType.Welcome:
                    w.Write(m.PlayerId);
                    w.Write(m.Text ?? "");
                    break;
                case MsgType.Resync:
                    w.Write(m.Urgent);   // the client cannot play on: any save will do
                    if (!string.IsNullOrEmpty(m.Text)) w.Write(m.Text);   // optional: "fresh" = not the save kept ready; older readers stop before it
                    break;
                case MsgType.Ready:
                    break;
                case MsgType.Game:
                    w.Write(m.Text ?? "");
                    WriteValues(w, m.Values);
                    break;
                case MsgType.Flags:
                    WriteValues(w, m.Values);
                    break;
                case MsgType.Digest:
                    w.Write(m.Urgent);
                    WriteValues(w, m.Values);
                    if (m.HasClock)   // optional: older builds stop before it
                    {
                        w.Write(m.HostTime); w.Write(m.HostGameHours);
                        var ages = m.Ages ?? new Dictionary<string, float>();
                        w.Write(ages.Count);
                        foreach (var kv in ages) { w.Write(kv.Key ?? ""); w.Write((ushort)Math.Max(0, Math.Min(65535, Math.Round(kv.Value * 10)))); }
                    }
                    break;
                case MsgType.Reject:
                    w.Write(m.Text ?? "");
                    w.Write(m.Retry);
                    break;
                case MsgType.Lobby:
                    w.Write(m.Area ?? "");
                    w.Write(m.Players.Count);
                    foreach (var p in m.Players) { w.Write(p.Id); w.Write(p.Name ?? ""); }
                    break;
                case MsgType.Pause:
                    w.Write(m.Paused);
                    w.Write(m.PlayerId);
                    break;
                case MsgType.Snapshot:
                    w.Write(m.Area ?? "");
                    w.Write(m.Entities.Count);
                    {
                        int prevId = 0; var table = new Dictionary<string, int>(StringComparer.Ordinal);
                        foreach (var e in m.Entities) WriteEntity(w, e, ref prevId, table);
                    }
                    // optional trailing blocks, in this order: the host's clock, then the keyframe number (tagged)
                    if (m.HasClock || m.Seq > 0) { w.Write(m.HasClock ? m.HostTime : 0.0); w.Write(m.HasClock ? m.HostGameHours : 0.0); }
                    if (m.Seq > 0) { w.Write(Snapdelta.SeqBlockTag); w.Write(m.Seq); }
                    break;
                case MsgType.SnapDelta:
                    w.Write(m.Area ?? "");
                    w.Write(m.Seq); w.Write(m.BaseSeq);
                    w.Write(m.HostTime); w.Write(m.HostGameHours);
                    Snapdelta.WriteBody(w, m.Delta ?? new DeltaBody());
                    break;
                case MsgType.SaveBegin:
                    w.Write(m.Text ?? "");
                    w.Write(m.Size);
                    w.Write(m.AutoLoad);
                    break;
                case MsgType.SaveChunk:
                    w.Write(m.Bytes.Length);
                    w.Write(m.Bytes);
                    break;
                case MsgType.SaveEnd:
                    break;
                default:
                    throw new InvalidDataException("Unknown message type " + m.Type);
            }
            w.Flush();
            return ms.ToArray();
        }


        /// <summary>
        /// A received SaveChunk without the copy Decode makes of its 256 KB piece: the message's Bytes is the packet itself and
        /// the piece is Bytes[BytesOffset, BytesOffset + BytesCount). Refuses what Decode refuses (not a SaveChunk, a count out
        /// of range, a packet shorter than its count).
        /// </summary>
        public static Message DecodeSaveChunkView(byte[] data)
        {
            if (data == null || data.Length < SaveChunkHeaderBytes || data[0] != (byte)MsgType.SaveChunk) throw new InvalidDataException("Not a save chunk");
            int n = data[1] | (data[2] << 8) | (data[3] << 16) | (data[4] << 24);   // BinaryWriter.Write(int): little endian, as ReadInt32 reads it
            if (n < 0 || n > SaveChunkBytes) throw new InvalidDataException("Bad list length " + n);
            if (data.Length - SaveChunkHeaderBytes < n) throw new InvalidDataException("Truncated save chunk");
            return new Message { Type = MsgType.SaveChunk, Bytes = data, BytesOffset = SaveChunkHeaderBytes, BytesCount = n };
        }

        public static Message Decode(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var r = new SafeReader(ms))
            {
                var m = new Message { Type = (MsgType)r.ReadByte() };
                switch (m.Type)
                {
                    case MsgType.Hello:
                        m.ProtocolVersion = r.ReadInt32();
                        m.Text = r.ReadString();
                        // Older builds stop here; the version check answers them before these fields matter.
                        if (r.BaseStream.Position < r.BaseStream.Length)
                        {
                            m.GameVersion = r.ReadString();
                            int mods = ReadCount(r, 500);
                            for (int i = 0; i < mods; i++) m.Mods.Add(r.ReadString());
                            if (r.BaseStream.Position < r.BaseStream.Length) m.Area = r.ReadString();
                            if (r.BaseStream.Position < r.BaseStream.Length)
                            {
                                m.HasFingerprint = true;
                                m.ModVersion = r.ReadString();
                                int dlcs = ReadCount(r, 200);
                                for (int i = 0; i < dlcs; i++) m.Dlcs.Add(r.ReadString());
                            }
                            if (r.BaseStream.Position < r.BaseStream.Length) m.PlayerKey = r.ReadString();
                            if (r.BaseStream.Length - r.BaseStream.Position >= 4) m.RejoinOf = r.ReadInt32();
                            if (r.BaseStream.Position < r.BaseStream.Length) m.JoinFacts = r.ReadString();
                        }
                        break;
                    case MsgType.Welcome:
                        m.PlayerId = r.ReadInt32();
                        m.Text = r.ReadString();
                        break;
                    case MsgType.Resync:
                        if (r.BaseStream.Position < r.BaseStream.Length) m.Urgent = r.ReadBoolean();
                        if (r.BaseStream.Position < r.BaseStream.Length) m.Text = r.ReadString();
                        break;
                    case MsgType.Ready:
                        break;
                    case MsgType.Bye:
                        if (r.BaseStream.Position < r.BaseStream.Length) m.Text = r.ReadString();
                        break;
                    case MsgType.Challenge:
                        m.Text = r.ReadString();
                        break;
                    case MsgType.Game:
                        m.Text = r.ReadString();
                        ReadValues(r, 5000, m.Values);
                        break;
                    case MsgType.Flags:
                        ReadValues(r, 20000, m.Values);
                        break;
                    case MsgType.Digest:
                    {
                        m.Urgent = r.ReadBoolean();
                        ReadValues(r, 5000, m.Values);
                        if (r.BaseStream.Position < r.BaseStream.Length)
                        {
                            m.HasClock = true;
                            m.HostTime = r.ReadDouble(); m.HostGameHours = r.ReadDouble();
                            int ages = ReadCount(r, 5000);
                            for (int i = 0; i < ages; i++) { string key = r.ReadString(); m.Ages[key] = r.ReadUInt16() / 10f; }
                        }
                        break;
                    }
                    case MsgType.Reject:
                        m.Text = r.ReadString();
                        if (r.BaseStream.Position < r.BaseStream.Length) m.Retry = r.ReadBoolean();
                        break;
                    case MsgType.Lobby:
                    {
                        m.Area = r.ReadString();
                        int players = ReadCount(r, 64);
                        for (int i = 0; i < players; i++)
                            m.Players.Add(new PlayerInfo { Id = r.ReadInt32(), Name = r.ReadString() });
                        break;
                    }
                    case MsgType.Pause:
                        m.Paused = r.ReadBoolean();
                        m.PlayerId = r.ReadInt32();
                        break;
                    case MsgType.Snapshot:
                    {
                        // The kinds and property names repeat in every snapshot; ReadPooled hands out the string from the
                        // last snapshot instead of a new one each time (same text, less garbage for the collector).
                        m.Area = ReadPooled(r, data);
                        int n = ReadCount(r, 100000);
                        int prevId = 0; var table = new List<string>();
                        Func<string> text = () => ReadPooled(r, data);
                        for (int i = 0; i < n; i++) m.Entities.Add(ReadEntity(r, text, ref prevId, table));
                        if (r.BaseStream.Length - r.BaseStream.Position >= 16) { m.HasClock = true; m.HostTime = r.ReadDouble(); m.HostGameHours = r.ReadDouble(); }
                        if (m.HasClock) ReadSeq(r, m);
                        break;
                    }
                    case MsgType.SnapDelta:
                    {
                        m.Area = ReadPooled(r, data);
                        m.Seq = r.ReadInt32(); m.BaseSeq = r.ReadInt32();
                        m.HasClock = true; m.HostTime = r.ReadDouble(); m.HostGameHours = r.ReadDouble();
                        m.Delta = Snapdelta.ReadBody(r, () => ReadPooled(r, data));
                        break;
                    }
                    case MsgType.SaveBegin:
                        m.Text = r.ReadString();
                        m.Size = r.ReadInt64();
                        m.AutoLoad = r.ReadBoolean();
                        break;
                    case MsgType.SaveChunk:
                    {
                        int n = ReadCount(r, SaveChunkBytes);
                        m.Bytes = r.ReadBytes(n);
                        if (m.Bytes.Length != n) throw new InvalidDataException("Truncated save chunk");
                        break;
                    }
                    case MsgType.SaveEnd:
                        break;
                    default:
                        throw new InvalidDataException("Unknown message type " + (byte)m.Type);
                }
                return m;
            }
        }

        internal static EntityState ReadEntity(BinaryReader r, Func<string> readText, ref int prevId, List<string> table)
        {
            var e = new EntityState();
            e.NetId = EntityWire.ReadId(r, ref prevId);
            e.Kind = EntityWire.ReadWord(r, readText);
            e.X = r.ReadSingle(); e.Y = r.ReadSingle(); e.Z = r.ReadSingle();
            e.Moving = r.ReadBoolean();
            EntityWire.ReadProps(r, readText, table, e.Props);
            return e;
        }

        /// <summary>The keyframe number block, if it is next (it is the last block); otherwise rewinds.</summary>
        static void ReadSeq(BinaryReader r, Message m)
        {
            Stream s = r.BaseStream;
            if (s.Length - s.Position < 5) return;
            long start = s.Position;
            if (r.ReadByte() != Snapdelta.SeqBlockTag) { s.Position = start; return; }
            m.Seq = r.ReadInt32();
        }

        // ---------------------------------------------------------------- #435: pooled snapshot strings
        //
        // A 160-unit snapshot carries about 1100 short ids and guids (unit ids, blueprints, factions, buffs), the same
        // ones snapshot after snapshot. Read as new strings each time they were most of the ~160 KB a snapshot left for
        // the collector. ReadPooled reads the same bytes BinaryWriter.Write(string) wrote, and when the text is plain
        // ASCII and short, it returns the string kept in a small table (two slots per hash, the newest text in the
        // first) if that string has the same characters; otherwise it makes one and keeps it. The table is
        // fixed in size (PoolSlots strings) and per thread, so nothing grows and no lock is needed. Anything else
        // (longer, non-ASCII, no array to look at) is read by BinaryReader.ReadString as before. Errors are the same:
        // a string past the end throws EndOfStreamException, a bad length FormatException.

        public const int PoolSlots = 8192;
        public const int PoolMaxLength = 64;
        [ThreadStatic] static string[] _pool;
        /// <summary>Tests: strings ReadPooled made and strings it handed out again (this thread).</summary>
        [ThreadStatic] public static long PoolMade, PoolReused;

        static string ReadPooled(BinaryReader r, byte[] data)
        {
            Stream s = r.BaseStream;
            if (data == null || s.Length != data.Length) return r.ReadString();
            long start = s.Position;
            int len = 0, shift = 0;
            byte b;
            do
            {
                if (shift == 35) throw new FormatException("Bad 7-bit encoded string length");
                b = r.ReadByte();
                len |= (b & 0x7F) << shift;
                shift += 7;
            } while ((b & 0x80) != 0);
            if (len < 0) throw new IOException("Bad string length " + len);
            if (len == 0) return string.Empty;
            long at = s.Position;
            if (len > PoolMaxLength) { s.Position = start; return r.ReadString(); }
            if (at + len > data.Length) throw new EndOfStreamException("Unable to read beyond the end of the stream.");
            int o = (int)at;
            uint h = 2166136261;
            for (int i = 0; i < len; i++)
            {
                byte c = data[o + i];
                if (c >= 0x80) { s.Position = start; return r.ReadString(); }
                h = (h ^ c) * 16777619;
            }
            string[] pool = _pool ?? (_pool = new string[PoolSlots]);
            int slot = (int)((h ^ (h >> 15)) & (PoolSlots - 2));   // two slots per hash: the newest text first
            s.Position = at + len;
            if (SameText(pool[slot], data, o, len)) { PoolReused++; return pool[slot]; }
            if (SameText(pool[slot + 1], data, o, len)) { PoolReused++; return pool[slot + 1]; }
            string made = Encoding.ASCII.GetString(data, o, len);
            pool[slot + 1] = pool[slot];
            pool[slot] = made;
            PoolMade++;
            return made;
        }

        static bool SameText(string kept, byte[] data, int o, int len)
        {
            if (kept == null || kept.Length != len) return false;
            for (int i = 0; i < len; i++) if (kept[i] != data[o + i]) return false;
            return true;
        }

        static int ReadCount(BinaryReader r, int max)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > max) throw new InvalidDataException("Bad list length " + n);
            return n;
        }
    }
}
