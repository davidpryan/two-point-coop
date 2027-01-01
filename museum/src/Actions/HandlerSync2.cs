extern alias unitycore;
using System;
using HarmonyLib;
using TPS.Game;
using TPS.Game.UI;
using TwoPointCoop.Core.Coop;
using EM = TPS.Core.Entities.EntityManager;
using Entity = Unity.Entities.Entity;

namespace TpmCoop
{
    /// <summary>Second machine-code sweep (batch 6): menu handlers that write ECS data or raise game events inline.
    ///   temple.act: item          WidgetExhibitTemple.OnClickActivate [asm 0x284dd90]: if Metagame devotion &gt;= ECPTemple.DevotionCost,
    ///                              ECTemple {DisableTime = GameTime.time + ECPTemple.Lifetime, Enabled = true}, ModifyDevotion(-cost),
    ///                              RaiseImmediate Item/TempleActiveStatusChanged {TempleEntity, ActiveStatus = true}. A client asks the
    ///                              host, which spends its own devotion (host's career wins); every copy then sets the component and
    ///                              raises the event. A native host click is sent once the component shows it worked.
    ///   item.archetype: item, arch WidgetSelectGuestArchetype closure _Set_b__1 [asm 0x2875970]: SetComponentData&lt;ECSelectGuestArchetype&gt;.
    ///   animal.remove: animal, t  InspectorMenuAnimal._Awake_b__32_0 [asm 0x29af160], the remove-animal confirm: by _animalType raises
    ///                              Fish/Remove (0), HabitatAnimal/Remove (1) or TerrariumAnimal/RemoveFromTerrarium (2). Host runs it.
    ///   guest.reveal: guest       InspectorMenuGuest.OnRevealThief [asm 0x29cf610]: for each member of _guest.Group.Members, ECGuest.HasBeenRevealed
    ///                              = true, Modifiers.AddStatusEffectWithDuration(LevelState.Config.StatusEffectRevealThief, null, -1), and
    ///                              if ECGuest.CriminalSetup.OriginalResolveValue != 0 raise Guest/PlayerRevealCriminal. Guests are the
    ///                              host's, so a client's click is run there; copies that have the guest repeat it.
    ///   staff.count: ent, d, def  WidgetStaffInRoom / WidgetStaffPerformanceStage.ModifyNumberOfJobs(delta, room|stage) [asm 0x287dbe0,
    ///                              0x2882860] on the room entity (stage: its item entity, stage+0xC0): d &gt; 0 makes
    ///                              EDBStaffJob.Create(_jobDefinition, 0), StaffWorkSchedule.AddEntityJob(entity, ref job) and appends it to
    ///                              the entity's EDBStaffJob buffer; d &lt; 0 takes the last element, RemoveJob(id, true) + JobsByID.Remove(id)
    ///                              and shortens the buffer. Every copy runs the same steps, so job ordinals stay in step.
    ///   theme.claim: theme, rid, dlc  ThemeEnlightenmentMenu closure _RefreshData_b__0 -> ExhibitKnowledgeRatings.ClaimReward(theme,
    ///                              rewardData, dlc) [asm 0x33bfda0: marks the reward id claimed in ThemeRewards, then gives its IReward].
    ///                              Run on every copy (host first) so the claimed set matches; the RewardData is found by scanning the
    ///                              loaded ThemeEnlightenmentRewards assets for the theme and reward id.
    ///   level.nuke                FoundationsMenu demolish tools "nuke" (second confirm, closure __c._OnDemolishToolsNuke_b__100_1(0))
    ///                              [asm 0x29936d0]: starts LevelNukeManager (stage 1, CheckPlotData, PauseGame, ShowProgressMessage),
    ///                              whose OnUpdate then sells every nukeable room and item over many frames. Every copy runs it itself
    ///                              (the replay calls the same closure), and LevelNukeManager.OnUpdate runs with capture off
    ///                              (Sys.SimDepth and BuildNet.Suppress raised), so its sells are not sent as player actions.
    ///   sponsor.answer: def, yes  FinanceMenu sponsorship offer Accept/Reject buttons raise Sponsorship/Accept or /Reject (one raise site
    ///                              each [annot usages]); the listeners SponsorshipManager.OnAcceptOffer (static) / OnRejectOffer are gated:
    ///                              a client asks the host, and every copy calls the listener for its own offer of that definition.
    ///   staff.break: staff, on    InspectorMenuStaff.OnToggleBreak [asm 0x2a243c0] and StaffListUI_RowOverview.ToggleStaffBreakStatus
    ///                              toggle a break: StaffUtils.ForceOnBreak, or end it with inline ECS writes and
    ///                              ECAction.ResetTimer&lt;ECActionWork&gt;. A client asks the host; every copy whose staff member is not
    ///                              already in the asked state runs the inspector's own handler on a loaded InspectorMenuStaff with
    ///                              _staff swapped in (the handler reads only _staff, then refreshes the menu).
    ///   staff.fantasy: staff, spent, a  AssignFantasyStatsPanel.OnConfirmStats [asm 0x2924d40] adds the chosen points to the staff's
    ///                              generic stat attributes (TrySetValueByID) and ECStaff.SpentFantasyStatPoints, then raises
    ///                              Staff/FantasyStatsChanged. Sent as the values after the confirm (a = attrId:value,...), so a
    ///                              repeat is harmless; the attribute stream would otherwise put the host's old values back.</summary>
    public static class HandlerSync2
    {
        public static void Register()
        {
            ActionRegistry.OnOp("temple.act", Sys.H(ApplyTemple));
            ActionRegistry.OnOp("item.archetype", Sys.H(ApplyArchetype));
            ActionRegistry.OnOp("animal.remove", Sys.H(ApplyAnimalRemove));
            ActionRegistry.OnOp("guest.reveal", Sys.H(ApplyReveal));
            ActionRegistry.OnOp("staff.count", Sys.H(ApplyStaffCount));
            ActionRegistry.OnOp("theme.claim", Sys.H(ApplyThemeClaim));
            ActionRegistry.OnOp("level.nuke", Sys.H(ApplyNuke));
            ActionRegistry.OnOp("sponsor.answer", Sys.H(ApplySponsorAnswer));
            ActionRegistry.OnOp("staff.break", Sys.H(ApplyStaffBreak));
            ActionRegistry.OnOp("staff.fantasy", Sys.H(ApplyFantasy));
        }

