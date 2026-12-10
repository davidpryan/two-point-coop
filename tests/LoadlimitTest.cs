using System;
using System.IO;
using System.Linq;
using TwoPointCoop.Core;

/// <summary>Issue #397 (switch "loadscale"): the loading limits scale with the loads measured on the slower copy. TCP port 12990.</summary>
static class LoadlimitTest {
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[loadlimit] " + what); if (!ok) failed++; }

    public static int Run() {
        try { Rule(); Keep(); FileText(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "LOADLIMIT PASSED" : "LOADLIMIT: " + failed + " FAILED");
        return failed;
    }

    static void Rule()
    {
        Check(Loadlimit.Of(300, 0) == 300, "nothing measured: the fixed limit");
        Check(Loadlimit.Of(300, 28) == 300, "short loads (28 s): never shorter than the fixed limit");
        Check(Loadlimit.Of(300, 200) == 400, "a 200 s load: twice that (400 s)");
        Check(Loadlimit.Of(240, 927) == Loadlimit.Ceiling, "a 927 s load: the ceiling (" + Loadlimit.Of(240, 927) + ")");
        Check(Loadlimit.Of(2000, 927) == 2000, "a floor above the ceiling keeps its floor");
        Check(Loadlimit.Of(300, double.NaN) == 300, "NaN: the fixed limit");
        var l = new Loadlimit();
        l.NotePeer(250);
        Check(l.Scale(300) == 500 && l.Longest == 250 && l.OwnLongest == 0, "the other side's load counts (the slower copy's)");
        l.NoteOwn(100); l.NotePeer(50);
        Check(l.Longest == 250, "the longer of the two counts; a smaller peer number does not lower it");
        l.Enabled = () => false;
        Check(l.Scale(300) == 300, "switch off: the fixed limit");
        l.Enabled = () => true; l.ForgetPeer();
        Check(l.Scale(300) == 300 && l.Longest == 100, "the peer number is forgotten with the session");
        Check(!l.NoteOwn(0.3) && !l.NoteOwn(double.NaN) && !l.NoteOwn(-5), "blips, NaN and negative times are not loads");
        l.NoteOwn(100000);
        Check(l.OwnLongest == Loadlimit.Ceiling, "a load longer than the ceiling (a computer that slept) counts as the ceiling");
        Check(Loadlimit.Say(45) == "about 45 s" && Loadlimit.Say(200) == "about 3 min", "the window's wording (" + Loadlimit.Say(200) + ")");
    }

    static void Keep()
    {
        var l = new Loadlimit();
        l.NoteOwn(900);
        for (int i = 0; i < Loadlimit.Keep - 1; i++) l.NoteOwn(40);
        Check(l.OwnLongest == 900, "one slow load counts while it is among the last " + Loadlimit.Keep);
        l.NoteOwn(40);
        Check(l.OwnLongest == 40 && l.Own.Count == Loadlimit.Keep, "and ages out after " + Loadlimit.Keep + " later loads");
    }

    static void FileText()
    {
        var l = new Loadlimit();
        l.NoteOwn(61.25); l.NoteOwn(927);
        var m = new Loadlimit();
        m.Read(l.Write());
        Check(m.Own.Count == 2 && Math.Abs(m.Own[0] - 61.2) < 0.11 && m.Own[1] == 927, "written and read back (" + l.Write().Replace("\n", " ") + ")");
        var n = new Loadlimit();
        n.Read("abc\n\n12\n-4\n"); n.Read(null);
        Check(n.Own.Count == 1 && n.Own[0] == 12, "bad lines skipped, null is nothing");
    }
}
