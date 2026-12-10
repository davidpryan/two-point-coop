using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TH20;
using TwoPointCoop.Core.Coop;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    public sealed partial class GameBridge
    {
        /// <summary>Host: perform an action from any player. Client: replay what the host confirmed.
        /// Contract notes (docs/BRIDGE.md): (1) an action from the host's own UI arrives with Args["done"]="1" and was already
        /// executed natively, so Apply is a no-op that returns true; (2) when Apply performs an action on the HOST it writes the
        /// host-assigned NetIds back into action.Args / Blob before returning, so the session must broadcast the same action
        /// object AFTER Apply returns.</summary>
        public bool Apply(PlayerAction action, bool replay, out string refuse)
        {
            refuse = null;
            if (action == null) { refuse = "null action"; return false; }
            if (!InLevel) { refuse = "not in a level"; return false; }
            if (Role == Core.Coop.Role.Host && action.Get("done") == "1") return true;
            ApplyDepth++;
            string reason = null;
            bool ok = false;
            try
            {
                switch (action.Kind)
                {
                    case ActionKind.BuildRoom: ok = ApplyBuildRoom(action, false, out reason); break;
                    case ActionKind.EditRoom: ok = ApplyBuildRoom(action, true, out reason); break;
                    case ActionKind.DeleteRoom: ok = ApplyDeleteRoom(action, out reason); break;
                    case ActionKind.PlaceItem: ok = ApplyPlaceItem(action, false, out reason); break;
                    case ActionKind.MoveItem: ok = ApplyPlaceItem(action, true, out reason); break;
                    case ActionKind.SellItem: ok = ApplySellItem(action, out reason); break;
                    case ActionKind.BuyPlot: ok = ApplyPlot(action, true, out reason); break;
                    case ActionKind.SellPlot: ok = ApplyPlot(action, false, out reason); break;
                    case ActionKind.HireStaff: ok = ApplyHire(action, replay, out reason); break;
                    case ActionKind.FireStaff: ok = WithStaff(action, s => Game.Level.CharacterEvents.OnStaffFired.InvokeSafe(s), out reason); break;
                    case ActionKind.SetSalary: ok = WithStaff(action, s => s.SetSalary(Inv.I(action.Get("salary")), false), out reason); break;
                    case ActionKind.PromoteStaff: ok = WithStaff(action, s => { if (s.IsReadyForPromotion) Game.Level.CharacterEvents.OnStaffPromote.InvokeSafe(s, Inv.I(action.Get("salary"))); }, out reason); break;
                    case ActionKind.SetPrice: ok = ApplyPrice(action, out reason); break;
                    case ActionKind.StartCampaign: ok = ApplyCampaign(action, out reason); break;
                    case ActionKind.TakeLoan: ok = ApplyLoan(action, true, out reason); break;
                    case ActionKind.RepayLoan: ok = ApplyLoan(action, false, out reason); break;
                    case ActionKind.AssignResearch: ok = ApplyResearch(action, out reason); break;
                    case ActionKind.SetSpeed: ok = ApplySpeed(action, out reason); break;
                    case ActionKind.SetPause: ok = ApplyPause(action, out reason); break;
                    case ActionKind.OpenCloseRoom: ok = ApplyOpenClose(action, out reason); break;
                    default: reason = "not implemented: " + action.Kind; break;
                }
            }
            catch (Exception ex) { reason = action.Kind + " failed: " + ex.GetType().Name + ": " + ex.Message; Log.Error("Apply " + action.Kind, ex); ok = false; }
            finally { ApplyDepth--; }
            if (ok) ClearUiState(action.Kind);
            else Log.Write("BRIDGE Apply " + action.Kind + " refused: " + reason);
            refuse = ok ? null : reason;
            return ok;
        }

        /// <summary>ZooTogether lesson: after a replay, selection menus and the camera may point at objects we just changed.</summary>
        void ClearUiState(ActionKind kind)
        {
            switch (kind)
            {
                case ActionKind.DeleteRoom: case ActionKind.EditRoom: case ActionKind.SellItem: case ActionKind.MoveItem: case ActionKind.FireStaff: case ActionKind.SellPlot:
                    try
                    {
                        foreach (SelectMenuBase m in UnityEngine.Object.FindObjectsOfType<SelectMenuBase>()) m.CloseMenu();
                        Game.Level.CameraLogic.TrackObject(null);
                    }
                    catch (Exception ex) { Log.Error("ClearUiState", ex); }
                    break;
            }
        }

        // ---- rooms ---------------------------------------------------------------------------------------------------

        bool ApplyBuildRoom(PlayerAction a, bool edit, out string refuse)
        {
            refuse = null;
            var level = Game.Level; var ws = level.WorldState; var fm = level.FinanceManager;
            RoomPlan plan = RoomPlan.FromBytes(a.Blob);
            Room room = null;
            if (edit)
            {
                room = Find<Room>(a.Get("room"));
                if (room == null) { refuse = "unknown room " + a.Get("room"); return false; }
            }
            else
            {
                RoomDefinition def = Defs.Find<RoomDefinition>(plan.RoomDef);
                if (def == null) { refuse = "unknown room definition " + plan.RoomDef; return false; }
                room = new Room(def, level);
            }
            FloorPlan fp = plan.Build(level, room, out refuse);
            if (fp == null) return false;

            bool replay = Role == Core.Coop.Role.Client;
            if (!replay)
            {
                string why = CheckRoomSite(plan, edit ? room : null, fp);
                if (why != null) { refuse = why; DiscardPlan(fp, edit ? null : room); return false; }
                int cost = edit ? 0 : fp.Definition._cost;
                foreach (RoomItem it in fp.Items) if (!it.HasBeenPurchased) cost += it.Cost;
                if (!fm.CanAfford(cost)) { refuse = "cannot afford " + cost; DiscardPlan(fp, edit ? null : room); return false; }
            }

            IWallVisualOverrideDefinition wall = Defs.AssetByName<WallVisualOverrideDefinition>(plan.WallOverride);
            IFloorVisualOverrideDefinition floor = Defs.AssetByName<FloorVisualOverrideDefinition>(plan.FloorOverride);

            if (edit)
            {
                // what BuildingLogic.TransitionToEditRoomBlueprintState does to the room before the blueprint is accepted
                foreach (RoomItem it in room.FloorPlan.Items.ToArray()) it.EndAllInteractions(true);
                ws.RemoveRoom(room, false);
                room.Close();
                room.FloorPlan.RemoveItemsFromWorld();
                foreach (RoomItem old in room.FloorPlan.Items) Ids.Remove(old);
            }

            MethodInfo apply = typeof(BuildingLogic).GetMethod("ApplyRoomChanges", BindingFlags.Instance | BindingFlags.NonPublic);
            apply.Invoke(level.BuildingLogic, new object[] { room, fp, wall, floor });
            if (!edit) level.BuildEvents.OnNewRoomBuiltEvent.InvokeSafe(room);

            // NetIds: host numbers the result and writes them into the action for the broadcast; a client binds the host's numbers.
            Room built = room;
            if (Role == Core.Coop.Role.Host)
            {
                a.Args["room"] = Inv.S(Ids.Assign(built));
                a.Args["items"] = string.Join(",", built.FloorPlan.Items.Select(i => Inv.S(Ids.Assign(i))).ToArray());
            }
            else BindRoomIds(built, a);
            return true;
        }

        void BindRoomIds(Room room, PlayerAction a)
        {
            int rid = Inv.I(a.Get("room"));
            if (rid > 0) Ids.Bind(rid, room);
            string[] ids = a.Get("items").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < ids.Length && i < room.FloorPlan.Items.Count; i++) { int id = Inv.I(ids[i]); if (id > 0) Ids.Bind(id, room.FloorPlan.Items[i]); }
        }

        /// <summary>Host-side sanity check of a requested footprint: plot bought, no overlap with another built room.</summary>
        string CheckRoomSite(RoomPlan p, Room self, FloorPlan fp)
        {
            var ws = Game.WorldState;
            for (int y = 0; y < p.Height; y++)
                for (int x = 0; x < p.Width; x++)
                {
                    if (!p.Tiles[x, y]) continue;
                    GridCoord c = new GridCoord(p.AnchorX + x, p.AnchorY + y);
                    Room other = ws.GetRoomAtWorldCoord(c, false, false);
                    if (other != null && !ReferenceEquals(other, self)) return "tile " + c.X + "," + c.Y + " is already in room " + other;
                }
            if (fp.HospitalMap == null || fp.HospitalMap.Plot == null || !fp.HospitalMap.Plot.Bought) return "plot not bought";
            return null;
        }

        void DiscardPlan(FloorPlan fp, Room unusedRoom)
        {
            try { fp.Destroy(); } catch (Exception) { }
            try { if (unusedRoom != null) unusedRoom.Destroy(); } catch (Exception) { }
        }

        bool ApplyDeleteRoom(PlayerAction a, out string refuse)
        {
            refuse = null;
            Room room = Find<Room>(a.Get("room"));
            if (room == null) { refuse = "unknown room " + a.Get("room"); return false; }
            Forget(room);
            Refl.Call(Game.Level.BuildEvents, "DeleteRoomInternal", room);   // the part after the confirmation popup
            return true;
        }

        bool ApplyOpenClose(PlayerAction a, out string refuse)
        {
            refuse = null;
            Room room = Find<Room>(a.Get("room"));
            if (room == null) { refuse = "unknown room " + a.Get("room"); return false; }
            bool open = a.Get("open") == "1";
            if (open != room.IsOpen) { if (open) room.Open(); else room.Close(); }
            return true;
        }

        // ---- items ---------------------------------------------------------------------------------------------------

        bool ApplyPlaceItem(PlayerAction a, bool move, out string refuse)
        {
            refuse = null;
            var level = Game.Level; var ws = level.WorldState; var be = level.BuildEvents;
            Room room = Find<Room>(a.Get("room"));
            if (room == null || room.FloorPlan == null) { refuse = "unknown room " + a.Get("room"); return false; }
            FloorPlan fp = room.FloorPlan;
            RoomItemDefinition def = Defs.Find<RoomItemDefinition>(a.Get("def"));
            if (def == null) { refuse = "unknown item definition " + a.Get("def"); return false; }
            Vector3 pos = Inv.V(a.Get("pos")); float rot = Inv.F(a.Get("rot"));

            RoomItem old = move ? Find<RoomItem>(a.Get("item")) : null;
            bool purchased = move;   // a moved item was already paid for
            if (old != null)
            {
                purchased = old.HasBeenPurchased;
                if (old.FloorPlan != null && old.FloorPlan.Items.Contains(old))
                {
                    old.FloorPlan.RemoveItem(old);
                    old.RemoveFromWorld(true);
                    ws.RemoveNeedSatisfyingRoomItem(old);
                }
                Ids.Remove(old);
                try { old.Destroy(); } catch (Exception ex) { Log.Error("destroy moved item", ex); }
            }

            var item = new RoomItem(def, fp, level) { Rotation = rot, LocalPosition = pos };
            if (!purchased && Role != Core.Coop.Role.Client && !level.FinanceManager.CanAfford(item.Cost))
            {
                item.Destroy();
                refuse = "cannot afford " + item.Cost; return false;
            }
            item.EnableAttributes(true);
            RoomPrestige before = GameAlgorithms.CalculateRoomPrestige(fp);
            fp.AddItem(item);
            if (!fp.Definition.IsHospitalOrBay)
                be.OnFloorPlanPrestigeUpdated.InvokeSafe(fp, before, GameAlgorithms.CalculateRoomPrestige(fp));
            RoomFloorPlanVisual visual = room.FloorPlanVisual ?? (fp.HospitalMap != null ? fp.HospitalMap.RoomVisual : null);
            if (visual != null) visual.CreateRoomItems();
            item.AddToWorld(true);
            if (room.IsOpen) ws.AddNeedSatisfyingRoomItem(item);
            RoomAlgorithms.ValidateRoomItems(ItemValidateMode.Set, item.MapTileBound, fp, ws, null, null);

            if (Role != Core.Coop.Role.Client && !item.IsValid)
            {
                // the host rejects an invalid spot: roll back (the requester's copy will be corrected by the next snapshot)
                string why = item.InvalidReasonDebug;
                fp.RemoveItem(item); item.RemoveFromWorld(true); ws.RemoveNeedSatisfyingRoomItem(item);
                if (visual != null) visual.CreateRoomItems();
                item.Destroy();
                RoomAlgorithms.ValidateRoomItems(ItemValidateMode.Set, null, fp, ws, null, null);
                refuse = "invalid placement: " + why; return false;
            }
            item.SetValid(true, item.InvalidReasonDebug, item.InvalidReasonDisplay);
            if (!item.HasBeenPurchased)
            {
                item.HasBeenPurchased = true;
                if (!purchased) be.OnRoomItemPurchased.InvokeSafe(item);   // charges the item (blocked on clients, host balance wins)
            }
            be.OnRoomItemPlaced.InvokeSafe(item, fp);
            RoomItemAlgorithms.RefreshInvalidItemBounds(fp);

            if (Role == Core.Coop.Role.Host)
            {
                int id = old != null ? Inv.I(a.Get("item")) : 0;
                if (id > 0) Ids.Bind(id, item); else id = Ids.Assign(item);
                a.Args["item"] = Inv.S(id);
            }
            else { int id = Inv.I(a.Get("item")); if (id > 0) Ids.Bind(id, item); }
            return true;
        }

        bool ApplySellItem(PlayerAction a, out string refuse)
        {
            refuse = null;
            RoomItem item = Find<RoomItem>(a.Get("item"));
            if (item == null) { refuse = "unknown item " + a.Get("item"); return false; }
            Ids.Remove(item);
            Refl.Call(Game.Level.BuildEvents, "CursorDeleteObject", item);   // the game's sell path: refund, destroy, revalidate
            return true;
        }

        // ---- plots ----------------------------------------------------------------------------------------------------

        bool ApplyPlot(PlayerAction a, bool buy, out string refuse)
        {
            refuse = null;
            var plots = Game.WorldState.HospitalPlots;
            int idx = Inv.I(a.Get("plot"), -1);
            if (idx < 0 || idx >= plots.Count) { refuse = "bad plot index " + idx; return false; }
            HospitalPlot p = plots[idx];
            if (buy)
            {
                if (p.Bought) { refuse = "plot already bought"; return false; }
                if (Role != Core.Coop.Role.Client && !Game.FinanceManager.CanAfford(p.Definition.Cost)) { refuse = "cannot afford plot"; return false; }
                p.Buy();
            }
            else p.Sell();
            return true;
        }

        // ---- staff ----------------------------------------------------------------------------------------------------

        bool WithStaff(PlayerAction a, Action<Staff> act, out string refuse)
        {
            refuse = null;
            Staff s = Find<Staff>(a.Get("staff"));
            if (s == null) { refuse = "unknown staff " + a.Get("staff"); return false; }
            act(s);
            return true;
        }

        /// <summary>Hire: Args "applicant" (key, see Entities), host-assigned "staff" NetId and "pos" on the way back.</summary>
        bool ApplyHire(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var level = Game.Level; var cm = level.CharacterManager;
            JobApplicant app = FindApplicant(a.Get("applicant"));
            if (app == null) { refuse = "unknown applicant " + a.Get("applicant"); return false; }
            if (Role != Core.Coop.Role.Client)
            {
                if (!cm.CanSpawnMoreStaff) { refuse = "staff limit reached"; return false; }
                if (!level.FinanceManager.CanAfford(app.RecruitmentFee)) { refuse = "cannot afford fee"; return false; }
            }
            Vector3 pos = a.Args.ContainsKey("pos") ? Inv.V(a.Get("pos")) : level.WorldState.GetRandomHospitalEntrance();
            Staff staff = cm.SpawnStaff(app, pos, false);
            level.CharacterEvents.OnStaffHired.InvokeSafe(staff, app, app.RecruitmentFee);   // fee, OnNewHireStaffHired, applicant leaves the pool
            if (Role == Core.Coop.Role.Host) { a.Args["staff"] = Inv.S(Ids.Assign(staff)); a.Args["pos"] = Inv.V(pos); }
            else { int id = Inv.I(a.Get("staff")); if (id > 0) Ids.Bind(id, staff); }
            return true;
        }

        // ---- finance / research / prices ----------------------------------------------------------------------------

        bool ApplyPrice(PlayerAction a, out string refuse)
        {
            refuse = null;
            Type t = typeof(Room).Assembly.GetType(a.Get("type"));
            object def = t == null ? null : Defs.Find(t, a.Get("def"));
            if (def == null) { refuse = "unknown price modifier " + a.Get("type") + "/" + a.Get("def"); return false; }
            Game.FinanceManager.PriceModifiers.SetModifier((IPriceModifier)def, Inv.I(a.Get("value")));
            return true;
        }

        bool ApplyCampaign(PlayerAction a, out string refuse)
        {
            refuse = null;
            RoomItem item = Find<RoomItem>(a.Get("item"));
            var comp = item == null ? null : item.GetComponent<MarketingCampaignComponent>();
            var def = Defs.Find<MarketingCampaignDefinition>(a.Get("def"));
            if (comp == null || def == null) { refuse = "unknown marketing item or campaign"; return false; }
            if (Role != Core.Coop.Role.Client && !Game.FinanceManager.CanAfford(comp.Cost)) { /* cost depends on the pending campaign; the game charges via OnCampaignStarted */ }
            comp.StartCampaign(def, Inv.I(a.Get("duration"), 1));
            return true;
        }

        bool ApplyLoan(PlayerAction a, bool take, out string refuse)
        {
            refuse = null;
            var lm = Game.Level.LoanManager;
            int i = Inv.I(a.Get("offer"), -1);
            if (i < 0 || i >= lm.Offers.Count) { refuse = "bad loan offer " + i; return false; }
            if (take) lm.TakeOutLoan(lm.Offers[i]); else lm.RepayLoan(lm.Offers[i]);
            return true;
        }

        bool ApplyResearch(PlayerAction a, out string refuse)
        {
            refuse = null;
            RoomItem item = Find<RoomItem>(a.Get("item"));
            var pdef = Defs.Find<ResearchProjectDefinition>(a.Get("project"));
            ResearchProject proj = pdef == null ? null : Game.Level.ResearchManager.GetProject(pdef);
            if (item == null || proj == null) { refuse = "unknown research item or project"; return false; }
            Game.Level.ResearchManager.AssignProject(proj, item);
            return true;
        }

        // ---- time ---------------------------------------------------------------------------------------------------

        bool ApplySpeed(PlayerAction a, out string refuse)
        {
            refuse = null;
            var gt = Game.GameTime;
            gt.TimeScaleIndex = Inv.I(a.Get("index"), gt.TimeScaleIndex);
            if (a.Get("unpause") == "1" && gt.IsPausedByUser) gt.IsPausedByUser = false;
            return true;
        }

        bool ApplyPause(PlayerAction a, out string refuse)
        {
            refuse = null;
            Game.GameTime.IsPausedByUser = a.Get("paused") == "1";
            return true;
        }
    }
}