        // ---- temple

        static bool ApplyTemple(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var item = GameIds.Item(Sys.L(a.Get("item")));
            ECPTemple p = null;
            if (item == null || item.Definition == null || !item.Definition.GetComponent<ECPTemple>(out p) || p == null) { refuse = "no such temple"; return false; }
            var e = item.Entity;
            ECTemple t;
            if (!EM.TryGetComponentData<ECTemple>(e, out t)) { refuse = "not a temple"; return false; }
            if (!replay)
            {
                // host, asked by a client: the host's career pays
                var mg = Metagame.Instance;
                if (t.Enabled) { refuse = "temple already active"; return false; }
                if (mg == null || !mg.CanAffordDevotion(p.DevotionCost)) { refuse = "not enough devotion"; return false; }
                mg.ModifyDevotion(-p.DevotionCost);
            }
            else if (t.Enabled) return true;   // already on here (our own echo or a repeat)
            t.Enabled = true;
            t.DisableTime = GameTime.time + p.Lifetime;
            EM.SetComponentData<ECTemple>(e, t);
            var ev = new TPS.Game.GameEvent.Item.TempleActiveStatusChanged();
            ev.TempleEntity = e;
            ev.ActiveStatus = true;
            GameEv.RaiseImmediate(ref ev);
            return true;
        }

        static bool TempleOn(GameItemInstance item)
        {
            ECTemple t;
            return item != null && EM.TryGetComponentData<ECTemple>(item.Entity, out t) && t.Enabled;
        }

        /// <summary>Prefix: a client sends the request and skips its own run; the host runs natively and remembers the state before.</summary>
        internal static bool GateTemple(WidgetExhibitTemple w, out bool before)
        {
            before = true;
            if (!Sys.Active || w == null) return true;
            try
            {
                var item = w._templeItem;
                long id = item != null ? GameIds.HostId(item) : 0;
                if (id == 0) return true;
                if (Runner.IsHost) { before = TempleOn(item); return true; }
                return !Sys.Op("temple.act", "item", Sys.S(id));
            }
            catch (Exception ex) { CoopPlugin.Error("temple intercept", ex); return true; }
        }

        internal static void SendTemple(WidgetExhibitTemple w, bool before)
        {
            if (before || !Sys.Active || !Runner.IsHost || w == null) return;
            try
            {
                var item = w._templeItem;
                long id = item != null ? GameIds.HostId(item) : 0;
                if (id != 0 && TempleOn(item)) Sys.Op("temple.act", "item", Sys.S(id));
            }
            catch (Exception ex) { CoopPlugin.Error("temple send", ex); }
        }

