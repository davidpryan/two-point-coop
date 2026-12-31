// Sweep 21: robustness against malformed or hostile input from a peer (a buggy or modded player, a truncated packet, another
// mod version). Fixed seeds; on the in-memory SimHub with the simulated clock. SecurityTest covers the host's frame against
// random packets; this suite goes further:
//   - the decoders on their own (Protocol.Decode, the save-chunk view, entity frames and deltas, Wire fields, join facts, the
//     deflated save): every input either decodes or is refused with a data error, never another exception, never a hang,
//     never memory from a size on the wire, and a zip bomb is refused before it is inflated;
//   - a welcomed player sending hostile messages (bad blobs, replays, huge or negative numbers, out-of-order load replies,
//     resync loops, huge texts): the host never logs a handler exception, saves its game only a bounded number of times, and
//     the honest players stay connected, answered and in step;
//   - join churn: players who come and go under new names do not make the host's player list grow without end;
//   - a client fed broken host messages (a buggy or newer host) never throws out of its frame.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

static class WireFuzzTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[wfuzz] " + what); if (!ok) failed++; }

    public static int Run()
    {
        failed = 0;
        try
        {
            var corpus = Corpus();
            Check(corpus.Count > 50, "captured " + corpus.Count + " real messages of both directions as the fuzz corpus");
            int seedBase = 10 * (TestSeeds.From("COOP_WIRE_FROM") - 1);
            Decoders(corpus, 2101 + seedBase);
            WireFields(2102 + seedBase);
            Inflate(2103 + seedBase);
            HostileMember(2104 + seedBase);
            ResyncLoop(2105 + seedBase);
            JoinChurn(2106 + seedBase);
            ClientFuzz(corpus, 2107 + seedBase);
        }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "WFUZZ PASSED" : "WFUZZ: " + failed + " FAILED");
        return failed;
    }

    // ------------------------------------------------------------------ corpus

    /// <summary>Real traffic of a short session (join with save, actions, entity frames and deltas, digests, chat) in both directions.</summary>
    static List<byte[]> Corpus()
    {
        var got = new List<byte[]>();
        var w = new SimWorld("good-wifi", 2100);
        w.Hub.HostEnd.Observe = b => { if (got.Count < 4000 && b.Length < 300000) got.Add((byte[])b.Clone()); };
        var c = w.AddClient("C", "kC");
        c.End.Observe = b => { if (got.Count < 4000) got.Add((byte[])b.Clone()); };
        w.RunUntil(() => w.Active(c), 20);
        for (int i = 0; i < 6; i++)
        {
            var a = new PlayerAction { Kind = i % 2 == 0 ? ActionKind.HireStaff : ActionKind.BuildRoom }; a.Args["kind"] = "doc"; a.Blob = new byte[] { 1, 2, 3 };
            (i % 3 == 0 ? w.Host : c).Game.Local(a);
            w.Run(0.5);
        }
        c.Session.SendChat("hello");
        c.Session.SendPing(1, 2, 3);
        w.Run(5);
        // keep the big save chunks few: they are slow to mutate and say little
        var small = got.Where(b => b.Length < 20000).ToList();
        small.AddRange(got.Where(b => b.Length >= 20000).Take(3));
        return small;
    }

    static byte[] Mutate(Random r, List<byte[]> corpus)
    {
        var v = corpus[r.Next(corpus.Count)];
        switch (r.Next(8))
        {
            case 0: { var b = new byte[r.Next(0, 80)]; r.NextBytes(b); if (b.Length > 0 && r.Next(2) == 0) b[0] = (byte)r.Next(1, 26); return b; }
            case 1: return v.Take(r.Next(0, v.Length + 1)).ToArray();   // truncated
            case 2: { var b = (byte[])v.Clone(); for (int i = 0; i < 1 + r.Next(8); i++) if (b.Length > 0) b[r.Next(b.Length)] = (byte)r.Next(256); return b; }
            case 3:
            {
                // a length or count field (any 4 bytes) set to an edge value
                var b = (byte[])v.Clone();
                if (b.Length >= 5)
                {
                    int at = r.Next(1, b.Length - 3);
                    int[] edge = { -1, int.MaxValue, int.MinValue, 0x7FFFFFF0, 1 << 20, (1 << 20) + 1, 0 };
                    Buffer.BlockCopy(BitConverter.GetBytes(edge[r.Next(edge.Length)]), 0, b, at, 4);
                }
                return b;
            }
            case 4:
            {
                // varint bombs: a run of 0xFF continuation bytes somewhere
                var b = (byte[])v.Clone();
                if (b.Length >= 2) { int at = r.Next(1, b.Length); for (int i = at; i < Math.Min(b.Length, at + 1 + r.Next(10)); i++) b[i] = 0xFF; }
                return b;
            }
            case 5: { var b = (byte[])v.Clone(); if (b.Length > 0) b[0] = (byte)r.Next(256); return b; }   // another message type, same body
            case 6: { var u = corpus[r.Next(corpus.Count)]; return v.Concat(u.Skip(r.Next(u.Length + 1))).ToArray(); }   // trailing junk
            default: { var b = v.ToList(); if (b.Count > 1) { int at = r.Next(1, b.Count); b.RemoveRange(at, Math.Min(b.Count - at, 1 + r.Next(6))); } return b.ToArray(); }   // bytes cut out
        }
    }

    static bool DataError(Exception ex)
    {
        return ex is InvalidDataException || ex is EndOfStreamException || ex is IOException || ex is FormatException || ex is DecoderFallbackException;
    }

    // ------------------------------------------------------------------ decoders on their own

    static void Decoders(List<byte[]> corpus, int seed)
    {
        var r = new Random(seed);
        var bad = new Dictionary<string, string>();
        int ok = 0, refused = 0; double worst = 0;
        long mem0 = GC.GetTotalMemory(true);
        var all = Stopwatch.StartNew();
        for (int i = 0; i < 40000; i++)
        {
            byte[] b = Mutate(r, corpus);
            var one = Stopwatch.StartNew();
            try { Protocol.Decode(b); ok++; }
            catch (Exception ex) { if (DataError(ex)) refused++; else if (!bad.ContainsKey("Decode " + ex.GetType().Name)) bad["Decode " + ex.GetType().Name] = ex.Message + " on " + Hex(b); }
            try { if (b.Length > 0 && b[0] == (byte)MsgType.SaveChunk) Protocol.DecodeSaveChunkView(b); }
            catch (Exception ex) { if (!DataError(ex) && !bad.ContainsKey("ChunkView " + ex.GetType().Name)) bad["ChunkView " + ex.GetType().Name] = ex.Message + " on " + Hex(b); }
            worst = Math.Max(worst, one.Elapsed.TotalMilliseconds);
        }
        long grown = (GC.GetTotalMemory(true) - mem0) / (1024 * 1024);
        Check(bad.Count == 0, "40000 mutated messages: " + ok + " decode, " + refused + " refused with a data error, no other exception"
            + (bad.Count == 0 ? "" : ": " + string.Join(" | ", bad.Select(kv => kv.Key + ": " + kv.Value).ToArray())));
        Check(all.Elapsed.TotalSeconds < 30 && worst < 500, "decoding never hangs (all in " + all.Elapsed.TotalSeconds.ToString("0.0") + " s, slowest " + worst.ToString("0") + " ms)");
        Check(grown < 32, "decoding allocates nothing it keeps (" + grown + " MB)");

        // hand-made edge cases: a 12-byte message claiming 2 GB of text, a varint past 32 bits, deep counts
        var edges = new List<byte[]>
        {
            new byte[] { (byte)MsgType.Game, 0xFF, 0xFF, 0xFF, 0xFF, 0x07, 0, 0, 0, 0, 0, 0 },
            new byte[] { (byte)MsgType.Snapshot, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF },
            new byte[] { (byte)MsgType.SnapDelta, 0 },
            new byte[] { (byte)MsgType.SaveChunk, 0xFF, 0xFF, 0xFF, 0x7F },
            new byte[] { (byte)MsgType.SaveChunk, 0, 0, 0x10, 0 },
            new byte[] { (byte)MsgType.Lobby, 0, 0xFF, 0xFF, 0xFF, 0xFF },
            new byte[] { (byte)MsgType.Hello, 4, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF },
            new byte[] { (byte)MsgType.Digest, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF },
            new byte[0],
        };
        int edgeBad = 0;
        foreach (var e in edges) { try { Protocol.Decode(e); } catch (Exception ex) { if (!DataError(ex)) { edgeBad++; Console.WriteLine("      edge " + Hex(e) + ": " + ex.GetType().Name); } } }
        Check(edgeBad == 0, "hand-made length and count bombs are refused with a data error");
    }

    static string Hex(byte[] b) { return BitConverter.ToString(b.Take(24).ToArray()) + (b.Length > 24 ? "...(" + b.Length + ")" : ""); }

    // ------------------------------------------------------------------ Wire fields

    static readonly string[] Nasty = { "", "-1", "0", "99999999999999999999", "-99999999999999999999", "NaN", "Infinity", "-Infinity", "1e308", "1e-50", "9223372036854775807", "-9223372036854775808",
        "2147483648", "-2147483649", "0x10", " 5 ", "5.5", "\0", "<b>x</b>", "=;=;", "%%%", "AAAA", "AAA", "!!!!", "A===", new string('A', 4096) + "=", "\u202e\ud800" };

    static Dictionary<string, string> RandomFields(Random r)
    {
        string[] keys = { "p", "rid", "kind", "blob", "a.kind", "a.id", "ep", "lv", "bal", "y", "m", "d", "sp", "pa", "rep", "x.cap", "n", "sq", "seq", "ld", "f", "t", "x", "y", "z", "id", "st", "d.k" };
        var v = new Dictionary<string, string>();
        for (int i = 0; i < r.Next(0, 12); i++) v[keys[r.Next(keys.Length)]] = Nasty[r.Next(Nasty.Length)];
        if (r.Next(2) == 0) v["kind"] = r.Next(3) == 0 ? Nasty[r.Next(Nasty.Length)] : ((ActionKind)r.Next(0, 90)).ToString();
        return v;
    }

    static void WireFields(int seed)
    {
        var r = new Random(seed);
        var bad = new Dictionary<string, string>();
        Action<string, Action> run = (what, f) => { try { f(); } catch (Exception ex) { string k = what + " " + ex.GetType().Name; if (!bad.ContainsKey(k)) bad[k] = ex.Message; } };
        for (int i = 0; i < 20000; i++)
        {
            var v = RandomFields(r);
            run("ReadAction", () => Wire.ReadAction(v));
            run("ReadState", () => Wire.ReadState(v));
            run("GetLong", () => { Wire.GetLong(v, "rid"); Wire.GetLong(v, "seq", -1); Wire.GetFloat(v, "x"); });
            run("JoinFacts", () => JoinCheck.Decode(Nasty[r.Next(Nasty.Length)] + ";" + Nasty[r.Next(Nasty.Length)] + "=" + Nasty[r.Next(Nasty.Length)]));
            run("Names", () => { PlayerNames.Clean(Nasty[r.Next(Nasty.Length)]); ChatText.Clean(Nasty[r.Next(Nasty.Length)]); DesyncReport.CleanId(Nasty[r.Next(Nasty.Length)]); });
            run("Answer", () => Hostask.MakeAnswer(v, "x"));
        }
        Check(bad.Count == 0, "20000 field sets with garbage numbers, blobs and kinds: the Wire readers never throw"
            + (bad.Count == 0 ? "" : ": " + string.Join(" | ", bad.Select(kv => kv.Key + ": " + kv.Value).ToArray())));
        var blob = new Dictionary<string, string> { { "kind", "HireStaff" }, { "rid", "1" }, { "blob", "!!not base64!!" } };
        Check(Wire.ReadAction(blob) == null, "an action whose blob is not base64 reads as no action (refused), not as an exception");
        var big = new Dictionary<string, string> { { "y", "99999999999" }, { "m", "-5" }, { "d", "abc" }, { "sp", "2147483648" } };
        var st = Wire.ReadState(big);
        Check(st != null, "a host state with numbers past int reads without throwing (year " + st.Year + ", speed " + st.SpeedIndex + ")");
    }

    // ------------------------------------------------------------------ the deflated save

    static void Inflate(int seed)
    {
        Squeeze.ForceWorks(null);
        if (!Squeeze.Works()) { Check(true, "DeflateStream does not work in this runtime: the inflate checks are skipped"); return; }
        var r = new Random(seed);
        // a zip bomb: 64 MB of zeros packs to about 64 KB
        var bomb = Squeeze.Pack(new byte[64 * 1024 * 1024]);
        long mem0 = GC.GetTotalMemory(true);
        bool refused = false; var sw = Stopwatch.StartNew();
        try { Squeeze.Unpack(bomb, 1000); } catch (InvalidDataException) { refused = true; }
        long grown = (GC.GetTotalMemory(false) - mem0) / (1024 * 1024);
        Check(refused && grown < 16, "a " + bomb.Length / 1024 + " KB zip bomb announced as 1000 bytes is refused after 1000 bytes (" + grown + " MB, " + sw.ElapsedMilliseconds + " ms)");
        foreach (long raw in new[] { -1L, long.MaxValue, Squeeze.MaxRaw + 1 })
        {
            bool no = false; try { Squeeze.Unpack(bomb, raw); } catch (InvalidDataException) { no = true; }
            Check(no, "an unpacked size of " + raw + " is refused before any allocation");
        }
        var bad = new Dictionary<string, string>();
        var good = Squeeze.Pack(Encoding.UTF8.GetBytes(string.Join(",", Enumerable.Range(0, 5000).Select(i => "{\"id\":" + i + "}").ToArray())));
        for (int i = 0; i < 2000; i++)
        {
            byte[] b;
            if (i % 2 == 0) { b = new byte[r.Next(0, 200)]; r.NextBytes(b); }
            else { b = (byte[])good.Clone(); for (int k = 0; k < 1 + r.Next(5); k++) b[r.Next(b.Length)] = (byte)r.Next(256); if (r.Next(3) == 0) b = b.Take(r.Next(b.Length)).ToArray(); }
            try { Squeeze.Unpack(b, r.Next(0, 200000)); }
            catch (Exception ex) { if (!DataError(ex)) { string k = ex.GetType().Name; if (!bad.ContainsKey(k)) bad[k] = ex.Message; } }
        }
        Check(bad.Count == 0, "2000 broken deflated saves are refused with a data error" + (bad.Count == 0 ? "" : ": " + string.Join(" | ", bad.Select(kv => kv.Key + ": " + kv.Value).ToArray())));
    }

    // ------------------------------------------------------------------ a hostile welcomed player

    /// <summary>A raw connection to the host that joins like a client (Hello, takes the save, Ready) and then sends whatever the test says.</summary>
    sealed class Raw
    {
        public SimHub.End End;
        public readonly List<Message> Got = new List<Message>();
        public bool Closed;
        public long LoadNo = -1; public int SaveEnds;
        public void Send(byte[] b) { End.Send(1, b); }
        public void Send(Message m) { Send(Protocol.Encode(m)); }
        public void Game(string topic, Dictionary<string, string> v) { Send(Wire.Encode(topic, v)); }
        public void Pump()
        {
            NetEvent e;
            while (End.TryDequeue(out e))
            {
                if (e.Kind == NetEventKind.Disconnected) Closed = true;
                else if (e.Kind == NetEventKind.Data)
                {
                    Message m;
                    try { m = Protocol.Decode(e.Data); } catch (Exception) { continue; }
                    if (m.Type == MsgType.SaveChunk) continue;   // not kept: the save is large
                    if (m.Type == MsgType.Game && m.Text == Wire.JoinInfo) LoadNo = Wire.GetLong(m.Values, "ld", -1);
                    if (m.Type == MsgType.SaveEnd) SaveEnds++;
                    if (Got.Count < 20000) Got.Add(m);
                }
            }
        }
    }

    static Message Hello(string name, string key)
    {
        return new Message
        {
            Type = MsgType.Hello, ProtocolVersion = Protocol.Version, Text = name, GameVersion = "1.30.0 (Windows 1)", HasFingerprint = true, ModVersion = "0.1.0",
            Dlcs = new List<string> { "base", "pharma" }, PlayerKey = key, JoinFacts = JoinCheck.Encode("windows", "-"), Area = "",
        };
    }

    /// <summary>Steps the world and pumps the raw end until cond, or the time is up.</summary>
    static bool Until(SimWorld w, Raw raw, Func<bool> cond, double seconds)
    {
        double end = w.Hub.Now + seconds;
        while (w.Hub.Now < end) { raw.Pump(); if (cond()) return true; w.Step(); }
        raw.Pump();
        return cond();
    }

    static Raw JoinRaw(SimWorld w, string name, string key)
    {
        var raw = new Raw { End = w.Hub.Connect() };
        w.Step();
        raw.Send(Hello(name, key));
        if (!Until(w, raw, () => raw.SaveEnds > 0, 20)) return raw;
        raw.Game(Wire.Ready, new Dictionary<string, string> { { "ld", Wire.S(raw.LoadNo) } });
        w.Run(0.5); raw.Pump();
        return raw;
    }

    static int HostThrew(SimWorld w) { lock (w.Host.Log) return w.Host.Log.Count(l => l.Contains(" threw")); }
    static string FirstThrow(SimWorld w) { lock (w.Host.Log) { var l = w.Host.Log.FirstOrDefault(x => x.Contains(" threw")); return l == null ? "" : l.Substring(0, Math.Min(300, l.Length)); } }

    static bool HonestAnswered(SimWorld w, SimWorld.Member m)
    {
        var a = new PlayerAction { Kind = ActionKind.HireStaff }; a.Args["kind"] = "doc"; bool ok = false;
        Action<PlayerAction> h = x => { if (x == a) ok = true; };
        m.Session.ActionAccepted += h;
        m.Game.Local(a);
        bool got = w.RunUntil(() => ok, 6);
        m.Session.ActionAccepted -= h;
        return got;
    }

    static void HostileMember(int seed)
    {
        var w = new SimWorld("good-wifi", seed);
        w.Host.Game.Money = 1000000;
        var h1 = w.AddClient("H1", "k1"); var h2 = w.AddClient("H2", "k2");
        if (!w.RunUntil(() => w.Active(h1) && w.Active(h2), 25)) { Check(false, "hostile member: the honest players did not join"); return; }
        var raw = JoinRaw(w, "M\n<color=red>allory</color>" + new string('x', 5000), "kM");
        Check(w.Host.Session.ActivePlayers.Count == 3, "a raw client joins, takes the save and says Ready (" + w.Host.Session.ActivePlayers.Count + " active)");
        string shown = w.Host.Session.NameOfPlayer(3);
        Check(shown.Length <= PlayerNames.MaxLength + 3 && !shown.Contains("\n") && !shown.Contains("<"), "its name is cleaned: '" + shown + "'");
        int errs0 = HostThrew(w);
        long mem0 = GC.GetTotalMemory(true);

        // 1. a request whose blob is not base64: answered as refused, no handler exception
        int answers0 = raw.Got.Count(m => m.Type == MsgType.Game && m.Text == Wire.ActAns);
        raw.Game(Wire.ActReq, new Dictionary<string, string> { { "k", "a900" }, { "rid", "900" }, { "kind", "HireStaff" }, { "a.kind", "doc" }, { "blob", "%%% not base64 %%%" } });
        Until(w, raw, () => raw.Got.Count(m => m.Type == MsgType.Game && m.Text == Wire.ActAns) > answers0, 3);
        var ans = raw.Got.LastOrDefault(m => m.Type == MsgType.Game && m.Text == Wire.ActAns);
        Check(ans != null && Wire.Get(ans.Values, "rid") == "900" && Wire.Get(ans.Values, Hostask.OkField) == "0" && HostThrew(w) == errs0,
            "a request with a broken blob is refused with an answer (" + (ans == null ? "none" : Wire.Get(ans.Values, Hostask.WhyField)) + "), not a handler exception " + FirstThrow(w));

        // 2. the same request replayed 50 times (a duplicate): applied once
        int applied = 0; w.Host.Session.ActionApplied += (p, n, a) => { if (a.RequestId == 901) applied++; };
        for (int i = 0; i < 50; i++) raw.Game(Wire.ActReq, new Dictionary<string, string> { { "k", "a901" }, { "rid", "901" }, { "kind", "HireStaff" }, { "a.kind", "doc" }, { "p", i % 2 == 0 ? "-7" : "0" } });
        w.Run(4); raw.Pump();
        Check(applied == 1, "one request sent 50 times (as player -7 and as the host) is applied once (" + applied + ")");
        var last = w.Host.Session.ActivePlayers;

        // 3. hostile numbers and texts on every topic a client sends
        var r = new Random(seed);
        string[] topics = { Wire.ActReq, Wire.Ready, Wire.DigRes, Wire.DigReq, Wire.Scn, Wire.Chat, Wire.Ping, Wire.Report, Wire.Cursor, Snapdelta.AckTopic, Snapdelta.KeyTopic, Wire.JoinInfo, Wire.ActDone, Wire.HostStateTopic, "zz" };
        int sent = 0;
        for (int round = 0; round < 300 && !raw.Closed; round++)
        {
            for (int i = 0; i < 4; i++)
            {
                var v = RandomFields(r);
                if (r.Next(4) == 0) v["k"] = "a" + r.Next(-3, 2000);
                if (r.Next(5) == 0) v["st"] = r.Next(2) == 0 ? "diff" : "ok";
                if (r.Next(6) == 0) for (int k = 0; k < 200; k++) v["d.key" + k] = new string('z', 50);
                raw.Game(topics[r.Next(topics.Length)], v); sent++;
            }
            if (round % 50 == 0) { raw.Send(new Message { Type = MsgType.Resync, Text = r.Next(2) == 0 ? "manual" : new string('<', 3000) }); sent++; }
            w.Step(); raw.Pump();
        }
        // a huge goodbye text with line breaks and markup
        int threw = HostThrew(w) - errs0;
        Check(threw == 0, sent + " hostile game messages from a welcomed player: no handler exception on the host (" + threw + ") " + FirstThrow(w));
        raw.Send(new Message { Type = MsgType.Bye, Text = "bye\n[host] forged log line\n" + new string('<', 100000) });
        w.Run(1); raw.Pump();
        string leftLine; lock (w.Host.Log) leftLine = w.Host.Log.LastOrDefault(l => l.Contains(" left: ")) ?? "";
        Check(leftLine.Length < 400 && !leftLine.Contains("\n"), "its goodbye reason goes into the host's log cleaned and cut (" + leftLine.Length + " chars)");
        long grown = (GC.GetTotalMemory(true) - mem0) / (1024 * 1024);
        Check(grown < 64, "the host's memory grew by " + grown + " MB");
        Check(w.Active(h1) && w.Active(h2) && h1.ClosedWith == null && h2.ClosedWith == null, "both honest players stay connected and in step");
        Check(HonestAnswered(w, h1) && HonestAnswered(w, h2), "and the host still answers their requests");
        Check(w.Settled() == "", "copies agree: " + w.Differences());
    }

    // ------------------------------------------------------------------ resync loop

    /// <summary>A loading client may say its save was broken (Resync while loading): the host sends it again at once, without the usual
    /// resync limit. A hostile client saying so after every save must not make the host save its game over and over.</summary>
    static void ResyncLoop(int seed)
    {
        var w = new SimWorld("good-wifi", seed);
        var h1 = w.AddClient("H1", "k1");
        if (!w.RunUntil(() => w.Active(h1), 25)) { Check(false, "resync loop: the honest player did not join"); return; }
        var raw = new Raw { End = w.Hub.Connect() };
        w.Step();
        raw.Send(Hello("Loop", "kL"));
        Until(w, raw, () => raw.SaveEnds > 0, 20);
        int saves0 = w.Host.Game.Saves, ends = raw.SaveEnds;
        for (int i = 0; i < 40 && !raw.Closed; i++)
        {
            raw.Send(new Message { Type = MsgType.Resync });
            Until(w, raw, () => raw.SaveEnds > ends || raw.Closed, 3);
            ends = raw.SaveEnds;
        }
        int saves = w.Host.Game.Saves - saves0;
        Check(saves <= 6, "40 'my save was broken' replies make the host save " + saves + " times (bounded), then " + (raw.Closed ? "it is dropped" : "refused"));
        string why; lock (w.Host.Log) why = w.Host.Log.LastOrDefault(l => l.Contains("broken save") || l.Contains("Loop")) ?? "";
        Check(raw.Closed && why.Contains("broken"), "the host closes it with a clear log line: " + why);
        var told = raw.Got.LastOrDefault(m => m.Type == MsgType.Reject);
        Check(told != null && !told.Retry && (told.Text ?? "").Contains("broken"), "and tells it why, as a refusal it won't retry (S27-J4): " + (told == null ? "no Reject" : told.Text + " retry=" + told.Retry));
        Check(w.Active(h1) && h1.ClosedWith == null && HonestAnswered(w, h1), "the honest player keeps playing");
        // an honest client that got one broken save still gets it again at once
        var w2 = new SimWorld("good-wifi", seed + 50);
        var raw2 = new Raw { End = w2.Hub.Connect() };
        w2.Step(); raw2.Send(Hello("Once", "kO"));
        Until(w2, raw2, () => raw2.SaveEnds > 0, 20);
        raw2.Send(new Message { Type = MsgType.Resync });
        Check(Until(w2, raw2, () => raw2.SaveEnds > 1, 3) && !raw2.Closed, "one broken save is still sent again at once");
    }

    // ------------------------------------------------------------------ join churn

    static void JoinChurn(int seed)
    {
        var w = new SimWorld("good-wifi", seed);
        var h1 = w.AddClient("H1", "k1");
        if (!w.RunUntil(() => w.Active(h1), 25)) { Check(false, "join churn: the honest player did not join"); return; }
        var f = typeof(CoopSession).GetField("_peers", BindingFlags.NonPublic | BindingFlags.Instance);
        Func<int> peers = () => ((System.Collections.ICollection)f.GetValue(w.Host.Session)).Count;
        for (int i = 0; i < 60; i++)
        {
            var raw = JoinRaw(w, "Churn" + i, "kc" + i);
            for (int k = 0; k < 30; k++) raw.Game(Wire.ActReq, new Dictionary<string, string> { { "k", "a" + k }, { "rid", Wire.S(k) }, { "kind", "SetSpeed" }, { "a.speed", "1" } });
            w.Run(0.3);
            raw.Send(new Message { Type = MsgType.Bye, Text = "left" });
            w.Run(10.5);   // the join limit: 6 new players a minute
        }
        int n = peers();
        Check(n <= 2 * 4 + 2, "60 players who joined and left under new names leave " + n + " entries in the host's player list (bounded)");
        Check(w.Active(h1) && HonestAnswered(w, h1), "the honest player keeps playing through the churn");
        Check(w.Host.Session.NameOfPlayer(h1.Session.LocalIndex) == "H1", "and its name is still right");
    }

    // ------------------------------------------------------------------ a client fed broken host messages

    static void ClientFuzz(List<byte[]> corpus, int seed)
    {
        var hub = new SimHub();
        var log = new List<string>();
        var host = hub.HostEnd;
        FakeHospital game = null; CoopSession cl = null; int conn = 0, sessions = 0;
        Action connect = () =>
        {
            if (cl != null) cl.Dispose();
            game = new FakeHospital("C", seed + sessions) { InLevelFlag = false };
            cl = new CoopSession(game, hub.Connect(), Role.Client, new SessionOptions { Name = "C", ModVersion = "0.1.0", Os = "windows", Log = s => { lock (log) log.Add(s); } }, () => hub.Now);
            game.Session = cl; conn = host.Links.Keys.Max(); sessions++;
        };
        connect();
        var r = new Random(seed);
        var hostTopics = new[] { Wire.JoinInfo, Wire.ActAns, Wire.ActDone, Wire.Decision, Wire.Life, Wire.Meta, Wire.HostStateTopic, Wire.Dig, Wire.Scn, Wire.Players, Wire.Chat, Wire.Ping, Wire.Report };
        bool threw = false; long mem0 = GC.GetTotalMemory(true);
        for (int i = 0; i < 6000 && !threw; i++)
        {
            byte[] b;
            switch (r.Next(4))
            {
                case 0: b = Mutate(r, corpus); break;
                case 1: b = Wire.Encode(hostTopics[r.Next(hostTopics.Length)], RandomFields(r)); break;
                case 2:
                {
                    var t = new[] { MsgType.SaveBegin, MsgType.SaveChunk, MsgType.SaveEnd, MsgType.Welcome, MsgType.Lobby, MsgType.Pause, MsgType.Challenge, MsgType.Resync }[r.Next(8)];
                    long[] sizes = { -1, 0, 10, long.MaxValue, Protocol.MaxSaveBytes + 1, 1000 };
                    try { b = Protocol.Encode(new Message { Type = t, Size = sizes[r.Next(sizes.Length)], Text = "x", Bytes = new byte[r.Next(2000)], PlayerId = r.Next(-3, 1 << 30) }); }
                    catch (Exception) { b = new[] { (byte)t }; }
                    break;
                }
                default: b = corpus[r.Next(corpus.Count)]; break;
            }
            host.Send(conn, b);
            hub.Now += 0.02;
            try { game.Tick(0.02); cl.Update(); }
            catch (Exception ex) { threw = true; Check(false, "the client's Update threw " + ex.GetType().Name + ": " + ex.Message); }
            if (cl.State == ClientState.Closed) connect();   // a broken save closed it (as a failed load): a new one goes on
        }
        long grown = (GC.GetTotalMemory(true) - mem0) / (1024 * 1024);
        int errs; string first; lock (log) { Func<string, bool> handler = l => l.Contains(" threw") && !l.Contains("loading the host's save threw"); errs = log.Count(handler); first = log.FirstOrDefault(handler) ?? ""; }
        Check(!threw && errs == 0, "6000 broken host messages never throw out of the client's frame (" + sessions + " sessions, " + errs + " handler errors caught and logged" + (errs > 0 ? ", first: " + first.Substring(0, Math.Min(300, first.Length)) : "") + ")");
        Check(grown < 64, "the client's memory grew by " + grown + " MB");
        cl.Dispose();
    }
}
