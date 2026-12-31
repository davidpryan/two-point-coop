using System;
using System.Collections.Generic;
using TwoPointCoop.Core.Coop;
using UnityEngine;

namespace TwoPointCoop.Mod
{
    /// <summary>IMGUI overlay: a coloured marker with the player's name at each other player's cursor (world space), the rooms
    /// others are editing, and this player's requests the host has not answered yet.</summary>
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
            if (hasSpot) Smooth.Report(player, world.x, world.y, world.z, Time.realtimeSinceStartup); else Smooth.Forget(player);
            r.World = world; r.Label = label; r.Name = name; r.HasSpot = hasSpot;
        }
        public static void RetainRemoteCursors(ICollection<int> players)
        {
            var gone = new List<int>();
            foreach (int k in _remotes.Keys) if (!players.Contains(k)) gone.Add(k);
            foreach (int k in gone) { _remotes.Remove(k); Smooth.Forget(k); }
        }

        // what is drawn between the arrivals; the real position stays in Remote.World
        static readonly CursorSmoother Smooth = new CursorSmoother();
        static Vector3 Drawn(int player, Vector3 arrived, double now)
        {
            float x, y, z;
            return Smooth.TryGet(player, now, out x, out y, out z) ? new Vector3(x, y, z) : arrived;
        }

        static readonly EditSigns Editing = new EditSigns((long room, out float x, out float y, out float z) =>
        {
            var b = Bridge.GameBridge.Instance;
            if (b != null) return b.RoomSpot(room, out x, out y, out z);
            x = y = z = 0f; return false;
        });
        /// <summary>The other players as they arrived: which room each is editing.</summary>
        public static void SetEditing(IList<TwoPointCoop.Core.Coop.PlayerInfo> players, int me) { Editing.Set(players, me); }

        static readonly RequestMarks Waiting = new RequestMarks((PlayerAction a, out float x, out float y, out float z) =>
        {
            var b = Bridge.GameBridge.Instance;
            if (b != null) return b.RequestSpot(a, out x, out y, out z);
            x = y = z = 0f; return false;
        }, a => RequestMarks.Name(Net.CoopRunner.ActionNoun(a), CoopText.Label(a)));

        /// <summary>The host refused a request of this player (CoopSession.ActionRefused).</summary>
        public static void Refused(CoopSession s, PlayerAction a, string reason)
        {
            try { Waiting.Refused(s, a, reason, Time.realtimeSinceStartup); } catch (Exception) { }
        }

        // this player's own activity (sent with the cursor): input every frame, the game's state twice a second, only in a session
        void Update()
        {
            if (Net.CoopRunner.Session == null) { try { if (_ticking) { _ticking = false; Bridge.LocalActivity.Reset(); } } catch (Exception) { } return; }
            int fb = FrameBudget.Enter(FrameBudget.S.Ui);   // S35-F1
            try
            {
                _ticking = true;
                Bridge.LocalActivity.Tick();
            }
            catch (Exception) { }
            finally { FrameBudget.Exit(fb); }
        }
        bool _ticking;

        void OnGUI()
        {
            // Only labels and textures, no controls: nothing to do on Layout or input events, which OnGUI also gets
            // (two or more calls a frame). Drawing once per frame, on Repaint, looks the same.
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            Matrix4x4 oldM = GUI.matrix;
            try
            {
                // the same scale as the window: names and signs stay readable on a 4K screen
                _scale = Mathf.Clamp(Screen.height / 1080f, 1f, 2.5f); _w = Screen.width / _scale; _h = Screen.height / _scale;
                GUI.matrix = Matrix4x4.Scale(new Vector3(_scale, _scale, 1f));
                Camera cam = Camera.main;
                if (cam == null) return;
                var cursor = Game.CursorManager;
                if (cursor != null && Settings.ShowOwnCursor) Marker(cam, cursor.WorldPosition, new Color(0.2f, 1f, 0.3f, 0.9f), "me (own_cursor=1)");
                double now = Time.realtimeSinceStartup;
                _placed.Clear(); _pinging.Clear();
                var ses = Net.CoopRunner.Session;
                int me = ses == null ? -1 : ses.LocalIndex;
                Waiting.Update(ses, now); MostWaiting = Mathf.Max(MostWaiting, Waiting.Count);
                for (int i = 0; i < Waiting.Count; i++) RequestMarker(cam, Waiting[i]);
                if (Waiting.Line.Length > 0) WaitingLine(ses, Waiting.Line);
                if (CoopUi.Pings.Count > 0) foreach (var pm in CoopUi.Pings.Active(now))
                {
                    PingMarker(cam, pm, now);
                    if (pm.From == me) continue;   // no arrow back to our own ping
                    float left = (float)(PingBoard.Life - (now - pm.Born));
                    if (EdgeArrow(cam, new Vector3(pm.X, pm.Y, pm.Z), pm.From, pm.Label, Mathf.Clamp01(left), 1.5f)) _pinging.Add(pm.From);
                }
                if (Settings.ShowCursors)
                {
                    Editing.Update(now); MostEditing = Mathf.Max(MostEditing, Editing.Count);
                    for (int i = 0; i < Editing.Count; i++) EditMarker(cam, Editing[i]);
                    foreach (var kv in _remotes)
                    {
                        if (!kv.Value.HasSpot) continue;   // not heard from yet
                        Vector3 at = Drawn(kv.Key, kv.Value.World, now);
                        float[] pc = CoopText.PlayerColor(kv.Key);   // same colour per player on every copy
                        Marker(cam, at, new Color(pc[0], pc[1], pc[2], 0.95f), kv.Value.Label);
                        if (!_pinging.Contains(kv.Key)) EdgeArrow(cam, at, kv.Key, kv.Value.Name, 0.85f, 1f);   // its ping arrow points the same way
                    }
                }
                if (_remote.HasValue) Marker(cam, _remote.Value, new Color(1f, 0.3f, 0.3f, 0.95f), _remoteLabel);
            }
            catch (Exception ex) { if (Errors++ < 3) Log.Error("coop overlay", ex); }
            finally { GUI.matrix = oldM; }
        }
        /// <summary>For the test bot: drawing errors, and the most signs seen at once since the start.</summary>
        internal static int Errors, MostWaiting, MostEditing;
        static float _scale = 1f, _w, _h;
        /// <summary>Where a spot is on the screen, in scaled units (y from the bottom, as the camera gives it); z below 0 is behind the camera.</summary>
        static Vector3 At(Camera cam, Vector3 world) { var s = cam.WorldToScreenPoint(world); return new Vector3(s.x / _scale, s.y / _scale, s.z); }

        static readonly List<EdgePoint> _placed = new List<EdgePoint>();
        static readonly HashSet<int> _pinging = new HashSet<int>();
        static Texture2D _arrow; static GUIStyle _edgeStyle, _centerStyle;
        static readonly GUIContent _text = new GUIContent();

        static GUIStyle PlainStyle { get { return _edgeStyle ?? (_edgeStyle = new GUIStyle(GUI.skin.label) { wordWrap = false, richText = false }); } }   // another player's name: never markup
        static readonly Color WaitColor = new Color(1f, 0.85f, 0.35f, 1f), RefusedColor = new Color(1f, 0.4f, 0.35f, 1f);

        /// <summary>A small hollow square at the spot and what it waits for beside it.</summary>
        static void RequestMarker(Camera cam, RequestMark m)
        {
            Vector3 s = At(cam, new Vector3(m.X, m.Y, m.Z));
            if (s.z < 0f) return;
            float x = s.x, y = _h - s.y;
            Color old = GUI.color;
            GUI.color = m.Refused ? RefusedColor : WaitColor;
            GUI.DrawTexture(new Rect(x - 7f, y - 7f, 14f, 2f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(x - 7f, y + 5f, 14f, 2f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(x - 7f, y - 5f, 2f, 10f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(x + 5f, y - 5f, 2f, 10f), Texture2D.whiteTexture);
            ShadowText(x + 12f, y - 11f, m.Label, GUI.color, PlainStyle, 420f);
            GUI.color = old;
        }

        /// <summary>"Alice is editing" over the middle of the room, in that player's colour.</summary>
        static void EditMarker(Camera cam, EditSign e)
        {
            if (!e.HasSpot) return;
            Vector3 s = At(cam, new Vector3(e.X, e.Y, e.Z));
            if (s.z < 0f) return;
            _text.text = e.Text;
            float w = PlainStyle.CalcSize(_text).x, x = s.x - w / 2f, y = _h - s.y - 11f + 26f * e.Row;
            float[] pc = CoopText.PlayerColor(e.Player);
            Color old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.6f); GUI.DrawTexture(new Rect(x - 6f, y - 1f, w + 12f, 24f), Texture2D.whiteTexture);
            GUI.color = new Color(pc[0], pc[1], pc[2], 1f); GUI.DrawTexture(new Rect(x - 6f, y + 21f, w + 12f, 2f), Texture2D.whiteTexture);
            ShadowText(x, y, e.Text, GUI.color, PlainStyle, w + 4f);
            GUI.color = old;
        }

        /// <summary>One quiet line at the bottom, where the sync badge is (above it when that shows); laid out at the window's scale.</summary>
        static void WaitingLine(CoopSession s, string line)
        {
            if (_centerStyle == null) _centerStyle = new GUIStyle(PlainStyle) { alignment = TextAnchor.MiddleCenter };
            Color old = GUI.color;
            ShadowText(_w / 2f - 200f, _h - (LifecycleUi.Showing ? 104f : s.Sync == SyncLevel.Ok ? 58f : 86f), line, new Color(0.85f, 0.85f, 0.85f, 1f), _centerStyle, 400f);
            GUI.color = old;
        }

        static void ShadowText(float x, float y, string text, Color c, GUIStyle st, float w)
        {
            GUI.color = new Color(0f, 0f, 0f, 0.8f); GUI.Label(new Rect(x + 1f, y + 1f, w, 22f), text, st);
            GUI.color = c; GUI.Label(new Rect(x, y, w, 22f), text, st);
        }

        /// <summary>A small arrow at the screen edge towards a spot that is off screen or behind the camera, with the player's name beside
        /// it. False when the spot is on screen (its own marker shows it).</summary>
        static bool EdgeArrow(Camera cam, Vector3 world, int player, string name, float alpha, float size)
        {
            Vector3 s = At(cam, world);
            var p = EdgeArrows.Place(s.x, s.y, s.z, _w, _h, 34f);
            if (!p.Valid || p.OnScreen) return false;
            p = EdgeArrows.Spread(p, _placed, _h, 160f, 24f);
            if (_arrow == null) _arrow = MakeArrow();
            float[] pc = CoopText.PlayerColor(player);
            float x = p.X, y = _h - p.Y, half = 9f * size;
            Color old = GUI.color; Matrix4x4 oldM = GUI.matrix;
            try
            {
                // in scaled units, so before the scale; GUI y runs down, so its angles run the other way
                GUI.matrix = oldM * Matrix4x4.TRS(new Vector3(x, y, 0f), Quaternion.Euler(0f, 0f, -p.Angle), Vector3.one) * Matrix4x4.TRS(new Vector3(-x, -y, 0f), Quaternion.identity, Vector3.one);
                GUI.color = new Color(0f, 0f, 0f, 0.6f * alpha); GUI.DrawTexture(new Rect(x - half - 2f, y - half - 2f, 2f * half + 4f, 2f * half + 4f), _arrow);
                GUI.color = new Color(pc[0], pc[1], pc[2], alpha); GUI.DrawTexture(new Rect(x - half, y - half, 2f * half, 2f * half), _arrow);
                GUI.matrix = oldM;
                var text = _text; text.text = name;
                float w = PlainStyle.CalcSize(text).x;
                float lx = x > _w / 2f ? x - half - 6f - w : x + half + 6f;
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
            Vector3 s = At(cam, new Vector3(pm.X, pm.Y, pm.Z));
            if (s.z < 0f) return;
            float age = (float)(now - pm.Born), left = (float)(TwoPointCoop.Core.Coop.PingBoard.Life - age);
            float alpha = Mathf.Clamp01(left), x = s.x, y = _h - s.y;
            float[] pc = TwoPointCoop.Core.Coop.CoopText.PlayerColor(pm.From);
            float r = 10f + 26f * Mathf.Clamp01(1f - age * 3f);   // closing ring for the first third of a second
            Color old = GUI.color;
            GUI.color = new Color(pc[0], pc[1], pc[2], alpha);
            GUI.DrawTexture(new Rect(x - r, y - r, 2f * r, 3f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(x - r, y + r - 3f, 2f * r, 3f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(x - r, y - r, 3f, 2f * r), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(x + r - 3f, y - r, 3f, 2f * r), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(x - 3f, y - 3f, 6f, 6f), Texture2D.whiteTexture);
            string label = pm.Label;
            GUI.color = new Color(0f, 0f, 0f, 0.8f * alpha);
            GUI.Label(new Rect(x + r + 5f, y - 9f, 260f, 22f), label);
            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Label(new Rect(x + r + 4f, y - 10f, 260f, 22f), label);
            GUI.color = old;
        }

        static void Marker(Camera cam, Vector3 world, Color c, string label)
        {
            Vector3 s = At(cam, world);
            if (s.z < 0f) return;
            float x = s.x, y = _h - s.y;   // GUI y is top-down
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