        // ---- guest archetype selector

        static bool ApplyArchetype(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var item = GameIds.Item(Sys.L(a.Get("item")));
            if (item == null || item.Definition == null) { refuse = "no such item"; return false; }
            // run AL1: the host died silently (-36863) seconds after gaps-sweep's item ops on a plain exhibit; this wrote the
            // component whether the item has it or not
            if (!UiActions.Has<ECSelectGuestArchetype>(item.Entity)) { refuse = "that item has no guest type to pick"; return false; }
            var s = new ECSelectGuestArchetype();   // one field; only SetComponentData of this type is in the game's code
            s.Archetype = new GuestArchetypeDefinitionID(Sys.L(a.Get("arch")));
            EM.SetComponentData<ECSelectGuestArchetype>(item.Entity, s);
            return true;
        }

        internal static void SendArchetype(WidgetSelectGuestArchetype.__c__DisplayClass3_0 c, GuestArchetypeDefinition def)
        {
            if (!Sys.Active || c == null) return;
            try
            {
                var item = c.item;
                long id = item != null ? GameIds.HostId(item) : 0;
                if (id == 0) return;
                Sys.Op("item.archetype", "item", Sys.S(id), "arch", Sys.S(def != null ? GameIds.DefId(def) : 0L));
            }
            catch (Exception ex) { CoopPlugin.Error("archetype intercept", ex); }
        }

        // ---- remove animal (fish / habitat / terrarium)

        static bool ApplyAnimalRemove(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            Entity animal;
            if (!UiActions.Ent(a, "animal", out animal)) { refuse = "no such animal"; return false; }
            RaiseRemove(animal, (int)Sys.L(a.Get("t")));
            return true;
        }

        static void RaiseRemove(Entity animal, int type)
        {
            switch (type)
            {
                case 0: { var e = new TPS.Game.GameEvent.Fish.Remove(); e.FishEntity = animal; GameEv.Raise(ref e); break; }
                case 1: { var e = new TPS.Game.GameEvent.HabitatAnimal.Remove(); e.AnimalEntity = animal; GameEv.Raise(ref e); break; }
                case 2: { var e = new TPS.Game.GameEvent.TerrariumAnimal.RemoveFromTerrarium(); e.TerrariumAnimal = animal; GameEv.Raise(ref e); break; }
            }
        }

        // ---- reveal thief (guest inspector)

        static bool ApplyReveal(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var guest = GameIds.Get<GuestInstance>(Sys.L(a.Get("guest")));
            if (guest == null)
            {
                if (replay) return true;   // a client without this guest
                refuse = "no such guest"; return false;
            }
            var group = guest.Group;
            var members = group != null ? group.Members : null;
            if (members == null) { refuse = "guest has no group"; return false; }
            var ls = LevelState.Instance;
            var fx = ls != null && ls.Config != null ? ls.Config.StatusEffectRevealThief : default(CharacterStatusEffectBaseDefinitionID);
            for (int i = 0; i < members.Count; i++)
            {
                var m = members[i];
                var c = m != null ? m.Character : null;
                if (c == null) continue;
                ECGuest g;
                if (!EM.TryGetComponentData<ECGuest>(c.Entity, out g)) continue;
                g.HasBeenRevealed = true;
                EM.SetComponentData<ECGuest>(c.Entity, g);
                if (c.Modifiers != null) c.Modifiers.AddStatusEffectWithDuration(fx, null, -1f);
                if (g.CriminalSetup.OriginalResolveValue != 0f)
                {
                    var ev = new TPS.Game.GameEvent.Guest.PlayerRevealCriminal();
                    GameEv.Raise(ref ev);
                }
            }
            return true;
        }

        internal static bool GateReveal(InspectorMenuGuest m, out bool nest)
        {
            nest = false;
            if (!Sys.Active || m == null) return true;
            try
            {
                var g = m._guest;
                long id = g != null ? GameIds.HostId(g) : 0;
                if (id == 0) return true;
                return Sys.RunOp(out nest, "guest.reveal", "guest", Sys.S(id));
            }
            catch (Exception ex) { CoopPlugin.Error("reveal thief intercept", ex); return true; }
        }

        // ---- staff count per room / stage (+/-)

