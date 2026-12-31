using System;
using System.Collections.Generic;
using TwoPointCoop.Core.Coop;
using UnityEngine;

namespace TwoPointCoop.Mod
{
    /// <summary>IMGUI overlay: a coloured marker with the player's name at each other player's cursor (world space).</summary>
    public class Overlay : MonoBehaviour
    {
        static Vector3? _remote;
        static string _remoteLabel = "partner";

        /// <summary>Sets the partner's cursor (world position). Pass null to hide it.</summary>
        public static void SetRemoteCursor(Vector3 world, string label = "partner") { _remote = world; _remoteLabel = label; }
        public static void ClearRemoteCursor() { _remote = null; }

        // Several remote players (the co-op bridge): one marker per player index, each with its name label.
        sealed class Remote { public Vector3 World; public string Label, Name; public bool HasSpot; }
        static readonly Dictionary<int, Remote> _remotes = new Dictionary<int, Remote>();
        /// <summary>label: at the cursor (name and what it holds or does); name: at the screen edge while the cursor is off screen.</summary>
        public static void SetRemoteCursor(int player, Vector3 world, string label, string name, bool hasSpot)
        {
            Remote r;
            if (!_remotes.TryGetValue(player, out r)) _remotes[player] = r = new Remote();
            r.World = world; r.Label = label; r.Name = name; r.HasSpot = hasSpot;
        }
        public static void RetainRemoteCursors(ICollection<int> players)
        {
            var gone = new List<int>();
            foreach (int k in _remotes.Keys) if (!players.Contains(k)) gone.Add(k);
            foreach (int k in gone) _remotes.Remove(k);
        }

        // this player's own activity (sent with the cursor): input every frame, the game's state twice a second, only in a session
        void Update()
        {
            try
            {
                if (Net.CoopRunner.Session == null) { if (_ticking) { _ticking = false; Bridge.LocalActivity.Reset(); } return; }
                _ticking = true;
                Bridge.LocalActivity.Tick();
            }
            catch (Exception) { }
        }
        bool _ticking;

        void OnGUI()
        {
            // Only labels and textures, no controls: nothing to do on Layout or input events, which OnGUI also gets
            // (two or more calls a frame). Drawing once per frame, on Repaint, looks the same.
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            try
            {
                Camera cam = Camera.main;
                if (cam == null) return;
                var cursor = Game.CursorManager;
                if (cursor != null && Settings.ShowOwnCursor) Marker(cam, cursor.WorldPosition, new Color(0.2f, 1f, 0.3f, 0.9f), "me (own_cursor=1)");
                double now = Time.realtimeSinceStartup;
                var pings = CoopUi.Pings.Active(now);
                _placed.Clear(); _pinging.Clear();
                var ses = Net.CoopRunner.Session;
                int me = ses == null ? -1 : ses.LocalIndex;
                foreach (var pm in pings)
                {
                    PingMarker(cam, pm, now);
                    if (pm.From == me) continue;   // no arrow back to our own ping
                    float left = (float)(PingBoard.Life - (now - pm.Born));
                    if (EdgeArrow(cam, new Vector3(pm.X, pm.Y, pm.Z), pm.From, pm.Name + ": ping", Mathf.Clamp01(left), 1.5f)) _pinging.Add(pm.From);
                }
                if (Settings.ShowCursors)
                    foreach (var kv in _remotes)
                    {
                        if (!kv.Value.HasSpot) continue;   // not heard from yet
                        float[] pc = CoopText.PlayerColor(kv.Key);   // same colour per player on every copy
                        Marker(cam, kv.Value.World, new Color(pc[0], pc[1], pc[2], 0.95f), kv.Value.Label);
                        if (!_pinging.Contains(kv.Key)) EdgeArrow(cam, kv.Value.World, kv.Key, kv.Value.Name, 0.85f, 1f);   // its ping arrow points the same way
                    }
                if (_remote.HasValue) Marker(cam, _remote.Value, new Color(1f, 0.3f, 0.3f, 0.95f), _remoteLabel);
            }
            catch (Exception) { }
        }

        static readonly List<EdgePoint> _placed = new List<EdgePoint>();
        static readonly HashSet<int> _pinging = new HashSet<int>();
        static Texture2D _arrow; static GUIStyle _edgeStyle;

