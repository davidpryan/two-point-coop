using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Net;

/// <summary>Issue #471: at join the host lists everything player 2 must change (game release, mod version, DLC, switches), Mac and Windows.</summary>
static class JoincheckTest {
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[joincheck] " + what); if (!ok) failed++; }

    public static int Run() {
        try { Rule(); Wire(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "JOINCHECK PASSED" : "JOINCHECK: " + failed + " FAILED");
        return failed;
    }

    static JoinFacts F(string game, string mod, string os, string dlcs, string sw)
    {
        return new JoinFacts { Game = game, Mod = mod, Os = os, Dlcs = dlcs == null ? null : dlcs.Split(',').Where(x => x != "").ToList(), Switches = sw };
    }

    static void Rule()
    {
        var mac = F("1.30.0 (macOS 1234)", "0.9.0", "mac", "Pebberley,Bloomsbury", "-");
        var win = F("1.30.0 (Windows 1234)", "0.9.0", "windows", "Pebberley,Bloomsbury", "-");
        Check(JoinCheck.MustChange(mac, win, "P2", false).Count == 0, "a Windows copy of the same release, mod and DLC joining a Mac host: nothing to change");
        string note = JoinCheck.SystemsNote(mac, win, "P2");
        Check(note.Contains("a Mac") && note.Contains("Windows") && note.Contains("the same release"), "the two systems are named, the version endings called the same release (" + note + ")");
        Check(JoinCheck.SystemsNote(mac, mac, "P2") == "" && JoinCheck.SystemsNote(mac, F("1.30.0", "0.9.0", "", null, null), "P2") == "", "same system or unknown: no note");

        var old = F("1.29.0 (Windows)", "0.8.9", "windows", "Bloomsbury", "-");
        var host = F("1.30.0 (macOS)", "0.9.0", "mac", "Pebberley,Bloomsbury", PrecheckSw("pithost"));
        List<string> all = JoinCheck.MustChange(host, old, "P2", false);
        Check(all.Count == 4, "game, mod, one DLC and one switch: four changes (" + all.Count + ": " + string.Join(" | ", all.ToArray()) + ")");
        Check(all[0].StartsWith("the game:") && all[0].Contains("1.30.0") && all[0].Contains("1.29.0") && all[0].Contains("Steam updates it"), "the game release first, with how to update on Windows (" + all[0] + ")");
        Check(all[1].Contains("0.8.9") && all[1].Contains("0.9.0") && all[1].Contains("TwoPointCoop-0.9.0-Windows.zip"), "the mod: the Windows installer of the host's version (" + all[1] + ")");
        Check(all[2].StartsWith("DLC Pebberley: on for the host, off for P2"), "the DLC only the host has (" + all[2] + ")");
        Check(all[3].StartsWith("switch ") && all[3].Contains("pithost") && all[3].Contains("turn it on"), "the both-copies switch on at the host: turn it on (" + all[3] + ")");
        List<string> macJoiner = JoinCheck.MustChange(F("1.30.0", "0.9.0", "windows", "", "-"), F("1.30.0", "0.8.9", "mac", "", "-"), "Ann", false);
        Check(macJoiner.Count == 1 && macJoiner[0].Contains("-Mac.zip") && macJoiner[0].Contains("Install Two Point Co-op.command") && !macJoiner[0].Contains("over the old one") && !macJoiner[0].Contains("TwoPointCoop-0.9.0-Mac"), "a Mac joiner of a Windows host is told to run the Mac installer again, no version in the zip name (" + string.Join(" | ", macJoiner.ToArray()) + ")");
        Check(JoinCheck.MustChange(host, F("1.30.0", "0.8.9", "windows", "Pebberley,Bloomsbury", PrecheckSw("pithost")), "P2", true).Count == 0, "other mod versions allowed: the mod version is not a change");
        Check(JoinCheck.MustChange(host, F("", "0.9.0", "", null, null), "P2", false).Count == 0, "an older build (no game version, DLC or switches sent): nothing guessed");
        List<string> extra = JoinCheck.MustChange(F("1.30.0", "0.9.0", "", "", "-"), F("1.30.0", "0.9.0", "", "Pebberley", "-"), "P2", false);
        Check(extra.Count == 1 && extra[0].Contains("on for P2, off for the host"), "a DLC only player 2 has (" + string.Join(" | ", extra.ToArray()) + ")");
        var many = F("1.30.0", "0.9.0", "", string.Join(",", Enumerable.Range(1, 12).Select(i => "D" + i).ToArray()), "-");
        List<string> capped = JoinCheck.MustChange(many, F("1.30.0", "0.9.0", "", "", "-"), "P2", false);
        Check(capped.Count == JoinCheck.MaxItems + 1 && capped.Last().StartsWith("4 more"), "at most " + JoinCheck.MaxItems + " changes and a count of the rest (" + capped.Last() + ")");
        Check(JoinCheck.ReleaseOf("1.30.0 (Windows 1234)") == "1.30.0" && JoinCheck.ReleaseOf("1.30.0-mac") == "1.30.0" && JoinCheck.ReleaseOf(null) == "", "ReleaseOf cuts the version text at the first space, dash, plus or bracket");
        var sw = JoinCheck.BothCopiesDiffer("a,b", "b,c");
        Check(sw.Count == 2 && sw[0].Key == "a" && sw[0].Value && sw[1].Key == "c" && !sw[1].Value && JoinCheck.BothCopiesDiffer("-", "-").Count == 0 && JoinCheck.BothCopiesDiffer("", "a") == null, "BothCopiesDiffer: the host's extra and missing switches, null when a side did not say");
        string line = JoinCheck.HostLine("P2", all);
        Check(line.StartsWith("To play, P2 must change: 1) the game:") && line.Contains("; 4) switch"), "the host's line numbers them (" + line.Substring(0, Math.Min(80, line.Length)) + "...)");
        Check(JoinCheck.HostLine("P2", new List<string>()) == "" && JoinCheck.JoinerLine(null, false) == "", "nothing to change: no line");
    }

    static string PrecheckSw(string want) { return want; }

    static void Wire()
    {
        string facts = JoinCheck.Encode("windows", "a,b");
        var d = JoinCheck.Decode(facts);
        Check(d["os"] == "windows" && d["sw"] == "a,b", "facts text round trip (" + facts + ")");
        Check(JoinCheck.Decode("os=mac;junk;x=;=y;os=again").Count == 2 && JoinCheck.Decode(null).Count == 0, "bad parts skipped, the first value of a key kept");
        Check(JoinCheck.Encode("a;b=c", null) == "os=abc;sw=", "separators are taken out of values");

        var first = Protocol.Decode(Protocol.Encode(new Message { Type = MsgType.Hello, ProtocolVersion = Protocol.Version, Text = "Ann", HasFingerprint = true, ModVersion = "0.9.0", PlayerKey = "k", JoinFacts = facts }));
        Check(first.JoinFacts == facts && first.RejoinOf == 0 && first.PlayerKey == "k" && first.ModVersion == "0.9.0", "Hello: the facts travel after RejoinOf, a first join still has RejoinOf 0");
        var rejoin = Protocol.Decode(Protocol.Encode(new Message { Type = MsgType.Hello, ProtocolVersion = Protocol.Version, Text = "Ann", HasFingerprint = true, PlayerKey = "k", RejoinOf = 5, JoinFacts = facts }));
        Check(rejoin.JoinFacts == facts && rejoin.RejoinOf == 5, "Hello: a reconnect carries both");
        var none = Protocol.Decode(Protocol.Encode(new Message { Type = MsgType.Hello, ProtocolVersion = Protocol.Version, Text = "Ann", HasFingerprint = true, PlayerKey = "k" }));
        Check(none.JoinFacts == "" && none.RejoinOf == 0, "Hello of an older build (no facts): read as before");
        // what an older reader does: it reads RejoinOf (4 bytes) and stops; the facts behind it are left unread
        byte[] withFacts = Protocol.Encode(new Message { Type = MsgType.Hello, ProtocolVersion = Protocol.Version, Text = "Ann", HasFingerprint = true, PlayerKey = "k", JoinFacts = facts });
        byte[] without = Protocol.Encode(new Message { Type = MsgType.Hello, ProtocolVersion = Protocol.Version, Text = "Ann", HasFingerprint = true, PlayerKey = "k" });
        bool prefix = withFacts.Length > without.Length + 4 && without.Select((b, i) => withFacts[i] == b).All(x => x)
            && BitConverter.ToInt32(withFacts, without.Length) == 0;
        Check(prefix, "the new bytes come after everything an older build writes, starting with RejoinOf 0");
    }
}
