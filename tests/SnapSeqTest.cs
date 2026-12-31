using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

/// <summary>
/// Batch 32b: a two-step snapshot (Two Point Museum: the level is captured, the game writes the file asynchronously, a later
/// SaveSnapshot returns it) is captured at an older stream number than the one at pickup. The bridge says which (ISnapshotSeq);
/// the host starts the joiner's stream there and replays the entries numbered since from its backlog, so none is missed or doubled.
/// </summary>
static class SnapSeqTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[snapseq] " + what); if (!ok) failed++; }

    public static int Run()
    {
        try { Covered(); ResyncCovered(); NotCovered(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "SNAPSEQ PASSED" : "SNAPSEQ: " + failed + " FAILED");
        return failed;
    }

    static void Build(SimWorld w, int n, string tag)
    {
        for (int i = 0; i < n; i++) w.Host.Game.Local(new PlayerAction { Kind = ActionKind.BuildRoom, Args = { { "kind", tag + i } } });
        w.Run(0.5);
    }

    static int Builds(FakeHospital g) { return g.Replayed.Count(k => k.Contains(":" + ActionKind.BuildRoom + ":")); }

    static void Covered()
    {
        var w = new SimWorld("good-wifi", 61);
        w.Host.Game.SpawnPatients = false;
        Build(w, 1, "early");
        long cap = w.Host.Session.Seq;
        byte[] held = w.Host.Game.SaveSnapshot();   // the capture
        Build(w, 3, "between");                      // numbered after the capture: in neither the save nor (before 32b) the joiner's stream
        Check(w.Host.Session.Seq > cap && w.Host.Game.Rooms.Count == 4, "the host built three rooms after the capture (stream #" + cap + " -> #" + w.Host.Session.Seq + ")");
        w.Host.Game.NextSave = held; w.Host.Game.NextSaveSeq = cap;
        var c = w.AddClient("J");
        bool ok = w.RunUntil(() => c.Session.State == ClientState.Active && w.Host.Session.ActivePlayers.Contains(c.Session.LocalIndex), 30);
        Check(ok, "the joiner gets in");
        w.Run(2);
        Check(w.Host.Log.Any(l => l.Contains("snapshot captured at #" + cap + ",") && l.Contains("replaying")), "the host replays the entries since the capture from its backlog: " + string.Join(" / ", w.Host.Log.Where(l => l.Contains("snapshot captured")).ToArray()));
        Check(c.Game.Rooms.Keys.SequenceEqual(w.Host.Game.Rooms.Keys), "the joiner has every room (" + c.Game.Rooms.Count + "/" + w.Host.Game.Rooms.Count + ")");
        Check(Builds(c.Game) == 3 && c.Game.Replayed.Distinct().Count() == c.Game.Replayed.Count && c.Game.ReplayRefused == 0, "each in-between build applied exactly once (" + Builds(c.Game) + ")");
        Build(w, 1, "after");
        Check(c.Game.Rooms.Count == 5 && c.Session.Seq == w.Host.Session.Seq, "the live stream goes on in step");
        string d = w.Settled();
        Check(d == "" && w.Host.Session.Resyncs == 0, "no differences and no resync (" + d + ")");
    }

    static void ResyncCovered()
    {
        var w = new SimWorld("good-wifi", 62);
        w.Host.Game.SpawnPatients = false;
        var c = w.AddClient("R");
        w.RunUntil(() => c.Session.State == ClientState.Active && w.Host.Session.ActivePlayers.Contains(c.Session.LocalIndex), 30);
        Build(w, 1, "early");
        w.Run(w.Host.Session.Options.MinResyncSeconds + 1);
        long cap = w.Host.Session.Seq;
        byte[] held = w.Host.Game.SaveSnapshot();
        Build(w, 2, "between");   // an active client already applied these live
        int before = Builds(c.Game), loads = c.Game.Loads;
        w.Host.Game.NextSave = held; w.Host.Game.NextSaveSeq = cap;
        Check(w.Host.Session.Resync(c.Session.LocalIndex), "a resync starts with the older capture");
        bool ok = w.RunUntil(() => c.Game.Loads == loads + 1 && c.Session.State == ClientState.Active && w.Host.Session.ActivePlayers.Contains(c.Session.LocalIndex), 30);
        w.Run(2);
        Check(ok && c.Game.Rooms.Keys.SequenceEqual(w.Host.Game.Rooms.Keys), "after the resync the client holds every room (" + c.Game.Rooms.Count + "/" + w.Host.Game.Rooms.Count + ")");
        Check(Builds(c.Game) == before + 2 && c.Session.Seq == w.Host.Session.Seq, "the two builds replayed once on top of the older save, none twice");
    }

    static void NotCovered()
    {
        var w = new SimWorld("good-wifi", 63);
        w.Host.Game.SpawnPatients = false;
        long cap = w.Host.Session.Seq;
        byte[] held = w.Host.Game.SaveSnapshot();
        Build(w, 2, "between");
        w.Run(CoopSession.BacklogSeconds + 5);   // the entries age out of the backlog
        w.Host.Game.NextSave = held; w.Host.Game.NextSaveSeq = cap;
        var c = w.AddClient("N");
        bool ok = w.RunUntil(() => c.Session.State == ClientState.Active && w.Host.Session.ActivePlayers.Contains(c.Session.LocalIndex), 30);
        Check(ok, "the joiner still gets in when the backlog does not cover the capture");
        w.Run(2);
        Check(w.Host.Log.Any(l => l.Contains("the backlog does not hold")), "the host names the gap");
        Check(c.Session.Seq == w.Host.Session.Seq && c.Game.Rooms.Count == 0, "today's behaviour: the stream starts now, the in-between rooms are missing (" + c.Session.Seq + "/" + w.Host.Session.Seq + ", " + c.Game.Rooms.Count + " rooms)");
    }
}
