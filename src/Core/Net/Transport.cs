using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace TwoPointCoop.Core.Net
{
    /// <summary>Note (#258): a line for the log only (no status change, no error); added last so recorded numbers stay the same.</summary>
    public enum NetEventKind { Connected, Disconnected, Data, Error, Info, Note }

    public class NetEvent
    {
        public NetEventKind Kind;
        public int ConnId;
        public byte[] Data;
        public string Text;
        /// <summary>
        /// An Error that trying again cannot cure until a person acts (issue #228: another mod version read from the
        /// Steam lobby). The session treats it like the host's own refusal: the automatic reconnect ends.
        /// </summary>
        public bool Final;
        /// <summary>
        /// Connected only: who is at the other end as the network itself knows it (issue #49: the Steam account id of a
        /// lobby member), not what the joiner claims in its Hello. Null when the transport cannot tell (TCP).
        /// Not for the log: it names an account.
        /// </summary>
        public string PeerKey;
    }

    /// <summary>How messages get between players. Implemented over TCP (Transport) and over Steam (SteamTransport).</summary>
    public interface ITransport : IDisposable
    {
        int ConnectionCount { get; }
        /// <summary>Called once per frame on the game thread.</summary>
        void Poll();
        bool TryDequeue(out NetEvent e);
        void Send(int connId, byte[] payload);
        void Disconnect(int connId);
    }

    /// <summary>
    /// Optional, next to ITransport: a second, low-priority lane for big payloads (saves, pictures, state dumps).
    /// Messages sent with ITransport.Send (the priority lane) always go out before waiting bulk data, and bulk data
    /// goes out in slices, so an order or a pause waits at most one slice behind a save. Order is kept within each
    /// lane, not between them: a priority message sent after a bulk one may arrive first.
    /// A transport without it (the tests' fakes) simply carries everything in one lane: callers check with "as".
    /// </summary>
    public interface ISendLanes
    {
        void SendBulk(int connId, byte[] payload);
        /// <summary>Bulk bytes queued for this connection and not yet handed to the network (0 for an unknown one).</summary>
        long BulkBytesWaiting(int connId);
    }

    /// <summary>
    /// Optional, next to ISendLanes (#332): bulk bytes that have not yet left this copy for a connection, without the
    /// other traffic that the network library may hold in the same queue. ISendLanes.BulkBytesWaiting may count all of
    /// Steam's queue for the peer (right for pacing); this one is for judging that a save has been sent. A transport
    /// without it is judged by BulkBytesWaiting.
    /// </summary>
    public interface IBulkUnsent
    {
        /// <summary>Bulk payload bytes for this connection still in this copy or in the network library's queue (0 for an unknown one).</summary>
        long BulkBytesUnsent(int connId);
    }

    /// <summary>
    /// Optional (#258): how far the priority lane to one connection is behind. The host sends a full snapshot four times
    /// a second; on a link slower than that stream the queue would only grow, so the session skips snapshots while
    /// this says more than one is still waiting. A transport without it (the tests' fakes) is never judged behind.
    /// </summary>
    public interface IPriorityBacklog
    {
        /// <summary>Priority bytes queued for this connection and not yet sent on by the network; -1 when unknown.</summary>
        long PriorityBytesWaiting(int connId);
    }

    /// <summary>
    /// Small TCP transport. Each message is a 4-byte little-endian length followed by the payload.
    /// Bulk messages (ISendLanes) travel as slices instead: a 4-byte header with the top bit set, the "last slice"
    /// bit 0x40000000 and the slice length in the low bits, followed by the slice. Priority messages are written
    /// whole between two slices, so they never wait for more than one slice of a save.
    /// All socket work happens on background threads; the game thread only touches the event queue
    /// (TryDequeue) and the per-connection send queues (Send / Broadcast), so nothing here blocks a frame.
    /// </summary>
    public class Transport : ITransport, ISendLanes, IPriorityBacklog
    {
        /// <summary>Largest piece of a bulk message written in one go; a priority message waits at most this long.</summary>
        public static int SliceBytes = 32 * 1024;
        /// <summary>
        /// The socket's own send buffer. What sits there is past our priority ordering, so it is kept modest: at
        /// 1 MB/s upload 256 KB is a quarter of a second, still enough for full speed at about 250 ms round trip.
        /// </summary>
        public static int SocketSendBufferBytes = 256 * 1024;
        const int BulkFlag = unchecked((int)0x80000000), LastFlag = 0x40000000, LengthMask = 0x3FFFFFFF;

        class Conn
        {
            public int Id;
            public TcpClient Client;
            public readonly ConcurrentQueue<byte[]> Priority = new ConcurrentQueue<byte[]>();
            public readonly ConcurrentQueue<byte[]> Bulk = new ConcurrentQueue<byte[]>();
            public readonly AutoResetEvent Wake = new AutoResetEvent(false);
            public long BulkBytes;   // queued bulk bytes not yet written (Interlocked)
            public long PriorityBytes;   // queued priority bytes not yet written to the socket (Interlocked, #258)
            public int Closed;
            public volatile bool Writing;
            public long Queued;   // S22-N6: received Data bytes in _events not yet taken by TryDequeue (Interlocked)
            public readonly ManualResetEvent Drained = new ManualResetEvent(true);   // set while Queued is below LowWater
            public string InKey, OutKey;   // tests only (#300): this end's and the other end's key in the in-flight book
        }

        readonly ConcurrentQueue<NetEvent> _events = new ConcurrentQueue<NetEvent>();
        readonly ConcurrentDictionary<int, Conn> _conns = new ConcurrentDictionary<int, Conn>();
        TcpListener _listener;
        int _nextId;
        volatile bool _disposed;

        public int ConnectionCount { get { return _conns.Count; } }

        public void Poll() { }

        public bool TryDequeue(out NetEvent e)
        {
            if (!_events.TryDequeue(out e)) return false;
            if (e.Kind == NetEventKind.Data && e.Data != null) Taken(e.ConnId, e.Data.Length);
            return true;
        }

        /// <summary>
        /// S22-N6 receive backpressure: when more than HighWaterBytes of one connection's messages wait in the event queue
        /// (the game is slower than the link, e.g. a frame hitch during a 500 MB save stream), its receive thread stops
        /// reading until the queue is below LowWaterBytes. TCP flow control then slows the sender instead of this copy
        /// holding the backlog in memory. A wait never outlives a close: it wakes every 100 ms to check.
        /// </summary>
        public static long HighWaterBytes = 32L * 1024 * 1024, LowWaterBytes = 16L * 1024 * 1024;

        /// <summary>Tests only: how often a receive thread stopped reading because its queue was full.</summary>
        public static int TestStalls;
        /// <summary>Tests only: receive threads running now.</summary>
        public static int TestReceiving;
        /// <summary>Tests only: runs in Adopt just before a new connection is added (to dispose or fail there). Null in the game.</summary>
        public static Action<Transport> TestAdoptHook;

        /// <summary>Received bytes of this connection waiting in the event queue (0 for an unknown one).</summary>
        public long ReceivedBytesWaiting(int connId)
        {
            Conn c;
            return _conns.TryGetValue(connId, out c) ? Math.Max(0, Interlocked.Read(ref c.Queued)) : 0;
        }

        void Queue(Conn c, byte[] data)
        {
            _events.Enqueue(new NetEvent { Kind = NetEventKind.Data, ConnId = c.Id, Data = data });
            if (Interlocked.Add(ref c.Queued, data.Length) > HighWaterBytes) { try { c.Drained.Reset(); } catch (ObjectDisposedException) { } }
        }

        void Taken(int connId, int bytes)
        {
            Conn c;
            if (!_conns.TryGetValue(connId, out c)) return;   // closed: its receive thread no longer waits
            if (Interlocked.Add(ref c.Queued, -bytes) < LowWaterBytes) { try { c.Drained.Set(); } catch (ObjectDisposedException) { } }
        }

        /// <summary>Blocks the receive thread while the connection's queue is over the high mark; false when closed meanwhile.</summary>
        bool WaitForRoom(Conn c)
        {
            if (Interlocked.Read(ref c.Queued) <= HighWaterBytes) return true;
            Interlocked.Increment(ref TestStalls);
            while (c.Closed == 0 && !_disposed)
            {
                if (Interlocked.Read(ref c.Queued) < LowWaterBytes) return true;
                c.Drained.WaitOne(100);
            }
            return false;
        }

        public static int ConnectTimeoutSeconds = 12;

        /// <summary>
        /// Tests only: added to every TCP port this process listens on or connects to, from the environment variable
        /// COOP_TEST_PORT_OFFSET (unset in the game: 0). Lets several copies of the test suite run at once without
        /// sharing ports, so they no longer queue on one lock.
        /// </summary>
        public static readonly int TestPortOffset = ReadPortOffset();
        static int ReadPortOffset()
        {
            int n;
            try { return int.TryParse(Environment.GetEnvironmentVariable("COOP_TEST_PORT_OFFSET"), out n) && n > 0 && n < 20000 ? n : 0; }
            catch (Exception) { return 0; }
        }

        /// <summary>
        /// Tests only: COOP_LISTEN_LOOPBACK=1 (set by tools/windows/run-autotest.ps1) makes the host listen on 127.0.0.1 only. A test
        /// copy that hosts for the first time then raises no Windows firewall prompt (the PC runs unattended); unset in the game.
        /// </summary>
        public static readonly bool ListenLoopbackOnly = ReadLoopbackOnly();
        static bool ReadLoopbackOnly()
        {
            try { return Environment.GetEnvironmentVariable("COOP_LISTEN_LOOPBACK") == "1"; }
            catch (Exception) { return false; }
        }

        public void Listen(int port)
        {
            // IPv6 and IPv4 on one socket (dual stack), so players can join over IPv6, which many internet lines (and most
            // mobile ones) have without NAT. Where IPv6 is off or not supported the listener falls back to IPv4 only.
            TcpListener l = null;
            if (ListenLoopbackOnly) { l = new TcpListener(IPAddress.Loopback, port + TestPortOffset); l.Start(); }
            try
            {
                if (l == null && Socket.OSSupportsIPv6)
                {
                    l = new TcpListener(IPAddress.IPv6Any, port + TestPortOffset);
                    l.Server.DualMode = true;
                    l.Start();
                }
            }
            catch (Exception) { try { if (l != null) l.Stop(); } catch (Exception) { } l = null; }
            if (l == null) { l = new TcpListener(IPAddress.Any, port + TestPortOffset); l.Start(); }
            _listener = l;
            StartThread("Coop accept", AcceptLoop);
        }

        /// <summary>The address of an end point as text, an IPv4 address seen through a dual-stack socket as plain IPv4.</summary>
        internal static string Ep(EndPoint e)
        {
            var ip = e as IPEndPoint;
            if (ip != null && ip.Address.IsIPv4MappedToIPv6) return new IPEndPoint(ip.Address.MapToIPv4(), ip.Port).ToString();
            return e == null ? "" : e.ToString();
        }

        /// <summary>The addresses to try for a host name or address, IPv4 first (the usual case, and what port forwards are made for).</summary>
        internal static IPAddress[] Resolve(string host)
        {
            IPAddress one;
            if (IPAddress.TryParse(host, out one)) return new[] { one };
            var all = Dns.GetHostAddresses(host);
            var v4 = new List<IPAddress>(); var v6 = new List<IPAddress>();
            foreach (IPAddress a in all) { if (a.AddressFamily == AddressFamily.InterNetwork) v4.Add(a); else if (a.AddressFamily == AddressFamily.InterNetworkV6) v6.Add(a); }
            v4.AddRange(v6);
            return v4.ToArray();
        }

        /// <summary>Starts connecting in the background. A Connected or Error event follows.</summary>
        public void Connect(string host, int port)
        {
            if (TestCounting) Interlocked.Increment(ref _testConnecting);
            StartThread("Coop connect", () =>
            {
                TcpClient client = null;
                try
                {
                    // A name (a dynamic DNS name, a VPN's machine name) may give IPv4 and IPv6 addresses: each is tried in turn
                    // within the one time limit. Without a limit an unanswered connection can hang for over a minute (a firewall that drops it).
                    IPAddress[] addrs = Resolve(host);
                    if (addrs.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
                    var deadline = DateTime.UtcNow.AddSeconds(ConnectTimeoutSeconds);
                    // The failure to report: with several addresses, the one that tells most about the host (ConnectHelp.Weight).
                    SocketError worst = SocketError.TimedOut; IPAddress worstAt = null; string detail = null;
                    for (int i = 0; i < addrs.Length && client == null; i++)
                    {
                        double left = (deadline - DateTime.UtcNow).TotalSeconds;
                        if (left <= 0) break;
                        // the first address gets most of the time; a later one (IPv6 after IPv4) at least a few seconds
                        if (i < addrs.Length - 1) left = Math.Max(Math.Min(left, 3), left - 3 * (addrs.Length - 1 - i));
                        SocketError failed; string text = null;
                        TcpClient tc = null;
                        try
                        {
                            tc = new TcpClient(addrs[i].AddressFamily);
                            IAsyncResult pending = tc.BeginConnect(addrs[i], port + TestPortOffset, null, null);
                            if (pending.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(left)))
                            {
                                tc.EndConnect(pending);
                                client = tc;
                                break;
                            }
                            failed = SocketError.TimedOut;
                        }
                        catch (Exception ex) { failed = ErrorOf(ex); text = ex.Message; }
                        try { if (tc != null) tc.Close(); } catch { }
                        if (worstAt == null || ConnectHelp.Weight(failed) > ConnectHelp.Weight(worst)) { worst = failed; worstAt = addrs[i]; detail = text; }
                    }
                    if (client == null)
                    {
                        ConnectFailed(host, port, worstAt, worst, detail);
                        return;
                    }
                    Adopt(client, true);
                }
                catch (Exception ex)
                {
                    try { if (client != null) client.Close(); } catch { }
                    ConnectFailed(host, port, null, ErrorOf(ex), ex.Message);
                }
                finally { if (TestCounting) Interlocked.Decrement(ref _testConnecting); }
            });
        }

        public void Send(int connId, byte[] payload)
        {
            Conn c;
            if (_conns.TryGetValue(connId, out c) && c.Closed == 0)
            {
                Interlocked.Add(ref c.PriorityBytes, payload.Length);
                if (TestCounting) TestBook(c.OutKey, 1);
                c.Priority.Enqueue(payload);
                try { c.Wake.Set(); } catch (ObjectDisposedException) { }
            }
        }

        public void SendBulk(int connId, byte[] payload)
        {
            Conn c;
            if (payload == null || payload.Length == 0) return;
            if (_conns.TryGetValue(connId, out c) && c.Closed == 0)
            {
                Interlocked.Add(ref c.BulkBytes, payload.Length);
                if (TestCounting) TestBook(c.OutKey, 1);
                c.Bulk.Enqueue(payload);
                try { c.Wake.Set(); } catch (ObjectDisposedException) { }
            }
        }

        public long BulkBytesWaiting(int connId)
        {
            Conn c;
            return _conns.TryGetValue(connId, out c) ? Math.Max(0, Interlocked.Read(ref c.BulkBytes)) : 0;
        }

        /// <summary>#258: priority bytes not yet written to the socket (a full socket buffer holds the writer back).</summary>
        public long PriorityBytesWaiting(int connId)
        {
            Conn c;
            return _conns.TryGetValue(connId, out c) ? Math.Max(0, Interlocked.Read(ref c.PriorityBytes)) : -1;
        }

        public void Broadcast(byte[] payload, int exceptConnId = -1)
        {
            foreach (var kv in _conns)
                if (kv.Key != exceptConnId) Send(kv.Key, payload);
        }

        public void Disconnect(int connId)
        {
            Conn c;
            if (_conns.TryGetValue(connId, out c)) Close(c, true, true);
        }

        /// <summary>
        /// Waits (at most maxMilliseconds) until every priority message queued so far has been handed to the sockets,
        /// so a last message such as a goodbye is not cut off by Dispose. Bulk data still waiting is not waited for.
        /// Blocks the calling thread; meant for leaving only.
        /// </summary>
        public void Flush(int maxMilliseconds)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int quiet = 0;
            while (clock.ElapsedMilliseconds < maxMilliseconds)
            {
                bool pending = false;
                foreach (var kv in _conns)
                    if (kv.Value.Closed == 0 && (!kv.Value.Priority.IsEmpty || kv.Value.Writing)) pending = true;
                // Twice in a row: the send thread may have taken the last message but not yet started writing it.
                if (!pending) { if (++quiet >= 2) return; }
                else quiet = 0;
                Thread.Sleep(5);
            }
        }

        /// <summary>A failed Connect, in plain words for the player (ConnectHelp); the system's own text goes to the log.</summary>
        void ConnectFailed(string host, int port, IPAddress tried, SocketError error, string detail)
        {
            if (_disposed) return;
            bool own = tried != null && LocalAddresses.IsOwn(tried);
            _events.Enqueue(new NetEvent { Kind = NetEventKind.Note, Text = "connect to " + ConnectHelp.Join(host, port) + (tried != null ? " (" + tried + ")" : "") + " failed: " + error + (string.IsNullOrEmpty(detail) ? "" : ", " + detail) });
            _events.Enqueue(new NetEvent { Kind = NetEventKind.Error, Text = ConnectHelp.Text(host, port, tried, error, own, detail), Final = error == SocketError.InvalidArgument   /* AddressNotAvailable can pass (a network that just came back) */ });
        }

        /// <summary>The socket error behind an exception; an address the system cannot even parse is InvalidArgument.</summary>
        internal static SocketError ErrorOf(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                var se = e as SocketException;
                if (se != null) return se.SocketErrorCode;
            }
            return ex is ArgumentException ? SocketError.InvalidArgument : SocketError.SocketError;
        }

        /// <summary>How long Dispose waits for priority messages already queued (a goodbye) to reach the sockets. 0 = not at all.</summary>
        public int DisposeFlushMilliseconds = 300;

        public void Dispose()
        {
            if (_disposed) return;
            // A session's goodbye (Bye: "the host left") was queued just before; without this the socket closed under it most
            // of the time and the other side saw a lost connection (and reconnected) instead of a deliberate leave.
            if (DisposeFlushMilliseconds > 0) { try { Flush(DisposeFlushMilliseconds); } catch (Exception) { } }
            // Then close gracefully: send FIN after the goodbye and keep reading until the other end closes too (or the wait ends).
            // A plain Close with unread data in this end's receive buffer (the peer streams digests and cursors) sends a RST, and a
            // RST makes the peer drop what it had received but not yet read, the goodbye included: on a slow link the client saw
            // "the connection to the host was lost" 30 ms after the host quit, then retried a host that was gone.
            if (DisposeFlushMilliseconds > 0)
            {
                try
                {
                    foreach (var kv in _conns) { try { kv.Value.Client.Client.Shutdown(SocketShutdown.Send); } catch (Exception) { } }
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    while (!_conns.IsEmpty && clock.ElapsedMilliseconds < DisposeFlushMilliseconds) Thread.Sleep(5);   // receive loops close on EOF
                }
                catch (Exception) { }
            }
            _disposed = true;
            try { if (_listener != null) _listener.Stop(); } catch { }
            foreach (var kv in _conns) Close(kv.Value, false, true);
        }

        void AcceptLoop()
        {
            while (!_disposed)
            {
                TcpClient accepted = null;
                try { accepted = _listener.AcceptTcpClient(); Adopt(accepted, false); }
                catch (Exception ex)
                {
                    // S22-N3: a socket reset between accept and setup (NoDelay throws) is closed, not leaked.
                    if (accepted != null) { try { accepted.Close(); } catch (Exception) { } }
                    if (_disposed) return;
                    _events.Enqueue(new NetEvent { Kind = NetEventKind.Error, Text = "Accept failed: " + ex.Message });
                    Thread.Sleep(200);
                }
            }
        }

        void Adopt(TcpClient client, bool outgoing)
        {
            if (_disposed) { client.Close(); return; }
            client.NoDelay = true;
            try { if (SocketSendBufferBytes > 0) client.SendBufferSize = SocketSendBufferBytes; } catch (Exception) { }
            var c = new Conn { Id = Interlocked.Increment(ref _nextId), Client = client };
            if (TestCounting)
            {
                // The joiner's side books the host's Connected event; the host's side marks it arrived.
                try { string l = Ep(client.Client.LocalEndPoint), r = Ep(client.Client.RemoteEndPoint); c.InKey = l + ">" + r; c.OutKey = r + ">" + l; }
                catch (Exception) { }
                bool gone;
                if (c.InKey != null) { _testDead.TryRemove(c.InKey, out gone); _testDead.TryRemove(c.OutKey, out gone); }   // a port used again
                TestBook(outgoing ? c.OutKey : c.InKey, outgoing ? 1 : -1);
            }
            var hook = TestAdoptHook; if (hook != null) hook(this);
            _conns[c.Id] = c;
            // S22-N2: Dispose may have run between the check above and the insert, and its close loop missed this one.
            if (_disposed) { Close(c, false, true); return; }
            string remote = "";
            try { remote = Ep(client.Client.RemoteEndPoint); } catch { }
            _events.Enqueue(new NetEvent { Kind = NetEventKind.Connected, ConnId = c.Id, Text = remote });
            StartThread("Coop recv " + c.Id, () => ReceiveLoop(c));
            StartThread("Coop send " + c.Id, () => SendLoop(c));
        }

        void ReceiveLoop(Conn c)
        {
            Interlocked.Increment(ref TestReceiving);
            try
            {
                // Read through a buffer: a burst of small messages (each a 4-byte length and its body) is one socket read
                // instead of two per message. Reads only; the send thread writes to the socket's own stream.
                var stream = new BufferedStream(c.Client.GetStream(), 64 * 1024);
                var header = new byte[4];
                MemoryStream bulk = null;
                byte[] sliceBuf = null;   // one buffer for every slice of this connection, grown when a larger one comes (was a new array per slice)
                while (c.Closed == 0)
                {
                    if (!WaitForRoom(c)) break;
                    if (!ReadExact(stream, header, 4)) break;
                    int len = BitConverter.ToInt32(header, 0);
                    if (len < 0)
                    {
                        // A slice of a bulk message; priority messages may come between two slices.
                        int n = len & LengthMask;
                        if (n <= 0 || n > Protocol.MaxMessageBytes) break;
                        if (sliceBuf == null || sliceBuf.Length < n) sliceBuf = new byte[Math.Max(n, 64 * 1024)];
                        if (!ReadExact(stream, sliceBuf, n)) break;
                        if (bulk == null) bulk = new MemoryStream();
                        if (bulk.Length + n > Protocol.MaxMessageBytes) break;
                        bulk.Write(sliceBuf, 0, n);
                        if ((len & LastFlag) != 0)
                        {
                            Queue(c, bulk.ToArray());
                            if (TestCounting) TestBook(c.InKey, -1);
                            bulk.SetLength(0);   // kept for the next bulk message: its buffer already has the size (was a new stream that doubled up to it again)
                        }
                        continue;
                    }
                    if (len == 0 || len > Protocol.MaxMessageBytes) break;
                    var body = new byte[len];
                    if (!ReadExact(stream, body, len)) break;
                    Queue(c, body);
                    if (TestCounting) TestBook(c.InKey, -1);
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
            catch (Exception ex) { Unexpected(c, "receive", ex); }   // S22-N1: anything else (InvalidOperationException from GetStream on a closed client) would kill Mono on this thread
            Close(c, true);
            Interlocked.Decrement(ref TestReceiving);
        }

        /// <summary>S22-N1: an unexpected error on a connection's thread ends the connection with a reason in the log, never the process.</summary>
        void Unexpected(Conn c, string where, Exception ex)
        {
            try { if (c.Closed == 0 && !_disposed) _events.Enqueue(new NetEvent { Kind = NetEventKind.Error, ConnId = c.Id, Text = "connection " + c.Id + " " + where + " stopped: " + ex.GetType().Name + ": " + ex.Message }); }
            catch (Exception) { }
        }

        /// <summary>
        /// How many bytes of queued priority messages the send thread packs into one socket write. With NoDelay on, every
        /// write leaves as its own packet: a 4-byte length and its message used to be two writes (two packets, the first
        /// with 4 bytes of data), and a burst of small messages (host state, decisions, a digest) one pair each. Packing
        /// them keeps the bytes and their order exactly as before and sends fewer, fuller packets.
        /// </summary>
        public static int CoalesceBytes = 16 * 1024;

        void SendLoop(Conn c)
        {
            try
            {
                var stream = c.Client.GetStream();
                var buf = new byte[64 * 1024];   // one write's worth: queued priority messages, or one bulk slice, with their length words
                int used = 0;
                byte[] current = null;   // the bulk message being written, slice by slice
                int offset = 0;
                while (c.Closed == 0 && !_disposed)
                {
                    byte[] payload;
                    if (c.Priority.TryDequeue(out payload))
                    {
                        c.Writing = true;
                        long written = 0;
                        do
                        {
                            Pack(stream, buf, ref used, payload.Length, payload, 0, payload.Length);
                            written += payload.Length;
                        }
                        while (used < CoalesceBytes && c.Priority.TryDequeue(out payload));
                        if (used > 0) { stream.Write(buf, 0, used); used = 0; }
                        Interlocked.Add(ref c.PriorityBytes, -written);
                        c.Writing = false;
                        continue;
                    }
                    if (current == null && c.Bulk.TryDequeue(out current)) offset = 0;
                    if (current != null)
                    {
                        int n = Math.Min(Math.Max(1024, SliceBytes), current.Length - offset);
                        bool last = offset + n >= current.Length;
                        int header = BulkFlag | (last ? LastFlag : 0) | n;
                        Pack(stream, buf, ref used, header, current, offset, n);
                        if (used > 0) { stream.Write(buf, 0, used); used = 0; }
                        offset += n;
                        Interlocked.Add(ref c.BulkBytes, -n);
                        if (last) current = null;
                        continue;
                    }
                    c.Wake.WaitOne(250);
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
            catch (InvalidOperationException) { }
            catch (Exception ex) { Unexpected(c, "send", ex); }   // S22-N1
            Close(c, true);
        }

        /// <summary>
        /// Appends a length word and data[off..off+n) to buf for one later write. When they do not fit, what buf holds is
        /// written first; data larger than buf goes out as buf's worth (with its length word) plus the rest in one write.
        /// The bytes on the wire are the same as writing the word and the data one after the other.
        /// </summary>
        internal static void Pack(Stream s, byte[] buf, ref int used, int word, byte[] data, int off, int n)
        {
            if (used + 4 + n > buf.Length && used > 0) { s.Write(buf, 0, used); used = 0; }
            buf[used] = (byte)word; buf[used + 1] = (byte)(word >> 8); buf[used + 2] = (byte)(word >> 16); buf[used + 3] = (byte)(word >> 24);   // little-endian, as BitConverter on the reading end
            used += 4;
            if (used + n <= buf.Length) { Buffer.BlockCopy(data, off, buf, used, n); used += n; return; }
            int first = buf.Length - used;
            Buffer.BlockCopy(data, off, buf, used, first);
            s.Write(buf, 0, buf.Length);
            used = 0;
            s.Write(data, off + first, n - first);
        }

        static bool ReadExact(Stream s, byte[] buf, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = s.Read(buf, got, count - got);
                if (n <= 0) return false;
                got += n;
            }
            return true;
        }

        void Close(Conn c, bool notify, bool byThisEnd = false)
        {
            if (Interlocked.Exchange(ref c.Closed, 1) != 0) return;
            Conn removed;
            _conns.TryRemove(c.Id, out removed);
            if (TestCounting)
            {
                // Closed here: the other end will see it go (one more thing in flight to it). Either way nothing
                // still on its way to this end will be read now.
                if (byThisEnd) TestBook(c.OutKey, 1); else TestBook(c.InKey, -1);
                TestDrop(c.InKey);
            }
            try { c.Wake.Set(); } catch { }
            try { c.Drained.Set(); } catch { }   // a receive thread waiting for room sees Closed at once
            try { c.Client.Close(); } catch { }
            if (notify && !_disposed) _events.Enqueue(new NetEvent { Kind = NetEventKind.Disconnected, ConnId = c.Id });
        }

        // ---- Tests only (#300): what is still on its way between the transports of this process ----
        // The tests run sessions on a fake clock over real sockets. A test step that moves the fake clock on while a
        // message is still on its way makes the result depend on how busy the machine is. With TestCounting on, every
        // message, connection and close that one Transport starts is booked, and the receiving end books it off;
        // Settle waits until nothing is on its way. Off in the game: none of this runs there.

        /// <summary>Tests only: book messages in flight so that Settle can wait for them. Off (false) in the game.</summary>
        public static bool TestCounting;
        static int _testConnecting;
        static readonly ConcurrentDictionary<string, long[]> _testBook = new ConcurrentDictionary<string, long[]>();
        static readonly ConcurrentDictionary<string, bool> _testDead = new ConcurrentDictionary<string, bool>();
        /// <summary>Tests only: Settle calls that gave up waiting (something stayed in flight with no progress).</summary>
        public static int TestSettleGaveUp;
        static long _testArrived;

        static void TestBook(string key, int delta)
        {
            if (key == null || _testDead.ContainsKey(key)) return;
            long[] n = _testBook.GetOrAdd(key, k => new long[1]);
            Interlocked.Add(ref n[0], delta);
            if (delta < 0) Interlocked.Increment(ref _testArrived);
        }

        /// <summary>Nothing more will be read at this end: whatever was on its way to it no longer counts.</summary>
        static void TestDrop(string key)
        {
            if (key == null) return;
            _testDead[key] = true;
            long[] n;
            if (_testBook.TryRemove(key, out n)) Interlocked.Increment(ref _testArrived);
        }

        /// <summary>Tests only: connections being made plus messages and closes on their way (0 = all quiet).</summary>
        public static long TestInFlight()
        {
            long total = Math.Max(0, Thread.VolatileRead(ref _testConnecting));
            foreach (var kv in _testBook) { long v = Interlocked.Read(ref kv.Value[0]); if (v > 0) total += v; }
            return total;
        }

        /// <summary>
        /// Tests only: waits until nothing booked is on its way. Gives up after quietMs without any progress (an end
        /// that will never read, such as one closed by both sides at once; what is left then stops counting) or after
        /// maxMs in all. Returns at once when TestCounting is off.
        /// </summary>
        public static bool Settle(int quietMs, int maxMs)
        {
            if (!TestCounting) return true;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long seen = Interlocked.Read(ref _testArrived); long lastProgress = 0; int spins = 0;
            while (true)
            {
                if (TestInFlight() == 0) return true;
                long now = Interlocked.Read(ref _testArrived);
                if (now != seen) { seen = now; lastProgress = clock.ElapsedMilliseconds; }
                long el = clock.ElapsedMilliseconds;
                if (el - lastProgress > quietMs || el > maxMs)
                {
                    Interlocked.Increment(ref TestSettleGaveUp);
                    foreach (var kv in _testBook) { long v = Interlocked.Read(ref kv.Value[0]); if (v > 0) Interlocked.Add(ref kv.Value[0], -v); }
                    return false;
                }
                if (++spins < 20) Thread.Yield(); else Thread.Sleep(1);
            }
        }

        static void StartThread(string name, ThreadStart body)
        {
            var t = new Thread(body) { IsBackground = true, Name = name };
            t.Start();
        }
    }
    /// <summary>
    /// A named simulated network for tests (LagTransport): one-way delay and jitter, loss per packet, upload speed.
    /// autotest/lag.txt may hold a name instead of numbers ("bad-link"), and the network test tier (NetprofileTest)
    /// runs its flows under each one. Loss on a reliable channel (TCP; Steam's k_EP2PSendReliable, which is all the mod
    /// sends) is never a missing message: the packet is sent again, so it shows as a stall of everything behind it.
    /// </summary>
    public struct NetProfile
    {
        public readonly string Name;
        public readonly double LatencyMs, JitterMs, LossPercent, UploadKBps;
        public readonly int PacketBytes;
        /// <summary>Internet extras: link stalls (nothing gets through for a while: wifi roaming, a mobile hand-over, a
        /// congested router) per minute and their mean length; SharedUpload = every connection of this end shares the one
        /// upload (a host's line), instead of each having UploadKBps to itself.</summary>
        public readonly double StallsPerMinute, StallSeconds;
        public readonly bool SharedUpload;
        public NetProfile(string name, double latencyMs, double jitterMs, double lossPercent, double uploadKBps, int packetBytes,
            double stallsPerMinute = 0, double stallSeconds = 0, bool sharedUpload = false)
        {
            Name = name; LatencyMs = latencyMs; JitterMs = jitterMs; LossPercent = lossPercent; UploadKBps = uploadKBps; PacketBytes = packetBytes;
            StallsPerMinute = stallsPerMinute; StallSeconds = stallSeconds; SharedUpload = sharedUpload;
        }

        /// <summary>The standard profiles. Numbers are one way; a round trip is about twice the delay.</summary>
        public static readonly NetProfile[] All =
        {
            // a friend on decent home internet over wifi: ~120 ms round trip, some wifi loss, ~8 Mbit/s up
            new NetProfile("good-wifi", 60, 20, 1, 1024, LagTransport.SteamPacketBytes),
            // a poor link: far away or a congested line, ~400 ms round trip, 5% loss, ~2 Mbit/s up
            new NetProfile("bad-link", 200, 60, 5, 256, LagTransport.SteamPacketBytes),
            // internet tier (tests/InternetTest.cs): a friend on another continent, ~300 ms round trip, one shared ~4 Mbit/s upload
            new NetProfile("far-away", 150, 30, 1, 512, LagTransport.SteamPacketBytes, 0, 0, true),
            // a phone hotspot or 4G router: jittery, lossy, ~0.8 Mbit/s up, and the link stalls about twice a minute for ~1.5 s
            new NetProfile("mobile", 70, 50, 2, 96, LagTransport.SteamPacketBytes, 2, 1.5, true),
            // a host on old DSL: close by but only ~0.4 Mbit/s of upload shared by every player (joins are slow)
            new NetProfile("slow-upload", 30, 10, 0.5, 48, LagTransport.SteamPacketBytes, 0, 0, true),
        };

        /// <summary>A profile by name; case, spaces and underscores are not counted ("Good Wifi" = "good-wifi").</summary>
        public static bool TryGet(string name, out NetProfile profile)
        {
            profile = default(NetProfile);
            if (string.IsNullOrEmpty(name)) return false;
            string key = name.Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-');
            foreach (NetProfile p in All) if (p.Name == key) { profile = p; return true; }
            return false;
        }

        /// <summary>A LagTransport around inner set up as this profile.</summary>
        public LagTransport Wrap(ITransport inner, Func<double> clock = null, int seed = 0)
        {
            return new LagTransport(inner, LatencyMs / 1000, JitterMs / 1000, LossPercent / 100, clock, seed)
            {
                BytesPerSecond = UploadKBps * 1024, PacketBytes = PacketBytes, StallsPerMinute = StallsPerMinute, StallSeconds = StallSeconds, SharedUpload = SharedUpload
            };
        }

        public override string ToString()
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            return Name + " (" + LatencyMs.ToString("0", inv) + " +/- " + JitterMs.ToString("0", inv) + " ms one way, " + LossPercent.ToString("0.#", inv) + "% loss per "
                + PacketBytes + "-byte packet" + (UploadKBps > 0 ? ", upload " + UploadKBps.ToString("0", inv) + " KB/s" + (SharedUpload ? " shared" : "") : "")
                + (StallsPerMinute > 0 ? ", " + StallsPerMinute.ToString("0.#", inv) + " stalls/min of ~" + StallSeconds.ToString("0.#", inv) + " s" : "") + ")";
        }
    }

    /// <summary>
    /// Test aid: wraps another transport and holds every outgoing message back for a simulated network delay, so the
    /// session can be tried as if over the internet. Latency is one way (wrap both ends for a round trip).
    /// Both real transports are reliable and ordered (TCP; Steam with k_EP2PSendReliable), so by default nothing is
    /// lost or reordered here either: a "lost" message is sent again after a retransmission delay, like the real
    /// thing, and every later message on that connection waits behind it. Only messages that Unreliable picks out
    /// (none, unless a test sets it) are really dropped or reordered.
    /// With BytesPerSecond set, each connection is also a link of that upload speed: a message leaves only when the
    /// link has sent what was before it. Like the real transports, priority messages go before waiting bulk data
    /// (ISendLanes), which is sent in slices of Transport.SliceBytes. Once a message has left the link (or, with no
    /// BytesPerSecond, once it is sent), it is on the wire: reliable messages of one connection then arrive in the
    /// order they left, whatever lane they came from, as on TCP's one stream and Steam's one reliable channel (#345).
    /// Not thread-safe: Send, Poll and Disconnect come from one thread (the game thread), as with the real transports.
    /// </summary>
    public class LagTransport : ITransport, ISendLanes, IPriorityBacklog, IBulkUnsent
    {
        public readonly ITransport Inner;
        public double LatencySeconds { get; private set; }
        public double JitterSeconds { get; private set; }
        public double LossFraction { get; private set; }
        /// <summary>Messages this picks out may be dropped or overtaken; null (the default) = everything is reliable.</summary>
        public Func<byte[], bool> Unreliable;
        /// <summary>How long a lost reliable message takes to be sent again.</summary>
        public double RetransmitSeconds;
        /// <summary>Upload speed of each connection in bytes per second; 0 (the default) = unlimited.</summary>
        public double BytesPerSecond;
        /// <summary>
        /// Issue #29: the size of one packet on the wire. 0 (the default) = each message is lost or not as a whole,
        /// whatever its size, as before (seeded tests keep their results). When set (Steam: 1200), a message is
        /// ceil((length + 4) / PacketBytes) packets and each is lost by itself: a reliable message waits for its
        /// worst packet (lost pieces are sent again side by side), an unreliable one is gone when any packet is lost.
        /// </summary>
        public int PacketBytes;
        /// <summary>Resent counts lost packets (with PacketBytes 0: lost messages). Delayed counts reliable messages held up by at least one loss.</summary>
        public int Sent, Resent, Dropped, Delayed;
        /// <summary>
        /// Internet tier: with SharedUpload, BytesPerSecond is the upload of this whole end (a host's one line), shared
        /// between its connections in turn, instead of each connection's own.
        /// </summary>
        public bool SharedUpload;
        /// <summary>Random link stalls: about this many a minute, each about StallSeconds long (0 = none). See Stall.</summary>
        public double StallsPerMinute, StallSeconds;
        /// <summary>Stalls so far (random and Stall calls) and the messages a dark link swallowed.</summary>
        public int Stalls, Swallowed;
        /// <summary>
        /// A dead link that nobody is told about (a NAT that forgot the mapping, a router that rebooted, a laptop lid
        /// closed): while set, every message sent is silently thrown away and no Disconnected event comes. The real
        /// transports only notice after many seconds, or never with nothing to send; the session must notice by itself.
        /// </summary>
        public bool Dark;
        double _stallUntil = -1, _lastPoll = -1, _sharedFreeAt;
        int _rr;

        class Pending { public double Due; public long Order; public int Conn; public byte[] Data; public bool Bulk; }
        class Link
        {
            public readonly Queue<byte[]> Priority = new Queue<byte[]>();
            public readonly Queue<byte[]> Bulk = new Queue<byte[]>();
            public byte[] Current; public int Offset;
            public double FreeAt;      // when the link has finished sending what it has started
            public long BulkBytes;     // bulk bytes not yet sent over the link
            public long PriorityBytes; // priority bytes not yet sent over the link (#258)
            public bool Idle { get { return Priority.Count == 0 && Bulk.Count == 0 && Current == null; } }
        }
        readonly List<Pending> _queue = new List<Pending>();
        readonly Dictionary<int, double> _lastDue = new Dictionary<int, double>();   // key: connection (#345: both lanes)
        readonly Dictionary<int, Link> _links = new Dictionary<int, Link>();
        readonly Func<double> _clock;
        readonly Random _random;
        long _order;

        public LagTransport(ITransport inner, double latencySeconds, double jitterSeconds, double lossFraction, Func<double> clock = null, int seed = 0)
        {
            Inner = inner;
            SetProfile(latencySeconds, jitterSeconds, lossFraction);
            if (clock == null) { var watch = System.Diagnostics.Stopwatch.StartNew(); clock = () => watch.Elapsed.TotalSeconds; }
            _clock = clock;
            _random = seed == 0 ? new Random() : new Random(seed);
        }

        /// <summary>
        /// Changes the simulated network from now on (thread "soak": a soak switches profiles while it runs). Messages
        /// already on their way keep the delay they were given; order on each connection is still kept.
        /// </summary>
        public void SetProfile(double latencySeconds, double jitterSeconds, double lossFraction)
        {
            LatencySeconds = Math.Max(0, latencySeconds);
            JitterSeconds = Math.Max(0, Math.Min(jitterSeconds, LatencySeconds));
            LossFraction = Math.Max(0, Math.Min(lossFraction, 0.9));
            RetransmitSeconds = Math.Max(0.2, 2 * LatencySeconds);
        }

        /// <summary>
        /// The link stalls for this long from now: nothing gets through, then everything waiting arrives in order (like TCP
        /// or Steam after a short outage: what was on its way is lost and sent again once the link is back). No event.
        /// </summary>
        /// <summary>
        /// A sender frozen by a long frame (a big save on the game thread): what it sends from now until then is handed to the
        /// link only when the time comes, in order; what it sent before keeps going out meanwhile (the send thread runs on).
        /// </summary>
        public void HoldSends(double seconds)
        {
            double until = _clock() + Math.Max(0, seconds);
            if (until > _holdUntil) _holdUntil = until;
        }
        double _holdUntil = -1;
        bool _releasing;
        readonly List<Pending> _held = new List<Pending>();

        public void Stall(double seconds)
        {
            double now = _clock();
            double until = now + Math.Max(0, seconds);
            if (until <= _stallUntil) return;
            _stallUntil = until;
            Stalls++;
            double back = until + LatencySeconds;
            foreach (Pending p in _queue) if (p.Due > now && p.Due < back) p.Due = back;
            foreach (int k in new List<int>(_lastDue.Keys)) if (_lastDue[k] > now && _lastDue[k] < back) _lastDue[k] = back;
        }

        /// <summary>True while a stall lasts.</summary>
        public bool Stalled { get { return _clock() < _stallUntil; } }

        /// <summary>
        /// Reads "latency_ms jitter_ms loss_percent" (spaces, tabs or new lines between; decimals with a point).
        /// Missing numbers count as 0. False if the text holds no valid first number. A profile name (NetProfile.All, e.g.
        /// "bad-link") may stand instead of the numbers.
        /// </summary>
        public static bool TryParseSettings(string text, out double latencyMs, out double jitterMs, out double lossPercent)
        {
            double upload;
            return TryParseSettings(text, out latencyMs, out jitterMs, out lossPercent, out upload);
        }

        /// <summary>The same, with an optional fourth number: upload speed in KB/s (0 or missing = unlimited).</summary>
        public static bool TryParseSettings(string text, out double latencyMs, out double jitterMs, out double lossPercent, out double uploadKBps)
        {
            double packet;
            return TryParseSettings(text, out latencyMs, out jitterMs, out lossPercent, out uploadKBps, out packet);
        }

        /// <summary>The packet size the in-game lag file uses when it gives none: Steam's (issue #29).</summary>
        public const int SteamPacketBytes = 1200;

        /// <summary>The same, with an optional fifth number: the packet size in bytes for the loss (0 = whole messages are
        /// lost, as before #29); -1 when the text gives none.</summary>
        public static bool TryParseSettings(string text, out double latencyMs, out double jitterMs, out double lossPercent, out double uploadKBps, out double packetBytes)
        {
            latencyMs = jitterMs = lossPercent = uploadKBps = 0; packetBytes = -1;
            if (text == null) return false;
            text = text.Replace("﻿", "");   // a byte-order mark left by some editors
            string[] parts = text.Split(new[] { ' ', '\t', '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            NetProfile named;
            if (parts.Length > 0 && NetProfile.TryGet(parts[0], out named))
            {
                // A profile name instead of numbers ("bad-link"); anything after it is ignored (a "# soak: ..." comment).
                latencyMs = named.LatencyMs; jitterMs = named.JitterMs; lossPercent = named.LossPercent;
                uploadKBps = named.UploadKBps; packetBytes = named.PacketBytes;
                return true;
            }
            var numbers = new List<double>();
            foreach (string part in parts)
            {
                if (part.StartsWith("#")) break;
                double v;
                if (!double.TryParse(part, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) || v < 0 || double.IsNaN(v) || double.IsInfinity(v)) return false;
                numbers.Add(v);
                if (numbers.Count == 5) break;
            }
            if (numbers.Count == 0) return false;
            latencyMs = numbers[0];
            if (numbers.Count > 1) jitterMs = numbers[1];
            if (numbers.Count > 2) lossPercent = numbers[2];
            if (numbers.Count > 3) uploadKBps = numbers[3];
            if (numbers.Count > 4) packetBytes = Math.Min(numbers[4], 1 << 20);
            return true;
        }

        public string Describe()
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            return (LatencySeconds * 1000).ToString("0", inv) + " ms +/- " + (JitterSeconds * 1000).ToString("0", inv) + " ms one way, " +
                   (LossFraction * 100).ToString("0.#", inv) + "% of packets lost and sent again after " + (RetransmitSeconds * 1000).ToString("0", inv) + " ms" +
                   (PacketBytes > 0 ? " (loss per " + PacketBytes + "-byte packet)" : "") +
                   (BytesPerSecond > 0 ? ", upload " + (BytesPerSecond / 1024).ToString("0", inv) + " KB/s" : "");
        }

        public int ConnectionCount { get { return Inner.ConnectionCount; } }
        /// <summary>Messages still held back.</summary>
        public int Waiting
        {
            get
            {
                int n = _queue.Count;
                foreach (Link l in _links.Values) n += l.Priority.Count + l.Bulk.Count + (l.Current != null ? 1 : 0);
                return n;
            }
        }

        public bool TryDequeue(out NetEvent e) { return Inner.TryDequeue(out e); }

        public void Send(int connId, byte[] payload) { Admit(connId, payload, false); }

        public void SendBulk(int connId, byte[] payload) { if (payload != null && payload.Length > 0) Admit(connId, payload, true); }

        public long BulkBytesWaiting(int connId)
        {
            long n = 0;
            Link l;
            if (_links.TryGetValue(connId, out l)) n += l.BulkBytes;
            var lanes = Inner as ISendLanes;
            if (lanes != null) n += lanes.BulkBytesWaiting(connId);
            return n;
        }

        /// <summary>#332: bulk bytes the simulated link has not sent, plus what the inner transport has not sent of its bulk.</summary>
        public long BulkBytesUnsent(int connId)
        {
            long n = 0;
            Link l;
            if (_links.TryGetValue(connId, out l)) n += l.BulkBytes;
            var unsent = Inner as IBulkUnsent;
            var lanes = Inner as ISendLanes;
            if (unsent != null) n += unsent.BulkBytesUnsent(connId);
            else if (lanes != null) n += lanes.BulkBytesWaiting(connId);
            return n;
        }

        /// <summary>#258: priority bytes that the simulated link has not started sending, plus the inner transport's.</summary>
        public long PriorityBytesWaiting(int connId)
        {
            long n = 0;
            Link l;
            if (_links.TryGetValue(connId, out l)) n += l.PriorityBytes;
            var inner = Inner as IPriorityBacklog;
            long more = inner != null ? inner.PriorityBytesWaiting(connId) : 0;
            return n + Math.Max(0, more);
        }

        void Admit(int connId, byte[] payload, bool bulk)
        {
            if (Dark) { Sent++; Swallowed++; return; }
            double now = _clock();
            if (now < _holdUntil || _held.Count > 0 && !_releasing) { _held.Add(new Pending { Conn = connId, Data = payload, Bulk = bulk }); return; }
            Sent++;
            if (BytesPerSecond <= 0) { Schedule(connId, payload, bulk, now); return; }
            Link l;
            if (!_links.TryGetValue(connId, out l)) _links[connId] = l = new Link { FreeAt = now };
            if (SharedUpload) { if (_sharedFreeAt < now && AllIdle()) _sharedFreeAt = now; }
            else if (l.Idle && l.FreeAt < now) l.FreeAt = now;
            if (bulk) { l.Bulk.Enqueue(payload); l.BulkBytes += payload.Length; }
            else { l.Priority.Enqueue(payload); l.PriorityBytes += payload.Length; }
            if (SharedUpload) PumpShared(now); else Pump(connId, l, now);
        }

        bool AllIdle() { foreach (Link x in _links.Values) if (!x.Idle) return false; return true; }

        /// <summary>Sends over the simulated link whatever it can start by now: priority first, bulk in slices.</summary>
        void Pump(int connId, Link l, double now)
        {
            while (l.FreeAt <= now && !l.Idle) PumpOne(connId, l, ref l.FreeAt);
        }

        /// <summary>SharedUpload: one line for every connection, which take turns (one message or bulk slice each).</summary>
        void PumpShared(double now)
        {
            if (_links.Count == 0) return;
            var keys = new List<int>(_links.Keys);
            keys.Sort();
            while (_sharedFreeAt <= now)
            {
                bool any = false;
                for (int i = 0; i < keys.Count; i++)
                {
                    int k = keys[(_rr + i) % keys.Count];
                    Link l = _links[k];
                    if (l.Idle) continue;
                    PumpOne(k, l, ref _sharedFreeAt);
                    _rr = (_rr + i + 1) % keys.Count;
                    any = true;
                    break;
                }
                if (!any) break;
            }
        }

        /// <summary>Starts one priority message or one bulk slice of the connection over a link free at freeAt.</summary>
        void PumpOne(int connId, Link l, ref double freeAt)
        {
            int slice = Math.Max(1024, Transport.SliceBytes);
            if (l.Priority.Count > 0)
            {
                byte[] p = l.Priority.Dequeue();
                l.PriorityBytes -= p.Length;
                freeAt += (p.Length + 4) / BytesPerSecond;
                Schedule(connId, p, false, freeAt);
                return;
            }
            if (l.Current == null) { l.Current = l.Bulk.Dequeue(); l.Offset = 0; }
            int n = Math.Min(slice, l.Current.Length - l.Offset);
            l.Offset += n;
            l.BulkBytes -= n;
            freeAt += (n + 4) / BytesPerSecond;
            if (l.Offset >= l.Current.Length)
            {
                Schedule(connId, l.Current, true, freeAt);
                l.Current = null;
            }
        }

        void Schedule(int connId, byte[] payload, bool bulk, double sentAt)
        {
            double delay = LatencySeconds + (_random.NextDouble() * 2 - 1) * JitterSeconds;
            bool unreliable = Unreliable != null && Unreliable(payload);
            // One roll per packet and try. With PacketBytes 0 a message is one packet: the same rolls as before #29.
            int packets = PacketBytes > 0 ? Math.Max(1, (payload.Length + 4 + PacketBytes - 1) / PacketBytes) : 1;
            int worst = 0;
            for (int i = 0; i < packets; i++)
            {
                int tries = 0;
                for (; tries < 10 && LossFraction > 0 && _random.NextDouble() < LossFraction; tries++)
                {
                    if (unreliable) { Dropped++; return; }
                    Resent++;
                }
                if (tries > worst) worst = tries;
            }
            if (worst > 0) { delay += worst * RetransmitSeconds; Delayed++; }
            double due = sentAt + Math.Max(0, delay);
            // a stalled link: nothing arrives before it is back, then after the usual delay
            if (sentAt < _stallUntil && due < _stallUntil + LatencySeconds) due = _stallUntil + LatencySeconds;
            if (!unreliable)
            {
                // Reliable means in order: nothing overtakes an earlier reliable message of the same connection that
                // is still on its way, from either lane (#345: a bulk save must not arrive before the priority Welcome
                // sent before it). Equal due times keep the order they were scheduled in (the insert below).
                double last;
                if (_lastDue.TryGetValue(connId, out last) && last > due) due = last;
                _lastDue[connId] = due;
            }
            var item = new Pending { Due = due, Order = _order++, Conn = connId, Data = payload, Bulk = bulk };
            int at = _queue.Count;
            while (at > 0 && _queue[at - 1].Due > due) at--;
            _queue.Insert(at, item);
        }

        public void Poll()
        {
            double now = _clock();
            if (StallsPerMinute > 0 && StallSeconds > 0 && _lastPoll >= 0 && now > _lastPoll)
            {
                double chance = StallsPerMinute * (now - _lastPoll) / 60.0;
                if (_random.NextDouble() < chance) Stall(StallSeconds * (0.5 + _random.NextDouble()));
            }
            _lastPoll = now;
            if (_held.Count > 0 && now >= _holdUntil)
            {
                var held = new List<Pending>(_held); _held.Clear();
                _releasing = true;
                try { foreach (Pending h in held) Admit(h.Conn, h.Data, h.Bulk); } finally { _releasing = false; }
            }
            if (SharedUpload) PumpShared(now);
            else foreach (KeyValuePair<int, Link> kv in _links) Pump(kv.Key, kv.Value, now);
            int n = 0;
            while (n < _queue.Count && _queue[n].Due <= now) n++;
            if (n > 0)
            {
                List<Pending> due = _queue.GetRange(0, n);
                _queue.RemoveRange(0, n);
                var lanes = Inner as ISendLanes;
                foreach (Pending p in due)
                {
                    if (p.Bulk && lanes != null) lanes.SendBulk(p.Conn, p.Data);
                    else Inner.Send(p.Conn, p.Data);
                }
            }
            Inner.Poll();
        }

        /// <summary>
        /// Hands everything still held back (both lanes, in due order) to Inner now, ignoring the simulated delay.
        /// The goodbye before a Dispose uses it (issue #65): Dispose drops the queue, so a held goodbye never left.
        /// </summary>
        public void FlushAll()
        {
            foreach (KeyValuePair<int, Link> kv in _links)
            {
                Link l = kv.Value;
                if (l.Current != null) { Schedule(kv.Key, l.Current, true, 0); l.Current = null; }
                while (l.Priority.Count > 0) Schedule(kv.Key, l.Priority.Dequeue(), false, 0);
                while (l.Bulk.Count > 0) Schedule(kv.Key, l.Bulk.Dequeue(), true, 0);
                l.BulkBytes = 0; l.PriorityBytes = 0;
            }
            List<Pending> all = new List<Pending>(_queue);
            _queue.Clear();
            var lanes = Inner as ISendLanes;
            foreach (Pending p in all)
            {
                if (p.Bulk && lanes != null) lanes.SendBulk(p.Conn, p.Data);
                else Inner.Send(p.Conn, p.Data);
            }
        }

        public void Disconnect(int connId)
        {
            _queue.RemoveAll(p => p.Conn == connId);
            _lastDue.Remove(connId);
            _links.Remove(connId);
            Inner.Disconnect(connId);
        }

        public void Dispose()
        {
            // The goodbye a session queues just before Dispose (the host's Bye) is still held back by the simulated delay: hand it to
            // Inner now, whose own Dispose waits for it to reach the socket. Dropping it here made a client on a slow link see a lost
            // connection and retry a host that had quit (PC run, coop-systems -Net bad-link).
            try { FlushAll(); } catch (Exception) { }
            _queue.Clear();
            _links.Clear();
            Inner.Dispose();
        }
    }
}
