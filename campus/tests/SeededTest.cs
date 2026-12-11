using System;
using System.Collections.Generic;
using System.IO;
using TpcCoop;

/// <summary>Seeded replay of host-only generation: the host's state and id counter travel with the outcome, the client
/// reproduces it and keeps its own generator and counter.</summary>
static class SeededTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[seeded] " + what); if (!ok) failed++; }

    /// <summary>A 4-int xorshift like UnityEngine.Random's state.</summary>
    sealed class Rng : IRandomState
    {
        public int S0, S1, S2, S3;
        public Rng(int seed) { S0 = seed; S1 = seed * 7 + 1; S2 = seed * 13 + 2; S3 = seed * 31 + 3; }
        public int Next(int max)
        {
            int t = S0 ^ (S0 << 11); S0 = S1; S1 = S2; S2 = S3; S3 = S3 ^ (S3 >> 19) ^ t ^ (t >> 8);
            return (int)((uint)S3 % (uint)max);
        }
        public byte[] Capture()
        {
            var b = new byte[16];
            Buffer.BlockCopy(new[] { S0, S1, S2, S3 }, 0, b, 0, 16);
            return b;
        }
        public void Set(byte[] s) { var v = new int[4]; Buffer.BlockCopy(s, 0, v, 0, 16); S0 = v[0]; S1 = v[1]; S2 = v[2]; S3 = v[3]; }
        public string Key { get { return S0 + "," + S1 + "," + S2 + "," + S3; } }
    }

    sealed class Counter : IIdCounter
    {
        public long N;
        public long Next { get { return N; } set { N = value; } }
        public bool Exists(long id) { return false; }
    }

    /// <summary>One copy: a fake game generator ("a visiting event") with a prefix/finalizer/postfix like a Harmony patch.</summary>
    sealed class Copy
    {
        public readonly FakeCampus Game;
        public readonly Rng Rng;
        public readonly Counter Ids = new Counter { N = 1000 };
        public readonly List<string> Events = new List<string>();
        public bool Throw;
        public int Calls;

        public Copy(string name, int seed)
        {
            Game = new FakeCampus(name, seed);
            Rng = new Rng(seed);
            Game.Bridge.Ids.Counter = Ids;
            Game.Bridge.Seeded.Random = Rng;
            Game.Bridge.Seeded.On("event", (subject, r) => { int b = r.ReadInt32(); Generate(b, r.ReadBoolean()); });
        }

        /// <summary>The game's generator, patched. <paramref name="nested"/> calls itself once (a generator inside a generator).</summary>
        public void Generate(int bonus, bool nested)
        {
            HostOnly.St st;
            if (!Game.Bridge.Seeded.Pre(out st)) return;
            try
            {
                Calls++;
                if (Throw) throw new InvalidOperationException("generator failed");
                int roll = Rng.Next(100) + bonus;
                long id = Ids.N++;
                Events.Add(id + ":" + roll);
                if (nested) Generate(0, false);
            }
            catch (InvalidOperationException) { Game.Bridge.Seeded.End(st); return; }
            Game.Bridge.Seeded.End(st);
            var extra = new byte[5]; Buffer.BlockCopy(BitConverter.GetBytes(bonus), 0, extra, 0, 4); extra[4] = (byte)(nested ? 1 : 0);
            Game.Bridge.Seeded.Post(st, "event", "visit", extra);
        }
    }

    public static int Run()
    {
        try { Flow(); Edges(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "SEEDED PASSED" : "SEEDED: " + failed + " FAILED");
        return failed;
    }

    static void Link(Copy host, Copy client, List<byte[]> sent)
    {
        host.Game.Bridge.Role = CampusRole.Host;
        client.Game.Bridge.Role = CampusRole.Client;
        host.Game.Bridge.DecisionSink = (d, s, o, p) => { sent.Add(p); client.Game.Bridge.ApplyDecision(d, s, o, p); };
    }

    static void Flow()
    {
        var solo = new Copy("solo", 5);
        solo.Generate(3, false);
        Check(solo.Events.Count == 1, "solo: the generator runs and nothing is emitted");

        var host = new Copy("host", 11); var client = new Copy("client", 99); var sent = new List<byte[]>();
        client.Ids.N = CampusIds.ClientLocalBase + 1000;
        Link(host, client, sent);

        client.Generate(0, false);
        Check(client.Events.Count == 0 && client.Calls == 0, "client: its own generation is skipped");

        string clientState = client.Rng.Key; long clientCounter = client.Ids.N;
        host.Generate(10, false);
        Check(sent.Count == 1, "host: one outcome emitted");
        Check(client.Events.Count == 1 && client.Events[0] == host.Events[0], "client replays the same roll and id (" + host.Events[0] + " / " + (client.Events.Count > 0 ? client.Events[0] : "-") + ")");
        Check(client.Rng.Key == clientState, "the client's own random state comes back");
        Check(client.Ids.N == clientCounter, "the client's own id counter comes back");

        host.Generate(0, true);
        Check(sent.Count == 2 && host.Game.Bridge.Seeded.Depth == 0, "a nested generator call emits only the outer call");
        Check(client.Events.Count == host.Events.Count && client.Events[2] == host.Events[2], "the replay of the outer call makes the nested outcome too");

        host.Throw = true;
        host.Generate(0, false);
        host.Throw = false;
        Check(host.Game.Bridge.Seeded.Depth == 0 && sent.Count == 2, "a generator that throws emits nothing and leaves no depth behind");
        host.Generate(1, false);
        Check(sent.Count == 3 && client.Events[client.Events.Count - 1] == host.Events[host.Events.Count - 1], "and later outcomes still replay");
    }

    static void Edges()
    {
        var host = new Copy("host", 3); var client = new Copy("client", 4); var sent = new List<byte[]>();
        host.Game.Bridge.Seeded.Random = null; client.Game.Bridge.Seeded.Random = null;
        host.Game.Bridge.Ids.Counter = null;
        Link(host, client, sent);
        long before = client.Ids.N;
        host.Generate(0, false);
        Check(sent.Count == 1 && sent[0].Length == 4 + 8 + 5 && client.Events.Count == 1, "no generator or counter found: the outcome still replays (unseeded)");
        Check(client.Ids.N == before + 1, "and without a host counter the client is not pinned");

        client.Game.Bridge.ApplyDecision("event", "visit", -1, new byte[] { 255, 255, 255, 127 });
        Check(client.Events.Count == 1, "a damaged record is refused without a crash");

        var idle = new Copy("idle", 6);
        idle.Game.Bridge.Role = CampusRole.Host;   // no session sink: nothing to emit to
        HostOnly.St st;
        Check(idle.Game.Bridge.Seeded.Pre(out st) && !st.Counted, "host without a live session: runs, counts nothing");
    }
}
