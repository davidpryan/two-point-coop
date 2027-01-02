using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TH20;
using TwoPointCoop.Mod.Bridge;
using UnityEngine;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>Host-side steps for the join/resync edge cases (docs/GAPS-REVIEW.md sweep 5): a room held open in blueprint edit, a staff
    /// member on the cursor, a new hire on the cursor. Each calls what the UI calls (BuildingLogic, CharacterEvents.OnStaffPickup /
    /// OnStaffHireEvent, the drop sequence of CursorStaffHeld.CursorUpdate). Scenario: tests/scenarios/coop-joinedge.txt.</summary>
    public static class JoinEdgeOps
    {
        static Staff _newHire; static JobApplicant _newApplicant;

        /// <summary>edit-room-accept: the editor's accept button (BuildingLogic.TryAcceptRoomChanges), then waits for the editor to close.
        /// The edit lock is released by the bridge's EditTick.</summary>
        public static StepResult EditAccept(StepCtx c)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            var bl = l.BuildingLogic;
            bool open = bl.CurrentState == BuildingLogic.State.EditRoomBlueprint || bl.CurrentState == BuildingLogic.State.EditRoomObjects;
            if (c.First)
            {
                if (!open) return StepResult.Fail("no room edit is open (state " + bl.CurrentState + ")");
                c.State["from"] = bl.CurrentState.ToString();
                bl.TryAcceptRoomChanges();
                return StepResult.Pending;
            }
            if (open) { c.Note = "waiting for the editor to close (a confirm popup would hold it)"; return StepResult.Pending; }
            if (c.Elapsed < 1f) return StepResult.Pending;   // EditTick releases the lock a frame later
            return StepResult.Pass("accepted the " + c.Get<string>("from", "") + " edit, editor closed");
        }

        /// <summary>edit-room-delete [ItemDef|any]: in an open blueprint edit, deletes the first purchased, sellable item of the blueprint
        /// (definition name, or any non-required one, else one of a required group that keeps another) the way CursorRoomBuild's delete click does (BuildEvents.OnCursorDeleteObject). On a
        /// client the local refund is dropped; the host refunds it when it applies the EditRoom (S25-E1). Both roles.</summary>
        public static StepResult EditDelete(StepCtx c)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            var bl = l.BuildingLogic;
            if (bl.CurrentState != BuildingLogic.State.EditRoomBlueprint) return StepResult.Fail("no blueprint edit is open (state " + bl.CurrentState + ")");
            BlueprintFloorPlan bp = bl.CurrentBlueprintFloorPlan; if (bp == null) return StepResult.Fail("no blueprint floor plan");
            string want = c.Line.Arg(0); bool any = want.Length == 0 || want == "any";
            RoomItem pick = null, spare = null;
            foreach (RoomItem it in bp.Items.ToArray())
            {
                var d = it.Definition as RoomItemDefinition;
                // a blueprint copy need not carry HasBeenPurchased (PC run 0.14.69: "no purchased, sellable 'any' item" with a bench
                // placed): the host refunds the old room's bought item the edit drops (S25-E1) whatever the copy's flag says
                if (d == null || it.Cost == 0 || it.IsHospitalWindow || !d.CanBeSold()) continue;
                if (!any && !string.Equals(Defs.Name(d), want, StringComparison.OrdinalIgnoreCase)) continue;
                if (any && bp.Definition.IsRequiredItem(d))
                {
                    // a required group's item is fine to delete while another of the group stays (PC run 0.14.71: place-item put a
                    // second Filing Cabinet in the GP office, a required group there, and "any" found nothing else to delete)
                    if (spare == null && RequiredGroupCount(bp, d) >= 2) spare = it;
                    continue;
                }
                pick = it; break;
            }
            if (pick == null) pick = spare;
            if (pick == null)
            {
                var seen = bp.Items.Select(it => Defs.Name(it.Definition) + (it.HasBeenPurchased ? "+p" : "") + "/" + it.Cost).ToArray();
                return StepResult.Fail("no sellable '" + (any ? "any" : want) + "' item in the blueprint (items: " + string.Join(", ", seen) + ")");
            }
            string name = Defs.Name(pick.Definition);
            l.BuildEvents.OnCursorDeleteObject.InvokeSafe(pick);
            return bp.Items.Contains(pick) ? StepResult.Fail("the delete did not take (" + name + " still in the blueprint)") : StepResult.Pass("deleted " + name + " from the blueprint");
        }

        /// <summary>How many items of the blueprint belong to the room's required group that holds this definition.</summary>
        static int RequiredGroupCount(BlueprintFloorPlan bp, RoomItemDefinition d)
        {
            RequiredItem g = bp.Definition.GetRequiredItem(d);
            if (g == null) return 0;
            int n = 0;
            foreach (RoomItem it in bp.Items) if (it != null && it.Definition != null && g.Contains(it.Definition)) n++;
            return n;
        }

        /// <summary>pick-up-staff [StaffType] [n=0]: the inspector's pick-up button (CharacterEvents.OnStaffPickup(staff, null)); the game
        /// pushes CursorStaffHeld and adds StaffPickedUpState. Host only.</summary>
        public static StepResult PickUpStaff(StepCtx c)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            if (GameBridge.ClientLive) return StepResult.Skip("host-side step");
            string type = c.Line.Arg(0);
            int want = (int)c.Line.OptNum("n", 0), k = 0;
            Staff pick = null;
            foreach (Staff s in l.CharacterManager.StaffMembers.ToArray())
            {
                if (type.Length > 0 && type != "any" && !string.Equals(s.Definition._type.ToString(), type, StringComparison.OrdinalIgnoreCase)) continue;
                if (!s.CanPickup() || s.GetComponent<StaffPickedUpState>() != null) continue;
                if (k++ == want) { pick = s; break; }
            }
            if (pick == null) { c.Note = "no staff member of type '" + type + "' that can be picked up yet (busy: InteractionInterruptable)"; return StepResult.Pending; }   // a doctor mid-consultation cannot be picked up: wait for a free moment (the step's timeout decides)
            l.CharacterEvents.OnStaffPickup.InvokeSafe(pick, null);
            bool ok = pick.GetComponent<StaffPickedUpState>() != null;
            return ok ? StepResult.Pass("picked up " + pick.Definition._type + " (game id " + pick.ID + ") onto the cursor") : StepResult.Fail("the pick-up did not take (no StaffPickedUpState)");
        }

        /// <summary>drop-staff [room=<RoomType>] [n=0]: lets go of the carried staff member the way CursorStaffHeld.CursorUpdate does on a
        /// click in a room: RequestExit, OnRequestStaffDrop, pop the cursor mode; the exit animation then ends in OnStaffDrop. Without
        /// room= the staff goes into the first built room. Passes when the pickup state is gone.</summary>
        public static StepResult DropStaff(StepCtx c) { return Drop(c, false); }

        /// <summary>hire-hold [StaffType]: the hire button (CharacterEvents.OnStaffHireEvent) for the first applicant of the pool: the new
        /// hire is spawned and held on the cursor, not hired yet. Host only.</summary>
        public static StepResult HireHold(StepCtx c)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            if (GameBridge.ClientLive) return StepResult.Skip("host-side step");
            StaffDefinition.Type type;
            try { type = (StaffDefinition.Type)Enum.Parse(typeof(StaffDefinition.Type), Mapped(c.Line.Arg(0, "Doctor")), true); }
            catch (Exception) { return StepResult.Fail("unknown staff type '" + c.Line.Arg(0) + "'"); }
            JobApplicantPool pool = l.JobApplicantManager.GetJobApplicantPool(type);
            if (pool.Applicants.Count == 0) { if (c.Line.Opt("fast") != "0") Ops.NudgeApplicant(pool); return StepResult.Pending; }   // the pool fills over game time (nudged, as hire)
            JobApplicant app = pool.Applicants[0];
            if (!l.FinanceManager.CanAfford(app.RecruitmentFee)) return StepResult.Fail("cannot afford fee " + app.RecruitmentFee);
            int n0 = l.CharacterManager.StaffMembers.Count;
            l.CharacterEvents.OnStaffHireEvent(app);
            _newApplicant = app;
            _newHire = l.CharacterManager.StaffMembers.ToArray().FirstOrDefault(s => { var p = s.GetComponent<StaffPickedUpState>(); return p != null && !p.Exiting && IsNew(p); });
            if (_newHire == null) return StepResult.Fail("the new hire is not on the cursor");
            return StepResult.Pass("new " + type + " on the cursor, not hired (staff list " + n0 + " -> " + l.CharacterManager.StaffMembers.Count + ")");
        }

        /// <summary>fill-applicants [StaffType] [n]: host only, test speed-up. Waits until the pool holds at least n applicants (1 by
        /// default, at most the pool's size), pulling the next-applicant timer in each tick so the game adds them (the clock must run),
        /// so a client's hire or reject step after it doesn't wait for the pool to refill.</summary>
        public static StepResult FillApplicants(StepCtx c)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            if (GameBridge.ClientLive) return StepResult.Skip("host-side step");
            StaffDefinition.Type type;
            try { type = (StaffDefinition.Type)Enum.Parse(typeof(StaffDefinition.Type), Mapped(c.Line.Arg(0, "Doctor")), true); }
            catch (Exception) { return StepResult.Fail("unknown staff type '" + c.Line.Arg(0) + "'"); }
            int want;
            if (!int.TryParse(c.Line.Arg(1, "1"), out want) || want < 1) return StepResult.Fail("usage: fill-applicants <StaffType> [n>=1]");
            JobApplicantPool pool = l.JobApplicantManager.GetJobApplicantPool(type);
            want = Math.Min(want, pool.MaximumSize());
            if (pool.Applicants.Count >= want) return StepResult.Pass(type + " pool holds " + pool.Applicants.Count);
            Ops.NudgeApplicant(pool);
            c.Note = "waiting for " + want + " " + type + " applicant(s), " + pool.Applicants.Count + " now (the clock must run)";
            return StepResult.Pending;
        }

        /// <summary>hire-place [room=<RoomType>]: places the held new hire (OnStaffHired with the fee, then OnRequestStaffDrop), as the click does.</summary>
        public static StepResult HirePlace(StepCtx c) { return Drop(c, true); }

        static StepResult Drop(StepCtx c, bool hire)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            if (GameBridge.ClientLive) return StepResult.Skip("host-side step");
            Staff staff = hire ? _newHire : l.CharacterManager.StaffMembers.ToArray().FirstOrDefault(s => { var p = s.GetComponent<StaffPickedUpState>(); return p != null && !p.Exiting; });
            if (c.First)
            {
                if (staff == null) return StepResult.Fail(hire ? "no new hire is held (run hire-hold first)" : "no staff member is on the cursor (run pick-up-staff first)");
                var comp = staff.GetComponent<StaffPickedUpState>();
                if (comp == null) return StepResult.Fail("the held staff member has no pickup state");
                Room room = ActionOps.FindBuiltRoom(l, c.Line.Opt("room"), (int)c.Line.OptNum("n", 0));
                if (room == null) return StepResult.Fail("no built room to drop into");
                comp.SetPosition(RoomAlgorithms.GetRandomSpawnPositionForCharacter(room.FloorPlan));
                comp.RequestExit();
                if (hire) l.CharacterEvents.OnStaffHired.InvokeSafe(staff, _newApplicant, _newApplicant.RecruitmentFee);
                l.CharacterEvents.OnRequestStaffDrop.InvokeSafe(staff, room);
                l.CursorManager.PopMode<CursorStaffHeld>();
                c.State["room"] = room.Definition._type.ToString();
                return StepResult.Pending;
            }
            bool gone = staff == null || staff.GetComponent<StaffPickedUpState>() == null;
            if (!gone) { c.Note = "waiting for the exit animation to finish"; return StepResult.Pending; }
            if (hire) { _newHire = null; _newApplicant = null; }
            return StepResult.Pass((hire ? "hired and placed into " : "dropped into ") + c.Get<string>("room", "?"));
        }

        /// <summary>pick-up-item &lt;Item&gt; [n=0]: the move tool's click on a placed corridor item (BuildEvents.StartItemEdit, as
        /// CursorDragSelect does); the item goes onto this copy's cursor. Either role: on a client Bridge_StartItemEdit asks the host to
        /// hold the item for this player. Passes when the item is on the cursor.</summary>
        public static StepResult PickUpItem(StepCtx c)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            CursorRoomItem cur;
            if (!c.First)
            {
                RoomItem held = GameBridge.HeldItemForBot(out cur);
                return held != null ? StepResult.Pass("holding " + Ops.SafeName(held.Definition as RoomItemDefinition) + " (game id " + held.ID + ") on the cursor") : StepResult.Fail("the pickup did not take (no item on the cursor)");
            }
            if (GameBridge.HeldItemForBot(out cur) != null) return StepResult.Fail("an item is already on the cursor");
            string why;
            RoomItem item = FindPlaced(l, c.Line.Arg(0), (int)c.Line.OptNum("n", 0), out why);
            if (item == null) return StepResult.Fail(why);
            _picked = item; _pickedFrom = item.WorldPosition; _pickedRot = item.Rotation; _pickedRoom = item.OwningRoom;   // a later move-item puts this one down (it is already on the cursor)
            l.BuildEvents.StartItemEdit(item, item.OwningRoom);
            return StepResult.Pending;   // checked on the next poll: the cursor mode is pushed this frame
        }

        static RoomItem _picked; static Vector3 _pickedFrom; static float _pickedRot; static Room _pickedRoom;

        /// <summary>move-item &lt;Item&gt; [n=0] [expect=refused] (either role; on a client the place becomes a MoveItem request): picks the placed item up like pick-up-item and puts it down one to three tiles
        /// away through the cursor's own PlaceItem (Bridge_PlaceItem raises the MoveItem), then closes the cursor as CursorUpdate does
        /// after a place. A refused pickup (a client is moving that item: HostPickupConflict) is retried every 2 s until the timeout,
        /// so a hold a client lost with a resync shows as a timeout here. With no free spot nearby it is put back where it was.
        /// expect=refused: passes on the first refused pickup (another player holds the item); an allowed pickup is put back and fails.
        /// same-spot (second argument): puts it down exactly where it stood, same facing, through the cursor's ValidatePlacement and
        /// PlaceItem as a player's drop (GameBridge.MoveIsNoOp on the host); plan=neighbour (client only) first hands the cursor the
        /// floor plan of the room next to the item (CursorRoomItem.SetFloorPlanEditing, as UpdateRoomPlacingItemIn does when the cursor
        /// crosses into that room: PC run 347). Steps.cs then checks the item is back unchanged (SameSpotCheck).</summary>
        public static StepResult MoveItem(StepCtx c)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            bool wantRefusal = string.Equals(c.Line.Opt("expect"), "refused", StringComparison.OrdinalIgnoreCase);
            bool sameSpot = IsSameSpot(c);
            CursorRoomItem cur;
            RoomItem held = GameBridge.HeldItemForBot(out cur);
            if (held != null && c.Get<RoomItem>("item") == null && ReferenceEquals(held, _picked) && !wantRefusal)
            {
                // the item a pick-up-item step left on the cursor: put that one down (no second pickup)
                c.State["item"] = held; c.State["from"] = _pickedFrom; c.State["rot"] = _pickedRot; c.State["room0"] = _pickedRoom; _picked = null;
            }
            if (held == null)
            {
                if (c.Elapsed < c.Get<float>("next")) return StepResult.Pending;
                c.State["next"] = c.Elapsed + 2f;
                string why;
                RoomItem item = c.Line.Opt("pick") == "lowest" ? Ops.FindPlacedLowest(l, c.Line.Arg(0), out why) : FindPlaced(l, c.Line.Arg(0), (int)c.Line.OptNum("n", 0), out why);
                if (item == null) return StepResult.Fail(why);
                c.State["tries"] = c.Get<int>("tries") + 1;
                c.State["rot"] = item.Rotation; c.State["room0"] = item.OwningRoom;
                l.BuildEvents.StartItemEdit(item, item.OwningRoom);
                if (GameBridge.HeldItemForBot(out cur) == null)
                {
                    if (wantRefusal) return StepResult.Pass("pickup refused as expected (another player is moving that item)");
                    c.Note = "the pickup was refused " + c.Get<int>("tries") + " time(s) (a client still holds the item?)"; return StepResult.Pending;
                }
                c.State["item"] = item; c.State["from"] = item.WorldPosition;
                return StepResult.Pending;   // the cursor validates on its own update first
            }
            if (!ReferenceEquals(held, c.Get<RoomItem>("item"))) return StepResult.Fail("another item is on the cursor");
            Vector3 from = c.Get<Vector3>("from");
            if (sameSpot && !wantRefusal) return PlaceSameSpot(c, l, held, cur, from);
            string where = null;
            foreach (Vector3 off in Offsets())
            {
                held.WorldPosition = from + off;
                if ((bool)Refl.Call(cur, "ValidatePlacement", false, true)) { where = off.x + "," + off.z; break; }
            }
            if (wantRefusal) where = null;   // allowed although it should not be: put it back where it was, then fail
            if (where == null) { held.WorldPosition = from; where = "0,0 (no free spot nearby)"; }
            bool placed = (bool)Refl.Call(cur, "PlaceItem");
            if (!placed) return StepResult.Fail("the cursor refused the place (a client is editing the room?)");
            Refl.Call(cur, "CancelItem", false);
            if (wantRefusal) return StepResult.Fail("the pickup was allowed (expected a refusal: another player should be moving that item); put back");
            return StepResult.Pass("moved " + Ops.SafeName(held.Definition as RoomItemDefinition) + " by " + where + " after " + c.Get<int>("tries") + " pickup(s)");
        }

        public static bool IsSameSpot(StepCtx c) { return string.Equals(c.Line.Arg(1), "same-spot", StringComparison.OrdinalIgnoreCase); }

        static StepResult PlaceSameSpot(StepCtx c, Level l, RoomItem held, CursorRoomItem cur, Vector3 from)
        {
            float rot = c.State.ContainsKey("rot") ? c.Get<float>("rot") : held.Rotation;
            string plan = "its own floor plan";
            if (string.Equals(c.Line.Opt("plan"), "neighbour", StringComparison.OrdinalIgnoreCase))
            {
                if (!GameBridge.ClientLive) plan = "its own floor plan (plan=neighbour is client-only: the host's own place would really put it into that plan)";
                else
                {
                    Room nb = NeighbourRoom(l, held, from, c.Get<Room>("room0"));
                    if (nb == null) plan = "its own floor plan (no neighbouring room next to it)";
                    else
                    {
                        Refl.Call(cur, "SetFloorPlanEditing", nb.FloorPlan, nb.FloorPlanVisual);
                        plan = "the neighbouring " + nb.Definition._type + "'s floor plan";
                    }
                }
            }
            held.Rotation = rot; held.WorldPosition = from;   // the cursor's own update may have dragged it since the pickup
            bool valid = (bool)Refl.Call(cur, "ValidatePlacement", false, true);
            held.Rotation = rot; held.WorldPosition = from;
            bool placed = (bool)Refl.Call(cur, "PlaceItem");
            if (!placed) return StepResult.Fail("the cursor refused the place (a client is editing the room?)");
            Refl.Call(cur, "CancelItem", false);
            c.State["ssItem"] = held; c.State["ssFrom"] = from; c.State["ssRot"] = rot;
            return StepResult.Pass("put " + Ops.SafeName(held.Definition as RoomItemDefinition) + " down where it stood on " + plan + " (cursor check " + (valid ? "valid" : "invalid") + ")");
        }

        /// <summary>A built room other than <paramref name="own"/> within three tiles of the spot (the room the cursor would cross into).</summary>
        static Room NeighbourRoom(Level l, RoomItem item, Vector3 at, Room own)
        {
            if (own == null) own = item.OwningRoom;
            foreach (Vector3 off in Offsets())
            {
                Room r = l.WorldState.GetRoomAtWorldCoord(at + off, true, false);
                if (r != null && !ReferenceEquals(r, own) && r.FloorPlan != null && !(r.FloorPlan is BlueprintFloorPlan) && r.FloorPlanVisual != null
                    && own != null && own.FloorPlan != null && ReferenceEquals(r.FloorPlan.HospitalMap, own.FloorPlan.HospitalMap)) return r;
            }
            return null;
        }

        /// <summary>move-item ... same-spot: after the place (and, on a client, the host's accept and replay), the item is on a floor
        /// plan again, in the room it stood in, at the same world spot and facing. Waits up to 5 s for the replay to land.</summary>
        public static StepResult SameSpotCheck(StepCtx c, Func<StepResult> place)
        {
            if (!c.State.ContainsKey("ssDone"))
            {
                StepResult r = place();
                if (r.Outcome != Outcome.Pass) return r;
                c.State["ssDone"] = r.Message; c.State["ssAt"] = c.Elapsed;
            }
            var item = c.Get<RoomItem>("ssItem"); Room room0 = c.Get<Room>("room0");
            if (item == null) return StepResult.Fail("same-spot: no item recorded");
            Vector3 d = Vector3.zero; float dr = 0; bool on = false, sameRoom = false;
            try
            {
                on = item.FloorPlan != null && item.FloorPlan.Items.Contains(item);
                d = item.WorldPosition - c.Get<Vector3>("ssFrom"); dr = Mathf.Abs(Mathf.DeltaAngle(item.Rotation, c.Get<float>("ssRot")));
                sameRoom = room0 == null || ReferenceEquals(item.OwningRoom, room0);
            }
            catch (Exception) { }
            bool ok = on && sameRoom && d.sqrMagnitude < 0.0025f && dr < 0.5f;
            string state = "on a floor plan " + on + ", same room " + sameRoom + ", moved " + d.magnitude.ToString("0.###") + ", turned " + dr.ToString("0.#");
            if (ok) return StepResult.Pass(c.Get<string>("ssDone") + "; unchanged (" + state + ")");
            if (c.Elapsed - c.Get<float>("ssAt") < 5f) { c.Note = "waiting for the item to stand where it was (" + state + ")"; return StepResult.Pending; }
            return StepResult.Fail(c.Get<string>("ssDone") + "; but the item changed: " + state);
        }

        static IEnumerable<Vector3> Offsets()
        {
            for (int d = 1; d <= 3; d++)
            {
                yield return new Vector3(d, 0, 0); yield return new Vector3(-d, 0, 0);
                yield return new Vector3(0, 0, d); yield return new Vector3(0, 0, -d);
            }
        }

        /// <summary>The n-th placed, non-blueprint item of that kind on a hospital floor plan that the move tool can pick up.</summary>
        static RoomItem FindPlaced(Level l, string name, int n, out string why)
        {
            why = null;
            RoomItemDefinition def = Ops.FindItem(name);
            if (def == null) { why = "unknown item '" + name + "'"; return null; }
            int k = 0;
            var rooms = new List<Room>();
            foreach (HospitalMap hm in l.WorldState.HospitalMaps) if (hm.Room != null) rooms.Add(hm.Room);   // corridors first
            foreach (Room r in l.WorldState.AllRooms) if (!rooms.Contains(r)) rooms.Add(r);
            foreach (Room room in rooms)
            {
                if (room == null || room.FloorPlan == null || room.FloorPlan is BlueprintFloorPlan) continue;
                if (room.Definition.UseBlueprintEditMode(def)) continue;
                foreach (RoomItem it in room.FloorPlan.Items.ToArray())
                    if (ReferenceEquals(it.Definition, def) && k++ == n) return it;
            }
            why = "no placed '" + Ops.SafeName(def) + "' (n=" + n + ") outside blueprint rooms";
            return null;
        }

        static bool IsNew(StaffPickedUpState p)
        {
            try { return (bool)AccessTools.Field(typeof(StaffPickedUpState), "_newCharacter").GetValue(p); } catch (Exception) { return false; }
        }

        static string Mapped(string s)
        {
            switch ((s ?? "").ToLowerInvariant()) { case "receptionist": return "Assistant"; case "gp": return "Doctor"; case "cleaner": return "Janitor"; }
            return s ?? "";
        }
    }
}
