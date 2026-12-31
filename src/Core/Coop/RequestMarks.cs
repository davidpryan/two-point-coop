using System;
using System.Collections.Generic;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>One marker in the world for a request of this player that is on its way, or was just refused.</summary>
    public sealed class RequestMark
    {
        public long RequestId;
        /// <summary>"Bench: waiting for the host".</summary>
        public string Label = "";
        public bool HasSpot, Refused;
        public float X, Y, Z;
        /// <summary>Refused: when.</summary>
        public double RefusedAt;
        internal string What = "";
        internal bool Seen;
    }

    /// <summary>Client: what to show for the requests the host has not answered yet. A request is a marker at its spot once it has waited
    /// <see cref="ShowAfter"/> seconds (a fast link shows nothing), one without a spot is counted in <see cref="Line"/>; a refusal stays at
    /// its spot for <see cref="RefusedSeconds"/> (the notice says why). Which requests are waiting is read from the session: nothing is
    /// tracked here, so a reload, a lost connection or an answer always takes its marker away. Game-free; draws nothing.</summary>
    public sealed class RequestMarks
    {
        public const double ShowAfter = 0.25, LineAfter = 1, RefusedSeconds = 2.5;
        /// <summary>At most this many markers (a drag can send many requests).</summary>
        public const int MaxShown = 8;
        const float SameSpot = 0.5f;

        /// <summary>The spot an action is about, from the game. Asked once per request.</summary>
        public delegate bool SpotOf(PlayerAction a, out float x, out float y, out float z);

        readonly SpotOf _spot;
        readonly Func<PlayerAction, string> _what;
        readonly Func<PlayerAction, bool> _background;
        readonly List<RequestMark> _all = new List<RequestMark>(), _shown = new List<RequestMark>();
        readonly List<WaitingRequest> _wait = new List<WaitingRequest>();
        CoopSession _session;
        int _lineCount;

        /// <param name="what">the thing's name ("Bench") or the action's ("Sell item")</param>
        /// <param name="background">requests the player did not make on purpose; null = only the shared ones</param>
        public RequestMarks(SpotOf spot, Func<PlayerAction, string> what, Func<PlayerAction, bool> background = null) { _spot = spot; _what = what; _background = background; Line = ""; }

        /// <summary>The markers to draw, one per spot and label.</summary>
        public int Count { get { return _shown.Count; } }
        public RequestMark this[int i] { get { return _shown[i]; } }

        /// <summary>"Waiting for the host: 2 requests", or "" (nothing without a spot is waiting for long).</summary>
        public string Line { get; private set; }

        /// <summary>The thing's name when the game knows it, else the action's: "Bench", "Sell item". Never two lines, never markup.</summary>
        public static string Name(string noun, string label)
        {
            noun = ActivityText.IsMissing(noun) ? "" : noun;
            int bar = noun.IndexOf('\u0001');   // "who\u0001where" (ActivityText)
            string s = PresenceText.Clean(bar >= 0 ? noun.Substring(0, bar) : noun);
            if (s.Length == 0) s = PresenceText.Clean(label);
            return s.Length == 0 ? "Request" : char.ToUpperInvariant(s[0]) + s.Substring(1);
        }

        /// <summary>Every drawn frame, with the clock the session runs on.</summary>
        public void Update(CoopSession s, double now)
        {
            if (!ReferenceEquals(s, _session)) { Clear(); _session = s; }
            if (s == null || s.State != ClientState.Active) { if (_all.Count > 0 || _lineCount > 0) Clear(true); return; }
            if (_all.Count == 0 && _lineCount == 0 && s.WaitingRequests == 0) return;
            _wait.Clear(); s.CopyWaiting(_wait);
            bool changed = false; int unplaced = 0;
            for (int i = 0; i < _all.Count; i++) _all[i].Seen = false;
            for (int i = 0; i < _wait.Count; i++)
            {
                var w = _wait[i];
                double age = now - w.SentAt;
                if (age < ShowAfter || Background(w.Action)) continue;
                var m = Find(w.Action.RequestId);
                if (m == null) { _all.Add(m = Make(w.Action)); changed = true; }
                m.Seen = true;
                if (!m.HasSpot && age >= LineAfter) unplaced++;
            }
            for (int i = _all.Count - 1; i >= 0; i--)
            {
                var m = _all[i];
                if (m.Refused ? now - m.RefusedAt < RefusedSeconds && now >= m.RefusedAt : m.Seen) continue;
                _all.RemoveAt(i); changed = true;
            }
            if (changed) Choose();
            if (unplaced != _lineCount) { _lineCount = unplaced; Line = unplaced == 0 ? "" : "Waiting for the host: " + unplaced + (unplaced == 1 ? " request" : " requests"); }
        }

        /// <summary>For CoopSession.ActionRefused. Not a refusal: the session ended or reloaded (nothing is left to show it on).</summary>
        public void Refused(CoopSession s, PlayerAction a, string reason, double now)
        {
            if (s == null || a == null || s.State != ClientState.Active || Background(a) || CoopText.IsSilentRefusal(a, reason)) return;
            if (!ReferenceEquals(s, _session)) { Clear(); _session = s; }
            var m = Find(a.RequestId);
            if (m == null) _all.Add(m = Make(a));
            if (!m.HasSpot) { _all.Remove(m); return; }
            m.Refused = true; m.RefusedAt = now;
            m.Label = m.What + ((reason ?? "").StartsWith(CoopSession.NoAnswer, StringComparison.Ordinal) ? ": no answer from the host" : ": refused by the host");
            // only the newest refusal at a spot
            for (int i = _all.Count - 1; i >= 0; i--) if (_all[i] != m && _all[i].Refused && Near(_all[i], m)) _all.RemoveAt(i);
            while (_all.Count > 4 * MaxShown && RemoveOldRefusal(m)) { }
            Choose();
        }

        public void Clear() { Clear(false); }
        void Clear(bool keepSession) { _all.Clear(); _shown.Clear(); _wait.Clear(); _lineCount = 0; Line = ""; if (!keepSession) _session = null; }

        bool RemoveOldRefusal(RequestMark keep)
        {
            for (int i = 0; i < _all.Count; i++) if (_all[i].Refused && _all[i] != keep) { _all.RemoveAt(i); return true; }
            return false;
        }

        bool Background(PlayerAction a)
        {
            if (a.Kind == ActionKind.EditLock || a.Get("silent") == "1" || a.Get("sys") == "1") return true;
            return _background != null && _background(a);
        }

        RequestMark Find(long id) { for (int i = 0; i < _all.Count; i++) if (_all[i].RequestId == id) return _all[i]; return null; }

        RequestMark Make(PlayerAction a)
        {
            var m = new RequestMark { RequestId = a.RequestId };
            try { m.What = _what == null ? "" : _what(a); } catch (Exception) { }
            if (string.IsNullOrEmpty(m.What)) m.What = Name(null, CoopText.Label(a));
            m.Label = m.What + ": waiting for the host";
            try { m.HasSpot = _spot != null && _spot(a, out m.X, out m.Y, out m.Z) && PingBoard.Valid(m.X, m.Y, m.Z); } catch (Exception) { m.HasSpot = false; }
            return m;
        }

        static bool Near(RequestMark a, RequestMark b) { return Math.Abs(a.X - b.X) < SameSpot && Math.Abs(a.Y - b.Y) < SameSpot && Math.Abs(a.Z - b.Z) < SameSpot; }

        /// <summary>One marker per spot, the newest request's: labels on top of each other cannot be read.</summary>
        void Choose()
        {
            _shown.Clear();
            for (int i = _all.Count - 1; i >= 0 && _shown.Count < MaxShown; i--)
            {
                var m = _all[i];
                if (!m.HasSpot) continue;
                bool taken = false;
                for (int k = 0; k < _shown.Count && !taken; k++) taken = Near(_shown[k], m);
                if (!taken) _shown.Add(m);
            }
        }
    }
}