        static bool ApplyStaffCount(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            Entity e;
            if (!UiActions.Ent(a, "ent", out e)) { refuse = "no such room"; return false; }
            int d = (int)Sys.L(a.Get("d"));
            var sched = StaffWorkSchedule.Instance;
            if (sched == null || d == 0) { refuse = "no staff schedule"; return false; }
            StaffJobDefinition def = null;
            if (d > 0)
            {
                def = Sys.Def<StaffJobDefinition>(Sys.L(a.Get("def")));
                if (def == null) { refuse = "no such job definition"; return false; }
            }
            // run AF: the host died in BufferHeader.SetCapacity (garbage header) from this op on gaps-sweep's $room: GetBuffer on
            // an entity that is gone or has no EDBStaffJob buffer gives a bad header; and AddEntityJob may itself add to the
            // buffer, so the header is fetched again after it
            bool ok = false; try { ok = EM.Exists(e) && EM.HasComponent<EDBStaffJob>(e); } catch (Exception) { }
            if (!ok) { refuse = "that has no staff jobs"; return false; }
            return StaffCountRaw(e, d, def, sched, out refuse);
        }

        const int JobSize = 0x18, JobAlign = 8;

        static unsafe bool Header(Entity e, out IntPtr hp, out int len, out int cap)
        {
            hp = IntPtr.Zero; len = cap = 0;
            var buf = EM.GetBuffer<EDBStaffJob>(e);
            Unity.Entities.BufferHeader* h = buf.m_Buffer;
            if (h == null) return false;
            hp = (IntPtr)h;
            len = System.Runtime.InteropServices.Marshal.ReadInt32(hp, 8);
            cap = System.Runtime.InteropServices.Marshal.ReadInt32(hp, 0xC);
            return len >= 0 && cap >= 0 && len <= cap && cap < 4096;
        }

        static unsafe bool StaffCountRaw(Entity e, int d, StaffJobDefinition def, StaffWorkSchedule sched, out string refuse)
        {
            refuse = null;
            IntPtr hp; int len, cap;
            if (!Header(e, out hp, out len, out cap)) { refuse = "bad job buffer"; CoopPlugin.Say("[coop] staff.count: bad job buffer (len " + len + ", cap " + cap + ")"); return false; }
            if (d < 0)
            {
                if (len <= 0) { refuse = "no jobs to remove"; return false; }
                IntPtr el = Elements(hp) + (len - 1) * JobSize;
                int id = System.Runtime.InteropServices.Marshal.ReadInt32(el, 4);
                if (sched.RemoveJob(id, true) && sched.JobsByID != null) sched.JobsByID.Remove(id);
                System.Runtime.InteropServices.Marshal.WriteInt32(hp, 8, len - 1);
                return true;
            }
            var job = EDBStaffJob.Create(def, 0);
            sched.AddEntityJob(e, ref job);
            if (!Header(e, out hp, out len, out cap)) { refuse = "bad job buffer after adding the job"; return false; }
            if (len + 1 > cap)
                Unity.Entities.BufferHeader.EnsureCapacity((Unity.Entities.BufferHeader*)hp, Math.Max(Math.Max(cap * 2, len + 1), 8), JobSize, JobAlign, Unity.Entities.BufferHeader.TrashMode.RetainOldData, false, 0);
            System.Runtime.InteropServices.Marshal.WriteInt32(hp, 8, len + 1);
            IntPtr p = Elements(hp) + len * JobSize;
            for (int i = 0; i < JobSize; i += 4) System.Runtime.InteropServices.Marshal.WriteInt32(p, i, 0);
            System.Runtime.InteropServices.Marshal.WriteByte(p, 0, job.FunctionalWhenStaffed ? (byte)1 : (byte)0);
            System.Runtime.InteropServices.Marshal.WriteInt32(p, 4, job.JobInstanceID);
            System.Runtime.InteropServices.Marshal.WriteInt64(p, 8, job.JobDefinitionID.ID);
            System.Runtime.InteropServices.Marshal.WriteInt32(p, 0x10, job.JobDefInteractionHash);
            System.Runtime.InteropServices.Marshal.WriteInt32(p, 0x14, (int)job.JobDefInteractionTag);
            return true;
        }

        /// <summary>BufferHeader: Pointer (0, null while the elements are inline), Length (8), Capacity (0xC), inline elements from 0x10.</summary>
        static IntPtr Elements(IntPtr hp)
        {
            IntPtr p = System.Runtime.InteropServices.Marshal.ReadIntPtr(hp, 0);
            return p != IntPtr.Zero ? p : hp + 0x10;
        }

