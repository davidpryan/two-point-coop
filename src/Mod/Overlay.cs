using System;
using System.Collections.Generic;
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
        static readonly Dictionary<int, KeyValuePair<Vector3, string>> _remotes = new Dictionary<int, KeyValuePair<Vector3, string>>();
        public static void SetRemoteCursor(int player, Vector3 world, string label) { _remotes[player] = new KeyValuePair<Vector3, string>(world, label); }
        public static void RetainRemoteCursors(ICollection<int> players)
        {
            var gone = new List<int>();
            foreach (int k in _remotes.Keys) if (!players.Contains(k)) gone.Add(k);
            foreach (int k in gone) _remotes.Remove(k);
        }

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
                foreach (var kv in _remotes)
                {
                    float[] pc = TwoPointCoop.Core.Coop.CoopText.PlayerColor(kv.Key);   // same colour per player on every copy
                    Marker(cam, kv.Value.Key, new Color(pc[0], pc[1], pc[2], 0.95f), kv.Value.Value);
                }
                double now = Time.realtimeSinceStartup;
                foreach (var pm in CoopUi.Pings.Active(now)) PingMarker(cam, pm, now);
                if (_remote.HasValue) Marker(cam, _remote.Value, new Color(1f, 0.3f, 0.3f, 0.95f), _remoteLabel);
            }
            catch (Exception) { }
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
