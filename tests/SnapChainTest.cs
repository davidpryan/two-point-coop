using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Net;

/// <summary>Randomized check of the snapshot delta chain (protocol 2): a host world that changes every frame (entities come and go, move,
/// stop, change kind and properties, odd values: NaN and -0 positions, null kinds and values, number look-alikes, unicode, negative
/// and huge NetIds, duplicate NetIds, area changes) goes through SnapdeltaHost, the wire and SnapdeltaClient with lag, frames the client
/// ignores, late acknowledgements and keyframe requests. Every frame the client rebuilds must be the host's: kinds, properties and
/// stopped positions exact, moving ones within PosMetres. COOP_SNAP_SEEDS sets the number of seeds (default 30).</summary>
static class SnapChainTest
{
    static string[] Words = { "staff","patient","room","def","hap","nrg","goto","x","", "007","-0","+5","536870912","536870911","-536870911","1.0","Patient_Male_01","é","日本","a\u0000b", "0", "-1" };
    static Random R;
    static string W() { return R.Next(4)==0 ? "k"+R.Next(50) : Words[R.Next(Words.Length)]; }
    static string V() { int c=R.Next(5); if(c==0) return R.Next(-1000,1000).ToString(); if(c==1) return R.Next(int.MinValue,int.MaxValue).ToString(); if (c==2) return "t"+R.Next(30); return Words[R.Next(Words.Length)]; }
    static float F() { int c=R.Next(20); if(c==0) return float.NaN; if(c==1) return -0f; if (c==2) return 1e4f*(float)(R.NextDouble()*2-1); return (float)(R.NextDouble()*200-100); }

    static int nextId;
    static EntityState NewE() { var e = new EntityState { NetId = R.Next(8)==0 ? R.Next(int.MinValue, int.MaxValue) : ++nextId, Kind = R.Next(10)==0? null : W(), X=F(), Y=F(), Z=F(), Moving=R.Next(2)==0 }; int n=R.Next(6); for(int i=0;i<n;i++) e.Props[W()] = R.Next(15)==0 ? null : V(); return e; }

    static bool Same(float a, float b) { return a.Equals(b); }
    static string N(string s) { return s ?? ""; }

    static int fails;
    static void Fail(string s) { fails++; if (fails < 20) Console.WriteLine("FAIL [snapchain] seed " + s); }

    public static int Run()
    {
        fails = 0;
        int seeds = 30; string env = Environment.GetEnvironmentVariable("COOP_SNAP_SEEDS"); int n;
        if (!string.IsNullOrEmpty(env) && int.TryParse(env, out n) && n > 0) seeds = n;
        try { int from = TestSeeds.From("COOP_SNAP_FROM"); for (int seed = from; seed < from + seeds; seed++) RunSeed(seed); }
        catch (Exception ex) { Fail("unexpected exception " + ex); }
        if (fails == 0) Console.WriteLine("ok   [snapchain] " + seeds + " seeds x 400 frames: every frame the client rebuilt is the host's");
        Console.WriteLine(fails == 0 ? "SNAPCHAIN PASSED" : "SNAPCHAIN: " + fails + " FAILED");
        return fails;
    }

