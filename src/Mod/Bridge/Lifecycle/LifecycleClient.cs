using System;
using TH20;
using TwoPointCoop.Core.Coop;
using UnityEngine;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Bridge
{
    // Client side of the session lifecycle: what this copy does while the host is away from its level or saving.
    public sealed partial class GameBridge
    {
        /// <summary>Client: the clock is held (Time.timeScale 0) because the host is saving or has left its level. Read by
        /// Life_UpdateTimeScale; cleared when the host is back, a new snapshot starts, the session ends, or a safety timeout.</summary>
        internal static bool LifecycleHold;
        static float _holdUntil;
        /// <summary>What the on-screen banner says about the session right now (null = nothing).</summary>
        public static string LifecycleBanner { get; private set; }

        /// <summary>The session's HostLifecycle event: "away" (text = why), "back", "busy", "idle", "reload".</summary>
        public void OnHostLifecycle(string kind, string text)
        {
            try
            {
                if (Role != CoopRole.Client) return;
                if (kind == "away" || kind == "reload") ClearHostFrozen("the host " + (kind == "away" ? "left its level" : "loads a new level"));   // S23-R3
                switch (kind)
                {
                    case "away":
                        SetHold(true, 0f);
                        PauseForHost();
                        LifecycleBanner = (string.IsNullOrEmpty(text) ? "The host is changing level" : char.ToUpperInvariant(text[0]) + text.Substring(1)) + ". Paused until it is back.";
                        break;
                    case "back": SetHold(false, 0f); LifecycleBanner = null; break;
                    case "busy": if (!LifecycleHold) { SetHold(true, Time.realtimeSinceStartup + 20f); LifecycleBanner = "The host is saving..."; } break;
                    case "idle": if (LifecycleBanner == "The host is saving...") { SetHold(false, 0f); LifecycleBanner = null; } break;
                    case "reload": SetHold(false, 0f); LifecycleBanner = "Loading the host's new level..."; break;
                }
            }
            catch (Exception ex) { Log.Error("OnHostLifecycle", ex); }
        }

        static void SetHold(bool on, float until)
        {
            LifecycleHold = on; _holdUntil = until;
            try { var gt = Game.GameTime; if (gt != null) Refl.Call(gt, "UpdateTimeScale"); } catch (Exception) { }
        }

        /// <summary>The user pause, as EndSession does it: under the apply flag, so it is not a SetPause request.</summary>
        static void PauseForHost()
        {
            ApplyDepth++;
            try { var gt = Game.GameTime; if (gt != null && !gt.IsPausedByUser) gt.IsPausedByUser = true; }
            catch (Exception ex) { Log.Error("PauseForHost", ex); }
            finally { ApplyDepth--; }
        }

        /// <summary>Once per frame: the "away" banner goes with the level load, a busy hold expires on its own (a host that
        /// stalled and never said it was done must not freeze this copy for good).</summary>
        internal void LifecycleClientTick()
        {
            if (LifecycleHold && _holdUntil > 0f && Time.realtimeSinceStartup > _holdUntil)
            {
                SetHold(false, 0f);
                if (LifecycleBanner == "The host is saving...") LifecycleBanner = null;
            }
            if (LifecycleBanner != null && Role != CoopRole.Client && !HostDataLoaded) LifecycleBanner = null;
        }

        /// <summary>EndSession: nothing of the lifecycle hold survives the session.</summary>
        void ClearLifecycle()
        {
            LifecycleBanner = null;
            if (LifecycleHold) SetHold(false, 0f);
            _watchOn = false; _hostAway = false; _saving = false; _tokenLevel = null;
            _assetMiss.Clear();   // CareerMirror: assets that were missing may be loaded by the next session
        }
    }

    /// <summary>The client's clock stays at 0 while the lifecycle hold is set (host saving, host away from its level).</summary>
    [HarmonyLib.HarmonyPatch] static class Life_UpdateTimeScale
    {
        static System.Reflection.MethodBase TargetMethod() { return TwoPointCoop.Mod.Probes.P.Find(typeof(GameTime), "UpdateTimeScale"); }
        static void Postfix() { if (GameBridge.IsClient && GameBridge.LifecycleHold) Time.timeScale = 0f; }
    }
}
