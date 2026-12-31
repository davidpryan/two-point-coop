using System;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Bridge;
using TwoPointCoop.Mod.Net;
using UnityEngine;

namespace TwoPointCoop.Mod
{
    /// <summary>The client's session banner (docs/LIFECYCLE.md): while the host changes level or saves ("The host is changing level.
    /// Paused until it is back."), and while the link to the host is gone with the host's hospital still on screen. Whenever a client
    /// is in the host's hospital or map there is a "Return to the main menu" button: the host may never come back (it quit, crashed,
    /// or its link died), and leaving never saves the host's data. IMGUI, drawn from CoopUi.OnGUI; never throws.</summary>
    internal static class LifecycleUi
    {
        static int _errors;
        static string _lastText;
        static GUIStyle _style;   // built once (OnGUI runs several times a frame; a new style each call was garbage every frame)

        static int _shownFrame = -10;
        /// <summary>The banner is on the screen (this frame or the last one).</summary>
        public static bool Showing { get { return Time.frameCount - _shownFrame <= 1; } }

        public static void Draw(float w)
        {
            try
            {
                var b = GameBridge.Instance; if (b == null) return;
                var ctl = Settings.Ctl;
                if (ctl.Mode != CoopMode.Join || !b.HostDataLoaded) return;
                var app = Game.App; if (app == null || app.IsLoading) return;
                var s = CoopRunner.Session;
                bool connected = s != null && s.State == ClientState.Active;
                string text = GameBridge.LifecycleBanner;
                if (connected && string.IsNullOrEmpty(text)) text = FrozenText();
                if (connected && text != _lastText) { _lastText = text; if (!string.IsNullOrEmpty(text)) Bot.MessageLog.Add("banner", text); }   // not the reconnect countdown
                if (!connected) text = CoopRunner.Phase;
                if (string.IsNullOrEmpty(text)) return;
                bool loading = s != null && s.State == ClientState.Loading;   // a resync: connected, and a fresh copy is on its way
                if (!connected && !loading) text = "Not connected to the host. This hospital is paused and nothing here is saved.  " + text;
                float scale = Mathf.Clamp(Screen.height / 1080f, 1f, 2.5f);
                float h = Screen.height / scale;
                float bw = Mathf.Min(720f, w - 20f), bh = 64f;
                var r = new Rect((w - bw) / 2f, h - bh - 14f, bw, bh);
                _shownFrame = Time.frameCount;
                UiInput.AddRect(r, scale);   // the banner's button: its click is not a click on the hospital below
                var old = GUI.color;
                GUI.color = new Color(0f, 0f, 0f, 0.8f);
                GUI.DrawTexture(r, Texture2D.whiteTexture);
                GUI.color = connected ? new Color(1f, 0.9f, 0.45f) : new Color(1f, 0.6f, 0.5f);
                if (_style == null) _style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, wordWrap = true };
                var style = _style;
                // the session is over for good (no retry pending): the player may also take the hospital over as their own save
                bool offerSolo = !connected && ctl.Stopped && b.CanKeepSolo;
                float buttons = offerSolo ? 340f : 170f;
                GUI.Label(new Rect(r.x + 10f, r.y + 4f, r.width - buttons - 20f, r.height - 8f), text, style);
                GUI.color = old;
                if (offerSolo && GUI.Button(new Rect(r.xMax - 340f, r.y + 16f, 160f, 32f), "Keep playing solo")) KeepSolo(b, ctl);
                if (GUI.Button(new Rect(r.xMax - 170f, r.y + 16f, 160f, 32f), "Return to the main menu")) ctl.Leave();
            }
            catch (Exception ex) { if (_errors++ < 3) Log.Error("lifecycle ui", ex); }
        }

        /// <summary>The host's game is held by a message or menu (HostState "frozen"), so this one is too: say why, after 2 s so a
        /// popup the host closes at once doesn't flash a banner.</summary>
        static string FrozenText()
        {
            if (!GameBridge.HostFrozen || Time.realtimeSinceStartup - GameBridge.HostFrozenSince < 2f) return null;
            string why = GameBridge.HostFrozenWhy;
            return string.IsNullOrEmpty(why)
                ? "Paused while the host has a menu or the map open."
                : "Paused until the host answers \"" + why + "\".";
        }

        /// <summary>"Keep playing solo": save the host's hospital as this player's own (GameBridge.KeepPlayingSolo), then leave co-op
        /// (the hospital is no longer the host's data, so leaving keeps it loaded instead of quitting to the menu).</summary>
        internal static string KeepSolo(GameBridge b, CoopController ctl)
        {
            string why = b.KeepPlayingSolo();
            if (why != null) { CoopUi.Toast("Couldn't keep this hospital: " + why, ToastKind.Error); return why; }
            ctl.Leave();
            CoopUi.Toast("This hospital is now your own solo game, saved", ToastKind.Good);
            return null;
        }
    }
}
