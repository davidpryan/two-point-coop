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
                if (_remote.HasValue) Marker(cam, _remote.Value, new Color(1f, 0.3f, 0.3f, 0.95f), _remoteLabel);
            }
            catch (Exception) { }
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
            GUI.Label(new Rect(x + 11f, y - 9f, 160f, 22f), label);   // shadow, so the name reads on any background
            GUI.color = Color.white;
            GUI.Label(new Rect(x + 10f, y - 10f, 160f, 22f), label);
            GUI.color = old;
        }
    }
}
