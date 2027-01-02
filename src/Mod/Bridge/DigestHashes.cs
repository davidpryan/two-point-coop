using System;
using System.Collections.Generic;
using System.Linq;
using TH20;
using TwoPointCoop.Core;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    // The stronger out-of-step check (docs/GAPS-REVIEW.md R1 follow-up). The digest used to count things only; these keys hash state
    // that changes only through request-first actions or host decisions (never optimistic writes, never a copy's own clock or sim), so
    // two copies at the same stream number hold exactly the same values. Left out on purpose: policy (compared by slow.policy, S56-1), prices, cosmetics, job
    // exclusions (optimistic: the requester shows its value before the host answers), money, dates, stats, positions of characters.
    // [IL] only.
    //
    //   world.itemhash   every counted placed item (SimItems.Counted, the test the item counts use): definition, half-tile x/z,
    //                    whole-degree rotation (DigestLines.Item). Sorted, so list order never matters.
    //   world.research   research desks (items with a ResearchProjectComponent): the same item line + the assigned project.
    //                    Assign/remove are actions; completion is the host's "research" decision (CompleteResearchProject is blocked
    //                    on clients, SimProgress.cs).
    //   world.plots      HospitalPlot.Bought per plot index (BuyPlot/SellPlot actions). Not Built: building runs on each copy's clock.
    //   world.loans      LoanOffer.Active per offer (TakeLoan/RepayLoan). Not the amount (LoanOffer.Amount is the take dialog's slider
    //                    value, written by the UI) nor the months left (each copy's own month tick; a clock correction from the host
    //                    can skip one). The final monthly repayment (LoanManager.OnTimelineUpdated -> MakeMonthlyPayment ->
    //                    RepayLoan) ends a loan on each copy's own month tick: a difference of at most the clock lag, once per loan.
    //   world.prices     PriceModifiers entries other than 0, "Type/Name=value" (SetPrice actions; S53-1).
    //   people.salaries  Staff.GetSalary per staff member with a NetId (SetSalary/PromoteStaff/HireStaff actions, the "autopromote"
    //                    decision). The host's new hire still on the cursor is left out, as for people.staff.
    //
    // Held items. A placed item lifted by BuildEvents.StartItemEdit (a move in progress) is off its floor plan on the copy that holds
    // it (BuildEvents.cs:368), while every other copy still has it in place. The item counts simply lose it on the holder's copy; here
    // the held item is hashed where it was lifted from (MoveOrigin, recorded by Bridge_StartItemEdit on host and clients), which is
    // where every other copy has it. A room in blueprint edit is taken out of WorldState.AllRooms on the editor's copy only
    // (BuildingLogic.TransitionToEditRoomBlueprintState :219, items stay on its floor plan): it is put back into the walk here.

    public sealed partial class GameBridge
    {
        // Sweep 11 (performance): the lists are reused, each item's line is kept while it is unchanged (ItemLineCache) and a hash whose
        // lines are the same as last second is not sorted and computed again (LineHasher). The values are the same as before.
        readonly List<string> _dhItems = new List<string>(), _dhDesks = new List<string>(), _dhPay = new List<string>(), _dhPrices = new List<string>();
        readonly ItemLineCache _dhLines = new ItemLineCache();
        readonly LineHasher _dhItemHash = new LineHasher(), _dhDeskHash = new LineHasher(), _dhPayHash = new LineHasher();

        void DigestHashes(IDictionary<string, string> d)
        {
            var ws = Game.WorldState; var lv = Game.Level;
            if (ws == null || lv == null) return;
            var items = _dhItems; var desks = _dhDesks;
            items.Clear(); desks.Clear();
            RoomItem held; FloorPlan heldFrom;
            var rooms = DigestRooms(out held, out heldFrom);
            foreach (Room r in rooms)
            {
                FloorPlan fp = r.FloorPlan;
                if (fp == null || fp is BlueprintFloorPlan) continue;
                Vector3 anchor = fp.GetAnchorWorldPos();
                foreach (RoomItem it in fp.Items)
                {
                    if (ReferenceEquals(it, held)) continue;
                    AddItemLines(it, anchor + it.LocalPosition, it.Rotation, items, desks);
                }
            }
            if (held != null)
            {
                MoveOrigin o;
                if (_moveOrigins.TryGetValue(held, out o) && o.Fp != null) AddItemLines(held, o.Fp.GetAnchorWorldPos() + o.Pos, o.Rot, items, desks);
                else if (held.FloorPlan != null) AddItemLines(held, held.WorldPosition, held.Rotation, items, desks);   // no record: where the cursor has it
            }
            List<Vector3> mpos; List<float> mrot;   // a client's moves in flight: where they were lifted from (Actions.cs)
            var inflight = InFlightMoves(out mpos, out mrot);
            for (int i = 0; i < inflight.Count; i++)
                if (!ReferenceEquals(inflight[i].Key, held)) AddItemLines(inflight[i].Key, inflight[i].Value.GetAnchorWorldPos() + mpos[i], mrot[i], items, desks);
            _dhLines.EndPass();
            d["world.itemhash"] = _dhItemHash.Hash(items);
            d["world.research"] = _dhDeskHash.Hash(desks);

            var plots = new List<bool>();
            foreach (HospitalPlot p in ws.HospitalPlots) plots.Add(p.Bought);
            d["world.plots"] = DigestLines.Flags(plots);

            if (lv.LoanManager != null && lv.LoanManager.Offers != null) d["world.loans"] = DigestLines.Flags(lv.LoanManager.Offers.Select(o => o.Active).ToList());

            // world.prices (S53-1): the prices menu's modifiers (SetPrice actions, the only writer: PricesMenu2Row -> PriceModifiers.SetModifier).
            // No key compared them, so a lost or misapplied SetPrice left a copy charging other prices with no resync.
            var fm = lv.FinanceManager;
            var mods = fm == null || fm.PriceModifiers == null ? null : Refl.Get(fm.PriceModifiers, "_modifiers") as System.Collections.IDictionary;
            if (mods != null)
            {
                var prices = _dhPrices; prices.Clear();
                foreach (System.Collections.DictionaryEntry e in mods)
                {
                    string line = e.Key == null ? null : DigestLines.Price(e.Key.GetType().Name, Defs.Name(e.Key), Convert.ToInt32(e.Value));
                    if (line != null) prices.Add(line);
                }
                d["world.prices"] = DigestLines.Hash(prices);
            }

            var cm = lv.CharacterManager;
            if (cm != null)
            {
                Staff newHire = HeldNewHire();
                var pay = _dhPay; pay.Clear();
                foreach (Staff s in cm.StaffMembers)
                {
                    if (ReferenceEquals(s, newHire) || IsLeaving(s)) continue;
                    int id = Ids.IdOf(s); if (id == 0) continue;
                    pay.Add(Inv.S(id) + ":" + Inv.S(s.GetSalary()));
                }
                d["people.salaries"] = _dhPayHash.Hash(pay);
            }
        }

        /// <summary>The rooms the digest walks: AllRooms plus a room this copy has in blueprint edit; and the item this copy's
        /// cursor is moving with the floor plan it was picked up from (null when unknown).</summary>
        List<Room> DigestRooms(out RoomItem held, out FloorPlan heldFrom)
        {
            var lv = Game.Level; var ws = Game.WorldState;
            var rooms = ws == null ? new List<Room>() : new List<Room>(ws.AllRooms);
            Room edited = null;
            try { if (lv != null && lv.BuildingLogic != null && lv.BuildingLogic.CurrentState == BuildingLogic.State.EditRoomBlueprint) edited = EditSync.EditedRoom(lv.BuildingLogic); }
            catch (Exception) { }
            if (edited != null && !rooms.Contains(edited)) rooms.Add(edited);
            CursorRoomItem cur;
            held = HeldItem(out cur); heldFrom = null;
            MoveOrigin o;
            if (held != null && _moveOrigins.TryGetValue(held, out o)) heldFrom = o.Fp;
            return rooms;
        }

        void AddItemLines(RoomItem it, Vector3 world, float rot, List<string> items, List<string> desks)
        {
            if (!SimItems.Counted(it)) return;   // the counts' rule: no unpriced or SpawnItem-made (sim) items
            string line = _dhLines.Line(it, Defs.Name(it.Definition), world.x, world.z, rot);   // = DigestLines.Item(name, x, z, rot)
            items.Add(line);
            var rp = it.GetComponent<ResearchProjectComponent>();
            if (rp != null) desks.Add(line + "=" + (rp.Project == null ? "" : Defs.Name(rp.Project.Definition)));
        }
    }
}
