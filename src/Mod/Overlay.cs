using System;
using UnityEngine;

namespace TwoPointCoop.Mod
{
    /// <summary>IMGUI overlay: markers for cursors in world space. For now it draws our own cursor as a test.</summary>
    public class Overlay : MonoBehaviour
    {
        static Vector3? _remote;
        static string _remoteLabel = "partner";

        /// <summary>Sets the partner's cursor (world position). Pass null to hide it.</summary>
        public static void SetRemoteCursor(Vector3 world, string label = "partner") { _remote = world; _remoteLabel = label; }
        public static void ClearRemoteCursor() { _remote = null; }

        void OnGUI()
        {
            try
            {
                Camera cam = Camera.main;
                if (cam == null) return;
                var cursor = Game.CursorManager;
                if (cursor != null) Marker(cam, cursor.WorldPosition, new Color(0.2f, 1f, 0.3f, 0.9f), "me (test)");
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
            GUI.Label(new Rect(x + 10f, y - 10f, 160f, 22f), label);
            GUI.color = old;
        }
    }
}
