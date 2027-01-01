using System;
using System.Collections.Generic;
using HarmonyLib;
using TPS.Core;
using TPS.Core.Entities;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using Entity = Unity.Entities.Entity;

namespace TpmCoop
{
    /// <summary>Track rides (coasters): the edit session and each track edit.
    ///
    /// What the game has [IL names]: a track ride is the station GameItemInstance; its supports are GameItemInstances; the
    /// track pieces between supports are ECS entities (LightweightEntityInstance); spline, trains and costs live in ECS
    /// components (ECTrackRide...). The player-facing edits all go through static, non-generic TrackRideUtils methods that take
    /// an item or an entity, so they are intercepted there and replayed with the same call:
    ///  * op=track kind=height sup=&lt;support item id&gt; h [trk=1]   SetTrackSupportHeight / SetTrackSupportHeightAndTracking
    ///  * kind=bank sup b                                    SetSupportBanking(support entity, int)
    ///  * kind=piece sup def=&lt;TrackPieceDefinition.ID&gt;          SetTrackPiece(GetTrackPieceFromSupport(support), def)
    ///  * kind=decor sup def=&lt;GameItemDefinition.ID, 0 = none&gt; setpos pos   TrySetDecoration(piece, def, setpos, pos)
    ///  * kind=decorpos sup pos                              SetDecorationPosition(piece, pos)
    ///  * kind=addsup station                                AddTrackSupport(ride entity) (creates a support: ids pinned)
    ///  * kind=tint station c=r,g,b,a (empty = reset)          TrackRideColorPickerMenu.OnColorPicked / ResetColor (RideTint.cs)
    ///  * kind=train|untrain station                         BuildTrain / RemoveTrain
    ///  * kind=start station / kind=end station revert=0|1   the edit session: GameEvent/TrackRide/TrackStartEdit and
    ///    TrackEndEdit, seen in ECPTrackRide's own listeners (closure DisplayClass15_0, which carries trackRideItem) and replayed
    ///    by raising the same event for the station's entity.
    /// Entities are never sent: a piece is named by the support item it starts at (GetTrackPieceFromSupport) [guess: one piece
    /// per support], the ride by its station item (ManagedEntity.Entity of the station = the ride entity [guess]).
    ///
    /// Client: edits become requests and are skipped locally (the host's replay changes the track a moment later); the
    /// session events are not blocked (the client's own UI enters and leaves edit mode) but are sent so the host's copy takes
    /// and applies the same snapshot. Host: reported (done=1). Money: the host charges a client's finished session the rise in
    /// TrackRideUtils.CalculateTrackRideCost since its start, after a funds check at each edit [guess: ConfirmCoaster charges
    /// that way natively]. Train runs (ECS) are not synced.</summary>
    public static class Rides
    {
        public static void Register()
        {
            ActionRegistry.OnOp("track", Apply);
        }

        /// <summary>Nesting of TrackRideUtils calls: only the outermost is a player action.</summary>
        internal static int Depth;

        // ---- entity <-> item

        public static bool Eq(Entity a, Entity b) { return a.Index == b.Index && a.Version == b.Version; }

        // Batch 29b: the entity's managed id gives the item at once (as InventoryPlace.ItemOf does); the full scan stays as a
        // fallback when that lookup finds nothing.
        public static GameItemInstance ItemOf(Entity e)
        {
            if (e.Index == 0 && e.Version == 0) return null;
            try
            {
                long id = ManagedEntityQueries.GetManagedID(e);
                var m = id == 0 ? null : GameIds.Find(id);
                var x = m != null ? m.TryCast<GameItemInstance>() : null;
                if (x != null) return x;   // batch 29c: anything else falls back to the scan, as before
            }
            catch (Exception) { }
            foreach (var it in BuildNet.All<GameItemInstance>())
            {
                try { if (Eq(it.Entity, e)) return it; } catch (Exception) { }
            }
            return null;
        }

        // Last support found for a piece: sliders call the setters every frame while dragging, so the same piece comes again
        // and again. The cached support is checked with one GetTrackPieceFromSupport before it is used (no piece -> support
        // link is exposed: ECTrackPiece has Station but no support field).
        static GameItemInstance _lastSupport;

