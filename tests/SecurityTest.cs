// The host against a hostile or broken peer: anyone who can reach the host's port (an open port forward, a leaked
// address) can send it anything. On the in-memory SimHub with the simulated clock:
//   - malformed packets: random bytes, truncated and mutated real messages, before and after a Hello, never crash or
//     wedge the host, never make it allocate without bound, and the honest player keeps playing;
//   - connections that never say Hello are closed, and only a few may wait at once;
//   - a welcomed player flooding requests is dropped, without the host applying the flood;
//   - join spam (Hello after Hello under new names) cannot make the host save its game over and over;
//   - names, keys and cursor numbers from the wire are cleaned (length, control characters, NaN);
//   - a lobby password: right one joins, wrong one or none is refused for good (no reconnect loop), a replayed Hello
//     from an earlier connection does not get in, and guessing is slowed down.
using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

static class SecurityTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[sec] " + what); if (!ok) failed++; }

    public static int Run()
    {
        try
        {
            Fuzz(1, false); Fuzz(2, true); Fuzz(3, true);
            SilentConnections();
            RequestFlood();
            JoinSpam();
            CleanFields();
            Password();
        }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "SEC PASSED" : "SEC: " + failed + " FAILED");
        return failed;
    }

    /// <summary>A raw connection to the host that sends whatever the test says (not a CoopSession).</summary>
    sealed class Raw
    {
        public SimHub.End End;
        public readonly List<Message> Got = new List<Message>();
        public bool Closed;
        public void Send(byte[] b) { End.Send(1, b); }
        public void Send(Message m) { Send(Protocol.Encode(m)); }
        public void Pump()
        {
            NetEvent e;
            while (End.TryDequeue(out e))
            {
                if (e.Kind == NetEventKind.Disconnected) Closed = true;
                else if (e.Kind == NetEventKind.Data) { try { Got.Add(Protocol.Decode(e.Data)); } catch (Exception) { } }
            }
        }
    }

    static Raw Attach(SimWorld w) { var r = new Raw { End = w.Hub.Connect() }; return r; }

    static Message Hello(string name, string key, string facts = "")
    {
        return new Message
        {
            Type = MsgType.Hello, ProtocolVersion = Protocol.Version, Text = name, GameVersion = "1.30.0 (Windows 1)", HasFingerprint = true, ModVersion = "0.1.0",
            Dlcs = new List<string> { "base", "pharma" }, PlayerKey = key, JoinFacts = JoinCheck.Encode("windows", "-") + facts, Area = "",
        };
    }

    static int HostErrors(SimWorld w) { lock (w.Host.Log) return w.Host.Log.Count(l => l.Contains(" threw")); }

    // ---- malformed packets

    static readonly string[] Topics = { Wire.ActReq, Wire.Ready, Wire.DigRes, Wire.DigReq, Wire.Scn, Wire.Chat, Wire.Ping, Wire.Report, Wire.Cursor, Snapdelta.AckTopic, Snapdelta.KeyTopic, "zz", "" };

    static byte[] Garbage(Random r, List<byte[]> valid)
    {
        switch (r.Next(6))
        {
            case 0: { var b = new byte[r.Next(0, 64)]; r.NextBytes(b); return b; }
            case 1: { var b = new byte[r.Next(1, 4096)]; r.NextBytes(b); b[0] = (byte)r.Next(1, 25); return b; }
            case 2: { var v = valid[r.Next(valid.Count)]; return v.Take(r.Next(0, v.Length)).ToArray(); }   // truncated
            case 3: { var v = (byte[])valid[r.Next(valid.Count)].Clone(); for (int i = 0; i < 1 + r.Next(6); i++) if (v.Length > 0) v[r.Next(v.Length)] = (byte)r.Next(256); return v; }   // flipped bytes
            case 4:
            {
                // a well-formed game message with hostile values
                var vals = new Dictionary<string, string>();
                string[] keys = { "rid", "k", "seq", "ld", "x", "y", "z", "t", "r", "hd", "do", "a", "a.id", "a.room", "kind", "n", "blob", "p" };
                string[] nasty = { "", "-1", "99999999999999999999", "NaN", "Infinity", "-Infinity", "1e308", new string('A', 20000), "\0\u0001<b>", "9223372036854775807", "-2147483649", "0x10" };
                for (int i = 0; i < r.Next(1, 8); i++) vals[keys[r.Next(keys.Length)]] = nasty[r.Next(nasty.Length)];
                if (r.Next(2) == 0) vals["kind"] = r.Next(4) == 0 ? r.Next(-5, 500).ToString() : ((ActionKind)r.Next(0, 80)).ToString();
                return Wire.Encode(Topics[r.Next(Topics.Length)], vals);
            }
            default:
            {
                // other message types a client never sends, some with huge sizes
                var t = new[] { MsgType.SaveBegin, MsgType.SaveChunk, MsgType.SaveEnd, MsgType.Snapshot, MsgType.SnapDelta, MsgType.Welcome, MsgType.Reject, MsgType.Digest, MsgType.Flags, MsgType.Lobby, MsgType.Pause, MsgType.Resync, MsgType.Bye }[r.Next(13)];
                try { return Protocol.Encode(new Message { Type = t, Size = r.Next(2) == 0 ? long.MaxValue : r.Next(), Text = "x", Bytes = new byte[r.Next(100)] }); }
                catch (Exception) { return new[] { (byte)t }; }
            }
        }
    }

    /// <summary>A host with one honest player; an attacker connection sends thousands of bad packets (welcomed=true: after a real Hello).</summary>
    static void Fuzz(int seed, bool welcomed)
    {
        string tag = "fuzz " + seed + (welcomed ? " (after a Hello)" : " (before any Hello)");
        var w = new SimWorld("good-wifi", 800 + seed);
        w.Host.Game.Money = 100000;
        var honest = w.AddClient("H", "kH");
        if (!w.RunUntil(() => w.Active(honest), 20)) { Check(false, tag + ": honest player did not join"); return; }
        var r = new Random(seed);
        var valid = new List<byte[]>
        {
            Protocol.Encode(Hello("x", "kx")), Protocol.Encode(new Message { Type = MsgType.Ready }), Protocol.Encode(new Message { Type = MsgType.Resync, Text = "manual" }),
            Wire.Encode(Wire.ActReq, new Dictionary<string, string> { { "rid", "5" }, { "kind", "BuildRoom" }, { "a.kind", "x" } }),
            Wire.Encode(Wire.Cursor, new Dictionary<string, string> { { "x", "1" }, { "y", "2" }, { "z", "3" } }),
            Wire.Encode(Wire.Chat, new Dictionary<string, string> { { "t", "hi" } }),
        };
        var bad = Attach(w);
        w.Run(0.2);
        if (welcomed) { bad.Send(Hello("Mallory", "kM")); w.RunUntil(() => w.Host.Session.ActivePlayers.Count == 2, 20); }
        long mem0 = GC.GetTotalMemory(true);
        int errs0 = HostErrors(w), sent = 0;
        bool threw = false;
        int reconnects = 0;
        for (int round = 0; round < 1000; round++)
        {
            // under the flood limit (100 a second), so the handlers see every one; a closed connection comes back
            for (int i = 0; i < 5; i++) { bad.Send(Garbage(r, valid)); sent++; }
            try { w.Step(); } catch (Exception ex) { threw = true; Check(false, tag + ": the host's Update threw " + ex.GetType().Name + ": " + ex.Message); break; }
            bad.Pump();
            if (bad.Closed || bad.End.ConnectionCount == 0)
            {
                reconnects++;
                bad = Attach(w); w.Step();
                if (welcomed) bad.Send(Hello("Mallory" + reconnects, "kM" + reconnects));
            }
        }
        w.Run(3);
        long grown = (GC.GetTotalMemory(true) - mem0) / (1024 * 1024);
        int errs = HostErrors(w) - errs0;
        Check(!threw, tag + ": " + sent + " bad packets never throw out of the host's frame (" + errs + " handler errors caught and logged, the attacker reconnected " + reconnects + " times)");
        Check(grown < 64, tag + ": the host's memory grew by " + grown + " MB (no allocation from a size on the wire)");
        Check(w.Active(honest) && honest.ClosedWith == null, tag + ": the honest player keeps playing");
        var a = new PlayerAction { Kind = ActionKind.HireStaff }; a.Args["kind"] = "doc"; bool ok = false;
        honest.Session.ActionAccepted += x => { if (x == a) ok = true; };
        honest.Game.Local(a);
        Check(w.RunUntil(() => ok, 5), tag + ": and the host still answers its requests");
        Check(w.Settled() == "", tag + ": copies agree");
    }

    // ---- connections that never say Hello

    static void SilentConnections()
    {
        var w = new SimWorld("none", 820);
        var raws = new List<Raw>();
        for (int i = 0; i < 40; i++) raws.Add(Attach(w));
        w.Run(1);
        foreach (var x in raws) x.Pump();
        int closedEarly = raws.Count(x => x.Closed);
        Check(closedEarly >= 40 - CoopSession.MaxWaitingConnections, "40 connections that never say Hello: at most " + CoopSession.MaxWaitingConnections + " may wait at once (" + (40 - closedEarly) + " waiting)");
        w.Run(CoopSession.HelloSeconds + 2);
        foreach (var x in raws) x.Pump();
        Check(raws.All(x => x.Closed), "and they are closed after " + CoopSession.HelloSeconds + " s without a Hello (" + raws.Count(x => !x.Closed) + " still open)");
        var p = w.AddClient("P", "kP");
        Check(w.RunUntil(() => w.Active(p), 20), "a real player still gets in");
    }

    // ---- a welcomed player flooding requests

    static void RequestFlood()
    {
        var w = new SimWorld("none", 821);
        w.Host.Game.Money = 10000000;
        var honest = w.AddClient("H", "kH");
        var bad = Attach(w);
        w.Step();
        bad.Send(Hello("Flood", "kF"));
        w.RunUntil(() => { bad.Pump(); return bad.Got.Any(m => m.Type == MsgType.SaveEnd); }, 20);
        bad.Send(new Message { Type = MsgType.Game, Text = Wire.Ready, Values = new Dictionary<string, string> { { "ld", "1" } } });
        if (!w.RunUntil(() => w.Active(honest) && w.Host.Session.ActivePlayers.Count == 2, 20)) { Check(false, "flood: players did not join (" + string.Join(",", bad.Got.Select(m => m.Type + ":" + m.Text).ToArray()) + " / " + string.Join(" | ", w.Host.Log.Skip(Math.Max(0, w.Host.Log.Count - 6)).ToArray()) + ")"); return; }
        int rooms0 = w.Host.Game.Rooms.Count;
        for (int s = 0; s < 40 && !bad.Closed; s++)
        {
            for (int i = 0; i < 500; i++) bad.Send(Wire.Encode(Wire.ActReq, new Dictionary<string, string> { { "rid", (s * 1000 + i + 1).ToString() }, { "kind", "BuildRoom" }, { "a.kind", "f" } }));
            w.Step(); bad.Pump();
        }
        w.Run(2); bad.Pump();
        int built = w.Host.Game.Rooms.Count - rooms0;
        Check(bad.Closed && w.Host.Session.ActivePlayers.Count == 1, "a player sending 500 requests a frame is dropped (closed " + bad.Closed + ", active " + string.Join(",", w.Host.Session.ActivePlayers.Select(i => i.ToString()).ToArray()) + ": " + string.Join(" | ", w.Host.Log.Where(l => l.Contains("left")).ToArray()) + ")");
        Check(built <= CoopSession.ActionBurst + 5, "the host applied " + built + " of the flood's requests before dropping it (at most a burst of " + CoopSession.ActionBurst + ")");
        Check(w.Active(honest), "the honest player stays");
    }

    // ---- join spam

    static void JoinSpam()
    {
        var w = new SimWorld("none", 822);
        var honest = w.AddClient("H", "kH");
        w.RunUntil(() => w.Active(honest), 20);
        int saves0 = w.Host.Game.Saves;
        for (int i = 0; i < 60; i++)
        {
            var x = Attach(w);
            x.Send(Hello("spam" + i, "ks" + i));
            w.Run(0.5);
            x.Pump();
            x.End.Disconnect(1);
            w.Run(0.5);
        }
        int saves = w.Host.Game.Saves - saves0;
        Check(saves <= 2 + 60 / CoopSession.JoinsPerMinute * 0 + CoopSession.JoinsPerMinute, "60 join-and-leave attempts in a minute make the host save " + saves + " times (at most " + CoopSession.JoinsPerMinute + " joins a minute)");
        Check(w.Active(honest), "the honest player stays");
        w.Run(61);
        var p = w.AddClient("P", "kP");
        Check(w.RunUntil(() => w.Active(p), 20), "a minute later a real player gets in");
    }

    // ---- fields from the wire

    static void CleanFields()
    {
        var w = new SimWorld("none", 823);
        var bad = Attach(w);
        w.Step();
        bad.Send(Hello(new string('N', 5000) + "\u0001\n<color=red>", new string('K', 5000)));
        w.RunUntil(() => { bad.Pump(); return bad.Got.Any(m => m.Type == MsgType.SaveEnd); }, 20);
        bad.Send(new Message { Type = MsgType.Game, Text = Wire.Ready, Values = new Dictionary<string, string> { { "ld", "1" } } });
        bool joined = w.RunUntil(() => w.Host.Session.ActivePlayers.Count == 1, 20);
        var names = w.Host.Session.Players.Select(p => p.Name).ToList();
        string n = names.FirstOrDefault(x => x.StartsWith("N")) ?? "";
        Check(joined && n.Length <= PlayerNames.MaxLength && n.All(c => c >= ' ' && c != '<' && c != '>'), "a 5000-character name with control characters and tags is cut and cleaned (" + n.Length + " chars)");
        w.Run(1);
        bad.Send(Wire.Encode(Wire.Cursor, new Dictionary<string, string> { { "x", "NaN" }, { "y", "Infinity" }, { "z", "1e39" }, { "r", "-5" } }));
        w.Run(1);
        var info = w.Host.Session.Players.FirstOrDefault(p => p.Name.StartsWith("N"));
        var cp = w.Host.Session.CursorOf(1);
        Check(cp != null && !float.IsNaN(cp[0]) && !float.IsInfinity(cp[0]) && !float.IsInfinity(cp[1]) && !float.IsInfinity(cp[2]), "cursor numbers that are not finite are not passed on to the other players (" + (cp == null ? "none" : string.Join(",", cp.Select(f => f.ToString()).ToArray())) + ")");
    }

    // ---- lobby password

    static void Password()
    {
        Action<SessionOptions> pw = o => o.Password = "hunter2";
        var w = new SimWorld("good-wifi", 824, 0, pw);
        var right = w.AddClient("R", "kR", null, o => o.Password = "hunter2");
        Check(w.RunUntil(() => w.Active(right), 20), "the right password gets in");
        var wrong = w.AddClient("W", "kW", null, o => o.Password = "hunter3");
        w.RunUntil(() => wrong.Session.State == ClientState.Closed, 20);
        Check(wrong.RejectedWith != null && wrong.RejectedWith.ToLowerInvariant().Contains("password"), "a wrong password is refused for good, not retried (" + wrong.RejectedWith + " / " + wrong.ClosedWith + ")");
        var none = w.AddClient("N", "kN", null, o => o.Password = "");
        w.RunUntil(() => none.Session.State == ClientState.Closed, 20);
        Check(none.RejectedWith != null && none.RejectedWith.ToLowerInvariant().Contains("password"), "no password: told the game needs one (" + none.RejectedWith + ")");
        // what the right player's Hello looked like on the wire, replayed on a new connection
        var w2 = new SimWorld("none", 825, 0, pw);
        byte[] captured = null;
        var r2 = w2.AddClient("R", "kR", null, o => o.Password = "hunter2");
        r2.End.Observe = b => { try { var m = Protocol.Decode(b); if (m.Type == MsgType.Hello && (m.JoinFacts ?? "").Contains(SessionAuth.ProofKey + "=")) captured = b; } catch (Exception) { } };
        w2.RunUntil(() => w2.Active(r2), 20);
        r2.Session.Dispose(); w2.Hub.Drop(r2.End); w2.Run(1);
        var replay = Attach(w2);
        w2.Run(0.2);
        if (captured != null) replay.Send(captured);
        w2.Run(3); replay.Pump();
        Check(captured != null && !replay.Got.Any(m => m.Type == MsgType.Welcome), "a Hello captured off the wire and replayed on another connection does not get in");
        Check(captured == null || System.Text.Encoding.UTF8.GetString(captured).IndexOf("hunter2", StringComparison.Ordinal) < 0, "the password itself never goes over the wire");
        // guessing: after a few wrong tries the host stops answering guesses for a while
        int refusedFast = 0;
        for (int i = 0; i < 20; i++)
        {
            var g = w.AddClient("G" + i, "kG" + i, null, o => o.Password = "guess" + i);
            w.RunUntil(() => g.Session.State == ClientState.Closed, 20);
            string why = g.RejectedWith ?? g.ClosedWith;   // refused for now: a friend reconnecting in that minute keeps trying
            if (why != null && why.Contains("too many")) refusedFast++;
        }
        Check(refusedFast >= 10, "after " + SessionAuth.MaxFailures + " wrong passwords further guesses are turned away for a while (" + refusedFast + " of 20)");
        Check(w.Active(right), "the player already in stays");
    }
}
