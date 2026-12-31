extern alias unitycore;
using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime;
using TPS.Core.Grid;
using TPS.Game;
using TPS.Game.UI;
using TwoPointCoop.Core.Coop;
using V3 = unitycore::UnityEngine.Vector3;
using Il2Gen = Il2CppSystem.Collections.Generic;

namespace TpmCoop
{
    /// <summary>Staff systems beyond hiring (Staff.cs): breaks, levels and fantasy stats, staff zones drawn and edited in the zone
    /// cursor mode, Twitch viewer staff.
    ///
    /// Actions (op: args):
    ///   breaks.slider: type (StaffType id), which (min|max|num), v      (StaffBreaksMenu.OnSliderChanged*, throttled to 4/s) [IL]
    ///   staff.break: staff, on (1 = send on break, 0 = back to work)   (InspectorMenuStaff.OnToggleBreak) [IL names; guess: replayed
    ///                through an InspectorMenuStaff instance with _staff/_isOnBreak set, its body is not visible]
    ///   staff.fantasy: staff, stats ("attrId:points,...")              (AssignFantasyStatsPanel.OnConfirmStats) [guess, same way]
    ///   zone.set: zone, name, col, anchor, y, focus, tiles (w,h,base64)   (CursorModeStaffZone.OnDragEnd: whole zone state, idempotent)
    ///   zone.name: zone, name                                          (StaffZonesUI_ZonesListItem.OnAcceptZoneNameChanges)
    /// Decisions: staff.level (host staff id, qualification id, level, training)  (Qualifications.Increase on the host, Lvl_Up) [IL]
    ///
    /// Zone ids: StaffZonesManager numbers zones from its own int counter [IL: GetAndIncrementNextUniqueZoneID]. Host zones keep that
    /// numbering; a zone a CLIENT creates is renumbered at once to ClientZoneBase * player + n, so two players' new zones never share
    /// an id and every copy can create it under the same id. Zone edits are drawn locally (the cursor mode is interactive) and the
    /// resulting state is sent at drag end; the host's echo makes every copy equal.
    ///
    /// XP (batch 26c): host-only. Clients skip their own Qualifications.Increase outside an apply (Lvl_Up); the host's level-ups
    /// come as staff.level (RaiseTo: SetLevel, slots, rank and the game's QualificationLevelUp event) and its XP, level and training
    /// flag per qualification ride the AttrSync round robin (flag 8, WriteQuals/ReadQuals), so client bars still move and a lost
    /// decision is caught up. Levels and XP never go down on a client.
    /// Twitch: viewer staff are generated only by the copy connected to Twitch. Clients never generate them (blocked) and cannot hire
    /// an applicant that is in no shared pool (Staff.cs, Staff_Hire); the host may, and clients then do not get that staff member.</summary>
    public static class StaffExtras
    {
        public const int ClientZoneBase = 1000000;

        public static void Register()
        {
            ActionRegistry.OnOp("breaks.slider", Sys.H(ApplyBreakSlider));
            ActionRegistry.OnOp("staff.break", Sys.H(ApplyToggleBreak));
            ActionRegistry.OnOp("staff.fantasy", Sys.H(ApplyFantasy));
            ActionRegistry.OnOp("zone.set", Sys.H(ApplyZoneSet));
            ActionRegistry.OnOp("zone.name", Sys.H((PlayerAction a, bool replay, out string refuse) =>
            {
                refuse = null;
                var z = Zone(Sys.I(a.Get("zone")));
                if (z == null) { refuse = "no such staff zone"; return false; }
                z.SetDisplayName(a.Get("name"));
                RefreshZones();
                return true;
            }));
            DecisionHub.On("staff.level", OnLevel);
        }

        // ================================================================ breaks

        internal static StaffBreakData BreakData(long staffTypeId)
        {
            var m = StaffBreaksManager.Instance;
            StaffBreakData d;
            if (m == null || staffTypeId == 0 || !m.TryGetStaffBreakData(new StaffTypeID(staffTypeId), out d)) return null;
            return d;
        }