        /// <summary>The support item whose track piece is <paramref name="piece"/>.</summary>
        public static GameItemInstance SupportOfPiece(Entity piece)
        {
            var c = _lastSupport;
            if (c != null)
            {
                try { if (Eq(TrackRideUtils.GetTrackPieceFromSupport(c.Entity), piece)) return c; }
                catch (Exception) { }
                _lastSupport = null;
            }
            foreach (var it in BuildNet.All<GameItemInstance>())
            {
                try
                {
                    var p = TrackRideUtils.GetTrackPieceFromSupport(it.Entity);
                    if (Eq(p, piece)) { _lastSupport = it; return it; }
                }
                catch (Exception) { }
            }
            return null;
        }

        static Entity PieceOf(GameItemInstance sup) { return TrackRideUtils.GetTrackPieceFromSupport(sup.Entity); }

        // ---- client dedupe (sliders call some setters every frame while dragging)

        static string _lastKey;
        static int _lastAt;

        internal static bool Dup(PlayerAction a)
        {
            var key = a.Get("kind") + "|" + a.Get("sup") + "|" + a.Get("station") + "|" + a.Get("h") + "|" + a.Get("b") + "|" + a.Get("def") + "|" + a.Get("pos") + "|" + a.Get("c");
            int now = Environment.TickCount;
            if (key == _lastKey && unchecked(now - _lastAt) < 500) return true;
            _lastKey = key; _lastAt = now;
            return false;
        }

        // ---- capture

        /// <summary>Called by each intercept's prefix. Returns false when the game's code must be skipped (client request).</summary>
        internal static bool Gate(PlayerAction a, out PlayerAction report)
        {
            report = null;
            Depth++;
            if (Depth > 1) return true;
            if (BuildNet.HostCapture)
            {
                a.Args[GameIds.ArgKey] = BuildNet.S(GameIds.Next);   // anything it creates gets these ids on the clients
                report = a;
                return true;
            }
            if (!BuildNet.ClientGate) return true;
            if (Dup(a)) return false;
            return !BuildNet.Request(a);
        }

        internal static void Done(PlayerAction report)
        {
            Depth--;
            if (Depth < 0) Depth = 0;
            if (report != null) BuildNet.Report(report);
        }

        internal static PlayerAction Op(string kind)
        {
            var a = BuildNet.Op("track");
            a.Args["kind"] = kind;
            return a;
        }

        // ---- money for a client's session

        static readonly Dictionary<long, int> _costAtStart = new Dictionary<long, int>();
        /// <summary>A level load: track edits open in the old level never end here (their station ids may be reused).</summary>
        internal static void Reset() { _costAtStart.Clear(); _lastSupport = null; }

        static int Cost(GameItemInstance station)
        {
            try { return TrackRideUtils.CalculateTrackRideCost(station.Entity); } catch (Exception) { return 0; }
        }

        // ---- handler

        /// <summary>Batch 40a: SetDecorationPosition takes a normalised position along the piece; a peer's value is clamped to 0..1.</summary>
        static float Norm(float v)
        {
            if (float.IsNaN(v)) return 0f;
            if (v < 0f || v > 1f) { Geom.Warn("track decoration position " + v + " clamped to 0..1"); return v < 0f ? 0f : 1f; }
            return v;
        }

        /// <summary>Batch 40a: a support height (in the game's height steps, range not read) far past any level refuses; a large one
        /// only warns.</summary>
        static bool HeightOk(int h, bool replay, out string refuse)
        {
            refuse = null;
            if (replay) return true;
            if (h < -4096 || h > 4096) { refuse = "bad track height"; Sys.Bad("track support height " + h); return false; }
            if (h < -64 || h > 256) Geom.Warn("track support height " + h);
            return true;
        }