        static bool GateStaffCount(Entity ent, StaffJobDefinition def, int delta, out bool nest)
        {
            nest = false;
            if (!Sys.Active || delta == 0) return true;
            try
            {
                long id = GameIds.HostIdOfEntity(ent);
                if (id == 0) return true;
                return Sys.RunOp(out nest, "staff.count", "ent", Sys.S(id), "d", Sys.S(delta > 0 ? 1 : -1), "def", Sys.S(GameIds.DefId(def)));
            }
            catch (Exception ex) { CoopPlugin.Error("staff count intercept", ex); return true; }
        }

        internal static bool GateStaffRoom(WidgetStaffInRoom w, int delta, RoomInstance room, out bool nest)
        {
            nest = false;
            if (w == null || room == null) return true;
            return GateStaffCount(room.Entity, w._jobDefinition, delta, out nest);
        }

        internal static bool GateStaffStage(WidgetStaffPerformanceStage w, int delta, PerformanceStage stage, out bool nest)
        {
            nest = false;
            if (w == null || stage == null || stage.PerformanceItem == null) return true;
            return GateStaffCount(stage.PerformanceItem.Entity, w._jobDefinition, delta, out nest);
        }

        // ---- theme enlightenment reward claim

        static ThemeEnlightenmentRewards.RewardData FindThemeReward(long theme, int rid)
        {
            var all = unitycore::UnityEngine.Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<ThemeEnlightenmentRewards>());
            if (all == null) return null;
            foreach (var o in all)
            {
                var r = o == null ? null : o.TryCast<ThemeEnlightenmentRewards>();
                if (r == null || r.ExhibitTheme.ID != theme || r.Rewards == null) continue;
                foreach (var d in r.Rewards) if (d != null && d.ID == rid) return d;
            }
            return null;
        }

        static bool ApplyThemeClaim(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            long theme = Sys.L(a.Get("theme"));
            var d = FindThemeReward(theme, (int)Sys.L(a.Get("rid")));
            var k = ExhibitKnowledgeRatings.Instance;
            if (d == null || k == null) { refuse = "no such theme reward"; return false; }
            ExhibitKnowledgeRatings.ThemeRewardData tr;
            if (k.ThemeRewards != null && k.ThemeRewards.TryGetValue(new ExhibitThemeID(theme), out tr) && tr != null && tr.Claimed != null && tr.Claimed.Contains(d.ID))
            {
                if (replay) return true;   // already claimed here (the game gives the reward again on a repeat call)
                refuse = "reward already claimed"; return false;
            }
            k.ClaimReward(new ExhibitThemeID(theme), d, (TPS.Core.DLCName)(int)Sys.L(a.Get("dlc")));
            return true;
        }

        internal static bool GateThemeClaim(ExhibitThemeID theme, ThemeEnlightenmentRewards.RewardData d, TPS.Core.DLCName dlc, out bool nest)
        {
            nest = false;
            if (d == null) return true;
            return UiActions.Gate(out nest, "theme.claim", "theme", Sys.S(theme.ID), "rid", Sys.S((long)d.ID), "dlc", Sys.S((long)(int)dlc));
        }

        // ---- sponsorship offer accept / reject (finance menu)

        static bool ApplySponsorAnswer(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var m = SponsorshipManager.Instance;
            SponsorshipDefinition def;
            if (m == null || !m.TryGetSponsorshipDefinition(new SponsorshipDefinitionID(Sys.L(a.Get("def"))), out def) || def == null) { refuse = "unknown sponsorship"; return false; }
            SponsorshipOffer offer;
            if (m._offers == null || !m._offers.TryGetValue(def, out offer) || offer == null) { refuse = "no such sponsorship offer"; return false; }
            if (Sys.B(a.Get("yes")))
            {
                var e = new TPS.Game.GameEvent.Sponsorship.Accept(); e.Offer = offer;
                // the sponsor's item goes on the accepting player's cursor only; other copies make it with the host's ids
                using (GameIds.Pin(a)) using (InventoryPlace.Quiet(a)) SponsorshipManager.OnAcceptOffer(ref e);
            }
            else
            {
                var e = new TPS.Game.GameEvent.Sponsorship.Reject(); e.Offer = offer;
                m.OnRejectOffer(ref e);
            }
            return true;
        }