        static bool ApplyBreakSlider(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var d = BreakData(Sys.L(a.Get("type")));
            if (d == null) { refuse = "no break settings for that staff type"; return false; }
            float v = Sys.F(a.Get("v"));
            switch (a.Get("which"))
            {
                case "min": d.MinBreakTimeSlider = v; return true;
                case "max": d.MaxBreakTimeSlider = v; return true;
                case "num": d.NumAllowedSlider = v; return true;
            }
            refuse = "unknown break setting " + a.Get("which");
            return false;
        }

        internal static T FindUi<T>() where T : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
        {
            try
            {
                var all = unitycore::UnityEngine.Resources.FindObjectsOfTypeAll(Il2CppType.Of<T>());
                if (all == null) return null;
                foreach (var o in all) { var t = o == null ? null : o.TryCast<T>(); if (t != null) return t; }
            }
            catch (Exception ex) { CoopPlugin.Error("find " + typeof(T).Name, ex); }
            return null;
        }

        static bool ApplyToggleBreak(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var s = GameIds.Staff(Sys.L(a.Get("staff")));
            if (s == null) { refuse = "no such staff member"; return false; }
            var menu = FindUi<InspectorMenuStaff>();
            if (menu == null) { refuse = "no staff inspector to replay the break toggle with"; return false; }
            bool on = Sys.B(a.Get("on"));
            var oldStaff = menu._staff; bool oldBreak = menu._isOnBreak;
            try
            {
                menu._staff = s;
                menu._isOnBreak = !on;   // the toggle flips this state [guess]
                menu.OnToggleBreak();
            }
            finally
            {
                try { menu._staff = oldStaff; menu._isOnBreak = oldBreak; } catch (Exception) { }
            }
            return true;
        }

        // ================================================================ levels and fantasy stats

        internal static void EmitLevel(StaffInstance s, Qualification q, int level)
        {
            if (!DecisionHub.HostLive || s == null || q == null || q.Definition == null) return;
            long id = GameIds.HostId(s);
            bool training = false;
            try { training = q.IsTraining; } catch (Exception) { }
            DecisionHub.Emit("staff.level", Sys.S(id), new Sys.W().L(id).L(GameIds.DefId(q.Definition)).I(level).B(training).ToArray());
        }

        static void OnLevel(string subject, int occ, byte[] payload)
        {
            var r = new Sys.R(payload);
            long staff = r.L(), qual = r.L(); int level = r.I();
            bool training = r.More ? r.B() : true;
            var s = GameIds.Staff(staff);
            if (s == null || s.Qualifications == null) { CoopPlugin.Say("[coop] staff.level: staff " + staff + " not here"); return; }
            Qualification q;
            if (!s.Qualifications.TryGet(new QualificationDefinitionID(qual), out q) || q == null)
            {
                // the AttrSync snapshot raises it later, once the qualification exists here (a TrainStaff replay still on its way)
                CoopPlugin.Say("[coop] staff.level: staff " + staff + " has no qualification " + qual + " here");
                return;
            }
            RaiseTo(s, q, level, "host");
            if (!training) EndTraining(s, q, staff);
        }

        static int _blocked;
        static float _blockedSaidAt = -1000f;

        /// <summary>Lvl_Up skipped a client's own Qualifications.Increase. Logged once a minute with the running count.</summary>
        internal static void NoteBlocked()
        {
            _blocked++;
            if (Sys.Now - _blockedSaidAt < 60f) return;
            _blockedSaidAt = Sys.Now;
            CoopPlugin.Say("[coop] staff XP: " + _blocked + " local XP gains skipped on this client so far (the host's XP is kept)");
        }