        static bool Apply(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            string kind = a.Get("kind");
            GameItemInstance sup = null, station = null;
            if (a.Get("sup") != "")
            {
                sup = BuildNet.Item(BuildNet.L(a.Get("sup")));
                if (sup == null) { if (replay) return Skip(a); refuse = "that track support no longer exists"; return false; }
            }
            if (a.Get("station") != "")
            {
                station = BuildNet.Item(BuildNet.L(a.Get("station")));
                if (station == null) { if (replay) return Skip(a); refuse = "that ride no longer exists"; return false; }
            }
            bool mine = MuseumBridge.Instance != null && a.Player == MuseumBridge.Instance.LocalPlayer;
            switch (kind)
            {
                case "height":
                    if (sup == null) break;
                    if (!HeightOk(BuildNet.I(a.Get("h")), replay, out refuse)) return false;   // batch 40a
                    if (a.Get("trk") == "1") TrackRideUtils.SetTrackSupportHeightAndTracking(sup, BuildNet.I(a.Get("h")));
                    else TrackRideUtils.SetTrackSupportHeight(sup, BuildNet.I(a.Get("h")), false);
                    return true;
                case "bank":
                    if (sup == null) break;
                    if (!replay && Math.Abs(BuildNet.I(a.Get("b"))) > 360) Geom.Warn("track banking " + a.Get("b"));   // batch 40a
                    TrackRideUtils.SetSupportBanking(sup.Entity, BuildNet.I(a.Get("b")));
                    return true;
                case "piece":
                {
                    if (sup == null) break;
                    var def = BuildNet.Def<TrackPieceDefinition>(BuildNet.L(a.Get("def")));
                    if (def == null) { if (replay) return Skip(a); refuse = "unknown track piece " + a.Get("def"); return false; }
                    var piece = PieceOf(sup);
                    if (!replay)
                    {
                        if (!TrackRideUtils.CanSetTrackPiece(piece, def)) { refuse = "that track piece does not fit there"; return false; }
                        if (!Funds.Check(def.Cost, "that track piece", out refuse)) return false;
                    }
                    TrackRideUtils.SetTrackPiece(piece, def);
                    return true;
                }
                case "decor":
                {
                    if (sup == null) break;
                    long did = BuildNet.L(a.Get("def"));
                    var def = did != 0 ? BuildNet.Def<GameItemDefinition>(did) : null;
                    if (did != 0 && def == null) { if (replay) return Skip(a); refuse = "unknown decoration " + did; return false; }
                    if (!replay && def != null && !Funds.Check(def.Cost, "that decoration", out refuse)) return false;
                    using (GameIds.Pin(a)) TrackRideUtils.TrySetDecoration(PieceOf(sup), def, a.Get("setpos") == "1", Norm(BuildNet.Fl(a.Get("pos"))));
                    return true;
                }
                case "decorpos":
                    if (sup == null) break;
                    TrackRideUtils.SetDecorationPosition(PieceOf(sup), Norm(BuildNet.Fl(a.Get("pos"))));
                    return true;
                case "addsup":
                    if (station == null) break;
                    using (GameIds.Pin(a)) TrackRideUtils.AddTrackSupport(station.Entity);
                    return true;
                case "train":
                    if (station == null) break;
                    using (GameIds.Pin(a)) TrackRideUtils.BuildTrain(station.Entity);
                    return true;
                case "tint":   // batch 41a: track colour
                    if (station == null) break;
                    return RideTint.Apply(a, station, replay, out refuse);
                case "untrain":
                    if (station == null) break;
                    TrackRideUtils.RemoveTrain(station.Entity);
                    return true;
                case "start":
                {
                    if (station == null) break;
                    if (!replay) _costAtStart[station.ID] = Cost(station);
                    if (replay && mine) return true;   // the requester's copy started its session itself
                    var e = new GameEvent.TrackRide.TrackStartEdit();
                    e.TrackRideEntity = station.Entity;
                    e.TriggerSnapshot = a.Get("snap") != "0";
                    Echo.Expect(EchoKey(true, station.ID));   // Raise is deferred: SessionEvent sees it after Applying (Sys.Echo)
                    GameEv.Raise(ref e);
                    return true;
                }
                case "end":
                {
                    if (station == null) break;
                    bool revert = a.Get("revert") == "1";
                    if (!(replay && mine))
                    {
                        var e = new GameEvent.TrackRide.TrackEndEdit();
                        e.TrackRideEntity = station.Entity;
                        e.Revert = revert;
                        Echo.Expect(EchoKey(false, station.ID));
                        GameEv.Raise(ref e);
                    }
                    if (!replay)
                    {
                        int start;
                        if (!revert && _costAtStart.TryGetValue(station.ID, out start))
                        {
                            int now = Cost(station);
                            if (now > start) BuildNet.Charge(now - start, FinanceManager.BudgetType.ItemsBuildExpense);
                        }
                        _costAtStart.Remove(station.ID);
                    }
                    return true;
                }
            }
            if (replay) return Skip(a);
            refuse = "bad track edit '" + kind + "'";
            return false;
        }

        static bool Skip(PlayerAction a)
        {
            CoopPlugin.Say("[coop] track " + a.Get("kind") + ": target not here (sup " + a.Get("sup") + " station " + a.Get("station") + "), skipped");
            return true;
        }

        static string EchoKey(bool start, long localStation) { return (start ? "track.start:" : "track.end:") + localStation.ToString(System.Globalization.CultureInfo.InvariantCulture); }

