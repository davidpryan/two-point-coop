extern alias unitycore;
using System;
using System.Collections.Generic;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using Camera = unitycore::UnityEngine.Camera;
using Color = unitycore::UnityEngine.Color;
using PlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;
using Rect = unitycore::UnityEngine.Rect;
using Screen = unitycore::UnityEngine.Screen;
using Vector3 = unitycore::UnityEngine.Vector3;

namespace TpmCoop.Ui
{
    /// <summary>The other players in the museum: name and pointer, pings, and a name at the screen edge towards whoever is off screen.
    /// Draws only. This build of Unity cannot turn pictures, so the edge arrows are the characters &lt; &gt; ^ v.</summary>
    public static class Overlay
    {
        /// <summary>The other players as last reported (MuseumBridge.ShowCursors).</summary>
        public static IList<PlayerInfo> Players;
        static readonly List<EdgePoint> _placed = new List<EdgePoint>();
        static readonly HashSet<int> _pinging = new HashSet<int>();
        static int _errors;

        public static void Draw(float scale, CoopSession s, PingBoard pings, bool cursors)
        {
            if (_errors > 3) return;   // no camera access in this game version: the window goes on without it
            try { DrawCore(scale, s, pings, cursors); }
            catch (Exception ex) { if (_errors++ == 0) CoopPlugin.Error("coop overlay", ex); }
        }

        static void DrawCore(float scale, CoopSession s, PingBoard pings, bool cursors)
        {
            var app = GameApp.Instance;
            Camera cam = app == null ? null : app.MainCamera;
            if (cam == null) return;
            double now = Runner.Now;
            _placed.Clear(); _pinging.Clear();
            foreach (var pm in pings.Active(now))
            {
                float left = (float)(PingBoard.Life - (now - pm.Born)), a = Math.Max(0f, Math.Min(1f, left));
                string name = CoopText.NoMarkup(pm.Name) + ": ping";
                Vector3 p = cam.WorldToScreenPoint(new Vector3(pm.X, pm.Y, pm.Z));
                if (p.z > 0f) Ring(p.x / scale, (Screen.height - p.y) / scale, (float)(now - pm.Born), pm.From, name, a);
                if (pm.From != s.LocalIndex && Edge(scale, p, pm.From, name, a)) _pinging.Add(pm.From);   // no arrow back to our own ping
            }
            var list = Players;
            if (!cursors || list == null) return;
            foreach (var pl in list)
            {
                if (pl.Index == s.LocalIndex || !PresenceText.HasSpot(pl)) continue;
                Vector3 p = cam.WorldToScreenPoint(new Vector3(pl.CursorX, pl.CursorY, pl.CursorZ));
                if (p.z > 0f)
                {
                    float x = p.x / scale, y = (Screen.height - p.y) / scale;
                    Skin.Fill(new Rect(x - 5f, y - 5f, 10f, 10f), Skin.Player(pl.Index, 0.95f));
                    Skin.Shadow(new Rect(x + 10f, y - 10f, 320f, 20f), CoopText.NoMarkup(PresenceText.CursorLabel(pl)), Skin.White);
                }
                if (!_pinging.Contains(pl.Index)) Edge(scale, p, pl.Index, CoopText.NoMarkup(string.IsNullOrEmpty(pl.Name) ? "Player " + (pl.Index + 1) : pl.Name), 0.9f);
            }
        }

        static void Ring(float x, float y, float age, int player, string label, float a)
        {
            float r = 10f + 26f * Math.Max(0f, 1f - age * 3f);   // closes onto the spot in the first third of a second
            Color c = Skin.Player(player, a);
            Skin.Fill(new Rect(x - r, y - r, 2f * r, 3f), c); Skin.Fill(new Rect(x - r, y + r - 3f, 2f * r, 3f), c);
            Skin.Fill(new Rect(x - r, y - r, 3f, 2f * r), c); Skin.Fill(new Rect(x + r - 3f, y - r, 3f, 2f * r), c);
            Skin.Fill(new Rect(x - 3f, y - 3f, 6f, 6f), c);
            Skin.Shadow(new Rect(x + r + 4f, y - 10f, 260f, 20f), label, new Color(1f, 1f, 1f, a));
        }

        /// <summary>The name at the screen edge towards a spot that is off screen. False when the spot is on screen.</summary>
        static bool Edge(float scale, Vector3 at, int player, string name, float a)
        {
            float w = Screen.width / scale, h = Screen.height / scale;
            var p = EdgeArrows.Place(at.x / scale, at.y / scale, at.z, w, h, 30f);
            if (!p.Valid || p.OnScreen) return false;
            p = EdgeArrows.Spread(p, _placed, h, 160f, 22f);
            float y = h - p.Y - 10f, tw = name.Length * Skin.CharWidth + 24f;
            string arrow = p.Angle > -45f && p.Angle <= 45f ? ">" : p.Angle > 45f && p.Angle <= 135f ? "^" : p.Angle > -135f && p.Angle <= -45f ? "v" : "<";
            bool right = p.X > w / 2f;
            float x = right ? Math.Min(w - 6f - tw, p.X + 14f - tw) : Math.Max(6f, p.X - 14f);
            Skin.Fill(new Rect(x - 4f, y - 2f, tw + 8f, 22f), new Color(0f, 0f, 0f, 0.55f * a));
            Skin.Shadow(new Rect(x, y, tw, 20f), right ? name + "  " + arrow : arrow + "  " + name, Skin.Player(player, a), right ? 2 : 0);
            return true;
        }
    }
}