        /// <summary>Client: raise a qualification to the host's level the way the game's own level-up does: SetLevel, slots and rank
        /// (what Qualifications.Increase does around the event [xref]), then the QualificationLevelUp event so
        /// CharacterLogic.OnQualificationLevelUp adds the level's modifiers and perk slots and works out the desired salary [xref
        /// callees]. Never lowers a level: the host state snapshot can arrive after a newer staff.level decision.</summary>
        internal static bool RaiseTo(StaffInstance s, Qualification q, int level, string why)
        {
            if (s == null || q == null) return false;
            int mine = StaffSync.QualLevel(q, 0);
            if (mine >= level || level > 1000) return false;   // batch 29c: a sanity cap only (MaxLevel is data-driven per XPLevel; was 20)
            int rankBefore = 0, slotsBefore = 0;
            try { rankBefore = s.Rank; slotsBefore = s.Qualifications != null ? s.Qualifications.NumSlots : 0; } catch (Exception) { }
            using (Sys.Scope())
            {
                q.SetLevel(level);
                try { if (s.Qualifications != null) s.Qualifications.CalculateNumSlots(); } catch (Exception ex) { CoopPlugin.Error("staff level: slots", ex); }
                s.CalculateRank();
                try
                {
                    var e = new TPS.Game.GameEvent.Staff.QualificationLevelUp();
                    e.Staff = s; e.Qualification = q.Definition; e.PrevLevel = mine; e.Level = level; e.Rank = s.Rank;
                    e.RankLevelUp = s.Rank > rankBefore;
                    e.NewSlot = s.Qualifications != null && s.Qualifications.NumSlots > slotsBefore;
                    GameEv.RaiseImmediate(e);   // now, inside the scope: the listener's own calls are not player actions
                }
                catch (Exception ex) { CoopPlugin.Error("staff level: level-up event", ex); }
            }
            CoopPlugin.Say("[coop] staff " + GameIds.HostId(s) + " qualification " + (q.Definition != null ? q.Definition.name : "?") + ": level " + mine + " -> " + level + " (" + why + ")");
            return true;
        }

        /// <summary>Client: the host's qualification is no longer in training (its training finished through XP, which clients no
        /// longer gain themselves). [guess: SetTraining(false) is how a finished training qualification looks; the game's own end of
        /// training is not visible, and its TrainingComplete event is not raised here.]</summary>
        static void EndTraining(StaffInstance s, Qualification q, long id)
        {
            try
            {
                if (!q.IsTraining) return;
                using (Sys.Scope()) q.SetTraining(false);
                CoopPlugin.Say("[coop] staff " + id + " qualification " + (q.Definition != null ? q.Definition.name : "?") + ": training finished (host)");
            }
            catch (Exception ex) { CoopPlugin.Error("staff level: end training", ex); }
        }

        // ---- the host's XP, carried by AttrSync (flag 8): per staff member, count, then per qualification long defId, int level,
        // float xp, float totalXp, bool training.

        internal static List<Qualification> AllQuals(StaffInstance s)
        {
            var list = new List<Qualification>();
            var qs = s != null ? s.Qualifications : null;
            if (qs == null) return list;
            if (qs.Specialisation != null) list.Add(qs.Specialisation);
            if (qs._qualifications != null) foreach (var q in qs._qualifications) if (q != null && !list.Contains(q)) list.Add(q);
            return list;
        }

        static SpecialisationXPLevel Xp(Qualification q)
        {
            try { var x = q != null ? q._xp : null; return x != null ? x.TryCast<SpecialisationXPLevel>() : null; }
            catch (Exception) { return null; }
        }

        /// <summary>Host: write the staff member's qualifications. False (nothing written) when it has none.</summary>
        internal static bool WriteQuals(Sys.W w, StaffInstance s)
        {
            var list = AllQuals(s);
            var rows = new List<Qualification>();
            foreach (var q in list) if (q.Definition != null && Xp(q) != null) rows.Add(q);
            if (rows.Count == 0) return false;
            w.I(rows.Count);
            foreach (var q in rows)
            {
                var x = Xp(q);
                bool tr = false; try { tr = q.IsTraining; } catch (Exception) { }
                w.L(GameIds.DefId(q.Definition)).I(StaffSync.QualLevel(q, 0)).F(x.XP).F(x.TotalXP).B(tr);
            }
            return true;
        }

        static int _xpErrors;