        /// <summary>A small arrow at the screen edge towards a spot that is off screen or behind the camera, with the player's name beside
        /// it. False when the spot is on screen (its own marker shows it).</summary>
        static bool EdgeArrow(Camera cam, Vector3 world, int player, string name, float alpha, float size)
        {
            Vector3 s = cam.WorldToScreenPoint(world);
            var p = EdgeArrows.Place(s.x, s.y, s.z, Screen.width, Screen.height, 34f);
            if (!p.Valid || p.OnScreen) return false;
            p = EdgeArrows.Spread(p, _placed, Screen.height, 160f, 24f);
            if (_arrow == null) _arrow = MakeArrow();
            if (_edgeStyle == null) _edgeStyle = new GUIStyle(GUI.skin.label) { wordWrap = false, richText = false };   // another player's name: never markup
            float[] pc = CoopText.PlayerColor(player);
            float x = p.X, y = Screen.height - p.Y, half = 9f * size;
            Color old = GUI.color; Matrix4x4 oldM = GUI.matrix;
            try
            {
                GUIUtility.RotateAroundPivot(-p.Angle, new Vector2(x, y));   // GUI y runs down, so its angles run the other way
                GUI.color = new Color(0f, 0f, 0f, 0.6f * alpha); GUI.DrawTexture(new Rect(x - half - 2f, y - half - 2f, 2f * half + 4f, 2f * half + 4f), _arrow);
                GUI.color = new Color(pc[0], pc[1], pc[2], alpha); GUI.DrawTexture(new Rect(x - half, y - half, 2f * half, 2f * half), _arrow);
                GUI.matrix = oldM;
                var text = new GUIContent(name);
                float w = _edgeStyle.CalcSize(text).x;
                float lx = x > Screen.width / 2f ? x - half - 6f - w : x + half + 6f;
                GUI.color = new Color(0f, 0f, 0f, 0.8f * alpha); GUI.Label(new Rect(lx + 1f, y - 10f, w + 4f, 22f), text, _edgeStyle);
                GUI.color = new Color(1f, 1f, 1f, alpha); GUI.Label(new Rect(lx, y - 11f, w + 4f, 22f), text, _edgeStyle);
            }
            finally { GUI.color = old; GUI.matrix = oldM; }
            return true;
        }

        /// <summary>A white triangle pointing right.</summary>
        static Texture2D MakeArrow()
        {
            const int n = 32;
            var t = new Texture2D(n, n, TextureFormat.ARGB32, false) { hideFlags = HideFlags.HideAndDontSave };
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float reach = (n - 1 - x) / 2f, off = Mathf.Abs(y - (n - 1) / 2f);
                    t.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(reach - off + 0.5f)));
                }
            t.Apply();
            return t;
        }

        // a ring that shrinks onto the point and a "name: ping" label; fades over the last second
        static void PingMarker(Camera cam, TwoPointCoop.Core.Coop.PingMark pm, double now)
        {
            Vector3 s = cam.WorldToScreenPoint(new Vector3(pm.X, pm.Y, pm.Z));
            if (s.z < 0f) return;
            float age = (float)(now - pm.Born), left = (float)(TwoPointCoop.Core.Coop.PingBoard.Life - age);
            float alpha = Mathf.Clamp01(left), x = s.x, y = Screen.height - s.y;
            float[] pc = TwoPointCoop.Core.Coop.CoopText.PlayerColor(pm.From);
            float r = 10f + 26f * Mathf.Clamp01(1f - age * 3f);   // closing ring for the first third of a second
            Color old = GUI.color;
            GUI.color = new Color(pc[0], pc[1], pc[2], alpha);
            GUI.DrawTexture(new Rect(x - r, y - r, 2f * r, 3f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(x - r, y + r - 3f, 2f * r, 3f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(x - r, y - r, 3f, 2f * r), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(x + r - 3f, y - r, 3f, 2f * r), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(x - 3f, y - 3f, 6f, 6f), Texture2D.whiteTexture);
            string label = pm.Name + ": ping";
            GUI.color = new Color(0f, 0f, 0f, 0.8f * alpha);
            GUI.Label(new Rect(x + r + 5f, y - 9f, 260f, 22f), label);
            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Label(new Rect(x + r + 4f, y - 10f, 260f, 22f), label);
            GUI.color = old;
        }

        static void Marker(Camera cam, Vector3 world, Color c, string label)
        {
            Vector3 s = cam.WorldToScreenPoint(world);
            if (s.z < 0f) return;
            float x = s.x, y = Screen.height - s.y;   // GUI y is top-down
            Color old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(new Rect(x - 7f, y - 7f, 14f, 14f), Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.color = new Color(0f, 0f, 0f, 0.8f);
            GUI.Label(new Rect(x + 11f, y - 9f, 300f, 22f), label);   // shadow, so the name reads on any background
            GUI.color = Color.white;
            GUI.Label(new Rect(x + 10f, y - 10f, 300f, 22f), label);
            GUI.color = old;
        }
    }
}