        internal static void SessionEvent(ECPTrackRide.__c__DisplayClass15_0 c, Entity ride, bool start, bool revert, bool snap)
        {
            try
            {
                if (c == null || !Eq(c.trackRideEntity, ride)) return;   // one closure per ride listens to every ride's event
                var station = c.trackRideItem;
                if (station == null) return;
                if (Echo.Take(EchoKey(start, station.ID))) return;   // the event our own replay raised: not a new session
                if (!BuildNet.HostCapture && !BuildNet.ClientGate) return;
                var a = Op(start ? "start" : "end");
                a.Args["station"] = GameIds.Str(station);
                if (start) a.Args["snap"] = snap ? "1" : "0";
                else a.Args["revert"] = revert ? "1" : "0";
                if (BuildNet.HostCapture) BuildNet.Report(a); else BuildNet.Request(a);
            }
            catch (Exception ex) { CoopPlugin.Error("track session event", ex); }
        }
    }

    // ---- intercepts: edit session (not blocked, mirrored)

    [HarmonyPatch(typeof(ECPTrackRide.__c__DisplayClass15_0), nameof(ECPTrackRide.__c__DisplayClass15_0.Method_Internal_Void_byref_TrackStartEdit_PDM_0))]
    static class Track_StartEdit
    {
        static void Postfix(ECPTrackRide.__c__DisplayClass15_0 __instance, ref GameEvent.TrackRide.TrackStartEdit e)
        { Rides.SessionEvent(__instance, e.TrackRideEntity, true, false, e.TriggerSnapshot); }
    }

    [HarmonyPatch(typeof(ECPTrackRide.__c__DisplayClass15_0), nameof(ECPTrackRide.__c__DisplayClass15_0.Method_Internal_Void_byref_TrackEndEdit_PDM_0))]
    static class Track_EndEdit
    {
        static void Postfix(ECPTrackRide.__c__DisplayClass15_0 __instance, ref GameEvent.TrackRide.TrackEndEdit e)
        { Rides.SessionEvent(__instance, e.TrackRideEntity, false, e.Revert, false); }
    }

    // ---- intercepts: edits (TrackRideUtils statics)

    [HarmonyPatch(typeof(TrackRideUtils), nameof(TrackRideUtils.SetTrackSupportHeight))]
    static class Track_Height
    {
        static bool Prefix(GameItemInstance trackSupportItem, int newHeight, out PlayerAction __state)
        {
            __state = null;
            if (trackSupportItem == null) { Rides.Depth++; return true; }
            var a = Rides.Op("height");
            a.Args["sup"] = GameIds.Str(trackSupportItem);
            a.Args["h"] = BuildNet.S(newHeight);
            return Rides.Gate(a, out __state);
        }
        static void Postfix(PlayerAction __state) { Rides.Done(__state); }
    }

    [HarmonyPatch(typeof(TrackRideUtils), nameof(TrackRideUtils.SetTrackSupportHeightAndTracking))]
    static class Track_HeightTracking
    {
        static bool Prefix(GameItemInstance trackSupportItem, int newHeight, out PlayerAction __state)
        {
            __state = null;
            if (trackSupportItem == null) { Rides.Depth++; return true; }
            var a = Rides.Op("height");
            a.Args["sup"] = GameIds.Str(trackSupportItem);
            a.Args["h"] = BuildNet.S(newHeight);
            a.Args["trk"] = "1";
            return Rides.Gate(a, out __state);
        }
        static void Postfix(PlayerAction __state) { Rides.Done(__state); }
    }

    [HarmonyPatch(typeof(TrackRideUtils), nameof(TrackRideUtils.SetSupportBanking))]
    static class Track_Bank
    {
        static bool Prefix(Entity trackSupportEntity, int banking, out PlayerAction __state)
        {
            __state = null;
            if (Rides.Depth > 0 || (!BuildNet.HostCapture && !BuildNet.ClientGate)) { Rides.Depth++; return true; }
            var sup = Rides.ItemOf(trackSupportEntity);
            if (sup == null) { Rides.Depth++; return true; }
            var a = Rides.Op("bank");
            a.Args["sup"] = GameIds.Str(sup);
            a.Args["b"] = BuildNet.S(banking);
            return Rides.Gate(a, out __state);
        }
        static void Postfix(PlayerAction __state) { Rides.Done(__state); }
    }

