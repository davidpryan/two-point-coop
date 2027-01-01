extern alias unitycore;
using System;
using System.Globalization;
using HarmonyLib;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using Color = unitycore::UnityEngine.Color;
using EM = TPS.Core.Entities.EntityManager;

namespace TpmCoop
{
    /// <summary>Batch 41a: the track colour of a coaster (GAPS "coaster track colour unsynced"). op=track kind=tint station
    /// c="r,g,b,a" (c empty = the colour reset).
    ///
    /// What the game does [asm, GameAssembly of 2026-12]: TrackRideColorPickerMenu keeps the ride's station item in _station
    /// (+0xe8). OnColorPicked(Color) takes the station's GameObject, TryGetComponent&lt;TrackRideVisualComponent&gt;,
    /// TryGetComponentData&lt;ECTrackRide&gt;(station.Entity), calls SetTrackTintColor(colour) and writes ECTrackRide back with
    /// HasTint = true and TintColor = colour (the saved copy; the level load calls SetTrackTintColor from it). ResetColor does the
    /// same with a null colour and HasTint = false (TintColor left as it was), then puts the ride type's default colour in the
    /// picker widget. SetTrackTintColor takes a Nullable, so it is not hooked; the two menu methods are, and the apply repeats
    /// their body without the menu.
    ///
    /// Client: the pick becomes a request and the local call is skipped (the host's replay colours the track a moment later), as
    /// for the other track edits. Host: reported (done=1). Free of charge in the game (no money call in either method).</summary>
    internal static class RideTint
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        internal static string Enc(bool has, Color c)
        {
            if (!has) return "";
            return BuildNet.F(c.r) + "," + BuildNet.F(c.g) + "," + BuildNet.F(c.b) + "," + BuildNet.F(c.a);
        }

        /// <summary>Reads c. False for a malformed or non-finite colour.</summary>
        internal static bool Dec(string s, out bool has, out Color c)
        {
            c = new Color(0f, 0f, 0f, 1f); has = false;
            if (string.IsNullOrEmpty(s)) return true;
            var p = s.Split(',');
            if (p.Length != 4) return false;
            var v = new float[4];
            for (int i = 0; i < 4; i++)
                if (!float.TryParse(p[i], NumberStyles.Float, Inv, out v[i]) || !Sys.Finite(v[i])) return false;
            c = new Color(v[0], v[1], v[2], v[3]); has = true;
            return true;
        }

        /// <summary>The body of OnColorPicked / ResetColor without the menu. False when the station has no track visual or no
        /// ECTrackRide (not a coaster, or not built yet here).</summary>
        internal static bool Set(GameItemInstance station, bool has, Color c)
        {
            var go = station.GameObject;
            var vis = go != null ? go.GetComponent<TrackRideVisualComponent>() : null;
            ECTrackRide r;
            if (vis == null || !EM.TryGetComponentData<ECTrackRide>(station.Entity, out r)) return false;
            vis.SetTrackTintColor(has ? new Il2CppSystem.Nullable<Color>(c) : new Il2CppSystem.Nullable<Color>());
            r.HasTint = has;
            if (has) r.TintColor = c;
            EM.SetComponentData<ECTrackRide>(station.Entity, r);
            return true;
        }

        /// <summary>Rides.Apply case "tint".</summary>
        internal static bool Apply(PlayerAction a, GameItemInstance station, bool replay, out string refuse)
        {
            refuse = null;
            bool has; Color c;
            if (!Dec(a.Get("c"), out has, out c))
            {
                if (replay) { CoopPlugin.Say("[coop] track tint: bad colour '" + a.Get("c") + "', skipped"); return true; }
                refuse = "bad track colour"; Sys.Bad("track colour " + a.Get("c")); return false;
            }
            if (!replay && has && (c.r < 0f || c.g < 0f || c.b < 0f || c.r > 8f || c.g > 8f || c.b > 8f)) Geom.Warn("track colour " + a.Get("c"));
            bool ok;
            try { ok = Set(station, has, c); }
            catch (Exception ex) { CoopPlugin.Error("track tint", ex); ok = false; }
            if (ok) return true;
            if (replay) { CoopPlugin.Say("[coop] track tint: station " + a.Get("station") + " has no track here, skipped"); return true; }
            refuse = "that ride has no track to colour";
            return false;
        }

        /// <summary>The shared prefix of both menu hooks. Returns false when the game's code must be skipped (client request).</summary>
        internal static bool Pre(GameItemInstance station, bool has, Color c, out PlayerAction state)
        {
            state = null;
            try
            {
                if (station == null || Rides.Depth > 0 || (!BuildNet.HostCapture && !BuildNet.ClientGate)) { Rides.Depth++; return true; }
                var a = Rides.Op("tint");
                a.Args["station"] = GameIds.Str(station);
                a.Args["c"] = Enc(has, c);
                return Rides.Gate(a, out state);
            }
            catch (Exception ex) { CoopPlugin.Error("track tint gate", ex); Rides.Depth++; return true; }
        }

        /// <summary>For bot steps, which have no Unity alias: the station's saved colour, "none" without a tint, null when it has
        /// no ECTrackRide.</summary>
        internal static string Saved(GameItemInstance station)
        {
            ECTrackRide r;
            try { if (station == null || !EM.TryGetComponentData<ECTrackRide>(station.Entity, out r)) return null; }
            catch (Exception) { return null; }
            return r.HasTint ? Enc(true, r.TintColor) : "none";
        }

        internal static string Pick(GameItemInstance station, bool has, float r, float g, float b) { return Pick(station, has, new Color(r, g, b, 1f)); }

        /// <summary>Bot step "draw tint": the same path as a pick in the menu (request on a client, apply + report on the host).</summary>
        internal static string Pick(GameItemInstance station, bool has, Color c)
        {
            PlayerAction st;
            bool run = Pre(station, has, c, out st);
            string how = run ? "applied here" : "asked the host";
            try { if (run && !Set(station, has, c)) how = "no track visual here"; }
            finally { Rides.Done(st); }
            return how;
        }
    }

    [HarmonyPatch(typeof(TrackRideColorPickerMenu), nameof(TrackRideColorPickerMenu.OnColorPicked))]
    static class Track_TintPicked
    {
        static bool Prefix(TrackRideColorPickerMenu __instance, Color color, out PlayerAction __state)
        { return RideTint.Pre(__instance._station, true, color, out __state); }
        static void Postfix(PlayerAction __state) { Rides.Done(__state); }
    }

    [HarmonyPatch(typeof(TrackRideColorPickerMenu), nameof(TrackRideColorPickerMenu.ResetColor))]
    static class Track_TintReset
    {
        static bool Prefix(TrackRideColorPickerMenu __instance, out PlayerAction __state)
        { return RideTint.Pre(__instance._station, false, default(Color), out __state); }
        static void Postfix(PlayerAction __state) { Rides.Done(__state); }
    }
}
