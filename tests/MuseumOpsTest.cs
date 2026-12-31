using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TpmCoop;
using TwoPointCoop.Core.Coop;

/// <summary>Two Point Museum's action table (museum/src/OpTable.cs): every action the mod registers has a permission or is free on
/// purpose, the host's switches hold them back in a real session, and the feed never shows a bare number.</summary>
static class MuseumOpsTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[museumops] " + what); if (!ok) failed++; }

    public static int Run()
    {
        try { Classified(); Categories(); Session(); Words(); Restore(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "MUSEUMOPS PASSED" : "MUSEUMOPS: " + failed + " FAILED");
        return failed;
    }

    // behind no permission, each for a reason: changing this list is a decision, not a way to make the test pass
    static readonly string[] Free =
    {
        "guest.reveal", "visitor.request",      // answers to something the museum asks or shows; no money, building or staff in the host's hands
        "applicant.resync",                              // sent by the mod itself when its applicant list differs
        "awards.claim",                                  // batch 31a: closing the year-end ceremony; the host gives the rewards once
        "cons", "upgrade.done", "reno.area", "reno.drop", "reno.done",   // the host's own progress reports; the host refuses them from a client
    };

    static PlayerAction Op(string op, params string[] kv)
    {
        var a = new PlayerAction { Kind = ActionKind.GameSpecific };
        a.Args["op"] = op;
        for (int i = 0; i + 1 < kv.Length; i += 2) a.Args[kv[i]] = kv[i + 1];
        return a;
    }
    static PlayerAction Act(ActionKind k, params string[] kv) { var a = Op("x", kv); a.Kind = k; a.Args.Remove("op"); return a; }
    static PermCategory Cat(PlayerAction a) { return OpTable.CategoryOf(a, null); }

    static string SrcDir()
    {
        for (string d = Directory.GetCurrentDirectory(); d != null; d = Path.GetDirectoryName(d))
            if (Directory.Exists(Path.Combine(Path.Combine(d, "museum"), "src"))) return Path.Combine(Path.Combine(d, "museum"), "src");
        return null;
    }

    static void Classified()
    {
        string dir = SrcDir();
        Check(dir != null, "museum/src found");
        if (dir == null) return;
        var registered = new HashSet<string>(); var kinds = new HashSet<string>(); int calls = 0, literal = 0;
        foreach (string f in Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories))
        {
            string rel = f.Substring(dir.Length).Replace('\\', '/');
            if (rel.StartsWith("/bin/") || rel.StartsWith("/obj/")) continue;
            string src = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(src, @"ActionRegistry\.OnOp\(\s*(""([^""]+)"")?")) { calls++; if (m.Groups[2].Success) { literal++; registered.Add(m.Groups[2].Value); } }
            foreach (Match m in Regex.Matches(src, @"ActionRegistry\.On\(\s*ActionKind\.(\w+)")) kinds.Add(m.Groups[1].Value);
        }
        Check(registered.Count > 80 && calls == literal, registered.Count + " registered actions read from the source, all with a plain name (" + calls + " calls)");
        var missing = registered.Where(o => !OpTable.Names.Contains(o)).OrderBy(o => o).ToList();
        Check(missing.Count == 0, "every registered action is in OpTable: missing [" + string.Join(", ", missing.ToArray()) + "]");
        var stale = OpTable.Names.Where(o => !registered.Contains(o)).OrderBy(o => o).ToList();
        Check(stale.Count == 0, "OpTable has no action that is not registered: [" + string.Join(", ", stale.ToArray()) + "]");
        var free = OpTable.Names.Where(o => Cat(Op(o)) == PermCategory.None).OrderBy(o => o, StringComparer.Ordinal).ToList();
        Check(free.SequenceEqual(Free.OrderBy(o => o, StringComparer.Ordinal)), "free on purpose, and no others: " + string.Join(", ", free.ToArray()));
        Check(OpTable.IsBackground(Op("applicant.resync")) && OpTable.IsBackground(Op("cons")) && !OpTable.IsBackground(Op("inbox")) && !OpTable.IsBackground(Op("tint")) && !OpTable.IsBackground(new PlayerAction { Kind = ActionKind.PlaceItem }), "what the copies tell each other is not shown as a waiting request");
        var bare = OpTable.Names.Where(o => string.IsNullOrEmpty(OpTable.Label(Op(o)))).ToList();
        Check(bare.Count == 0, "every action has a name for refusals");
        var loose = kinds.Where(k => Permissions.CategoryOf((ActionKind)Enum.Parse(typeof(ActionKind), k)) == PermCategory.None).ToList();
        Check(kinds.Count > 10 && loose.Count == 0, kinds.Count + " standard kinds in use, each behind a permission: loose [" + string.Join(", ", loose.ToArray()) + "]");
    }

    static void Categories()
    {
        Check(Cat(Op("room.move")) == PermCategory.Build && Cat(Op("staff.jobs")) == PermCategory.Staff && Cat(Op("exped.start")) == PermCategory.Finance && Cat(Op("inbox")) == PermCategory.Finance && Cat(Op("staff.payrise")) == Permissions.CategoryOf(ActionKind.SetSalary), "building, staff and money; a pay rise needs what a salary change needs");
        Check(Cat(Op("brand.new")) == PermCategory.All && Cat(Act(ActionKind.GameSpecific)) == PermCategory.All && Cat(null) == PermCategory.All, "an action nobody classified needs every permission");
        Check(Cat(Act(ActionKind.SetPause)) == PermCategory.Speed && Cat(Act(ActionKind.TakeLoan)) == PermCategory.Finance, "standard kinds as in the other games");
        Check(Cat(Op("hire.place")) == PermCategory.Staff && OpTable.CategoryOf(Op("hire.place"), a => true) == PermCategory.None && OpTable.CategoryOf(Op("hire.cancel"), a => false) == PermCategory.Staff
            && OpTable.CategoryOf(Op("staff.jobs"), a => true) == PermCategory.Staff, "a hire the host allowed can be finished after the switch went off, nothing else can");
        Check(Cat(Op("hire.hold")) == PermCategory.Staff && OpTable.CategoryOf(Op("hire.hold"), a => true) == PermCategory.Staff, "hire.hold (host only, batch 31b) is classified and never let through as a finishing hire");
        foreach (var c in Permissions.Each) Check(!string.IsNullOrEmpty(OpTable.DescribeCategory(c)), "words for " + c + ": " + OpTable.DescribeCategory(c));
    }

    static void Session()
    {
        var w = new SimWorld("good-wifi", 57, 0, o => { o.Place = "museum"; o.CategoryOf = a => OpTable.CategoryOf(a, null); o.DescribeCategory = OpTable.DescribeCategory; });
        var c = w.AddClient("Mia");
        w.RunUntil(() => c.Session.State == ClientState.Active && w.Host.Session.ActivePlayers.Contains(c.Session.LocalIndex), 30);
        w.Run(2);
        int me = c.Session.LocalIndex;
        var ops = new Dictionary<PermCategory, string> { { PermCategory.Build, "room.move" }, { PermCategory.Staff, "staff.jobs" }, { PermCategory.Finance, "exped.start" } };
        foreach (var kv in ops)
        {
            w.Host.Session.SetPermissions(me, Permissions.With((int)PermCategory.All, kv.Key, false));
            w.Run(1);
            int refused = c.Refused.Count;
            c.Game.Local(Op(kv.Value)); w.Run(2);
            string why = c.Refused.Count == refused + 1 ? c.Refused.Last() : null;
            Check(why != null && why.Contains(OpTable.DescribeCategory(kv.Key)), Permissions.Label(kv.Key) + " off holds back " + kv.Value + ": " + why);
            refused = c.Refused.Count;
            foreach (var other in ops) if (other.Key != kv.Key) c.Game.Local(Op(other.Value));
            c.Game.Local(Op("applicant.resync")); w.Run(2);
            Check(!c.Refused.Skip(refused).Any(r => r.Contains("has not allowed you")), "and not the others");
        }
        w.Host.Session.SetPermissions(me, (int)PermCategory.All); w.Run(1);
        int before = c.Refused.Count;
        c.Game.Local(Op("room.move")); w.Run(2);
        Check(!c.Refused.Skip(before).Any(r => r.Contains("has not allowed you")), "switched back on");
    }

    static void Words()
    {
        Func<PlayerAction, string> cafe = a => "Cafe", bob = a => "Bob", none = a => null, broken = a => { throw new InvalidOperationException(); };
        Check(OpTable.Describe(Op("room.move"), cafe) == "moved the Cafe" && OpTable.Describe(Op("room.move"), none) == "moved a room" && OpTable.Describe(Op("room.move"), broken) == "moved a room", "with and without a name");
        Check(OpTable.Describe(Op("room.open", "open", "0"), cafe) == "closed the Cafe" && OpTable.Describe(Op("room.open", "open", "1"), none) == "opened a room", "open and close");
        Check(OpTable.Describe(Op("staff.jobs"), bob) == "changed the jobs of Bob" && OpTable.Describe(Op("rename.char"), bob) == "renamed Bob", "people without an article");
        Check(OpTable.Describe(Op("breaks.slider"), none) == null && OpTable.Describe(Op("cons"), none) == null && OpTable.Describe(Op("brand.new"), none) == null, "no line for sliders, reports and unknown actions");
        Check(OpTable.Describe(Act(ActionKind.SetSalary, "silent", "1"), bob) == null && OpTable.Describe(Act(ActionKind.SetSalary), bob) == "changed the salary of Bob", "a salary the mod sets by itself is not news");
        Check(OpTable.Describe(Act(ActionKind.PlaceItem, "def", "18446"), none) == "placed an item" && OpTable.Describe(Act(ActionKind.PlaceItem, "def", "18446"), a => "Bench") == "placed a Bench", "never the item's number");
        Check(OpTable.Describe(Op("room.move"), a => "<size=99>Cafe</size>").IndexOf('<') < 0, "no markup from a name");
        var numbers = new List<string>();
        foreach (string op in OpTable.Names) { string t = OpTable.Describe(Op(op, "def", "18446", "item", "77", "room", "88", "staff", "99"), none); if (t != null && (t.Any(char.IsDigit) || t.Trim() != t || t.Contains("  "))) numbers.Add(t); }
        foreach (ActionKind k in Enum.GetValues(typeof(ActionKind))) { string t = OpTable.Describe(Act(k, "def", "18446", "item", "77", "room", "88"), none); if (t != null && t.Any(char.IsDigit)) numbers.Add(t); }
        Check(numbers.Count == 0, "no line shows an id: " + string.Join("; ", numbers.ToArray()));
        Check(CoopText.RefusedText(Op("exped.start"), "not enough money", OpTable.Label(Op("exped.start"))).Contains("start expedition") && OpTable.Label(Act(ActionKind.TakeLoan)) == null && OpTable.Label(Op("brand.new")) != null, "refusals name the action");
        string f = CoopText.FeedRefusal(Op("exped.start"), Permissions.NotAllowed + OpTable.DescribeCategory(PermCategory.Finance), OpTable.Label(Op("exped.start")));
        Check(f.StartsWith("isn't allowed to change prices") && f.EndsWith("(start expedition refused)"), "the host reads: " + f);
    }

    static void Restore()
    {
        Check(OpTable.NeedsRestore(Op("staff.jobs"), "the host has not allowed you to") && !OpTable.NeedsRestore(Op("room.move"), "no money"), "only what this copy already shows is put back");
        Check(!OpTable.NeedsRestore(Op("staff.jobs"), "the game was reloaded; ask again") && !OpTable.NeedsRestore(Op("staff.jobs"), "not in step with the host") && !OpTable.NeedsRestore(Act(ActionKind.TakeLoan), "x"), "not when a reload is coming anyway");
        Check(new[] { "staff.traincancel", "zone.set", "item.fullrepair" }.All(o => OpTable.NeedsRestore(Op(o), "the host has not allowed you to")), "every change a client makes before asking is put back when refused (batch 31c: one list for the toast and the restore)");
        var drop = Op("char.drop"); drop.Args["zone"] = "-1"; bool plain = OpTable.NeedsRestore(drop, "the host has not allowed you to"); drop.Args["zone"] = "4";
        Check(!plain && OpTable.NeedsRestore(drop, "the host has not allowed you to") && !OpTable.NeedsRestore(Op("inv.cash"), "x"), "no reload for a plain staff drop (the host's positions put it right) or a sold perk (a reload cannot)");
    }
}
