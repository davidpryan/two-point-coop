extern alias unitycore;
using System;
using System.Collections.Generic;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using TwoPointCoop.Shared;
using UnityEngine;
using Color = unitycore::UnityEngine.Color;
using Matrix4x4 = unitycore::UnityEngine.Matrix4x4;
using Rect = unitycore::UnityEngine.Rect;
using Screen = unitycore::UnityEngine.Screen;
using Vector3 = unitycore::UnityEngine.Vector3;
using CoopPlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;

namespace TpmCoop.Ui
{
    /// <summary>
    /// The player-facing co-op UI, ported from Hospital's CoopUi (0.6.0): a window (F8, plus a button at the main menu) to host,
    /// join and leave and see who is in the game with their ping; a status line while co-op runs; toasts.
    ///
    /// IL2CPP specifics: drawn from UiHost's borrowed OnGUI, with the IMGUI calls this build kept (GUI.Box / Label / TextField /
    /// Button(Rect, GUIContent, GUIStyle)); no GUI.Window or GUILayout.Window (they take a managed delegate, and delegate
    /// conversion needs ClassInjector), so the window is a fixed box laid out by hand. What the window shows and what a click or
    /// a hotkey does lives in the shared CoopWindowModel (src/Shared, tested in the cloud); this class only draws its rows and
    /// forwards clicks and text.
    /// Never throws into the game.
    /// </summary>
    public static class CoopUi
    {
        static CoopWindowModel _model;
        static int _errors;
        static float _h = 300;
        const float W = 440, Line = 24, Pad = 10;

        /// <summary>The shared window model (rows, clicks, hotkeys, toasts), made on first use.</summary>
        public static CoopWindowModel Model
        {
            get
            {
                if (_model == null)
                {
                    var cfg = (CoopCfgBase)CoopCfg.Current ?? new CoopCfg();
                    _model = new CoopWindowModel(cfg, CoopCfg.Ctl, () => InLevel, () => Runner.Phase, () => Runner.Session, () => Runner.Now, GameWords.Museum)
                    {
                        Steam = Runner.Steam,
                        SteamHost = () => Runner.SteamTransport,
                    };
                }
                _model.KeyName = Hotkeys.KeyName;
                return _model;
            }
        }

        public static void ToggleWindow() { Model.Open = !Model.Open; }

        /// <summary>Shows a notice for a few seconds (and, when the window cannot draw, as a game in-world message).</summary>
        public static void Toast(string text, ToastKind kind)
        {
            try
            {
                Model.Toast(text, kind);
                if (UiHost.Dead) GameToast.Show(text);
            }
            catch (Exception) { }
        }

        /// <summary>Per frame from Runner.Tick: hotkeys and the window host.</summary>
        public static void Tick()
        {
            try { Hotkeys.Tick(); } catch (Exception ex) { if (_errors++ < 3) CoopPlugin.Error("hotkeys", ex); }
            var cfg = CoopCfg.Current;
            if (cfg != null && cfg.Ui && GameApp.Instance != null) UiHost.Ensure();
        }

        static bool InLevel { get { var b = MuseumBridge.Instance; return b != null && b.InLevel; } }

        static GUIStyle _label, _button, _box;
        static void Styles()
        {
            if (_label != null) return;
            var skin = GUI.skin;
            _label = skin.label; _button = skin.button; _box = skin.box;
        }

        static bool Button(Rect r, string text) { return GUI.Button(r, new GUIContent(text), _button); }

        /// <summary>From UiHost's OnGUI prefix.</summary>
        public static void Draw()
        {
            try
            {
                var m = Model;
                Styles();
                float scale = Math.Max(1f, Math.Min(2.5f, Screen.height / 1080f));
                Matrix4x4 old = GUI.matrix;
                GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
                try
                {
                    float sw = Screen.width / scale, sh = Screen.height / scale;
                    string menu = m.MenuButton, status = m.StatusLine;
                    if (m.Open) DrawWindow(m, 40, 60);
                    else if (menu != null) { if (Button(new Rect(sw - 160, 10, 150, 30), menu)) m.Open = true; }
                    else if (status != null) GUI.Label(new Rect(10, sh - 28, 700, 24), status);
                    DrawToasts(m, sw);
                }
                finally { GUI.matrix = old; }
            }
            catch (Exception ex) { if (_errors++ < 5) CoopPlugin.Error("coop ui", ex); }
        }

