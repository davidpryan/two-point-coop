// "Games on your network": a joining player asks the local network who is hosting, and hosts answer.
//
// One small UDP question (LanWire.Size bytes), sent as a broadcast on every network of the asking computer from a temporary port, to
// the co-op port number; one answer of the same size at most, straight back to that port. So the asking side opens no port of its
// own, and a host can never be used to send anybody more than they sent (no amplification). A host answers only addresses that are
// near by nature (home network, VPN, this computer), at a limited rate, and says only: its name, its TCP port, how many players
// of how many, whether there is a password, the mod version and which game.
//
// Both ends are polled from the game's frame and never wait; there is no thread. A socket that cannot be opened only means that the
// game is not found by itself: hosting and joining by address work as before.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TwoPointCoop.Core.Coop;

namespace TwoPointCoop.Core.Net
{
    /// <summary>What a host says about its game.</summary>
    public sealed class LanGame
    {
        public string Name = "", ModVersion = "";
        public int Port, Players, MaxPlayers;
        public bool Password;
        /// <summary>Random per hosted game: one host that answers on two networks is listed once.</summary>
        public uint Id;
        /// <summary>Where the answer came from (the asking side fills it in).</summary>
        public IPAddress Address;

        /// <summary>"192.168.1.20:7777", for the Join box.</summary>
        public string Target { get { return ConnectHelp.Join(Address == null ? "" : Address.ToString(), Port); } }
        public bool Full { get { return MaxPlayers > 0 && Players >= MaxPlayers; } }

        /// <summary>"Ann's game   192.168.1.20:7777   2 of 4 players, password"</summary>
        public string Line(string myVersion)
        {
            string s = (Name.Length > 0 ? Name : "Host") + "   " + Target + "\n" + Players + " of " + MaxPlayers + " players" + (Full ? " (full)" : "") + (Password ? ", needs a password" : "");
            return SameVersion(myVersion) ? s : s + ", has co-op mod " + (ModVersion.Length > 0 ? ModVersion : "?") + " (you have " + myVersion + ")";
        }

        public bool SameVersion(string myVersion) { return string.Equals(ModVersion, myVersion ?? "", StringComparison.OrdinalIgnoreCase); }
    }

    /// <summary>The two packets. Anything that is not exactly one of them is junk.</summary>
    public static class LanWire
    {
        /// <summary>The size of every question; an answer is never longer.</summary>
        public const int Size = 256;
        const int GameBytes = 16;
        static readonly byte[] Ask = Encoding.ASCII.GetBytes("2PTCOOP?"), Answer = Encoding.ASCII.GetBytes("2PTCOOP!");

        static bool Starts(byte[] b, int n, byte[] magic)
        {
            if (b == null || n < magic.Length || n > b.Length) return false;
            for (int i = 0; i < magic.Length; i++) if (b[i] != magic[i]) return false;
            return true;
        }

        static byte[] GameField(string game)
        {
            var f = new byte[GameBytes];
            byte[] g = Encoding.ASCII.GetBytes(game ?? "");
            Buffer.BlockCopy(g, 0, f, 0, Math.Min(g.Length, GameBytes));
            return f;
        }

        /// <summary>Question: magic, number of the round, game, zeros up to Size.</summary>
        public static byte[] EncodeAsk(string game, ulong round)
        {
            var b = new byte[Size];
            Buffer.BlockCopy(Ask, 0, b, 0, 8);
            for (int i = 0; i < 8; i++) b[8 + i] = (byte)(round >> (8 * i));
            Buffer.BlockCopy(GameField(game), 0, b, 16, GameBytes);
            return b;
        }

        public static bool DecodeAsk(byte[] b, int n, string game, out ulong round)
        {
            round = 0;
            if (n != Size || !Starts(b, n, Ask)) return false;
            byte[] g = GameField(game);
            for (int i = 0; i < GameBytes; i++) if (b[16 + i] != g[i]) return false;
            round = Round(b);
            return true;
        }

        static ulong Round(byte[] b) { ulong r = 0; for (int i = 0; i < 8; i++) r |= (ulong)b[8 + i] << (8 * i); return r; }

        static void Text(BinaryWriter w, string s, int maxBytes)
        {
            s = s ?? "";
            byte[] b = Encoding.UTF8.GetBytes(s);
            while (b.Length > maxBytes) { s = s.Substring(0, s.Length - 1); b = Encoding.UTF8.GetBytes(s); }
            w.Write((byte)b.Length); w.Write(b);
        }

