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
            int fb = FrameBudget.Enter(FrameBudget.S.Apply);   // S35-F1
            try { if (action != null) FrameBudget.NoteAction(action.Kind); return ApplyTimedBody(action, replay, out refuse); }
            finally { FrameBudget.Exit(fb); }
        }

        bool ApplyTimedBody(PlayerAction action, bool replay, out string refuse)
        {
            refuse = null;
            if (action == null) { refuse = "null action"; return false; }
            if (!InLevel) { refuse = "not in a level"; return false; }
            if (Role == Core.Coop.Role.Host && action.Get("done") == "1") { Coverage(action, true); NoteRoomChange(action); return true; }
            ApplyDepth++;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            string reason = null;
            bool ok = false;
            var affected = MenuTargets(action);   // objects whose open menus must close if this succeeds (resolved before they may vanish)
            try
            {
                if (Role == Core.Coop.Role.Host && (reason = EditGuard(action)) != null) ok = false;   // another player is editing that room
                else if (Role == Core.Coop.Role.Host && (reason = HostHoldGuard(action, affected)) != null) ok = false;   // the host is moving that item
                else if (Role == Core.Coop.Role.Host && (reason = ItemHoldGuard(action)) != null) ok = false;   // another client is moving that item
                else
                {
                    if (Role == Core.Coop.Role.Client && replay && action.Player != LocalPlayer) CancelStaleEdit(action);   // S25-E4
                    if (Role == Core.Coop.Role.Client) ReleaseHeldFor(action, affected);   // this player is moving the item the replay changes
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
                        case ActionKind.FireStaff: ok = ApplyFire(action, out reason); break;
                        case ActionKind.SetSalary: ok = WithStaff(action, s => s.SetSalary(Inv.I(action.Get("salary")), action.Get("silent") == "1"), out reason); break;
                        case ActionKind.PromoteStaff: ok = ApplyPromote(action, out reason); break;
                        case ActionKind.SetPrice: ok = ApplyPrice(action, out reason); break;
                        case ActionKind.StartCampaign: ok = ApplyCampaign(action, out reason); break;
                        case ActionKind.TakeLoan: ok = ApplyLoan(action, true, out reason); break;
                        case ActionKind.RepayLoan: ok = ApplyLoan(action, false, out reason); break;
                        case ActionKind.AssignResearch: ok = ApplyResearch(action, out reason); break;
                        case ActionKind.SetSpeed: ok = ApplySpeed(action, out reason); break;
                        case ActionKind.SetPause: ok = ApplyPause(action, out reason); break;
                        case ActionKind.OpenCloseRoom: ok = ApplyOpenClose(action, out reason); break;
                        case ActionKind.TrainStaff: ok = ApplyTraining(action, out reason); break;
                        case ActionKind.AssignStaffJob: ok = ApplyStaffDrop(action, out reason); break;
                        case ActionKind.HospitalPolicy: ok = ApplyPolicy(action, out reason); break;
                        case ActionKind.RoomCosmetic: ok = ApplyCosmetic(action, out reason); break;
                        case ActionKind.ChallengeResponse: ok = ApplyChallengeResponse(action, out reason); break;
                        case ActionKind.PlotChallenge: ok = ApplyPlotChallenge(action, out reason); break;
                        case ActionKind.EditLock: ok = ApplyEditLock(action, replay, out reason); break;
                        case ActionKind.ItemMaintenance: ok = ApplyItemMaintenance(action, out reason); break;
                        case ActionKind.RoomWhoCanUse: ok = ApplyWhoCanUse(action, out reason); break;
                        case ActionKind.StaffResign: ok = ApplyStaffResign(action, out reason); break;
                        case ActionKind.RenameCharacter: ok = ApplyRename(action, out reason); break;
                        case ActionKind.RoboJanitor: ok = ApplyRoboJanitor(action, out reason); break;
                        case ActionKind.PatientOrder: ok = ApplyPatientOrder(action, replay, out reason); break;   // src/Mod/Bridge/PatientOrders.cs
                        case ActionKind.ObjectiveAccept: ok = ApplyObjectiveAccept(action, replay, out reason); break;   // src/Mod/Bridge/Objectives.cs
                        case ActionKind.RoomSetting: ok = ApplyRoomSetting(action, out reason); break;
                        case ActionKind.DlcAction: ok = ApplyDlcAction(action, out reason); break;
                        case ActionKind.KudoshUnlock: ok = ApplyKudoshUnlock(action, replay, out reason); break;   // src/Mod/Bridge/Lifecycle/KudoshShop.cs
                        case ActionKind.StaffJobs: case ActionKind.StaffWorkLife: case ActionKind.RejectApplicant: case ActionKind.StaffBreak: case ActionKind.StaffOutfit:
                            ok = ApplyStaffManagement(action, replay, out reason); break;
                        default: ok = ApplySimAction(action, replay, out reason); break;   // src/Mod/Bridge/Sim
                    }
                }
            }
            catch (Exception ex) { reason = action.Kind + " failed: " + ex.GetType().Name + ": " + ex.Message; Log.Error("Apply " + action.Kind, ex); ok = false; }
            finally { ApplyDepth--; }
            try { EditAfter(action, ok); } catch (Exception ex) { Log.Error("EditAfter", ex); }
            if (ok && replay && Role == Core.Coop.Role.Client) OptimisticAccepted(action, action.Player == LocalPlayer);
            if (ok) ClearUiState(action, affected);
            else Log.Write("BRIDGE Apply " + action.Kind + " refused: " + reason);
            if (Role == Core.Coop.Role.Host) Coverage(action, ok);
            ApplyTimed(action.Kind, System.Diagnostics.Stopwatch.GetTimestamp() - t0);
            refuse = ok ? null : reason;
            return ok;
        }

        // S33-1: time per action kind. One over SlowApplyMs logs "BRIDGE slow apply <kind> <ms> ms" (at most once per kind every
        // 10 s; the line counts the ones held back); the worst per kind goes into the runner's 5-minute "[coop] cost:" line.
        const double SlowApplyMs = 50;
        static readonly Dictionary<ActionKind, double> _applyMax = new Dictionary<ActionKind, double>();
        static readonly Dictionary<ActionKind, float> _slowNext = new Dictionary<ActionKind, float>();
        static readonly Dictionary<ActionKind, int> _slowHeld = new Dictionary<ActionKind, int>();

        static void ApplyTimed(ActionKind kind, long ticks)
        {
            double ms = ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            double max;
            if (!_applyMax.TryGetValue(kind, out max) || ms > max) _applyMax[kind] = ms;
            if (ms <= SlowApplyMs) return;
            float now = Time.realtimeSinceStartup, next;
            int held;
            _slowHeld.TryGetValue(kind, out held);
            if (_slowNext.TryGetValue(kind, out next) && now < next) { _slowHeld[kind] = held + 1; return; }
            _slowNext[kind] = now + 10f; _slowHeld[kind] = 0;
            Log.Write("BRIDGE slow apply " + kind + " " + ms.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " ms" + (held > 0 ? " (" + held + " more since the last line)" : ""));
        }

        /// <summary>"apply max BuildRoom 12.3, PlaceItem 4.0 ms" (worst first, at most 6 kinds) since the last call, then clears; "" when
        /// nothing was applied.</summary>
        internal static string ApplyMaxSummary()
        {
            if (_applyMax.Count == 0) return "";
            var l = new List<KeyValuePair<ActionKind, double>>(_applyMax);
            l.Sort((a, b) => b.Value.CompareTo(a.Value));
            var sb = new System.Text.StringBuilder("apply max ");
            for (int i = 0; i < l.Count && i < 6; i++) sb.Append(i == 0 ? "" : ", ").Append(l[i].Key).Append(' ').Append(l[i].Value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
            _applyMax.Clear();
            return sb.Append(" ms").ToString();
        }

        /// <summary>Host: one "COVER Kind[.sub] p<player> ok|refused" log line per distinct action, sub-op, player and outcome in a
        /// session, read by tools/coverage-map.py --logs to mark what really went through the host in a PC run.</summary>
        static readonly HashSet<string> _covered = new HashSet<string>();
        static void Coverage(PlayerAction a, bool ok)
        {
            string sub = null;
            switch (a.Kind)
            {
                case ActionKind.PatientOrder: sub = a.Get("order"); break;
                case ActionKind.RoomSetting: sub = a.Get("setting"); break;
                case ActionKind.ItemMaintenance: case ActionKind.DlcAction: case ActionKind.GameSpecific: sub = a.Get("op"); break;
            }
            string line = "COVER " + a.Kind + (string.IsNullOrEmpty(sub) ? "" : "." + sub) + " p" + a.Player + (ok ? " ok" : " refused");
            if (_covered.Add(line)) Log.Write(line);
        }

        // ---- rooms ---------------------------------------------------------------------------------------------------

        /// <summary>Host: a refusal naming the connected players whose join listed their DLC without this pack, or null. The join
        /// check normally makes every copy's DLC the same, so this holds when it was relaxed or a pack changed (S25-D2).</summary>
        static string PlayersLackDlc(FullInspector.SharedInstance<DLCItemDefinition> pack, string what)
        {
            try
            {
                var ses = Net.CoopRunner.Session;
                if (ses == null || pack == null || pack.IsNull() || pack.Instance == null) return null;
                var who = ses.PlayersLackingDlc(pack.Instance.AppID.ToString());
                if (who.Count == 0) return null;
                return "that " + what + " needs a DLC (Steam app " + pack.Instance.AppID + ") that " + string.Join(", ", who.ToArray()) + (who.Count == 1 ? " doesn't" : " don't") + " have";
            }
            catch (Exception ex) { Log.Error("PlayersLackDlc", ex); return null; }
        }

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
                // S25-E4: the editor must hold the room's edit lock (its EditLock on=1 travels ahead of the accept on the same channel).
                // Without it the room may have changed since the blueprint was taken. The host's own edits arrive done=1 and never get here.
                if (Role != Core.Coop.Role.Client && Locks.HolderOf(Inv.I(a.Get("room"))) != a.Player)
                { refuse = "edit of room " + a.Get("room") + " without its edit lock (player " + a.Player + ", holder " + Locks.HolderOf(Inv.I(a.Get("room"))) + ")"; return false; }
            }
            else
            {
                RoomDefinition def = Defs.Find<RoomDefinition>(plan.RoomDef);
                if (def == null) { refuse = "unknown room definition " + plan.RoomDef; return false; }
                if (Role != Core.Coop.Role.Client && Defs.DlcMissing(def)) { refuse = "that room needs a DLC the host doesn't have"; return false; }
                if (Role != Core.Coop.Role.Client && (refuse = PlayersLackDlc(def.DlcPackRequired, "room")) != null) return false;
                if (Role != Core.Coop.Role.Client && Defs.Unavailable(def)) { refuse = "that room isn't unlocked in the host's hospital"; return false; }
                room = new Room(def, level);
            }
            FloorPlan fp = plan.Build(level, room, out refuse, edit ? (Func<int, RoomItem>)(id => Find<RoomItem>(id)) : null);
            if (fp == null && Role == Core.Coop.Role.Client && refuse != null && refuse.StartsWith("no built hospital plot", StringComparison.Ordinal) && FinishBoughtPlots(ws))
                fp = plan.Build(level, room, out refuse, edit ? (Func<int, RoomItem>)(id => Find<RoomItem>(id)) : null);
            // a new Room subscribes to BuildEvents/CharacterEvents in its constructor: left alive with no floor plan, it threw in
            // Room.OnRoomItemOnFire (CalculateNumberOfBurningItems over a null _floorPlan) at every later machine fire, which aborted
            // StartFire before the "ifire" decision went out (sweep 20, S20-S1)
            if (fp == null) { if (!edit) DiscardPlan(null, room); return false; }

            bool replay = Role == Core.Coop.Role.Client;
            List<RoomItem> dropped = null;
            if (!replay)
            {
                string why = CheckRoomSite(plan, edit ? room : null, fp);
                if (why != null) { refuse = why; DiscardPlan(fp, edit ? null : room); return false; }
                HostPurchasedFlags(plan, fp);   // S25-E4: "already paid for" only for items the blob really continues
                int cost = edit ? 0 : fp.Definition._cost;
                foreach (RoomItem it in fp.Items) if (!it.HasBeenPurchased) cost += it.Cost;
                int credit = 0;
                if (edit) { dropped = DroppedPurchased(room, a, plan); foreach (RoomItem it in dropped) credit += it.SellValue(); }
                if (!fm.CanAfford(cost - credit)) { refuse = "cannot afford " + cost; DiscardPlan(fp, edit ? null : room); return false; }
            }

            IWallVisualOverrideDefinition wall = Defs.AssetByName<WallVisualOverrideDefinition>(plan.WallOverride);
            IFloorVisualOverrideDefinition floor = Defs.AssetByName<FloorVisualOverrideDefinition>(plan.FloorOverride);

            SellForEdit(a);   // items of other floor plans the editor sold on accept (SellInvalidItems)
            if (dropped != null && dropped.Count > 0)
            {
                // S25-E1: the old room's purchased items the result does not carry on (deleted in the client's blueprint, where its local
                // refund was dropped, or sold by its accept as blueprint items, PendingSkip): the refund the host's own edit gets natively
                int sum = 0;
                foreach (RoomItem it in dropped) { sum += it.SellValue(); level.BuildEvents.OnRoomItemSold.InvokeSafe(it); }
                Log.Write("BRIDGE EditRoom room " + a.Get("room") + ": refunded " + dropped.Count + " purchased item(s) the edit dropped (" + sum + ")");
            }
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

            // NetIds: by blob entry (RoomPlan.Built), never by position; kept items keep their NetId (see BindEditIds).
            BindEditIds(room, a, plan);
            return true;
        }

        /// <summary>Host (S25-E4): a blob entry counts as already paid for only when it continues an existing item of the edited room
        /// (FromSrc) or is a hospital window of the room type's own window definition (free, AddHospitalWindow marks them purchased).
        /// Anything else the client flagged Purchased is charged like a new item.</summary>
        void HostPurchasedFlags(RoomPlan plan, FloorPlan fp)
        {
            string windowDef = null;
            try { var wd = Game.WorldState.GetRoomWindowDefinition(fp.Definition._type); if (wd != null) windowDef = Defs.Name(wd); } catch (Exception) { }
            int cleared = 0;
            for (int i = 0; i < plan.Items.Count && i < plan.Built.Count; i++)
            {
                RoomItem it = plan.Built[i];
                if (it == null || !it.HasBeenPurchased || plan.FromSrc[i]) continue;
                if (plan.Items[i].Window && windowDef != null && plan.Items[i].Def == windowDef) continue;
                it.HasBeenPurchased = false; cleared++;
            }
            if (cleared > 0) Log.Write("BRIDGE room blob: " + cleared + " item(s) flagged purchased continue no existing item: charged as new");
        }

        /// <summary>Host, EditRoom (S25-E1): the purchased items of the room before the edit that no blob entry continues (FromSrc) and the
        /// edit's "sell" list does not already sell. Hospital windows (free) and UGC items (never synced) are left out.</summary>
        List<RoomItem> DroppedPurchased(Room room, PlayerAction a, RoomPlan plan)
        {
            var carried = new HashSet<int>();
            for (int i = 0; i < plan.Items.Count && i < plan.FromSrc.Length; i++) if (plan.FromSrc[i] && plan.Items[i].SrcId > 0) carried.Add(plan.Items[i].SrcId);
            var sold = new HashSet<int>(SellIdsOf(a.Args));
            var l = new List<RoomItem>();
            if (room.FloorPlan == null) return l;
            foreach (RoomItem it in room.FloorPlan.Items)
            {
                if (it == null || it.HasBeenDestroyed() || !it.HasBeenPurchased || it.IsHospitalWindow || it.Cost == 0 || !(it.Definition is RoomItemDefinition)) continue;
                int id = Ids.IdOf(it);
                if (id != 0 && (carried.Contains(id) || sold.Contains(id))) continue;
                l.Add(it);
            }
            return l;
        }

        /// <summary>The NetIds of an edit's "sell" list (items of other floor plans its accept sold).</summary>
        static List<int> SellIdsOf(IDictionary<string, string> args)
        {
            var l = new List<int>();
            string v;
            if (args != null && args.TryGetValue("sell", out v) && !string.IsNullOrEmpty(v))
                foreach (string s in v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) { int id = Inv.I(s); if (id > 0) l.Add(id); }
            return l;
        }

        /// <summary>"the GP's Office": the room's localised type name, never its internal id.</summary>
        static string RoomPlayerName(Room r)
        {
            try { var d = r.Definition; string n = d == null ? null : d.GetLocalisedName(); if (!string.IsNullOrEmpty(n)) return "the " + n; } catch (Exception) { }
            return "another room";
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
                    if (other != null && !ReferenceEquals(other, self)) return "that spot overlaps " + RoomPlayerName(other) + " (tile " + c.X + "," + c.Y + ")";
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
            // Room.Open does nothing without spare electricity (Off the Grid): say so instead of broadcasting an open that did not happen
            if (open && !room.IsOpen && Role != Core.Coop.Role.Client && !room.CanBeOpened()) { refuse = "the room cannot be opened (no spare electricity)"; return false; }
            if (open != room.IsOpen) { if (open) room.Open(); else room.Close(); }
            return true;
        }

        // ---- items ---------------------------------------------------------------------------------------------------

        /// <summary>For code that places an item without the cursor (the test bot): report it as the host's PlaceItem (done natively),
        /// the same arguments Bridge_PlaceItem raises. Solo and clients: nothing.</summary>
        public static void NotifyItemPlaced(RoomItem item, FloorPlan fp)
        {
            try
            {
                if (!Active || !IsHost || item == null || fp == null) return;
                var def = item.Definition as RoomItemDefinition; if (def == null) return;
                var b = Instance; int rid = b.Nid(fp.OwningRoom);
                if (rid == 0) { Log.Write("BRIDGE bot place not sent: floor plan owner has no NetId"); return; }
                var args = Intercepts.Args("room", Intercepts.S(rid), "def", Defs.Name(def), "pos", Inv.V(item.LocalPosition), "rot", Inv.S(item.Rotation), "item", Intercepts.S(b.Nid(item)));
                Gate(ActionKind.PlaceItem, args);
            }
            catch (Exception ex) { Log.Error("NotifyItemPlaced", ex); }
        }

        bool ApplyPlaceItem(PlayerAction a, bool move, out string refuse)
        {
            refuse = null;
            var level = Game.Level; var ws = level.WorldState; var be = level.BuildEvents;
            Room room = Find<Room>(a.Get("room")) ?? RoomForItem(a);
            if (room == null || room.FloorPlan == null) { refuse = "unknown room " + a.Get("room"); return false; }
            FloorPlan fp = room.FloorPlan;
            Vector3 pos = Inv.V(a.Get("pos")); float rot = Inv.F(a.Get("rot"));
            bool host = Role != Core.Coop.Role.Client;

            // MoveItem keeps the SAME RoomItem object, as the game's own move does (BuildEvents.StartItemEdit lifts it,
            // CursorRoomItem.PlaceItem in EditMode.Existing puts the same object back). The old code destroyed it and built a fresh
            // RoomItem from the definition, which dropped everything the item carries (upgrades, condition/breakdown state,
            // research project, marketing campaign, other components) on every client for every move, host moves included.
            RoomItem item;
            FloorPlan fromFp = null; Vector3 fromPos = Vector3.zero; float fromRot = 0f;
            if (move)
            {
                item = Find<RoomItem>(a.Get("item"));
                if (item == null) { refuse = "unknown item " + a.Get("item"); return false; }
                fromFp = item.FloorPlan; fromPos = item.LocalPosition; fromRot = item.Rotation;
                if (host && MoveIsNoOp(item, fp, pos, rot, a)) { _moveOrigins.Remove(item); return true; }
                LiftItem(item, ws);   // a no-op for the requester's own copy, which is already off its floor plan
                item.FloorPlan = fp; item.Rotation = rot; item.LocalPosition = pos;
            }
            else
            {
                RoomItemDefinition def = Defs.Find<RoomItemDefinition>(a.Get("def"));
                if (def == null) { refuse = "unknown item definition " + a.Get("def"); return false; }
                if (host && Defs.DlcMissing(def)) { refuse = "that item needs a DLC the host doesn't have"; return false; }
                if (host && (refuse = PlayersLackDlc(def.DlcPackRequired, "item")) != null) return false;
                if (host && Defs.Unavailable(def)) { refuse = "that item isn't unlocked in the host's hospital"; return false; }
                item = new RoomItem(def, fp, level) { Rotation = rot, LocalPosition = pos };
                if (host && !level.FinanceManager.CanAfford(item.Cost))
                {
                    item.Destroy();
                    refuse = "cannot afford " + item.Cost; return false;
                }
            }
            DropItem(item, fp, ws, be);

            // The Set pass above runs with no building navmesh, so its "Invalid start location(s)" test samples the runtime navmesh, which
            // lags behind an item lifted and dropped in the same frame. The game itself ignores that pass: CursorRoomItem.PlaceItem calls
            // SetValid(true) right after it, and the cursor's own check (with a RoomBuildingNavMesh) is the real gate. PC runs 226-230: a
            // client's bench put back exactly where it was refused with "it can't go there" (retrying the same check did not help).
            // Recheck such a refusal the way the cursor does.
            if (host && !item.IsValid && item.InvalidReasonDebug == "Invalid start location(s)")
            {
                // put back exactly where it stood (the bot's "no free spot nearby", or a player who picks an item up and drops it again):
                // it stood there validly a moment ago, and the runtime navmesh just has not caught up (PC run 232, -Net bad-link: 6 of 9
                // such moves refused even with the navmesh recheck below)
                // Rotation is stored "% 360", which keeps a negative angle negative, so the same facing can arrive as -90 and stand as 270
                // (PC run 236: an in-place bench move after 2 pickups missed this check). Compare angles modulo 360.
                float dPos = (fromPos - pos).sqrMagnitude, dRot = Mathf.Abs(Mathf.DeltaAngle(fromRot, rot));
                // S65-1 (PC run 395): the same room can arrive as another FloorPlan object (the room's editing copy or a rebuilt plan),
                // which compared False although the bench moved 0 and turned 0: compare the owning room too.
                bool samePlace = move && SamePlan(fromFp, fp) && dPos < 0.0025f && dRot < 0.5f;
                if (move && !samePlace)
                    Log.Write("BRIDGE MoveItem: not put back where it stood (same floor plan " + ReferenceEquals(fromFp, fp) + ", same room " + SamePlan(fromFp, fp) + ", moved "
                        + Mathf.Sqrt(dPos).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + ", turned "
                        + dRot.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " degrees from " + fromRot + " to " + rot + ")");
                string how = samePlace ? "put back where it stood" : CursorCheckPasses(item, fp, level, ws) ? "valid by the cursor's navmesh check" : null;
                if (how != null) { item.SetValid(true, item.InvalidReasonDebug, item.InvalidReasonDisplay); Log.Write("BRIDGE " + (move ? "MoveItem" : "PlaceItem") + ": start locations " + how + "; accepted"); }
            }

            if (host && !item.IsValid)
            {
                // the host rejects an invalid spot: roll back (a new item is destroyed, a moved one goes back where it was)
                string why = item.InvalidReasonDebug;
                LiftItem(item, ws);
                if (move && fromFp != null)
                {
                    item.FloorPlan = fromFp; item.Rotation = fromRot; item.LocalPosition = fromPos;
                    DropItem(item, fromFp, ws, be);
                    item.SetValid(true, item.InvalidReasonDebug, item.InvalidReasonDisplay);
                }
                else item.Destroy();
                refuse = "invalid placement: " + why; return false;
            }
            item.SetValid(true, item.InvalidReasonDebug, item.InvalidReasonDisplay);
            if (!item.HasBeenPurchased)
            {
                item.HasBeenPurchased = true;
                be.OnRoomItemPurchased.InvokeSafe(item);   // charges the item (blocked on clients, host balance wins)
            }
            be.OnRoomItemPlaced.InvokeSafe(item, fp);
            RoomItemAlgorithms.RefreshInvalidItemBounds(fp);

            if (move) _moveOrigins.Remove(item);
            if (Role == Core.Coop.Role.Host) a.Args["item"] = Inv.S(Ids.Assign(item));   // a moved item keeps its id
            else { int id = Inv.I(a.Get("item")); if (id > 0) Ids.Bind(id, item); }
            return true;
        }

        /// <summary>Host: a MoveItem that puts the item back exactly where it stands on the host (same map, world spot and facing) is
        /// accepted as is: nothing is lifted, dropped or validated again, and the broadcast is rewritten to the item's real floor plan
        /// and local spot, so the requester (whose copy is off its floor plan until this replay) and every other copy put it back on
        /// the same floor plan as the host. PC run 347, coop-contest: the client's cursor dropped a bench where it stood but on the
        /// neighbouring pharmacy's floor plan; the host moved it into that room's plan, where the spot is outside the room, and refused
        /// it with "Invalid start location(s)" (the recheck with the building navmesh failed the same way).</summary>
        bool MoveIsNoOp(RoomItem item, FloorPlan fp, Vector3 pos, float rot, PlayerAction a)
        {
            if (!PutBackSpot(item, fp, pos, rot) && !PutBackByWorld(item, a.Get("wpos"), rot)) return false;
            FloorPlan cur = item.FloorPlan;
            a.Args["room"] = Inv.S(Nid(cur.OwningRoom));
            a.Args["pos"] = Inv.V(item.LocalPosition); a.Args["rot"] = Inv.S(item.Rotation);
            try { a.Args["wpos"] = Inv.V(item.WorldPosition); a.Args["rdef"] = Defs.Name(cur.OwningRoom.Definition); } catch (Exception) { }
            if (Role == Core.Coop.Role.Host) a.Args["item"] = Inv.S(Ids.Assign(item));
            Log.Write("BRIDGE MoveItem: put back where it stands on the host (room #" + a.Args["room"] + (ReferenceEquals(cur, fp) ? "" : ", the request named another floor plan") + "); accepted without changes");
            return true;
        }

        /// <summary>True when a move of <paramref name="item"/> to local <paramref name="pos"/>/<paramref name="rot"/> on
        /// <paramref name="fp"/> puts it down where it stands now (same world spot and facing, same map) while it is still on a room's
        /// floor plan here. Read-only; used by MoveIsNoOp and by the edit-lock guard (O64: a put-back the cursor attributed to a
        /// neighbouring room another player is editing changes nothing there, so that lock does not refuse it).</summary>
        /// <summary>S65-1 (PC run 395, bad link): the client named room #35 (another corridor area on its copy, of the same room type)
        /// for a bench that stands in room #1 on the host, at the same world spot (-22,0,8) and facing: the floor-plan compare said False
        /// and the host moved it into #35's plan, where the spot is outside the area, and refused it. The world spot the request carries
        /// is the player's real intent: the same spot and facing as the item stands now is a put-back whatever plan it named.</summary>
        static bool PutBackByWorld(RoomItem item, string wpos, float rot)
        {
            if (item == null || string.IsNullOrEmpty(wpos)) return false;
            FloorPlan cur = item.FloorPlan;
            if (cur == null || !cur.Items.Contains(item) || cur.OwningRoom == null) return false;
            try
            {
                Vector3 d = Inv.V(wpos) - item.WorldPosition;
                return TwoPointCoop.Core.ItemRules.SamePlace(true, d.x, d.y, d.z, item.Rotation, rot);
            }
            catch (Exception) { return false; }
        }

        /// <summary>S65-1: two floor plans of the same room (the object itself, or another plan object the room owns, such as its
        /// editing copy or a plan rebuilt after plots changed).</summary>
        static bool SamePlan(FloorPlan a, FloorPlan b)
        {
            if (a == null || b == null) return false;
            if (ReferenceEquals(a, b)) return true;
            return a.OwningRoom != null && ReferenceEquals(a.OwningRoom, b.OwningRoom);
        }

        internal bool PutBackSpot(RoomItem item, FloorPlan fp, Vector3 pos, float rot)
        {
            if (item == null || fp == null) return false;
            FloorPlan cur = item.FloorPlan;
            if (cur == null || !cur.Items.Contains(item) || cur.OwningRoom == null) return false;
            // S65-1: the same room under another FloorPlan object, same local spot and facing
            if (!ReferenceEquals(cur, fp) && SamePlan(cur, fp)
                && (item.LocalPosition - pos).sqrMagnitude < 0.0025f && Mathf.Abs(Mathf.DeltaAngle(item.Rotation, rot)) < 0.5f) return true;
            Vector3 d;
            try { d = (pos + fp.GetAnchorWorldPos()) - item.WorldPosition; }
            catch (Exception) { return false; }
            return TwoPointCoop.Core.ItemRules.SamePlace(ReferenceEquals(cur.HospitalMap, fp.HospitalMap), d.x, d.y, d.z, item.Rotation, rot);
        }

        /// <summary>The room an item action targets when its NetId is unknown here: the room of the same definition at the item's world
        /// position, which then takes the sender's NetId. Buying and selling plots rebuilds hospital areas on every copy, and the host
        /// numbers the new room only when it is first used (PC run, coop-random-long: "replay of MoveItem failed: unknown room 583", a resync).</summary>
        Room RoomForItem(PlayerAction a)
        {
            string wpos = a.Get("wpos"), rdef = a.Get("rdef");
            int rid = Inv.I(a.Get("room"));
            if (string.IsNullOrEmpty(wpos) || string.IsNullOrEmpty(rdef)) { Log.Write("BRIDGE room #" + rid + " not found by position: the action has no item position or room type"); return null; }
            Room r = null;
            r = RoomAtAfterPlots(() => Game.Level.WorldState.GetRoomAtWorldCoord(Inv.V(wpos), true, true), "item by position");
            if (r == null || r.FloorPlan == null) { Log.Write("BRIDGE room #" + rid + " not found by position: no room at " + wpos + " here"); return null; }
            if (Defs.Name(r.Definition) != rdef) { Log.Write("BRIDGE room #" + rid + " not found by position: the room at " + wpos + " is " + Defs.Name(r.Definition) + " here, not " + rdef); return null; }
            if (Role == Core.Coop.Role.Host)
            {
                // a client that has no NetId for the room sends room 0: the host numbers its own room there, and the broadcast carries it
                a.Args["room"] = Inv.S(Nid(r));
                Log.Write("BRIDGE room #" + a.Args["room"] + " (" + rdef + ") found by the item's position for a request without a room id");
                return r;
            }
            if (rid <= 0) { Log.Write("BRIDGE room not found by position: the host's action has no room id"); return null; }
            // The host's room at that spot now has a new NetId while this copy still knows the room by its old one: the host rebuilt
            // that hospital area (a new Room object, numbered on first use) and this copy did not (PC run, coop-random-long on 0.14.47:
            // "unknown room 454" for a bench whose room was #1 on both copies a minute earlier). The sender's id is the current one
            // for the room there, and this copy has no other live room under it (Find failed), so the room takes the sender's id.
            int had = Ids.IdOf(r);
            if (had != rid) Ids.Bind(rid, r);
            Log.Write("BRIDGE room #" + rid + " (" + rdef + ") found here by the item's position" + (had != 0 && had != rid ? " (was #" + had + " here)" : ""));
            return r;
        }

        // ---- client: a refused move puts the item back ----------------------------------------------------------------
        // A client's MoveItem leaves its own copy off the floor plan (Bridge_PlaceItem lets go of it, as vanilla PlaceItem does)
        // until the host's replay places the same object. If the host refuses (invalid spot, item gone), put it back where
        // BuildEvents.StartItemEdit lifted it from (recorded by Bridge_StartItemEdit), instead of leaving a ghost until a resync.

        sealed class MoveOrigin { public FloorPlan Fp; public Vector3 Pos; public float Rot; }
        readonly System.Runtime.CompilerServices.ConditionalWeakTable<RoomItem, MoveOrigin> _moveOrigins = new System.Runtime.CompilerServices.ConditionalWeakTable<RoomItem, MoveOrigin>();

        /// <summary>Client: items whose MoveItem request is in flight. Bridge_PlaceItem takes such an item off the cursor and leaves it
        /// off every floor plan until the host's replay places it (or a refusal puts it back), so the digest walk saw it nowhere and the
        /// host's counts were one higher for as long as the round trip lasted (run 98, -Net bad-link: world.hospital-items 2 vs 1).
        /// The digests count them where they were picked up, as they do for an item on the cursor. Pruned by InFlightMoves.</summary>
        readonly List<RoomItem> _movesInFlight = new List<RoomItem>();

        internal void MoveSent(RoomItem item) { if (item != null && !_movesInFlight.Contains(item)) _movesInFlight.Add(item); }

        /// <summary>The in-flight moved items still off their floor plans, each with the origin it was lifted from; entries that were
        /// placed (replay, refusal, let go) or lost their origin are dropped.</summary>
        internal List<KeyValuePair<RoomItem, FloorPlan>> InFlightMoves(out List<Vector3> pos, out List<float> rot)
        {
            var list = new List<KeyValuePair<RoomItem, FloorPlan>>(); pos = new List<Vector3>(); rot = new List<float>();
            for (int i = _movesInFlight.Count - 1; i >= 0; i--)
            {
                RoomItem it = _movesInFlight[i]; MoveOrigin o;
                // sold or destroyed while the move was in flight (PC run, coop-random-long: the host sold the bench the client was
                // moving; the digests went on counting it on the client, "world.hospital-items: host=15 here=16", a resync)
                bool gone = it == null || it.HasBeenDestroyed();
                if (gone) { _movesInFlight.RemoveAt(i); if (it != null) _moveOrigins.Remove(it); continue; }
                bool placed = it.FloorPlan != null && it.FloorPlan.Items.Contains(it);
                if (placed || !_moveOrigins.TryGetValue(it, out o) || o.Fp == null) { _movesInFlight.RemoveAt(i); continue; }
                list.Add(new KeyValuePair<RoomItem, FloorPlan>(it, o.Fp)); pos.Add(o.Pos); rot.Add(o.Rot);
            }
            return list;
        }

        internal void RecordMoveOrigin(RoomItem item, FloorPlan fp)
        {
            if (item == null || fp == null) return;
            _moveOrigins.Remove(item);
            _moveOrigins.Add(item, new MoveOrigin { Fp = fp, Pos = item.LocalPosition, Rot = item.Rotation });
        }

        /// <summary>Called by the runner when the host refused one of this copy's requests.</summary>
        public void OnActionRefused(PlayerAction a)
        {
            StepRefused(a);
            HireRefused(a);   // HireRow.cs
            if (EditRefused(a)) return;
            if (RevertOptimistic(a)) return;
            if (a == null || a.Kind != ActionKind.MoveItem || Role != Core.Coop.Role.Client || !InLevel) return;
            RoomItem item = Find<RoomItem>(a.Get("item")); MoveOrigin o;
            if (item == null || !_moveOrigins.TryGetValue(item, out o)) return;
            _moveOrigins.Remove(item);
            if (item.FloorPlan != null && item.FloorPlan.Items.Contains(item)) return;   // already placed again
            ApplyDepth++;
            try
            {
                item.FloorPlan = o.Fp; item.Rotation = o.Rot; item.LocalPosition = o.Pos;
                DropItem(item, o.Fp, Game.WorldState, Game.Level.BuildEvents);
                item.SetValid(true, item.InvalidReasonDebug, item.InvalidReasonDisplay);
                RoomItemAlgorithms.RefreshInvalidItemBounds(o.Fp);
                Log.Write("BRIDGE MoveItem refused: item " + a.Get("item") + " put back");
            }
            catch (Exception ex) { Log.Error("OnActionRefused MoveItem", ex); }
            finally { ApplyDepth--; }
        }

        // ---- client: quick +1/-1 clicks (speed, electricity units, extra staff) ---------------------------------------------------
        /// <summary>The last absolute target sent per stepper, so a second click before the host's replay asks for one more step
        /// instead of the same target again (src/Core/Coop/PendingTargets.cs). Client only.</summary>
        internal static readonly PendingTargets Steps = new PendingTargets(2.0);

        /// <summary>Client: the value the next +1/-1 click of this stepper starts from.</summary>
        internal static int StepBase(string key, int current) { return IsClient ? Steps.Base(key, current, Time.realtimeSinceStartup) : current; }
        internal static void StepSent(string key, int target) { if (IsClient) Steps.Note(key, target, Time.realtimeSinceStartup); }

        static string StepKey(PlayerAction a)
        {
            switch (a.Kind)
            {
                case ActionKind.SetSpeed: return "speed";
                case ActionKind.SetPause: return "pause";
                case ActionKind.DlcAction: return a.Get("op") == "elec" ? "elec." + a.Get("type") : null;
                case ActionKind.RoomSetting: return a.Get("setting") == "extra" ? "extra." + a.Get("room") : null;
                default: return null;
            }
        }

        void StepRefused(PlayerAction a) { if (a != null && Role == Core.Coop.Role.Client) Steps.Forget(StepKey(a)); }

        // ---- client: optimistic changes the host refused ------------------------------------------------------------------
        // Policy, room cosmetics, staff job exclusions and work-life sliders keep the local write while the request travels (smooth UI).
        // A refusal (the room is being edited by someone else, the host is changing level, the staff member is gone, no answer) left that
        // write on the requester's copy only, with nothing to bring it back. Their raisers carry the old value ("was"); a refused one is put
        // back, but only if the value is still the one this request asked for (a later accepted change of the same thing wins).

        // A slider drag sends one request per step, each with the step before it as "was": the chain (src/Core/Coop/OptimisticChain.cs)
        // puts back the last value the host confirmed, so a whole refused drag returns to where it began, not one step short of it.
        internal static readonly OptimisticChain Optimistic = new OptimisticChain();

        /// <summary>The arg that carries the asked-for value of an optimistic action, or null when the action is not optimistic.</summary>
        static string OptimisticField(ActionKind k)
        {
            switch (k)
            {
                case ActionKind.RoomCosmetic: return "def";
                case ActionKind.StaffJobs: return "excl";
                case ActionKind.StaffOutfit: return "option";
                case ActionKind.HospitalPolicy: case ActionKind.StaffWorkLife: return "value";
                default: return null;
            }
        }

        /// <summary>What an optimistic action changes (its kind and every arg but the values), or null.</summary>
        static string OptimisticKey(PlayerAction a, bool needWas = true)
        {
            string field = a == null ? null : OptimisticField(a.Kind);
            if (field == null || (needWas && !a.Args.ContainsKey("was"))) return null;
            var parts = a.Args.Where(kv => kv.Key != field && kv.Key != "was" && kv.Key != "wasstaff" && kv.Key != "done").OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => kv.Key + "=" + kv.Value);
            return a.Kind + "|" + string.Join("|", parts.ToArray());
        }

        /// <summary>Client: an optimistic request leaves (called from Raise).</summary>
        void OptimisticSent(PlayerAction a)
        {
            string key = OptimisticKey(a);
            if (key != null) Optimistic.Sent(key, a.Get("was"), Time.realtimeSinceStartup);
        }

        /// <summary>Client: the replay of an optimistic request, this player's own (closes one open request) or another player's
        /// (its value becomes the one a refusal of this player's open requests puts back, S25-P3).</summary>
        void OptimisticAccepted(PlayerAction a, bool own)
        {
            string key = OptimisticKey(a, own);   // another player's change may carry no "was" (the host's own)
            if (key == null) return;
            if (own) Optimistic.Accepted(key, a.Get(OptimisticField(a.Kind)));
            else Optimistic.OtherAccepted(key, a.Get(OptimisticField(a.Kind)));
        }

        bool RevertOptimistic(PlayerAction a)
        {
            if (a == null || Role != Core.Coop.Role.Client || !InLevel || !a.Args.ContainsKey("was")) return false;
            string field = OptimisticField(a.Kind);
            if (field == null) return false;
            string backTo = Optimistic.Refused(OptimisticKey(a), a.Get("was"));
            ApplyDepth++;
            try
            {
                if (a.Kind == ActionKind.StaffOutfit) { RevertOutfit(a, backTo); return true; }
                string want = a.Get(field);
                if (OptimisticNow(a) != want) { Log.Write("BRIDGE " + a.Kind + " refused, but it was changed again since: left as it is"); return true; }
                var back = new PlayerAction { Player = a.Player, Kind = a.Kind };
                foreach (var kv in a.Args) back.Args[kv.Key] = kv.Value;
                back.Args[field] = backTo;
                back.Args.Remove("default");   // a refused "apply to all" puts the room back, not the type's default (its old value is not known)
                string why; bool ok;
                switch (a.Kind)
                {
                    case ActionKind.HospitalPolicy: ok = ApplyPolicy(back, out why); break;
                    case ActionKind.RoomCosmetic: ok = ApplyCosmetic(back, out why); break;
                    case ActionKind.StaffJobs: ok = ApplyStaffJobs(back, out why); break;
                    default: ok = ApplyWorkLife(back, out why); break;
                }
                Log.Write("BRIDGE " + a.Kind + " refused: local change " + (ok ? "put back to " + backTo : "not put back (" + why + ")"));
            }
            catch (Exception ex) { Log.Error("RevertOptimistic " + a.Kind, ex); }
            finally { ApplyDepth--; }
            return true;
        }

        /// <summary>The current local value of what an optimistic action changed, in the action's own format.</summary>
        string OptimisticNow(PlayerAction a)
        {
            switch (a.Kind)
            {
                case ActionKind.HospitalPolicy:
                {
                    var p = Game.Level.HospitalPolicy;
                    switch (a.Get("name"))
                    {
                        case "DiagnosisCertainty": return Inv.S(p.DiagnosisCertainty);
                        case "QueueWarningLength": return Inv.S(p.QueueWarningLength);
                        case "AutoSendForTreatment": return p.AutoSendForTreatment ? "1" : "0";
                        case "StaffLeaveRooms": return p.StaffLeaveRooms ? "1" : "0";
                        case "StaffTrainingRequests": return p.StaffTrainingRequests ? "1" : "0";
                        case "StaffPromotion": return p.StaffPromotion ? "1" : "0";
                        default: return null;
                    }
                }
                case ActionKind.RoomCosmetic:
                {
                    Room room = Find<Room>(a.Get("room")); var vis = room == null ? null : room.FloorPlanVisual;
                    if (vis == null) return null;
                    object cur = a.Get("part") == "floor" ? (object)vis.FloorVisualOverride : vis.WallVisualOverride;
                    return cur == null ? "" : Defs.AssetName(cur);
                }
                case ActionKind.StaffJobs:
                {
                    Staff s = Find<Staff>(a.Get("staff"));
                    return s == null ? null : ExclusionCsv(s);
                }
                case ActionKind.StaffWorkLife:
                {
                    var mgr = Game.Level.WorkLifeBalanceManager;
                    var bd = mgr == null ? null : mgr.GetBalanceData((StaffDefinition.Type)Inv.I(a.Get("type")), Inv.I(a.Get("rank")));
                    if (bd == null) return null;
                    return Math.Abs(bd.Value - Inv.F(a.Get("value"))) < 0.0001f ? a.Get("value") : Inv.S(bd.Value);
                }
                default: return null;
            }
        }

        // ---- what the local player holds on the cursor -----------------------------------------------------------------
        // A placed item being moved is off its floor plan and owned by a CursorRoomItem (EditMode.Existing); a new hire is a spawned
        // Staff on a CursorStaffHeld whose applicant is still in the pool. Another player's action on the same object must not pull it
        // out from under the cursor: the cursor kept driving a destroyed item (sold, or its room deleted/edited) every frame.

        /// <summary>The applicant the local player is placing as a new hire (CursorStaffHeld), or null.</summary>
        internal static JobApplicant HeldNewApplicant()
        {
            try
            {
                var cm = Game.CursorManager; CursorStaffHeld held;
                if (cm == null || !cm.TryGetActiveMode<CursorStaffHeld>(out held) || held == null) return null;
                return Refl.Get(held, "_applicant") as JobApplicant;
            }
            catch (Exception) { return null; }
        }

        /// <summary>The placed (non-blueprint) item the local player is moving, and its cursor; null when none.</summary>
        static RoomItem HeldItem(out CursorRoomItem cursor)
        {
            cursor = null;
            try
            {
                var cm = Game.CursorManager; if (cm == null) return null;
                var modes = new List<object> { Refl.Get(cm, "_mode") };
                var stack = Refl.Get(cm, "_modeStack") as System.Collections.IEnumerable;
                if (stack != null) foreach (object m in stack) modes.Add(m);
                foreach (object m in modes)
                {
                    var itemCursor = m as CursorRoomItem; if (itemCursor == null) continue;
                    if (Refl.Get(itemCursor, "_editMode").ToString() != "Existing" || Refl.Get(itemCursor, "_floorPlan") is BlueprintFloorPlan) continue;
                    var it = Refl.Get(itemCursor, "_roomItem") as RoomItem;
                    if (it != null) { cursor = itemCursor; return it; }
                }
            }
            catch (Exception ex) { Log.Error("HeldItem", ex); }
            return null;
        }

        static bool TouchesHeld(PlayerAction a, List<object> affected, RoomItem held)
        {
            if (held == null || affected == null) return false;
            switch (a.Kind)
            {
                case ActionKind.SellItem: case ActionKind.MoveItem: case ActionKind.DeleteRoom: case ActionKind.EditRoom: case ActionKind.BuildRoom: break;
                default: return false;
            }
            if (affected.Contains(held)) return true;
            FloorPlan fp = held.FloorPlan;   // a lifted item keeps its floor plan reference (it is only out of Items)
            return fp != null && fp.OwningRoom != null && affected.Contains(fp.OwningRoom);
        }

        /// <summary>Host: refuse another player's sell/move of the item the host is moving, or a delete/edit of its room.</summary>
        string HostHoldGuard(PlayerAction a, List<object> affected)
        {
            CursorRoomItem cur;
            return TouchesHeld(a, affected, HeldItem(out cur)) ? "the host is moving that item" : null;
        }

        /// <summary>Client, before a replay sells/moves the item this player is moving (or deletes/edits its room): let go of it and put
        /// it back where it was picked up (as a cancelled move would without the sell), then the replay changes it as on every copy.</summary>
        void ReleaseHeldFor(PlayerAction a, List<object> affected)
        {
            CursorRoomItem cur;
            RoomItem item = HeldItem(out cur);
            if (cur == null || !TouchesHeld(a, affected, item)) return;
            try
            {
                LetGoOfHeld(item, cur, true);
                Log.Write("BRIDGE " + a.Kind + " from player " + a.Player + " touches the item held here: let go of it first");
                CoopUi.Toast("Another player changed the item you were moving", ToastKind.Warn);
                SendItemHold(item, false);
            }
            catch (Exception ex) { Log.Error("ReleaseHeldFor", ex); }
        }

        /// <summary>Let go of the item on this copy's cursor and put it back where StartItemEdit lifted it (no sell). popCursor false:
        /// the cursor is being destroyed anyway (its DestroyRoomItem, which then finds no item). False when the origin is unknown.</summary>
        bool LetGoOfHeld(RoomItem item, CursorRoomItem cur, bool popCursor)
        {
            MoveOrigin o;
            if (!_moveOrigins.TryGetValue(item, out o)) o = null;
            if (o == null && !popCursor) return false;   // nowhere to put it: leave the vanilla cancel alone
            ApplyDepth++;
            try
            {
                Game.Level.BuildingLogic.StopEditingRoomObject(item);
                if (item.Visual != null) item.Visual.DisableAndDestroyEditingVisuals();
                Refl.Set(cur, "_roomItem", null);   // the cursor's Destroy would otherwise sell it (DestroyRoomItem)
                if (ReferenceEquals(Refl.Get(Game.Level.BuildEvents, "_itemBeingEdited"), item)) Refl.Set(Game.Level.BuildEvents, "_itemBeingEdited", null);
                if (popCursor) Game.CursorManager.PopMode<CursorRoomItem>();
                if (o != null)
                {
                    _moveOrigins.Remove(item);
                    if (!o.Fp.Items.Contains(item))
                    {
                        item.FloorPlan = o.Fp; item.Rotation = o.Rot; item.LocalPosition = o.Pos;
                        DropItem(item, o.Fp, Game.WorldState, Game.Level.BuildEvents);
                        item.SetValid(true, item.InvalidReasonDebug, item.InvalidReasonDisplay);
                        RoomItemAlgorithms.RefreshInvalidItemBounds(o.Fp);
                    }
                }
                return o != null;
            }
            finally { ApplyDepth--; }
        }

        // ---- per-item holds: two clients moving one item (src/Core/Coop/ItemHolds.cs) ----------------------------------------------

        /// <summary>Host: which client is moving which item.</summary>
        internal readonly ItemHolds Holds = new ItemHolds();

        static string HolderName(int p) { string n = NameOfPlayer(p); return string.IsNullOrEmpty(n) ? (p == 0 ? "the host" : "player " + (p + 1)) : n; }

        /// <summary>Client: tell the host this player picked up (on) or let go of (off) a placed item. Moves and sells end a hold on
        /// the host by themselves.</summary>
        internal void SendItemHold(RoomItem item, bool on)
        {
            if (Role != Core.Coop.Role.Client || item == null) return;
            int id = Ids.IdOf(item); if (id == 0) return;
            if (on) _holdLocal = id; else if (_holdLocal == id) _holdLocal = 0;
            Raise(ActionKind.EditLock, new Dictionary<string, string> { { "item", Inv.S(id) }, { "on", on ? "1" : "0" } }, null, false);
        }

        // Sweep 9: client, the item this player last asked the host to hold. A resync reloads this copy (the cursor and its item are
        // gone) while the host keeps the hold for ItemHolds.MaxSeconds (180 s): every other player, the host included, was refused
        // that item and edits of its room for three minutes. ResetLevelState turns it into a release sent once this copy runs again
        // (EditTick, ItemReleaseTick). A release of an item this player no longer holds is a no-op on the host (ItemHolds.Release).
        int _holdLocal, _holdRelease, _holdReleaseTries; float _holdReleaseAt;

        /// <summary>Client, every frame in a level: send the release of a hold lost with a reload (not while this copy holds that item again).</summary>
        void ItemReleaseTick()
        {
            if (_holdRelease == 0 || Time.realtimeSinceStartup < _holdReleaseAt) return;
            int id = _holdRelease; _holdRelease = 0;
            CursorRoomItem cur;
            RoomItem held = HeldItem(out cur);
            if (held != null && Ids.IdOf(held) == id) return;   // picked up again since: that hold is current
            Log.Write("BRIDGE item hold: copy reloaded while moving item " + id + "; asking the host to release it");
            Raise(ActionKind.EditLock, new Dictionary<string, string> { { "item", Inv.S(id) }, { "on", "0" } }, null, false);
        }

        /// <summary>ResetLevelState (client): a hold this copy had goes with the reload.</summary>
        void ItemHoldReloaded()
        {
            int held = Role == Core.Coop.Role.Client ? _holdLocal : 0;
            _holdLocal = 0; _holdRelease = held; _holdReleaseTries = 0;
            if (held != 0) _holdReleaseAt = Time.realtimeSinceStartup + 2f;
        }

        /// <summary>Client: the host refused a release (it was away): ask again a little later, a few times.</summary>
        void ItemReleaseRefused(PlayerAction a)
        {
            if (a.Get("on") != "0" || _holdReleaseTries++ >= 5) return;
            _holdRelease = Inv.I(a.Get("item")); _holdReleaseAt = Time.realtimeSinceStartup + 2f;
        }

        /// <summary>Host: a client's pickup (on=1) or let-go (on=0) of an item.</summary>
        bool ApplyItemHold(PlayerAction a, out string refuse)
        {
            refuse = null;
            int iid = Inv.I(a.Get("item"));
            if (a.Get("on") != "1") { Holds.Release(iid, a.Player); return true; }
            RoomItem it = Find<RoomItem>(iid);
            if (it == null) { refuse = "unknown item " + iid; return false; }
            CursorRoomItem cur;
            if (ReferenceEquals(HeldItem(out cur), it)) { refuse = "the host is moving that item"; return false; }
            string why = Locks.CheckAny(new[] { RoomIdOfArgs(a.Args) }, a.Player, NameOfPlayer);
            if (why != null) { refuse = why; return false; }
            int holder;
            if (!Holds.TryAcquire(iid, a.Player, Time.realtimeSinceStartup, out holder)) { refuse = HolderName(holder) + " is moving that item"; return false; }
            return true;
        }

        /// <summary>Host: the client this hold belongs to, when another player's action would sell/move the item or delete/edit its room.</summary>
        string ItemHoldGuard(PlayerAction a) { return HoldConflict(a.Kind, a.Args, a.Player); }

        internal string HoldConflict(ActionKind kind, IDictionary<string, string> args, int player)
        {
            if (Holds.Count == 0 || args == null) return null;
            double now = Time.realtimeSinceStartup;
            switch (kind)
            {
                case ActionKind.MoveItem: case ActionKind.SellItem:
                {
                    int h = Holds.HolderOf(Inv.I(args.ContainsKey("item") ? args["item"] : "0"), now);
                    return h >= 0 && h != player ? HolderName(h) + " is moving that item" : null;
                }
                case ActionKind.DeleteRoom: case ActionKind.EditRoom: case ActionKind.BuildRoom:
                {
                    int rid = kind == ActionKind.BuildRoom ? 0 : Inv.I(args.ContainsKey("room") ? args["room"] : "0");
                    var sell = kind == ActionKind.DeleteRoom ? new List<int>() : SellIdsOf(args);   // S25-E3: items the edit's accept sells
                    if (rid <= 0 && sell.Count == 0) return null;
                    foreach (var kv in Holds.All)
                    {
                        if (kv.Value == player || Holds.HolderOf(kv.Key, now) < 0) continue;
                        if (sell.Contains(kv.Key)) return HolderName(kv.Value) + " is moving an item this edit sells";
                        if (rid <= 0) continue;
                        RoomItem it = Find<RoomItem>(kv.Key);
                        Room r = it == null || it.FloorPlan == null ? null : it.FloorPlan.OwningRoom;
                        if (r != null && Ids.IdOf(r) == rid) return HolderName(kv.Value) + " is moving an item in this room";
                    }
                    return null;
                }
                default: return null;
            }
        }

        /// <summary>Host, picking up an item: the client moving it, or null.</summary>
        internal string HostPickupConflict(RoomItem item)
        {
            int id = Ids.IdOf(item); if (id == 0 || Holds.Count == 0) return null;
            int h = Holds.HolderOf(id, Time.realtimeSinceStartup);
            return h > 0 ? HolderName(h) + " is moving that item" : null;
        }

        /// <summary>Client, cancelling a move (CursorRoomItem.DestroyRoomItem, which would sell the item on this copy): put the item back
        /// where it was picked up instead. False when the origin is unknown (the vanilla sell goes ahead).</summary>
        internal bool PutBackForSell(RoomItem item, object cursor)
        {
            var cur = cursor as CursorRoomItem;
            if (cur == null) return false;
            try { return LetGoOfHeld(item, cur, false); }
            catch (Exception ex) { Log.Error("PutBackForSell", ex); return false; }
        }

        /// <summary>Client: the host refused this player's pickup: someone else holds the item. Let go of it (put back, no sell).</summary>
        void ItemHoldRefused(PlayerAction a)
        {
            if (a.Get("on") != "1") return;
            CursorRoomItem cur;
            RoomItem held = HeldItem(out cur);
            if (held == null || Ids.IdOf(held) != Inv.I(a.Get("item"))) return;
            try { LetGoOfHeld(held, cur, true); Log.Write("BRIDGE item hold refused: let go of item " + a.Get("item")); }
            catch (Exception ex) { Log.Error("ItemHoldRefused", ex); }
        }

        static RoomFloorPlanVisual VisualOf(FloorPlan fp)
        {
            Room r = fp.OwningRoom;
            RoomFloorPlanVisual v = r != null ? r.FloorPlanVisual : null;
            return v ?? (fp.HospitalMap != null ? fp.HospitalMap.RoomVisual : null);
        }

        /// <summary>Take a placed item off its floor plan: the non-blueprint branch of BuildEvents.StartItemEdit.</summary>
        /// <summary>The cursor's validation of an item where it now stands: a RoomBuildingNavMesh of its hospital map (shared with the
        /// host's own cursor, so only when none is in use for another map), item validation in Set mode. True if the item is valid.</summary>
        static bool CursorCheckPasses(RoomItem item, FloorPlan fp, Level level, WorldState ws)
        {
            if (fp.HospitalMap == null) return false;
            var bl = level.BuildingLogic;
            var current = Refl.Get(bl, "_roomBuildingNavMesh") as RoomBuildingNavMesh;
            if (current != null && !ReferenceEquals(current.HospitalMap, fp.HospitalMap)) { Log.Write("BRIDGE start-location recheck skipped: the host's cursor holds another map's navmesh"); return false; }
            RoomBuildingNavMesh nm = bl.GetRoomBuildingNavMesh(fp.HospitalMap);
            try
            {
                if (current == null) nm.Reset();
                nm.UpdateFrom(fp, bl.CurrentBlueprintFloorPlan, ws.Anchor);
                RoomItemAlgorithms.Validate(ItemValidateMode.Set, false, item, ws, null, nm, null);
                if (!item.IsValid) Log.Write("BRIDGE start-location recheck with the building navmesh also failed: " + item.InvalidReasonDebug + " at " + Inv.V(item.WorldPosition));
                return item.IsValid;
            }
            catch (Exception ex) { Log.Error("CursorCheckPasses", ex); return false; }
            finally { bl.ReleaseRoomBuildingNavMesh(); }
        }

        static void LiftItem(RoomItem item, WorldState ws)
        {
            FloorPlan from = item.FloorPlan;
            if (from == null || !from.Items.Contains(item)) return;
            from.RemoveItem(item);
            RoomFloorPlanVisual v = VisualOf(from); if (v != null) v.CreateRoomItems();
            item.RemoveFromWorld(true);
            ws.RemoveNeedSatisfyingRoomItem(item);
            RoomAlgorithms.ValidateRoomItems(ItemValidateMode.Set, item.MapTileBound, from, ws, null, null);
        }

        /// <summary>Put an item on a floor plan: the non-blueprint branch of CursorRoomItem.PlaceItem up to the validation.</summary>
        static void DropItem(RoomItem item, FloorPlan fp, WorldState ws, BuildEvents be)
        {
            item.EnableAttributes(true);
            RoomPrestige before = GameAlgorithms.CalculateRoomPrestige(fp);
            fp.AddItem(item);
            if (!fp.Definition.IsHospitalOrBay)
                be.OnFloorPlanPrestigeUpdated.InvokeSafe(fp, before, GameAlgorithms.CalculateRoomPrestige(fp));
            RoomFloorPlanVisual visual = VisualOf(fp);
            if (visual != null) visual.CreateRoomItems();
            item.AddToWorld(true);
            if (fp.OwningRoom == null || fp.OwningRoom.IsOpen) ws.AddNeedSatisfyingRoomItem(item);
            RoomAlgorithms.ValidateRoomItems(ItemValidateMode.Set, item.MapTileBound, fp, ws, null, null);
        }

        bool ApplySellItem(PlayerAction a, out string refuse)
        {
            refuse = null;
            RoomItem item = Find<RoomItem>(a.Get("item"));
            if (item == null && Role == Core.Coop.Role.Client)
            {
                // the requester of a cancelled move (Bridge_CancelMoveSell) destroyed its own copy already and dropped the id
                Log.Write("BRIDGE SellItem replay: item " + a.Get("item") + " already gone here");
                return true;
            }
            if (item == null) { refuse = "unknown item " + a.Get("item"); return false; }
            if (Role != Core.Coop.Role.Client)
            {
                // CursorDeleteObject silently ignores these (and the id would have been dropped while the item stayed)
                Room owner = item.OwningRoom;
                if (owner != null && (owner.Definition.UseBlueprintEditMode(item.Definition) || !item.Definition.CanBeSold())) { refuse = "that item cannot be sold on its own"; return false; }
            }
            Ids.Remove(item);
            Refl.Call(Game.Level.BuildEvents, "CursorDeleteObject", item);   // the game's sell path: refund, destroy, revalidate
            return true;
        }

        // ---- plots ----------------------------------------------------------------------------------------------------

        /// <summary>Client: finish the construction of every bought plot still being built, so a room the host has already built on it can
        /// be replayed. Each copy builds a bought plot on its own clock, and the host's BuildRoom arrived 0.25 s after the purchase while
        /// this copy's plot was not built yet (PC run, coop-random-long on 0.14.49: "replay of BuildRoom failed: no built hospital plot
        /// under the footprint", a resync). The host only builds on a finished plot, so it is finished there. True if any was.</summary>
        bool FinishBoughtPlots(WorldState ws, string why = "BuildRoom replay")
        {
            int done = 0;
            foreach (HospitalPlot p in ws.HospitalPlots)
            {
                if (p == null || !p.Bought || p.Built) continue;
                try { p.Update(p.Definition.TimeToBuild + 1f); } catch (Exception ex) { Log.Error("FinishBoughtPlots", ex); }
                if (p.Built) done++;
            }
            Log.Write("BRIDGE " + why + " found no built plot: finished " + done + " bought plot(s) still being built here");
            return done > 0;
        }

        /// <summary>A room lookup by position for a replay or a host decision. On a client that finds nothing, a bought plot may still be
        /// under construction here (each copy builds it on its own clock; its area is findable only once built): finish the bought plots
        /// and look again, as the BuildRoom replay does. A staff drop, an item placed by position, a hire's drop and a "roomid"
        /// announcement on a plot the host had just finished used to fail on the client (sweep 20, S20-S2).</summary>
        internal Room RoomAtAfterPlots(Func<Room> look, string why)
        {
            Room r = null;
            try { r = look(); } catch (Exception) { }
            if (r != null || Role != Core.Coop.Role.Client || Game.WorldState == null) return r;
            if (!FinishBoughtPlots(Game.WorldState, why)) return null;
            try { r = look(); } catch (Exception) { }
            return r;
        }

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

        /// <summary>OnStaffFired is a multicast event (~15 subscribers: schedulers, work-life balance, training rooms, staff challenges,
        /// hospital events, menus). Staff.Fire ignores a second call, the other subscribers do not: two players firing the same staff
        /// member (or a fire racing a resignation) ran all of them twice. The host refuses a staff member already leaving.</summary>
        bool ApplyFire(PlayerAction a, out string refuse)
        {
            Staff s = Find<Staff>(a.Get("staff"));
            if (s == null) { refuse = "unknown staff " + a.Get("staff"); return false; }
            if (Role != Core.Coop.Role.Client && (s.HasBeenFired() || s.HasResigned())) { refuse = "that staff member is already leaving"; return false; }
            refuse = null;
            Game.Level.CharacterEvents.OnStaffFired.InvokeSafe(s);
            return true;
        }

        /// <summary>Host: refuse unless the staff is ready (Staff.Promote is a silent no-op otherwise). Client replay: the host
        /// already promoted, but this copy's XP/training sim may lag, and Staff.Promote checks IsReadyForPromotion itself, so the
        /// replay used to do nothing and ranks diverged. Mark it ready first (what Staff.AutoPromote does).</summary>
        bool ApplyPromote(PlayerAction a, out string refuse)
        {
            Staff s = Find<Staff>(a.Get("staff"));
            if (s == null) { refuse = "unknown staff " + a.Get("staff"); return false; }
            if (Role == Core.Coop.Role.Client) { if (!s.IsReadyForPromotion) Refl.SetProp(s, "IsReadyForPromotion", true); }
            else if (!s.IsReadyForPromotion) { refuse = "staff is not ready for promotion"; return false; }
            refuse = null;
            Game.Level.CharacterEvents.OnStaffPromote.InvokeSafe(s, Inv.I(a.Get("salary")));
            if (Role == Core.Coop.Role.Host) a.Args["salary"] = Inv.S(s.GetSalary());   // what the host's copy really has (Sweep 62)
            else TakeHostSalary(s, Inv.I(a.Get("salary"), -1), "promotion");
            return true;
        }

        /// <summary>Hire: Args "applicant" (key, see Entities), host-assigned "staff" NetId and "pos" on the way back. The host puts
        /// the applicant's data (ApplicantData) in Blob, so a client whose pool lacks that applicant builds the same one.</summary>
        bool ApplyHire(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var level = Game.Level; var cm = level.CharacterManager;
            JobApplicant app;
            if (Role == Core.Coop.Role.Client)
            {
                string how;
                app = ResolveHireApplicant(a, out how);
                if (app == null) { refuse = "unknown applicant " + a.Get("applicant") + " (" + how + ")"; return false; }
                if (how != "pool") Log.Write("BRIDGE hire: applicant " + a.Get("applicant") + " " + how);
            }
            else
            {
                app = FindApplicant(a.Get("applicant"));
                if (app == null)
                {
                    // S61-1 (PC run 379): the pool's expiry timer dropped the applicant (Applicants[0], the one a hire usually names)
                    // while this client's hire was on the way. Hire it anyway: every client already got the host's applicant.remove
                    // before this action, so its replay finds the applicant among the recently removed (or rebuilds it from Blob).
                    app = TakeExpiredApplicant(a.Get("applicant"));
                    if (app != null) Log.Write("BRIDGE hire: applicant " + a.Get("applicant") + " had just left the host's pool (expired); hired anyway");
                }
                if (app == null) { refuse = "unknown applicant " + a.Get("applicant"); return false; }
                if (!cm.CanSpawnMoreStaff) { refuse = "staff limit reached"; return false; }
                // The host's own pickup (OnStaffHireEvent) leaves the applicant in the pool until the drop: hiring it for a client now
                // made a second staff member from the same applicant when the host dropped its own (two staff, two fees, on every copy).
                if (ReferenceEquals(HeldNewApplicant(), app)) { refuse = "the host is placing that applicant"; return false; }
                if (!level.FinanceManager.CanAfford(app.RecruitmentFee)) { refuse = "cannot afford fee"; return false; }
                try { a.Blob = CaptureApplicant(app).Encode(); } catch (Exception ex) { Log.Error("hire: applicant data", ex); }
            }
            Vector3 pos = a.Args.ContainsKey("pos") ? Inv.V(a.Get("pos")) : level.WorldState.GetRandomHospitalEntrance();
            Staff staff = cm.SpawnStaff(app, pos, false);
            level.CharacterEvents.OnStaffHired.InvokeSafe(staff, app, app.RecruitmentFee);   // fee, OnNewHireStaffHired, applicant leaves the pool
            // The drop the hiring player's cursor does (CursorStaffHeld.DropComplete -> OnStaffDrop): without it the scheduler and room logics
            // never saw the new hire arrive. jobSearch:true is what Level.SpawnStaffMember (a spawn without a cursor) passes.
            try
            {
                Room dropRoom = RoomAtAfterPlots(() => level.WorldState.GetRoomAtWorldCoord(pos, true, false), "hire drop");
                if (dropRoom != null) level.CharacterEvents.OnStaffDrop.InvokeSafe(staff, dropRoom, true);
            }
            catch (Exception ex) { Log.Error("hire: OnStaffDrop", ex); }
            if (Role == Core.Coop.Role.Host) { a.Args["staff"] = Inv.S(Ids.Assign(staff)); a.Args["pos"] = Inv.V(pos); a.Args["salary"] = Inv.S(staff.GetSalary()); }
            else
            {
                int id = Inv.I(a.Get("staff")); if (id > 0) Ids.Bind(id, staff);
                // Sweep 62: the new staff member's salary is the applicant's CalculateDesiredSalary (float maths, truncated) on each copy;
                // take the host's exact value (an older host sends none: -1, left as computed).
                TakeHostSalary(staff, a.Args.ContainsKey("salary") ? Inv.I(a.Get("salary"), -1) : -1, "hire");
                // this player's own hire came: its pending mark ends now, not 15 s later as a false "got no answer in time" (S58-1)
                HirePending.Forget(a.Get("applicant"));
            }
            return true;
        }

        // ---- finance / research / prices ----------------------------------------------------------------------------

        bool ApplyPrice(PlayerAction a, out string refuse)
        {
            refuse = null;
            Type t = typeof(Room).Assembly.GetType(a.Get("type"));
            object def = t == null ? null : Defs.Find(t, a.Get("def"));
            if (def == null) { refuse = "unknown price modifier " + a.Get("type") + "/" + a.Get("def"); return false; }
            int value = Inv.I(a.Get("value"));
            if (Role != Core.Coop.Role.Client)
            {
                // S29-R4: the prices menu clamps to its row's range (PricesMenu2Row.cs:169); a request could carry any int. The host
                // clamps to the same range and broadcasts what it applied.
                int min, max; PriceRange(def, out min, out max);
                int clamped = Mathf.Clamp(value, min, max);
                if (clamped != value) { Log.Write("BRIDGE price " + a.Get("def") + ": " + value + " clamped to " + clamped + " (menu range " + min + ".." + max + ")"); value = clamped; }
                a.Args["value"] = Inv.S(value);
            }
            Game.FinanceManager.PriceModifiers.SetModifier((IPriceModifier)def, value);
            return true;
        }

        /// <summary>The prices menu's range for a modifier (PricesMenu2.cs:140-171, from LevelConfig.GetPriceModifiablesConfig): rooms use
        /// the diagnosis range, illnesses the treatment range, a FinanceModifier its Modifiable row's. Unknown: the config defaults (-50..50).</summary>
        static void PriceRange(object def, out int min, out int max)
        {
            min = -50; max = 50;
            try
            {
                var cfg = Game.Level == null || Game.Level.Config == null ? null : Game.Level.Config.GetPriceModifiablesConfig();
                if (cfg == null) return;
                if (def is RoomDefinition) { min = cfg.DiagnosisPercentageMin; max = cfg.DiagnosisPercentageMax; return; }
                if (def is IllnessDefinition) { min = cfg.TreatmentPercentageMin; max = cfg.TreatmentPercentageMax; return; }
                if (cfg.Modifiables != null)
                    foreach (PriceModifiablesConfig.Modifiable m in cfg.Modifiables)
                        if (m != null && m.FinanceModifier != null && ReferenceEquals(m.FinanceModifier.Instance, def)) { min = m.PercentageMin; max = m.PercentageMax; return; }
            }
            catch (Exception ex) { Log.Error("PriceRange", ex); }
        }

        /// <summary>MarketingCampaignDefinition is abstract: the assets are SharedInstance of its three subclasses, so Defs.Find on the base type
        /// never found anything (every campaign start was refused "unknown marketing item or campaign"). The request names the subclass
        /// ("dtype"); a request without it tries each.</summary>
        static MarketingCampaignDefinition FindCampaign(string dtype, string name)
        {
            if (string.IsNullOrEmpty(dtype) || dtype == "GeneralMarketingCampaignDefinition") { var g = Defs.Find<GeneralMarketingCampaignDefinition>(name); if (g != null) return g; }
            if (string.IsNullOrEmpty(dtype) || dtype == "RecruitmentMarketingCampaignDefinition") { var r = Defs.Find<RecruitmentMarketingCampaignDefinition>(name); if (r != null) return r; }
            if (string.IsNullOrEmpty(dtype) || dtype == "IllnessMarketingCampaignDefinition") return Defs.Find<IllnessMarketingCampaignDefinition>(name);
            return null;
        }

        bool ApplyCampaign(PlayerAction a, out string refuse)
        {
            refuse = null;
            RoomItem item = Find<RoomItem>(a.Get("item"));
            var comp = item == null ? null : item.GetComponent<MarketingCampaignComponent>();
            if (a.Get("cancel") == "1")
            {
                if (comp == null) { refuse = "unknown marketing item"; return false; }
                if (comp.ActiveCampaign == null) { refuse = "no active campaign"; return false; }
                comp.EndCampaign(true);
                return true;
            }
            MarketingCampaignDefinition def = FindCampaign(a.Get("dtype"), a.Get("def"));
            if (comp == null || def == null) { refuse = "unknown marketing item or campaign"; return false; }
            int months = Inv.I(a.Get("duration"), 1);
            if (Role != Core.Coop.Role.Client)
            {
                // MarketingCampaignComponent.Cost reads _activeCampaign, which is null before a start: reading it threw a
                // NullReferenceException here, so every client's campaign was refused. The menu's own check (MarketingCampaignMenu): launch
                // cost + months * monthly spend of the chosen campaign. A second start on a busy item (two players) is refused.
                if (comp.ActiveCampaign != null) { refuse = "a campaign is already running there"; return false; }
                int cost = def.LaunchCost + months * def.MonthlySpend;
                if (!Game.FinanceManager.CanAfford(cost)) { refuse = "cannot afford the campaign (" + cost + ")"; return false; }
            }
            comp.StartCampaign(def, months);
            return true;
        }

        bool ApplyLoan(PlayerAction a, bool take, out string refuse)
        {
            refuse = null;
            var lm = Game.Level.LoanManager;
            int i = Inv.I(a.Get("offer"), -1);
            if (i < 0 || i >= lm.Offers.Count) { refuse = "bad loan offer " + i; return false; }
            LoanOffer o = lm.Offers[i];
            if (Role != Core.Coop.Role.Client)
            {
                if (take && (o.Active || !o.Available)) { refuse = "loan offer not available"; return false; }
                if (!take && !o.Active) { refuse = "no such active loan"; return false; }
                if (!take && !Game.FinanceManager.CanAfford(o.OutstandingBalance)) { refuse = "cannot afford to repay"; return false; }
            }
            if (take && a.Args.ContainsKey("amount"))
                o.Amount = Mathf.Clamp(Inv.I(a.Get("amount"), o.Amount), o.MinLoanAmount, o.MaxLoanAmount);   // the requester's chosen amount
            if (take) lm.TakeOutLoan(o); else lm.RepayLoan(o);
            return true;
        }

        bool ApplyResearch(PlayerAction a, out string refuse)
        {
            refuse = null;
            RoomItem item = Find<RoomItem>(a.Get("item"));
            var pdef = Defs.Find<ResearchProjectDefinition>(a.Get("project"));
            ResearchProject proj = pdef == null ? null : Game.Level.ResearchManager.GetProject(pdef);
            if (item == null || proj == null) { refuse = "unknown research item or project"; return false; }
            if (a.Get("remove") == "1")
            {
                var rc = item.GetComponent<ResearchProjectComponent>();
                if (rc == null || rc.Project != proj) { refuse = "project is not assigned to that item"; return false; }
                Game.Level.ResearchManager.RemoveResearchProject(proj, item);
                return true;
            }
            var assigned = item.GetComponent<ResearchProjectComponent>();
            if (assigned == null) { refuse = "that item cannot research"; return false; }
            // The research menus assign only to an idle item; AssignProject itself does not clear the old project, whose Assigned list
            // then kept the item (two players assigning to the same desk). The host refuses a busy item.
            if (Role != Core.Coop.Role.Client && assigned.Project != null) { refuse = "that item is already researching"; return false; }
            // the research menu lists only valid projects (not complete, not excluded here, unlocked or prerequisites met) (S25-D4)
            if (Role != Core.Coop.Role.Client && !proj.IsValid(Game.Level)) { refuse = "that research project isn't available (finished, excluded here or its prerequisites aren't met)"; return false; }
            // the research menu greys Start out when the greenlight fee is not affordable; the fee is paid on every assignment (S27-M2)
            if (Role != Core.Coop.Role.Client && !(item.FloorPlan is BlueprintFloorPlan) && !Game.FinanceManager.CanAfford(pdef.GreenlightCost))
            { refuse = "cannot afford the greenlight fee (" + pdef.GreenlightCost + ")"; return false; }
            Game.Level.ResearchManager.AssignProject(proj, item);
            return true;
        }

        // ---- training, staff drop, policy, cosmetics, challenges ------------------------------------------------------------

        bool ApplyTraining(PlayerAction a, out string refuse)
        {
            refuse = null;
            if (a.Get("cancel") == "1") return ApplyTrainingCancel(a, out refuse);   // src/Mod/Bridge/Training.cs
            Room room = Find<Room>(a.Get("room"));
            var logic = room == null ? null : room.GetComponent<RoomLogicTrainingRoom>();
            var course = Defs.Find<QualificationDefinition>(a.Get("course"));
            Staff trainer = a.Get("guest").Length > 0 ? ResolveGuestTrainer(a, course) : Find<Staff>(a.Get("trainer"));
            if (logic == null || course == null || trainer == null) { refuse = "unknown training room, course or trainer"; return false; }
            var trainees = new List<Staff>();
            foreach (string id in a.Get("trainees").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                Staff t = Find<Staff>(id);
                if (t == null) { refuse = "unknown trainee " + id; return false; }
                if (t != trainer && !trainees.Contains(t)) trainees.Add(t);
            }
            if (trainees.Count == 0) { refuse = "no trainees"; return false; }
            if (Role != Core.Coop.Role.Client)
            {
                if (!room.IsOpen && !room.CanBeOpened()) { refuse = "training room cannot be opened"; return false; }
                // StartTraining has no guard: a second course in a busy room (two players) replaced the teacher and kept the old pupils
                if (!logic.IsAvailable) { refuse = "that training room is already in use"; return false; }
                if (IsLeaving(trainer) || trainees.Exists(t => IsLeaving(t))) { refuse = "that staff member is already leaving"; return false; }
                // the training menu lists only staff who are not on (or on the way to) a course already, and never more pupils than the
                // room seats (TrainingMenu.CalculateAvailableTrainers/Trainees): two players booked one doctor on two courses (S27-S3)
                if ((!(trainer is GuestTrainer) && !trainer.IsReadyForTraining()) || trainees.Exists(t => !t.IsReadyForTraining()))
                { refuse = "that staff member is already in training"; return false; }
                if (room.FloorPlan != null && trainees.Count > room.FloorPlan.MaxCapacity) { refuse = "too many trainees for that room"; return false; }
                // a guest trainer's upfront fee and per-pupil cost (TrainingMenu.CanAffordGuestTrainer) (S27-M2)
                var guest = trainer as GuestTrainer;
                if (guest != null)
                {
                    var skill = guest.Definition.GetSkill(course);
                    if (skill != null)
                    {
                        int cost = skill.GetUpfrontCost(guest.Level) + skill.GetCostPerTrainee(guest.Level) * trainees.Count;
                        if (!Game.FinanceManager.CanAfford(cost)) { refuse = "cannot afford the guest trainer (" + cost + ")"; return false; }
                    }
                }
            }
            logic.StartTraining(course, trainer, trainees);
            return true;
        }

        /// <summary>Staff let go in a room (see Bridge_StaffDropComplete). The host stands the staff at the spot the way
        /// AbortPickup/PlaceInWorld leave one, then raises OnStaffDrop(jobSearch:false) so the scheduler and room logics pick it up.
        /// Clients replay that (their staff is also moved: the replay of a request from another player, or a snap for the requester).</summary>
        bool ApplyStaffDrop(PlayerAction a, out string refuse)
        {
            refuse = null;
            Staff s = Find<Staff>(a.Get("staff"));
            if (s == null) { refuse = "unknown staff " + a.Get("staff"); return false; }
            // fired or resigned: walking out (a resignation is the host's decision, so every copy agrees at this point in the stream).
            // A drop teleported and interrupted a resigned staff member's walk out (sweep 18, S18-2); same text as the other leaving refusals,
            // so the optimistic client puts nothing back (RestorePolicy)
            if (IsLeaving(s)) { refuse = "that staff member is already leaving"; return false; }
            // the host's player is carrying that staff member: its own drop decides (a job given while on the cursor would be dropped again)
            if (Role == Core.Coop.Role.Host && s.GetComponent<StaffPickedUpState>() != null) { refuse = "the host is moving that staff member"; return false; }
            Vector3 pos = Inv.V(a.Get("pos"));
            var ws = Game.WorldState;
            Room room = RoomAtAfterPlots(() => ws.GetRoomAtWorldCoord(pos, true, false), "staff drop");
            if (room == null) { refuse = "no room at the drop spot"; return false; }
            if (room.FloorPlan.HospitalMap.Plot.Definition.UseEnergyUI) { refuse = "cannot drop staff there"; return false; }
            if (s.GetComponent<StaffPickedUpState>() == null && (pos - s.Position).sqrMagnitude > 0.01f)
            {
                s.Interrupt();
                s.NavPath.RemoveFromNavWorld();
                s.Position = pos;
                s.ForceUpdateRoomUsing(room);
                s.NavPath.PutBackInNavWorld();
                s.Resume();
            }
            Game.Level.CharacterEvents.OnStaffDrop.InvokeSafe(s, room, false);
            return true;
        }

        bool ApplyPolicy(PlayerAction a, out string refuse)
        {
            refuse = null;
            var p = Game.Level.HospitalPolicy;
            string v = a.Get("value");
            switch (a.Get("name"))
            {
                case "DiagnosisCertainty": p.DiagnosisCertainty = Mathf.Clamp(Inv.F(v, p.DiagnosisCertainty), p.Config.DiagnosisCertaintyMin, p.Config.DiagnosisCertaintyMax); break;
                case "QueueWarningLength": p.QueueWarningLength = Mathf.Clamp(Inv.I(v, p.QueueWarningLength), p.Config.QueueWarningMin, p.Config.QueueWarningMax); break;
                case "AutoSendForTreatment": p.AutoSendForTreatment = v == "1"; break;
                case "StaffLeaveRooms": p.StaffLeaveRooms = v == "1"; break;
                case "StaffTrainingRequests": p.StaffTrainingRequests = v == "1"; break;
                case "StaffPromotion": p.StaffPromotion = v == "1"; break;
                default: refuse = "unknown policy " + a.Get("name"); return false;
            }
            return true;
        }

        bool ApplyCosmetic(PlayerAction a, out string refuse)
        {
            refuse = null;
            Room room = Find<Room>(a.Get("room"));
            var vis = room == null ? null : room.FloorPlanVisual;
            if (vis == null) { refuse = "unknown room " + a.Get("room"); return false; }
            string name = a.Get("def");
            if (a.Get("part") == "floor")
            {
                IFloorVisualOverrideDefinition d = name == "" ? null : Defs.AssetByName<FloorVisualOverrideDefinition>(name);
                if (name != "" && d == null) { refuse = "unknown floor style " + name; return false; }
                vis.FloorVisualOverride = d;
                if (a.Get("default") == "1") Game.Level.RoomCustomisations.SetDefaultFloorVisualOverride(room.Definition._type, d);   // "apply to all"
            }
            else if (a.Get("part") == "wall")
            {
                IWallVisualOverrideDefinition d = name == "" ? null : Defs.AssetByName<WallVisualOverrideDefinition>(name);
                if (name != "" && d == null) { refuse = "unknown wall style " + name; return false; }
                vis.WallVisualOverride = d;
                if (a.Get("default") == "1") Game.Level.RoomCustomisations.SetDefaultWallVisualOverride(room.Definition._type, d);
            }
            else { refuse = "bad cosmetic part"; return false; }
            return true;
        }

        /// <summary>Answer a challenge notice/debrief (or a staff challenge intro/outro) on this copy: find the same challenge by key, run
        /// the game's own handler with the answer, and remove the notice that was waiting for it. Host: refuses when nothing is waiting
        /// for an answer any more (the host, or another player, answered first); a client replay just runs it.</summary>
        bool ApplyChallengeResponse(PlayerAction a, out string refuse)
        {
            refuse = null;
            string key = a.Get("key"), stage = a.Get("stage");
            if (stage == "lsmsg") return ApplyLevelMessageRequest(a, out refuse);   // a level-script popup closed by a client (src/Mod/Bridge/LevelMessages.cs)
            int resp = Inv.I(a.Get("resp"));
            string field, method;
            switch (stage)
            {
                case "notice": field = "_challengeNotice"; method = "HandleChallengeNoticeResponse"; break;
                case "debrief": field = "_challengeDebriefNotice"; method = "HandleChallengeDebriefResponse"; break;
                case "intro": field = "_introMessage"; method = "IntroMessageResponse"; break;
                case "outro": field = "_outroMessage"; method = "OutroMessageResponse"; break;
                default: refuse = "bad challenge stage"; return false;
            }
            // Several challenges can answer to one config (a finished one waiting for its debrief next to a newer live one, two
            // emergencies): the one with the same key that is waiting for this answer wins, then the same key, then the same config.
            object ch = null; int best = 0;
            // staff challenges live in LevelScriptManager.StaffChallenges, not ActiveObjectives (AddObjective): without them every staff intro/outro answer found no challenge
            var lsm = Game.Level.LevelScriptManager;
            foreach (LevelObjective o in lsm.ActiveObjectives.Concat(lsm.StaffChallenges.Cast<LevelObjective>()).ToArray())
            {
                var sc = o as StaffChallenge; var c = o as Challenge;
                int rank = 0;
                if (key.StartsWith("s") && sc != null) { if (sc.Staff != null && Nid(sc.Staff) == Inv.I(key.Substring(1))) rank = 2; }
                else if (key.StartsWith("c") && c != null && sc == null)
                {
                    string k = ObjKey(c);
                    if (k == key) rank = 2;
                    else if (k != null && Core.ObjectiveKey.Base(k) == Core.ObjectiveKey.Base(key)) rank = 1;
                }
                if (rank == 0) continue;
                if (Refl.Get(o, field) != null) rank += 2;
                if (rank > best) { best = rank; ch = o; }
            }
            // a client replay of an answer to a challenge this copy no longer (or never) has is stale, not a divergence: challenge
            // state itself follows the host (chstate / chend decisions). It made a client ask for a full resync in the 0.12.3 marathon.
            if (ch == null)
            {
                if (Role == Core.Coop.Role.Client) { Log.Write("BRIDGE challenge " + stage + " " + key + ": no such active challenge here; skipped (state follows the host)"); return true; }
                refuse = "no such active challenge"; return false;
            }
            // S28-C2: the debrief is issued by each copy's own calendar (_daysUntilIssuingDebrief): a client a day behind has no debrief
            // yet when the host's answer comes, so the handler did nothing and the popup came up later, unanswerable. Issue it first.
            if (stage == "debrief" && Role == Core.Coop.Role.Client && ch is Challenge
                && ((Challenge)ch).ChallengeStatus == Challenge.ChallengeState.WaitingToIssueDebrief)
            {
                Log.Write("BRIDGE challenge debrief " + key + ": host answered before this copy issued it; issuing now");
                Refl.Call((Challenge)ch, "IssueChallengeDebrief");
            }
            var notice = Refl.Get(ch, field) as NotificationMessage;
            if (notice == null && Role != Core.Coop.Role.Client) { refuse = "challenge is not waiting for that answer"; return false; }
            if (notice != null) Game.Level.Notifications.Remove(notice);
            // A declined challenge ends with the host's "chend", which follows this action. Ended here as well, it was gone when chend
            // came, and FindObjective's config fallback then ended another live challenge of the same config (review of 2026-12-31).
            if (stage == "notice" && resp != 0 && Role == Core.Coop.Role.Client) { Refl.Set(ch, field, null); return true; }
            Refl.Call(ch, method, resp);
            return true;
        }

        bool ApplyPlotChallenge(PlayerAction a, out string refuse)
        {
            refuse = null;
            var plots = Game.WorldState.HospitalPlots;
            int idx = Inv.I(a.Get("plot"), -1);
            if (idx < 0 || idx >= plots.Count) { refuse = "bad plot index " + idx; return false; }
            // one objective name on every copy (the game would make up a Guid per copy; src/Mod/Bridge/Objectives.cs)
            // HospitalPlot.StartChallenge has no guard of its own: a second start (two players on the plot menu) made a second objective
            // and subscribed OnObjectiveCompleted twice. The menu hides the button while the challenge runs; the host refuses the same.
            if (Role != Core.Coop.Role.Client && plots[idx].ChallengeActive) { refuse = "that plot's challenge is already running"; return false; }
            string name = a.Get("objname");
            if (name.Length == 0 && Role == Core.Coop.Role.Host) a.Args["objname"] = name = NewObjectiveName("Plot");
            WithObjectiveName(name, () => plots[idx].StartChallenge());
            return true;
        }

        // ---- time ---------------------------------------------------------------------------------------------------

        bool ApplySpeed(PlayerAction a, out string refuse)
        {
            refuse = null;
            var gt = Game.GameTime;
            // a client gets the release speeds (or the host's current one), never the dev speeds up to 64x (S22-C3); 7 = GameTime's
            // TimeScales length (dev max index 6, as Bridge_IncreaseSpeed); the setter clamps to it as well
            int asked = Inv.I(a.Get("index"), gt.TimeScaleIndex);
            int idx = SpeedRule.Allowed(asked, a.Player, gt.TimeScaleIndex, gt.ReleaseMaxTimeScaleIndex, 7);
            if (idx != asked) Log.Write("BRIDGE speed: player " + a.Player + " asked for speed index " + asked + "; limited to " + idx);
            gt.TimeScaleIndex = idx;
            if (a.Get("unpause") == "1" && gt.IsPausedByUser) gt.IsPausedByUser = false;
            return true;
        }

        bool ApplyPause(PlayerAction a, out string refuse)
        {
            refuse = null;
            Game.GameTime.IsPausedByUser = a.Get("paused") == "1";
            if (Role == Core.Coop.Role.Client) Steps.Forget("pause");   // S63-2: any confirmed pause is the new base for this player's next press
            return true;
        }
    }
}
