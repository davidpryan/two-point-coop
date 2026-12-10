using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using TwoPointCoop.Core;

/// <summary>Thread "statehash": the save-JSON normalizer, hashes, differences with paths, per-item sums, parts. No ports.</summary>
static class StateHashTest {
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + what); if (!ok) failed++; }

    /// <summary>Rules observed on the Kingmaker mod's saves: a fixture that exercises every rule kind (Drop, DropIn, DropUnder, Unordered).</summary>
    static StateHashRules Rules() {
        var r = new StateHashRules();
        // Observed in the IL: written only by Fact.PreSave (and Dispose), read by PostLoad. Outside a save it holds
        // whatever the last save on that copy left there, so two in-step copies differ. The mod does not call PreSave.
        r.Drop("m_ComponentsData");
        // Observed [JsonProperty] members of UnitEntityData that move all the time or are local: the mod corrects
        // positions itself (snapshots), and these never agree to the last digit between two copies.
        r.Drop("Position", "PreviousPosition", "LastMoveTime", "DesiredOrientation", "m_Orientation", "TimeToNextRoundTick",
               "m_SavedRagdoll", "CachedPerceptionRoll");
        // Observed members; guessed to be per-copy (UI layout, the camera, real time played, local perception rolls).
        r.Drop("UISettings", "m_CameraPos", "RealTime", "LastPerceptionRollRank");
        // Guessed: the inventory slot an item is shown in (the mod copies inventories by content, not by slot), and
        // an item's creation time (items the mod makes on a client are made at the client's game time).
        r.Drop("m_InventorySlotIndex");
        r.DropIn("ItemEntity", "Time");
        // Observed list members whose order is the order things were added on that copy: facts and buffs (the mod
        // adds the host's buffs later on a client), items, entities, perception-rolled locations (a HashSet),
        // stat modifiers.
        r.Unordered("m_Facts", "m_Items", "m_EntityData", "PerceptionRolledLocations", "PersistentModifierList");
        // Observed in game run C (logs/statehash-*.txt): every one of 119 differing area items was a dead kobold whose
        // only difference was State.Prone.Duration, the time it has lain on the ground, which each copy counts on
        // its own (host 3666 s, here 3654 s); and UnitPartWeariness.LastStackTime of the party (fatigue's own clock).
        r.DropUnder("Prone", "Duration");
        r.Drop("LastStackTime");
        // Observed in game run E (reports, area round): the ambient idle cutscenes of the area (CutscenePlayerData) differ only in
        // PlayTime, the seconds each copy has played them (host 10590 s, here 10453 s); every copy counts it from its own load.
        r.DropIn("CutscenePlayerData", "PlayTime");
        // Observed in game run F (reports, area round): every dead kobold the earlier scenarios left differs in State.DeathTime
        // (host ts:103518, here ts:103476): the game time at which each copy applied the death, not part of what happened.
        r.DropUnder("State", "DeathTime");
        return r;
    }

    static string Norm(string json) { return StateHash.NormalizeText(json, Rules()); }
    static string H(string json) { return StateHash.Hash(Norm(json)); }

    /// <summary>As LifeTest.Known: a check an open bug makes fail today prints KNOWN and does not count; once it passes it says so.</summary>
    static void Known(string issue, bool ok, string what) {
        if (ok) Console.WriteLine("ok   " + what + " (" + issue + " now passes: make this a Check)");
        else Console.WriteLine("KNOWN " + issue + ": " + what);
    }

    // game run E: an ambient cutscene's play time is each copy's own
    static void RunE() {
        var r = Rules();
        string host = "{\"$type\":\"Kingmaker.AreaLogic.Cutscenes.CutscenePlayerData, Assembly-CSharp\",\"PlayTime\":10590.46,\"Paused\":false}";
        string here = host.Replace("10590.46", "10453.49");
        Check(StateHash.NormalizeText(host, r) == StateHash.NormalizeText(here, r), "run E: a cutscene's PlayTime is not compared");
        Check(StateHash.NormalizeText(host, r) != StateHash.NormalizeText(here.Replace("\"Paused\":false", "\"Paused\":true"), r), "run E: the rest of the cutscene still is");
        string d1 = "{\"State\":{\"IsDead\":true,\"DeathTime\":\"ts:103518\"}}";
        Check(StateHash.NormalizeText(d1, r) == StateHash.NormalizeText(d1.Replace("103518", "103476"), r), "run F: State.DeathTime is not compared");
        Check(StateHash.NormalizeText(d1, r) != StateHash.NormalizeText(d1.Replace("true", "false"), r), "run F: whether it is dead still is");
        string other = "{\"$type\":\"Kingmaker.Something, Assembly-CSharp\",\"PlayTime\":1.5}";
        Check(StateHash.NormalizeText(other, r) != StateHash.NormalizeText(other.Replace("1.5", "2.5"), r), "run E: a PlayTime elsewhere still counts");
    }

    // game run C: dead units' time lying prone and fatigue's clock are counted by each copy on its own
    static void RunC() {
        var r = Rules();
        string host = "{\"State\":{\"Prone\":{\"Active\":true,\"Duration\":\"01:01:06\"},\"HP\":3},\"m_Parts\":[{\"Key\":\"W\",\"Value\":{\"LastStackTime\":\"00:17:00\",\"Stacks\":1}}]}";
        string here = "{\"State\":{\"Prone\":{\"Active\":true,\"Duration\":\"01:00:54\"},\"HP\":3},\"m_Parts\":[{\"Key\":\"W\",\"Value\":{\"LastStackTime\":\"00:16:00\",\"Stacks\":1}}]}";
        Check(StateHash.NormalizeText(host, r) == StateHash.NormalizeText(here, r), "run C: Prone.Duration and LastStackTime are not compared (" + StateHash.NormalizeText(here, r) + ")");
        string other = here.Replace("\"Active\":true", "\"Active\":false");
        Check(StateHash.NormalizeText(host, r) != StateHash.NormalizeText(other, r), "run C: the rest of Prone still is");
        string dur = "{\"Buff\":{\"Duration\":\"01:01:06\"}}";
        Check(StateHash.NormalizeText(dur, r) != StateHash.NormalizeText(dur.Replace("01:01:06", "02:00:00"), r), "run C: a Duration anywhere else still counts (a buff's)");
    }

    public static int Run() {
        try { Parser(); Normalizer(); SharedObjects(); Differences(); Sums(); Parts(); Cost(); RunC(); RunE(); }
        catch (Exception ex) { Check(false, "statehash: unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "STATEHASH PASSED" : "STATEHASH: " + failed + " FAILED");
        return failed;
    }

    static void Parser()
    {
        string text = "{\"a\":[1,-2.5e3,true,false,null],\"s\":\"q\\\"\\\\\\n\\u00e9/\",\"o\":{}, \"e\" : [ ] }";
        JNode n = StateJson.Parse(text);
        Check(n.Kind == JKind.Object && n.Get("a").Items.Count == 5 && n.Get("s").Text == "q\"\\\né/" && n.Get("o").Keys.Count == 0, "parser: objects, arrays, numbers, escapes, blanks");
        string w = StateJson.Write(n, false);
        Check(StateJson.Write(StateJson.Parse(w), false) == w, "writer: what it writes reads back the same (" + w + ")");
        bool threw = false;
        try { StateJson.Parse("{\"a\":1,}"); } catch (FormatException) { threw = true; }
        Check(threw, "parser: broken JSON is refused with a FormatException");
        threw = false;
        try { StateJson.Parse("{\"a\":1} x"); } catch (FormatException) { threw = true; }
        Check(threw, "parser: text after the value is refused");
        // #68 candidate 4: bare NaN and Infinity (Newtonsoft with FloatFormatHandling.Symbol) read as numbers; so should -Infinity
        JNode sym = StateJson.Parse("{\"a\":[NaN,Infinity]}");
        Check(sym.Get("a").Items.Count == 2 && sym.Get("a").Items[0].Text == "NaN" && sym.Get("a").Items[1].Text == "Infinity", "parser: bare NaN and Infinity read as numbers");
        string neg = null;
        try { JNode n2 = StateJson.Parse("{\"a\":[-Infinity,1]}"); neg = n2.Get("a").Items.Count == 2 ? n2.Get("a").Items[0].Text : null; } catch (FormatException) { }
        Check(neg == "-Infinity", "parser: a bare -Infinity reads as a number, #333 (" + (neg ?? "refused") + ")");
    }

    static void Normalizer()
    {
        // key order does not matter
        Check(H("{\"b\":1,\"a\":{\"y\":2,\"x\":3}}") == H("{\"a\":{\"x\":3,\"y\":2},\"b\":1}"), "reordered object keys give the same hash");
        Check(H("{\"a\":1}") != H("{\"a\":2}"), "a changed value gives another hash");

        // drops (observed volatile members of the game's types)
        string a = "{\"UniqueId\":\"u1\",\"Position\":{\"x\":1.25,\"y\":0,\"z\":3.5},\"m_Orientation\":90.5,\"LastMoveTime\":\"00:01:02\",\"m_ComponentsData\":[{\"x\":1}],\"Descriptor\":{\"m_Damage\":3,\"UISettings\":{\"slot\":1}}}";
        string b = "{\"UniqueId\":\"u1\",\"Position\":{\"x\":9,\"y\":9,\"z\":9},\"m_Orientation\":12,\"LastMoveTime\":\"03:00:00\",\"Descriptor\":{\"UISettings\":{\"slot\":7},\"m_Damage\":3}}";
        Check(H(a) == H(b), "positions, orientation, move time, components data (PreSave only) and UI settings are dropped");
        Check(H(a) != H(b.Replace("\"m_Damage\":3", "\"m_Damage\":4")), "but damage taken still counts");
        string n = Norm(a);
        Check(!n.Contains("Position") && !n.Contains("m_ComponentsData") && n.Contains("m_Damage"), "the canonical text has no dropped keys (" + n + ")");

        // typed drop: an item's creation time only inside ItemEntity objects
        Check(H("{\"$type\":\"Kingmaker.Items.ItemEntityWeapon, Assembly-CSharp\",\"Time\":\"00:00:10\",\"m_Count\":1}") == H("{\"$type\":\"Kingmaker.Items.ItemEntityWeapon, Assembly-CSharp\",\"Time\":\"05:00:00\",\"m_Count\":1}")
            && H("{\"$type\":\"Kingmaker.Other, Assembly-CSharp\",\"Time\":\"00:00:10\"}") != H("{\"$type\":\"Kingmaker.Other, Assembly-CSharp\",\"Time\":\"05:00:00\"}"),
            "an item's Time is dropped only in ItemEntity objects");

        // rounding
        Check(H("{\"v\":1.0049}") == H("{\"v\":1.001}") && H("{\"v\":1.0049}") != H("{\"v\":1.02}"), "numbers with a fraction are rounded to 2 decimals");
        Check(Norm("{\"v\":12345678901234}") == "{\"v\":12345678901234}" && Norm("{\"v\":-0.001}") == "{\"v\":0}", "integers stay exact; no -0 (" + Norm("{\"v\":-0.001}") + ")");
        double sec;
        Check(StateHash.TryTimeSpan("1.02:03:04.5000000", out sec) && Math.Abs(sec - (86400 + 7200 + 184.5)) < 1e-6 && StateHash.TryTimeSpan("-00:00:07", out sec) && sec == -7
            && !StateHash.TryTimeSpan("12:30", out sec) && !StateHash.TryTimeSpan("ab:cd:ef", out sec) && !StateHash.TryTimeSpan("2026-11-29", out sec), "TimeSpan text is recognised (and other text is not)");
        Check(H("{\"m_EndTime\":\"00:10:01.2000000\"}") == H("{\"m_EndTime\":\"00:10:02\"}") && H("{\"m_EndTime\":\"00:10:01\"}") != H("{\"m_EndTime\":\"00:10:30\"}"), "game times are rounded to 6 s (one round)");

        // unordered lists and dictionaries
        Check(H("{\"m_Facts\":[{\"Blueprint\":\"b\"},{\"Blueprint\":\"a\"}]}") == H("{\"m_Facts\":[{\"Blueprint\":\"a\"},{\"Blueprint\":\"b\"}]}"), "m_Facts (facts and buffs) is compared as a set");
        Check(H("{\"EventDeck\":[\"b\",\"a\"]}") != H("{\"EventDeck\":[\"a\",\"b\"]}"), "other lists keep their order (a deck's order matters)");
        Check(H("{\"m_UnlockedFlags\":[{\"Key\":\"f2\",\"Value\":1},{\"Key\":\"f1\",\"Value\":0}]}") == H("{\"m_UnlockedFlags\":[{\"Key\":\"f1\",\"Value\":0},{\"Key\":\"f2\",\"Value\":1}]}"),
            "dictionaries written as Key/Value lists are sorted by key");
        Check(H("{\"m_Items\":{\"$type\":\"System.Collections.Generic.List`1[[Kingmaker.Items.ItemEntity, Assembly-CSharp]], mscorlib\",\"$values\":[2,1]}}") == H("{\"m_Items\":{\"$type\":\"System.Collections.Generic.List`1[[Kingmaker.Items.ItemEntity, Assembly-CSharp]], mscorlib\",\"$values\":[1,2]}}"),
            "a wrapped collection ($type/$values) under an unordered key is sorted too");
        string shortType = Norm("{\"$type\":\"System.Collections.Generic.List`1[[Kingmaker.Items.ItemEntity, Assembly-CSharp, Version=0.0.0.0]], mscorlib\"}");
        Check(shortType == "{\"$type\":\"System.Collections.Generic.List`1[[Kingmaker.Items.ItemEntity]]\"}", "type names lose their assembly parts (" + shortType + ")");

        // references: Newtonsoft's $id counter is not compared; $ref names its target
        string r1 = "{\"$id\":\"1\",\"UniqueId\":\"u1\",\"Descriptor\":{\"$id\":\"2\",\"Unit\":{\"$ref\":\"1\"}}}";
        string r2 = "{\"$id\":\"7\",\"UniqueId\":\"u1\",\"Descriptor\":{\"$id\":\"9\",\"Unit\":{\"$ref\":\"7\"}}}";
        Check(H(r1) == H(r2) && Norm(r1).Contains("\"Unit\":\"#ref:u1\"") && !Norm(r1).Contains("$id"), "$id numbers are dropped and a $ref becomes its target's UniqueId (" + Norm(r1) + ")");
        Check(Norm("{\"a\":{\"$id\":\"3\",\"Blueprint\":\"bp9\"},\"b\":{\"$ref\":\"3\"}}").Contains("\"b\":\"#ref:bp:bp9\"") && Norm("{\"b\":{\"$ref\":\"99\"}}").Contains("#ref:?"), "a $ref to a fact names its blueprint; an unknown target is '#ref:?'");

        // ids: a client's own id for a unit becomes the host's id
        var rules = Rules();
        rules.IdMap["local-7"] = "host-7";
        string withLocal = StateHash.NormalizeText("{\"Master\":{\"m_UniqueId\":\"local-7\"},\"x\":{\"$id\":\"1\",\"UniqueId\":\"local-7\"},\"y\":{\"$ref\":\"1\"}}", rules);
        string withHost = StateHash.NormalizeText("{\"Master\":{\"m_UniqueId\":\"host-7\"},\"x\":{\"$id\":\"4\",\"UniqueId\":\"host-7\"},\"y\":{\"$ref\":\"4\"}}", Rules());
        Check(withLocal == withHost, "the id map turns a client's own unit ids into the host's (values and references)");

        // the input is not changed, and normalizing twice changes nothing
        JNode raw = StateJson.Parse(a);
        string before = StateJson.Write(raw, false);
        StateHash.Normalize(raw, Rules());
        Check(StateJson.Write(raw, false) == before && Norm(Norm(a)) == Norm(a), "normalizing leaves its input alone and is idempotent");
        Check(StateHash.Hash("abc") == StateHash.Hash("abc") && StateHash.Hash("abc").Length == 16 && StateHash.Hash("abc") != StateHash.Hash("abd") && StateHash.Hash("") == "cbf29ce484222325",
            "the hash is 16 hex digits, stable (FNV-1a 64; empty text = offset basis)");
    }

    // Issue #7: with PreserveReferencesHandling an object met twice is written in full where it is met first and as
    // {"$ref"} after that. Two copies that meet it in another order must still give the same hash.
    static void SharedObjects()
    {
        string first = "{\"$id\":\"1\",\"UniqueId\":\"u1\",\"Mods\":[{\"$id\":\"2\",\"Source\":{\"$id\":\"3\",\"Blueprint\":\"buffX\",\"Rank\":2,\"Owner\":{\"$ref\":\"1\"}}}],\"Buffs\":{\"$id\":\"4\",\"m_Facts\":[{\"$ref\":\"3\"}]}}";
        string later = "{\"$id\":\"1\",\"UniqueId\":\"u1\",\"Buffs\":{\"$id\":\"2\",\"m_Facts\":[{\"$id\":\"3\",\"Rank\":2,\"Blueprint\":\"buffX\",\"Owner\":{\"$ref\":\"1\"}}]},\"Mods\":[{\"$id\":\"4\",\"Source\":{\"$ref\":\"3\"}}]}";
        Check(H(first) == H(later), "an object written in full at another place (and as $ref at the first) gives the same hash (" + Norm(first) + ")");
        var old = Rules();
        old.HoistShared = false;
        Check(StateHash.NormalizeText(first, old) != StateHash.NormalizeText(later, old), "without hoisting the two orders differ (the problem #7 describes)");
        string n = Norm(first);
        Check(n.Contains("\"Source\":\"#ref:bp:buffX\"") && n.Contains("\"m_Facts\":[\"#ref:bp:buffX\"]") && n.Contains("\"#shared\":{\"#ref:bp:buffX\":{\"Blueprint\":\"buffX\",\"Owner\":\"#ref:u1\",\"Rank\":2}}"),
            "both places name the object; its content is written once under #shared, a reference to the root is its label");
        List<string> d = StateHash.DiffText(Norm(first), Norm(later.Replace("\"Rank\":2", "\"Rank\":3")));
        Check(d.Count == 1 && d[0] == "#shared.#ref:bp:buffX.Rank: host=2 here=3", "a change inside a shared object is still found, once, with its path (" + string.Join(" | ", d.ToArray()) + ")");

        // the only kept place is a $ref, the full object sits in a dropped member (PreSave-only data): content goes in place
        string inDropped = "{\"m_ComponentsData\":[{\"$id\":\"2\",\"Blueprint\":\"b\",\"V\":1}],\"Source\":{\"$ref\":\"2\"}}";
        string inPlace = "{\"Source\":{\"$id\":\"5\",\"Blueprint\":\"b\",\"V\":1},\"m_ComponentsData\":[{\"$ref\":\"5\"}]}";
        Check(H(inDropped) == H(inPlace) && Norm(inPlace) == "{\"Source\":{\"Blueprint\":\"b\",\"V\":1}}", "a place inside a dropped member does not count: the object stays in place (" + Norm(inDropped) + ")");
        Check(Norm("{\"a\":{\"$id\":\"1\",\"Blueprint\":\"b\",\"V\":1}}") == "{\"a\":{\"Blueprint\":\"b\",\"V\":1}}", "an object at one place is not moved");

        // two different objects with the same label (two instances of one buff), met in either order
        string two1 = "{\"x\":[{\"$id\":\"1\",\"Blueprint\":\"b\",\"Rank\":1},{\"$id\":\"2\",\"Blueprint\":\"b\",\"Rank\":5}],\"y\":[{\"$ref\":\"1\"},{\"$ref\":\"2\"}]}";
        string two2 = "{\"y\":[{\"$id\":\"7\",\"Blueprint\":\"b\",\"Rank\":5},{\"$id\":\"8\",\"Blueprint\":\"b\",\"Rank\":1}],\"x\":[{\"$ref\":\"8\"},{\"$ref\":\"7\"}]}";
        Check(H(two1) == H(two2) && H(two1) != H(two1.Replace("\"Rank\":5", "\"Rank\":4")), "objects sharing a label are kept as a sorted list under it; a changed one still counts");

        // cycles: two objects pointing at each other, an object pointing at itself; a root that is a list
        string cyc1 = "[{\"$id\":\"1\",\"UniqueId\":\"a\",\"Other\":{\"$id\":\"2\",\"UniqueId\":\"b\",\"Other\":{\"$ref\":\"1\"},\"Me\":{\"$ref\":\"2\"}}},{\"$ref\":\"2\"}]";
        string cyc2 = "[{\"$id\":\"1\",\"UniqueId\":\"a\",\"Other\":{\"$ref\":\"2\"}},{\"$id\":\"2\",\"UniqueId\":\"b\",\"Me\":{\"$ref\":\"2\"},\"Other\":{\"$ref\":\"1\"}}]";
        string nc = Norm(cyc1);
        Check(H(cyc1) == H(cyc2) && nc.StartsWith("{\"#root\":[\"#ref:a\",\"#ref:b\"]") && nc.Contains("\"#ref:b\":{\"Me\":\"#ref:b\",\"Other\":\"#ref:a\",\"UniqueId\":\"b\"}"),
            "cycles end at labels, a list root is wrapped, the order of meeting does not matter (" + nc + ")");
        Check(Norm(Norm(first)) == Norm(first), "normalizing the normalized text again changes nothing");
    }

    static void Differences()
    {
        string host = Norm("{\"Descriptor\":{\"Stats\":{\"HitPoints\":{\"m_BaseValue\":20}},\"m_Damage\":3},\"Chapter\":2}");
        string here = Norm("{\"Chapter\":2,\"Descriptor\":{\"m_Damage\":5,\"Stats\":{\"HitPoints\":{\"m_BaseValue\":20}}}}");
        List<string> d = StateHash.DiffText(host, here);
        Check(d.Count == 1 && d[0] == "Descriptor.m_Damage: host=3 here=5", "one changed value is reported with its JSON path (" + string.Join(" | ", d.ToArray()) + ")");
        Check(StateHash.DiffText(host, host).Count == 0, "the same text: no differences");

        string h2 = Norm("{\"m_Facts\":[{\"Blueprint\":\"a\",\"Rank\":1},{\"Blueprint\":\"b\",\"Rank\":1}],\"list\":[1,2]}");
        string m2 = Norm("{\"m_Facts\":[{\"Blueprint\":\"c\",\"Rank\":1},{\"Rank\":2,\"Blueprint\":\"a\"}],\"list\":[1,2,3],\"extra\":true}");
        d = StateHash.DiffText(h2, m2);
        Check(d.Contains("m_Facts[Blueprint=a].Rank: host=1 here=2") && d.Contains("m_Facts[Blueprint=b]: only on the host ({\"Blueprint\":\"b\",\"Rank\":1})")
            && d.Contains("m_Facts[Blueprint=c]: only here ({\"Blueprint\":\"c\",\"Rank\":1})") && d.Contains("list[2]: only here (3)") && d.Contains("extra: only here (true)") && d.Count == 5,
            "facts are matched by blueprint, lists by position, missing keys named (" + string.Join(" | ", d.ToArray()) + ")");

        var big = new StringBuilder("{");
        for (int i = 0; i < 80; i++) big.Append(i > 0 ? "," : "").Append("\"k" + i + "\":" + i);
        string bigHost = Norm(big.Append("}").ToString());
        d = StateHash.DiffText(bigHost, Norm("{}"), 10);
        Check(d.Count == 11 && d[10] == "... 70 more", "at most the asked number of lines, then '... N more' (" + d[10] + ")");
        string longValue = new string('x', 200);
        d = StateHash.DiffText(Norm("{\"s\":\"" + longValue + "\"}"), Norm("{\"s\":\"y\"}"));
        Check(d.Count == 1 && d[0].Length < 200 && d[0].Contains("..."), "long values are shortened in the lines");
    }

    static void Sums()
    {
        var host = new Dictionary<string, string> { { "quests", "1" }, { "flags", "2" }, { "kingdom", "3" }, { "u-host-only", "4" } };
        var here = new Dictionary<string, string> { { "flags", "2" }, { "quests", "9" }, { "kingdom", "3" }, { "u-here-only", "5" } };
        string text = StateHash.FormatSums(host);
        Check(text == "flags=2\nkingdom=3\nquests=1\nu-host-only=4" && StateHash.ParseSums(text).Count == 4 && StateHash.ParseSums(text)["quests"] == "1", "per-item sums are sorted lines that read back the same");
        StateHashComparison c = StateHash.Compare(host, here);
        Check(c.Same.SequenceEqual(new[] { "flags", "kingdom" }) && c.Differ.SequenceEqual(new[] { "quests" }) && c.OnlyHost.SequenceEqual(new[] { "u-host-only" }) && c.OnlyHere.SequenceEqual(new[] { "u-here-only" }) && !c.InStep,
            "the comparison names items that differ and items only one copy has (" + c.Summary() + ")");
        Check(StateHash.Compare(host, host).InStep && StateHash.Compare(host, host).Summary() == "in step (4 items)", "the same sums: in step");
        Check(StateHash.SectionHash(host) == StateHash.SectionHash(new Dictionary<string, string>(host.Reverse().ToDictionary(kv => kv.Key, kv => kv.Value))), "a section hash does not depend on item order");
        Check(StateHash.ParseSums("a=b=c\nbroken\n=x").Count == 1 && StateHash.ParseSums("a=b=c")["a=b"] == "c", "a sums line splits at its last '='; broken lines are skipped");
    }

    static void Parts()
    {
        string text = new string('a', 250) + "é" + new string('b', 99);
        List<string> parts = StateHash.Chunk(text, 100);
        Check(parts.Count == 4 && string.Concat(parts.ToArray()) == text && StateHash.Chunk("", 100).Count == 1, "a long text is cut into parts of at most the given size");
        var asm = new StateHashChunks();
        Check(asm.Add("k", 2, 4, parts[2], 0) == null && asm.Add("k", 0, 4, parts[0], 0) == null && asm.Add("k", 0, 4, parts[0], 0) == null && asm.Add("k", 3, 4, parts[3], 0) == null, "parts in any order (and repeated) wait for the rest");
        Check(asm.Add("k", 1, 4, parts[1], 1) == text && asm.Waiting == 0, "the last part gives the whole text back");
        Check(asm.Add("x", 5, 4, "?", 0) == null && asm.Add("y", 0, 2, "half", 0) == null && asm.Waiting == 1 && asm.Expire(100, 30) == 1 && asm.Waiting == 0, "parts that do not fit are ignored; half-sent texts expire");
    }

    static void Cost()
    {
        // Rough cost of the game-free half on this machine (Mono, not Unity's): a synthetic unit-like JSON of about 2 MB.
        var b = new StringBuilder("{\"$id\":\"1\",\"m_EntityData\":[");
        int id = 2;
        for (int u = 0; u < 110; u++)
        {
            if (u > 0) b.Append(',');
            b.Append("{\"$id\":\"" + (id++) + "\",\"UniqueId\":\"unit-" + u + "\",\"Position\":{\"x\":1.5,\"y\":2.25,\"z\":3.125},\"Descriptor\":{\"$id\":\"" + (id++) + "\",\"m_Damage\":" + u + ",\"Buffs\":{\"m_Facts\":[");
            for (int f = 0; f < 120; f++)
                b.Append(f > 0 ? "," : "").Append("{\"$id\":\"" + (id++) + "\",\"Blueprint\":\"bp" + f + "\",\"m_EndTime\":\"00:10:" + (f % 60).ToString("00") + ".1234567\",\"Active\":true,\"m_ComponentsData\":[{\"Data\":{\"Count\":3}}],\"Rank\":" + (f % 3) + ",\"Owner\":{\"$ref\":\"" + (id - 1 - f) + "\"}}");
            b.Append("]}}}");
        }
        b.Append("]}");
        string json = b.ToString();
        var sw = Stopwatch.StartNew();
        string canon = Norm(json);
        string hash = StateHash.Hash(canon);
        sw.Stop();
        Console.WriteLine("info statehash: normalize+hash of " + (json.Length / 1024) + " KB of JSON took " + sw.ElapsedMilliseconds + " ms here (canonical " + (canon.Length / 1024) + " KB)");
        Check(hash.Length == 16 && sw.ElapsedMilliseconds < 20000, "a section of " + (json.Length / 1024) + " KB is normalized and hashed (" + sw.ElapsedMilliseconds + " ms on this machine)");
    }
}