        /// <summary>Answer: magic, the question's round, game, then the facts. At most 8+8+16+4+2+3+(1+96)+(1+24) = 163 bytes.</summary>
        public static byte[] EncodeAnswer(string game, ulong round, LanGame g)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(Answer); w.Write(round); w.Write(GameField(game));
            w.Write(g.Id); w.Write((ushort)g.Port);
            w.Write((byte)Clamp(g.Players)); w.Write((byte)Clamp(g.MaxPlayers)); w.Write((byte)(g.Password ? 1 : 0));
            Text(w, PlayerNames.Clean(g.Name), 96);
            Text(w, PlayerNames.Clean(g.ModVersion, 24), 24);
            w.Flush();
            return ms.ToArray();
        }

        static int Clamp(int n) { return n < 0 ? 0 : n > 99 ? 99 : n; }

        /// <summary>Null unless it is a whole, sane answer to this round for this game.</summary>
        public static LanGame DecodeAnswer(byte[] b, int n, string game, ulong round)
        {
            if (n > Size || !Starts(b, n, Answer) || n < 8 + 8 + GameBytes + 4 + 2 + 3 + 2 || Round(b) != round) return null;
            byte[] want = GameField(game);
            for (int i = 0; i < GameBytes; i++) if (b[16 + i] != want[i]) return null;
            int at = 16 + GameBytes;
            var g = new LanGame { Id = BitConverter.ToUInt32(b, at), Port = b[at + 4] | b[at + 5] << 8, Players = b[at + 6], MaxPlayers = b[at + 7] };
            if (b[at + 8] > 1) return null;
            g.Password = b[at + 8] == 1;
            at += 9;
            string name, version;
            if (!Text(b, n, ref at, out name) || !Text(b, n, ref at, out version) || at != n) return null;
            g.Name = PlayerNames.Clean(name); g.ModVersion = PlayerNames.Clean(version, 24);
            if (!CoopController.ValidPort(g.Port) || g.Players > 99 || g.MaxPlayers > 99) return null;
            return g;
        }