        /// <summary>Client: apply the host's qualification rows (always reads them all, so the stream stays aligned). Levels only go
        /// up (RaiseTo); within the same level XP only moves forward (a late snapshot must not pull a bar back); a training the
        /// host finished is ended.</summary>
        internal static void ReadQuals(Sys.R r, long id)
        {
            int n = r.Count(21, 64, "staff qualifications");   // batch 29a
            var s = GameIds.Staff(id);
            for (int i = 0; i < n; i++)
            {
                long def = r.L(); int level = r.I(); float xp = r.F(), total = r.F(); bool training = r.B();
                if (s == null || s.Qualifications == null) continue;
                if (!Sys.Finite(xp) || !Sys.Finite(total)) { Sys.Bad("staff " + id + " qualification XP " + xp + "/" + total); continue; }
                try
                {
                    Qualification q;
                    if (!s.Qualifications.TryGet(new QualificationDefinitionID(def), out q) || q == null) continue;
                    if (RaiseTo(s, q, level, "host xp")) { }
                    if (StaffSync.QualLevel(q, 0) == level)
                    {
                        var x = Xp(q);
                        // [guess] the wrapper points at the boxed struct inside Qualification._xp, so the fields change in place
                        if (x != null && total > x.TotalXP + 0.001f) { x._XP_k__BackingField = xp; x._TotalXP_k__BackingField = total; }
                    }
                    if (!training) EndTraining(s, q, id);
                }
                catch (Exception ex) { if (_xpErrors++ < 5) CoopPlugin.Error("staff xp apply", ex); }
            }
        }

        internal static string StatsCsv(Il2Gen.Dictionary<GenericAttributeDefinitionID, int> d)
        {
            var parts = new List<string>();
            if (d != null) foreach (var kv in d) parts.Add(Sys.S(kv.Key.ID) + ":" + Sys.S(kv.Value));
            parts.Sort(StringComparer.Ordinal);
            return string.Join(",", parts);
        }

        static bool ApplyFantasy(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var s = GameIds.Staff(Sys.L(a.Get("staff")));
            if (s == null) { refuse = "no such staff member"; return false; }
            var panel = FindUi<AssignFantasyStatsPanel>();
            if (panel == null) { refuse = "no fantasy stats panel to replay with"; return false; }
            var d = new Il2Gen.Dictionary<GenericAttributeDefinitionID, int>();
            foreach (var part in a.Get("stats").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int c = part.IndexOf(':');
                if (c > 0) d[new GenericAttributeDefinitionID(Sys.L(part.Substring(0, c)))] = Sys.I(part.Substring(c + 1));
            }
            var oldStaff = panel._staffInstance; var oldStats = panel._statsToAdd;
            try
            {
                panel._staffInstance = s;
                panel._statsToAdd = d;
                panel.OnConfirmStats();
            }
            finally
            {
                try { panel._staffInstance = oldStaff; panel._statsToAdd = oldStats; } catch (Exception) { }
            }
            return true;
        }

        // ================================================================ staff zones

        internal static StaffZone Zone(int id)
        {
            var zm = StaffZonesManager.Instance;
            StaffZone z;
            return zm != null && zm.TryGetZone(id, out z) ? z : null;
        }

        static void RefreshZones()
        {
            var zm = StaffZonesManager.Instance;
            if (zm == null) return;
            try { zm.UpdateAllZoneAssignmentCounts(); } catch (Exception ex) { CoopPlugin.Error("zone counts", ex); }
            try { zm.UpdateAllStaffNavPathZoneAssignments(); } catch (Exception ex) { CoopPlugin.Error("zone nav", ex); }
            try { zm.RaiseRefreshUIEvent(); } catch (Exception) { }
        }

        /// <summary>The whole state of a zone as action args.</summary>
        internal static string[] ZoneArgs(StaffZone z)
        {
            var f = z.FocusWorldPosition;
            return new[]
            {
                "op", "zone.set", "zone", Sys.S(z.ZoneID), "name", z._displayName ?? "", "col", Sys.S(z.ColourTableIndex),
                "anchor", BuildNet.G(z.AnchorGrid), "y", Sys.S(z.PositionY), "focus", BuildNet.V(f), "tiles", BuildNet.Tiles(z.Tiles)
            };
        }

