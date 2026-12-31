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
    /// <summary>The other players in the museum: name and pointer, pings, and a name at the screen edge towards whoever is off screen,
    /// the rooms others are editing, and this player's requests the host has not answered yet.
    /// Draws only. This build of Unity cannot turn pictures, so the edge arrows are the characters &lt; &gt; ^ v.</summary>
    public static class Overlay
    {
        /// <summary>The other players as last reported (MuseumBridge.ShowCursors).</summary>
        public static IList<PlayerInfo> Players { set { Arrived(value); } }

        /// <summary>One other player, with its texts made once per arrival instead of once per drawn frame.</summary>
        sealed class Other { public int Index; public bool HasSpot; public string Label = "", Name = ""; public string RawName, Held, Doing; }
        static readonly List<Other> _others = new List<Other>();
        static readonly CursorSmoother Smooth = new CursorSmoother();
        static readonly EditSigns Editing = new EditSigns(WorldSpots.Room);
        static readonly RequestMarks Waiting = new RequestMarks(WorldSpots.Request, a => RequestMarks.Name(LocalView.Noun(a), OpTable.Label(a) ?? CoopText.Label(a)), OpTable.IsBackground);

        static void Arrived(IList<PlayerInfo> list)
        {
            var b = MuseumBridge.Instance; int me = b == null ? -1 : b.LocalPlayer;
            Editing.Set(list, me);
            if (list == null) { _others.Clear(); Smooth.Clear(); return; }
            for (int i = _others.Count - 1; i >= 0; i--)
            {
                bool here = false;
                foreach (var p in list) if (p.Index == _others[i].Index) { here = true; break; }
                if (!here) { Smooth.Forget(_others[i].Index); _others.RemoveAt(i); }
            }
            double now = Runner.Now;
            foreach (var p in list)
            {
                if (p.Index == me) continue;
                Other o = null;
                foreach (var q in _others) if (q.Index == p.Index) { o = q; break; }
                if (o == null) _others.Add(o = new Other { Index = p.Index });
                o.HasSpot = PresenceText.HasSpot(p);
                if (o.HasSpot) Smooth.Report(p.Index, p.CursorX, p.CursorY, p.CursorZ, now); else Smooth.Forget(p.Index);
                string doing = PresenceText.Shown(p);
                if (o.RawName != null && o.RawName == p.Name && o.Held == p.Held && o.Doing == doing) continue;
                o.RawName = p.Name ?? ""; o.Held = p.Held; o.Doing = doing;
                o.Name = CoopText.NoMarkup(string.IsNullOrEmpty(p.Name) ? "Player " + (p.Index + 1) : p.Name);
                o.Label = CoopText.NoMarkup(PresenceText.CursorLabel(p));
            }
        }

        /// <summary>The host refused a request of this player (CoopSession.ActionRefused).</summary>
        public static void Refused(CoopSession s, PlayerAction a, string reason)
        {
            try { Waiting.Refused(s, a, reason, Runner.Now); } catch (Exception ex) { if (_errors++ == 0) CoopPlugin.Error("coop overlay", ex); }
        }

        static readonly List<EdgePoint> _placed = new List<EdgePoint>();
        static readonly HashSet<int> _pinging = new HashSet<int>();
        static int _errors;
        /// <summary>A new session: earlier trouble (a level going away under it) does not keep the overlay off.</summary>
        public static void ResetSession() { Players = null; _errors = 0; }
        /// <summary>For the test bot: most signs seen at once since the start.</summary>
        public static int MostWaiting, MostEditing;
        public static int Errors { get { return _errors; } }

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
            Waiting.Update(s, now); if (Waiting.Count > MostWaiting) MostWaiting = Waiting.Count;
            for (int i = 0; i < Waiting.Count; i++) RequestMarker(cam, scale, Waiting[i]);
            if (Waiting.Line.Length > 0)
                Skin.Shadow(new Rect(Screen.width / scale / 2f - 200f, Screen.height / scale - (s.Sync == SyncLevel.Ok ? 70f : 98f), 400f, 22f), Waiting.Line, Skin.Dim, 1);
            if (pings.Count > 0) foreach (var pm in pings.Active(now))
            {
                float left = (float)(PingBoard.Life - (now - pm.Born)), a = Math.Max(0f, Math.Min(1f, left));
                string name = pm.Label;
                Vector3 p = cam.WorldToScreenPoint(new Vector3(pm.X, pm.Y, pm.Z));
                if (p.z > 0f) Ring(p.x / scale, (Screen.height - p.y) / scale, (float)(now - pm.Born), pm.From, name, a);
                if (pm.From != s.LocalIndex && Edge(scale, p, pm.From, name, a)) _pinging.Add(pm.From);   // no arrow back to our own ping
            }
            if (!cursors) return;
            Editing.Update(now); if (Editing.Count > MostEditing) MostEditing = Editing.Count;
            for (int i = 0; i < Editing.Count; i++) EditMarker(cam, scale, Editing[i]);
            foreach (var pl in _others)
            {
                float cx, cy, cz;
                if (!pl.HasSpot || pl.Index == s.LocalIndex || !Smooth.TryGet(pl.Index, now, out cx, out cy, out cz)) continue;
                Vector3 p = cam.WorldToScreenPoint(new Vector3(cx, cy, cz));
                if (p.z > 0f)
                {
                    float x = p.x / scale, y = (Screen.height - p.y) / scale;
                    Skin.Fill(new Rect(x - 5f, y - 5f, 10f, 10f), Skin.Player(pl.Index, 0.95f));
                    Skin.Shadow(new Rect(x + 10f, y - 10f, 320f, 20f), pl.Label, Skin.White);
                }
                if (!_pinging.Contains(pl.Index)) Edge(scale, p, pl.Index, pl.Name, 0.9f);
            }
        }

        /// <summary>A small hollow square at the spot and what it waits for beside it.</summary>
        static void RequestMarker(Camera cam, float scale, RequestMark m)
        {
            Vector3 p = cam.WorldToScreenPoint(new Vector3(m.X, m.Y, m.Z));
            if (p.z <= 0f) return;
            float x = p.x / scale, y = (Screen.height - p.y) / scale;
            Color c = m.Refused ? Skin.Bad : Skin.Warn;
            Skin.Fill(new Rect(x - 7f, y - 7f, 14f, 2f), c); Skin.Fill(new Rect(x - 7f, y + 5f, 14f, 2f), c);
            Skin.Fill(new Rect(x - 7f, y - 5f, 2f, 10f), c); Skin.Fill(new Rect(x + 5f, y - 5f, 2f, 10f), c);
            Skin.Shadow(new Rect(x + 12f, y - 10f, 420f, 20f), m.Label, c);
        }

        /// <summary>"Alice is editing" over the middle of the room, in that player's colour.</summary>
        static void EditMarker(Camera cam, float scale, EditSign e)
        {
            if (!e.HasSpot) return;
            Vector3 p = cam.WorldToScreenPoint(new Vector3(e.X, e.Y, e.Z));
            if (p.z <= 0f) return;
            float w = e.Text.Length * Skin.CharWidth + 16f, x = p.x / scale - w / 2f, y = (Screen.height - p.y) / scale - 11f + 26f * e.Row;
            Color c = Skin.Player(e.Player, 1f);
            Skin.Fill(new Rect(x, y, w, 22f), new Color(0f, 0f, 0f, 0.6f)); Skin.Fill(new Rect(x, y + 20f, w, 2f), c);
            Skin.Shadow(new Rect(x, y + 1f, w, 20f), e.Text, c, 1);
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
