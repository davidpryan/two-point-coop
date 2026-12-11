using System;
using System.Collections.Generic;
using TpcCoop;
using TwoPointCoop.Core.Coop;

/// <summary>The id service: host stamp, client pin and range, exception map, host-state counter, bridge wiring.</summary>
static class IdsTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[ids] " + what); if (!ok) failed++; }

    sealed class Counter : IIdCounter
    {
        public long N = 100;
        public readonly HashSet<long> Live = new HashSet<long>();
        public long Next { get { return N; } set { N = value; } }
        public bool Exists(long id) { return Live.Contains(id); }
        public long Make() { long id = N++; Live.Add(id); return id; }
    }

    public static int Run()
    {
        try { Basics(); Bridge(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "IDS PASSED" : "IDS: " + failed + " FAILED");
        return failed;
    }

    static void Basics()
    {
        var none = new CampusIds();
        var a0 = new PlayerAction();
        none.HostStamp(a0);
        using (none.Pin(a0)) { }
        Check(!a0.Args.ContainsKey("nid"), "no counter yet: stamp and pin do nothing");

        var hc = new Counter { N = 500 }; var host = new CampusIds(hc);
        var cc = new Counter { N = 500 }; var client = new CampusIds(cc);
        var a = new PlayerAction();
        host.HostStamp(a);
        hc.Make(); hc.Make();   // the host's native build made two objects: 500, 501
        Check(a.Get("nid") == "500", "host stamps its counter before the action runs");
        client.EnterClientRange();
        Check(cc.N == CampusIds.ClientLocalBase + 500 && client.InClientRange, "client moves its own objects to the high range");
        long mineBefore = cc.N;
        long x, y;
        using (client.Pin(a)) { x = cc.Make(); y = cc.Make(); }
        Check(x == 500 && y == 501 && cc.N == mineBefore, "a pinned replay creates the host's ids and the client's own counter comes back");
        long local = cc.Make();
        Check(local >= CampusIds.ClientLocalBase, "client-local objects never collide with host ids");

        var shared = new Counter { N = 10 }; var early = new CampusIds(shared);
        var b = new PlayerAction(); b.Args["nid"] = "40";
        using (early.Pin(b)) { shared.Make(); }
        Check(shared.N == 41, "a copy still in the host's range keeps its counter past the ids a replay used");

        cc.Live.Add(700);
        Check(client.SavedId(700) == 0 && client.SavedId(701) == 701, "SavedId: the host's id when free here, else 0");
        client.Bind(700, 9001);
        Check(client.Local(700) == 9001 && client.HostOf(9001) == 700 && client.MappedCount == 1, "a taken id is mapped host -> local");
        client.Bind(702, 702);
        Check(client.MappedCount == 1 && client.Local(702) == 702, "an equal id is not mapped");

        var hs = new HostState();
        host.WriteHostState(hs);
        client.ReadHostState(hs);
        Check(client.HostCounter == hc.N, "the host's counter travels in host state");
        client.Reset();
        Check(client.MappedCount == 0 && !client.InClientRange && client.HostCounter == 0, "reset clears map, range and host counter");
    }

    static void Bridge()
    {
        var h = new FakeCampus("host", 1); var hc = new Counter { N = 300 }; h.Bridge.Ids.Counter = hc;
        var sent = new List<PlayerAction>();
        h.Bridge.LocalAction += sent.Add;
        h.Bridge.Role = CampusRole.Host;
        h.PlayerAddCourse("Robotics");
        Check(sent.Count == 1 && sent[0].Get("nid") == "300", "the bridge stamps the host's own actions");
        string why;
        var req = ActionTable.Op("course.add", "course", "Gastronomy");
        h.Bridge.Apply(req, false, out why);
        Check(req.Get("nid") == "300", "and requests from clients it applies");
        var st = h.Bridge.ReadHostState();
        Check(st.Extra.ContainsKey("nid"), "host state carries the counter");

        var c = new FakeCampus("client", 2) { InLevelFlag = false }; var cc = new Counter { N = 300 }; c.Bridge.Ids.Counter = cc;
        c.Bridge.Role = CampusRole.Client;
        bool? done = null;
        c.Bridge.LoadSnapshot(h.SaveLevel(), ok => done = ok);
        Check(done == true && c.Bridge.Ids.InClientRange && cc.N == CampusIds.ClientLocalBase + 300, "after loading the host's save a client enters its own id range");
    }
}