        static bool ApplyZoneSet(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var zm = StaffZonesManager.Instance;
            if (zm == null) { refuse = "no staff zones here"; return false; }
            int id = Sys.I(a.Get("zone"));
            if (id <= 0) { refuse = "bad zone id"; return false; }
            var tiles = BuildNet.Tiles(a.Get("tiles"));
            // batch 40a: the anchor went to SetTilesAndAnchor unchecked (the tiles were checked by BuildNet.Tiles)
            if (tiles != null && (!BuildNet.GridOk(BuildNet.G(a.Get("anchor")), "zone anchor")
                || !BuildNet.GridOk(new GridCoord(BuildNet.G(a.Get("anchor")).X + tiles.Width, BuildNet.G(a.Get("anchor")).Y + tiles.Height), "zone far corner")))
            { refuse = "the zone is outside the map"; return false; }
            if (!Sys.Finite(Sys.F(a.Get("y"))) || Math.Abs(Sys.F(a.Get("y"))) > Sys.MaxCoord) { refuse = "bad zone height"; Sys.Bad(refuse); return false; }
            var z = Zone(id);
            if (z == null)
            {
                FixCounter(zm);
                int saved = zm._nextUniqueZoneID;
                try
                {
                    z = zm.CreateZone();
                    if (z == null) { refuse = "the zone could not be created"; return false; }
                    if (z.ZoneID != id) Rekey(zm, z, id);
                }
                finally
                {
                    // client-range ids must not move the game's own counter; host-range ones keep it past the highest id
                    zm._nextUniqueZoneID = id < ClientZoneBase ? Math.Max(saved, id + 1) : saved;
                }
            }
            try
            {
                if (a.Get("name") != "") z.SetDisplayName(a.Get("name"));
                z._colourTableIndex = Sys.I(a.Get("col"), z.ColourTableIndex);
                var td = z.ZoneTileData;
                if (td != null && tiles != null)
                {
                    td.SetTilesAndAnchor(tiles, BuildNet.G(a.Get("anchor")));
                    td.SetPositionY(Sys.F(a.Get("y")));
                    td.UpdateTileCachedData(true);
                    td.UpdateFocusWorldPosition();
                }
                z.DestroyZoneVisual();
                z.CreateZoneVisual();
            }
            catch (Exception ex) { CoopPlugin.Error("zone set " + id, ex); }
            RefreshZones();
            return true;
        }

        /// <summary>Gives a zone another id: the manager's dictionary key, the zone's and its tile data's id.</summary>
        internal static void Rekey(StaffZonesManager zm, StaffZone z, int id)
        {
            int old = z.ZoneID;
            var d = zm._zones;
            if (d != null) d.Remove(old);
            z._zoneID = id;
            var td = z._tileData;
            if (td != null) td._owningZoneID = id;
            if (d != null) d[id] = z;
            CoopPlugin.Say("[coop] staff zone " + old + " is now " + id);
        }

        /// <summary>Before CreateZone: keep the counter past every host-range id (replayed zones are created under explicit ids).</summary>
        internal static void FixCounter(StaffZonesManager zm)
        {
            int max = 0;
            var d = zm._zones;
            if (d != null) foreach (var kv in d) if (kv.Key < ClientZoneBase && kv.Key > max) max = kv.Key;
            if (zm._nextUniqueZoneID <= max) zm._nextUniqueZoneID = max + 1;
        }

        /// <summary>After a client's own CreateZone: move the new zone into this player's range.</summary>
        internal static void ClientRange(StaffZonesManager zm, StaffZone z)
        {
            var b = MuseumBridge.Instance;
            int player = Math.Max(1, b != null ? b.LocalPlayer : 1);
            int lo = ClientZoneBase * player, n = 0;
            var d = zm._zones;
            if (d != null) foreach (var kv in d) if (kv.Key >= lo && kv.Key < lo + ClientZoneBase) n = Math.Max(n, kv.Key - lo);
            Rekey(zm, z, lo + n + 1);
        }
    }

    // ==================================================================== intercepts

    // ---- break settings (the three sliders per staff type in the breaks menu)

    static class BreakSlider
    {
        internal static bool Pre(StaffBreaksSliderData d, string which, float v)
        {
            if (d == null) return true;
            try
            {
                long type = GameIds.DefId(d.StaffType);
                if (type == 0) return true;
                return !Sys.Throttled("brk." + type + "." + which, ActionKind.GameSpecific, "op", "breaks.slider", "type", Sys.S(type), "which", which, "v", Sys.S(v));
            }
            catch (Exception ex) { CoopPlugin.Error("break slider intercept", ex); return true; }
        }
    }

