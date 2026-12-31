using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

/// <summary>Getting into a game: what people paste as an address, recent hosts, what a failed connection says, the download's
/// progress line, the status line, and how long notices stay up.</summary>
static class ConnectTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[connect] " + what); if (!ok) failed++; }

    public static int Run()
    {
        failed = 0;
        try { Pasted(); Recent(); Kinds(); Texts(); RealFailures(); FinalError(); OwnAddresses(); Progress(); HostSeesPercent(); Phases(); Toasts(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "CONNECT PASSED" : "CONNECT: " + failed + " FAILED");
        return failed;
    }

    static void Good(string text, string host, int port)
    {
        string h, e; int p;
        bool ok = AddressParser.TryParse(text, 7777, out h, out p, out e);
        Check(ok && h == host && p == port, "\"" + text.Replace("\n", "\\n") + "\" -> " + host + " " + port + (ok ? " (" + h + " " + p + ")" : " (refused: " + e + ")"));
    }

    static void Bad(string text, string says)
    {
        string h, e; int p;
        bool ok = AddressParser.TryParse(text, 7777, out h, out p, out e);
        string shown = text == null ? "null" : text.Length > 60 ? text.Substring(0, 60) + "..." : text;
        Check(!ok && !string.IsNullOrEmpty(e) && e.IndexOf(says, StringComparison.OrdinalIgnoreCase) >= 0, "\"" + shown + "\" refused with \"" + says + "\" (" + (ok ? "accepted as " + h + " " + p : e) + ")");
    }

    static void Pasted()
    {
        Good("Players can join at 203.0.113.7:7777", "203.0.113.7", 7777);
        Good("Router port 7790 opened automatically. Players can join at 203.0.113.7:7790.", "203.0.113.7", 7790);
        Good("Same network: 192.168.1.20:7777", "192.168.1.20", 7777);
        Good("  \"203.0.113.7:7780\"  ", "203.0.113.7", 7780);
        Good("'100.64.0.5'", "100.64.0.5", 7777);
        Good("\u201c203.0.113.7:7780\u201d", "203.0.113.7", 7780);
        Good("`203.0.113.7:7780`", "203.0.113.7", 7780);
        Good("(203.0.113.7:7780).", "203.0.113.7", 7780);
        Good("join me on 203.0.113.7, port 7801 ok?", "203.0.113.7", 7801);
        Good("ip 203.0.113.7 port: 7801", "203.0.113.7", 7801);
        Good("203.0.113.7 : 7801", "203.0.113.7", 7801);
        Good("203.0.113.7:7801\r\n", "203.0.113.7", 7801);
        Good("hey\n203.0.113.7:7801\nsee you", "203.0.113.7", 7801);
        Good("http://203.0.113.7:7801/", "203.0.113.7", 7801);
        Good("203.0.113.7 (203.0.113.7:7801)", "203.0.113.7", 7801);
        Good("come to me.duckdns.org tonight", "me.duckdns.org", 7777);
        Good("it is example.com:7801 now", "example.com", 7801);
        Good("BIG-DIPPER", "BIG-DIPPER", 7777);
        Good("my_pc.local:7801", "my_pc.local", 7801);
        Good("IPv6: [2001:db8::5]:7801.", "2001:db8::5", 7801);
        Good("use 2001:db8::5 please", "2001:db8::5", 7777);
        Good("localhost", "localhost", 7777);

        Bad("", "Type or paste"); Bad(null, "Type or paste"); Bad(" \n ", "Type or paste");
        Bad("see you at 8.30 tonight", "does not look like an address");
        Bad("8.30", "does not look like an address");
        Bad("7777", "does not look like an address");
        Bad("1.2.3", "does not look like an address");
        Bad("256.1.1.1", "does not look like an address");
        Bad("1.2.3.4.5", "does not look like an address");
        Bad("0.0.0.0", "does not look like an address");
        Bad("255.255.255.255", "does not look like an address");
        Bad("[::]:7777", "does not look like an address");
        Bad("name..com", "does not look like an address");
        Bad("-x-", "does not look like an address");
        Bad("a/b", "does not look like an address");
        Bad("rm;echo", "does not look like an address");
        Bad("The host is not here, e.g. try later: thanks", "does not look like an address");
        Bad("12:30:45", "does not look like an address");
        Bad("join 203.0.113.7:99999 now", "Port must be");
        Bad("203.0.113.7 port 99999", "Port must be");
        Bad("203.0.113.7:", "Port must be");
        Bad("192.168.1.20:7777 at home, 203.0.113.7:7777 outside", "more than one address");
        Bad(new string('x', 5000), "too much text");
        var rnd = new Random(5); int threw = 0;
        for (int i = 0; i < 20000; i++)
        {
            var c = new char[rnd.Next(0, 40)];
            for (int k = 0; k < c.Length; k++) c[k] = rnd.Next(3) == 0 ? "0123456789.:[] \"%-"[rnd.Next(18)] : (char)rnd.Next(1, rnd.Next(2) == 0 ? 127 : 0xffff);
            string h, e; int p;
            try { bool ok = AddressParser.TryParse(new string(c), 7777, out h, out p, out e); if (ok ? h.Length == 0 || p < 1 || p > 65535 || h.IndexOf('#') >= 0 || h.IndexOf(' ') >= 0 : string.IsNullOrEmpty(e)) threw++; }
            catch (Exception) { threw++; }
        }
        Check(threw == 0, "20,000 random texts: never an exception, a result always has a host and a port (" + threw + " bad)");
    }

    static void Recent()
    {
        var r = new RecentHosts();
        Check(r.Add("192.168.1.20", 7777) && !r.Add("192.168.1.20", 7777) && r.Items.Count == 1, "joining the same host again changes nothing");
        r.Add("2001:db8::5", 7780); r.Add("Home.example", 7777);
        Check(r.ToCfg() == "Home.example:7777, [2001:db8::5]:7780, 192.168.1.20:7777", "newest first, one coop.cfg line: " + r.ToCfg());
        Check(r.Add("home.EXAMPLE", 7780) && r.Add("home.example", 7777) && r.Items.Count == 4 && r.Items[0] == "home.example:7777", "a host joined again moves to the front, another port is another entry");
        for (int i = 1; i < 9; i++) r.Add("10.0.0." + i, 7777);
        Check(r.Items.Count == RecentHosts.Max && r.Items[0] == "10.0.0.8:7777" && r.Items[4] == "10.0.0.4:7777", "only the last 5 are kept");
        var b = new RecentHosts(); b.FromCfg(r.ToCfg(), 7777);
        Check(b.Items.SequenceEqual(r.Items), "saved and read back");
        b.FromCfg("10.0.0.1, 10.0.0.1:7777,, nonsense here , 0.0.0.0:1, [2001:db8::5]:7780, 1.1.1.1:99999", 7777);
        Check(b.Items.SequenceEqual(new[] { "10.0.0.1:7777", "[2001:db8::5]:7780" }), "a hand-edited line: bad and double entries are left out (" + b.ToCfg() + ")");
        Check(!b.Add("", 7777) && !b.Add("10.0.0.3", 0) && b.Items.Count == 2, "nothing empty gets in");
    }

    static IPAddress A(string s) { return IPAddress.Parse(s); }

    static void Kinds()
    {
        var want = new Dictionary<string, AddressKind>
        {
            { "127.0.0.1", AddressKind.Loopback }, { "::1", AddressKind.Loopback }, { "10.1.2.3", AddressKind.Private }, { "172.16.0.1", AddressKind.Private }, { "172.31.9.9", AddressKind.Private },
            { "172.32.0.1", AddressKind.Public }, { "192.168.0.9", AddressKind.Private }, { "169.254.3.4", AddressKind.LinkLocal }, { "100.64.0.1", AddressKind.Shared }, { "100.127.255.1", AddressKind.Shared },
            { "100.63.0.1", AddressKind.Public }, { "100.128.0.1", AddressKind.Public }, { "203.0.113.7", AddressKind.Public }, { "8.8.8.8", AddressKind.Public }, { "224.0.0.1", AddressKind.Unknown },
            { "255.255.255.255", AddressKind.Unknown }, { "0.0.0.0", AddressKind.Unknown }, { "fe80::1", AddressKind.LinkLocal }, { "fd7a:115c:a1e0::1", AddressKind.Private }, { "2001:db8::5", AddressKind.Public },
            { "::", AddressKind.Unknown }, { "ff02::1", AddressKind.Unknown }, { "::ffff:192.168.1.2", AddressKind.Private },
        };
        var bad = want.Where(kv => ConnectHelp.KindOf(A(kv.Key)) != kv.Value).Select(kv => kv.Key + "=" + ConnectHelp.KindOf(A(kv.Key))).ToArray();
        Check(bad.Length == 0 && ConnectHelp.KindOf(null) == AddressKind.Unknown, "address kinds " + string.Join(", ", bad));
    }

    static string T(string ip, SocketError e, bool own = false) { return ConnectHelp.Text(ip, 7777, A(ip), e, own, "system text"); }

    static void Texts()
    {
        string lan = T("192.168.1.20", SocketError.TimedOut), ts = T("100.70.1.2", SocketError.TimedOut), pub = T("203.0.113.7", SocketError.TimedOut), self = T("127.0.0.1", SocketError.ConnectionRefused);
        Check(lan.Contains("no answer") && lan.Contains("only works on the host's own network") && lan.Contains("Windows Firewall"), "private address, no answer: " + lan);
        Check(ts.Contains("Tailscale") && ts.Contains("turned on"), "100.64/10, no answer: " + ts);
        Check(pub.Contains("router") && pub.Contains("7777") && pub.Contains("hosting"), "public address, no answer: " + pub);
        Check(self.Contains("this computer") && self.Contains(ConnectHelp.NobodyHosting), "own machine: " + self);
        Check(T("192.168.1.5", SocketError.ConnectionRefused, true).Contains("this computer"), "own LAN address counts as own machine too");
        Check(T("192.168.1.20", SocketError.ConnectionRefused).Contains("nobody is hosting there now"), "refused keeps the words CoopRunner.AfterClose looks for: " + T("192.168.1.20", SocketError.ConnectionRefused));
        Check(T("192.168.1.20", SocketError.NetworkUnreachable).Contains("another network") && T("203.0.113.7", SocketError.HostUnreachable).Contains("internet connection"), "unreachable, by kind");
        Check(ConnectHelp.Text("nohost.example", 7777, null, SocketError.HostNotFound, false, null).Contains("Check the spelling"), "unknown name");
        Check(ConnectHelp.Text("fe80::1", 7777, A("fe80::1"), SocketError.TimedOut, false, null).StartsWith("Could not connect to [fe80::1]:7777: "), "IPv6 in brackets");
        int n = 0; var wrong = new List<string>();
        foreach (SocketError e in Enum.GetValues(typeof(SocketError)))
            foreach (string ip in new[] { "127.0.0.1", "192.168.1.20", "169.254.1.1", "100.70.1.2", "203.0.113.7", "2001:db8::5", null })
            {
                n++;
                string s = ConnectHelp.Text(ip ?? "name.example", 7777, ip == null ? null : A(ip), e, false, null);
                bool refused = e == SocketError.ConnectionRefused;
                if (!s.StartsWith("Could not connect to ") || !s.EndsWith(".") || s.Contains("..") || s.Length > 420 || s.Contains("SocketError") || refused != s.Contains(ConnectHelp.NobodyHosting)) wrong.Add(e + "/" + ip + ": " + s);
            }
        Check(wrong.Count == 0, n + " combinations of error and address: a whole sentence, at most 420 characters, \"nobody is hosting\" only when refused" + (wrong.Count > 0 ? ": " + wrong[0] : ""));
    }

    static NetEvent ErrorOf(string host, int port, out string note)
    {
        note = "";
        using (var t = new Transport())
        {
            t.Connect(host, port);
            var until = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < until)
            {
                NetEvent e;
                while (t.TryDequeue(out e)) { if (e.Kind == NetEventKind.Note) note += e.Text; else return e; }
                Thread.Sleep(5);
            }
        }
        return null;
    }

    static void RealFailures()
    {
        string note;
        var e = ErrorOf("127.0.0.1", 7391, out note);
        Check(e != null && e.Kind == NetEventKind.Error && e.Text.Contains(ConnectHelp.NobodyHosting) && e.Text.Contains("this computer") && !e.Final, "a real refused connection: " + (e == null ? "no event" : e.Text));
        Check(note.Contains("ConnectionRefused"), "the system's error goes to the log: " + note);
        e = ErrorOf("no-such-host.invalid", 7391, out note);
        Check(e != null && e.Kind == NetEventKind.Error && (e.Text.Contains("no computer with that name") || e.Text.Contains("could not be looked up")), "a real unknown name: " + (e == null ? "no event" : e.Text) + " / " + note);
        int old = Transport.ConnectTimeoutSeconds;
        try
        {
            Transport.ConnectTimeoutSeconds = 1;
            // a listener with a full backlog does not answer on Linux; elsewhere it may, so only the text of a failure is checked
            e = ErrorOf("192.0.2.1", 7391, out note);
            Check(e == null || e.Kind != NetEventKind.Error || (e.Text.StartsWith("Could not connect to 192.0.2.1:7391: ") && e.Text.EndsWith(".")), "an address nobody has: " + (e == null ? "-" : e.Text) + " / " + note);
        }
        finally { Transport.ConnectTimeoutSeconds = old; }
    }

    /// <summary>A failure that trying again cannot cure ends the session like a refusal, so the runner does not retry it.</summary>
    static void FinalError()
    {
        var net = new ScriptedTransport();
        double now = 0;
        var log = new List<string>();
        var s = new CoopSession(new FakeHospital("Ann", 1), net, Role.Client, new SessionOptions { Name = "Ann", Log = log.Add }, () => now);
        string rejected = null, closed = null;
        s.Rejected += r => rejected = r; s.Closed += r => closed = r;
        net.Queue.Enqueue(new NetEvent { Kind = NetEventKind.Note, Text = "the system said no" });
        net.Queue.Enqueue(new NetEvent { Kind = NetEventKind.Error, Text = "not an address", Final = true });
        s.Update();
        Check(rejected == "not an address" && closed == null && s.State == ClientState.Closed && s.RejectReason == "not an address", "a final error is a refusal, not a lost link");
        Check(log.Any(l => l.Contains("the system said no")), "a transport's note reaches the log");
    }

    sealed class ScriptedTransport : ITransport
    {
        public readonly Queue<NetEvent> Queue = new Queue<NetEvent>();
        public int ConnectionCount { get { return 0; } }
        public void Poll() { }
        public bool TryDequeue(out NetEvent e) { e = Queue.Count > 0 ? Queue.Dequeue() : null; return e != null; }
        public void Send(int connId, byte[] payload) { }
        public void Disconnect(int connId) { }
        public void Dispose() { }
    }

    static LocalAddress L(string ip, string adapter, bool router)
    {
        var a = new LocalAddress { Address = A(ip), HasRouter = router };
        LocalAddresses.Classify(a, adapter);
        return a;
    }

    static void OwnAddresses()
    {
        var all = new List<LocalAddress>
        {
            L("172.20.0.1", "vEthernet (WSL) Hyper-V Virtual Ethernet Adapter", false), L("100.70.1.2", "Tailscale", false), L("192.168.56.1", "VirtualBox Host-Only Ethernet Adapter", false),
            L("10.147.17.5", "ZeroTier One [abc] ZeroTier Virtual Port", false), L("192.168.1.20", "Ethernet Intel", true), L("169.254.1.2", "Wi-Fi", false), L("203.0.113.9", "modem", true),
        };
        var share = LocalAddresses.ToShare(all, 3);
        Check(string.Join(" ", share.Select(a => a.Address.ToString()).ToArray()) == "192.168.1.20 100.70.1.2 10.147.17.5", "to share: home network first, then VPNs, no virtual machines (" + string.Join(" ", share.Select(a => a.ToString()).ToArray()) + ")");
        Check(share[0].Label == "Same network" && share[1].Label == "VPN address", "labels");
        Check(LocalAddresses.BroadcastOf(A("192.168.1.20"), A("255.255.255.0")).ToString() == "192.168.1.255" && LocalAddresses.BroadcastOf(A("10.1.2.3"), A("255.255.0.0")).ToString() == "10.1.255.255"
            && LocalAddresses.BroadcastOf(A("100.70.1.2"), A("255.255.255.255")) == null && LocalAddresses.BroadcastOf(A("192.168.1.20"), null).ToString() == "192.168.1.255", "broadcast addresses");
        Check(LocalAddresses.IsOwn(IPAddress.Loopback) && !LocalAddresses.IsOwn(A("192.0.2.1")) && !LocalAddresses.IsOwn(null), "own machine or not");
        var la = new LocalAddresses(); la.Refresh(0, 5);
        var until = DateTime.UtcNow.AddSeconds(10); while (!la.Ready && DateTime.UtcNow < until) Thread.Sleep(5);
        Check(la.Ready, "this computer's addresses are read in the background (" + string.Join(", ", la.Current.Select(a => a.ToString()).ToArray()) + ")");
        Check(UpnpText.JoinAddress(UpnpState.Mapped, "203.0.113.7", 7777) == "203.0.113.7:7777" && UpnpText.JoinAddress(UpnpState.Mapped, "100.70.1.2", 7777) == "" && UpnpText.JoinAddress(UpnpState.Mapped, null, 7777) == ""
            && UpnpText.JoinAddress(UpnpState.Failed, "203.0.113.7", 7777) == "", "public address to copy only when it works");
    }

    static void Progress()
    {
        const long MB = 1024 * 1024;
        var p = new JoinProgress();
        Check(p.Text(0) == "" && !p.Receiving && p.Percent == 0, "nothing yet");
        p.Report(0, 20 * MB, 0);
        Check(p.Receiving && p.Text(0) == "0%   0.0 of 20.0 MB", "starts at 0: " + p.Text(0));
        for (int i = 1; i <= 40; i++) p.Report(i * MB / 4, 20 * MB, i * 0.25);
        Check(p.Percent == 50 && Math.Abs(p.Speed(10) - MB) < MB / 20 && p.Text(10) == "50%   10.0 of 20.0 MB   1.0 MB/s   about 10 seconds left", "half way: " + p.Text(10));
        double stalled = p.Speed(30);
        Check(stalled < MB / 3.0 && stalled > 0, "the speed falls while nothing comes (" + JoinProgress.SpeedText(stalled) + ")");
        for (int i = 1; i <= 40; i++) p.Report(10 * MB + i * MB / 16, 20 * MB, 10 + i * 0.25);
        Check(Math.Abs(p.Speed(20) - MB / 4) < MB / 40, "and follows a slower line (" + JoinProgress.SpeedText(p.Speed(20)) + ")");
        p.Report(20 * MB - 1, 20 * MB, 21); Check(p.Percent == 99 && p.Receiving, "never 100% before the end");
        p.Report(20 * MB, 20 * MB, 21.5); Check(p.Percent == 100 && !p.Receiving && p.Fraction == 1f, "done");
        p.Report(0, 300 * 1024, 30); Check(p.Receiving && p.Text(30) == "0%   0 of 300 KB", "a second save starts over: " + p.Text(30));
        p.Report(-5, 100, 31); p.Report(5, 0, 31); Check(p.Total == 300 * 1024, "nonsense ignored");
        p.Report(0, 2000 * MB, 40); p.Report(1500 * MB, 2000 * MB, 41); Check(p.Percent == 75, "no overflow on big saves");
        Check(JoinProgress.Left(2) == "a few seconds left" && JoinProgress.Left(41) == "about 45 seconds left" && JoinProgress.Left(70) == "about 1 minute left" && JoinProgress.Left(200) == "about 3 minutes left", "time left in words");
    }

    /// <summary>Both ends of a real session pair over a slow link: the host's percent and the joiner's progress rise to 100.</summary>
    static void HostSeesPercent()
    {
        var w = new SimWorld("bad-link", 5);
        w.Host.Lag.BytesPerSecond = 64 * 1024;
        var noise = new byte[400 * 1024]; new Random(3).NextBytes(noise);
        w.Host.Game.PadData = noise;
        var c = w.AddClient("Ann");
        var prog = new JoinProgress(); var host = new List<int>(); int mine = 0, last = -1; bool back = false;
        c.Session.LoadProgress += (g, t) => prog.Report(g, t, w.Hub.Now);
        w.RunUntil(() =>
        {
            var info = w.Host.Session.Players.FirstOrDefault(p => p.Index == 1);
            int now = info == null ? -1 : w.Host.Session.LoadPercentOf(1);
            if (now >= 0) { if (now < last) back = true; last = now; if (!host.Contains(now)) host.Add(now); }
            if (prog.Receiving) mine++;
            return w.Active(c);
        }, 120);
        Check(w.Active(c), "joined");
        w.Run(2);
        Check(host.Count >= 4 && !back && host.Contains(100), "the host sees the percent rise (" + string.Join(" ", host.Select(x => x.ToString()).ToArray()) + ")");
        Check(prog.Percent == 100 && mine > 10, "the joiner's bar runs to 100");
        Check(w.Host.Session.LoadPercentOf(1) == -1 && w.Host.Session.LoadPercentOf(7) == -1 && c.Session.LoadPercentOf(1) == -1, "-1 when nobody is loading, and on a client");
    }

    static void Phases()
    {
        Func<Action<PhaseInfo>, string> host = f => { var i = new PhaseInfo { Mode = CoopMode.Host, Port = 7777, HasSession = true }; f(i); return PhaseText.Of(i); };
        Func<Action<PhaseInfo>, string> join = f => { var i = new PhaseInfo { Mode = CoopMode.Join, Address = "192.168.1.20", Port = 7777, HasSession = true, Retries = 5, Place = "museum" }; f(i); return PhaseText.Of(i); };
        Action<string, string> eq = (got, want) => Check(got == want, "\"" + want + "\"" + (got == want ? "" : " but got \"" + got + "\""));
        eq(PhaseText.Of(new PhaseInfo()), "Not in a co-op game");
        eq(host(i => i.HasSession = false), "Waiting for you to load a hospital. Friends can join after that.");
        eq(host(i => { }), "Your game is open on port 7777. Waiting for players to join.");
        eq(host(i => i.LastLeft = "Bob"), "Your game is open on port 7777. Nobody else is here now (Bob left).");
        eq(host(i => i.Connecting = 1), "1 player is connecting...");
        eq(host(i => i.Playing = 1), "Playing with 1 other player.");
        eq(host(i => { i.Playing = 2; i.Loading.Add(new KeyValuePair<string, int>("Bob", 43)); }), "Playing with 2 other players. Bob is getting your hospital (43%).");
        eq(host(i => { i.Loading.Add(new KeyValuePair<string, int>("Bob", 100)); i.Loading.Add(new KeyValuePair<string, int>("", -1)); }), "Bob is opening your hospital, A player is getting your hospital.");
        eq(host(i => { i.Link = LinkKind.Steam; i.LobbyReady = false; }), "Opening a Steam lobby...");
        eq(host(i => { i.Link = LinkKind.Steam; i.LobbyCode = "K7Q-2M9X"; }), "Your game is open (lobby code K7Q-2M9X). Waiting for players to join.");
        eq(host(i => i.Stopped = "port 7777 cannot be opened"), "Stopped. Port 7777 cannot be opened.");
        eq(join(i => i.State = ClientState.Connecting), "Connecting to 192.168.1.20:7777...");
        eq(join(i => { i.State = ClientState.Connecting; i.Attempt = 2; }), "Connecting to 192.168.1.20:7777 (try 3)...");
        eq(join(i => { i.State = ClientState.Connecting; i.Attempt = 2; i.Reached = true; }), "Reconnecting to 192.168.1.20:7777 (try 2 of 5)...");
        eq(join(i => i.State = ClientState.Handshake), "Connected. Asking the host to let you in...");
        eq(join(i => i.State = ClientState.Loading), "Waiting for the host to send the museum...");
        var p = new JoinProgress(); p.Report(0, 1000 * 1024, 0); p.Report(500 * 1024, 1000 * 1024, 1);
        eq(join(i => { i.State = ClientState.Loading; i.Progress = p; i.Now = 1; }), "Getting the host's museum: 50%   500 of 1000 KB   500 KB/s   a few seconds left");
        eq(join(i => { i.State = ClientState.Loading; i.Opening = true; }), "Opening the host's museum...");
        eq(join(i => { i.State = ClientState.Active; i.InLevel = true; i.PlayerNumber = 2; }), "Playing in the host's museum as player 2.");
        eq(join(i => { i.HasSession = false; i.Why = "the connection to the host was lost"; i.RetryIn = 3.2; i.Attempt = 1; i.Reached = true; }), "The connection to the host was lost. Trying again in 4 seconds (try 1 of 5).");
        eq(join(i => { i.HasSession = false; i.Waiting = "Steam: not running"; }), "Steam: not running. Trying again...");
        eq(join(i => { i.State = ClientState.Closed; i.RejectReason = "wrong password"; }), "Wrong password.");
        int bad = 0;
        foreach (CoopMode m in Enum.GetValues(typeof(CoopMode))) foreach (LinkKind l in Enum.GetValues(typeof(LinkKind))) foreach (ClientState st in Enum.GetValues(typeof(ClientState)))
            foreach (bool ses in new[] { true, false })
            {
                string t = PhaseText.Of(new PhaseInfo { Mode = m, Link = l, State = st, HasSession = ses });
                if (string.IsNullOrEmpty(t) || t.Contains("client") || t.Contains("handshake") || t.Contains("(s)")) bad++;
            }
        Check(bad == 0, "every state has a line without jargon");
    }

    static void Toasts()
    {
        var q = new ToastQueue();
        string longText = ConnectHelp.Text("203.0.113.7", 7777, A("203.0.113.7"), SocketError.TimedOut, false, null);
        Check(q.LifeOf("Ann joined", ToastKind.Good) == 6 && q.LifeOf("No", ToastKind.Error) == 10 && q.LifeOf("No", ToastKind.Warn) == 8, "short: 6 s, a warning 8 s, an error 10 s");
        Check(q.LifeOf(longText, ToastKind.Error) == q.MaxLifetime && q.LifeOf(new string('x', 100), ToastKind.Info) == 10, "a long text stays up longer, at most " + q.MaxLifetime + " s");
        q.Add("Ann joined", ToastKind.Good, 0); q.Add(longText, ToastKind.Error, 0);
        Check(q.Visible(7).Count == 1 && q.Visible(18.5)[0].Alpha == 1f && q.Visible(19.5)[0].Alpha < 1f && q.Visible(20).Count == 0, "each goes at its own time");
        q.Add("the link is gone", ToastKind.Error, 30);
        Check(q.Add("the link is gone", ToastKind.Error, 35) && q.Visible(36).Count == 1 && q.Visible(44)[0].Alpha == 1f, "the same text again takes the first one's place instead of standing twice");
    }
}