    static void RunSeed(int seed)
    {
        R = new Random(seed); nextId = 0;
        var host = new SnapdeltaHost(); var cli = new SnapdeltaClient();
        var cur = new List<EntityState>(); for (int i=0;i<R.Next(0,40);i++) cur.Add(NewE());
        string area = "lvl1";
        var toClient = new List<KeyValuePair<int, byte[]>>(); var toHost = new List<KeyValuePair<int,int>>(); // (deliverAt, data) ; acks (deliverAt, seq or -1 key)
        double now = 0;
        bool dupFrame = false;
        for (int step = 0; step < 400; step++)
        {
            now += 0.1;
            // evolve
            var next = new List<EntityState>();
            foreach (var e in cur)
            {
                if (R.Next(40)==0) continue;
                var c = e.Copy();
                int k = R.Next(10);
                if (k==0) c.Kind = W();
                if (k==1 && c.Props.Count>0) c.Props.Remove(c.Props.Keys.First());
                if (k==2) c.Props[W()] = V();
                if (k==3) c.Moving = !c.Moving;
                if (c.Moving) { c.X += (float)(R.NextDouble()-0.5)*(R.Next(10)==0?20f:0.2f); c.Z += (float)(R.NextDouble()-0.5)*0.05f; }
                else if (k==4) { c.X = F(); }
                next.Add(c);
            }
            for (int i=0;i<R.Next(3);i++) next.Add(NewE());
            if (R.Next(30)==0) next = next.OrderBy(x=>R.Next()).ToList();
            dupFrame = next.Select(x=>x.NetId).Distinct().Count() != next.Count;
            if (R.Next(150)==0) area = "lvl" + R.Next(3);
            cur = next;
            var frame = new SnapFrame { Seq = host.NextSeq(), Area = area, HostTime = now, Entities = cur };
            byte[] keyBytes = null;
            Func<byte[]> key = () => keyBytes ?? (keyBytes = Protocol.Encode(Snapdelta.AsSnapshot(frame)));
            truth[frame.Seq] = new SnapFrame { Seq = frame.Seq, Area = area, Entities = cur.Select(x=>x.Copy()).ToList() };
            bool isKey;
            byte[] data = host.For(1, frame, key, now, out isKey);
            int delay = R.Next(6)==0 ? R.Next(5,40) : R.Next(0,3);
            int last = toClient.Count>0? toClient[toClient.Count-1].Key : 0;
            toClient.Add(new KeyValuePair<int,byte[]>(Math.Max(last, step+delay), data));
            // deliver
            while (toClient.Count>0 && toClient[0].Key <= step)
            {
                var m = Protocol.Decode(toClient[0].Value); toClient.RemoveAt(0);
                bool ignore = R.Next(25)==0;
                if (ignore) continue;
                SnapFrame got = null;
                if (m.Type == MsgType.Snapshot) { if (cli.OnKey(m)) got = new SnapFrame { Seq = m.Seq, Entities = m.Entities, Area = m.Area }; }
                else { bool ask; got = cli.OnDelta(m, out ask); if (ask) toHost.Add(new KeyValuePair<int,int>(step+R.Next(0,4), -1)); }
                if (got != null)
                {
                    toHost.Add(new KeyValuePair<int,int>(step+R.Next(0,8), got.Seq));
                    Compare(seed, got, truth[got.Seq]);
                }
            }
            foreach (var a in toHost.Where(x=>x.Key<=step).ToList()) { toHost.Remove(a); if (a.Value<0) host.AskedKey(1); else host.Ack(1, a.Value, now); }
        }
        truth.Clear();
    }
    static Dictionary<int, SnapFrame> truth = new Dictionary<int, SnapFrame>();

    static void Compare(int seed, SnapFrame got, SnapFrame want)
    {
        if (got.Area != want.Area) { Fail(seed + " area"); return; }
        if (got.Entities.Count != want.Entities.Count) { Fail(seed+" seq "+got.Seq+" count "+got.Entities.Count+" vs "+want.Entities.Count); return; }
        bool dup = want.Entities.Select(x=>x.NetId).Distinct().Count() != want.Entities.Count;
        List<EntityState> g = got.Entities, w = want.Entities;
        if (!dup) { g = g.OrderBy(x=>x.NetId).ToList(); w = w.OrderBy(x=>x.NetId).ToList(); }
        for (int i=0;i<g.Count;i++)
        {
            var a=g[i]; var b=w[i];
            string where = seed+" seq "+got.Seq+" id "+b.NetId;
            if (a.NetId!=b.NetId) { Fail(where+" netid "+a.NetId); return; }
            if (N(a.Kind)!=N(b.Kind)) Fail(where+" kind '"+a.Kind+"' vs '"+b.Kind+"'");
            if (a.Moving!=b.Moving) Fail(where+" moving");
            if (!b.Moving) { if (!Same(a.X,b.X)||!Same(a.Y,b.Y)||!Same(a.Z,b.Z)) Fail(where+" still pos "+a.X+","+a.Y+","+a.Z+" vs "+b.X+","+b.Y+","+b.Z); }
            else { float dx=a.X-b.X,dy=a.Y-b.Y,dz=a.Z-b.Z; bool nan = float.IsNaN(b.X)||float.IsNaN(b.Y)||float.IsNaN(b.Z); if (!nan && dx*dx+dy*dy+dz*dz > 0.0201f*0.0201f*1.01f) Fail(where+" moving pos off "+Math.Sqrt(dx*dx+dy*dy+dz*dz)); if (nan && !(Same(a.X,b.X)&&Same(a.Y,b.Y)&&Same(a.Z,b.Z))) Fail(where+" nan pos"); }
            if (a.Props.Count!=b.Props.Count) { Fail(where+" props count "+a.Props.Count+" vs "+b.Props.Count); continue; }
            foreach (var kv in b.Props) { string v; if (!a.Props.TryGetValue(kv.Key, out v) || v != N(kv.Value)) Fail(where+" prop "+kv.Key+" '"+v+"' vs '"+kv.Value+"'"); }
        }
    }
}