    [HarmonyPatch(typeof(TrackRideUtils), nameof(TrackRideUtils.SetTrackPiece))]
    static class Track_Piece
    {
        static bool Prefix(Entity trackPieceEntity, TrackPieceDefinition trackPieceDefinition, out PlayerAction __state)
        {
            __state = null;
            if (Rides.Depth > 0 || trackPieceDefinition == null || (!BuildNet.HostCapture && !BuildNet.ClientGate)) { Rides.Depth++; return true; }
            var sup = Rides.SupportOfPiece(trackPieceEntity);
            if (sup == null) { Rides.Depth++; return true; }
            var a = Rides.Op("piece");
            a.Args["sup"] = GameIds.Str(sup);
            a.Args["def"] = BuildNet.S(trackPieceDefinition.ID);
            return Rides.Gate(a, out __state);
        }
        static void Postfix(PlayerAction __state) { Rides.Done(__state); }
    }

    [HarmonyPatch(typeof(TrackRideUtils), nameof(TrackRideUtils.TrySetDecoration))]
    static class Track_Decor
    {
        static bool Prefix(Entity trackPieceEntity, GameItemDefinition selectedDecoration, bool setPosition, float position, out PlayerAction __state)
        {
            __state = null;
            if (Rides.Depth > 0 || (!BuildNet.HostCapture && !BuildNet.ClientGate)) { Rides.Depth++; return true; }
            var sup = Rides.SupportOfPiece(trackPieceEntity);
            if (sup == null) { Rides.Depth++; return true; }
            var a = Rides.Op("decor");
            a.Args["sup"] = GameIds.Str(sup);
            a.Args["def"] = BuildNet.S(BuildNet.DefId(selectedDecoration));
            a.Args["setpos"] = setPosition ? "1" : "0";
            a.Args["pos"] = BuildNet.F(position);
            return Rides.Gate(a, out __state);
        }
        static void Postfix(PlayerAction __state) { Rides.Done(__state); }
    }

    [HarmonyPatch(typeof(TrackRideUtils), nameof(TrackRideUtils.SetDecorationPosition))]
    static class Track_DecorPos
    {
        static bool Prefix(Entity trackPieceEntity, float normalisedPosition, out PlayerAction __state)
        {
            __state = null;
            if (Rides.Depth > 0 || (!BuildNet.HostCapture && !BuildNet.ClientGate)) { Rides.Depth++; return true; }
            var sup = Rides.SupportOfPiece(trackPieceEntity);
            if (sup == null) { Rides.Depth++; return true; }
            var a = Rides.Op("decorpos");
            a.Args["sup"] = GameIds.Str(sup);
            a.Args["pos"] = BuildNet.F(normalisedPosition);
            return Rides.Gate(a, out __state);
        }
        static void Postfix(PlayerAction __state) { Rides.Done(__state); }
    }

    static class TrackRideOp
    {
        internal static bool Prefix(string kind, Entity ride, out PlayerAction state)
        {
            state = null;
            if (Rides.Depth > 0 || (!BuildNet.HostCapture && !BuildNet.ClientGate)) { Rides.Depth++; return true; }
            var station = Rides.ItemOf(ride);
            if (station == null) { Rides.Depth++; return true; }
            var a = Rides.Op(kind);
            a.Args["station"] = GameIds.Str(station);
            return Rides.Gate(a, out state);
        }
    }

    [HarmonyPatch(typeof(TrackRideUtils), nameof(TrackRideUtils.AddTrackSupport))]
    static class Track_AddSupport
    {
        static bool Prefix(Entity trackRideEntity, out PlayerAction __state) { return TrackRideOp.Prefix("addsup", trackRideEntity, out __state); }
        static void Postfix(PlayerAction __state) { Rides.Done(__state); }
    }

    [HarmonyPatch(typeof(TrackRideUtils), nameof(TrackRideUtils.BuildTrain))]
    static class Track_BuildTrain
    {
        static bool Prefix(Entity trackRideEntity, out PlayerAction __state) { return TrackRideOp.Prefix("train", trackRideEntity, out __state); }
        static void Postfix(PlayerAction __state) { Rides.Done(__state); }
    }

    [HarmonyPatch(typeof(TrackRideUtils), nameof(TrackRideUtils.RemoveTrain))]
    static class Track_RemoveTrain
    {
        static bool Prefix(Entity trackRideEntity, out PlayerAction __state) { return TrackRideOp.Prefix("untrain", trackRideEntity, out __state); }
        static void Postfix(PlayerAction __state) { Rides.Done(__state); }
    }

    /// <summary>A TrackRideUtils call that threw skips its postfix: start every frame at depth 0.</summary>
    [HarmonyPatch(typeof(GameApp), nameof(GameApp.Update))]
    static class Track_DepthReset
    {
        static void Postfix() { Rides.Depth = 0; }
    }
}