        static bool Text(byte[] b, int n, ref int at, out string s)
        {
            s = "";
            if (at >= n) return false;
            int len = b[at++];
            if (at + len > n) return false;
            s = Encoding.UTF8.GetString(b, at, len);   // broken bytes become a replacement character, never an exception
            at += len;
            return true;
        }
    }

    /// <summary>Host: answers questions on the co-op port number (UDP) while hosting. Poll it every frame; dispose it with the session.</summary>
    public sealed class LanResponder : IDisposable
    {
        /// <summary>Answers a second for all askers together, and how many may come at once; the same for one address.</summary>
        public const double RateAll = 20, BurstAll = 40, RateOne = 2, BurstOne = 6;
        const int MaxPerPoll = 32, MaxSources = 256;

        sealed class Bucket { public double Tokens, At; }

        readonly string _game;
        readonly Func<LanGame> _info;
        readonly Func<double> _clock;
        readonly uint _id = (uint)Guid.NewGuid().GetHashCode();
        readonly Bucket _all;
        readonly Dictionary<IPAddress, Bucket> _one = new Dictionary<IPAddress, Bucket>();
        readonly byte[] _buf = new byte[LanWire.Size + 1];   // one byte more: a longer packet shows as too long
        Socket _s;

        public int Answered { get; private set; }
        public int Ignored { get; private set; }
        public bool Open { get { return _s != null; } }

        /// <param name="info">What to say; asked only when a question is answered. Null: say nothing.</param>
        public LanResponder(string game, Func<LanGame> info, Func<double> clock)
        {
            _game = game; _info = info; _clock = clock;
            _all = new Bucket { Tokens = BurstAll, At = clock() };
        }

        /// <summary>Opens the port. False with a reason when it cannot; the host just is not listed then.</summary>
        public bool Start(int port, out string why)
        {
            why = null;
            Socket s = null;
            try
            {
                s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                LanSocket.Quiet(s);
                s.Blocking = false;
                try { s.ExclusiveAddressUse = true; } catch (Exception) { }
                s.Bind(new IPEndPoint(Transport.ListenLoopbackOnly ? IPAddress.Loopback : IPAddress.Any, port + Transport.TestPortOffset));
                _s = s;
                return true;
            }
            catch (Exception ex)
            {
                try { if (s != null) s.Close(); } catch (Exception) { }
                why = ex.Message;
                return false;
            }
        }

        static bool Take(Bucket b, double now, double rate, double burst)
        {
            b.Tokens = Math.Min(burst, b.Tokens + Math.Max(0, now - b.At) * rate); b.At = now;
            if (b.Tokens < 1) return false;
            b.Tokens -= 1;
            return true;
        }

        bool Allowed(IPAddress from, double now)
        {
            Bucket b;
            if (!_one.TryGetValue(from, out b))
            {
                if (_one.Count >= MaxSources)
                {
                    var old = new List<IPAddress>();
                    foreach (var kv in _one) if (now - kv.Value.At > BurstOne / RateOne) old.Add(kv.Key);
                    foreach (var a in old) _one.Remove(a);
                    if (_one.Count >= MaxSources) return false;
                }
                _one[from] = b = new Bucket { Tokens = BurstOne, At = now };
            }
            return Take(b, now, RateOne, BurstOne) && Take(_all, now, RateAll, BurstAll);
        }

        public void Poll()
        {
            var s = _s;
            if (s == null) return;
            for (int i = 0; i < MaxPerPoll; i++)
            {
                int n; IPEndPoint from;
                if (!LanSocket.Receive(s, _buf, out n, out from)) return;
                try
                {
                    byte[] answer = Handle(_buf, n, from);
                    if (answer != null) s.SendTo(answer, from);
                }
                catch (Exception) { Ignored++; }
            }
        }

        /// <summary>The answer to one packet, or null (junk, another game, a stranger from the internet, too many).</summary>
        public byte[] Handle(byte[] packet, int n, IPEndPoint from)
        {
            ulong round;
            if (from == null || !ConnectHelp.IsNearby(from.Address) || !LanWire.DecodeAsk(packet, n, _game, out round) || !Allowed(from.Address, _clock())) { Ignored++; return null; }
            LanGame g = _info();
            if (g == null) return null;
            g.Id = _id;
            Answered++;
            return LanWire.EncodeAnswer(_game, round, g);
        }

        public void Dispose()
        {
            var s = _s; _s = null;
            if (s != null) try { s.Close(); } catch (Exception) { }
        }
    }

    /// <summary>
    /// Joining player: asks the local networks and collects the answers. Search starts a round, Poll (every frame) sends it and reads
    /// answers. The socket is open only between the first Search and Dispose.
    /// </summary>
    public sealed class LanFinder : IDisposable
    {
        /// <summary>A round is over after this many seconds; the question goes out twice in it, in case a packet is lost.</summary>
        public const double RoundSeconds = 1.5, AskAgainSeconds = 0.5;
        public const int MaxGames = 16;

        sealed class Entry { public LanGame Game; public int Round; }

        readonly string _game;
        readonly Func<double> _clock;
        readonly LocalAddresses _local;
        readonly List<Entry> _found = new List<Entry>();
        readonly byte[] _buf = new byte[LanWire.Size + 1];
        readonly List<IPAddress> _also = new List<IPAddress>();
        int[] _ports = new int[0];
        Socket _s;
        ulong _nonce;
        int _round, _sent;
        double _roundAt = double.MinValue;

        /// <summary>Why no search is possible, or null.</summary>
        public string Error { get; private set; }

        public LanFinder(string game, LocalAddresses local, Func<double> clock) { _game = game; _local = local; _clock = clock; }

        public bool Searching { get { return _s != null && _clock() - _roundAt < RoundSeconds; } }
        /// <summary>Seconds since the last round began (large when there was none).</summary>
        public double SinceSearch { get { return _round == 0 ? 1e9 : _clock() - _roundAt; } }

        /// <summary>
        /// Starts a round. ports: the co-op port numbers to ask on; also: single computers to ask as well (addresses joined before, which
        /// reaches a VPN that carries no broadcasts); only nearby ones are asked.
        /// </summary>
        public void Search(IEnumerable<int> ports, IEnumerable<IPAddress> also)
        {
            if (Searching) return;
            double now = _clock();
            var ps = new List<int>();
            foreach (int p in ports) if (CoopController.ValidPort(p) && !ps.Contains(p)) ps.Add(p);
            _ports = ps.ToArray();
            _also.Clear();
            if (also != null) foreach (var a in also) if (a != null && a.AddressFamily == AddressFamily.InterNetwork && ConnectHelp.IsNearby(a) && !_also.Contains(a) && _also.Count < 8) _also.Add(a);
            if (_s == null)
            {
                Socket s = null;
                try
                {
                    s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    LanSocket.Quiet(s);
                    s.Blocking = false;
                    s.EnableBroadcast = true;
                    s.Bind(new IPEndPoint(IPAddress.Any, 0));
                    _s = s; Error = null;
                }
                catch (Exception ex)
                {
                    try { if (s != null) s.Close(); } catch (Exception) { }
                    Error = ex.Message;
                }
            }
            _nonce = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0);
            _round++; _sent = 0; _roundAt = now;
            // a game that did not answer the last round is gone
            _found.RemoveAll(e => e.Round < _round - 1);
            _local.Refresh(now, 5);
        }

        /// <summary>Sends what is due and reads the answers that have come. Never waits.</summary>
        public void Poll()
        {
            var s = _s;
            if (s == null) return;
            double age = _clock() - _roundAt;
            if (_local.Ready && age < RoundSeconds && (_sent == 0 || (_sent == 1 && age >= AskAgainSeconds))) { _sent++; Send(s); }
            for (int i = 0; i < 64; i++)
            {
                int n; IPEndPoint from;
                if (!LanSocket.Receive(s, _buf, out n, out from)) break;
                Take(_buf, n, from);
            }
            // the round is over: whoever has not answered it is no longer hosting
            if (age >= RoundSeconds) _found.RemoveAll(e => e.Round < _round);
        }

        void Send(Socket s)
        {
            byte[] ask = LanWire.EncodeAsk(_game, _nonce);
            var to = new List<IPAddress> { IPAddress.Broadcast, IPAddress.Loopback };
            foreach (var a in _local.Current) if (!a.Internal && a.Broadcast != null && !to.Contains(a.Broadcast)) to.Add(a.Broadcast);
            foreach (var a in _also) if (!to.Contains(a)) to.Add(a);
            foreach (int port in _ports)
                foreach (var a in to)
                {
                    int p = port + Transport.TestPortOffset;
                    if (p > 65535) continue;
                    try { s.SendTo(ask, new IPEndPoint(a, p)); } catch (Exception) { }   // no network on that adapter: the others still go out
                }
        }

        /// <summary>One packet that came in; true when it is an answer to this round.</summary>
        public bool Take(byte[] packet, int n, IPEndPoint from)
        {
            if (from == null || !ConnectHelp.IsNearby(from.Address)) return false;
            var g = LanWire.DecodeAnswer(packet, n, _game, _nonce);
            if (g == null || _round == 0) return false;
            g.Address = from.Address;
            var had = _found.Find(e => e.Game.Id == g.Id || (e.Game.Port == g.Port && e.Game.Address.Equals(g.Address)));
            if (had != null)
            {
                // one host seen on two networks: keep the way in that is most use (home network first)
                if (had.Round == _round && Rank(had.Game.Address) <= Rank(g.Address)) g.Address = had.Game.Address;
                had.Game = g; had.Round = _round;
                return true;
            }
            if (_found.Count >= MaxGames) return false;
            _found.Add(new Entry { Game = g, Round = _round });
            return true;
        }

        static int Rank(IPAddress a)
        {
            switch (ConnectHelp.KindOf(a)) { case AddressKind.Private: return 0; case AddressKind.Shared: return 1; case AddressKind.Loopback: return 2; default: return 3; }
        }

        /// <summary>The games found, in a steady order.</summary>
        public List<LanGame> Games()
        {
            var l = new List<LanGame>();
            foreach (var e in _found) l.Add(e.Game);
            l.Sort((a, b) => { int c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); return c != 0 ? c : string.CompareOrdinal(a.Target, b.Target); });
            return l;
        }

        public void Dispose()
        {
            var s = _s; _s = null;
            _found.Clear(); _roundAt = double.MinValue; _round = 0;
            if (s != null) try { s.Close(); } catch (Exception) { }
        }
    }

    static class LanSocket
    {
        /// <summary>Windows reports an earlier packet nobody received as an error of the next read; off (nothing to do elsewhere).</summary>
        public static void Quiet(Socket s)
        {
            try { s.IOControl(unchecked((int)0x9800000C), new byte[] { 0, 0, 0, 0 }, null); } catch (Exception) { }
        }

        /// <summary>One waiting packet, without ever waiting for one. A packet that does not fit the buffer comes back as its full length (junk).</summary>
        public static bool Receive(Socket s, byte[] buf, out int n, out IPEndPoint from)
        {
            n = 0; from = null;
            try
            {
                if (!s.Poll(0, SelectMode.SelectRead)) return false;   // not Available: an empty packet counts 0 bytes and would block the queue
                EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                n = s.ReceiveFrom(buf, 0, buf.Length, SocketFlags.None, ref ep);
                from = ep as IPEndPoint;
                return true;
            }
            catch (SocketException ex)
            {
                n = 0; from = null;   // too long for the buffer (Windows), or an old error: that one is gone, look at the next
                return ex.SocketErrorCode == SocketError.MessageSize || ex.SocketErrorCode == SocketError.ConnectionReset;
            }
            catch (Exception) { return false; }
        }
    }
}
