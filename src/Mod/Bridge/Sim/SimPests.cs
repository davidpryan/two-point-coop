using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using I2.Loc;
using TH20;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Probes;
using UnityEngine;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Bridge
{
    // Pests ("mono-beasts", docs/GAPS-REVIEW.md R3). [IL] only: built from the decompile, never run in the game.
    //
    //   * Spawn. A patient's animation event (MonoBeastSpawnEventListener.SpawnBeast, :11-16) calls MonoBeastManager.SpawnBeast
    //     (MonoBeastManager.cs:89), which rolls RandomUtils.GlobalRandomInstance against PercentageChanceOfSpawn and calls the public
    //     SpawnBeastInner (:97: new MonoBeast, _beasts.Add). Client: SpawnBeast is blocked. Host: a SpawnBeastInner postfix sends the
    //     "pest" decision (subject "spawn": key, host game id, position, rotation, room NetId) and the client makes its pest with the
    //     same SpawnBeastInner and binds the key.
    //   * End. Every end goes through MonoBeastManager.DestroyBeast (:114): the shot (OnCursorSelectObject :215), the panic time-out
    //     (MonoBeastPanic.cs:34-36, timedOut) and a trap (MonoBeastHide.cs:67, no effect). Host: a DestroyBeast postfix sends "pest"
    //     subject "end" (key, game id, timedOut, effect, and for a shot the splat and the kill streak). Client: its own DestroyBeast
    //     is blocked outside our replay, so a local end WAITS FOR THE HOST: a timed-out pest keeps scampering and a trapped one stays
    //     hidden until the host's end arrives. Chosen over "let it end locally" because a client must not lose a pest the host still
    //     has (it could no longer shoot it) and the shot must name a pest that exists on both copies.
    //   * Shot. MonoBeastManager.OnCursorSelectObject (private, :194, subscribed to BuildEvents.OnCursorSelectObject; target
    //     _cursorBeast from OnCursorHighlight :182, gated by CursorDisabled :129). Client: never runs; a click on a pest is the request
    //     DlcAction op=pest (pest = key, eid = game id). Host: applies the shot directly (ShootPest: streak message, splat through
    //     RoomItemAlgorithms.SpawnItem :214, DestroyBeast(beast, false), _killStreak/_maxStreak, OnMonoBeastShot :222), so a client's
    //     kill counts toward the host's SubGoalShootMonoBeasts (_numShot, SubGoalShootMonoBeasts.cs:51) and, through
    //     LevelEventsIntermediary, the host's career goals. A kill pays no money or kudosh. Steam stats/achievements of the shot are
    //     left out for a client's kill (they would be the host player's). The end decision then removes the client's copy, puts the
    //     host's splat (local clutter, same definition and spot) and fires the client's OnMonoBeastShot so its own sub-goal counter
    //     and the shot sound follow. A client's missed click (nothing under the cursor) does not reset the shared streak.
    //   * Positions are NOT mirrored. MonoBeast.Update runs the state machine (MonoBeastControlState -> MonoBeastHide/MonoBeastPanic
    //     with GlobalRandomInstance hiding spots and random free tiles) and a random reaction (TriggerGlobalCharacterAction); its path
    //     differs per copy, but a pest lives a few seconds inside MaxScamperDistance of its room, a shot names it by key (not where it
    //     is), and the end is the host's. Mirroring would cost a frame stream for a cosmetic difference.
    //   * Keys: a separate NetIds map (Pests), not GameBridge.Ids: NetBinder.HostSync prunes Ids to the snapshot's rooms, items, staff
    //     and patients at every join. Pests that came with the host's save are found by the host's game id (LooseBind, src/Core).

    public sealed partial class GameBridge
    {
        internal const string PestDomain = "pest";
        internal readonly NetIds<MonoBeast> Pests = new NetIds<MonoBeast>();
        /// <summary>Client: pests whose local end is waiting for the host (logged once each).</summary>
        readonly HashSet<MonoBeast> _pestWaiting = new HashSet<MonoBeast>();
        /// <summary>Client: pests already asked for (one request per pest, 2 s).</summary>
        readonly Dictionary<int, float> _pestAsked = new Dictionary<int, float>();

        /// <summary>Host: the shot being applied (native click or a client's request), read by the DestroyBeast postfix.</summary>
        internal sealed class PestShot { public string Splat = ""; public Vector3 Pos; public float Rot; public int Streak; }
        internal static PestShot Shooting;
        internal static int ShotScope;

        static MonoBeastManager PestManager() { return Game.Level == null ? null : Game.Level.MonoBeastManager; }

        internal void PestReset()
        {
            Pests.NewEpoch(); _pestWaiting.Clear(); _pestAsked.Clear(); Shooting = null; ShotScope = 0;
        }

        MonoBeast FindPest(int key, int eid)
        {
            var m = PestManager(); if (m == null) return null;
            return LooseBind.Resolve(Pests, key, eid, m.Beasts, b => b.ID, Role != CoopRole.Host);
        }

        // ---- host --------------------------------------------------------------------------------------------------

        // pest/spawn: key, host game id, position, rotation, room NetId
        internal void EmitPestSpawn(MonoBeast b, Vector3 pos, float rot, Room room)
        {
            int key = Pests.Assign(b);
            SimGate.HostEmit(PestDomain, "spawn", new W().I(key).I(b.ID).V3(pos).F(rot).I(Nid(room)).ToArray());
        }

        // pest/end: key, host game id, timedOut, effect, shot; for a shot: splat definition, position, rotation, kill streak after it
        internal void EmitPestEnd(MonoBeast b, bool timedOut, bool effect)
        {
            int key = Pests.Assign(b);
            var w = new W().I(key).I(b.ID).B(timedOut).B(effect);
            PestShot s = ShotScope > 0 ? Shooting : null;
            w.B(s != null);
            if (s != null) w.S(s.Splat).V3(s.Pos).F(s.Rot).I(s.Streak);
            SimGate.HostEmit(PestDomain, "end", w.ToArray());
            Pests.Remove(b);
        }

        /// <summary>Host: a client shot a pest. Done here rather than through OnCursorSelectObject (that one reads this copy's cursor).</summary>
        bool ApplyPestShot(PlayerAction a, out string refuse)
        {
            refuse = null;
            if (Role != CoopRole.Host) return true;   // client replay: the host's "end" decision already did it
            var m = PestManager();
            if (m == null) { refuse = "no pests on this level"; return false; }
            MonoBeast b = FindPest(Inv.I(a.Get("pest")), Inv.I(a.Get("eid")));
            if (b == null || !m.Beasts.Contains(b)) { refuse = "that pest is gone"; return false; }
            ShootPest(m, b);
            return true;
        }

        /// <summary>Host, test bot (shoot-pest): the shot a client's request gets (ShootPest), so it is covered in a run.</summary>
        internal void BotShootPest(MonoBeastManager m, MonoBeast b) { ShootPest(m, b); }

        void ShootPest(MonoBeastManager m, MonoBeast b)
        {
            var cfg = Refl.Get(m, "_config") as MonoBeastManager.Config;
            int streak = (int)Refl.Get(m, "_killStreak");
            if (streak != 0)
                Game.Level.InWorldMessages.ShowMessage(ScriptLocalization.Misc.MonoBeast_KillStreak_CS.Replace("{[COUNT]}", streak.ToString()), b.Position + Vector3.up, 4f, InWorldMessages.MessageType.Info);
            RoomItemDefinition splat = null;
            if (cfg != null && cfg.Splats != null && cfg.Splats.Length > 0) { var si = cfg.Splats[UnityEngine.Random.Range(0, cfg.Splats.Length)]; splat = si == null ? null : si.Instance; }
            var shot = new PestShot { Splat = splat == null ? "" : Defs.Name(splat), Pos = b.Position, Rot = b.Rotation, Streak = streak + 1 };
            ShotScope++; Shooting = shot;
            try
            {
                if (splat != null) RoomItemAlgorithms.SpawnItem(splat, b.Position, 0f, b.Rotation, Game.Level, b.Room);
                m.DestroyBeast(b, false);
            }
            finally { ShotScope--; if (ShotScope == 0) Shooting = null; }
            Refl.Set(m, "_killStreak", streak + 1);
            if (streak + 1 > (int)Refl.Get(m, "_maxStreak")) Refl.Set(m, "_maxStreak", streak + 1);
            FireShot(m, streak + 1);
            Log.Write("BRIDGE pest: shot for a client (streak " + (streak + 1) + ")");
        }

        /// <summary>OnMonoBeastShot with the beast the game passes there: null (DestroyBeast has just cleared _cursorBeast).</summary>
        static void FireShot(MonoBeastManager m, int streak)
        {
            var h = m.OnMonoBeastShot;
            if (h == null) return;
            foreach (Delegate d in h.GetInvocationList())
            {
                try { ((Action<MonoBeast, int>)d)(null, streak); }
                catch (Exception ex) { Log.Error("OnMonoBeastShot", ex); }
            }
        }

        // ---- client --------------------------------------------------------------------------------------------------

        bool ApplyPestDecision(string subject, byte[] payload)
        {
            var m = PestManager();
            var r = new R(payload);
            int key = r.I(), eid = r.I();
            if (m == null) { Sim.Counters.Skipped(PestDomain); return true; }
            if (subject == "spawn")
            {
                Vector3 pos = r.V3(); float rot = r.F(); int roomId = r.I();
                MonoBeast had; if (Pests.TryGet(key, out had) && m.Beasts.Contains(had)) { Sim.Counters.Skipped(PestDomain); return true; }
                Room room = Find<Room>(roomId);
                if (room == null && Game.WorldState != null) room = Game.WorldState.GetRoomAtWorldCoord(pos, true, false);
                if (room == null) { Sim.Counters.Skipped(PestDomain); Log.Write("BRIDGE pest: spawn " + key + " has no room here"); return true; }
                int before = m.Beasts.Count;
                m.SpawnBeastInner(pos, rot, room);
                if (m.Beasts.Count > before) Pests.Bind(key, m.Beasts[m.Beasts.Count - 1]);
                Sim.Counters.Applied(PestDomain);
                return true;
            }
            if (subject != "end") return false;
            bool timedOut = r.B(), effect = r.B(), shot = r.B();
            string splat = ""; Vector3 spos = Vector3.zero; float srot = 0f; int streak = 0;
            if (shot) { splat = r.S(); spos = r.V3(); srot = r.F(); streak = r.I(); }
            MonoBeast b = FindPest(key, eid);
            if (b == null || !m.Beasts.Contains(b)) { Pests.Remove(key); Sim.Counters.Skipped(PestDomain); return true; }
            if (shot)
            {
                var def = splat == "" ? null : Defs.Find<RoomItemDefinition>(splat);
                Room room = b.Room;
                if (def != null && room != null) { try { RoomItemAlgorithms.SpawnItem(def, spos, 0f, srot, Game.Level, room); } catch (Exception ex) { Log.Error("pest splat", ex); } }
                if (streak > 1)
                    try { Game.Level.InWorldMessages.ShowMessage(ScriptLocalization.Misc.MonoBeast_KillStreak_CS.Replace("{[COUNT]}", (streak - 1).ToString()), b.Position + Vector3.up, 4f, InWorldMessages.MessageType.Info); } catch (Exception) { }
            }
            // the host's trap end has no effect; if this copy still shows the pest, let it puff rather than vanish
            if (!effect && b.Visible) { timedOut = true; effect = true; }
            _pestWaiting.Remove(b);
            m.DestroyBeast(b, timedOut, effect);
            Pests.Remove(b);
            if (shot)
            {
                Refl.Set(m, "_killStreak", streak);
                if (streak > (int)Refl.Get(m, "_maxStreak")) Refl.Set(m, "_maxStreak", streak);
                FireShot(m, streak);
            }
            Sim.Counters.Applied(PestDomain);
            return true;
        }

        /// <summary>Client: a click on a pest asks the host to shoot it (once per pest within 2 s); the game's own shot never runs here.</summary>
        internal void ClientShootPest(MonoBeastManager m)
        {
            if ((bool)Refl.Call(m, "CursorDisabled")) return;
            var b = Refl.Get(m, "_cursorBeast") as MonoBeast;
            if (b == null) return;
            int key = Pests.IdOf(b);
            int tag = key != 0 ? key : -b.ID;
            float now = Time.realtimeSinceStartup, at;
            if (_pestAsked.TryGetValue(tag, out at) && now - at < 2f) return;
            _pestAsked[tag] = now;
            if (_pestAsked.Count > 64) foreach (int k in _pestAsked.Where(kv => now - kv.Value >= 2f).Select(kv => kv.Key).ToList()) _pestAsked.Remove(k);
            // key 0: a pest that came with the host's save and has not been named yet; its game id is the host's
            Gate(ActionKind.DlcAction, Intercepts.Args("op", "pest", "pest", Inv.S(key), "eid", Inv.S(key != 0 ? 0 : b.ID)));
        }

        /// <summary>Client: a local end of a pest (time-out, trap) waits for the host's.</summary>
        internal void PestEndBlocked(MonoBeast b)
        {
            if (b == null || !_pestWaiting.Add(b)) return;
            SimGate.Blocked(PestDomain, "local end");
        }
    }

    // ---- patches -------------------------------------------------------------------------------------------------------

    /// <summary>The random spawn (the chance roll and the pest): the host's.</summary>
    [HarmonyPatch] static class Bridge_PestSpawn
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MonoBeastManager), "SpawnBeast"); }
        static bool Prefix()
        {
            if (!SimGate.ClientBlocks) return true;
            SimGate.Blocked(GameBridge.PestDomain, "spawn");
            return false;
        }
    }

    /// <summary>Host: every new pest (the random spawn and the debug console) is sent.</summary>
    [HarmonyPatch] static class Bridge_PestSpawnInner
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MonoBeastManager), "SpawnBeastInner"); }
        static void Postfix(MonoBeastManager __instance, Vector3 position, float rotation, Room room)
        {
            try
            {
                if (!SimGate.HostReports || GameBridge.Instance.Role != CoopRole.Host) return;
                var list = __instance.Beasts;
                if (list.Count > 0) GameBridge.Instance.EmitPestSpawn(list[list.Count - 1], position, rotation, room);
            }
            catch (Exception ex) { Log.Error("Bridge_PestSpawnInner", ex); }
        }
    }

    /// <summary>Every end of a pest. Client: only our replay of the host's end runs. Host: reported.</summary>
    [HarmonyPatch] static class Bridge_PestDestroy
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MonoBeastManager), "DestroyBeast"); }
        static bool Prefix(MonoBeastManager __instance, MonoBeast monoBeast, out bool __state)
        {
            __state = false;
            try
            {
                if (SimGate.ClientBlocks) { GameBridge.Instance.PestEndBlocked(monoBeast); return false; }
                __state = monoBeast != null && __instance.Beasts.Contains(monoBeast);   // a pest already gone is not reported twice
            }
            catch (Exception ex) { Log.Error("Bridge_PestDestroy", ex); }
            return true;
        }
        static void Postfix(MonoBeast monoBeast, bool timedOut, bool triggerEffect, bool __state)
        {
            try
            {
                if (__state && SimGate.HostReports && GameBridge.Instance.Role == CoopRole.Host) GameBridge.Instance.EmitPestEnd(monoBeast, timedOut, triggerEffect);
            }
            catch (Exception ex) { Log.Error("Bridge_PestDestroy post", ex); }
        }
    }

    /// <summary>The click. Client: a click on a pest becomes the DlcAction op=pest request; the game's own shot (and its miss, which
    /// resets the streak) never runs. Host: the native shot runs; the scope lets the DestroyBeast postfix send the splat and streak.</summary>
    [HarmonyPatch] static class Bridge_PestClick
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MonoBeastManager), "OnCursorSelectObject"); }
        static bool Prefix(MonoBeastManager __instance, out bool __state)
        {
            __state = false;
            try
            {
                var b = GameBridge.Instance;
                if (b == null || !GameBridge.Active || !b.InLevel) return true;
                if (b.Role == CoopRole.Client) { b.ClientShootPest(__instance); return false; }
                // host: what the original is about to do (CursorDisabled, _cursorBeast, _killStreak)
                var beast = Refl.Get(__instance, "_cursorBeast") as MonoBeast;
                if (beast == null || (bool)Refl.Call(__instance, "CursorDisabled")) return true;
                GameBridge.Shooting = new GameBridge.PestShot { Pos = beast.Position, Rot = beast.Rotation, Streak = (int)Refl.Get(__instance, "_killStreak") + 1 };
                GameBridge.ShotScope++; __state = true;
            }
            catch (Exception ex) { Log.Error("Bridge_PestClick", ex); }
            return true;
        }
        static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) { GameBridge.ShotScope--; if (GameBridge.ShotScope <= 0) { GameBridge.ShotScope = 0; GameBridge.Shooting = null; } }
            return __exception;
        }
    }

    /// <summary>Host, inside the native shot: the splat the game picked (definition, spot, rotation).</summary>
    [HarmonyPatch] static class Bridge_PestSplat
    {
        static MethodBase TargetMethod() { return P.Find(typeof(RoomItemAlgorithms), "SpawnItem"); }
        static void Prefix(RoomItemDefinition definition, Vector3 position, float rotation)
        {
            var s = GameBridge.ShotScope > 0 ? GameBridge.Shooting : null;
            if (s == null || s.Splat != "") return;
            try { s.Splat = Defs.Name(definition); s.Pos = position; s.Rot = rotation; }
            catch (Exception) { }
        }
    }
}