    [HarmonyPatch(typeof(StaffBreaksMenu), nameof(StaffBreaksMenu.OnSliderChangedMinTime))]
    static class Brk_Min { static bool Prefix(StaffBreaksSliderData sliderData, float value) { return BreakSlider.Pre(sliderData, "min", value); } }

    [HarmonyPatch(typeof(StaffBreaksMenu), nameof(StaffBreaksMenu.OnSliderChangedMaxTime))]
    static class Brk_Max { static bool Prefix(StaffBreaksSliderData sliderData, float value) { return BreakSlider.Pre(sliderData, "max", value); } }

    [HarmonyPatch(typeof(StaffBreaksMenu), nameof(StaffBreaksMenu.OnSliderChangedNumAllowed))]
    static class Brk_Num { static bool Prefix(StaffBreaksSliderData sliderData, float value) { return BreakSlider.Pre(sliderData, "num", value); } }

    /// <summary>Send on break / back to work from the staff inspector.</summary>
    [HarmonyPatch(typeof(InspectorMenuStaff), nameof(InspectorMenuStaff.OnToggleBreak))]
    static class Brk_Toggle
    {
        static bool Prefix(InspectorMenuStaff __instance)
        {
            if (!Sys.Active) return true;
            try
            {
                var s = __instance._staff;
                if (s == null) return true;
                return !Sys.Op("staff.break", "staff", Sys.S(GameIds.HostId(s)), "on", Sys.S(!__instance._isOnBreak));
            }
            catch (Exception ex) { CoopPlugin.Error("break toggle intercept", ex); return true; }
        }
    }

    // ---- levels: the host's level-ups are mirrored

    /// <summary>Qualifications.Increase raises QualificationLevelUp when a level is reached [asm]; the listener
    /// (CharacterLogic.OnQualificationLevelUp) takes a ref-struct event, which breaks a native hook, so the level is compared here.
    /// Every XP source goes through Increase [xref, 13 callers: StaffJobInstance.ModifyXP (job XP), the analysis and vet room jobs,
    /// ActiveWorkshopProject.Update / WorkshopManager.UpdateActiveProjects, ExpeditionManager.AwardExpertXP, ExpeditionImpact_StaffXP,
    /// ExpeditionReward_ExpertXP.Claim, TwitchEvent_StaffXPBoost, CharacterModifier_XP], so blocking it on clients makes XP and
    /// levels host-only. A replayed action (MuseumBridge.Applying, e.g. a client's expedition reward claim) still runs it, as the
    /// host did.</summary>
    [HarmonyPatch(typeof(Qualifications), nameof(Qualifications.Increase))]
    static class Lvl_Up
    {
        static bool Prefix(Qualifications __instance, QualificationDefinitionID qualificationDefinition, out int __state)
        {
            __state = -1;
            // client, live, not applying the host's action: XP is the host's (job XP, workshop projects, Twitch boosts, expedition
            // XP on the client's own clock). The host's staff.level decisions and the AttrSync qualification snapshot carry it.
            if (DecisionHub.BlockLocal) { StaffExtras.NoteBlocked(); return false; }
            if (!DecisionHub.HostLive) return true;
            try { Qualification q; if (__instance.TryGet(qualificationDefinition, out q) && q != null && q.XP != null) __state = StaffSync.QualLevel(q, 0); }
            catch (Exception) { }
            return true;
        }
        static void Postfix(Qualifications __instance, StaffInstance staff, QualificationDefinitionID qualificationDefinition, int __state)
        {
            if (__state < 0 || staff == null) return;
            try
            {
                Qualification q;
                if (!__instance.TryGet(qualificationDefinition, out q) || q == null || q.XP == null) return;
                int now = StaffSync.QualLevel(q, 0);
                if (now > __state) StaffExtras.EmitLevel(staff, q, now);
            }
            catch (Exception ex) { CoopPlugin.Error("level up", ex); }
        }
    }

    [HarmonyPatch(typeof(AssignFantasyStatsPanel), nameof(AssignFantasyStatsPanel.OnConfirmStats))]
    static class Lvl_Fantasy
    {
        static bool Prefix(AssignFantasyStatsPanel __instance)
        {
            if (!Sys.Active) return true;
            try
            {
                var s = __instance._staffInstance;
                if (s == null) return true;
                if (!Sys.Op("staff.fantasy", "staff", Sys.S(GameIds.HostId(s)), "stats", StaffExtras.StatsCsv(__instance._statsToAdd))) return true;
                try { __instance.Close(); } catch (Exception) { }   // client: the request is out; the host's echo applies the stats
                return false;
            }
            catch (Exception ex) { CoopPlugin.Error("fantasy stats intercept", ex); return true; }
        }
    }

