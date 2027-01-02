using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using HarmonyLib;
using TH20;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Bridge;
using UnityEngine;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>Bot steps for the player actions that have no step of their own in Ops.cs (room settings, open/close, item repair/upgrade,
    /// staff management, research, marketing, loans, policy, cosmetics, objectives, training, job assignment). Each op reaches the game
    /// through the same chokepoint a human uses: the patched game method itself where it is public (so the Harmony prefix turns it into a
    /// request on a client), the private UI handler invoked on an uninitialised instance (open/close, staff break), or the bridge's own
    /// gate with the arguments the UI intercept builds (training, job assignment, reject, item repair/upgrade). On a client Steps.Requested
    /// then waits for the host's verdict. Everything is [IL]: never run in the game. See docs/AUTOTEST.md.</summary>
    public static class ActionOps
    {
        // ---------------------------------------------------------------- lookups
        static Level Lv { get { return Game.Level; } }

        static string MapStaff(string s)
        {
            switch ((s ?? "").ToLowerInvariant()) { case "receptionist": return "Assistant"; case "gp": return "Doctor"; case "cleaner": return "Janitor"; }
            return s ?? "";
        }

        /// <summary>The built room of a type with the lowest NetId (pick=lowest): the same room on every copy, whatever each copy's
        /// list order (coop-races: the client changed one Staff Room while the host sold another).</summary>
        public static Room FindBuiltRoom(Level l, string type, int nth, bool lowest)
        {
            if (!lowest) return FindBuiltRoom(l, type, nth);
            Room best = null; int bestId = int.MaxValue; var b = GameBridge.Instance;
            foreach (Room r in l.WorldState.AllRooms)
            {
                if (r.Definition == null || r.Definition.IsHospitalOrBay || r.Definition.IsHospitalUnbuilt) continue;
                if (type.Length > 0 && !string.Equals(r.Definition._type.ToString(), type, StringComparison.OrdinalIgnoreCase)) continue;
                int id = b == null ? 0 : b.Ids.IdOf(r);
                if (id > 0 && id < bestId) { best = r; bestId = id; }
            }
            return best;
        }

        public static Room FindBuiltRoom(Level l, string type, int nth)
        {
            int n = 0;
            foreach (Room r in l.WorldState.AllRooms)
            {
                if (r.Definition == null || r.Definition.IsHospitalOrBay || r.Definition.IsHospitalUnbuilt) continue;
                if (type.Length > 0 && !string.Equals(r.Definition._type.ToString(), type, StringComparison.OrdinalIgnoreCase)) continue;
                if (n++ == nth) return r;
            }
            return null;
        }

        internal static IEnumerable<Staff> StaffOf(Level l, string type)
        {
            string want = MapStaff(type);
            foreach (Staff st in new List<Staff>(l.CharacterManager.StaffMembers))
                if (want.Length == 0 || want == "any" || string.Equals(st.Definition._type.ToString(), want, StringComparison.OrdinalIgnoreCase)) yield return st;
        }

        internal static Staff FindStaff(Level l, string type, int nth)
        {
            int n = 0;
            foreach (Staff st in StaffOf(l, type)) if (n++ == nth) return st;
            return null;
        }

        static RoomItem FindItem(Level l, string key, Func<RoomItem, bool> pred)
        {
            RoomItemDefinition def = key.Length == 0 || key == "any" ? null : Ops.FindItem(key);
            foreach (Room r in l.WorldState.AllRooms)
            {
                if (r.FloorPlan == null) continue;
                foreach (RoomItem it in r.FloorPlan.Items)
                    if (TwoPointCoop.Mod.Bridge.SimItems.Persistent(it) && (def == null || it.Definition == def) && (pred == null || pred(it))) return it;
            }
            return null;
        }

        static int NthOpt(StepLine s) { return (int)s.OptNum("n", 0); }
        static bool Client { get { return GameBridge.ClientLive; } }
        static bool Blocked(ActionKind k, params string[] kv) { return GameBridge.Gate(k, Intercepts.Args(kv)); }
        static int Nid(Entity e) { return GameBridge.Instance == null || e == null ? 0 : GameBridge.Instance.Nid(e); }
        internal static string Sent(string what) { return (Client ? "request sent: " : "") + what; }
        static T Uninit<T>() { return (T)FormatterServices.GetUninitializedObject(typeof(T)); }
        static void SetField(object o, string name, object v) { AccessTools.Field(o.GetType(), name).SetValue(o, v); }

        // ---------------------------------------------------------------- room-setting <RoomType> high|extra|diag|treat|era.pre|era.med|era.pres [value]
        public static StepResult RoomSetting(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            Room r = FindBuiltRoom(l, s.Arg(0), NthOpt(s));
            if (r == null) return StepResult.Fail("no built room of type '" + s.Arg(0) + "'");
            string what = s.Arg(1).ToLowerInvariant(); string val = s.Arg(2);
            int v;
            switch (what)
            {
                case "high":
                {
                    bool want = val.Length > 0 ? val != "0" : !r.HighPriorityJobs;
                    if (want == r.HighPriorityJobs) return StepResult.Skip("already " + want);
                    r.SetHighPriorityJobs(want);   // Bridge_RoomHighPriority prefix: request on a client
                    return StepResult.Pass(Sent(r.Definition._type + " high priority " + want));
                }
                case "extra":
                {
                    var c = r.GetComponent<RoomExtraStaffJobsComponent>();
                    if (c == null) return StepResult.Fail(r.Definition._type + " has no extra staff slots");
                    int max = (int)AccessTools.Field(typeof(RoomExtraStaffJobsComponent), "_maxExtraJobs").GetValue(c);
                    int want = val.Length > 0 && int.TryParse(val, out v) ? v : (c.NumExtraStaff < max ? c.NumExtraStaff + 1 : 0);
                    if (want == c.NumExtraStaff) return StepResult.Skip("already " + want + " extra");
                    if (want > c.NumExtraStaff) c.AddJob(); else c.RemoveJob();   // one step at a time, as the +/- buttons do
                    return StepResult.Pass(Sent(r.Definition._type + " extra staff step towards " + want + " (max " + max + ")"));
                }
                case "diag": case "treat":
                {
                    var c = r.GetComponent<RoomUseTypeComponent>();
                    if (c == null) return StepResult.Fail(r.Definition._type + " has no diagnosis/treatment use type");
                    bool cur = what == "diag" ? c.Diagnosis : c.Treatment;
                    bool want = val.Length > 0 ? val != "0" : !cur;
                    if (want == cur) return StepResult.Skip("already " + want);
                    if (what == "diag") c.Diagnosis = want; else c.Treatment = want;
                    return StepResult.Pass(Sent(r.Definition._type + " " + what + " use " + want));
                }
                case "era.pre": case "era.med": case "era.pres":
                {
                    var c = r.GetComponent<RoomUseEraComponent>();
                    if (c == null) return StepResult.Skip(r.Definition._type + " has no era use (era rooms come with the A Stitch in Time DLC)");
                    bool cur = what == "era.pre" ? c.EraPrehistory : what == "era.med" ? c.EraMedieval : c.EraPresent;
                    bool want = val.Length > 0 ? val != "0" : !cur;
                    if (want == cur) return StepResult.Skip("already " + want);
                    if (what == "era.pre") c.EraPrehistory = want; else if (what == "era.med") c.EraMedieval = want; else c.EraPresent = want;
                    return StepResult.Pass(Sent(r.Definition._type + " " + what + " " + want));
                }
            }
            return StepResult.Fail("usage: room-setting <RoomType> high|extra|diag|treat|era.pre|era.med|era.pres [value]");
        }

        // ---------------------------------------------------------------- edit-room <RoomType> start|cancel [mode=objects|blueprint] [n=0] [expect=refused|either] [settle=1]
        /// <summary>Starts or ends the room editor the way the UI does (BuildingLogic.TransitionToEditRoom*State / TransitionToNullState). The
        /// edit lock is not raised by this step: the bridge's EditTick sees the editor open on a following frame and asks the host (client) or
        /// takes the lock itself (host; a lock held by a client makes the host's own start refuse in Bridge_Edit*StartGuard). So the step
        /// polls: on a client for the host's verdict on the EditLock request, on the host for the editor staying open and the lock being held.
        /// expect=refused passes when the lock was refused (the editor closed again) and fails when it was granted.</summary>
        public static StepResult EditRoom(StepCtx c)
        {
            StepLine s = c.Line;
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            var bl = l.BuildingLogic; if (bl == null) return StepResult.Fail("no building logic");
            string op = s.Arg(1).ToLowerInvariant();
            bool wantRefusal = string.Equals(s.Opt("expect"), "refused", StringComparison.OrdinalIgnoreCase);
            bool either = string.Equals(s.Opt("expect"), "either", StringComparison.OrdinalIgnoreCase);   // several players race for the lock
            if (op == "cancel")
            {
                if (c.First) { bl.TransitionToNullState(false); c.State["cancelled"] = true; return StepResult.Pending; }
                // EditTick releases the lock a frame later; the barrier after this step waits for the rest. settle=<s> (default 1) shortens
                // the hold where nothing follows that needs the release first (the random scenarios' per-round cleanup: 12 x ~0.8 s)
                if (c.Elapsed < (float)s.OptNum("settle", 1.0)) return StepResult.Pending;
                return StepResult.Pass("editor closed" + (Client ? " (release requested)" : ""));
            }
            if (op != "start") return StepResult.Fail("usage: edit-room <RoomType> start|cancel [mode=objects|blueprint] [n=0] [expect=refused]");
            if (c.First)
            {
                Room r = FindBuiltRoom(l, s.Arg(0), NthOpt(s));
                if (r == null) return StepResult.Fail("no built room of type '" + s.Arg(0) + "'");
                int rid = Nid(r);
                if (rid == 0 && GameBridge.Active) return StepResult.Fail("the room has no NetId yet");
                c.State["rid"] = rid; c.State["mark"] = Requests.Mark; c.State["started"] = false;
                if (bl.CurrentState == BuildingLogic.State.EditRoomBlueprint || bl.CurrentState == BuildingLogic.State.EditRoomObjects) return StepResult.Fail("an edit is already open here");
                if (string.Equals(s.Opt("mode"), "blueprint", StringComparison.OrdinalIgnoreCase)) bl.TransitionToEditRoomBlueprintState(r); else bl.TransitionToEditRoomObjectsState(r);
                bool open = bl.CurrentState == BuildingLogic.State.EditRoomBlueprint || bl.CurrentState == BuildingLogic.State.EditRoomObjects;
                c.State["started"] = open;
                if (!open) return wantRefusal ? StepResult.Pass("the editor did not open (refused locally: " + bl.CurrentState + ")") : StepResult.Fail("the editor did not open (state " + bl.CurrentState + ")");
                return StepResult.Pending;
            }
            bool still = bl.CurrentState == BuildingLogic.State.EditRoomBlueprint || bl.CurrentState == BuildingLogic.State.EditRoomObjects;
            int roomId = c.Get<int>("rid");
            if (Client)
            {
                string why; string v = Requests.Verdict(c.Get<int>("mark"), ActionKind.EditLock, "room", roomId.ToString(CultureInfo.InvariantCulture), out why);
                if (v == "none") { c.Note = "waiting for the bridge to ask the host for the lock"; return c.Elapsed > 8f ? StepResult.Fail("no EditLock request was raised (EditTick did not see the editor open)") : StepResult.Pending; }
                if (v == "pending") { c.Note = "waiting for the host's verdict on the lock"; return StepResult.Pending; }
                if (v == "refused")
                {
                    if (still && c.Elapsed < 3f) { c.Note = "refused; waiting for the editor to close"; return StepResult.Pending; }
                    return wantRefusal || either ? StepResult.Pass("lock refused" + (either ? " (lost the race)" : " as expected") + " (" + why + ")") : StepResult.Fail("the host refused the lock: " + why);
                }
                if (either) return StepResult.Pass("lock granted (won the race)");
                return wantRefusal ? StepResult.Fail("expected a refusal but the host granted the lock") : (still ? StepResult.Pass("lock granted, editor open") : StepResult.Fail("lock granted but the editor closed"));
            }
            // host or solo: the guard closed the editor (a client holds the room) or the editor stays open and the lock is ours
            if (!still) return wantRefusal || either ? StepResult.Pass("the editor was refused (another player holds the room)") : StepResult.Fail("the editor closed again: another player holds the room?");
            if (GameBridge.Active && GameBridge.Instance != null && GameBridge.Instance.Locks.HolderOf(roomId) != 0) { c.Note = "waiting for the host's own lock"; return c.Elapsed > 5f ? StepResult.Fail("the host's lock was not taken") : StepResult.Pending; }
            if (c.Elapsed < 1f) return StepResult.Pending;   // give a refusing guard or a racing client time to cancel the editor
            if (either) return StepResult.Pass("editor open, lock held by the host (won the race)");
            return wantRefusal ? StepResult.Fail("expected a refusal but the editor is open and locked by the host") : StepResult.Pass("editor open, lock held by the host");
        }

        // ---------------------------------------------------------------- room-open <RoomType> open|close  (the inspector's buttons)
        public static StepResult RoomOpen(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            Room r = FindBuiltRoom(l, s.Arg(0), NthOpt(s));
            if (r == null) return StepResult.Fail("no built room of type '" + s.Arg(0) + "'");
            string op = s.Arg(1).ToLowerInvariant();
            if (op != "open" && op != "close") return StepResult.Fail("usage: room-open <RoomType> open|close");
            if ((op == "open") == r.IsOpen) return StepResult.Skip("room is already " + (r.IsOpen ? "open" : "closed"));
            if (op == "open" && !r.CanBeOpened()) return StepResult.Fail(r.Definition._type + " cannot be opened yet (needs staff / items)");
            InspectorOpenClose(r, op == "open");
            return StepResult.Pass(Sent(r.Definition._type + " " + op + " via the inspector path"));
        }

        /// <summary>InspectorDataRoom.OpenRoom/CloseRoom (private) only touch _room, so an uninitialised instance runs the real, patched
        /// method (the inspector's buttons; co-op sends it as the open/close action).</summary>
        internal static void InspectorOpenClose(Room r, bool open)
        {
            var insp = Uninit<InspectorDataRoom>();
            SetField(insp, "_room", r);
            AccessTools.Method(typeof(InspectorDataRoom), open ? "OpenRoom" : "CloseRoom").Invoke(insp, null);
        }

        // ---------------------------------------------------------------- reopen-rooms  (host, after end-challenge type=Electricity)
        /// <summary>S46-1: an electricity challenge closes every built room when it starts (ChallengeElectricity ctor) and its end does
        /// not reopen them (OnChallengeFinished only unregisters events), so the player reopens them with the inspector's button. This
        /// opens every closed built room that can be opened now, through that path (an open/close action each, so clients follow).</summary>
        public static StepResult ReopenRooms(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            if (Client) return StepResult.Skip("host-side step");
            var opened = new List<string>(); var cannot = new List<string>();
            foreach (Room r in l.WorldState.AllRooms.ToList())
            {
                if (r == null || r.Definition == null || r.Definition.IsHospitalOrBay || r.Definition.IsHospitalUnbuilt || r.IsOpen) continue;
                if (!r.CanBeOpened()) { cannot.Add(r.Definition._type.ToString()); continue; }
                InspectorOpenClose(r, true);
                if (r.IsOpen) opened.Add(r.Definition._type.ToString()); else cannot.Add(r.Definition._type + " (stayed closed)");
            }
            if (opened.Count == 0 && cannot.Count == 0) return StepResult.Skip("every built room is open");
            if (cannot.Count > 0) return StepResult.Fail("opened " + opened.Count + " (" + string.Join(", ", opened.ToArray()) + "); cannot open " + string.Join(", ", cannot.ToArray()) + " (an electricity challenge still running?)");
            return StepResult.Pass("opened " + opened.Count + " room(s) via the inspector path: " + string.Join(", ", opened.ToArray()));
        }

        // ---------------------------------------------------------------- item-maint <item|any> repair|cancelRepair|upgrade|cancelUpgrade
        public static StepResult ItemMaint(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            string op = s.Arg(1);
            // What the item's select menu checks: repair needs a MaintenanceLevel and janitors that service it (the maintenance and
            // upgrade components are only added once a job exists); upgrade needs upgrades in the definition.
            Func<RoomItem, bool> pred = it => op.StartsWith("upgrade")
                ? (it.Definition.Upgrades != null && it.Definition.Upgrades.Length > 0) || it.GetComponent<RoomItemUpgradeComponent>() != null
                : it.MaintenanceLevel != null && !it.IgnoredByJanitors();
            RoomItem item = FindItem(l, s.Arg(0), it => it.Definition.ItemType == RoomItemDefinition.Type.Machine && pred(it)) ?? FindItem(l, s.Arg(0), pred);   // machines first
            if (item == null) return StepResult.Fail("no placed '" + s.Arg(0) + "' with a maintenance component");
            BuildEvents be = l.BuildEvents;
            Action<RoomItem> ev;
            switch (op)
            {
                case "repair": ev = be.OnRoomItemRequestRepair; break;
                case "cancelRepair": ev = be.OnRoomItemCancelRepair; break;
                case "upgrade": ev = be.OnRoomItemRequestUpgrade; break;
                case "cancelUpgrade": ev = be.OnRoomItemCancelUpgrade; break;
                default: return StepResult.Fail("usage: item-maint <item|any> repair|cancelRepair|upgrade|cancelUpgrade");
            }
            // SelectMenuRoomItem.RepairButton/UpgradeButton are the only raisers; their intercept is SmallGate.Item (gate + native event)
            bool native = GameBridge.Active ? SmallGate.Item(null, item, op) : true;
            if (native) ev.InvokeSafe(item);
            return StepResult.Pass(Sent(op + " on " + item.Definition.GetName() + (native ? " (native)" : "")));
        }

        // ---------------------------------------------------------------- staff-jobs <StaffType> [n=0]: toggles the first suitable job exclusion
        public static StepResult StaffJobs(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            Staff st = FindStaff(l, s.Arg(0), NthOpt(s));
            if (st == null) return StepResult.Fail("no staff of type '" + s.Arg(0) + "'");
            if (st.Definition._cantReassignJobs) return StepResult.Skip(st.Definition._type + " cannot be reassigned");
            List<JobDescription> jobs = RoomAlgorithms.GetAllJobs(l.Metagame, l.WorldState, st.Definition._type);
            JobDescription j = jobs.FirstOrDefault(x => x.IsSuitable(st));
            if (j == null) return StepResult.Fail("no suitable job to toggle for " + st.Definition._type);
            var snap = JobsGate.Snap();   // the UI handlers (StaffJobToggle.OnToggled and friends) snapshot before and diff after
            bool was = st.JobExclusions.Contains(j);
            if (was) st.JobExclusions.Remove(j); else st.JobExclusions.AddUnique(j);
            JobsGate.Diff(snap);
            return StepResult.Pass(Sent(st.Definition._type + " job " + GameBridge.JobKey(j) + (was ? " allowed again" : " excluded")));
        }

        // ---------------------------------------------------------------- work-life <StaffType> <rank> <0..1>
        public static StepResult WorkLife(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            StaffDefinition.Type type;
            try { type = (StaffDefinition.Type)Enum.Parse(typeof(StaffDefinition.Type), MapStaff(s.Arg(0)), true); }
            catch (Exception) { return StepResult.Fail("usage: work-life <Doctor|Nurse|Assistant|Janitor> <rank> <0..1>"); }
            int rank = (int)Num(s.Arg(1), 0); float v = (float)Num(s.Arg(2), 0.5);
            var bd = l.WorkLifeBalanceManager.GetBalanceData(type, rank);
            if (bd != null && Math.Abs(bd.Value - v) < 0.0001f) v = Mathf.Clamp01(v + 0.25f);
            l.WorkLifeBalanceManager.SetWorkLifeBalance(type, rank, v);
            Bridge_WorkLife.Flush(true);   // the slider coalesces for 0.3 s; the bot does not wait
            return StepResult.Pass(Sent(type + " rank " + rank + " work-life " + v.ToString("0.##", CultureInfo.InvariantCulture)));
        }

        // ---------------------------------------------------------------- reject-applicant <StaffType>
        public static StepResult RejectApplicant(StepCtx c)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            StaffDefinition.Type type;
            try { type = (StaffDefinition.Type)Enum.Parse(typeof(StaffDefinition.Type), MapStaff(c.Line.Arg(0)), true); }
            catch (Exception) { return StepResult.Fail("usage: reject-applicant <Doctor|Nurse|Assistant|Janitor>"); }
            JobApplicantPool pool = l.JobApplicantManager.GetJobApplicantPool(type);
            if (pool.Applicants.Count == 0 && Client && c.Line.Opts.ContainsKey("wait")) return Steps.Waiting(c.Line, "no " + type + " applicant");   // as hire (S24-T1)
            if (pool.Applicants.Count == 0)
            {
                // as hire: the host runs the clock at the fastest speed until one applies (a client waits on the host's clock)
                if (!Client && c.Line.Opt("fast") != "0" && !c.State.ContainsKey("speed0"))
                {
                    GameTime gt = Game.GameTime;
                    c.State["speed0"] = gt.TimeScaleIndex; c.State["paused0"] = gt.IsPausedByUser;
                    gt.IsPausedByUser = false; gt.TimeScaleIndex = 3;
                }
                if (!Client && c.Line.Opt("fast") != "0") Ops.NudgeApplicant(pool);
                c.Note = "waiting for a " + type + " applicant (the pool fills over game time)";
                return StepResult.Pending;
            }
            if (c.State.ContainsKey("speed0"))
            {
                GameTime gt = Game.GameTime;
                gt.TimeScaleIndex = c.Get<int>("speed0"); gt.IsPausedByUser = c.Get<bool>("paused0");
                c.State.Remove("speed0");
            }
            JobApplicant app = pool.Applicants[pool.Applicants.Count - 1];
            if (Client)
            {
                // the prefix only turns a removal into a request when the stack shows RibbonMenuHireState; raise the same action directly
                string key = GameBridge.Instance.ApplicantKey(app);
                if (key == null) return StepResult.Fail("applicant has no key yet");
                GameBridge.Instance.Raise(ActionKind.RejectApplicant, Intercepts.Args("applicant", key), null, false);
                return StepResult.Pass("request sent: reject " + type + " applicant " + key);
            }
            int n = pool.Applicants.Count;
            pool.RemoveApplicant(app);
            return StepResult.Pass(type + " applicant rejected, pool " + n + " -> " + pool.Applicants.Count);
        }

        // ---------------------------------------------------------------- staff-break <StaffType> [n=0]
        public static StepResult StaffBreak(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            Staff st = FindStaff(l, s.Arg(0), NthOpt(s));
            if (st == null) return StepResult.Fail("no staff of type '" + s.Arg(0) + "'");
            var insp = Uninit<InspectorDataStaff>();
            SetField(insp, "_staff", st);
            string before = st.CurrentMode.ToString();
            AccessTools.Method(typeof(InspectorDataStaff), "ToggleBreakMode").Invoke(insp, null);
            return StepResult.Pass(Sent(st.Definition._type + " break toggle (mode " + before + ")"));
        }

        // ---------------------------------------------------------------- staff-outfit <StaffType> [n=0]: first unlocked option that is not the current one
        public static StepResult StaffOutfit(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            // not one who is leaving: the staff menu's outfit row is for staff still at work (the host refuses a leaver's)
            Staff st = StaffOf(l, s.Arg(0)).Where(x => !TwoPointCoop.Mod.Bridge.GameBridge.IsLeaving(x) && x.Visual != null && x.Visual.CharacterGameObject != null).Skip(NthOpt(s)).FirstOrDefault();
            if (st == null) return StaffOf(l, s.Arg(0)).Any() ? StepResult.Skip("every " + s.Arg(0) + " is leaving") : StepResult.Fail("no staff of type '" + s.Arg(0) + "'");
            StaffCustomisationOptions all = Resources.FindObjectsOfTypeAll<StaffCustomisationOptions>().FirstOrDefault();
            if (all == null) return StepResult.Fail("no StaffCustomisationOptions asset loaded");
            CustomisationOption pick = null;
            foreach (CustomisationOption o in all.GetOptions(st.Definition._type) ?? new CustomisationOption[0])
                if (o != null && o != st.Visual.CustomisationOption && l.Metagame.HasUnlocked(o)) { pick = o; break; }
            if (pick == null) return StepResult.Skip("no other unlocked outfit for " + st.Definition._type);
            OutfitGate.Row++;   // what StaffCustomisationMenu.SelectRow's prefix does
            try { st.Visual.SetCustomisationOption(pick, st); } finally { if (OutfitGate.Row > 0) OutfitGate.Row--; }
            return StepResult.Pass(Sent(st.Definition._type + " outfit " + pick.name));
        }

        // ---------------------------------------------------------------- rename staff|room|patient <type> <name...>
        public static StepResult Rename(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            string what = s.Arg(0).ToLowerInvariant();
            string name = string.Join(" ", s.Args.Skip(what == "patient" ? 1 : 2).ToArray());
            if (name.Length == 0) return StepResult.Fail("usage: rename staff|room|patient <type|any> <new name>");
            if (what == "room")
            {
                Room r = FindBuiltRoom(l, s.Arg(1) == "any" ? "" : s.Arg(1), NthOpt(s));
                if (r == null) return StepResult.Fail("no built room '" + s.Arg(1) + "'");
                r.SetUserSpecifiedName(name);
                return StepResult.Pass(Sent("room " + r.Definition._type + " renamed " + name));
            }
            if (what == "staff")
            {
                // a client can only rename staff it can name to the host (NetId bound); Bridge_RenameCharacter drops the rest silently
                int nth = NthOpt(s), seen = 0; Staff st = null;
                foreach (Staff cand in StaffOf(l, s.Arg(1)))
                {
                    if (Client && Nid(cand) == 0) continue;
                    if (seen++ == nth) { st = cand; break; }
                }
                if (st == null) return StepResult.Fail("no staff '" + s.Arg(1) + "'" + (Client ? " with a NetId" : ""));
                st.SetUserSpecifiedName(name);
                return StepResult.Pass(Sent("staff " + st.Definition._type + " renamed " + name));
            }
            if (what == "patient")
            {
                foreach (Patient p in l.CharacterManager.Patients)
                {
                    if (p == null || p.IsLeavingHospital() || (Client && Nid(p) == 0)) continue;
                    p.SetUserSpecifiedName(name);
                    return StepResult.Pass(Sent("patient renamed " + name));
                }
                return StepResult.Fail("no patient to rename");
            }
            return StepResult.Fail("usage: rename staff|room|patient <type|any> <new name>");
        }

        // ---------------------------------------------------------------- promote [StaffType]: the first staff member that is ready for promotion
        public static StepResult Promote(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            foreach (Staff st in StaffOf(l, s.Arg(0)))
            {
                if (!st.IsReadyForPromotion) continue;
                int salary = st.GetSalary() + 250;
                l.CharacterEvents.OnStaffPromote.InvokeSafe(st, salary);   // NotificationStaffPromotion's accept raises exactly this event
                return StepResult.Pass(Sent(st.Definition._type + " promoted, salary " + salary));
            }
            if (s.Opts.ContainsKey("wait")) return Steps.Waiting(s, "no staff member is ready for promotion");   // after ready-promotion: the host's decision is on its way
            return StepResult.Skip("no staff member is ready for promotion yet (xp fills over weeks of game time; a short scenario cannot reach it)");
        }

        // ---------------------------------------------------------------- train-staff [course=<name>]: Start button of the training menu
        public static StepResult TrainStaff(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            Room room = null;
            foreach (Room r in l.WorldState.AllRooms)
            {
                var comp = r.GetComponent<RoomLogicTrainingRoom>();
                if (comp != null && comp.IsAvailable) { room = r; break; }
            }
            if (room == null) return StepResult.Fail("no available training room");
            string want = s.Opt("course");
            var staff = new List<Staff>(l.CharacterManager.StaffMembers);
            // trainees=N (default 1): up to N pupils; train-drop needs a full room (gap T4, "tdrop"). Pick the course with the most
            // pupils, not the first with one: PC run 297 (coop-gaps) took Psychiatry_1, which only one of the two other doctors could
            // still take (the hired doctors' own qualifications decide that), and waited 150 s for a second pupil that never came.
            int want2 = Math.Max(1, (int)s.OptNum("trainees", 1));
            // S51-2: staff walking out are refused by the gate (S39-F1): never pick them
            staff.RemoveAll(x => x == null || GameBridge.IsLeaving(x));
            QualificationDefinition bestQ = null; Staff bestTrainer = null; List<Staff> best = null;
            QualificationDefinition anyQ = null; Staff anyTrainer = null;   // a course with a ready trainer and no pupil yet (host hires for it)
            int courses = 0, withTrainer = 0, withPupil = 0;
            foreach (QualificationDefinition q in l.JobApplicantManager.Qualifications.List.Keys)
            {
                if (want.Length > 0 && Defs.Name(q).IndexOf(want, StringComparison.OrdinalIgnoreCase) < 0) continue;
                courses++;
                if (staff.Any(x => x.IsReadyForTraining() && q.ValidForExcludeIncomplete(x))) withPupil++;
                Staff trainer = staff.FirstOrDefault(x => x.HasQualifications() && x.IsReadyForTraining() && x.HasCompletedQualification(q));
                if (trainer == null) continue;
                withTrainer++;
                if (anyQ == null) { anyQ = q; anyTrainer = trainer; }
                var trainees = staff.Where(x => x != trainer && x.IsReadyForTraining() && q.ValidForExcludeIncomplete(x)).Take(want2).ToList();
                if (trainees.Count == 0 || (best != null && trainees.Count <= best.Count)) continue;
                bestQ = q; bestTrainer = trainer; best = trainees;
                if (best.Count >= want2) break;
            }
            // S59-1 (run 376, coop-gaps): trainees=2 waited the whole wait=150 for a second Psychiatry_1 pupil nobody was going to become
            // (the other doctor could not take the course; nobody was busy), then passed with 1 and train-drop failed. An explicit
            // trainees=N now gets N: the host hires applicants who can take the course (free qualification slot), a client waits only
            // while a possible pupil is busy, and the step fails with the reason when it still has fewer.
            bool exact = s.Opts.ContainsKey("trainees") && want2 > 1;
            if (exact)
            {
                int cap = room.FloorPlan != null ? room.FloorPlan.MaxCapacity : want2;
                if (want2 > cap) return StepResult.Fail("trainees=" + want2 + " but the training room holds " + cap + " pupil(s) (place-item trainee-desk in=Training first)");
                QualificationDefinition q0 = bestQ ?? anyQ; Staff t0 = bestTrainer ?? anyTrainer;
                int have = best != null ? best.Count : 0;
                if (q0 != null && have < want2)
                {
                    bool busy = staff.Any(x => x != t0 && !x.IsReadyForTraining() && q0.ValidForExcludeIncomplete(x));
                    float waitS = (float)s.OptNum("wait", 20), el = Steps.CurElapsed;
                    string why = have + " of " + want2 + " pupil(s) for " + Defs.Name(q0) + (busy ? " (a possible pupil is busy training)" : "");
                    if (!GameBridge.ClientLive && (!busy || el >= 10f))
                        why += "; " + TopUpPupils(l, q0, t0.Definition._type, want2 - have);
                    if (Steps.CurCtx != null) Steps.CurCtx.Note = why;
                    if (Steps.CurFirst || el - _trainLogAt >= 10f || el < _trainLogAt) { _trainLogAt = el; Log.Write("[coop] test bot: train-staff waiting (" + el.ToString("0", CultureInfo.InvariantCulture) + " s): " + why); }
                    bool canChange = busy || !GameBridge.ClientLive;   // a client cannot hire; only a busy pupil finishing changes its count
                    if (el < waitS && (canChange || el < 5f)) return StepResult.Pending;
                    return StepResult.Fail("trainees=" + want2 + ": only " + why + " after " + el.ToString("0", CultureInfo.InvariantCulture) + " s");
                }
            }
            if (best != null)
            {
                if (!exact && best.Count < want2 && Steps.CurElapsed < s.OptNum("wait", 20)) return StepResult.Pending;   // the others may still be busy
                Room r0 = room; QualificationDefinition q = bestQ; Staff trainer = bestTrainer; var trainees = best;
                int rid = Nid(r0), tid = Nid(trainer);
                var eids = trainees.Select(x => Nid(x)).ToList();
                if (GameBridge.Active && (rid == 0 || tid == 0 || eids.Contains(0)))
                {
                    // a just-hired pupil gets its NetId on a following frame
                    if (Steps.CurElapsed < s.OptNum("wait", 20)) { if (Steps.CurCtx != null) Steps.CurCtx.Note = "waiting for NetIds (a new hire?)"; return StepResult.Pending; }
                    return StepResult.Fail("an object has no NetId (room " + rid + ", trainer " + tid + ", trainees " + string.Join(",", eids.Select(x => x.ToString()).ToArray()) + ")");
                }
                // the intercept of TrainingMenu.OnStart builds these arguments
                bool block = GameBridge.Gate(ActionKind.TrainStaff, Intercepts.Args("room", Intercepts.S(rid), "course", Defs.Name(q), "trainer", Intercepts.S(tid), "trainees", string.Join(",", eids.Select(x => Intercepts.S(x)).ToArray())));
                if (!block) r0.GetComponent<RoomLogicTrainingRoom>().StartTraining(q, trainer, trainees);
                var logic = r0.GetComponent<RoomLogicTrainingRoom>();
                string got = !block && logic != null && logic.Pupils != null ? ", room now has " + logic.Pupils.Count + " pupil(s)" : "";
                if (exact && !block && logic != null && logic.Pupils != null && logic.Pupils.Count < want2)
                    return StepResult.Fail("trainees=" + want2 + ": started " + Defs.Name(q) + " but the room took only " + logic.Pupils.Count + " pupil(s)");
                return StepResult.Pass(Sent("course " + Defs.Name(q) + " in " + r0.Definition._type + ", trainer " + trainer.Definition._type + ", " + trainees.Count + " trainee(s)" + got));
            }
            return NoTrainPair(l, staff, want, courses, withTrainer, withPupil);
        }

        static float _trainLogAt = -1f;

        /// <summary>Host, train-staff trainees=N: hires up to <paramref name="need"/> applicants of the course's staff type who can take
        /// it (ValidForExcludeIncomplete: a free qualification slot, not already qualified) into the hospital, as the hire step does. With
        /// none in the pool, brings the next applicant in (and, with the pool full of unfit ones, rejects one to make room).</summary>
        static string TopUpPupils(Level l, QualificationDefinition q, StaffDefinition.Type type, int need)
        {
            JobApplicantPool pool = l.JobApplicantManager.GetJobApplicantPool(type);
            if (pool == null) return "no " + type + " applicant pool";
            int hired = 0;
            foreach (JobApplicant app in pool.Applicants.ToList())
            {
                if (hired >= need) break;
                if (app == null || app.Qualifications == null) continue;
                if (!q.ValidForExcludeIncomplete(type, app.MaxQualifications, app.Qualifications, l.Metagame, l)) continue;
                if (!l.FinanceManager.CanAfford(app.RecruitmentFee)) return "cannot afford a " + type + " applicant's fee " + app.RecruitmentFee;
                Room drop = Ops.HospitalRoom(l);
                if (drop == null) return "no room to drop a new hire into";
                Ops.SpawnHire(l, pool, app, drop);
                hired++;
            }
            if (hired > 0) { Ops.CloseTrainingMenus(); return "hired " + hired + " " + type + " applicant(s) who can take it"; }
            int n = pool.Applicants.Count;
            if (n > 0 && n >= pool.MaximumSize()) pool.RemoveApplicant(pool.Applicants[n - 1]);   // all unfit: make room for the next
            Ops.NudgeApplicant(pool);
            return "waiting for a " + type + " applicant who can take it (" + n + " in the pool, none fits; the clock must run)";
        }

        /// <summary>S51-2 (PC run 353, bad link): train-staff waited 90 s in silence. That run's random applicants all had every
        /// qualification slot filled (MaxQualifications = rank + 1), so no course had a pupil and none ever would. Say why every 10 s
        /// (and in the step's note for a timeout); skip when no staff member here can take any course and nobody is in a training mode
        /// change (only a new hire or promotion would change that), after a short settle for the host's frames.</summary>
        static StepResult NoTrainPair(Level l, List<Staff> staff, string want, int courses, int withTrainer, int withPupil)
        {
            int busy = staff.Count(x => !x.IsReadyForTraining()), full = staff.Count(x => x.Qualifications != null && x.Qualifications.Count >= x.MaxQualifications);
            string why = "no trainer+pupil pair here: " + staff.Count + " staff not leaving (" + busy + " training or being trained, " + full + " with every qualification slot full), "
                + courses + " course(s)" + (want.Length > 0 ? " matching '" + want + "'" : "") + ", " + withTrainer + " with a ready trainer, " + withPupil + " with a possible pupil";
            if (Steps.CurCtx != null) Steps.CurCtx.Note = why;
            if (Steps.CurFirst || Steps.CurElapsed - _trainLogAt >= 10f || Steps.CurElapsed < _trainLogAt) { _trainLogAt = Steps.CurElapsed; Log.Write("[coop] test bot: train-staff waiting (" + Steps.CurElapsed.ToString("0", CultureInfo.InvariantCulture) + " s): " + why); }
            if (withPupil == 0 && busy == 0 && Steps.CurElapsed >= 10f)
                return StepResult.Skip(why + "; no staff member here can take a course (hire staff with a free qualification slot)");
            return StepResult.Pending;   // a trainer or trainee may still be walking or busy (slow links): wait, the step timeout applies
        }

        // ---------------------------------------------------------------- assign-staff <StaffType> <RoomType>: drop a staff member into a room
        public static StepResult AssignStaff(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            Staff st = FindStaff(l, s.Arg(0), NthOpt(s));
            if (st == null) return StepResult.Fail("no staff '" + s.Arg(0) + "'");
            Room room = FindBuiltRoom(l, s.Arg(1), (int)s.OptNum("room-n", 0));
            if (room == null) return StepResult.Fail("no built room '" + s.Arg(1) + "'");
            Vector3 pos = room.FloorPlan.WorldBounds.Center.ToWorldPosition();
            int id = Nid(st);
            if (GameBridge.Active && id == 0) return StepResult.Fail("staff has no NetId");
            // CursorStaffHeld.DropComplete (private, needs the cursor) is intercepted by Bridge_StaffDropComplete: args staff + pos
            bool block = GameBridge.Gate(ActionKind.AssignStaffJob, Intercepts.Args("staff", Intercepts.S(id), "pos", Inv.V(pos)));
            if (!block)
            {
                st.Position = pos;   // the cursor has already put it there when DropComplete runs
                l.CharacterEvents.OnStaffDrop.InvokeSafe(st, room, false);
            }
            return StepResult.Pass(Sent(st.Definition._type + " dropped into " + room.Definition._type));
        }

        // ---------------------------------------------------------------- research select|shelve
        public static StepResult Research(StepCtx ctx)
        {
            StepLine s = ctx.Line;
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            string op = s.Arg(0).ToLowerInvariant();
            RoomItem item = null; ResearchProjectComponent comp = null;
            foreach (Room r in l.WorldState.AllRooms)
            {
                if (r.FloorPlan == null) continue;
                foreach (RoomItem it in r.FloorPlan.Items)
                {
                    var c = it.GetComponent<ResearchProjectComponent>();
                    if (c == null || !it.HasBeenPurchased) continue;
                    if (op == "shelve" ? c.Project == null : c.Project != null) continue;
                    item = it; comp = c; break;
                }
                if (item != null) break;
            }
            if (item == null && op == "shelve" && Client && ctx.Elapsed < Math.Min(15f, (float)ctx.Line.OptNum("wait", 15))) { ctx.Note = "waiting for the host's replay of the earlier research select to reach this copy"; return StepResult.Pending; }
            if (item == null) return StepResult.Fail(op == "shelve" ? "no research item has a project to shelve" : "no free research item (every research item is busy; shelve one first)");
            if (op == "shelve")
            {
                ResearchProject p = comp.Project;
                l.ResearchManager.RemoveResearchProject(p, item);   // Bridge_RemoveResearch
                return StepResult.Pass(Sent("shelved " + Defs.Name(p.Definition)));
            }
            if (op != "select") return StepResult.Fail("usage: research select|shelve");
            // Prefer a one-off project, so a later finish-research completes something slow.research counts (0.14.90 picked the
            // repeatable sandbox money grant first).
            ResearchProject proj = l.ResearchManager.GetAllProjectsForLevel(l).Where(p => !p.IsComplete() && p.Assigned.Count == 0)
                .OrderBy(p => p.Definition.Repeatable ? 1 : 0).FirstOrDefault();
            if (proj == null) return StepResult.Fail("no research project available");
            l.ResearchManager.AssignProject(proj, item);   // Bridge_AssignResearch
            return StepResult.Pass(Sent("selected " + Defs.Name(proj.Definition) + (proj.Definition.Repeatable ? " (repeatable: no one-off project available)" : "")));
        }

        // ---------------------------------------------------------------- marketing start|cancel
        public static StepResult Marketing(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            string op = s.Arg(0).ToLowerInvariant();
            foreach (Room r in l.WorldState.AllRooms)
            {
                if (r.FloorPlan == null) continue;
                foreach (RoomItem it in r.FloorPlan.Items)
                {
                    var c = it.GetComponent<MarketingCampaignComponent>();
                    if (c == null || !it.HasBeenPurchased) continue;
                    if (op == "cancel")
                    {
                        if (c.ActiveCampaign == null) continue;
                        c.EndCampaign(true);   // Bridge_EndCampaign
                        return StepResult.Pass(Sent("campaign cancelled"));
                    }
                    if (op != "start") return StepResult.Fail("usage: marketing start|cancel");
                    if (c.ActiveCampaign != null) continue;
                    MarketingCampaignDefinition def = l.MarketingManager.GetCampaigns(MarketingCampaignType.General).FirstOrDefault(d => l.FinanceManager.CanAfford(d.LaunchCost + d.MinDuration * d.MonthlySpend));
                    if (def == null) return StepResult.Fail("no affordable general marketing campaign");
                    c.StartCampaign(def, def.MinDuration);   // Bridge_StartCampaign
                    return StepResult.Pass(Sent("campaign " + def.GetType().Name + " for " + def.MinDuration + " month(s)"));
                }
            }
            return StepResult.Fail(op == "cancel" ? "no running campaign" : "no free marketing item");
        }

        // ---------------------------------------------------------------- loan take|repay
        public static StepResult Loan(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            string op = s.Arg(0).ToLowerInvariant();
            LoanManager lm = l.LoanManager;
            if (op == "take")
            {
                LoanOffer o = lm.Offers.FirstOrDefault(x => x.Available && !x.Active);
                if (o == null) return StepResult.Fail("no loan offer is available");
                o.Amount = o.MinLoanAmount;
                lm.TakeOutLoan(o);   // Bridge_TakeLoan
                return StepResult.Pass(Sent("loan " + lm.Offers.IndexOf(o) + " amount " + o.Amount));
            }
            if (op == "repay")
            {
                LoanOffer o = lm.Offers.FirstOrDefault(x => x.Active);
                if (o == null) return StepResult.Fail("no active loan to repay");
                lm.RepayLoan(o);   // Bridge_RepayLoan
                return StepResult.Pass(Sent("repay loan " + lm.Offers.IndexOf(o)));
            }
            return StepResult.Fail("usage: loan take|repay");
        }

        // ---------------------------------------------------------------- policy <Name> <value>
        public static StepResult Policy(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            PropertyInfo p = typeof(HospitalPolicy).GetProperty(s.Arg(0), BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (p == null || !p.CanWrite) return StepResult.Fail("unknown policy '" + s.Arg(0) + "' (DiagnosisCertainty, AutoSendForTreatment, QueueWarningLength, StaffLeaveRooms, StaffTrainingRequests, StaffPromotion)");
            object cur = p.GetValue(l.HospitalPolicy, null), val;
            string t = s.Arg(1);
            if (p.PropertyType == typeof(bool)) val = t.Length > 0 ? (object)(t != "0" && t.ToLowerInvariant() != "false") : !(bool)cur;
            else if (p.PropertyType == typeof(int)) val = (int)Num(t, (int)cur + 1);
            else if (p.PropertyType == typeof(float)) val = (float)Num(t, Math.Min(1.0, (float)cur + 0.1));
            else return StepResult.Fail("unsupported policy type " + p.PropertyType);
            if (val.Equals(cur)) return StepResult.Skip(p.Name + " is already " + cur);
            p.SetValue(l.HospitalPolicy, val, null);   // PolicyGate prefixes on the setters
            return StepResult.Pass(Sent(p.Name + " " + cur + " -> " + val));
        }

        // ---------------------------------------------------------------- policy-ui <Name> [value]
        // S43-2: the policy menu the way a player uses it. Opens the overview (HospitalHUDManager.ShowOverviewMenu, what the HUD's overview
        // button does), presses its Policy tab (OverviewMenu.PressTabButton -> the tab button's onPrimaryDown), then sets the menu's own
        // Slider.value / Toggle.isOn: Unity's drag / click paths end in the same setters, which fire onValueChanged, i.e. the
        // PolicyTabOverviewPanel delegate that writes HospitalPolicy (and so reaches the mod's PolicyGate setter hooks). Closes the menu
        // with its close button's handler (OverviewMenu.OnCloseButton).
        static readonly Dictionary<string, string> PolicyWidgets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "DiagnosisCertainty", "_sliderDiagnosisThreshold" }, { "QueueWarningLength", "_sliderQueueWarningLength" },
            { "AutoSendForTreatment", "_toggleAutoSendTreatment" }, { "StaffLeaveRooms", "_toggleStaffLeaveRooms" },
            { "StaffTrainingRequests", "_toggleStaffTrainingRequests" }, { "StaffPromotion", "_toggleStaffPromotions" },
        };

        public static StepResult PolicyUi(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            string widget;
            if (!PolicyWidgets.TryGetValue(s.Arg(0), out widget)) return StepResult.Fail("unknown policy '" + s.Arg(0) + "' (" + string.Join(", ", PolicyWidgets.Keys.ToArray()) + ")");
            PropertyInfo p = typeof(HospitalPolicy).GetProperty(s.Arg(0), BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            object cur = p.GetValue(l.HospitalPolicy, null);
            var hud = l.HospitalHUDManager; if (hud == null) return StepResult.Fail("no HospitalHUDManager");
            var overview = l.HUD.FindMenu<TH20.UI.OverviewMenu>();
            bool opened = false;
            if (overview == null || overview.IsClosed() || overview.IsClosing())
            {
                hud.ShowOverviewMenu(false, false);
                overview = l.HUD.FindMenu<TH20.UI.OverviewMenu>(); opened = true;
                if (overview == null) return StepResult.Fail("the overview menu did not open");
            }
            string result;
            try
            {
                overview.PressTabButton(TH20.UI.OverviewMenu.Mode.Policy);
                var panels = overview.GetComponentsInChildren<TH20.UI.PolicyTabOverviewPanel>(true);
                if (panels == null || panels.Length == 0) return StepResult.Fail("no PolicyTabOverviewPanel under the overview menu");
                object w = Refl.Get(panels[0], widget);
                string t = s.Arg(1);
                var toggle = w as UnityEngine.UI.Toggle;
                var slider = w as UnityEngine.UI.Slider;
                if (toggle != null)
                {
                    bool want = t.Length > 0 ? (t != "0" && t.ToLowerInvariant() != "false") : !toggle.isOn;
                    if (want == toggle.isOn) return StepResult.Skip(p.Name + " is already " + cur + " (toggle " + toggle.isOn + ")");
                    if (!toggle.IsInteractable()) return StepResult.Fail(p.Name + ": the toggle is not interactable");
                    toggle.isOn = want;   // Toggle.OnPointerClick -> InternalToggle -> isOn = !isOn
                }
                else if (slider != null)
                {
                    float want = (float)Num(t, slider.value + 1);
                    if (slider.wholeNumbers) want = Mathf.Round(want);
                    want = Mathf.Clamp(want, slider.minValue, slider.maxValue);
                    if (Math.Abs(want - slider.value) < 0.0001f) return StepResult.Skip(p.Name + " is already " + cur + " (slider " + slider.value + ")");
                    if (!slider.IsInteractable()) return StepResult.Fail(p.Name + ": the slider is not interactable");
                    slider.value = want;   // a drag ends in Slider.Set(value) too
                }
                else return StepResult.Fail(widget + " is " + (w == null ? "null" : w.GetType().Name) + ", not a Toggle or Slider");
                object now = p.GetValue(l.HospitalPolicy, null);
                if (now.Equals(cur)) return StepResult.Fail(p.Name + " stayed " + cur + " after the menu change (the panel's handler did not write it)");
                result = "policy menu: " + p.Name + " " + cur + " -> " + now;
            }
            finally
            {
                if (opened) try { Refl.Call(overview, "OnCloseButton"); } catch (Exception ex) { TestBot.Out("policy-ui: close failed: " + ex.Message); }
            }
            return StepResult.Pass(Sent(result + (opened ? " (menu opened and closed)" : "")));
        }

        // ---------------------------------------------------------------- cosmetic <RoomType> floor|wall
        public static StepResult Cosmetic(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            Room r = FindBuiltRoom(l, s.Arg(0), NthOpt(s));
            if (r == null) return StepResult.Fail("no built room '" + s.Arg(0) + "'");
            RoomVisualOverridesDatabase db = l.Config.GetRoomVisualOverridesDatabase();
            if (db == null) return StepResult.Fail("no room visual overrides database");
            bool floor = s.Arg(1).ToLowerInvariant() != "wall";
            CosmeticGate.Scope++;   // what RoomCustomisationMenu.SelectRow's prefix does
            try
            {
                if (floor)
                {
                    var pick = db.FloorVisualOverrideDefinitions.FirstOrDefault(d => d != null && !ReferenceEquals(d, r.FloorPlanVisual.FloorVisualOverride) && l.Metagame.HasUnlocked(d));
                    if (pick == null) return StepResult.Skip("no other unlocked floor");
                    r.FloorPlanVisual.FloorVisualOverride = pick;
                    return StepResult.Pass(Sent(r.Definition._type + " floor " + pick.name));
                }
                var wp = db.WallVisualOverrideDefinitions.FirstOrDefault(d => d != null && !ReferenceEquals(d, r.FloorPlanVisual.WallVisualOverride) && l.Metagame.HasUnlocked(d));
                if (wp == null) return StepResult.Skip("no other unlocked wall");
                r.FloorPlanVisual.WallVisualOverride = wp;
                return StepResult.Pass(Sent(r.Definition._type + " wall " + wp.name));
            }
            finally { if (CosmeticGate.Scope > 0) CosmeticGate.Scope--; }
        }

        // ---------------------------------------------------------------- accept-objective: the first optional objective offer in the inbox (critical=0 in scenarios)
        public static StepResult AcceptObjective(StepLine s)
        {
            Level l = Lv; if (l == null) return StepResult.Fail("not in a level");
            // inbox, popups and the open message: a fresh offer sits in the popups (PC run: on B for 20 s, never in the inbox list)
            var box = l.Notifications;
            var all = new List<NotificationMessage>(box.NotificationMessages);
            var pop = Refl.Get(box, "_popupMessages") as List<NotificationMessage>;
            if (pop != null) all.AddRange(pop);
            if (box.OpenMessage != null) all.Add(box.OpenMessage);
            foreach (NotificationMessage m in all)
            {
                var offer = m as NotificationOptionalObjective;
                if (offer == null || offer.Delegate == null || offer.HasBeenDestroyed()) continue;
                offer.Delegate(0);   // OnDecision(0), patched by Bridge_OptionalObjectiveAnswer
                if (!Client) l.Notifications.Remove(offer);
                return StepResult.Pass(Sent("objective offer accepted: " + offer.GetType().Name));
            }
            if (s.Opts.ContainsKey("wait")) return Steps.Waiting(s, "no optional objective is on offer");   // career: offers come over time
            return StepResult.Skip("no optional objective is on offer");
        }

        static double Num(string t, double d) { double v; return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : d; }
    }
}
