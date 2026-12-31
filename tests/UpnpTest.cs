// Automatic port forwarding (src/Core/Net/Upnp.cs) against a fake router on loopback: the description, the SOAP calls
// (external address, add with a lease, a router that only takes permanent leases, delete on stop), the parsing, and the
// advice for public, double-NAT and carrier-grade-NAT addresses. No real network or router.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using TwoPointCoop.Core.Net;

static class UpnpTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[upnp] " + what); if (!ok) failed++; }

    public static int Run()
    {
        try { Parsing(); Router("203.0.113.7", false); Router("100.72.1.2", true); NoRouter(); DisposeDuringAdd(false); DisposeDuringAdd(true); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "UPNP PASSED" : "UPNP: " + failed + " FAILED");
        return failed;
    }

    const string Desc = @"<?xml version=""1.0""?>
<root xmlns=""urn:schemas-upnp-org:device-1-0""><device><deviceType>urn:schemas-upnp-org:device:InternetGatewayDevice:1</deviceType>
<serviceList><service><serviceType>urn:schemas-upnp-org:service:Layer3Forwarding:1</serviceType><controlURL>/ctl/L3F</controlURL></service></serviceList>
<deviceList><device><deviceType>urn:schemas-upnp-org:device:WANDevice:1</deviceType><deviceList><device>
<serviceList>
<service><serviceType>urn:schemas-upnp-org:service:WANPPPConnection:1</serviceType><controlURL>/ctl/PPP</controlURL></service>
<service><serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType><serviceId>urn:upnp-org:serviceId:WANIPConn1</serviceId><controlURL>/ctl/IPConn</controlURL></service>
</serviceList></device></deviceList></device></deviceList></device></root>";

    static void Parsing()
    {
        Check(UpnpText.Location("HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age=120\r\nLocation: http://192.168.1.1:5000/rootDesc.xml\r\nST: x\r\n\r\n") == "http://192.168.1.1:5000/rootDesc.xml", "an SSDP answer's location is read (any case)");
        Check(UpnpText.Location("HTTP/1.1 200 OK\r\nLOCATION: file:///etc/passwd\r\n") == null && UpnpText.Location(null) == null, "only an http location is taken");
        string st, ctl;
        Check(UpnpText.FindWanService(Desc, "http://192.168.1.1:5000/rootDesc.xml", out st, out ctl) && st.EndsWith("WANIPConnection:1") && ctl == "http://192.168.1.1:5000/ctl/IPConn",
            "the WAN IP connection is preferred over PPP and its control address is made absolute (" + st + " " + ctl + ")");
        Check(UpnpText.FindWanService(Desc.Replace("<root ", "<root><URLBase>http://10.0.0.1:80/</URLBase><x ").Replace("</root>", "</x></root>"), "http://192.168.1.1:5000/d.xml", out st, out ctl) && ctl == "http://10.0.0.1/ctl/IPConn", "URLBase wins over the description's own address");
        Check(!UpnpText.FindWanService("<root><service><serviceType>urn:x:Layer3Forwarding:1</serviceType><controlURL>/a</controlURL></service></root>", "http://1.2.3.4/", out st, out ctl), "a router without a WAN connection service is no router for this");
        Check(UpnpText.Tag("<s:Body><u:R><NewExternalIPAddress> 1.2.3.4 </NewExternalIPAddress></u:R>", "NewExternalIPAddress") == "1.2.3.4" && UpnpText.Tag("<a:errorCode>718</a:errorCode>", "errorCode") == "718", "tags are read with or without a namespace prefix");
        Check(UpnpText.SoapBody("AddPortMapping", "urn:x:WANIPConnection:1", new[] { new KeyValuePair<string, string>("NewPortMappingDescription", "a<b&c") }).Contains("<NewPortMappingDescription>a&lt;b&amp;c</NewPortMappingDescription>"), "SOAP arguments are escaped");
        Check(UpnpText.Classify("203.0.113.7") == WanKind.Public && UpnpText.Classify("100.64.0.1") == WanKind.Cgnat && UpnpText.Classify("100.127.255.1") == WanKind.Cgnat && UpnpText.Classify("100.128.0.1") == WanKind.Public
            && UpnpText.Classify("192.168.0.2") == WanKind.Private && UpnpText.Classify("172.20.1.1") == WanKind.Private && UpnpText.Classify("172.32.1.1") == WanKind.Public && UpnpText.Classify("10.1.1.1") == WanKind.Private
            && UpnpText.Classify("") == WanKind.Unknown && UpnpText.Classify("0.0.0.0") == WanKind.Unknown && UpnpText.Classify("nonsense") == WanKind.Unknown, "public, private (double NAT) and carrier-grade NAT addresses are told apart");
        Check(UpnpMapper.Unchunk("4\r\nWiki\r\n5\r\npedia\r\n0\r\n\r\n") == "Wikipedia", "a chunked answer is joined");
        Check(UpnpText.Advice(UpnpState.Mapped, "203.0.113.7", 7777, "").Contains("203.0.113.7:7777") && UpnpText.Advice(UpnpState.Mapped, "100.70.0.1", 7777, "").Contains("Steam")
            && UpnpText.Advice(UpnpState.Mapped, "192.168.0.5", 7777, "").Contains("second router") && UpnpText.Advice(UpnpState.NoRouter, null, 7777, "").Contains("forward TCP 7777"), "the advice line fits each case");
    }

    /// <summary>A fake router: serves the description and answers the SOAP calls; permanentOnly refuses leases with 725.</summary>
    sealed class FakeRouter : IDisposable
    {
        readonly TcpListener _l;
        public readonly List<string> Calls = new List<string>();
        public readonly List<string> Bodies = new List<string>();
        public string Wan; public bool PermanentOnly; public bool Chunked;
        /// <summary>S22-N4: AddPortMapping answers this late; each call is then served on its own thread (a real router answers a Delete meanwhile).</summary>
        public int AddDelayMs;
        /// <summary>Mapping calls in the order the router finished them.</summary>
        public readonly List<string> Done = new List<string>();
        public int Port { get { return ((IPEndPoint)_l.LocalEndpoint).Port; } }
        volatile bool _stop;
        public FakeRouter() { _l = new TcpListener(IPAddress.Loopback, 0); _l.Start(); new Thread(Loop) { IsBackground = true }.Start(); }
        void Loop()
        {
            while (!_stop)
            {
                TcpClient c;
                try { c = _l.AcceptTcpClient(); } catch { return; }
                if (AddDelayMs > 0) { var cc = c; new Thread(() => { try { using (cc) Serve(cc); } catch (Exception) { } }) { IsBackground = true }.Start(); }
                else try { using (c) Serve(c); } catch (Exception) { }
            }
        }
        void Serve(TcpClient c)
        {
            var s = c.GetStream();
            var buf = new MemoryStream(); var b = new byte[4096];
            int headEnd = -1, len = 0;
            while (true)
            {
                int n = s.Read(b, 0, b.Length); if (n <= 0) break;
                buf.Write(b, 0, n);
                string t = Encoding.UTF8.GetString(buf.ToArray());
                if (headEnd < 0 && (headEnd = t.IndexOf("\r\n\r\n")) >= 0)
                {
                    var m = System.Text.RegularExpressions.Regex.Match(t, "Content-Length: (\\d+)");
                    len = m.Success ? int.Parse(m.Groups[1].Value) : 0;
                }
                if (headEnd >= 0 && Encoding.UTF8.GetByteCount(t) >= headEnd + 4 + len) break;
            }
            string req = Encoding.UTF8.GetString(buf.ToArray());
            string first = req.Split('\n')[0];
            string body = headEnd >= 0 ? req.Substring(headEnd + 4) : "";
            string action = null;
            var sa = System.Text.RegularExpressions.Regex.Match(req, "SOAPAction: \"[^#]*#(\\w+)\"");
            if (sa.Success) action = sa.Groups[1].Value;
            lock (Calls) { Calls.Add(action ?? first.Trim()); Bodies.Add(body); }
            int code = 200; string content;
            if (first.StartsWith("GET /desc.xml")) content = Desc;
            else if (action == "GetExternalIPAddress") content = "<s:Envelope><s:Body><u:GetExternalIPAddressResponse><NewExternalIPAddress>" + Wan + "</NewExternalIPAddress></u:GetExternalIPAddressResponse></s:Body></s:Envelope>";
            else if (action == "AddPortMapping" && PermanentOnly && !body.Contains("<NewLeaseDuration>0<")) { code = 500; content = "<s:Envelope><s:Body><s:Fault><detail><UPnPError><errorCode>725</errorCode><errorDescription>OnlyPermanentLeasesSupported</errorDescription></UPnPError></detail></s:Fault></s:Body></s:Envelope>"; }
            else if (action == "AddPortMapping" || action == "DeletePortMapping") content = "<s:Envelope><s:Body><u:" + action + "Response/></s:Body></s:Envelope>";
            else { code = 404; content = ""; }
            if (action == "AddPortMapping" && AddDelayMs > 0) Thread.Sleep(AddDelayMs);
            if (action == "AddPortMapping" || action == "DeletePortMapping") lock (Calls) Done.Add(action);
            byte[] cb = Encoding.UTF8.GetBytes(content);
            string head = "HTTP/1.1 " + code + (code == 200 ? " OK" : " Error") + "\r\nContent-Type: text/xml\r\n" + (Chunked ? "Transfer-Encoding: chunked\r\n" : "Content-Length: " + cb.Length + "\r\n") + "Connection: close\r\n\r\n";
            byte[] hb = Encoding.ASCII.GetBytes(head);
            s.Write(hb, 0, hb.Length);
            if (Chunked) { byte[] x = Encoding.ASCII.GetBytes(cb.Length.ToString("x") + "\r\n"); s.Write(x, 0, x.Length); s.Write(cb, 0, cb.Length); x = Encoding.ASCII.GetBytes("\r\n0\r\n\r\n"); s.Write(x, 0, x.Length); }
            else s.Write(cb, 0, cb.Length);
        }
        public void Dispose() { _stop = true; try { _l.Stop(); } catch { } }
    }

    static bool Wait(Func<bool> f, int ms) { var w = System.Diagnostics.Stopwatch.StartNew(); while (!f() && w.ElapsedMilliseconds < ms) Thread.Sleep(10); return f(); }

    static void Router(string wan, bool permanentOnly)
    {
        using (var r = new FakeRouter { Wan = wan, PermanentOnly = permanentOnly, Chunked = permanentOnly })
        {
            var m = new UpnpMapper { Discover = ms => new List<string> { "http://127.0.0.1:" + r.Port + "/desc.xml" }, InternalClient = "192.168.1.50" };
            m.Start(7787);
            Check(Wait(() => m.State != UpnpState.Working, 5000) && m.State == UpnpState.Mapped, wan + ": the port is opened (" + m.State + " " + m.Why + ")");
            string add;
            lock (r.Calls) add = r.Bodies[r.Calls.LastIndexOf("AddPortMapping")];
            Check(add.Contains("<NewExternalPort>7787<") && add.Contains("<NewInternalPort>7787<") && add.Contains("<NewProtocol>TCP<") && add.Contains("<NewInternalClient>192.168.1.50<") && add.Contains("<NewLeaseDuration>" + (permanentOnly ? "0" : UpnpMapper.LeaseSeconds.ToString()) + "<"),
                wan + ": TCP 7787 to this computer" + (permanentOnly ? ", permanently after the router refused a lease (725)" : ", with a lease so a crash leaves nothing behind for long") + (permanentOnly ? " (chunked answers)" : ""));
            Check(m.WanIp == wan, wan + ": the router's public address is read (" + m.WanIp + ")");
            Check(permanentOnly ? m.Advice.Contains("Steam") : m.Advice.Contains(wan + ":7787"), wan + ": " + m.Advice);
            m.Dispose();
            bool deleted = Wait(() => { lock (r.Calls) return r.Calls.Contains("DeletePortMapping"); }, 3000) && Wait(() => m.State == UpnpState.Removed, 1000);
            Check(deleted, wan + ": stopping hosting closes the port again");
        }
    }

    /// <summary>
    /// S22-N4: hosting stops while an Add is on its way to the router (the first one, or a renewal). The port must end
    /// closed: the Delete is sent after the Add has finished, and only once.
    /// </summary>
    static void DisposeDuringAdd(bool renewal)
    {
        int lease = UpnpMapper.LeaseSeconds;
        string what = renewal ? "a renewal" : "the first mapping";
        try
        {
            if (renewal) UpnpMapper.LeaseSeconds = 1;   // renews every 500 ms
            using (var r = new FakeRouter { Wan = "203.0.113.7", AddDelayMs = 400 })
            {
                var m = new UpnpMapper { Discover = ms => new List<string> { "http://127.0.0.1:" + r.Port + "/desc.xml" }, InternalClient = "192.168.1.50" };
                m.Start(7787);
                int addsBefore = renewal ? 2 : 1;
                Wait(() => { lock (r.Calls) return r.Calls.Count(x => x == "AddPortMapping") >= addsBefore; }, 5000);
                Thread.Sleep(50);   // the Add is being answered
                m.Dispose();
                Thread.Sleep(1200);
                List<string> done; lock (r.Calls) done = r.Done.ToList();
                int deletes = done.Count(x => x == "DeletePortMapping");
                Check(done.Count > 0 && done[done.Count - 1] == "DeletePortMapping" && deletes == 1,
                    "hosting stopped during " + what + ": the port ends closed, removed once (" + string.Join(",", done) + ")");
                Check(done.Count(x => x == "AddPortMapping") == addsBefore, "hosting stopped during " + what + ": no Add after it (" + string.Join(",", done) + ")");
            }
        }
        finally { UpnpMapper.LeaseSeconds = lease; }
    }

    static void NoRouter()
    {
        var m = new UpnpMapper { Discover = ms => new List<string>() };
        m.Start(7777);
        Check(Wait(() => m.State != UpnpState.Working, 3000) && m.State == UpnpState.NoRouter && m.Advice.Contains("forward TCP 7777"), "no router answering: the host is told to forward by hand or use Steam (" + m.State + ")");
        m.Dispose();
        // a router address where nothing listens: fails quickly, hosting is not held up
        var m2 = new UpnpMapper { Discover = ms => new List<string> { "http://127.0.0.1:1/desc.xml" } };
        var w = System.Diagnostics.Stopwatch.StartNew();
        m2.Start(7777);
        Check(Wait(() => m2.State != UpnpState.Working, 5000) && m2.State == UpnpState.NoRouter && w.ElapsedMilliseconds < 5000, "a router that does not answer its description: no mapping, in " + w.ElapsedMilliseconds + " ms");
        m2.Dispose();
    }
}
