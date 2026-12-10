// Snapshots as a baseline plus changes (src/Core/Snapdelta.cs). The codec, the host's keyframe rules, the joined copy's
// rules, and a fuzz that sends a changing fake world over a link with loss, reordering and delay in both directions and
// holds every rebuilt frame to the host's whole snapshot of the same number.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Net;

static class SnapdeltaTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[snapdelta] " + what); if (!ok) failed++; }

    // ---------------------------------------------------------------- a changing world (patients, staff, rooms)

    sealed class Thing
    {
        public int Id; public string Kind;
        public float X, Y, Z, VX, VZ;
        public bool Moving;
        public Dictionary<string, string> Props = new Dictionary<string, string>();
    }

    sealed class World
    {
        public readonly Random R;
        public readonly List<Thing> Things = new List<Thing>();
        public double GameSeconds = 3600 * 100;
        public string Area = "level-1";
        public bool Quiet, Reorder = true;
        int _made;
        public World(int seed, int n) { R = new Random(seed); for (int i = 0; i < n; i++) Things.Add(NewThing()); }
        Thing NewThing()
        {
            var t = new Thing { Id = 1000 + _made++, Kind = R.Next(3) == 0 ? "staff" : "patient", X = R.Next(100), Y = 0, Z = R.Next(100) };
            t.Props["illness"] = "ill" + R.Next(30);
            t.Props["health"] = R.Next(100).ToString();
            if (R.NextDouble() < 0.5) t.Props["room"] = "room" + R.Next(10);
            return t;
        }
        public void Step(double dt)
        {
            GameSeconds += dt;
            if (Quiet) { foreach (Thing t in Things) t.Moving = false; return; }
            foreach (Thing t in Things)
            {
                if (R.NextDouble() < 0.1) { t.Moving = !t.Moving; double speed = R.NextDouble() < 0.2 ? R.NextDouble() * 0.06 : 1 + R.NextDouble() * 4; t.VX = (float)speed; t.VZ = (float)(R.NextDouble() - 0.5); }
                if (t.Moving) { t.X += t.VX * (float)dt; t.Z += t.VZ * (float)dt; }
                if (R.NextDouble() < 0.08) t.Props["health"] = R.Next(100).ToString();
                if (R.NextDouble() < 0.02) { if (t.Props.ContainsKey("room")) t.Props.Remove("room"); else t.Props["room"] = "room" + R.Next(10); }
                if (R.NextDouble() < 0.01) t.Props["illness"] = "ill" + R.Next(30);
                if (R.NextDouble() < 0.01) t.Kind = R.Next(2) == 0 ? "patient" : "ghost";
            }
            if (R.NextDouble() < 0.05 && Things.Count > 5) Things.RemoveAt(R.Next(Things.Count));
            if (R.NextDouble() < 0.05) Things.Add(NewThing());
            if (Reorder && R.NextDouble() < 0.02 && Things.Count > 2) { int a = R.Next(Things.Count), b = R.Next(Things.Count); Thing x = Things[a]; Things[a] = Things[b]; Things[b] = x; }   // order must not matter
        }
        /// <summary>A fresh list, as the mod's snapshot code makes one each time.</summary>
        public List<EntityState> Snapshot()
        {
            var list = new List<EntityState>();
            foreach (Thing t in Things)
            {
                var e = new EntityState(t.Id, t.Kind) { X = t.X, Y = t.Y, Z = t.Z, Moving = t.Moving };
                foreach (var kv in t.Props) e.Props[kv.Key] = kv.Value;
                list.Add(e);
            }
            return list;
        }
    }

    /// <summary>Null when b (rebuilt) is a's whole snapshot, matched by NetId: exact, except a moving entity's position (PosMetres).</summary>
    static string Differ(List<EntityState> a, List<EntityState> b, bool exact)
    {
        if (a.Count != b.Count) return "count " + a.Count + " vs " + b.Count;
        var byId = b.ToDictionary(x => x.NetId);
        foreach (EntityState x in a)
        {
            EntityState y;
            if (!byId.TryGetValue(x.NetId, out y)) return "entity " + x.NetId + " missing";
            string at = "entity " + x.NetId + " ";
            double d = Math.Sqrt((x.X - y.X) * (x.X - y.X) + (x.Y - y.Y) * (x.Y - y.Y) + (x.Z - y.Z) * (x.Z - y.Z));
            if (exact || !x.Moving ? d != 0 : d > Snapdelta.PosMetres + 1e-4) return at + "position off by " + d;
            if (x.Kind != y.Kind) return at + "kind";
            if (!exact && !x.Moving && x.Moving != y.Moving) return at + "moving flag";
            if (x.Props.Count != y.Props.Count || x.Props.Any(kv => !y.Props.ContainsKey(kv.Key) || y.Props[kv.Key] != kv.Value)) return at + "props";
        }
        return null;
    }

    // ---------------------------------------------------------------- the lossy link

    sealed class Packet { public double At; public long Order; public byte[] Data; }
    sealed class Link
    {
        readonly Random _r; readonly double _loss, _minDelay, _maxDelay; long _n;
        public readonly List<Packet> Queue = new List<Packet>();
        public Link(Random r, double loss, double minDelay, double maxDelay) { _r = r; _loss = loss; _minDelay = minDelay; _maxDelay = maxDelay; }
        public bool Lossless;
        public void Send(double now, byte[] data)
        {
            if (!Lossless && _r.NextDouble() < _loss) return;
            Queue.Add(new Packet { At = now + (Lossless ? _minDelay : _minDelay + _r.NextDouble() * (_maxDelay - _minDelay)), Order = _n++, Data = data });
        }
        public List<byte[]> Due(double now)
        {
            var due = Queue.Where(p => p.At <= now).OrderBy(p => p.At).ThenBy(p => p.Order).ToList();
            foreach (Packet p in due) Queue.Remove(p);
            return due.Select(p => p.Data).ToList();
        }
    }

    static SnapFrame Frame(World w, int seq, double t) { return new SnapFrame { Seq = seq, Area = w.Area, HostTime = t, GameHours = w.GameSeconds / 3600, Entities = w.Snapshot() }; }

    /// <summary>One run: host and joined copy over the lossy link.</summary>
    static void Fuzz(int seed, double loss, double maxDelay, out int checkedFrames, out int keys, out int deltas, out string problem, out string finalProblem)
    {
        var w = new World(seed, 40);
        var r = new Random(seed * 7 + 1);
        var down = new Link(r, loss, 0.02, maxDelay); var up = new Link(r, loss, 0.02, maxDelay);
        var host = new SnapdeltaHost(); var client = new SnapdeltaClient();
        var frames = new Dictionary<int, List<EntityState>>();
        const int conn = 1;
        double now = 0;
        checkedFrames = 0; problem = null; finalProblem = null;
        List<EntityState> lastApplied = null; int lastAppliedSeq = 0;
        for (int tick = 0; tick < 600; tick++)
        {
            now += 0.25;
            if (tick == 300) { w.Area = "level-2"; w.Things.RemoveRange(0, w.Things.Count / 2); }   // a load: another level
            if (tick >= 540) { w.Quiet = true; down.Lossless = up.Lossless = true; }   // the end: everything stands, nothing lost
            w.Step(0.25);
            SnapFrame f = Frame(w, host.NextSeq(), now);
            frames[f.Seq] = f.Entities;
            bool isKey;
            byte[] keyBytes = Protocol.Encode(Snapdelta.AsSnapshot(f));
            down.Send(now, host.For(conn, f, () => keyBytes, now, out isKey));
            foreach (byte[] data in up.Due(now))
            {
                Message m = Protocol.Decode(data);
                if (m.Text == Snapdelta.AckTopic) host.Ack(conn, int.Parse(m.Values["s"]), now);
                else if (m.Text == Snapdelta.KeyTopic) host.AskedKey(conn);
            }
            foreach (byte[] data in down.Due(now))
            {
                Message m = Protocol.Decode(data);
                SnapFrame got = null;
                if (m.Type == MsgType.Snapshot)
                {
                    if (m.Seq <= 0) { problem = problem ?? "a keyframe without a number"; continue; }
                    if (client.OnKey(m)) got = new SnapFrame { Seq = m.Seq, Entities = m.Entities };
                }
                else
                {
                    bool ask;
                    got = client.OnDelta(m, out ask);
                    if (ask) up.Send(now, Protocol.Encode(new Message { Type = MsgType.Game, Text = Snapdelta.KeyTopic }));
                }
                if (got == null) continue;
                up.Send(now, Protocol.Encode(new Message { Type = MsgType.Game, Text = Snapdelta.AckTopic, Values = new Dictionary<string, string> { { "s", got.Seq.ToString() } } }));
                string d = Differ(frames[got.Seq], got.Entities, false);
                checkedFrames++;
                if (d != null && problem == null) problem = "seed " + seed + " frame " + got.Seq + ": " + d;
                if (got.Seq > lastAppliedSeq) { lastAppliedSeq = got.Seq; lastApplied = got.Entities; }
            }
        }
        // drain: what is still on its way arrives
        now += 5;
        foreach (byte[] data in down.Due(now))
        {
            Message m = Protocol.Decode(data); bool ask;
            SnapFrame got = m.Type == MsgType.Snapshot ? (client.OnKey(m) ? new SnapFrame { Seq = m.Seq, Entities = m.Entities } : null) : client.OnDelta(m, out ask);
            if (got != null && got.Seq > lastAppliedSeq) { lastAppliedSeq = got.Seq; lastApplied = got.Entities; }
        }
        int newest = frames.Keys.Max();
        finalProblem = lastAppliedSeq != newest ? "the newest frame applied is " + lastAppliedSeq + ", the host's " + newest : Differ(frames[newest], lastApplied, true);
        keys = host.Keys; deltas = host.Deltas;
    }

    public static int Run()
    {
        failed = 0;

        // ---- the NetId map of a base frame is made once and kept for the other players and snapshots that use it
        {
            var w = new World(6, 12) { Reorder = false };
            SnapFrame b = Frame(w, 1, 1), cur = Frame(w, 2, 2);
            cur.Entities[3].Props["health"] = "999";
            DeltaBody d1 = Snapdelta.Make(b, cur);
            var map = b.Index;
            DeltaBody d2 = Snapdelta.Make(b, cur);
            Check(d1 != null && d2 != null && map != null && ReferenceEquals(map, b.Index) && d1.Entities.Count == d2.Entities.Count && d1.Entities.Count == 1, "base index: made once, the second player's delta uses it and comes out the same");
            b.Entities.RemoveAt(b.Entities.Count - 1);
            Snapdelta.Make(b, cur);
            Check(!ReferenceEquals(map, b.Index) && b.Index.Count == 11, "base index: a base whose entities changed gets a new one (" + b.Index.Count + " entities)");
            b.Entities.Add(b.Entities[0]);
            Check(Snapdelta.Make(b, cur) == null && b.Index == null, "base index: a NetId twice in the base gives no delta (keyframe)");
            var dupCur = Frame(w, 3, 3); dupCur.Entities.Add(dupCur.Entities[0]);
            Check(Snapdelta.Make(Frame(w, 2, 2), dupCur) == null, "a NetId twice in the new frame gives no delta (keyframe)");
        }

        // ---- the wire: a numbered keyframe and a delta survive the trip; the number block is the last
        {
            var w = new World(5, 20) { Reorder = false };
            SnapFrame a = Frame(w, 7, 1);
            a.Entities[0].Moving = true;
            Message k = Protocol.Decode(Protocol.Encode(Snapdelta.AsSnapshot(a)));
            Check(k.Seq == 7 && k.HasClock && k.Entities.Count == 20 && k.Entities[0].Moving && Differ(a.Entities, k.Entities, true) == null, "wire: a keyframe carries its number after the clock, and the entities whole");
            Message plain = Protocol.Decode(Protocol.Encode(new Message { Type = MsgType.Snapshot, Area = "A", Entities = w.Snapshot(), HasClock = true }));
            Check(plain.Seq == 0 && plain.Entities.Count == 20, "wire: a snapshot without a number reads as a plain one");
            w.Step(0.25); w.Step(0.25);
            SnapFrame b = Frame(w, 8, 1.5);
            b.Area = a.Area;
            DeltaBody d = Snapdelta.Make(a, b);
            Message dm = Protocol.Decode(Protocol.Encode(new Message { Type = MsgType.SnapDelta, Area = a.Area, Seq = 8, BaseSeq = 7, HostTime = 1.5, HostGameHours = b.GameHours, Delta = d }));
            List<EntityState> merged = Snapdelta.Merge(a, dm.Delta);
            Check(dm.Seq == 8 && dm.BaseSeq == 7 && dm.HasClock && Differ(b.Entities, merged, false) == null, "wire: a delta rebuilds the next frame (" + d.Entities.Count + " of " + b.Entities.Count + " entities changed, " + d.Removed.Count + " removed)");
            SnapFrame same = Frame(w, 9, 2);
            DeltaBody none = Snapdelta.Make(new SnapFrame { Seq = 8, Area = a.Area, Entities = merged }, same);
            Check(none.Entities.Count == 0 && none.Removed.Count == 0, "wire: nothing changed, nothing sent but the header");
            SnapFrame swapped = new SnapFrame { Seq = 10, Area = a.Area, Entities = new List<EntityState>(same.Entities) };
            swapped.Entities.Reverse();
            DeltaBody order = Snapdelta.Make(same, swapped);
            Check(order != null && order.Entities.Count == 0 && order.Removed.Count == 0, "wire: another order of entities is no change (NetIds, not slots)");
            bool threw = false;
            try { Snapdelta.Merge(a, Protocol.Decode(Protocol.Encode(new Message { Type = MsgType.SnapDelta, Area = "A", Seq = 3, BaseSeq = 7, Delta = new DeltaBody { Entities = { new DeltaEntity { NetId = 424242, Mask = Snapdelta.FPos, Values = new EntityState(424242, "x") } } } })).Delta); }
            catch (System.IO.InvalidDataException) { threw = true; }
            Check(threw, "merge: a delta that names a NetId the base does not have is refused");
            threw = false;
            try { Snapdelta.Merge(a, new DeltaBody { Removed = { 777777 } }); } catch (System.IO.InvalidDataException) { threw = true; }
            Check(threw, "merge: removing a NetId the base does not have is refused");
            // a wire fuzz: truncated and mutated deltas never throw anything but the codec's own errors
            var rr = new Random(3); int odd = 0;
            byte[] good = Protocol.Encode(new Message { Type = MsgType.SnapDelta, Area = "A", Seq = 8, BaseSeq = 7, HostTime = 1.5, HostGameHours = b.GameHours, Delta = d });
            for (int i = 0; i < 400; i++)
            {
                byte[] x = (byte[])good.Clone();
                if (i % 2 == 0) Array.Resize(ref x, rr.Next(x.Length)); else x[rr.Next(x.Length)] = (byte)rr.Next(256);
                try { Protocol.Decode(x); }
                catch (System.IO.InvalidDataException) { }
                catch (System.IO.EndOfStreamException) { }
                catch (FormatException) { }
                catch (ArgumentException) { }
                catch (OutOfMemoryException) { odd++; }
                catch (Exception) { odd++; }
            }
            Check(odd == 0, "wire: 400 truncated or flipped deltas fail only with the codec's own errors (" + odd + " odd)");
        }

        // ---- thresholds: a moving entity under 2 cm is not resent; a standing one always is
        {
            var u = new EntityState(1, "patient") { X = 1, Moving = true }; u.Props["health"] = "5";
            var v = u.Copy(); v.X = 1.01f;
            Check(Snapdelta.Diff(u, v) == 0, "diff: moved 1 cm while moving: unchanged");
            v.X = 1.5f;
            Check(Snapdelta.Diff(u, v) == Snapdelta.FPos, "diff: moved 50 cm while moving: position only");
            v.X = 1.01f; v.Moving = false;
            Check((Snapdelta.Diff(u, v) & Snapdelta.FPos) != 0, "diff: an entity that stopped gets its exact position");
            v = u.Copy(); v.Props["health"] = "6";
            Check(Snapdelta.Diff(u, v) == Snapdelta.FProps, "diff: a changed property is resent, and only that");
            v = u.Copy(); v.Props.Remove("health");
            Check(Snapdelta.Diff(u, v) == Snapdelta.FProps, "diff: a removed property is a change");
            v = u.Copy(); v.Kind = "ghost";
            Check(Snapdelta.Diff(u, v) == Snapdelta.FKind, "diff: a changed kind is resent");
            Check(Snapdelta.Diff(u, u.Copy()) == 0, "diff: a copy is no change");
        }

        // ---- the host's keyframe rules
        {
            var w = new World(9, 30);
            var h = new SnapdeltaHost();
            bool key = false;
            Func<int, double, byte[]> send = (conn, t) => { w.Step(0.25); SnapFrame f = Frame(w, h.NextSeq(), t); byte[] kb = Protocol.Encode(Snapdelta.AsSnapshot(f)); return h.For(conn, f, () => kb, t, out key); };
            send(1, 0.25); Check(key, "host: the first snapshot to a player is a keyframe");
            send(1, 0.5); Check(key, "host: a player that never acknowledged keeps getting keyframes, numbered");
            h.Ack(1, 2, 0.6);
            byte[] d = send(1, 0.75);
            Check(!key && d[0] == (byte)MsgType.SnapDelta, "host: after an acknowledgement, a delta (" + d.Length + " B)");
            h.Ack(1, 3, 0.8);
            send(1, 1.0); Check(!key, "host: deltas go on while acknowledgements come");
            send(1, 3.5); Check(key && h.AckWindowKeys == 1, "host: no acknowledgement for more than " + Snapdelta.AckWindowSeconds + " s: a keyframe");
            h.Ack(1, 5, 3.6); send(1, 3.75); Check(!key, "host: deltas again after it is acknowledged");
            h.ForceKey(1); send(1, 4.0); Check(key, "host: a keyframe when asked (join, after a load, a missing base)");
            h.Ack(1, 7, 4.1); w.Area = "other"; send(1, 4.25); Check(key, "host: a keyframe after a level change");
            h.Ack(1, 8, 4.3); send(1, 4.5); Check(!key, "host: then deltas again");
            double t2 = 4.5; for (int i = 0; i < 140; i++) { t2 += 0.25; h.Ack(1, 8 + i, t2 - 0.1); send(1, t2); }
            Check(h.Keys >= 6, "host: a keyframe at least every " + Snapdelta.KeyEverySeconds + " s as a safety net (" + h.Stats() + ")");
            send(2, 15); Check(key, "host: each player has its own baseline");
            h.Drop(2); send(2, 15.25); Check(key, "host: a dropped player starts over with a keyframe");
        }

        // ---- the joined copy's rules: an older delta is dropped; a base in another level is not used
        {
            var w = new World(11, 10) { Reorder = false };
            SnapFrame k5 = Frame(w, 5, 1);
            w.Step(0.25); SnapFrame f6 = Frame(w, 6, 1.25);
            w.Step(0.25); SnapFrame f7 = Frame(w, 7, 1.5);
            Func<SnapFrame, SnapFrame, string, Message> delta = (b, f, area) => Protocol.Decode(Protocol.Encode(new Message { Type = MsgType.SnapDelta, Area = area, Seq = f.Seq, BaseSeq = b.Seq, HasClock = true, HostTime = f.HostTime, HostGameHours = f.GameHours, Delta = Snapdelta.Make(b, f) }));
            var c = new SnapdeltaClient();
            bool ask;
            Check(c.OnKey(Protocol.Decode(Protocol.Encode(Snapdelta.AsSnapshot(k5)))), "client: a keyframe is kept as a base");
            Check(c.OnDelta(delta(k5, f7, k5.Area), out ask) != null && !ask, "client: a delta on that base rebuilds its frame");
            SnapFrame late = c.OnDelta(delta(k5, f6, k5.Area), out ask);
            Check(late == null && !ask && c.Stale == 1, "client: a delta older than the newest frame (it came late) is dropped, not applied over the newer one");
            var c2 = new SnapdeltaClient();
            c2.OnKey(Protocol.Decode(Protocol.Encode(Snapdelta.AsSnapshot(k5))));
            SnapFrame other = c2.OnDelta(delta(k5, f6, "other-level"), out ask);
            Check(other == null && ask && c2.MissingBase == 1, "client: a delta for another level than its base's is not merged; a keyframe is asked for");
            var c3 = new SnapdeltaClient();
            SnapFrame nobase = c3.OnDelta(delta(k5, f6, k5.Area), out ask);
            Check(nobase == null && ask, "client: a delta with no base at all asks for a keyframe");
        }

        // ---- fuzz: loss, delay, reordering both ways; every rebuilt frame is the host's whole snapshot of its number
        {
            var runs = new[] { new { Loss = 0.0, Delay = 0.05 }, new { Loss = 0.1, Delay = 0.3 }, new { Loss = 0.3, Delay = 0.6 } };
            foreach (var run in runs)
            {
                int total = 0, keys = 0, deltas = 0; string first = null, finalFirst = null;
                for (int seed = 1; seed <= 6; seed++)
                {
                    int c, k, d; string p, fp;
                    Fuzz(seed, run.Loss, run.Delay, out c, out k, out d, out p, out fp);
                    total += c; keys += k; deltas += d;
                    first = first ?? p; finalFirst = finalFirst ?? fp;
                }
                string tag = "fuzz loss " + (int)(run.Loss * 100) + "%, delay up to " + run.Delay.ToString("0.00", CultureInfo.InvariantCulture) + " s: ";
                Check(first == null && total > 100, tag + "every rebuilt frame (" + total + ") is the host's whole snapshot of the same number (" + keys + " keyframes, " + deltas + " deltas)" + (first != null ? "; " + first : ""));
                Check(finalFirst == null, tag + "after the world stands still, the joined copy ends exactly where whole snapshots leave it" + (finalFirst != null ? "; " + finalFirst : ""));
            }
        }

        // ---- size: deltas of a mostly quiet world are far smaller than keyframes
        {
            var w = new World(21, 100) { Reorder = false };
            var h = new SnapdeltaHost();
            long keyBytes = 0, deltaBytes = 0; int nk = 0, nd = 0; double t = 0;
            for (int i = 0; i < 60; i++)
            {
                t += 0.25; w.Step(0.25);
                SnapFrame f = Frame(w, h.NextSeq(), t);
                byte[] kb = Protocol.Encode(Snapdelta.AsSnapshot(f));
                bool key; byte[] data = h.For(1, f, () => kb, t, out key);
                h.Ack(1, f.Seq, t);
                if (key) { keyBytes += data.Length; nk++; } else { deltaBytes += data.Length; nd++; }
            }
            double perKey = keyBytes / (double)Math.Max(1, nk), perDelta = deltaBytes / (double)Math.Max(1, nd);
            Check(nd > 40 && perDelta < perKey * 0.5, "size: a delta averages " + perDelta.ToString("0", CultureInfo.InvariantCulture) + " B against a keyframe's " + perKey.ToString("0", CultureInfo.InvariantCulture) + " B (" + nk + " keys, " + nd + " deltas)");
        }

        Console.WriteLine(failed == 0 ? "SNAPDELTA PASSED" : "SNAPDELTA: " + failed + " FAILED");
        return failed;
    }
}
