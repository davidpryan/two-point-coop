using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using TwoPointCoop.Core.Net;

/// <summary>Transport.Pack (the send thread packs length words and messages into fewer socket writes): the bytes on the
/// wire are exactly the old word-then-message writes, and a burst over a real socket arrives whole and in order.</summary>
static class WirePackTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[wirepack] " + what); if (!ok) failed++; }

    class CountingStream : MemoryStream { public int Writes; public override void Write(byte[] b, int o, int n) { Writes++; base.Write(b, o, n); } }

    public static int Run()
    {
        var rnd = new Random(7);
        foreach (int bufSize in new[] { 64, 1024, 64 * 1024 })
        {
            var oldWire = new MemoryStream();
            var packed = new CountingStream();
            var buf = new byte[bufSize]; int used = 0; int messages = 0;
            for (int i = 0; i < 400; i++)
            {
                int n = rnd.Next(4) == 0 ? rnd.Next(1, bufSize * 3) : rnd.Next(1, 200);
                if (i % 50 == 0) n = bufSize - 4;   // exactly one buffer
                var data = new byte[n + 10]; rnd.NextBytes(data);
                int off = rnd.Next(0, 10);
                int word = (i % 3 == 0) ? unchecked((int)0x80000000) | n : n;
                oldWire.Write(BitConverter.GetBytes(word), 0, 4); oldWire.Write(data, off, n);
                Transport.Pack(packed, buf, ref used, word, data, off, n);
                messages++;
                if (rnd.Next(5) == 0 && used > 0) { packed.Write(buf, 0, used); used = 0; }
            }
            if (used > 0) { packed.Write(buf, 0, used); used = 0; }
            Check(oldWire.ToArray().SequenceEqual(packed.ToArray()), "buffer " + bufSize + ": same bytes as a length word then the message");
            Check(packed.Writes < 2 * messages, "buffer " + bufSize + ": fewer writes (" + packed.Writes + ") than the old two per message (" + 2 * messages + ")");
        }

        // A burst over loopback: small priority messages with large ones and a bulk message in between, all in order.
        var host = new Transport(); var client = new Transport();
        try
        {
            host.Listen(12971);
            client.Connect("127.0.0.1", 12971);
            int conn = -1; var until = DateTime.UtcNow.AddSeconds(10);
            NetEvent e;
            while (conn < 0 && DateTime.UtcNow < until) { while (host.TryDequeue(out e)) if (e.Kind == NetEventKind.Connected) conn = e.ConnId; Thread.Sleep(5); }
            Check(conn >= 0, "loopback connects");
            var sent = new List<byte[]>();
            var bulk = new byte[300 * 1024]; rnd.NextBytes(bulk);
            for (int i = 0; i < 2000; i++)
            {
                int n = i % 97 == 0 ? 90 * 1024 : 1 + (i % 300);
                var m = new byte[n]; rnd.NextBytes(m); m[0] = (byte)i;
                sent.Add(m); host.Send(conn, m);
                if (i == 500) host.SendBulk(conn, bulk);
            }
            var got = new List<byte[]>(); byte[] gotBulk = null;
            until = DateTime.UtcNow.AddSeconds(20);
            while ((got.Count < sent.Count || gotBulk == null) && DateTime.UtcNow < until)
            {
                while (client.TryDequeue(out e))
                    if (e.Kind == NetEventKind.Data) { if (e.Data.Length == bulk.Length) gotBulk = e.Data; else got.Add(e.Data); }
                Thread.Sleep(2);
            }
            Check(got.Count == sent.Count && got.Zip(sent, (a, b) => a.SequenceEqual(b)).All(x => x), "2000 priority messages arrive whole and in order (" + got.Count + ")");
            Check(gotBulk != null && gotBulk.SequenceEqual(bulk), "the bulk message between them arrives whole");
            Check(host.PriorityBytesWaiting(conn) == 0, "nothing counted as waiting after the burst");
        }
        finally { client.Dispose(); host.Dispose(); }
        return failed;
    }
}
