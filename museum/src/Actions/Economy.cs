extern alias unitycore;
using System;
using System.Collections.Generic;
using HarmonyLib;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>Money-side systems: loans, marketing campaigns, inbox offers (temporary exhibits, sponsorships, auction invites),
    /// sponsorship/temporary-exhibit/auction generation (host-only, seeded replay), auction acceptance.
    ///
    /// Actions:
    ///   TakeLoan: offer (index in LoanManager.Offers), amount        (LoanManager.TakeOutLoan)
    ///   RepayLoan: offer                                            (LoanManager.RepayLoan; the month-end auto repay is sim)
    ///   StartCampaign: room, def (MarketingCampaignDefinition id), size, auto   (MarketingCampaignManager.StartCampaign, Player only)
    ///   StartCampaign with cancel=1: room                            (RemoveCampaign(cancelled:true))
    ///   op marketing.autooff: room                                   (EndRoomAutoCampaign)
    ///   op inbox: which (tempexhibit.choice | tempexhibit.result | auction), choice; sponsor is a no-op (local UI, batch 30b)
    ///   op sponsor.cancel: def (SponsorshipDefinition id)            (SponsorshipManager.CancelOffer)
    ///   op auction.accept                                            (AuctionsManager.AcceptAuction)
    /// Decisions (seeded replay): tempexhibit.offer, tempexhibit.end, sponsor.random, sponsor.initial, sponsor.bankrupt, auction.start.
    /// Rooms are named by ManagedEntity id [IL: RoomInstance : ManagedEntity]; rooms built during the session need worker A's id map.</summary>
    public static class Economy
    {
        public static void Register()
        {
            ActionRegistry.On(ActionKind.TakeLoan, Sys.H(ApplyTakeLoan));
            ActionRegistry.On(ActionKind.RepayLoan, Sys.H(ApplyRepayLoan));
            ActionRegistry.On(ActionKind.StartCampaign, Sys.H(ApplyCampaign));
            ActionRegistry.OnOp("marketing.autooff", Sys.H(ApplyAutoOff));
            ActionRegistry.OnOp("inbox", Sys.H(ApplyInbox));
            ActionRegistry.OnOp("sponsor.cancel", Sys.H(ApplySponsorCancel));
            ActionRegistry.OnOp("auction.accept", Sys.H((PlayerAction a, bool replay, out string refuse) =>
            {
                refuse = null;
                var m = AuctionsManager.Instance;
                if (m == null || !m.HasActiveAuction) { refuse = "no auction is running"; return false; }
                m.AcceptAuction();
                return true;
            }));

            HostOnly.On("tempexhibit.offer", (sub, r) => { var m = TemporaryExhibitManager.Instance; if (m != null) m.GenerateOffer(); });
            HostOnly.On("tempexhibit.end", (sub, r) => { var m = TemporaryExhibitManager.Instance; if (m != null) m.EndOffer(r.B()); });
            HostOnly.On("sponsor.random", (sub, r) => { var m = SponsorshipManager.Instance; if (m != null) ReplaySponsorRandom(m, r); });
            HostOnly.On("sponsor.initial", (sub, r) => { var m = SponsorshipManager.Instance; if (m != null) m.GenerateInitialOffers(); });
            HostOnly.On("sponsor.bankrupt", (sub, r) => { var m = SponsorshipManager.Instance; if (m != null) m.GenerateBankruptcyOffer(r.F()); });
            HostOnly.On("auction.start", (sub, r) =>
            {
                var m = AuctionsManager.Instance;
                if (m == null) { Testing.Bot.Trace("[coop] auction.start from the host: no AuctionsManager here"); return; }
                bool first = r.B();
                bool ok = m.StartAuction(first);
                // run AN: the host had an auction running and this copy none (ev.auction host=1 here=0, then "no auction is
                // running" on the accept): say whether the replayed start took
                Testing.Bot.Trace("[coop] auction.start from the host (first=" + first + "): " + (ok && m.HasActiveAuction ? "running here" : "did NOT start here (returned " + ok + ", active " + m.HasActiveAuction + ")"));
            });
        }

        // ---- loans

        static Loan Offer(PlayerAction a, out string refuse)
        {
            refuse = null;
            var lm = LoanManager.Instance;
            int i = Sys.I(a.Get("offer"), -1);
            if (lm == null || lm.Offers == null) { refuse = "no such loan offer"; return null; }
            // runs U, V: the client's offer list is not in the host's order, so a replayed RepayLoan by index hit another (inactive)
            // offer and the loan stayed on the client (n.loans FAIL 123). The host stamps the offer's definition; replays find it by that.
            string def = a.Get("def");
            if (!string.IsNullOrEmpty(def))
            {
                if (i >= 0 && i < lm.Offers.Count && LoanKey(lm.Offers[i]) == def) return lm.Offers[i];
                for (int k = 0; k < lm.Offers.Count; k++) { var o = lm.Offers[k]; if (LoanKey(o) == def) return o; }
                refuse = "no loan offer " + def + " here"; return null;
            }
            if (i < 0 || i >= lm.Offers.Count) { refuse = "no such loan offer"; return null; }
            return lm.Offers[i];
        }

        internal static string LoanKey(Loan o)
        {
            try
            {
                var d = o == null ? null : o.Definition;
                return d == null ? "" : Sys.S(d.Amount) + "/" + Sys.S(d.AmountMin) + "/" + Sys.S(d.AmountMax) + "/" + Sys.S(d.InterestRate) + "/" + Sys.S(d.RepaymentPeriod);
            }
            catch (Exception) { return ""; }
        }

        static void Stamp(PlayerAction a, Loan o) { string k = LoanKey(o); if (k.Length > 0) a.Args["def"] = k; }

        static bool ApplyTakeLoan(PlayerAction a, bool replay, out string refuse)
        {
            var o = Offer(a, out refuse);
            if (o == null) return false;
            if (!replay && o.Active) { refuse = "that loan is already taken"; return false; }
            if (!replay) Stamp(a, o);
            int amount = Sys.I(a.Get("amount"), o.Amount);
            if (amount > 0) o.Amount = Math.Max(o.AmountMin, Math.Min(o.AmountMax, amount));
            LoanManager.Instance.TakeOutLoan(o);
            return true;
        }

        static bool ApplyRepayLoan(PlayerAction a, bool replay, out string refuse)
        {
            var o = Offer(a, out refuse);
            if (o == null) return false;
            if (!replay && !o.Active) { refuse = "that loan is not active"; return false; }
            if (!replay) Stamp(a, o);
            if (replay && !o.Active) { CoopPlugin.Say("[coop] loan " + a.Get("def") + " is not active here; repay skipped"); return true; }
            LoanManager.Instance.RepayLoan(o);
            return true;
        }

        // ---- marketing

        static bool ApplyCampaign(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var mm = MarketingCampaignManager.Instance;
            var room = GameIds.Room(Sys.L(a.Get("room")));
            if (mm == null || room == null) { refuse = "no such marketing room"; return false; }
            if (a.Get("cancel") == "1") { mm.RemoveCampaign(room, true); return true; }
            var def = GameIds.Def<MarketingCampaignDefinition>(Sys.L(a.Get("def")));
            if (def == null) { refuse = "unknown campaign"; return false; }
            int sizeN = Sys.I(a.Get("size"));
            if (!Sys.Ok<MarketingCampaignSize>(sizeN)) { refuse = "bad campaign size " + a.Get("size"); Sys.Bad(refuse); return false; }   // batch 29a
            var size = (MarketingCampaignSize)sizeN;
            if (!replay && !mm.CanStartCampaign(room, def, size, false)) { refuse = "that campaign cannot start now"; return false; }
            bool ok = mm.StartCampaign(room, def, size, MarketingCampaignInvocationType.Player, Sys.B(a.Get("auto")));
            if (!ok && !replay) { refuse = "the campaign did not start"; return false; }
            return true;
        }

        static bool ApplyAutoOff(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var mm = MarketingCampaignManager.Instance;
            var room = GameIds.Room(Sys.L(a.Get("room")));
            if (mm == null || room == null) { refuse = "no such marketing room"; return false; }
            mm.EndRoomAutoCampaign(room);
            return true;
        }

        // ---- inbox answers

        static bool ApplyInbox(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            int c = Sys.I(a.Get("choice"));
            switch (a.Get("which"))
            {
                case "tempexhibit.choice":
                {
                    var m = TemporaryExhibitManager.Instance; if (m == null) break;
                    // Batch 30b: both players can answer the same offer (the message stays in the other copy's inbox). A second
                    // accept would spawn the exhibit again, so the host refuses an answer once the offer is gone or its exhibit exists.
                    var o = m.Offer;
                    if (!replay && (o == null || o.ExhibitItem.ID != 0)) { refuse = "that temporary exhibit offer was already answered"; return false; }
                    m.OnOfferChoice(c);
                    PopInboxOfType("InboxMessage_TemporaryExhibitOffer");
                    return true;
                }
                case "tempexhibit.result":
                {
                    var m = TemporaryExhibitManager.Instance; if (m == null) break;
                    // Batch 38b: no refusal. [asm 0x32de160] OnOfferResult pays the reward (FinanceManager.ModifyBalance) only when
                    // Offer != null, then calls EndOffer(true); [asm 0x32ddac0] EndOffer returns at once when Offer is null, else
                    // marks the objective and sets Offer = null. So a repeat answer is a native no-op (nothing paid twice), while
                    // the Dead and Stolen messages are sent after OnFishDied/OnExhibitStolen already ran EndOffer [calls.tsv] (and
                    // SendCompleteMessage calls EndOffer on one path), so Offer is null when they are answered: the 30b guard
                    // refused every such answer and left the message in the host's inbox. Applying always also pops it there.
                    if (!replay && m.Offer == null) CoopPlugin.Say("[coop] inbox: temporary exhibit result answered with no open offer (native no-op)");
                    m.OnOfferResult(c);
                    PopInboxOfType("InboxMessage_TemporaryExhibitSuccess", "InboxMessage_TemporaryExhibitFail", "InboxMessage_TemporaryExhibitDead", "InboxMessage_TemporaryExhibitStolen");
                    return true;
                }
                // Batch 30b: OnSponsorOfferInboxResponse only opens the finance menu's sponsor page [calls.tsv: HUDManager.TryGetElement,
                // FinanceMenu.OpenMenu], so it is local UI: replaying it opened the menu on the other player's screen (and threw in
                // FinanceMenu_Sponsorship.RefreshData, round 19ag). The answer itself is Sponsorship/Accept|Reject (batch 10). Kept as a
                // no-op for older peers and the gaps-sweep step.
                case "sponsor": return true;
                case "auction": { var m = AuctionsManager.Instance; if (m == null) break; m.OnAuctionInviteMessageResponse(c); return true; }
            }
            refuse = "unknown inbox answer " + a.Get("which");
            return false;
        }

        /// <summary>Batch 30b: removes from this copy's inbox the first still-listed message of one of the given types, the way the
        /// answering copy's own OnChoice does. A replayed answer otherwise left the message in the other players' inboxes, where it
        /// could be answered a second time. On the copy that answered, the message is already gone and nothing happens.</summary>
        static void PopInboxOfType(params string[] types)
        {
            try
            {
                var all = unitycore::UnityEngine.Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<TPS.Game.UI.InboxMenu>());
                if (all == null) return;
                foreach (var o in all)
                {
                    var menu = o == null ? null : o.TryCast<TPS.Game.UI.InboxMenu>();
                    var inbox = menu != null ? menu._inbox : null;
                    var list = inbox != null ? inbox.Messages : null;
                    if (list == null) continue;
                    for (int i = 0; i < list.Count; i++)
                    {
                        var msg = list[i];
                        if (msg == null) continue;
                        string n = msg.GetIl2CppType().Name;
                        if (Array.IndexOf(types, n) < 0) continue;
                        inbox.Pop(msg);
                        CoopPlugin.Say("[coop] inbox: " + n + " answered on another copy; removed here");
                        return;
                    }
                    return;
                }
            }
            catch (Exception ex) { CoopPlugin.Error("inbox pop", ex); }
        }

        internal static bool Inbox(string which, int choice, ref bool result)
        {
            if (!Sys.Op("inbox", "which", which, "choice", Sys.S(choice))) return true;
            result = true;   // the message closes; the host's answer arrives as the replay
            return false;
        }

        // ---- sponsor cancel + replacement offer (batch 35c)
        //
        // CancelOffer (reject button, sponsor.cancel, a sponsored item destroyed) does _becomeAvailabe.Remove, _availableOffers.Add(def),
        // _offers.Remove(def), then tail-calls GenerateRandomOffer [asm 0x32c6c60], which picks from _availableOffers. On the host that
        // generator is emitted as sponsor.random. Before PR 343 the host's stream carried that decision BEFORE the client's action,
        // so the client generated from a list that did not hold the cancelled def yet (an empty list made nothing: run BG, build
        // 08ada4d, "ev.sponsors host=4 here=3"), then the cancel removed the offer. PR 343 sends decisions after their action, which
        // fixes that order; the same miss remains when the host cancels from its simulation (a sponsored item destroyed,
        // OnItemDestroyed) before the client's own copy does, or for a peer that still orders the old way. Now the decision names the
        // def the host had just cancelled; a client that still offers it runs CancelOffer itself inside the seeded replay (its nested
        // GenerateRandomOffer then runs under the host's seed, as on the host) and remembers the def, so the later replay of the
        // action skips its CancelOffer. A host-local cancel arrives before the decision: the def is gone by then and the plain
        // generator runs as before.

        /// <summary>Host: definition id of the regular offer whose CancelOffer is running (0 = none).</summary>
        internal static long CancellingDef;
        /// <summary>Client: defs already cancelled by a sponsor.random decision, whose action replay is still to come.</summary>
        static readonly HashSet<long> _cancelledByDecision = new HashSet<long>();

        internal static void ResetSponsorState() { CancellingDef = 0; _cancelledByDecision.Clear(); }

        static void ReplaySponsorRandom(SponsorshipManager m, Sys.R r)
        {
            float t = r.F();
            long cancel = r.Left >= 8 ? r.L() : 0;   // older hosts send only the time
            if (cancel != 0 && m._offers != null)
            {
                SponsorshipDefinition def; SponsorshipOffer offer;
                if (m.TryGetSponsorshipDefinition(new SponsorshipDefinitionID(cancel), out def) && def != null
                    && m._offers.TryGetValue(def, out offer) && offer != null)
                {
                    Testing.Bot.Trace("[coop] sponsor.random: cancelling sponsorship " + cancel + " first (the host's cancel comes after this decision)");
                    m.CancelOffer(offer);   // runs its nested GenerateRandomOffer under the host's seed
                    _cancelledByDecision.Add(cancel);   // after the call: the prefix would otherwise skip this one
                    return;
                }
            }
            m.GenerateRandomOffer(t);
        }

        /// <summary>Client: true when a sponsor.random decision already ran this cancel (skip the native call once).</summary>
        internal static bool CancelAlreadyReplayed(long def)
        {
            if (def == 0 || !Runner.IsClient || !_cancelledByDecision.Remove(def)) return false;
            Testing.Bot.Trace("[coop] sponsor cancel " + def + ": already run with the host's replacement offer");
            return true;
        }

        static bool ApplySponsorCancel(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var m = SponsorshipManager.Instance;
            SponsorshipDefinition def;
            if (m == null || !m.TryGetSponsorshipDefinition(new SponsorshipDefinitionID(Sys.L(a.Get("def"))), out def) || def == null) { refuse = "unknown sponsorship"; return false; }
            SponsorshipOffer offer;
            if (m._offers == null || !m._offers.TryGetValue(def, out offer) || offer == null) { refuse = "no such sponsorship offer"; return false; }
            m.CancelOffer(offer);
            return true;
        }
    }

    // ==================================================================== intercepts

    // ---- loans

    [HarmonyPatch(typeof(LoanManager), nameof(LoanManager.TakeOutLoan))]
    static class Eco_TakeLoan
    {
        static bool Prefix(LoanManager __instance, Loan offer)
        {
            int i = __instance.Offers != null ? __instance.Offers.IndexOf(offer) : -1;
            if (i < 0) return true;
            return !Sys.Capture(ActionKind.TakeLoan, "offer", Sys.S(i), "amount", Sys.S(offer.Amount), "def", Economy.LoanKey(offer));
        }
    }

    [HarmonyPatch(typeof(LoanManager), nameof(LoanManager.RepayLoan))]
    static class Eco_RepayLoan
    {
        static bool Prefix(LoanManager __instance, Loan offer)
        {
            int i = __instance.Offers != null ? __instance.Offers.IndexOf(offer) : -1;
            if (i < 0) return true;
            return !Sys.Capture(ActionKind.RepayLoan, "offer", Sys.S(i), "def", Economy.LoanKey(offer));
        }
    }

    /// <summary>Month end repays finished loans (sim, every copy): not a player action.</summary>
    [HarmonyPatch(typeof(LoanManager), nameof(LoanManager.OnMonthEnd))]
    static class Eco_LoanMonthScope
    {
        static void Prefix() { Sys.SimDepth++; }
        static void Finalizer() { if (Sys.SimDepth > 0) Sys.SimDepth--; }
    }

    // ---- marketing

    [HarmonyPatch(typeof(MarketingCampaignManager), nameof(MarketingCampaignManager.StartCampaign))]
    static class Eco_StartCampaign
    {
        static bool Prefix(RoomInstance marketingRoom, MarketingCampaignDefinition campaignDefinition, MarketingCampaignSize campaignSize,
            MarketingCampaignInvocationType invocationType, bool bAutoRepeat, ref bool __result, out bool __state)
        {
            __state = false;
            if (invocationType != MarketingCampaignInvocationType.Player || marketingRoom == null || campaignDefinition == null) return true;
            if (Sys.Run(out __state, ActionKind.StartCampaign, "room", Sys.S(GameIds.HostId(marketingRoom)), "def", Sys.S(GameIds.DefId(campaignDefinition)),
                "size", Sys.S((int)campaignSize), "auto", Sys.S(bAutoRepeat))) return true;
            __result = true;
            return false;
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    /// <summary>Player cancel: the two UI buttons tail-call RemoveCampaign(room, cancelled: true). Captured here, not in
    /// RemoveCampaign, because room destruction and EndCampaign also pass cancelled: true and those are simulation.</summary>
    static class CampaignCancelUi
    {
        internal static bool Run(RoomInstance room, out bool nest)
        {
            nest = false;
            if (room == null) return true;
            return Sys.Run(out nest, ActionKind.StartCampaign, "room", Sys.S(GameIds.HostId(room)), "cancel", "1");
        }
    }

    [HarmonyPatch(typeof(TPS.Game.UI.WidgetMarketingCampaign), nameof(TPS.Game.UI.WidgetMarketingCampaign.OnClickCancel))]
    static class Eco_CancelCampaignWidget
    {
        static bool Prefix(TPS.Game.UI.WidgetMarketingCampaign __instance, out bool __state) { return CampaignCancelUi.Run(__instance._room, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(TPS.Game.UI.InspectorMenuRoom), nameof(TPS.Game.UI.InspectorMenuRoom.OnOpenMarketingCancel))]
    static class Eco_CancelCampaignInspector
    {
        static bool Prefix(TPS.Game.UI.InspectorMenuRoom __instance, out bool __state) { return CampaignCancelUi.Run(__instance._room, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(MarketingCampaignManager), nameof(MarketingCampaignManager.EndRoomAutoCampaign))]
    static class Eco_AutoOff
    {
        static bool Prefix(RoomInstance marketingRoom, out bool __state)
        {
            __state = false;
            if (marketingRoom == null) return true;
            return Sys.RunOp(out __state, "marketing.autooff", "room", Sys.S(GameIds.HostId(marketingRoom)));
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    /// <summary>Every RemoveCampaign is simulation once the UI cancel above has been captured: completion, EndCampaign, room
    /// destruction and the per-frame update all end campaigns on each copy. Hooked here because CompleteCampaign,
    /// EndCampaign and OnRoomDestroyed are 11-14 byte tail-call stubs; a detour on OnRoomDestroyed crashed level load.</summary>
    [HarmonyPatch(typeof(MarketingCampaignManager), nameof(MarketingCampaignManager.RemoveCampaign))]
    static class Eco_RemoveCampaignScope
    {
        static void Prefix() { Sys.SimDepth++; }
        static void Finalizer() { if (Sys.SimDepth > 0) Sys.SimDepth--; }
    }

    [HarmonyPatch(typeof(MarketingCampaignManager), nameof(MarketingCampaignManager.UpdateActiveCampaigns))]
    static class Eco_CampaignUpdateScope
    {
        static void Prefix() { Sys.SimDepth++; }
        static void Finalizer() { if (Sys.SimDepth > 0) Sys.SimDepth--; }
    }

    // ---- inbox answers

    [HarmonyPatch(typeof(TemporaryExhibitManager), nameof(TemporaryExhibitManager.OnOfferChoice))]
    static class Eco_TempChoice { static bool Prefix(int choice, ref bool __result) { return Economy.Inbox("tempexhibit.choice", choice, ref __result); } }

    [HarmonyPatch(typeof(TemporaryExhibitManager), nameof(TemporaryExhibitManager.OnOfferResult))]
    static class Eco_TempResult { static bool Prefix(int choice, ref bool __result) { return Economy.Inbox("tempexhibit.result", choice, ref __result); } }

    // Batch 30b: no hook on SponsorshipManager.OnSponsorOfferInboxResponse: it only opens the local finance menu.

    [HarmonyPatch(typeof(AuctionsManager), nameof(AuctionsManager.OnAuctionInviteMessageResponse))]
    static class Eco_AuctionAnswer { static bool Prefix(int choice, ref bool __result) { return Economy.Inbox("auction", choice, ref __result); } }

    [HarmonyPatch(typeof(SponsorshipManager), nameof(SponsorshipManager.CancelOffer))]
    static class Eco_SponsorCancel
    {
        static bool Prefix(SponsorshipManager __instance, SponsorshipOffer offer, out long __state)
        {
            __state = Economy.CancellingDef;
            if (offer == null || offer.Definition == null) return true;
            long def = GameIds.DefId(offer.Definition);
            if (Economy.CancelAlreadyReplayed(def)) return false;   // batch 35c (also a client's own later OnItemDestroyed cancel)
            if (Sys.Op("sponsor.cancel", "def", Sys.S(def))) return false;
            // batch 35c: the replacement offer's decision names the cancelled def (not the bankruptcy offer: that path makes a bankruptcy offer)
            if (DecisionHub.HostLive && (__instance.BankruptcyOffer == null || __instance.BankruptcyOffer.Pointer != offer.Pointer))
                Economy.CancellingDef = def;
            return true;
        }
        static void Finalizer(long __state) { Economy.CancellingDef = __state; }
    }

    [HarmonyPatch(typeof(AuctionsManager), nameof(AuctionsManager.AcceptAuction))]
    static class Eco_AuctionAccept
    {
        static bool Prefix(out bool __state) { return Sys.RunOp(out __state, "auction.accept"); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    // ---- host-only generation (seeded replay)

    [HarmonyPatch(typeof(TemporaryExhibitManager), nameof(TemporaryExhibitManager.GenerateOffer))]
    static class Eco_TempOffer
    {
        static bool Prefix(out HostOnly.St __state) { return HostOnly.Pre(out __state); }
        static void Postfix(HostOnly.St __state) { HostOnly.Post(__state, "tempexhibit.offer", ""); }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }

    [HarmonyPatch(typeof(TemporaryExhibitManager), nameof(TemporaryExhibitManager.EndOffer))]
    static class Eco_TempEnd
    {
        static bool Prefix(out HostOnly.St __state) { return HostOnly.Pre(out __state); }
        static void Postfix(HostOnly.St __state, bool success) { HostOnly.Post(__state, "tempexhibit.end", success ? "ok" : "fail", new Sys.W().B(success)); }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }

    [HarmonyPatch(typeof(SponsorshipManager), nameof(SponsorshipManager.GenerateRandomOffer))]
    static class Eco_SponsorRandom
    {
        static bool Prefix(out HostOnly.St __state, ref bool __result) { if (HostOnly.Pre(out __state)) return true; __result = false; return false; }
        static void Postfix(HostOnly.St __state, float timeUntilAvailable)
        {
            // batch 35c: + the def whose CancelOffer called this generator (0 = none), see Economy.ReplaySponsorRandom
            HostOnly.Post(__state, "sponsor.random", "", new Sys.W().F(timeUntilAvailable).L(Economy.CancellingDef));
        }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }

    [HarmonyPatch(typeof(SponsorshipManager), nameof(SponsorshipManager.GenerateInitialOffers))]
    static class Eco_SponsorInitial
    {
        static bool Prefix(out HostOnly.St __state) { return HostOnly.Pre(out __state); }
        static void Postfix(HostOnly.St __state) { HostOnly.Post(__state, "sponsor.initial", ""); }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }

    [HarmonyPatch(typeof(SponsorshipManager), nameof(SponsorshipManager.GenerateBankruptcyOffer))]
    static class Eco_SponsorBankrupt
    {
        static bool Prefix(out HostOnly.St __state) { return HostOnly.Pre(out __state); }
        static void Postfix(HostOnly.St __state, float timeUntilAvailable) { HostOnly.Post(__state, "sponsor.bankrupt", "", new Sys.W().F(timeUntilAvailable)); }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }

    [HarmonyPatch(typeof(AuctionsManager), nameof(AuctionsManager.StartAuction))]
    static class Eco_AuctionStart
    {
        static bool Prefix(out HostOnly.St __state, ref bool __result) { if (HostOnly.Pre(out __state)) return true; __result = false; return false; }
        static void Postfix(HostOnly.St __state, bool firstAuction, bool __result)
        {
            if (!__result) __state.Emit = false;   // nothing started: release the depth, emit nothing
            HostOnly.Post(__state, "auction.start", "", new Sys.W().B(firstAuction));
        }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }
}