    // ---- staff zones

    [HarmonyPatch(typeof(StaffZonesManager), nameof(StaffZonesManager.CreateZone), new Type[0])]
    static class Zone_Create
    {
        static void Prefix(StaffZonesManager __instance) { if (Sys.Active) try { StaffExtras.FixCounter(__instance); } catch (Exception) { } }
        static void Postfix(StaffZonesManager __instance, StaffZone __result)
        {
            if (!Sys.Active || !Runner.IsClient || __result == null) return;
            try { StaffExtras.ClientRange(__instance, __result); } catch (Exception ex) { CoopPlugin.Error("zone range", ex); }
        }
    }

    [HarmonyPatch(typeof(StaffZonesManager), nameof(StaffZonesManager.CreateZone), new[] { typeof(V3) })]
    static class Zone_CreateAt
    {
        static void Prefix(StaffZonesManager __instance) { if (Sys.Active) try { StaffExtras.FixCounter(__instance); } catch (Exception) { } }
        static void Postfix(StaffZonesManager __instance, StaffZone __result)
        {
            if (!Sys.Active || !Runner.IsClient || __result == null) return;
            try { StaffExtras.ClientRange(__instance, __result); } catch (Exception ex) { CoopPlugin.Error("zone range", ex); }
        }
    }

    /// <summary>A drag in the zone cursor mode finished: send the zone's whole state (it already changed locally).</summary>
    [HarmonyPatch(typeof(CursorModeStaffZone), nameof(CursorModeStaffZone.OnDragEnd))]
    static class Zone_DragEnd
    {
        static void Postfix(CursorModeStaffZone __instance)
        {
            if (!Sys.Active) return;
            try
            {
                var z = __instance.Zone;
                if (z == null) return;
                Sys.Capture(ActionKind.GameSpecific, StaffExtras.ZoneArgs(z));
            }
            catch (Exception ex) { CoopPlugin.Error("zone drag intercept", ex); }
        }
    }

    /// <summary>The zone list's rename box. Not StaffZone.SetDisplayName: its native code is shared with 136 other methods
    /// (identical-code folding, museum/tools/patchcheck), so patching it hooked trivial setters all over the game (live test 2 crash).</summary>
    [HarmonyPatch(typeof(StaffZonesUI_ZonesListItem), nameof(StaffZonesUI_ZonesListItem.OnAcceptZoneNameChanges))]
    static class Zone_Rename
    {
        static bool Prefix(StaffZonesUI_ZonesListItem __instance, string newDisplayName)
        {
            try
            {
                var z = __instance.Zone;
                if (z == null || newDisplayName == z._displayName) return true;
                return !Sys.Op("zone.name", "zone", Sys.S(z.ZoneID), "name", newDisplayName ?? "");
            }
            catch (Exception ex) { CoopPlugin.Error("zone rename intercept", ex); return true; }
        }
    }

    /// <summary>Each copy culls its own empty zones (a zone still being drawn is empty): simulation, not a player action.</summary>
    [HarmonyPatch(typeof(StaffZonesManager), nameof(StaffZonesManager.CullEmptyZones))]
    static class Zone_CullScope
    {
        static void Prefix() { Sys.SimDepth++; }
        static void Finalizer() { if (Sys.SimDepth > 0) Sys.SimDepth--; }
    }

    // ---- Twitch viewer staff: generated only where Twitch is connected; clients never generate them

    [HarmonyPatch(typeof(JobApplicantPoolTwitch), nameof(JobApplicantPoolTwitch.OnTwitchViewerStaffTriggeredSingle))]
    static class Twitch_TriggeredSingle { static bool Prefix() { return !DecisionHub.BlockLocal; } }

    // OnTwitchViewerStaffStartRaffle is not patched: its native code is JobApplicantPool.RemoveAllApplicants (shared, see
    // Staff_PoolClear, which already blocks it on clients).
}
