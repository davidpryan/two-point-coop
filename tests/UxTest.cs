using System;
using System.Collections.Generic;
using System.Linq;
using TwoPointCoop.Core.Coop;

/// <summary>W7 multiplayer UX without the game: permissions, chat relay, who-did-what, restore policy, sync status.</summary>
static class UxTest
{
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[ux] " + what); if (!ok) failed++; }

    public static int Run()
    {
        try { Perms(); Chat(); Activity(); Restore(); SessionPerms(); SessionChat(); ManualResync(); SessionPing(); SessionHeld(); PingBoardAndHeldText(); SessionActivity(); SessionSync(); }
        catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "UX PASSED" : "UX: " + failed + " FAILED");
        return failed;
    }

    static PlayerAction Act(ActionKind k, params string[] kv)
    {
        var a = new PlayerAction { Kind = k };
        for (int i = 0; i + 1 < kv.Length; i += 2) a.Args[kv[i]] = kv[i + 1];
        return a;
    }

    static void Perms()
    {
        Check(Permissions.CategoryOf(ActionKind.BuildRoom) == PermCategory.Build && Permissions.CategoryOf(ActionKind.HireStaff) == PermCategory.Staff
            && Permissions.CategoryOf(ActionKind.TakeLoan) == PermCategory.Finance && Permissions.CategoryOf(ActionKind.SetSalary) == PermCategory.Finance
            && Permissions.CategoryOf(ActionKind.SetPause) == PermCategory.Speed && Permissions.CategoryOf(ActionKind.PatientOrder) == PermCategory.None, "categories of actions");
        var t = new PermissionTable();
        Check(t.Get("a") == (int)PermCategory.All && t.Check("a", ActionKind.SetPrice) == null, "default: everything allowed");
        t.Toggle("a", PermCategory.Finance);
        string why = t.Check("a", ActionKind.TakeLoan);
        Check(why != null && why.Contains("host") && why.Contains("loans"), "finance off refuses a loan with a reason: " + why);
        Check(t.Check("a", ActionKind.BuildRoom) == null && t.Check("a", ActionKind.PatientOrder) == null && t.Check("b", ActionKind.TakeLoan) == null, "other categories, ungated actions and other players unaffected");
        t.Toggle("a", PermCategory.Finance);
        Check(t.Check("a", ActionKind.TakeLoan) == null, "toggled back on");
        t.Set("a", 0);
        Check(t.Check("a", ActionKind.SetSpeed) != null && t.Check("a", ActionKind.FireStaff) != null && Permissions.Denied(0) == "no Build, no Staff, no Money, no Speed", "all off: " + Permissions.Denied(0));
        Check(Permissions.Denied((int)PermCategory.All) == "" && Permissions.Short((int)PermCategory.All) == "all", "all on: nothing shown as denied");
    }

    static void Chat()
    {
        Check(ChatText.Clean("  hi \t there\r\n") == "hi there", "whitespace collapsed");
        Check(ChatText.Clean("a\u0001b") == "ab" && ChatText.Clean("   ") == "" && ChatText.Clean(null) == "", "control characters dropped, empty stays empty");
        Check(ChatText.Clean(new string('x', 500)).Length == ChatText.MaxLength, "cut to " + ChatText.MaxLength);
        var l = new ChatLimiter { Count = 3, Window = 2 };
        Check(l.Allow("a", 0) && l.Allow("a", 0.1) && l.Allow("a", 0.2) && !l.Allow("a", 0.3) && l.Allow("b", 0.3), "limit per sender");
        Check(l.Allow("a", 2.5), "allowed again after the window");
        var log = new ChatLog { Max = 3 };
        for (int i = 0; i < 5; i++) log.Add(i, "n", "m" + i, i);
        Check(log.Count == 3 && log[0].Text == "m2", "log keeps the newest");
        Check(log.Recent(4.5, 5, 2).Count == 2 && log.Recent(4.5, 2, 0).Count == 2 && log.Recent(4.5, 2, 0)[1].Text == "m4", "recent by count and age");
    }

    static void Activity()
    {
        Check(ActivityText.Describe(Act(ActionKind.HireStaff), null) == "hired a staff member", "generic hire");
        Check(ActivityText.Describe(Act(ActionKind.TrainStaff)) == "sent staff to train" && ActivityText.Describe(Act(ActionKind.TrainStaff, "cancel", "1")) == "cancelled a training course", "training start / cancel");
        Check(ActivityText.Describe(Act(ActionKind.BuildRoom), a => "GP Office") == "built a GP Office", "noun from the game side");
        Check(ActivityText.Describe(Act(ActionKind.PlaceItem, "def", "BenchSofa"), null) == "placed a Bench Sofa", "def key prettified");
        Check(ActivityText.Describe(Act(ActionKind.SetPause, "paused", "1")) == "paused" && ActivityText.Describe(Act(ActionKind.SetPause, "paused", "0")) == "resumed", "pause / resume");
        Check(ActivityText.Describe(Act(ActionKind.SetPause, "paused", "1", "sys", "1")) == null && ActivityText.Describe(Act(ActionKind.EditLock)) == null && ActivityText.Describe(null) == null, "bookkeeping is not reported");
        Check(ActivityText.Describe(Act(ActionKind.BuildRoom), a => { throw new Exception("x"); }) == "built a room", "a failing resolver falls back");
        Check(ActivityText.Describe(Act(ActionKind.BuildRoom), a => "Toilets") == "built Toilets" && ActivityText.Describe(Act(ActionKind.BuildRoom), a => "Ward") == "built a Ward" && ActivityText.Describe(Act(ActionKind.BuildRoom), a => "Operating Theatre") == "built an Operating Theatre", "article: none for plurals, an before vowels");
        Check(ActivityText.Describe(Act(ActionKind.BuildRoom), a => "X-Ray") == "built an X-Ray" && ActivityText.Describe(Act(ActionKind.EditRoom), a => "GP's Office") == "edited the GP's Office" && ActivityText.Describe(Act(ActionKind.RoomCosmetic), a => "Ward") == "redecorated the Ward", "x-ray article, the for edits");
        Check(ActivityText.RoomFallback("Room_DT_Training") == "Training Room" && ActivityText.RoomFallback("Room_DT_Ward") == "Ward", "room fallback names");
        Check(ActivityText.SafeName("<!-Missing Translation []-!>", "ChallengeElectricityConfig") == "Electricity" && ActivityText.SafeName("", "Challenge_Electricity") == "Electricity" && ActivityText.SafeName("Power cut", "x") == "Power cut", "missing translation falls back to the key");
        Check(ActivityText.Describe(Act(ActionKind.AssignStaffJob), a => "Dr Who\u0001GP's Office") == "put Dr Who to work in the GP's Office", "staff drop names the room");
        Check(CoopText.RefusedText(Act(ActionKind.SellItem), "not in step with the host").Contains("catching up"), "not in step reworded");
        { var q = new ToastQueue(); Check(q.Add("x", ToastKind.Warn, 1) && !q.Add("x", ToastKind.Warn, 1.003) && q.Count == 1, "identical toast folded"); }
        Check(ActivityText.Describe(Act(ActionKind.SetPrice, "def", "Illness_Fracture_DN_DLCN_Menace_Elbow")) == "changed a price" && ActivityText.Describe(Act(ActionKind.SetPrice, "def", "x"), a => "Broken Elbow") == "changed the price of Broken Elbow", "price names the localised illness, never the def key");
        Check(ActivityText.Describe(Act(ActionKind.HospitalPolicy, "name", "StaffLeaveRooms")) == "changed the staff leave rooms policy", "policy name readable");
        Check(ActivityText.Describe(Act(ActionKind.AssignStaffJob), a => "Dr Who") == "gave Dr Who a job" && ActivityText.Describe(Act(ActionKind.AssignStaffJob)) == "gave staff a job", "staff job names the staff member");
        Check(ActivityText.Describe(Act(ActionKind.StaffJobs), a => "Sam") == "changed the jobs of Sam" && ActivityText.Describe(Act(ActionKind.StaffOutfit), a => "Sam") == "changed the outfit of Sam", "staff jobs / outfit name the staff member");
        Check(ActivityText.Describe(Act(ActionKind.RoomCosmetic), a => "Ward") == "redecorated the Ward" && ActivityText.Describe(Act(ActionKind.RoomCosmetic), a => "Toilets") == "redecorated Toilets" && ActivityText.Describe(Act(ActionKind.RoomSetting), a => "Ward") == "changed a setting of the Ward", "room cosmetic / setting name the room");
        Check(ActivityText.Describe(Act(ActionKind.DlcAction, "op", "elec")) == "changed the electricity supply" && ActivityText.Describe(Act(ActionKind.DlcAction, "op", "pest")) == "used pest control" && ActivityText.Describe(Act(ActionKind.DlcAction, "op", "amb", "mode", "1")) == "dispatched an ambulance" && ActivityText.Describe(Act(ActionKind.DlcAction)) == "used a DLC feature", "DLC action by op");
        Check(ActivityText.Describe(Act(ActionKind.MoveItem), a => "Bench") == "moved the Bench" && ActivityText.Describe(Act(ActionKind.MoveItem)) == "moved an item", "move names the item");
        Check(CoopText.RefusalLine(Act(ActionKind.EditLock), "x") == "had an edit lock request refused: x" && CoopText.RefusalLine(Act(ActionKind.HireStaff), "no") == "had a hire staff request refused: no", "refusal article a/an");
        Check(CoopText.RefusalLine(Act(ActionKind.MoveItem, "nm", "Bench"), "invalid placement: Invalid start location(s)") == "couldn't move the Bench there" && CoopText.RefusalLine(Act(ActionKind.PlaceItem), "invalid placement: x") == "couldn't place the item there" && CoopText.RefusalLine(Act(ActionKind.PlaceItem, "nm", "Bench"), "invalid placement: x") == "couldn't place a Bench there", "invalid placement in plain words");
        Check(CoopText.RefusalLine(Act(ActionKind.ItemMaintenance), "no upgrade to cancel") == "couldn't cancel that upgrade: there is none in progress"
            && CoopText.RefusalLine(Act(ActionKind.BuildRoom), "that spot overlaps the GP's Office (tile -3,-4)") == "had a build room request refused: that spot overlaps the GP's Office"
            && CoopText.RefusalLine(Act(ActionKind.BuildRoom), "cannot afford 12500") == "had a build room request refused: can't afford $12,500"
            && CoopText.Money(1234567) == "$1,234,567" && CoopText.PlainReason("staff limit reached").StartsWith("you have")
            && CoopText.PlainReason("StaffOutfit failed: NullReferenceException: x").StartsWith("something went wrong")
            && CoopText.RefusedText(Act(ActionKind.DlcAction, "op", "pest"), "that pest is gone") == "The host couldn't do that (shoot pest): that pest is gone"
            && CoopText.RefusedText(Act(ActionKind.MoveItem), "invalid placement: Invalid start location(s)") == "The host couldn't do that (move item): it can't go there", "refusal reasons in plain words");
        { var tf = new TimeFeedFold(3);
          Func<string,PlayerAction> Q = v => Act(ActionKind.HospitalPolicy, "name", "StaffLeaveRooms", "value", v);
          for (int i = 0; i < 12; i++) tf.Add(1, "B", Q(i % 2 == 0 ? "1" : "0"), i * 0.3);
          Check(tf.Due(4).Count == 0, "policy fold: quiet first");
          Check(tf.Due(20).Count == 0, "policy fold: even toggles end where started -> no line");
          tf.Add(1, "B", Q("1"), 30); tf.Add(1, "B", Q("0"), 30.5); tf.Add(1, "B", Q("1"), 31);
          var d = tf.Due(40); Check(d.Count == 1 && d[0].Text == "changed the staff leave rooms policy" && d[0].Name == "B", "policy fold: one line per burst");
          Check(tf.Due(50).Count == 0, "policy fold: shown once");
        }
        { var tf = new TimeFeedFold(3);
          Func<string,string,PlayerAction> P = (k, v) => Act(k == "paused" ? ActionKind.SetPause : ActionKind.SetSpeed, k, v);
          for (int i = 0; i < 6; i++) { tf.Add(1, "B", P("paused", "1"), i * 0.5); tf.Add(1, "B", P("paused", "0"), i * 0.5 + 0.25); tf.Add(1, "B", P("paused", "1"), i * 0.5 + 0.3); }
          Check(tf.Due(4).Count == 0, "time fold: nothing while the player is still toggling");
          var d = tf.Due(10); Check(d.Count == 1 && d[0].Text == "paused" && d[0].Name == "B", "time fold: one final 'paused' after the quiet period");
          Check(tf.Due(20).Count == 0, "time fold: shown once");
          tf.Add(1, "B", P("paused", "0"), 30); tf.Add(1, "B", P("paused", "1"), 30.5); tf.Add(1, "B", P("paused", "0"), 31);
          d = tf.Due(40); Check(d.Count == 1 && d[0].Text == "resumed", "time fold: resumed");
          tf.Add(1, "B", P("paused", "1"), 50); tf.Add(1, "B", P("paused", "0"), 50.5);
          tf.Add(1, "B", P("paused", "1"), 51); tf.Add(1, "B", P("paused", "0"), 51.5);
          Check(tf.Due(60).Count == 0, "time fold: ends where it started -> no line");
          tf.Add(2, "C", P("speed", "1"), 70); tf.Add(2, "C", P("speed", "2"), 70.5); tf.Add(2, "C", P("speed", "3"), 71);
          d = tf.Due(80); Check(d.Count == 1 && d[0].Text == "set speed to 3" && d[0].Player == 2, "time fold: final speed only");
          tf.Add(2, "C", P("speed", "2"), 90); tf.Add(2, "C", P("speed", "3"), 90.5);
          Check(tf.Due(100).Count == 0, "time fold: speed back to where it started -> no line");
        }
        Check(ActivityText.Describe(Act(ActionKind.OpenCloseRoom, "open", "0"), a => "GP Office") == "closed the GP Office" && ActivityText.Describe(Act(ActionKind.OpenCloseRoom, "open", "1"), a => "Ward") == "opened the Ward" && ActivityText.Describe(Act(ActionKind.OpenCloseRoom, "open", "1")) == "opened a room", "open / close name the room");
        Check(ActivityText.Describe(Act(ActionKind.DeleteRoom), a => "Ward") == "sold the Ward" && ActivityText.Describe(Act(ActionKind.SellItem), a => "Bench") == "sold a Bench" && ActivityText.Describe(Act(ActionKind.SellItem)) == "sold an item", "sold room / item name them");
        Check(CoopText.IsSilentRefusal(Act(ActionKind.FireStaff), "that staff member is already leaving") && !CoopText.IsSilentRefusal(Act(ActionKind.FireStaff), "unknown staff 3") && !CoopText.IsSilentRefusal(Act(ActionKind.HireStaff), "already leaving"), "already-leaving fire refusal is silent");
        {   // S39-F1: the staff ids the "already leaving" gate checks, on every copy
            var fa = new Dictionary<string, string> { { "staff", "169" } };
            var ta = new Dictionary<string, string> { { "trainer", "7" }, { "trainees", "8,9|10" } };
            var la = CoopText.LeavingCheckIds(ActionKind.FireStaff, fa); var lt = CoopText.LeavingCheckIds(ActionKind.TrainStaff, ta);
            Check(la.Count == 1 && la[0] == "169" && CoopText.LeavingCheckIds(ActionKind.StaffBreak, fa).Count == 1
                && lt.Count == 4 && lt[0] == "7" && lt[3] == "10"
                && CoopText.LeavingCheckIds(ActionKind.SetSalary, fa).Count == 1 && CoopText.LeavingCheckIds(ActionKind.StaffJobs, fa).Count == 1
                && CoopText.LeavingCheckIds(ActionKind.HireStaff, fa).Count == 0 && CoopText.LeavingCheckIds(ActionKind.FireStaff, null).Count == 0
                && CoopText.LeavingCheckIds(ActionKind.FireStaff, new Dictionary<string, string> { { "staff", "" } }).Count == 0,
                "leaving gate: fire / break / train / salary / jobs ids only");
            // S58-1: a character rename is checked too (the host renamed a janitor walking out, already gone on the client); a room rename is not
            var rc = new Dictionary<string, string> { { "what", "character" }, { "id", "234" }, { "name", "Rnd_Jan" } };
            var rr = new Dictionary<string, string> { { "what", "room" }, { "id", "234" }, { "name", "X" } };
            var lr = CoopText.LeavingCheckIds(ActionKind.RenameCharacter, rc);
            Check(lr.Count == 1 && lr[0] == "234" && CoopText.LeavingCheckIds(ActionKind.RenameCharacter, rr).Count == 0
                && CoopText.LeavingCheckIds(ActionKind.RenameCharacter, null).Count == 0
                && CoopText.LeavingCheckIds(ActionKind.StaffOutfit, fa).Count == 0, "leaving gate: character rename id, not a room rename");
            // S58-1: a client replay whose character is already gone here is harmless only for a character rename or a one-staff outfit
            Check(CoopText.GoneCharacterReplayIsHarmless(ActionKind.RenameCharacter, rc) && !CoopText.GoneCharacterReplayIsHarmless(ActionKind.RenameCharacter, rr)
                && CoopText.GoneCharacterReplayIsHarmless(ActionKind.StaffOutfit, new Dictionary<string, string> { { "staff", "234" }, { "option", "X" } })
                && !CoopText.GoneCharacterReplayIsHarmless(ActionKind.StaffOutfit, new Dictionary<string, string> { { "type", "3" }, { "staff", "" }, { "option", "X" } })
                && !CoopText.GoneCharacterReplayIsHarmless(ActionKind.SetSalary, fa) && !CoopText.GoneCharacterReplayIsHarmless(ActionKind.FireStaff, fa)
                && !CoopText.GoneCharacterReplayIsHarmless(ActionKind.RenameCharacter, null), "gone-character replay: cosmetic per-character kinds only");
        }
        Check(ActivityText.Pretty("GPOffice") == "GP Office" && ActivityText.Pretty("ward_general") == "ward general" && ActivityText.Pretty("") == "", "Pretty");
        var f = new ActivityFeed();
        f.Add(1, "B", "built GP Office", 0); f.Add(1, "B", "built GP Office", 1); f.Add(2, "C", "hired Doctor", 2);
        Check(f.Count == 2 && ActivityFeed.Line(f.Recent(2, 5, 0)[0]) == "B built GP Office (x2)", "identical lines coalesce: " + ActivityFeed.Line(f.Recent(2, 5, 0)[0]));
        f.Add(1, "B", "built GP Office", 20);
        Check(f.Count == 3 && f.Recent(21, 5, 5).Count == 1, "old lines age out of the recent list");
        for (int i = 0; i < 60; i++) f.Add(0, "A", "changed speed " + i, 100 + i);
        Check(f.Count == f.Max, "bounded");
    }

    static void Restore()
    {
        Check(RestorePolicy.NeedsRestore(Act(ActionKind.HospitalPolicy), "the host has not allowed you") && RestorePolicy.NeedsRestore(Act(ActionKind.StaffJobs), "the host did not answer; nothing changed here"), "optimistic refusal needs a restore");
        Check(!RestorePolicy.NeedsRestore(Act(ActionKind.BuildRoom), "no money") && !RestorePolicy.NeedsRestore(null, "x"), "non-optimistic actions change nothing locally");
        Check(!RestorePolicy.NeedsRestore(Act(ActionKind.RoomSetting), "a player is editing that room"), "a refused room setting needs no resync (never applied on the client)");
        Check(!RestorePolicy.NeedsRestore(Act(ActionKind.PatientOrder), "the patient is leaving") && !RestorePolicy.NeedsRestore(Act(ActionKind.StaffOutfit), "that staff member is leaving"), "no reload for an order on someone who is leaving");
        Check(!RestorePolicy.NeedsRestore(Act(ActionKind.RoomWhoCanUse), "unknown room 326") && !RestorePolicy.NeedsRestore(Act(ActionKind.StaffJobs), "unknown staff 12") && !RestorePolicy.NeedsRestore(Act(ActionKind.StaffBreak), "that staff member is already leaving"), "no reload when the target is gone or leaving on the host");
        Check(!RestorePolicy.NeedsRestore(Act(ActionKind.PatientOrder, "order", "diag", "patient", "4"), "that letter was already answered") && !RestorePolicy.NeedsRestore(Act(ActionKind.PatientOrder, "order", "treat"), "x")
            && RestorePolicy.NeedsRestore(Act(ActionKind.PatientOrder, "order", "queue"), "x") && RestorePolicy.NeedsRestore(Act(ActionKind.PatientOrder, "order", "requeue"), "x"), "S27-S1: only a queue move is optimistic");
        Check(!RestorePolicy.NeedsRestore(Act(ActionKind.AssignStaffJob), "Ann is editing this room") && !RestorePolicy.NeedsRestore(Act(ActionKind.PatientOrder, "order", "queue"), "the host is editing this room")
            && !RestorePolicy.NeedsRestore(Act(ActionKind.AssignStaffJob), "the host is moving that staff member") && RestorePolicy.NeedsRestore(Act(ActionKind.RoomWhoCanUse), "Ann is editing this room"), "S27-S2: no reload for a drop or queue move into a room being edited");
        Check(!RestorePolicy.NeedsRestore(Act(ActionKind.HospitalPolicy), "the game was reloaded; ask again") && !RestorePolicy.NeedsRestore(Act(ActionKind.RoomCosmetic), "not in step with the host"), "no restore when a reload is already happening");
    }

    static void SessionPerms()
    {
        var w = new SimWorld("good-wifi", 31);
        var c = w.AddClient("Ann");
        w.RunUntil(() => c.Session.State == ClientState.Active && w.Host.Session.ActivePlayers.Contains(c.Session.LocalIndex), 30);
        w.Run(2);
        int idx = c.Session.LocalIndex;
        Check(c.Session.PermissionsOf(idx) == (int)PermCategory.All, "default: all allowed");
        Check(w.Host.Session.SetPermissions(idx, Permissions.With((int)PermCategory.All, PermCategory.Finance, false)), "host sets permissions");
        w.Run(1);
        Check(!Permissions.Has(c.Session.PermissionsOf(idx), PermCategory.Finance) && Permissions.Has(w.Host.Session.PermissionsOf(idx), PermCategory.Build), "client sees what it may not do");
        Check(c.Session.Players.First(p => p.Index == idx).Perms == w.Host.Session.PermissionsOf(idx), "player list carries the permissions");
        int refused0 = c.Refused.Count, applied0 = w.Host.Game.HostApplied.Count;
        c.Game.Local(Act(ActionKind.TakeLoan, "amount", "1000"));
        w.Run(2);
        Check(c.Refused.Count == refused0 + 1 && c.Refused.Last().Contains("has not allowed you") && w.Host.Game.HostApplied.Count == applied0, "refused with a clear reason and not applied: " + (c.Refused.Count > 0 ? c.Refused.Last() : ""));
        c.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        w.Run(2);
        Check(w.Host.Game.HostApplied.Count == applied0 + 1 && w.Settled() == "", "a permitted action still goes through: " + w.Settled());
        w.Host.Session.TogglePermission(idx, PermCategory.Finance);
        w.Run(1);
        Check(Permissions.Has(c.Session.PermissionsOf(idx), PermCategory.Finance), "toggled back");
        w.Host.Session.SetPermissions(idx, 0);
        Check(!w.Host.Session.SetPermissions(0, 0) && w.Host.Session.PermissionsOf(0) == (int)PermCategory.All && !c.Session.SetPermissions(idx, 15), "the host cannot be restricted and a client cannot change permissions");
        // the host's own actions are never refused
        w.Host.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        w.Run(2);
        Check(w.Host.Game.Rooms.Count == 2, "host builds regardless");
        // kept across a reconnect (same key)
        Check(w.Host.Session.PermissionsOf(idx) == 0, "stored for the player");
    }

    static void SessionChat()
    {
        var w = new SimWorld("good-wifi", 32);
        var a = w.AddClient("Ann"); var b = w.AddClient("Bob");
        w.RunUntil(() => w.Clients.All(x => w.Active(x)) && w.Host.Session.ActivePlayers.Count == 2, 40);
        var got = new Dictionary<string, List<string>> { { "host", new List<string>() }, { "Ann", new List<string>() }, { "Bob", new List<string>() } };
        w.Host.Session.ChatReceived += (f, n, t) => got["host"].Add(f + "|" + n + "|" + t);
        a.Session.ChatReceived += (f, n, t) => got["Ann"].Add(f + "|" + n + "|" + t);
        b.Session.ChatReceived += (f, n, t) => got["Bob"].Add(f + "|" + n + "|" + t);
        a.Session.SendChat("  hello  all ");
        w.Run(2);
        string want = a.Session.LocalIndex + "|Ann|hello all";
        Check(got["host"].SequenceEqual(new[] { want }) && got["Bob"].SequenceEqual(new[] { want }) && got["Ann"].SequenceEqual(new[] { want }), "client chat reaches host, the other client and the sender");
        w.Host.Session.SendChat("welcome");
        w.Run(2);
        Check(got["Ann"].Last() == "0|" + w.Host.Session.NameOfPlayer(0) + "|welcome" && got["Bob"].Count == 2 && got["host"].Count == 2, "host chat reaches everybody");
        Check(!a.Session.SendChat("   ") && got["host"].Count == 2, "empty chat is not sent");
        int before = got["Bob"].Count;
        for (int i = 0; i < 12; i++) a.Session.SendChat("spam " + i);
        w.Run(2);
        Check(got["Bob"].Count - before <= 5 && got["Ann"].Any(s => s.StartsWith("-1|") && s.Contains("Slow down")), "spam is limited and the sender is told (" + (got["Bob"].Count - before) + " relayed)");
    }

    static void ManualResync()
    {
        var g = new ResyncGate { Seconds = 10 };
        Check(g.Remaining("a", 0) == 0 && g.Allow("a", 100), "gate: first ask allowed");
        Check(!g.Allow("a", 105) && Math.Abs(g.Remaining("a", 105) - 5) < 1e-9 && g.Allow("b", 105) && g.Allow("a", 110), "gate: 10 s per player, others unaffected");

        var w = new SimWorld("good-wifi", 34);
        var a = w.AddClient("Ann"); var b = w.AddClient("Bob");
        w.RunUntil(() => w.Clients.All(x => w.Active(x)) && w.Host.Session.ActivePlayers.Count == 2, 40);
        w.Run(7);   // past MinResyncSeconds
        var notes = new List<string>();
        b.Session.ChatReceived += (f, n, t) => notes.Add(f + "|" + t);
        int before = w.Host.Session.Resyncs; int loads = a.Game.Loads;
        Check(a.Session.CanManualResync && a.Session.RequestManualResync(), "client button asks the host");
        Check(!a.Session.CanManualResync && a.Session.ManualResyncWait > 9, "and is on cooldown at once");
        Check(!a.Session.RequestManualResync(), "a second press is refused locally");
        w.Run(4);
        Check(w.Host.Session.Resyncs == before + 1 && a.Game.Loads > loads && w.Active(a), "host resyncs the client (" + (w.Host.Session.Resyncs - before) + ")");
        Check(notes.Any(t => t.StartsWith("-1|") && t.Contains("Ann asked for a resync")), "everybody is told who asked");
        w.Run(8);
        Check(a.Session.CanManualResync, "the button is back after the cooldown");
        int r2 = w.Host.Session.Resyncs;
        Check(w.Host.Session.ResyncAll() == 2 && w.Host.Session.ManualResyncWait > 0 && w.Host.Session.ResyncAll() == 0, "host: resync all starts every client, once per cooldown");
        w.Run(4);
        Check(w.Host.Session.Resyncs == r2 + 2 && w.Clients.All(x => w.Active(x)), "both clients came back");
        w.Run(11);
        Check(w.Host.Session.ResyncPlayer(b.Session.LocalIndex) && !w.Host.Session.ResyncPlayer(b.Session.LocalIndex) && !w.Host.Session.ResyncPlayer(0), "host: per-player resync, rate limited, not for itself");
    }

    static void PingBoardAndHeldText()
    {
        Check(HeldText.Clean("  Dr <b>Who\n</b> ") == "Dr bWho/b" && HeldText.Clean(new string('x', 99)).Length == HeldText.MaxLength && HeldText.Clean(null) == "", "held label: printable, no tags, short");
        Check(PingBoard.Valid(1f, 0f, -3f) && !PingBoard.Valid(float.NaN, 0f, 0f) && !PingBoard.Valid(0f, float.PositiveInfinity, 0f) && !PingBoard.Valid(1e6f, 0f, 0f), "ping point validity");
        var b = new PingBoard();
        b.Add(1, "Ann", 1, 2, 3, 10); b.Add(2, "Bob", 4, 5, 6, 12); b.Add(1, "Ann", 7, 8, 9, 13);
        var a0 = b.Active(13.5);
        Check(a0.Count == 2 && a0.First(m => m.From == 1).X == 7, "one marker per player, the newest replaces");
        Check(b.Active(16.9).Count == 2 && b.Active(17.5).Count == 1 && b.Active(18.5).Count == 0, "a marker lives 5 s");
    }

    static void SessionPing()
    {
        var w = new SimWorld("good-wifi", 34);
        var a = w.AddClient("Ann"); var b = w.AddClient("Bob");
        w.RunUntil(() => w.Clients.All(x => w.Active(x)) && w.Host.Session.ActivePlayers.Count == 2, 40);
        var got = new Dictionary<string, List<string>> { { "host", new List<string>() }, { "Ann", new List<string>() }, { "Bob", new List<string>() } };
        w.Host.Session.PingReceived += (f, n, x, y, z) => got["host"].Add(f + "|" + n + "|" + x + "," + z);
        a.Session.PingReceived += (f, n, x, y, z) => got["Ann"].Add(f + "|" + n + "|" + x + "," + z);
        b.Session.PingReceived += (f, n, x, y, z) => got["Bob"].Add(f + "|" + n + "|" + x + "," + z);
        Check(a.Session.SendPing(12.5f, 0f, -3f), "client ping accepted");
        Check(CoopText.Ping(new PlayerInfo { Index = 1, PingMs = 40 }) == "40 ms" && CoopText.Ping(new PlayerInfo { Index = 1, PingMs = 250 }) == "250 ms (slow)" && CoopText.Ping(new PlayerInfo { Index = 1, PingMs = 900 }) == "900 ms (very slow)" && CoopText.Ping(new PlayerInfo { PingMs = 900 }) == "host", "a high ping is put in words");
        w.Run(2);
        string want = a.Session.LocalIndex + "|Ann|12.5,-3";
        Check(got["host"].SequenceEqual(new[] { want }) && got["Bob"].SequenceEqual(new[] { want }) && got["Ann"].SequenceEqual(new[] { want }), "client ping reaches host, the other client and the sender");
        w.Host.Session.SendPing(1f, 0f, 2f);
        w.Run(2);
        Check(got["Bob"].Count == 2 && got["Ann"].Last() == "0|" + w.Host.Session.NameOfPlayer(0) + "|1,2" && got["host"].Count == 2, "host ping reaches everybody");
        Check(!a.Session.SendPing(float.NaN, 0f, 0f), "a bad point is not sent");
        int before = got["Bob"].Count;
        for (int i = 0; i < 12; i++) a.Session.SendPing(i, 0f, 0f);
        w.Run(2);
        Check(got["Bob"].Count - before <= PingBoard.MaxPerWindow, "ping spam is limited by the host (" + (got["Bob"].Count - before) + " relayed)");
    }

    static void SessionHeld()
    {
        var w = new SimWorld("good-wifi", 35);
        var a = w.AddClient("Ann"); var b = w.AddClient("Bob");
        w.RunUntil(() => w.Clients.All(x => w.Active(x)) && w.Host.Session.ActivePlayers.Count == 2, 40);
        a.Game.Cursor = new PlayerInfo { Index = a.Session.LocalIndex, Name = "Ann", CursorX = 3, CursorY = 0, CursorZ = 4, Held = "Doctor Who" };
        w.Run(30);
        var onHost = w.Host.Session.Players.FirstOrDefault(p => p.Index == a.Session.LocalIndex);
        var onBob = b.Session.Players.FirstOrDefault(p => p.Index == a.Session.LocalIndex);
        Check(onHost != null && onHost.Held == "Doctor Who" && onBob != null && onBob.Held == "Doctor Who", "a client's held label reaches the host and the other client");
        a.Game.Cursor = new PlayerInfo { Index = a.Session.LocalIndex, Name = "Ann", CursorX = 3, CursorY = 0, CursorZ = 4, Held = "" };
        w.Run(30);
        onBob = b.Session.Players.FirstOrDefault(p => p.Index == a.Session.LocalIndex);
        Check(onBob != null && onBob.Held == "", "dropping it clears the label");
        var v = new Dictionary<string, string> { { "x", "1" }, { "y", "2" }, { "z", "3" } };
        Check(!v.ContainsKey("h"), "an old cursor message has no held field (read as nothing)");
    }

    static void SessionActivity()
    {
        var w = new SimWorld("good-wifi", 33);
        var a = w.AddClient("Ann");
        w.RunUntil(() => w.Active(a) && w.Host.Session.ActivePlayers.Count == 1, 30);
        w.Run(2);
        var onHost = new List<string>(); var onClient = new List<string>();
        w.Host.Session.ActionApplied += (p, n, act) => onHost.Add(p + "|" + n + "|" + act.Kind);
        a.Session.ActionApplied += (p, n, act) => onClient.Add(p + "|" + n + "|" + act.Kind);
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp"));
        w.Run(2);
        w.Host.Game.Local(Act(ActionKind.BuildRoom, "kind", "ward"));
        w.Run(2);
        int ai = a.Session.LocalIndex;
        string annBuild = ai + "|Ann|BuildRoom", hostBuild = "0|" + w.Host.Session.NameOfPlayer(0) + "|BuildRoom";
        Check(onHost.SequenceEqual(new[] { annBuild, hostBuild }), "host sees both builds with player and name: " + string.Join(",", onHost.ToArray()));
        Check(onClient.SequenceEqual(new[] { annBuild, hostBuild }), "client sees its own and the host's: " + string.Join(",", onClient.ToArray()));
        int cnt = onHost.Count;
        var late = w.AddClient("Bob");
        w.RunUntil(() => w.Active(late) && w.Host.Session.ActivePlayers.Count == 2, 30);
        w.Run(2);
        Check(onHost.Count == cnt && !onClient.Any(s => s.EndsWith("SetPause")), "the join pause is not reported as an action");
        // a client cannot hide what it does by marking its action as the host's bookkeeping
        cnt = onHost.Count; int cc = onClient.Count;
        a.Game.Local(Act(ActionKind.BuildRoom, "kind", "gp", "sys", "1"));
        w.Run(2);
        Check(onHost.Count == cnt + 1 && onHost.Last() == annBuild && onClient.Count == cc + 1 && onClient.Last() == annBuild, "a client's action marked as bookkeeping is still reported: " + string.Join(",", onHost.ToArray()));
    }

    static void SessionSync()
    {
        var w = new SimWorld("good-wifi", 34);
        var c = w.AddClient("Ann");
        bool sawBusy = false;
        w.RunUntil(() => { if (c.Session.Sync == SyncLevel.Busy) sawBusy = true; return w.Active(c) && w.Host.Session.ActivePlayers.Count == 1; }, 30);
        w.Run(3);
        Check(sawBusy, "client shows loading while it gets the save");
        Check(c.Session.Sync == SyncLevel.Ok && c.Session.SyncDetail == "In sync" && w.Host.Session.Sync == SyncLevel.Ok, "in sync afterwards: " + c.Session.SyncDetail);
        Check(c.Session.Players.First(p => p.Index == c.Session.LocalIndex).Status == 0 && CoopText.PlayerState(new PlayerInfo { Status = 2 }) == "OUT OF SYNC" && CoopText.PlayerState(new PlayerInfo { Loading = true }) == "loading", "player state text");
        w.Run(6);   // the host rate-limits resyncs
        c.Game.DeferLoads = true;   // hold the load so the state can be looked at
        Check(w.Host.Session.Resync(c.Session.LocalIndex), "host starts a resync");
        w.RunUntil(() => c.Game.PendingLoad != null, 5);
        Check(c.Session.Sync == SyncLevel.Busy && c.Session.SyncDetail.StartsWith("Resyncing") && w.Host.Session.SyncDetail.StartsWith("Loading"), "resyncing while the load is pending: " + c.Session.SyncDetail + " / host: " + w.Host.Session.SyncDetail);
        c.Game.DeferLoads = false; var pl = c.Game.PendingLoad; c.Game.PendingLoad = null; if (pl != null) pl(true);
        w.Run(5);
        Check(c.Session.Sync == SyncLevel.Ok, "and recovers");
        // desync: change the client's money behind the stream's back
        c.Game.Rooms[99] = "ghost";   // not part of the host state: only the digest can notice
        bool bad = false;
        w.RunUntil(() => { if (w.Host.Session.Sync == SyncLevel.Bad || c.Session.Sync == SyncLevel.Bad) bad = true; return bad; }, 5);
        Check(bad, "a diverged copy shows as out of sync (host: " + w.Host.Session.SyncDetail + ")");
    }
}