        internal static bool GateSponsor(SponsorshipOffer offer, bool yes, out bool nest)
        {
            nest = false;
            if (!Sys.Active || offer == null) return true;
            try
            {
                long def = GameIds.DefId(offer.Definition);
                if (def == 0) return true;
                return Sys.RunOp(out nest, "sponsor.answer", "def", Sys.S(def), "yes", Sys.S(yes));
            }
            catch (Exception ex) { CoopPlugin.Error("sponsorship answer intercept", ex); return true; }
        }

        // ---- staff break toggle

        static bool ApplyStaffBreak(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var st = GameIds.Staff(Sys.L(a.Get("staff")));
            if (st == null) { refuse = "no such staff member"; return false; }
            bool want = Sys.B(a.Get("on"));
            if (StaffUtils.IsOnBreakOrBreakRequested(st.Entity) == want) return true;   // already there (our own echo, or a repeat)
            InspectorMenuStaff menu = null;
            var all = unitycore::UnityEngine.Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<InspectorMenuStaff>());
            if (all != null) foreach (var o in all) { menu = o == null ? null : o.TryCast<InspectorMenuStaff>(); if (menu != null) break; }
            if (menu == null)
            {
                if (want) { StaffUtils.ForceOnBreak(st); return true; }
                refuse = "no staff inspector loaded to end the break"; return false;
            }
            var prev = menu._staff;
            menu._staff = st;
            try { menu.OnToggleBreak(); }
            catch (Exception ex) { CoopPlugin.Say("[coop] staff break: the inspector refresh failed after the toggle (" + ex.Message + ")"); }
            finally { menu._staff = prev; }
            return true;
        }

        internal static bool GateStaffBreak(StaffInstance st, out bool nest)
        {
            nest = false;
            if (!Sys.Active || st == null) return true;
            try
            {
                long id = GameIds.HostId(st);
                if (id == 0) return true;
                bool on = !StaffUtils.IsOnBreakOrBreakRequested(st.Entity);
                return Sys.RunOp(out nest, "staff.break", "staff", Sys.S(id), "on", Sys.S(on));
            }
            catch (Exception ex) { CoopPlugin.Error("staff break intercept", ex); return true; }
        }

        // ---- fantasy stat points (staff)

        static bool ApplyFantasy(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (HandlerSync.Own(a, replay)) return true;
            var st = GameIds.Staff(Sys.L(a.Get("staff")));
            if (st == null) { refuse = "no such staff member"; return false; }
            var e = st.Entity;
            foreach (var pair in (a.Get("a") ?? "").Split(','))
            {
                int c = pair.IndexOf(':');
                if (c <= 0) continue;
                long attr = Sys.L(pair.Substring(0, c));
                float v = BuildNet.Fl(pair.Substring(c + 1));
                GenericAttributeValue cur;
                if (GenericAttributeLogic.TryGetValueByID(e, attr, out cur)) GenericAttributeLogic.TrySetValueByID(e, attr, ref v);
            }
            ECStaff s;
            if (EM.TryGetComponentData<ECStaff>(e, out s))
            {
                s.SpentFantasyStatPoints = (int)Sys.L(a.Get("spent"));
                EM.SetComponentData<ECStaff>(e, s);
            }
            var ev = new TPS.Game.GameEvent.Staff.FantasyStatsChanged();
            ev.Staff = st;
            GameEv.RaiseImmediate(ev);
            return true;
        }

        internal static System.Collections.Generic.List<long> FantasyKeys(AssignFantasyStatsPanel p)
        {
            var keys = new System.Collections.Generic.List<long>();
            try
            {
                var d = p != null ? p._statsToAdd : null;
                if (d != null) foreach (var k in d.Keys) keys.Add(k.ID);
            }
            catch (Exception ex) { CoopPlugin.Error("fantasy stats keys", ex); }
            return keys;
        }

        internal static void SendFantasy(AssignFantasyStatsPanel p, System.Collections.Generic.List<long> keys)
        {
            if (!Sys.Active || p == null || keys == null || keys.Count == 0) return;
            try
            {
                var st = p._staffInstance;
                long id = st != null ? GameIds.HostId(st) : 0;
                ECStaff s;
                if (id == 0 || !EM.TryGetComponentData<ECStaff>(st.Entity, out s)) return;
                var sb = new System.Text.StringBuilder();
                foreach (long k in keys)
                {
                    GenericAttributeValue v;
                    if (!GenericAttributeLogic.TryGetValueByID(st.Entity, k, out v)) continue;
                    if (sb.Length > 0) sb.Append(',');
                    sb.Append(Sys.S(k)).Append(':').Append(BuildNet.F(v.UnclampedValue));
                }
                Sys.Op("staff.fantasy", "staff", Sys.S(id), "spent", Sys.S((long)s.SpentFantasyStatPoints), "a", sb.ToString());
            }
            catch (Exception ex) { CoopPlugin.Error("fantasy stats send", ex); }
        }

        // ---- level nuke (demolish everything)

        static bool ApplyNuke(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var c = FoundationsMenu.__c.__9 ?? new FoundationsMenu.__c();   // the closure does not use its instance [asm]
            c._OnDemolishToolsNuke_b__100_1(0);
            return true;
        }

        internal static bool GateNuke(int response, out bool nest)
        {
            nest = false;
            if (response != 0) return true;
            return Sys.RunOp(out nest, "level.nuke");
        }

        internal static bool GateAnimalRemove(InspectorMenuAnimal m, out bool nest)
        {
            nest = false;
            if (!Sys.Active || m == null) return true;
            try
            {
                long id = GameIds.HostIdOfEntity(m._animalEntity);
                int t = (int)m._animalType;
                if (id == 0 || t < 0 || t > 2) return true;
                return Sys.RunOp(out nest, "animal.remove", "animal", Sys.S(id), "t", Sys.S(t));
            }
            catch (Exception ex) { CoopPlugin.Error("animal remove intercept", ex); return true; }
        }
    }

    // ==================================================================== patches

    [HarmonyPatch(typeof(WidgetStaffInRoom), nameof(WidgetStaffInRoom.ModifyNumberOfJobs))]
    static class Hs2_StaffCountRoom
    {
        static bool Prefix(WidgetStaffInRoom __instance, int count, RoomInstance room, out bool __state) { return HandlerSync2.GateStaffRoom(__instance, count, room, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(WidgetStaffPerformanceStage), nameof(WidgetStaffPerformanceStage.ModifyNumberOfJobs))]
    static class Hs2_StaffCountStage
    {
        static bool Prefix(WidgetStaffPerformanceStage __instance, int count, PerformanceStage stage, out bool __state) { return HandlerSync2.GateStaffStage(__instance, count, stage, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(ThemeEnlightenmentMenu.__c__DisplayClass41_1), nameof(ThemeEnlightenmentMenu.__c__DisplayClass41_1._RefreshData_b__0))]
    static class Hs2_ThemeClaimScope { static void Prefix(out bool __state) { UiScope.Enter(out __state); } static void Finalizer(bool __state) { UiScope.Exit(__state); } }

    [HarmonyPatch(typeof(ExhibitKnowledgeRatings), nameof(ExhibitKnowledgeRatings.ClaimReward))]
    static class Hs2_ThemeClaim
    {
        static bool Prefix(ExhibitThemeID exhibitThemeID, ThemeEnlightenmentRewards.RewardData rewardData, TPS.Core.DLCName dlc, out bool __state) { return HandlerSync2.GateThemeClaim(exhibitThemeID, rewardData, dlc, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(AssignFantasyStatsPanel), nameof(AssignFantasyStatsPanel.OnConfirmStats))]
    static class Hs2_Fantasy
    {
        static void Prefix(AssignFantasyStatsPanel __instance, out System.Collections.Generic.List<long> __state) { __state = Sys.Active ? HandlerSync2.FantasyKeys(__instance) : null; }
        static void Postfix(AssignFantasyStatsPanel __instance, System.Collections.Generic.List<long> __state) { HandlerSync2.SendFantasy(__instance, __state); }
    }

    [HarmonyPatch(typeof(InspectorMenuStaff), nameof(InspectorMenuStaff.OnToggleBreak))]
    static class Hs2_BreakInspector
    {
        static bool Prefix(InspectorMenuStaff __instance, out bool __state) { __state = false; return __instance == null || HandlerSync2.GateStaffBreak(__instance._staff, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(StaffListUI_RowOverview), nameof(StaffListUI_RowOverview.ToggleStaffBreakStatus))]
    static class Hs2_BreakList
    {
        static bool Prefix(StaffListUI_RowOverview __instance, out bool __state)
        {
            __state = false;
            var d = __instance != null ? __instance._currentData : null;
            return d == null || HandlerSync2.GateStaffBreak(d.Staff, out __state);
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    /// <summary>The sponsorship offer's accept button queues Sponsorship/Accept (all it does [asm 0x2932670]); the listener
    /// SponsorshipManager.OnAcceptOffer takes a ref-struct event, which breaks a native hook. Client: the button is skipped and the
    /// answer goes to the host. Host: the queued event is taken and raised at once inside the capture's nest.</summary>
    [HarmonyPatch(typeof(FinanceMenu_Sponsorship_Offer), nameof(FinanceMenu_Sponsorship_Offer._Awake_b__30_0))]
    static class Hs2_SponsorAccept
    {
        public struct St { public bool Nest; public Sys.Tap Tap; }
        static bool Prefix(FinanceMenu_Sponsorship_Offer __instance, out St __state)
        {
            __state = default(St);
            if (!HandlerSync2.GateSponsor(__instance._offer, true, out __state.Nest)) return false;
            if (__state.Nest) __state.Tap = Sys.Mark();
            return true;
        }
        static void Postfix(St __state)
        {
            if (!__state.Nest) return;
            EventStash.Fire(EventStash.TakeLast(__state.Tap, "Sponsorship+Accept"));
        }
        static void Finalizer(St __state) { Sys.Unnest(__state.Nest); }
    }

    // No hook on SponsorshipManager.OnRejectOffer: it is an 11-byte stub (mov rdx,[rdx]; xor; jmp CancelOffer), the same shape
    // as the MarketingCampaignManager.OnRoomDestroyed stub whose hook crashed level load. A reject is CancelOffer(offer), which
    // Eco_SponsorCancel already captures as sponsor.cancel.

    [HarmonyPatch(typeof(FoundationsMenu.__c), nameof(FoundationsMenu.__c._OnDemolishToolsNuke_b__100_1))]
    static class Hs2_Nuke
    {
        static bool Prefix(int nukeResponse, ref bool __result, out bool __state)
        {
            bool run = HandlerSync2.GateNuke(nukeResponse, out __state);
            if (!run) __result = true;   // the popup closes as it would after the game's own run
            return run;
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    /// <summary>The nuke's own sells and staff/guest processing run on every copy: no capture while it updates.</summary>
    [HarmonyPatch(typeof(LevelNukeManager), nameof(LevelNukeManager.OnUpdate))]
    static class Hs2_NukeUpdate
    {
        static void Prefix(out bool __state)
        {
            __state = false;
            try
            {
                if (!LevelNukeManager.IsNukeInProgress()) return;
                __state = true;
                Sys.SimDepth++;
                BuildNet.Suppress++;
            }
            catch (Exception) { }
        }
        static void Finalizer(bool __state)
        {
            if (!__state) return;
            if (Sys.SimDepth > 0) Sys.SimDepth--;
            if (BuildNet.Suppress > 0) BuildNet.Suppress--;
        }
    }

    [HarmonyPatch(typeof(InspectorMenuGuest), nameof(InspectorMenuGuest.OnRevealThief))]
    static class Hs2_RevealThief
    {
        static bool Prefix(InspectorMenuGuest __instance, out bool __state) { return HandlerSync2.GateReveal(__instance, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(WidgetExhibitTemple), nameof(WidgetExhibitTemple.OnClickActivate))]
    static class Hs2_Temple
    {
        static bool Prefix(WidgetExhibitTemple __instance, out bool __state) { return HandlerSync2.GateTemple(__instance, out __state); }
        static void Postfix(WidgetExhibitTemple __instance, bool __state) { HandlerSync2.SendTemple(__instance, __state); }
    }

    [HarmonyPatch(typeof(WidgetSelectGuestArchetype.__c__DisplayClass3_0), nameof(WidgetSelectGuestArchetype.__c__DisplayClass3_0._Set_b__1))]
    static class Hs2_Archetype
    {
        static bool Prefix(out bool __state) { __state = ClientRequests.Denied("item.archetype"); return !__state; }   // batch 41c
        static void Postfix(WidgetSelectGuestArchetype.__c__DisplayClass3_0 __instance, GuestArchetypeDefinition archetype, bool __state) { if (!__state) HandlerSync2.SendArchetype(__instance, archetype); }
    }

    [HarmonyPatch(typeof(InspectorMenuAnimal), nameof(InspectorMenuAnimal._Awake_b__32_0))]
    static class Hs2_AnimalRemove
    {
        static bool Prefix(InspectorMenuAnimal __instance, out bool __state) { return HandlerSync2.GateAnimalRemove(__instance, out __state); }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }
}