        static void DrawToasts(CoopWindowModel m, float sw)
        {
            float y = 14;
            Color old = GUI.color;
            foreach (var t in m.VisibleToasts())
            {
                GUI.color = t.Kind == ToastKind.Good ? new Color(0.55f, 1f, 0.6f, t.Alpha) : t.Kind == ToastKind.Warn ? new Color(1f, 0.9f, 0.45f, t.Alpha)
                          : t.Kind == ToastKind.Error ? new Color(1f, 0.55f, 0.5f, t.Alpha) : new Color(1f, 1f, 1f, t.Alpha);
                float bw = Math.Min(620f, 40f + t.Text.Length * 7.5f);
                GUI.Box(new Rect((sw - bw) / 2f, y, bw, 28f), t.Text);
                y += 32f;
            }
            GUI.color = old;
        }

        /// <summary>The model's rows, top to bottom (same layout as Campus's src/Game/CoopWindow.cs).</summary>
        static void DrawWindow(CoopWindowModel m, float x, float y0)
        {
            List<UiRow> rows = m.Rows();
            float lx = x + Pad, w = W - 2 * Pad, y = y0 + 26;
            GUI.Box(new Rect(x, y0, W, _h), rows.Count > 0 ? rows[0].Text : "");
            string click = null;
            float lastY = y;
            for (int i = 1; i < rows.Count; i++)
            {
                var r = rows[i];
                bool inlineNext = i + 1 < rows.Count && rows[i + 1].Inline;
                switch (r.Kind)
                {
                    case UiRowKind.Title:
                        GUI.Label(new Rect(lx, y + 4, w, Line), r.Text);
                        lastY = y; y += Line + 6;
                        break;
                    case UiRowKind.Label:
                    case UiRowKind.Error:
                    {
                        float hgt = r.Text.Length > 60 ? Line * 2 : Line;
                        Color c = GUI.color;
                        if (r.Kind == UiRowKind.Error) GUI.color = new Color(1f, 0.55f, 0.5f, 1f);
                        GUI.Label(new Rect(lx, y, w, hgt), r.Text);
                        GUI.color = c;
                        lastY = y; y += hgt + 2;
                        break;
                    }
                    case UiRowKind.Field:
                    {
                        float fw = inlineNext ? (r.Id == "port" ? 70 : w - 95 - 140) : w - 95;
                        GUI.Label(new Rect(lx, y, 90, Line), r.Text);
                        m.Set(r.Id, GUI.TextField(new Rect(lx + 95, y, fw, Line - 2), m.Get(r.Id)));
                        lastY = y; y += Line + 4;
                        break;
                    }
                    case UiRowKind.Button:
                        if (r.Inline)
                        {
                            float bx = lx + 95 + (r.Id == "host" ? 80 : w - 95 - 135);
                            if (Button(new Rect(bx, lastY, lx + w - bx, Line), r.Text)) click = r.Id;
                        }
                        else
                        {
                            if (Button(new Rect(lx, y, Math.Max(170f, Math.Min(w, 30f + r.Text.Length * 7.5f)), Line + 2), r.Text)) click = r.Id;
                            lastY = y; y += Line + 8;
                        }
                        break;
                    case UiRowKind.Player:
                    {
                        var pc = CoopText.PlayerColor(r.Player);
                        Color c = GUI.color;
                        GUI.color = new Color(pc[0], pc[1], pc[2], 1f);
                        GUI.Label(new Rect(lx + 10, y, w - 10, Line), r.Text);
                        GUI.color = c;
                        lastY = y; y += Line;
                        break;
                    }
                }
            }
            _h = y - y0 + Pad;
            if (click != null) m.Click(click);
        }
    }
}
