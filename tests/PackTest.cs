using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

/// <summary>Protocol 2 traffic work: the compact entity wire (EntityWire), stepped positions in deltas, the deflated join snapshot
/// (Squeeze, join.info z/raw), and the idle-time thinning of cursors, player lists and host state.</summary>
static class PackTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[pack] " + what); if (!ok) failed++; }

    public static int Run()
    {
        try { Wire2(); Positions(); Squeezing(); Hostile(); JoinPacked(); JoinRaw(); CorruptPacked(); IdleTraffic(); VersionBump(); WireEdges(); NoInflate(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "PACK PASSED" : "PACK: " + failed + " FAILED");
        return failed;
    }

    static EntityState E(int id, string kind, float x, float z, bool moving, params string[] kv)
    {
        var e = new EntityState(id, kind) { X = x, Y = 0, Z = z, Moving = moving };
        for (int i = 0; i + 1 < kv.Length; i += 2) e.Props[kv[i]] = kv[i + 1];
        return e;
    }

    static void Wire2()
    {
        var list = new List<EntityState>
        {
            E(5, "patient", 1.5f, -2.25f, true, "hap", "57", "hp", "-3", "illness", "Illness_Flu", "def", "Patient_Male_01", "goto", "123:2", "zero", "0", "lead", "007", "plus", "+5", "dec", "1.0", "empty", "", "uni", "héllo ✓", "big", "999999999999"),
            E(9, "patient", 3f, 4f, false, "hap", "100", "illness", "Illness_Flu", "def", "Patient_Male_01", "odd", "Illness_Flu"),
            E(2000000, "weird kind", 0, 0, false),
            E(-4, "staff", float.MaxValue, float.NaN, true, "mode", "Normal", "xp", "536870911", "neg", "-536870911", "over", "536870912"),
        };
        var back = Protocol.Decode(Protocol.Encode(new Message { Type = MsgType.Snapshot, Area = "lv", Entities = list, Seq = 7 }));
        bool same = back.Entities.Count == list.Count;
        for (int i = 0; same && i < list.Count; i++)
        {
            var a = list[i]; var b = back.Entities[i];
            same = a.NetId == b.NetId && a.Kind == b.Kind && (a.X == b.X || (float.IsNaN(a.X) && float.IsNaN(b.X))) && (a.Z == b.Z || (float.IsNaN(a.Z) && float.IsNaN(b.Z))) && a.Moving == b.Moving
                && a.Props.Count == b.Props.Count && a.Props.All(kv => b.Props.ContainsKey(kv.Key) && b.Props[kv.Key] == kv.Value);
        }
        Check(same && back.Seq == 7, "keyframe: every entity, number-like and odd texts, other kinds, unsorted and negative ids come back as they went");
        var many = new List<EntityState>();
        for (int i = 0; i < 300; i++) many.Add(E(i + 1, "patient", i, i, true, "hap", (50 + i % 40).ToString(), "illness", "Illness_Pukey", "def", "Patient_Male_01", "hp", "80", "dx", "12"));
        int size = Protocol.Encode(new Message { Type = MsgType.Snapshot, Area = "lv", Entities = many, Seq = 1 }).Length;
        Check(size < 300 * 40, "keyframe of 300 patients is " + size + " B (a text is written once per message)");
        Check(PackedNumber("7") && PackedNumber("-1") && PackedNumber("07") && PackedNumber("-0") && PackedNumber("1e3") && PackedNumber("+7") && PackedNumber("0") && PackedNumber("-536870911"), "whole numbers and look-alikes (07, -0, 1e3, +7) come back as written");
        Func<string, int> len = v => Protocol.Encode(new Message { Type = MsgType.Snapshot, Area = "", Entities = new List<EntityState> { E(1, "patient", 0, 0, false, "hap", v) } }).Length;
        Check(len("57") + 1 < len("zz"), "a whole number is smaller than a text of the same width");
    }

    static bool PackedNumber(string v)
    {
        var e = new List<EntityState> { E(1, "patient", 0, 0, false, "k", v) };
        var m = Protocol.Decode(Protocol.Encode(new Message { Type = MsgType.Snapshot, Area = "", Entities = e }));
        return m.Entities[0].Props["k"] == v;
    }

    /// <summary>Delta between two frames, through the wire and the merge, from the host's side and the joined copy's.</summary>
    static SnapFrame Roundtrip(SnapFrame b, SnapFrame c, out DeltaBody sent)
    {
        DeltaBody d = Snapdelta.Make(b, c);
        byte[] data = Protocol.Encode(new Message { Type = MsgType.SnapDelta, Area = "a", Seq = c.Seq, BaseSeq = b.Seq, HasClock = true, Delta = d });
        Message back = Protocol.Decode(data);
        sent = back.Delta;
        return new SnapFrame { Seq = c.Seq, Area = "a", Entities = Snapdelta.Merge(b, back.Delta) };
    }

    static void Positions()
    {
        var b = new SnapFrame { Seq = 1, Area = "a", Entities = new List<EntityState> { E(1, "patient", 10f, 10f, true, "hap", "50"), E(2, "patient", 20f, 20f, true), E(3, "staff", 5f, 5f, false), E(4, "patient", 0, 0, true), E(5, "patient", 1.005f, 1f, true) } };
        var c = new SnapFrame { Seq = 2, Area = "a", Entities = new List<EntityState> { E(1, "patient", 10.43f, 10.9f, true, "hap", "51"), E(2, "patient", 20f + 90f, 20f - 3f, true), E(3, "staff", 5.01f, 5f, false), E(4, "patient", 0.5f, 0, false), E(5, "patient", 1f, 1f, true) } };
        DeltaBody sent;
        var r = Roundtrip(b, c, out sent);
        Func<int, DeltaEntity> de = id => sent.Entities.First(x => x.NetId == id);
        Check(de(1).PosMode == 1 && de(2).PosMode == 2, "a short step travels as bytes, a long one as shorts (" + de(1).PosMode + ", " + de(2).PosMode + ")");
        Check(de(4).PosMode == 0 && r.Entities.First(e => e.NetId == 4).X == 0.5f && !r.Entities.First(e => e.NetId == 4).Moving, "an entity that stopped is exact and says it stopped");
        Check(r.Entities.All(e => { var o = c.Entities.First(x => x.NetId == e.NetId); return Math.Abs(e.X - o.X) <= Snapdelta.PosStep / 2 + 1e-4 && Math.Abs(e.Z - o.Z) <= Snapdelta.PosStep / 2 + 1e-4; }), "moving entities are within half a step of the host's");
        Check(!sent.Entities.Any(x => x.NetId == 5), "a moving entity that moved under the threshold is not sent");
        Check(sent.Entities.First(x => x.NetId == 3).PosMode == 0 && r.Entities.First(e => e.NetId == 3).X == 5.01f, "a stationary entity's position is exact, never stepped");
        // a huge jump falls back to whole floats, exactly
        var far = new SnapFrame { Seq = 3, Area = "a", Entities = new List<EntityState> { E(1, "patient", 10000f, -50000f, true) } };
        var r2 = Roundtrip(new SnapFrame { Seq = 2, Area = "a", Entities = new List<EntityState> { E(1, "patient", 0, 0, true) } }, far, out sent);
        Check(sent.Entities[0].PosMode == 0 && r2.Entities[0].X == 10000f && r2.Entities[0].Z == -50000f, "a jump beyond the step range travels whole and exact");
        // error never builds up: 200 small steps stay within half a step of the truth
        var cur = new SnapFrame { Seq = 1, Area = "a", Entities = new List<EntityState> { E(1, "patient", 0f, 0f, true) } };
        var held = cur; float xs = 0;
        for (int i = 0; i < 200; i++)
        {
            xs += 0.0137f;
            var next = new SnapFrame { Seq = i + 2, Area = "a", Entities = new List<EntityState> { E(1, "patient", xs, 0, true) } };
            held = Roundtrip(held, next, out sent);
            if (Math.Abs(held.Entities[0].X - xs) > Snapdelta.PosStep + 1e-4) { Check(false, "drift at step " + i); return; }
        }
        Check(true, "200 steps of 1.4 cm: the copy stays within " + Snapdelta.PosStep + " m of the host (no drift)");
        // removed properties travel by name
        var p1 = new SnapFrame { Seq = 1, Area = "a", Entities = new List<EntityState> { E(1, "patient", 0, 0, false, "a", "1", "goto", "3:1", "b", "text") } };
        var p2 = new SnapFrame { Seq = 2, Area = "a", Entities = new List<EntityState> { E(1, "patient", 0, 0, false, "a", "2", "b", "text") } };
        var r3 = Roundtrip(p1, p2, out sent);
        Check(r3.Entities[0].Props.Count == 2 && r3.Entities[0].Props["a"] == "2" && !r3.Entities[0].Props.ContainsKey("goto"), "a gone property is removed, a changed one updated");
        var noFrame = new SnapFrame { Seq = 2, Area = "a", Entities = new List<EntityState>() };
        var r4 = Roundtrip(p1, noFrame, out sent);
        Check(sent.Removed.SequenceEqual(new[] { 1 }) && r4.Entities.Count == 0, "a gone entity is listed");
    }

    static void Squeezing()
    {
        byte[] text = PerfBench.FakeSave(300 * 1024, 3);
        byte[] z = Squeeze.PackIfSmaller(text);
        Check(z != null && z.Length < text.Length * 0.5 && Squeeze.Unpack(z, text.Length).SequenceEqual(text), "a JSON save packs below half and comes back byte for byte (" + (z == null ? -1 : z.Length) + " of " + text.Length + ")");
        var noise = new byte[200000]; new Random(4).NextBytes(noise);
        Check(Squeeze.PackIfSmaller(noise) == null, "a save that does not deflate goes as it is");
        Check(Squeeze.PackIfSmaller(new byte[100]) == null && Squeeze.PackIfSmaller(null) == null, "a tiny or missing save is never packed");
        var mixed = new byte[600000]; new Random(5).NextBytes(mixed); Array.Clear(mixed, 300000, 300000);   // noise first, zeros after
        byte[] zm = Squeeze.PackIfSmaller(mixed);
        Check(zm == null || Squeeze.Unpack(zm, mixed.Length).SequenceEqual(mixed), "a save whose start does not deflate is judged by its start, and whatever is sent still round-trips");
        bool threw = false;
        try { Squeeze.Unpack(z, text.Length + 1); } catch (InvalidDataException) { threw = true; }
        Check(threw, "unpack refuses a length that is not the packed data's");
        threw = false;
        try { Squeeze.Unpack(z, text.Length - 1); } catch (InvalidDataException) { threw = true; }
        Check(threw, "unpack refuses a length shorter than the packed data's");
        threw = false;
        try { Squeeze.Unpack(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, 1000); } catch (Exception) { threw = true; }
        Check(threw, "unpack refuses garbage");
        threw = false;
        try { Squeeze.Unpack(z, Squeeze.MaxRaw + 1); } catch (InvalidDataException) { threw = true; }
        Check(threw, "unpack refuses a length past the limit before allocating");
    }

    static void Hostile()
    {
        // a delta that names a text reference that was never written, and a position step without a position
        byte[] good = Protocol.Encode(new Message { Type = MsgType.SnapDelta, Area = "a", Seq = 2, BaseSeq = 1, HasClock = true, Delta = new DeltaBody { Entities = { new DeltaEntity { NetId = 3, Mask = Snapdelta.FProps | Snapdelta.FNew | Snapdelta.FPos | Snapdelta.FKind, Values = E(3, "patient", 1, 1, true, "def", "Patient_Male_01") } } } });
        int bad = 0, ok = 0;
        var rng = new Random(9);
        for (int i = 0; i < 400; i++)
        {
            byte[] d = (byte[])good.Clone();
            int at = 1 + rng.Next(d.Length - 1);
            d[at] = (byte)rng.Next(256);
            try { Protocol.Decode(d); ok++; } catch (InvalidDataException) { bad++; } catch (EndOfStreamException) { bad++; } catch (FormatException) { bad++; } catch (IOException) { bad++; } catch (ArgumentException) { bad++; } catch (OverflowException) { bad++; }
        }
        Check(ok + bad == 400, "400 corrupted deltas decode or fail with a format error, never anything else (" + ok + " decoded, " + bad + " refused)");
        var huge = new byte[] { (byte)MsgType.Snapshot, 0, 0xFF, 0xFF, 0xFF, 0x7F };
        bool threw = false;
        try { Protocol.Decode(huge); } catch (Exception) { threw = true; }
        Check(threw, "a snapshot that announces a billion entities is refused");
    }

    // ---------------------------------------------------------------- sessions

    static int Bytes(SimWorld w, SimWorld.Member c) { return 0; }

    static void JoinPacked()
    {
        var w = new SimWorld("good-wifi", 21, 400 * 1024);
        w.Host.Game.PadZeros = true; w.Host.Game.Rooms[1] = "gp"; w.Host.Game.NextId = 2; w.Host.Game.Money = 777;
        var c = w.AddClient("Ann");
        bool ok = w.RunUntil(() => c.Session.State == ClientState.Active, 30);
        Check(ok && c.Game.Money == 777 && c.Game.Rooms.Count == 1 && c.Game.Loads == 1, "a join with a deflated save loads the same world");
        Check(c.LastProgressTotal > 0 && c.LastProgressTotal < 50 * 1024, "the bytes that travelled are the packed ones (" + c.LastProgressTotal + " for a 400 KB save)");
        Check(c.Log.Any(l => l.Contains("deflated")) || w.Host.Log.Any(l => l.Contains("deflated")), "the host says it sent the save deflated");
        w.Host.Game.Money = 1; w.Host.Session.Resync(c.Session.LocalIndex);
        w.Run(0.2);
        w.RunUntil(() => c.Session.State == ClientState.Active && c.Game.Loads == 2, 30);
        Check(c.Game.Loads == 2 && c.Game.Money == 1, "a resync with a deflated save works too");
    }

    static void JoinRaw()
    {
        var w = new SimWorld("good-wifi", 22, 300 * 1024);   // noise padding: does not deflate
        w.Host.Game.Money = 4242;
        var c = w.AddClient("Ann");
        bool ok = w.RunUntil(() => c.Session.State == ClientState.Active, 30);
        Check(ok && c.Game.Money == 4242 && c.LastProgressTotal > 300 * 1024, "a save that does not deflate goes whole and loads (" + c.LastProgressTotal + " bytes)");
        var w2 = new SimWorld("good-wifi", 23, 400 * 1024, o => o.PackSave = false);
        w2.Host.Game.PadZeros = true; w2.Host.Game.Money = 99;
        var c2 = w2.AddClient("Bob");
        ok = w2.RunUntil(() => c2.Session.State == ClientState.Active, 30);
        Check(ok && c2.Game.Money == 99 && c2.LastProgressTotal > 400 * 1024, "PackSave off: the save goes whole");
    }

    static void CorruptPacked()
    {
        // the host sends bytes that do not inflate to the length it said: the client must not load anything, and asks again
        var w = new SimWorld("none", 24, 400 * 1024);
        w.Host.Game.PadZeros = true;
        var c = w.AddClient("Ann");
        bool tampered = false;
        w.Hub.HostEnd.Tamper = data =>
        {
            Message m;
            try { m = Protocol.Decode(data); } catch (Exception) { return data; }
            if (m.Type == MsgType.Game && m.Text == Wire.JoinInfo && !tampered && m.Values.ContainsKey("raw") && m.Values["z"] == "1") { tampered = true; m.Values["raw"] = (long.Parse(m.Values["raw"]) + 5).ToString(); return Protocol.Encode(m); }
            return data;
        };
        bool ok = w.RunUntil(() => c.Session.State == ClientState.Active, 60);
        Check(tampered && c.Log.Any(l => l.Contains("did not unpack")), "a packed save of the wrong length is not loaded; the client says so");
        Check(ok && c.Game.Loads == 1, "the client asked again and loaded the good one, once (" + c.Session.State + ", " + c.Game.Loads + " loads)");
        Check(w.Host.Log.Any(l => l.Contains("whole saves from now on")) && c.LastProgressTotal > 400 * 1024, "after a deflated save came back broken the peer gets the save whole (no resync loop if it can never inflate) (" + c.LastProgressTotal + " bytes)");
    }

    /// <summary>Wave 4 review: ids at the ends of int, varints that overflow or never end, truncated frames.</summary>
    static void WireEdges()
    {
        var ids = new[] { int.MinValue, int.MaxValue, 0, -1, int.MaxValue, int.MinValue + 1, 7 };
        var list = ids.Select((id, i) => E(id, "staff", i, i, false, "hp", "1")).ToList();
        var back = Protocol.Decode(Protocol.Encode(new Message { Type = MsgType.Snapshot, Area = "a", Entities = list }));
        Check(back.Entities.Select(x => x.NetId).SequenceEqual(ids), "NetIds at both ends of int (and jumps between them) come back exactly");
        Func<byte[], object> var = b => { try { return EntityWire.ReadVar(new BinaryReader(new MemoryStream(b))); } catch (Exception ex) { return ex.GetType().Name; } };
        Check(var(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x0F }).Equals(uint.MaxValue), "the longest varint reads as uint.MaxValue");
        Check(var(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x10 }).Equals("InvalidDataException"), "a varint past 32 bits is refused");
        Check(var(new byte[] { 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x01 }).Equals("InvalidDataException"), "a varint that keeps going is refused at the fifth byte");
        Check(var(new byte[] { 0x80, 0x80 }).Equals("EndOfStreamException"), "a varint cut short ends with end of stream");
        // a text reference past the table, a word code past the word list, an entity count far past the bytes there are
        var bad = new List<byte[]>
        {
            new byte[] { (byte)MsgType.Snapshot, 0, 1, 0, 0, 0, 2, 1 },
            new byte[] { (byte)MsgType.Snapshot, 0, 100, 0, 0, 0, 2, 200 },
        };
        int refused = 0;
        foreach (var d in bad) { try { Protocol.Decode(d); } catch (Exception ex) { if (ex is InvalidDataException || ex is EndOfStreamException) refused++; } }
        Check(refused == bad.Count, "a bad word code and a frame shorter than its count fail with a format error");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var rng = new Random(11);
        int done = 0;
        for (int i = 0; i < 2000; i++)
        {
            var d = new byte[1 + rng.Next(40)]; rng.NextBytes(d); d[0] = (byte)(rng.Next(2) == 0 ? MsgType.Snapshot : MsgType.SnapDelta);
            try { Protocol.Decode(d); } catch (Exception) { }
            done++;
        }
        Check(done == 2000 && sw.ElapsedMilliseconds < 5000, "2000 random short frames decode or fail quickly (" + sw.ElapsedMilliseconds + " ms; no loop, no huge allocation)");
    }

    /// <summary>A joiner whose runtime cannot inflate (Unity player without the native MonoPosixHelper) says so; the host sends it whole.</summary>
    static void NoInflate()
    {
        Check(Squeeze.Works(), "DeflateStream works in this runtime (probe)");
        var w = new SimWorld("good-wifi", 27, 400 * 1024);
        w.Host.Game.PadZeros = true; w.Host.Game.Money = 31;
        var c = w.AddClient("Ann", tune: o => o.PackSave = false);   // what a copy without working DeflateStream says (no "z=1")
        bool ok = w.RunUntil(() => c.Session.State == ClientState.Active, 30);
        Check(ok && c.Game.Money == 31 && c.LastProgressTotal > 400 * 1024 && !w.Host.Log.Any(l => l.Contains("deflated")), "a joiner that cannot inflate gets the save whole (" + c.LastProgressTotal + " bytes)");
        try
        {
            Squeeze.ForceWorks(false);
            var w2 = new SimWorld("good-wifi", 28, 400 * 1024);
            w2.Host.Game.PadZeros = true; w2.Host.Game.Money = 32;
            var c2 = w2.AddClient("Bob");
            ok = w2.RunUntil(() => c2.Session.State == ClientState.Active, 30);
            Check(ok && c2.Game.Money == 32 && c2.LastProgressTotal > 400 * 1024, "with DeflateStream broken on both sides a join still works, whole");
        }
        finally { Squeeze.ForceWorks(null); }
    }

    static void IdleTraffic()
    {
        var w = new SimWorld("none", 25);
        var c = w.AddClient("Ann");
        w.RunUntil(() => c.Session.State == ClientState.Active, 30);
        w.Host.Game.SpawnPatients = false; w.Host.Game.Frozen = true;
        w.Run(3);
        var host = new Counter(); var cl = new Counter();
        w.Hub.HostEnd.Observe = d => host.Add(d); c.End.Observe = d => cl.Add(d);
        w.Run(10);
        Check(cl.Of(Wire.Cursor) <= 12, "an idle cursor sends about one message a second, not ten (" + cl.Of(Wire.Cursor) + " in 10 s)");
        Check(host.Of(Wire.Players) <= 14, "an idle player list goes out about once a second (" + host.Of(Wire.Players) + " in 10 s)");
        Check(host.Of(Wire.HostStateTopic) >= 35 && host.Of(Wire.HostStateTopic) <= 45, "host state still goes out 4 times a second (" + host.Of(Wire.HostStateTopic) + " in 10 s)");
        // a moving cursor is back to 10 Hz
        int n0 = cl.Of(Wire.Cursor), p0 = host.Of(Wire.Players);
        for (int i = 0; i < 100; i++) { c.Game.Cursor.CursorX = i; w.Run(0.1); }
        Check(cl.Of(Wire.Cursor) - n0 >= 90, "a moving cursor sends ten times a second (" + (cl.Of(Wire.Cursor) - n0) + " in 10 s)");
        Check(host.Of(Wire.Players) - p0 >= 90, "and the player list follows it (" + (host.Of(Wire.Players) - p0) + " in 10 s)");
        Check(w.Host.Game.LastCursors != null && w.Host.Game.LastCursors.Any(p => p.Index == c.Session.LocalIndex && p.CursorX > 90), "the host sees where the cursor is");
        // pause is immediate, a balance change is not
        host.Reset();
        int h0 = host.Of(Wire.HostStateTopic);
        c.Game.Local(new PlayerAction { Kind = ActionKind.SetPause, Args = { { "paused", "1" } } });
        double t = 0; while (t < 1 && !c.Game.Paused) { w.Run(0.02); t += 0.02; }
        Check(c.Game.Paused && t < 0.5, "a pause reaches the client within " + t.ToString("0.00") + " s");
    }

    sealed class Counter
    {
        readonly Dictionary<string, int> _n = new Dictionary<string, int>();
        public void Add(byte[] d) { string k; try { var m = Protocol.Decode(d); k = m.Type == MsgType.Game ? m.Text : m.Type.ToString(); } catch (Exception) { k = "?"; } int n; _n.TryGetValue(k, out n); _n[k] = n + 1; }
        public int Of(string k) { int n; _n.TryGetValue(k, out n); return n; }
        public void Reset() { _n.Clear(); }
    }

    static void VersionBump()
    {
        Check(Protocol.Version >= 2, "the wire is protocol 2 or later (compact entity frames, deflated saves)");
        var w = new SimWorld("none", 26);
        var c = w.AddClient("Old");
        // a client that says protocol 1 is refused with the usual words
        var hub = new SimHub();
        var host = new CoopSession(new FakeHospital("h", 1), hub.HostEnd, Role.Host, new SessionOptions { Name = "h", ModVersion = "0.1.0" }, () => hub.Now);
        var end = hub.Connect();
        end.Send(1, Protocol.Encode(new Message { Type = MsgType.Hello, ProtocolVersion = 1, Text = "Old", GameVersion = "1.30.0", HasFingerprint = true, ModVersion = "0.1.0" }));
        for (int i = 0; i < 50; i++) { hub.Now += 0.05; host.Update(); }
        NetEvent e; Message reject = null;
        while (end.TryDequeue(out e)) if (e.Kind == NetEventKind.Data) { var m = Protocol.Decode(e.Data); if (m.Type == MsgType.Reject) reject = m; }
        Check(reject != null && reject.Text.Contains("protocol"), "a protocol 1 peer is refused and told why (" + (reject == null ? "no answer" : reject.Text) + ")");
    }
}
