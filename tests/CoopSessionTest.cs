using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;

/// <summary>The co-op session over fake games: simulated networks (LagTransport profiles, virtual clock) and real loopback TCP.</summary>
static class CoopSessionTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[coop] " + what); if (!ok) failed++; }

    public static int Run()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            Dlc(); TwoPlayerJoin(); FourPlayers(); Refusals(); Actions(); IdempotentRetry(); TimeoutRetry(); HostStateAndPause(); SecondJoinAfterTakenPause(); HostOwnPauseDuringJoin(); DecisionOrder(); DecisionsAfterTheirAction(); DecisionsWaitForLoad();
            Entities(); Desync(); ResyncThatDoesNotHelp(); SlowKeysInSession(); DropAndRejoin(); JoinMidGame(); LateJoinKeepsInFlight(); Cursors(); DigestRequestAndScenarioMessages(); Tcp(); Fuzz("good-wifi", 11, 4, 60); Fuzz("good-wifi", 12, 3, 60); Fuzz("good-wifi", 13, 2, 60); Fuzz("bad-link", 5, 4, 60); Fuzz("bad-link", 6, 3, 60);
        }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "COOP PASSED (" + sw.Elapsed.TotalSeconds.ToString("0.0") + " s)" : "COOP: " + failed + " FAILED");
        return failed;
    }

    static PlayerAction Act(ActionKind k, params string[] kv)
    {
        var a = new PlayerAction { Kind = k };
        for (int i = 0; i + 1 < kv.Length; i += 2) a.Args[kv[i]] = kv[i + 1];
        return a;
    }

    static SimWorld.Member Join(SimWorld w, string name, string key = "", double max = 30)
    {
        var c = w.AddClient(name, key);
        w.RunUntil(() => c.Session.State == ClientState.Active && w.Host.Session.ActivePlayers.Contains(c.Session.LocalIndex), max);
        return c;
    }

    static void Dlc()
    {
        var clean = Wire.CleanDlc(new[] { "b", "", "a", "b", "  ", " a " });
        Check(string.Join(",", clean.ToArray()) == "a,b", "DLC list is cleaned: blanks dropped, duplicates removed, sorted (" + string.Join(",", clean.ToArray()) + ")");
        Check(Wire.CleanDlc(null).Count == 0, "a missing DLC list is empty");
    }

    /// <summary>S25-P2: B's join pauses, A resumes (the pause is now A's), then C joins while B still loads: C's join must pause
    /// again (it used to see B's PausedJoin and skip), and the game runs once both have joined.</summary>
    static void SecondJoinAfterTakenPause()
    {
        var w = new SimWorld("good-wifi", 91);
        var g = w.Host.Game; g.SpawnPatients = false; g.SpawnApplicants = false;
        var a = w.AddClient("A", "kA");
        w.RunUntil(() => w.Active(a), 30); w.Run(1);
        var b = w.AddClient("B", "kB", x => x.DeferLoads = true);
        w.RunUntil(() => b.Game.PendingLoad != null, 30);
        Check(g.Paused, "join pause: B's join pauses");
        var r = new PlayerAction { Kind = ActionKind.SetPause }; r.Args["paused"] = "0"; a.Game.Local(r);
        w.Run(2);
        Check(!g.Paused, "join pause: A resumed during B's load");
        var c = w.AddClient("C", "kC", x => x.DeferLoads = true);
        w.RunUntil(() => c.Game.PendingLoad != null, 30);
        Check(g.Paused, "join pause: C's join pauses after A took B's pause (" + string.Join(",", g.PauseLog.ToArray()) + ")");
        c.Game.CompleteLoad();
        w.RunUntil(() => w.Active(c), 30); w.Run(1);
        Check(g.Paused, "join pause: still paused while B loads");
        b.Game.CompleteLoad();
        w.RunUntil(() => w.Active(b), 30); w.Run(1);
        Check(!g.Paused, "join pause: running after both joins (" + string.Join(",", g.PauseLog.ToArray()) + ")");
    }

    /// <summary>S63-1: the host's own pause key runs natively (no session action). A host that resumed during B's load and then paused
    /// again stays paused when B is in; a host that leaves the join pause alone is resumed as before.</summary>
    static void HostOwnPauseDuringJoin()
    {
        var w = new SimWorld("good-wifi", 93);
        var g = w.Host.Game; g.SpawnPatients = false; g.SpawnApplicants = false;
        var b = w.AddClient("B", "kB", x => x.DeferLoads = true);
        w.RunUntil(() => b.Game.PendingLoad != null, 30);
        Check(g.Paused, "host pause: B's join pauses");
        Check(w.Host.Session.JoinPaused && w.Host.Session.JoinPauseTakeovers == 0, "host pause: JoinPaused while B loads");
        w.Run(0.5);
        g.Paused = false; w.Run(0.5);   // the host's pause key: resumes natively
        Check(!w.Host.Session.JoinPaused && w.Host.Session.JoinPauseTakeovers == 1, "host pause: the host's resume took the join pause over (" + w.Host.Session.JoinPauseTakeovers + ")");
        g.Paused = true; w.Run(0.5);    // and pauses again
        Check(w.Host.Session.LoadingCount == 1, "host pause: B still loading after the toggle");
        b.Game.CompleteLoad();
        w.RunUntil(() => w.Active(b), 30); w.Run(1);
        Check(g.Paused, "host pause: the host paused again by hand during the join stays paused after it (" + string.Join(",", g.PauseLog.ToArray()) + ")");
        g.Paused = false;
        var c = w.AddClient("C", "kC", x => x.DeferLoads = true);
        w.RunUntil(() => c.Game.PendingLoad != null, 30);
        Check(g.Paused, "host pause: the next join pauses again");
        c.Game.CompleteLoad();
        w.RunUntil(() => w.Active(c), 30); w.Run(1);
        Check(!g.Paused, "host pause: an untouched join pause is resumed (" + string.Join(",", g.PauseLog.ToArray()) + ")");
        Check(!w.Host.Session.JoinPaused && w.Host.Session.JoinPauseTakeovers == 1, "host pause: an untouched join is no takeover");
    }

    static void TwoPlayerJoin()
    {
        var w = new SimWorld("good-wifi", 1, 300 * 1024);
        w.Host.Game.Rooms[1] = "gp"; w.Host.Game.NextId = 2; w.Host.Game.Money = 4242; w.Host.Game.Prices["flu"] = 77;
        var c = w.AddClient("Ann");
        bool pausedDuring = false;
        w.RunUntil(() => { if (c.Session.State == ClientState.Loading && w.Host.Game.Paused) pausedDuring = true; return c.Session.State == ClientState.Active && w.Host.Session.ActivePlayers.Count == 1; }, 30);
        Check(c.Session.State == ClientState.Active && c.Joined, "client joins");
        Check(c.Session.LocalIndex == 1 && w.Host.Session.ActivePlayers.SequenceEqual(new[] { 1 }), "client is player 1");
        Check(c.Game.Rooms.Count == 1 && c.Game.Money == 4242 && c.Game.Prices["flu"] == 77 && c.Game.Loads == 1, "client loaded the host's save");
        Check(c.ProgressEvents > 3 && c.LastProgressDone == c.LastProgressTotal && c.LastProgressTotal > 300 * 1024, "save came in chunks with progress (" + c.ProgressEvents + " events, " + c.LastProgressTotal + " bytes)");
        Check(pausedDuring, "the host game was paused while the client loaded");
        w.Run(2);
        Check(!w.Host.Game.Paused && w.Host.Game.PauseLog.SequenceEqual(new[] { "pause", "resume" }) && !c.Game.Paused, "and resumed afterwards (" + string.Join(",", w.Host.Game.PauseLog.ToArray()) + ")");
        Check(w.Host.Game.Rooms.Count == 1 && w.Settled() == "", "converged after join: " + w.Settled());
        Check(c.Game.LastCursors != null && w.Host.Game.LastCursors != null && w.Host.Game.LastCursors.Count == 1 && w.Host.Game.LastCursors[0].Name == "Ann", "host sees the client's name");
    }

    static void FourPlayers()
    {
        var w = new SimWorld("good-wifi", 2);
        var a = w.AddClient("A"); var b = w.AddClient("B"); var c = w.AddClient("C");
        w.RunUntil(() => w.Clients.All(x => w.Active(x)) && w.Host.Session.ActivePlayers.Count == 3, 40);
        var idx = w.Clients.Select(x => x.Session.LocalIndex).OrderBy(i => i).ToList();
        Check(idx.SequenceEqual(new[] { 1, 2, 3 }), "three clients get player 1, 2, 3 (" + string.Join(",", idx.Select(i => i.ToString()).ToArray()) + ")");
        var d = w.AddClient("D");
        w.Run(3);
        Check(d.RejectedWith != null && d.RejectedWith.Contains("full") && d.Session.State == ClientState.Closed, "a fifth player is refused: " + d.RejectedWith);
        Check(w.Host.Session.ActivePlayers.Count == 3 && w.Host.Session.Players.Count == 4, "still four players");
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "ward"));
        w.Run(2);
        var live = w.Clients.Where(x => w.Active(x)).ToList();
        Check(live.All(x => x.Game.Rooms.Count == 1) && w.Host.Game.Rooms.Count == 1 && w.Settled() == "", "an action of one reaches all four");
        Check(live.All(x => x.Game.LastCursors != null && x.Game.LastCursors.Count == 3 && x.Game.LastCursors.All(p => p.Index != x.Session.LocalIndex)), "each client is shown the three other cursors");
    }

    static void Refusals()
    {
        var w = new SimWorld("none", 3);
        var c = w.AddClient("Old", "", null, o => o.ModVersion = "0.0.9");
        w.Run(2);
        Check(c.RejectedWith != null && c.RejectedWith.Contains("0.1.0"), "a different mod version is refused: " + Trunc(c.RejectedWith));
        w = new SimWorld("none", 3);
        c = w.AddClient("OldGame", "", g => g.Version = "1.29.0");
        w.Run(2);
        Check(c.RejectedWith != null && c.RejectedWith.Contains("1.29.0") && c.RejectedWith.Contains("game"), "a different game release is refused: " + Trunc(c.RejectedWith));
        w = new SimWorld("none", 3);
        c = w.AddClient("NoDlc", "", g => g.Dlc = new List<string> { "base" });
        w.Run(2);
        Check(c.RejectedWith != null && c.RejectedWith.Contains("pharma"), "missing DLC is refused and named: " + Trunc(c.RejectedWith));
        foreach (bool may in new[] { false, true })
        {
            w = new SimWorld("none", 3, 0, o => o.JoinerMayHaveMoreDlc = may);
            c = w.AddClient("More", "", g => g.Dlc = new List<string> { "base", "pharma", "extra" });
            w.Run(3);
            Check((c.RejectedWith == null) == may, "a pack only the joiner has: " + may + " " + Trunc(c.RejectedWith));
        }
        w = new SimWorld("none", 3, 0, o => o.JoinerMayHaveMoreDlc = true);
        c = w.AddClient("Less", "", g => g.Dlc = new List<string> { "base", "extra" });
        w.Run(2);
        Check(c.RejectedWith != null && c.RejectedWith.Contains("pharma") && !c.RejectedWith.Contains("extra"), "only the missing pack is named: " + Trunc(c.RejectedWith));
        w = new SimWorld("none", 3);
        c = w.AddClient("Dirty", "", g => g.Dlc = new List<string> { "pharma", "", "base", "pharma", "base" });
        w.RunUntil(() => w.Active(c), 10);
        Check(w.Active(c), "the same DLC with blanks and duplicates is accepted (cleaned)");
        Check(w.Host.Session.PlayersLackingDlc("pharma").Count == 0 && w.Host.Session.PlayersLackingDlc("extra").SequenceEqual(new[] { "Dirty" })
            && c.Session.PlayersLackingDlc("extra").Count == 0 && w.Host.Session.PlayersLackingDlc("").Count == 0, "the host knows which pack a connected player lacks (S25-D2)");
        w = new SimWorld("none", 3, 0, null);
        w.Host.Game.InLevelFlag = false;
        c = w.AddClient("Early");
        w.Run(2);
        Check(c.RejectedWith == null && c.ClosedWith != null && c.ClosedWith.Contains("not in a hospital") && c.Session.State == ClientState.Closed, "a host outside a level refuses for now: closed, not rejected, so the runner tries again: " + Trunc(c.ClosedWith));
        w.Host.Game.InLevelFlag = true;
        c = w.AddClient("Early");
        w.RunUntil(() => w.Active(c), 10);
        Check(w.Active(c), "and the next try joins once the host is in its level");
        w = new SimWorld("none", 3);
        c = w.AddClient("X", "", null, o => { });
        w.Hub.HostEnd.Events.Enqueue(new NetEvent { Kind = NetEventKind.Data, ConnId = 99, Data = new byte[] { 255, 1, 2 } });
        w.Run(1);
        Check(w.Active(c), "garbage from nowhere is ignored");
    }

    static string Trunc(string s) { s = s ?? "(null)"; return s.Length > 90 ? s.Substring(0, 90) + "..." : s; }

    static void Actions()
    {
        var w = new SimWorld("good-wifi", 4);
        var a = Join(w, "A"); var b = Join(w, "B");
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        Check(a.Game.Rooms.Count == 0 && a.Game.HostApplied.Count == 0, "a client's action changes nothing locally until the host confirms");
        w.RunUntil(() => w.Clients.All(x => x.Game.Rooms.Count == 1), 5);
        Check(w.Host.Game.Rooms.Count == 1 && w.Host.Game.HostApplied.Count == 1 && a.Game.Rooms.Count == 1 && b.Game.Rooms.Count == 1, "host applied once; requester and the other client replay");
        Check(a.Game.Replayed.Count == 1 && b.Game.Replayed.Count == 1 && a.Game.HostApplied.Count == 0, "clients used Apply(replay:true) only");
        Check(a.Game.Rooms.Keys.SequenceEqual(w.Host.Game.Rooms.Keys), "the host's assigned id travelled in the action");
        // refusal
        w.Host.Game.Money = 10;
        w.Host.Session.NotifyHostStateChanged();
        w.Run(1);
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        w.Run(2);
        Check(a.Refused.Count == 1 && a.Refused[0].Contains("not enough money") && w.Host.Game.Rooms.Count == 1 && a.Game.Rooms.Count == 1 && b.Refused.Count == 0, "a refused request tells only the requester why: " + string.Join(",", a.Refused.ToArray()));
        // host's own action
        w.Host.Game.Money = 50000; w.Run(1);
        w.Host.Game.Local(Act(ActionKind.BuildRoom, "kind", "lab"));
        w.Run(2);
        Check(w.Host.Game.Rooms.Count == 2 && a.Game.Rooms.Count == 2 && b.Game.Rooms.Count == 2, "the host's own action is applied then broadcast");
        // many mixed
        int room = w.Host.Game.Rooms.Keys.First();
        a.Game.Local(Act(ActionKind.PlaceItem, "room", room.ToString(), "kind", "desk"));
        b.Game.Local(Act(ActionKind.HireStaff, "kind", "doctor"));
        b.Game.Local(Act(ActionKind.SetPrice, "illness", "flu", "price", "90"));
        a.Game.Local(Act(ActionKind.TakeLoan));
        w.Host.Game.Local(Act(ActionKind.HireStaff, "kind", "nurse"));
        w.Run(3);
        Check(w.Settled() == "" && w.Host.Game.Items.Count == 1 && w.Host.Game.Staff.Count == 2 && w.Host.Game.Prices["flu"] == 90, "mixed actions from three players converge: " + w.Settled());
        a.Game.Local(Act(ActionKind.DeleteRoom, "id", "9999"));
        w.Run(2);
        Check(a.Refused.Any(x => x.Contains("no such room")), "an unknown object is refused by the host's game");
        w.Settled();
        Check(a.Game.ReplayRefused == 0 && b.Game.ReplayRefused == 0 && w.Host.Session.Seq == a.Session.Seq && a.Session.Seq == b.Session.Seq, "one host sequence for everyone (seq " + w.Host.Session.Seq + ")");
    }

    static void IdempotentRetry()
    {
        var w = new SimWorld("none", 5);
        var a = Join(w, "A");
        var act = Act(ActionKind.BuildRoom, "kind", "gp");
        act.RequestId = 77;
        a.Game.Local(act);
        w.Run(1);
        var again = Act(ActionKind.BuildRoom, "kind", "gp"); again.RequestId = 77;
        a.Game.Local(again);
        w.Run(1);
        var third = Act(ActionKind.BuildRoom, "kind", "gp"); third.RequestId = 78;
        a.Game.Local(third);
        w.Run(1);
        Check(w.Host.Game.Rooms.Count == 2 && w.Host.Game.HostApplied.Count == 2 && a.Game.Rooms.Count == 2 && a.Refused.Count == 0, "the same (player, request id) is applied once, a new id is applied");
        // two players may use the same request id
        var b = Join(w, "B");
        var x = Act(ActionKind.BuildRoom, "kind", "gp"); x.RequestId = 77;
        b.Game.Local(x);
        w.Run(1);
        Check(w.Host.Game.Rooms.Count == 3, "request ids are per player");
    }

    static void TimeoutRetry()
    {
        // round trip 0.8 s with an action deadline of 0.5 s: the first answer comes too late, the retry is answered from the host's memory
        var w = new SimWorld("none", 6, 0, o => o.ActionSeconds = 0.5);
        var a = Join(w, "A");
        w.Host.Lag.SetProfile(0.4, 0, 0); a.Lag.SetProfile(0.4, 0, 0);
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        w.Run(4);
        Check(w.Host.Game.HostApplied.Count == 1 && a.Game.Rooms.Count == 1 && a.Refused.Count == 0, "a request that timed out is asked again and applied once (" + w.Host.Game.HostApplied.Count + " applied, refused: " + string.Join(",", a.Refused.ToArray()) + ")");
        // host gone silent: nothing changes, the player is told
        w = new SimWorld("none", 6, 0, o => o.ActionSeconds = 0.5);
        a = Join(w, "A");
        w.Host.Lag.SetProfile(30, 0, 0);
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        w.Run(3);
        Check(a.Refused.Count == 1 && a.Refused[0].Contains("did not answer") && a.Game.Rooms.Count == 0, "no answer at all: the player is told and nothing changed here");
    }

    static void LateJoinKeepsInFlight()
    {
        // A's request is on its way (0.4 s each way) when B joins, and again when B is resynced: neither touches A's request or A's world
        var w = new SimWorld("none", 8, 0);
        var a = Join(w, "A");
        long epochBefore = a.Session.Epoch;
        w.Host.Lag.SetProfile(0.4, 0, 0); a.Lag.SetProfile(0.4, 0, 0);
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        var b = w.AddClient("B");
        w.RunUntil(() => b.Session.State == ClientState.Active && w.Host.Session.ActivePlayers.Contains(b.Session.LocalIndex), 30);
        w.Run(3);
        Check(a.Refused.Count == 0 && w.Host.Game.HostApplied.Count == 1 && a.Game.Rooms.Count == 1 && a.Game.Loads == 1, "a join while A's request is in flight does not invalidate it (refused: " + string.Join(",", a.Refused.ToArray()) + ")");
        Check(a.Session.Epoch == epochBefore && a.Game.Rooms.Keys.SequenceEqual(w.Host.Game.Rooms.Keys) && b.Game.Rooms.Keys.SequenceEqual(w.Host.Game.Rooms.Keys), "A's world and epoch are untouched by B's join; B got the same room");
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "xray"));
        w.Host.Session.Resync(b.Session.LocalIndex);
        w.Run(4);
        Check(a.Refused.Count == 0 && w.Host.Game.HostApplied.Count == 2 && a.Game.Loads == 1 && a.Game.Rooms.Count == 2, "a resync of B leaves A's in-flight request and A's game alone");
    }

    static void HostStateAndPause()
    {
        var w = new SimWorld("good-wifi", 7);
        var a = Join(w, "A"); var b = Join(w, "B");
        w.Run(5);
        Check(w.Host.Game.Day >= 5 && a.Game.Day >= w.Host.Game.Day - 2 && Math.Abs(a.Game.Day - b.Game.Day) <= 1, "the day follows the host (" + w.Host.Game.Day + "/" + a.Game.Day + "/" + b.Game.Day + ")");
        w.Host.Game.Money = 123456; w.Host.Game.Rep = 77;
        double t0 = w.Hub.Now;
        w.RunUntil(() => a.Game.Money == 123456 && b.Game.Rep == 77, 3);
        Check(a.Game.Money == 123456 && b.Game.Money == 123456 && a.Game.Rep == 77, "balance and reputation reach both clients in " + (w.Hub.Now - t0).ToString("0.00") + " s");
        a.Session.RequestPause(true);
        w.Run(1);
        Check(w.Host.Game.Paused && a.Game.Paused && b.Game.Paused, "any player can pause");
        int day = w.Host.Game.Day; w.Run(2);
        Check(w.Host.Game.Day == day, "paused: the host's day stands still");
        b.Session.RequestSpeed(3);
        w.Run(1);
        Check(w.Host.Game.Speed == 3 && a.Game.Speed == 3 && b.Game.Speed == 3, "any player can set the speed");
        b.Session.RequestSpeed(9);
        w.Run(1);
        Check(b.Refused.Any(r => r.Contains("speed out of range")) && w.Host.Game.Speed == 3, "the host decides: a bad speed is refused");
        b.Session.RequestPause(false); w.Run(1);
        Check(!w.Host.Game.Paused && !a.Game.Paused, "and resumes");
        w.Host.Session.RequestPause(true); w.Run(1);
        Check(a.Game.Paused, "the host can pause too");
    }

    static void DecisionOrder()
    {
        var w = new SimWorld("bad-link", 8);
        w.Host.Game.SpawnPatients = false; w.Host.Game.Frozen = true;
        var a = Join(w, "A", "", 60); var b = Join(w, "B", "", 60);
        for (int i = 0; i < 100; i++)
        {
            w.Host.Game.Patients[1000 + i] = new FakeHospital.Patient { Id = 1000 + i, X = 1, Y = 2, Illness = "flu" };
            w.Host.Session.Decide("patient.spawn", "lobby", -1, System.Text.Encoding.UTF8.GetBytes((1000 + i) + "|1|2|flu"));
            if (i % 5 == 0) a.Game.Local(Act(ActionKind.SetPrice, "illness", "x" + i, "price", i.ToString()));
            if (i % 7 == 0) w.Host.Game.Patients[1000 + i].Treated = true;
            if (i % 7 == 0) w.Host.Session.Decide("patient.treated", "p" + (1000 + i), -1, System.Text.Encoding.UTF8.GetBytes((1000 + i).ToString()));
            w.Run(0.1);
        }
        w.Run(8);
        var hostOrder = Enumerable.Range(0, 100).Select(i => "patient.spawn|lobby|" + i).ToList();
        var got = a.Game.DecisionLog.Where(x => x.StartsWith("patient.spawn")).ToList();
        Check(got.SequenceEqual(hostOrder) && b.Game.DecisionLog.Where(x => x.StartsWith("patient.spawn")).SequenceEqual(hostOrder), "100 decisions arrive in host order with host occurrence numbers, under bad-link");
        Check(a.Game.Patients.Count == 100 && a.Game.Orphans == 0 && b.Game.Orphans == 0, "a decision about a patient never lands before the one that made it");
        w.Run(1);
        Check(a.Session.Seq == w.Host.Session.Seq && w.Host.Session.Seq > 100, "decisions and actions share one host sequence (" + w.Host.Session.Seq + ")");
        Check(w.Settled() == "", "converged: " + w.Settled());
        Check(w.Host.Session.Decide("x", "y", 5, null) > 0 && w.Clients[0].Session.Decide("x", "y", 5, null) < 0, "only the host can decide");
    }

    /// <summary>A decision the host's game makes while applying an action (a client's or its own) reaches clients after that action, in the
    /// order the host lived through, with one contiguous stream; a refused or throwing apply still sends its decisions.</summary>
    static void DecisionsAfterTheirAction()
    {
        var w = new SimWorld("bad-link", 21);
        w.Host.Game.SpawnPatients = false; w.Host.Game.Frozen = true; w.Host.Game.Rooms[1] = "gp"; w.Host.Game.NextId = 2;
        var a = Join(w, "A", "", 60); var b = Join(w, "B", "", 60);
        var h = w.Host.Game; var dec = System.Text.Encoding.UTF8;
        int nested = 0;
        h.OnHostApply = (act, ok) =>
        {
            if (act.Kind == ActionKind.BuildRoom && ok)
            {
                int id = int.Parse(act.Get("id"));
                h.Session.Decide("room.check", "r" + id, -1, dec.GetBytes(id.ToString()));
                h.Session.Decide("room.check", "r" + id, -1, dec.GetBytes(id.ToString()));
                if (act.Get("nest") == "1" && nested++ == 0) h.Session.RequestSpeed(2);   // an action the game submits from inside an apply
                if (act.Get("pre") == "1") h.Session.Decide("room.pre", "r" + id, -1, dec.GetBytes(id.ToString()));
            }
            if (act.Kind == ActionKind.SellItem && !ok) h.Session.Decide("room.check", "refused", -1, dec.GetBytes("1"));
            if (act.Kind == ActionKind.FireStaff) { h.Session.Decide("room.check", "threw", -1, dec.GetBytes("1")); throw new InvalidOperationException("boom"); }
        };
        w.Run(2);
        for (int i = 0; i < 5; i++) { a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp")); w.Run(0.3); }   // client actions
        for (int i = 0; i < 3; i++) { h.Local(Act(ActionKind.BuildRoom, "kind", "gp")); w.Run(0.3); }        // the host's own
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp", "nest", "1"));
        h.Session.Options.DecisionsBeforeAction = new[] { "room.pre" };   // Hospital's "roomid": the action may depend on it
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp", "pre", "1"));
        a.Game.Local(Act(ActionKind.SellItem, "id", "999"));
        b.Game.Local(Act(ActionKind.FireStaff, "id", "999"));
        w.Run(10);
        var rooms = h.Rooms.Keys.Where(k => k != 1).ToList();
        Check(rooms.Count == 10, "ten rooms built on the host (" + rooms.Count + ")");
        h.Session.Options.DecisionsBeforeAction = new string[0];
        foreach (var c in new[] { a, b })
        {
            int missing = c.Game.Checks.Count(x => x.EndsWith(":missing") && !x.StartsWith("pre"));
            int there = c.Game.Checks.Count(x => x.EndsWith(":there") && !x.StartsWith("pre"));
            Check(c.Game.Checks.Count(x => x.StartsWith("pre") && x.EndsWith(":missing")) == 1, c.Name + ": a domain listed in DecisionsBeforeAction still goes out ahead of its action");
            Check(missing == 0 && there == 22, c.Name + ": every decision made inside a room build finds the room (" + there + " there, " + missing + " missing)");
            Check(c.Game.Speed == h.Speed && h.Speed == 2, c.Name + ": an action submitted inside an apply is applied too (speed " + c.Game.Speed + ")");
            Check(c.Game.DecisionLog.Count(x => x.StartsWith("room.check|refused")) == 1 && c.Game.DecisionLog.Count(x => x.StartsWith("room.check|threw")) == 1,
                c.Name + ": decisions made inside a refused or throwing apply still arrive");
            Check(c.Session.Seq == w.Host.Session.Seq, c.Name + ": one contiguous stream (" + c.Session.Seq + "/" + w.Host.Session.Seq + ")");
        }
        Check(a.Refused.Count >= 1 && b.Refused.Count >= 1, "the refused sell and the throwing fire were answered as refusals (" + a.Refused.Count + ", " + b.Refused.Count + ")");
        Check(w.Settled() == "", "converged: " + w.Settled());
    }

    static void DecisionsWaitForLoad()
    {
        var w = new SimWorld("none", 9);
        w.Host.Game.SpawnPatients = false; w.Host.Game.Frozen = true;
        var a = w.AddClient("A", "", g => g.DeferLoads = true);
        w.RunUntil(() => a.Game.PendingLoad != null, 10);
        Check(a.Game.PendingLoad != null && a.Session.State == ClientState.Loading, "client is stuck loading");
        for (int i = 0; i < 5; i++) { w.Host.Game.Patients[500 + i] = new FakeHospital.Patient { Id = 500 + i, X = 1, Y = 2, Illness = "flu" }; w.Host.Session.Decide("patient.spawn", "lobby", -1, System.Text.Encoding.UTF8.GetBytes((500 + i) + "|1|2|flu")); w.Run(0.2); }
        Check(a.Game.DecisionLog.Count == 0, "decisions that arrive while the client loads are held");
        a.Game.CompleteLoad();
        w.Run(2);
        Check(a.Game.DecisionLog.Count == 5 && a.Game.Patients.Count == 5 && a.Session.State == ClientState.Active, "and applied, in order, once it has loaded");
        Check(w.Settled() == "", "converged: " + w.Settled());
    }

    static void Entities()
    {
        var w = new SimWorld("good-wifi", 10);
        var a = Join(w, "A"); var b = Join(w, "B");
        w.Run(15);
        Check(w.Host.Game.Patients.Count > 3 && w.Settled() == "", "patients move and change on the host, clients follow (" + w.Host.Game.Patients.Count + " patients): " + w.Settled());
        // a client copy gets a wrong value: the next keyframe repairs it
        var p = a.Game.Patients.Values.First(); p.Mood = 9; p.X = 999;
        w.Run(14);
        Check(w.Settled() == "", "a wrong value on a client is repaired by a keyframe: " + w.Settled());
        Check(a.Game.Patients.Values.All(q => q.Mood < 5), "...mood back in range");
    }

    static void DigestRequestAndScenarioMessages()
    {
        var w = new SimWorld("good-wifi", 21);
        w.Host.Game.SpawnPatients = false; w.Host.Game.Frozen = true;
        var a = Join(w, "A");
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        w.Run(0.3);
        // the client asks instead of waiting for the host's 1 s timer: the answer comes at the stream number the client has applied
        a.Session.LastDigestStatus = ""; a.Session.LastDigestSeq = -1;
        a.Session.RequestDigest();
        w.RunUntil(() => a.Session.LastDigestSeq >= 0, 2);
        Check(a.Session.LastDigestStatus == "ok" && a.Session.LastDigestSeq == w.Host.Session.Seq && a.Session.InStep, "a requested digest is compared at once and matches (" + a.Session.LastDigestStatus + " #" + a.Session.LastDigestSeq + ")");
        // scenario messages go both ways outside the game stream
        var gotHost = new List<string>(); var gotClient = new List<string>();
        w.Host.Session.ScenarioMessage += (from, v) => gotHost.Add(from + ":" + v["x"]);
        a.Session.ScenarioMessage += (from, v) => gotClient.Add(from + ":" + v["x"]);
        Check(a.Session.SendScenario(new Dictionary<string, string> { { "x", "up" } }) && w.Host.Session.SendScenario(new Dictionary<string, string> { { "x", "down" } }), "scenario messages are accepted for sending");
        w.Run(1);
        Check(gotHost.SequenceEqual(new[] { a.Session.LocalIndex + ":up" }) && gotClient.SequenceEqual(new[] { "0:down" }), "scenario messages arrive on the other side with the sender's index (" + string.Join(",", gotHost.ToArray()) + " / " + string.Join(",", gotClient.ToArray()) + ")");
    }

    static void Desync()
    {
        var w = new SimWorld("good-wifi", 12);
        w.Host.Game.SpawnPatients = false; w.Host.Game.Frozen = true;
        var a = Join(w, "A"); var b = Join(w, "B");
        for (int i = 0; i < 4; i++) a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        w.Run(4);
        Check(w.Settled() == "" && w.Host.Session.Resyncs == 0, "in step before the damage");
        a.Game.Rooms.Remove(a.Game.Rooms.Keys.First());   // the client's copy silently drifts
        var epoch = a.Session.Epoch;
        w.Run(1.2);
        Check(w.Host.Session.Resyncs == 0 && a.Game.Rooms.Count == 3, "one or two mismatches are only logged");
        bool logged = w.Host.Log.Any(l => l.Contains("desync with player " + a.Session.LocalIndex) && l.Contains("rooms"));
        Check(logged, "the difference is logged with its bucket");
        w.Run(6);
        Check(w.Host.Session.Resyncs == 1 && a.Game.Rooms.Count == 4 && a.Session.Epoch > epoch && a.Game.Loads == 2, "after N mismatches the host resyncs that client (epoch " + epoch + " -> " + a.Session.Epoch + ")");
        Check(w.Settled() == "" && b.Game.Loads == 1 && b.Session.Epoch == a.Session.Epoch, "digests agree again, the other client was not reloaded: " + w.Settled());
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        w.Run(2);
        Check(a.Game.Rooms.Count == 5 && w.Settled() == "", "actions work after the resync");
    }

    /// <summary>Live 2026-12-15 (Museum run R): a client out of step again right after its resync was resynced again 6 s later and
    /// died in that load. A resync that did not help holds the next automatic one back, doubling.</summary>
    static void ResyncThatDoesNotHelp()
    {
        var w = new SimWorld("good-wifi", 17);
        w.Host.Game.SpawnPatients = false; w.Host.Game.Frozen = true;
        var a = Join(w, "A");
        for (int i = 0; i < 3; i++) a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        w.Run(4);
        Check(w.Settled() == "" && w.Host.Session.Resyncs == 0, "repeat: in step before the damage");
        a.Game.Loaded = () => a.Game.Rooms.Remove(a.Game.Rooms.Keys.First());   // every load leaves this copy one room short
        a.Game.Rooms.Remove(a.Game.Rooms.Keys.First());
        w.Run(8);
        Check(w.Host.Session.Resyncs == 1, "repeat: the first resync happens (" + w.Host.Session.Resyncs + ")");
        w.Run(15);
        Check(w.Host.Session.Resyncs == 1 && w.Host.Log.Any(l => l.Contains("did not help")), "repeat: the same difference right after the resync holds the next one back (" + w.Host.Session.Resyncs + " resyncs)");
        w.Run(20);
        Check(w.Host.Session.Resyncs == 2, "repeat: after the wait it tries again (" + w.Host.Session.Resyncs + ")");
        w.Run(45);
        Check(w.Host.Session.Resyncs == 2, "repeat: the next wait is longer (" + w.Host.Session.Resyncs + ")");
        a.Game.Loaded = null;
        w.Run(30);
        Check(w.Settled() == "" && w.Host.Session.Resyncs == 3, "repeat: then it tries again, and once a resync helps the copies agree (" + w.Host.Session.Resyncs + " resyncs): " + w.Settled());
    }

    /// <summary>Sweep 17 (S15-2): "slow.*" keys (a level script's objectives, finished courses) differ for seconds as each copy's clock
    /// gets there; only a difference that lasts SlowKeySeconds counts. A load that does not end it mutes the key for the session.</summary>
    static void SlowKeysInSession()
    {
        var w = new SimWorld("good-wifi", 19);
        w.Host.Game.SpawnPatients = false; w.Host.Game.Frozen = true;
        var a = Join(w, "A");
        w.Host.Game.Slow = "obj1"; a.Game.Slow = "obj1";
        w.Run(4);
        Check(w.Host.Session.Resyncs == 0, "slow: in step");
        w.Host.Game.Slow = "obj1,obj2";   // the host's script got there first
        w.Run(10);
        a.Game.Slow = "obj1,obj2";        // the client's 10 s later
        w.Run(30);
        Check(w.Host.Session.Resyncs == 0 && !w.Host.Log.Any(l => l.Contains("desync with player") && l.Contains("slow.")), "slow: a difference shorter than the grace is not a desync");
        w.Host.Game.Slow = "obj1,obj2,obj3";   // the client stays behind for good
        a.Game.Loaded = () => a.Game.Slow = w.Host.Game.Slow;   // a load carries the host's state
        w.Run(25);
        Check(w.Host.Session.Resyncs == 0, "slow: not yet within the grace (" + w.Host.Session.Resyncs + ")");
        w.Run(15);
        Check(w.Host.Session.Resyncs == 1 && a.Game.Slow == w.Host.Game.Slow, "slow: a lasting difference resyncs the client once (" + w.Host.Session.Resyncs + ")");
        w.Run(40);
        Check(w.Host.Session.Resyncs == 1, "slow: and the copies agree after it (" + w.Host.Session.Resyncs + ")");
        // a difference a load does not carry (each player's own data): one resync, then the key is muted and reported
        a.Game.Loaded = null;
        a.Game.Slow = "mine";
        w.Run(45);
        Check(w.Host.Session.Resyncs == 2, "slow: a new lasting difference resyncs again (" + w.Host.Session.Resyncs + ")");
        w.Run(120);
        Check(w.Host.Session.Resyncs == 2, "slow: a load did not end it, so it does not resync again (" + w.Host.Session.Resyncs + ")");
        Check(a.Log.Any(l => l.Contains("slow.test still differs after a resync")), "slow: the client says it once");
        w.Host.Game.Slow = null; a.Game.Slow = null;
        // a new level starts the slow keys over: a key muted in the last level counts again
        var sk = new SlowKeys();
        sk.Counts("slow.k", 0, 30); sk.Counts("slow.k", 31, 30); sk.Loaded(31, 30); sk.Counts("slow.k", 32, 30); sk.Counts("slow.k", 63, 30);
        Check(sk.Muted("slow.k"), "slow: a key a load did not fix is muted");
        sk.NewLevel();
        Check(!sk.Muted("slow.k") && !sk.Counts("slow.k", 100, 30) && sk.Counts("slow.k", 131, 30), "slow: a new level unmutes it and it counts after the grace again");
    }

    static void DropAndRejoin()
    {
        var w = new SimWorld("good-wifi", 13);
        var a = Join(w, "Ann"); var b = Join(w, "Bob"); var c = Join(w, "Cat");
        int bobIndex = b.Session.LocalIndex;
        var left = new List<string>(); w.Host.Session.PlayerLeft += (i, n) => left.Add(n);
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp")); w.Run(2);
        w.Hub.Drop(b.End);
        w.Run(1);
        Check(left.SequenceEqual(new[] { "Bob" }) && b.ClosedWith != null && b.Session.State == ClientState.Closed, "a dropped client is noticed on both ends");
        Check(w.Host.Session.ActivePlayers.Count == 2 && a.Game.LastCursors.Count == 2, "the others carry on with two other players");
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "lab")); c.Game.Local(Act(ActionKind.HireStaff, "kind", "nurse")); w.Run(3);
        Check(a.Game.Rooms.Count == 2 && c.Game.Staff.Count == 1 && b.Game.Rooms.Count == 1, "the game goes on without him");
        // a stranger takes the free slot only when Bob's name is not coming back? No: Bob's slot is kept for Bob while there is a free one.
        var b2 = w.AddClient("Bob");
        b2.Game.InLevelFlag = false;
        w.RunUntil(() => w.Active(b2), 30);
        Check(w.Active(b2) && b2.Session.LocalIndex == bobIndex, "the same name gets the same player index back (" + b2.Session.LocalIndex + ")");
        w.Run(3);
        Check(b2.Game.Rooms.Count == 2 && b2.Game.Staff.Count == 1 && w.Settled() == "", "and the current game: " + w.Settled());
        b2.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp")); w.Run(2);
        Check(w.Host.Game.Rooms.Count == 3 && w.Settled() == "", "the rejoined player's request ids work again");
        // a rejoin with the old connection not yet noticed lost
        var c2 = w.AddClient("Cat");
        w.RunUntil(() => w.Active(c2) && w.Host.Session.ActivePlayers.Count == 3, 30);
        Check(w.Active(c2) && c2.Session.LocalIndex == c.Session.LocalIndex && w.Host.Session.ActivePlayers.Count == 3, "a rejoin that beats the host's notice of the drop replaces the old connection");
        Check(w.Host.Session.Players.Count == 4, "never more than four players");
    }

    static void JoinMidGame()
    {
        var w = new SimWorld("good-wifi", 14, 600 * 1024);
        var a = Join(w, "A");
        for (int i = 0; i < 6; i++) a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        w.Run(15);
        int rooms = w.Host.Game.Rooms.Count;
        Check(rooms == 6 && w.Host.Game.Patients.Count > 0 && w.Host.Game.Day > 10, "the game has run for a while (" + w.Host.Game.Day + " days, " + w.Host.Game.Patients.Count + " patients)");
        // a slow loader: A and the host keep acting while it loads
        var late = w.AddClient("Late", "", g => g.DeferLoads = true);
        w.RunUntil(() => late.Game.PendingLoad != null, 30);
        Check(w.Host.Game.Paused && late.Session.State == ClientState.Loading, "the host pauses for the join");
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "lab"));
        w.Host.Game.Local(Act(ActionKind.HireStaff, "kind", "nurse"));
        w.Host.Session.Decide("patient.spawn", "lobby", -1, System.Text.Encoding.UTF8.GetBytes("9000|1|2|flu"));
        w.Host.Game.Patients[9000] = new FakeHospital.Patient { Id = 9000, X = 1, Y = 2, Illness = "flu" };
        w.Run(2);
        late.Game.CompleteLoad();
        w.Run(3);
        Check(w.Active(late) && !w.Host.Game.Paused, "once it has loaded the game resumes");
        w.Run(4);
        Check(late.Game.Rooms.Count == 7 && late.Game.Staff.Count == 1 && late.Game.Patients.ContainsKey(9000), "actions and decisions made during the load reach it exactly once");
        Check(late.Game.ReplayRefused == 0 && w.Settled() == "", "converged: " + w.Settled());
        // a joiner that never finishes loading is dropped
        var w2 = new SimWorld("none", 15, 0, o => o.LoadTimeoutSeconds = 5);
        var stuck = w2.AddClient("Stuck", "", g => g.DeferLoads = true);
        w2.Run(8);
        Check(w2.Host.Session.LoadingCount == 0 && !w2.Host.Game.Paused && stuck.ClosedWith != null, "a joiner that never loads is dropped and the game resumes");
        // load failure
        var w3 = new SimWorld("none", 16);
        var bad = w3.AddClient("Bad", "", g => g.DeferLoads = true);
        w3.RunUntil(() => bad.Game.PendingLoad != null, 5);
        bad.Game.CompleteLoad(false);
        w3.Run(2);
        Check(bad.Session.State == ClientState.Closed && w3.Host.Session.ActivePlayers.Count == 0 && !w3.Host.Game.Paused, "a failed load leaves the host running");
    }

    static void Cursors()
    {
        var w = new SimWorld("none", 17);
        var a = Join(w, "A"); var b = Join(w, "B");
        a.Game.Cursor = new TwoPointCoop.Core.Coop.PlayerInfo { CursorX = 5, CursorY = 6, CursorZ = 7 };
        w.Host.Game.Cursor = new TwoPointCoop.Core.Coop.PlayerInfo { CursorX = 1, CursorY = 2, CursorZ = 3 };
        w.Run(1);
        var seenByB = b.Game.LastCursors.FirstOrDefault(p => p.Name == "A");
        var seenByHost = w.Host.Game.LastCursors.FirstOrDefault(p => p.Name == "A");
        var host = b.Game.LastCursors.FirstOrDefault(p => p.Index == 0);
        Check(seenByB != null && seenByB.CursorX == 5 && seenByB.CursorZ == 7 && seenByHost != null && seenByHost.CursorY == 6, "a client's cursor reaches the host and the other client");
        Check(host != null && host.Name == "host" && host.CursorX == 1, "the host's cursor reaches the clients");
        Check(b.Game.LastCursors.Count == 2 && w.Host.Game.LastCursors.Count == 2, "each is shown the others, not itself");
    }

    // ------------------------------------------------------------ real TCP

    static void Pump(List<CoopSession> s, List<FakeHospital> g, Func<bool> done, double maxSeconds)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < maxSeconds)
        {
            for (int i = 0; i < s.Count; i++) { g[i].Tick(0.01); s[i].Update(); }
            if (done()) return;
            Thread.Sleep(2);
        }
    }

    static void Tcp()
    {
        var host = new Transport(); host.Listen(12993);
        var clients = new List<Transport>();
        try
        {
            var hg = new FakeHospital("tcp-host", 1) { PadBytes = 1500 * 1024 };
            hg.Rooms[1] = "gp"; hg.NextId = 2;
            var hs = new CoopSession(hg, host, Role.Host, new SessionOptions { Name = "host", Os = "windows" });
            hg.Session = hs;
            var sess = new List<CoopSession> { hs }; var games = new List<FakeHospital> { hg };
            for (int i = 0; i < 3; i++)
            {
                var t = new Transport(); clients.Add(t); t.Connect("127.0.0.1", 12993);
                var cg = new FakeHospital("tcp-c" + i, 50 + i) { InLevelFlag = false };
                var cs = new CoopSession(cg, t, Role.Client, new SessionOptions { Name = "P" + (i + 1), Os = "windows" });
                cg.Session = cs; sess.Add(cs); games.Add(cg);
                if (i == 1) Pump(sess, games, () => false, 0.2);   // staggered connects
            }
            Pump(sess, games, () => sess.Skip(1).All(x => x.State == ClientState.Active) && hs.ActivePlayers.Count == 3, 30);
            Check(sess.Skip(1).All(x => x.State == ClientState.Active) && games.Skip(1).All(g => g.Rooms.Count == 1 && g.Loads == 1), "tcp: three clients join over loopback and load a 1.5 MB save");
            Check(!hg.Paused && hg.PauseLog.Count >= 2 && hg.PauseLog.Count % 2 == 0, "tcp: paused for the joins and resumed");
            games[1].Local(Act(ActionKind.BuildRoom, "kind", "gp"));
            games[2].Local(Act(ActionKind.HireStaff, "kind", "doctor"));
            hg.Local(Act(ActionKind.BuildRoom, "kind", "lab"));
            Pump(sess, games, () => games.All(g => g.Rooms.Count == 3 && g.Staff.Count == 1), 10);
            Check(games.All(g => g.Rooms.Count == 3 && g.Staff.Count == 1), "tcp: actions from three players reach everyone");
            Pump(sess, games, () => false, 3.5);   // let the host decide and the entity frames flow for a while
            // The host is still deciding: its digest is compared with clients that may be one in-flight decision behind.
            // Stop the host's life, then wait for the real condition: every client has applied the host's whole stream.
            hg.Frozen = true;
            Pump(sess, games, () => sess.Skip(1).All(x => x.Seq == hs.Seq) && games.Skip(1).All(g => g.DigestText() == hg.DigestText()), 10);
            string diff = string.Join(",", games.Skip(1).Where(g => g.DigestText() != hg.DigestText()).Select(g => g.Name).ToArray());
            Check(diff == "" && hg.Patients.Count > 0 && games.Skip(1).All(g => g.Patients.Count == hg.Patients.Count), "tcp: decisions and entities keep the patients in step (" + hg.Patients.Count + " patients)" + diff);
            var fifth = new Transport(); clients.Add(fifth); fifth.Connect("127.0.0.1", 12993);
            var fg = new FakeHospital("fifth", 9) { InLevelFlag = false };
            string rej = null;
            var fs = new CoopSession(fg, fifth, Role.Client, new SessionOptions { Name = "P5", Os = "windows" });
            fs.Rejected += r => rej = r;
            sess.Add(fs); games.Add(fg);
            Pump(sess, games, () => rej != null, 10);
            Check(rej != null && rej.Contains("full"), "tcp: a fifth player is refused: " + Trunc(rej));
            foreach (var s in sess.Skip(1)) s.Dispose();
            hs.Dispose();
            Thread.Sleep(50);
        }
        finally
        {
            host.Dispose(); foreach (var c in clients) c.Dispose();
        }
    }

    // ------------------------------------------------------------ fuzz

    static void Fuzz(string profile, int seed, int players, double seconds)
    {
        var w = new SimWorld(profile, seed, 20 * 1024);
        var rng = new Random(seed * 1000 + 3);
        var kinds = new[] { ActionKind.BuildRoom, ActionKind.PlaceItem, ActionKind.SellItem, ActionKind.HireStaff, ActionKind.FireStaff, ActionKind.DeleteRoom, ActionKind.SetPrice, ActionKind.TakeLoan, ActionKind.RepayLoan, ActionKind.SetPause, ActionKind.SetSpeed };
        w.Host.Game.Money = 30000;
        for (int i = 0; i < players - 1; i++) w.AddClient("F" + i, "", null, null);
        var late = (SimWorld.Member)null;
        double lateAt = seconds * 0.4, dropAt = seconds * 0.6; bool dropped = false;
        int sent = 0;
        while (w.Hub.Now < seconds)
        {
            w.Step();
            if (late == null && w.Hub.Now > lateAt) { }
            if (!dropped && w.Hub.Now > dropAt && w.Clients.Count > 1 && w.Active(w.Clients[1])) { w.Hub.Drop(w.Clients[1].End); dropped = true; }
            if (dropped && late == null && w.Hub.Now > dropAt + 4) late = w.AddClient("F1");
            if (rng.NextDouble() < 0.5)
            {
                var m = rng.Next(w.Clients.Count + 1);
                var who = m == 0 ? w.Host : w.Clients[m - 1];
                if (who.Session.State != ClientState.Active) continue;
                var k = kinds[rng.Next(kinds.Length)];
                var a = new PlayerAction { Kind = k };
                var g = who.Game;
                switch (k)
                {
                    case ActionKind.BuildRoom: a.Args["kind"] = "r" + rng.Next(4); break;
                    case ActionKind.PlaceItem: a.Args["room"] = PickKey(w.Host.Game.Rooms.Keys, rng); a.Args["kind"] = "i" + rng.Next(3); break;
                    case ActionKind.SellItem: a.Args["id"] = PickKey(w.Host.Game.Items.Keys, rng); break;
                    case ActionKind.HireStaff: a.Args["kind"] = "s" + rng.Next(3); break;
                    case ActionKind.FireStaff: a.Args["id"] = PickKey(w.Host.Game.Staff.Keys, rng); break;
                    case ActionKind.DeleteRoom: a.Args["id"] = PickKey(w.Host.Game.Rooms.Keys, rng); break;
                    case ActionKind.SetPrice: a.Args["illness"] = "ill" + rng.Next(4); a.Args["price"] = rng.Next(0, 10200).ToString(); break;
                    case ActionKind.SetPause: a.Args["paused"] = rng.Next(4) == 0 ? "1" : "0"; break;
                    case ActionKind.SetSpeed: a.Args["speed"] = rng.Next(0, 5).ToString(); break;
                }
                g.Local(a); sent++;
            }
        }
        // stop, let everything land
        w.Host.Session.RequestPause(false);
        w.Run(0.5);
        w.Host.Game.SpawnPatients = false; w.Host.Game.Frozen = true;
        bool settled = w.RunUntil(() => w.Clients.All(c => w.Active(c)) && w.Settled() == "", 25);
        w.Run(2);
        string diff = w.Settled();
        var active = w.Clients.Count(c => w.Active(c));
        Check(sent > 100 && diff == "" && active == players - 1, "fuzz " + profile + " seed " + seed + ": " + sent + " random actions from " + players + " players, " + w.Host.Game.Rooms.Count + " rooms, " + w.Host.Game.Patients.Count + " patients, " + w.Host.Session.Seq + " stream numbers, " + w.Host.Session.Resyncs + " resyncs, all copies converge (" + diff + ")");
        Check(w.Clients.All(c => c.Game.ReplayRefused == 0 && c.Game.Orphans == 0) && w.Host.Game.Orphans == 0, "fuzz " + profile + ": no replay was refused, no decision orphaned");
        if (diff != "" || active != players - 1) foreach (var l in w.Host.Log.Where(x => x.Contains("desync") || x.Contains("threw")).Take(10)) Console.WriteLine("     " + l);
    }

    static string PickKey(IEnumerable<int> keys, Random rng)
    {
        var l = keys.ToList();
        return l.Count == 0 || rng.Next(10) == 0 ? "424242" : l[rng.Next(l.Count)].ToString();
    }
}
