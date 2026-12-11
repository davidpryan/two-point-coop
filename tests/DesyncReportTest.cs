using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;

/// <summary>"Report a desync": bundle naming, summary, digest diff, log tail, and the report request over a simulated session.</summary>
static class DesyncReportTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[desyncreport] " + what); if (!ok) failed++; }

    public static int Run()
    {
        string folder = TestTemp.New("desyncreport");
        try { Naming(); Diff(); Bundle(folder); Session(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        finally { try { Directory.Delete(folder, true); } catch (Exception) { } }
        Console.WriteLine(failed == 0 ? "DESYNCREPORT PASSED" : "DESYNCREPORT: " + failed + " FAILED");
        return failed;
    }

    static void Naming()
    {
        Check(DesyncReport.NewId(new DateTime(2026, 12, 11, 14, 30, 5)) == "20261211-143005", "id is the timestamp");
        Check(DesyncReport.CleanId("20261211-143005") == "20261211-143005" && DesyncReport.CleanId("../x") == "" && DesyncReport.CleanId("a b") == "" && DesyncReport.CleanId(new string('1', 40)) == "" && DesyncReport.CleanId(null) == "", "ids from the network: safe characters only");
        Check(DesyncReport.SafeName("Dr. Who/..\\x") == "Dr__Who____x" && DesyncReport.SafeName("") == "player" && DesyncReport.SafeName(new string('a', 50)).Length == 20, "player names are folder safe");
        Check(DesyncReport.FolderName("20261211-143005", "Ann") == "20261211-143005-Ann", "folder name");
    }

    static void Diff()
    {
        var a = new Dictionary<string, string> { { "money", "5" }, { "rooms", "3" }, { "only.here", "1" } };
        var b = new Dictionary<string, string> { { "money", "5" }, { "rooms", "4" }, { "only.there", "2" } };
        var d = DesyncReport.DigestDiff(a, b);
        Check(d.Count == 3 && d[0] == "only.here: here=1 other=(missing)" && d[1] == "only.there: here=(missing) other=2" && d[2] == "rooms: here=3 other=4", "digest diff lists only differing keys, sorted");
        Check(DesyncReport.DigestDiff(a, a).Count == 0, "equal digests: no diff");
        Check(DesyncReport.DigestText(a) == "money=5\nonly.here=1\nrooms=3\n", "digest text sorted key=value");
    }

    static void Bundle(string folder)
    {
        string log = Path.Combine(folder, "probe.log"); Directory.CreateDirectory(folder);
        File.WriteAllText(log, string.Join("\n", Enumerable.Range(1, 1000).Select(i => "line " + i).ToArray()) + "\n");
        string tail = DesyncReport.Tail(log, 5);
        Check(tail == "line 996\nline 997\nline 998\nline 999\nline 1000\n", "log tail is the last lines");
        Check(DesyncReport.Tail(Path.Combine(folder, "none.log"), 5) == "", "missing log: empty tail");
        var f = new DesyncReport.Facts { ReportId = "20261211-143005", Name = "Ann", Role = "Client", ModVersion = "0.12.1", GameVersion = "1.30.0", AskedBy = "Bob", Date = new DateTime(2026, 12, 11, 14, 30, 5) };
        f.Players = new[] { "Bob", "Ann" }; f.ResyncReasons = new[] { "asking for a resync: manual" }; f.MismatchKeys = new[] { "world.itemhash" };
        string s = DesyncReport.Summary(f);
        Check(s.Contains("Report id: 20261211-143005") && s.Contains("Mod version: 0.12.1") && s.Contains("Game version: 1.30.0") && s.Contains("This copy: Ann (Client)") && s.Contains("Players: Bob, Ann") && s.Contains("  asking for a resync: manual") && s.Contains("  world.itemhash"), "summary has the facts");
        string root = Path.Combine(folder, "CoopReports");
        string dir = DesyncReport.Write(root, f, log, new Dictionary<string, string> { { "money", "5" } }, new Dictionary<string, string> { { "money", "6" } });
        Check(dir == Path.Combine(root, "20261211-143005-Ann") && File.Exists(Path.Combine(dir, "summary.txt")) && File.Exists(Path.Combine(dir, "digest.txt")) && File.ReadAllText(Path.Combine(dir, "mod-log-tail.txt")).Contains("line 1000") && File.ReadAllText(Path.Combine(dir, "digest-diff.txt")).Contains("money: here=5 other=6"), "bundle files written under the reports root");
        f.ReportId = "../evil";
        Check(DesyncReport.Write(root, f, log, null, null) == null && !Directory.Exists(Path.Combine(folder, "evil")), "a bad id writes nothing");
    }

    static void Session()
    {
        var w = new SimWorld("good-wifi", 35);
        var a = w.AddClient("Ann"); var b = w.AddClient("Bob");
        w.RunUntil(() => w.Clients.All(x => w.Active(x)) && w.Host.Session.ActivePlayers.Count == 2, 40);
        var got = new Dictionary<string, List<string>> { { "host", new List<string>() }, { "Ann", new List<string>() }, { "Bob", new List<string>() } };
        w.Host.Session.ReportRequested += (id, n) => got["host"].Add(id + "|" + n);
        a.Session.ReportRequested += (id, n) => got["Ann"].Add(id + "|" + n);
        b.Session.ReportRequested += (id, n) => got["Bob"].Add(id + "|" + n);
        Check(a.Session.SendReport("R1"), "client report accepted");
        w.Run(2);
        Check(got["host"].SequenceEqual(new[] { "R1|Ann" }) && got["Bob"].SequenceEqual(new[] { "R1|Ann" }) && got["Ann"].SequenceEqual(new[] { "R1|Ann" }), "every copy gets the same report id");
        w.Host.Session.SendReport("R2");
        w.Run(2);
        Check(got["Bob"].Count == 2 && got["Bob"][1].StartsWith("R2|") && got["Ann"].Count == 2, "host report reaches the clients");
        Check(!a.Session.SendReport("../x") && !a.Session.SendReport(""), "a bad id is not sent");
        for (int i = 0; i < 10; i++) a.Session.SendReport("S" + i);
        w.Run(2);
        Check(got["Bob"].Count <= 4, "report spam is limited by the host (" + got["Bob"].Count + " seen)");
    }
}
