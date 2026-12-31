using System;
using System.Collections.Generic;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>Other players' cursors for drawing: positions arrive about 10 times a second (once a second while still), so what is drawn is
    /// the path a moment ago, in straight lines between the spots that arrived. It never runs ahead of what arrived (no overshoot), stands
    /// still when the player does, and jumps when the cursor did or after a silence. For the screen only: the game and the session read the
    /// real positions. No garbage per frame.</summary>
    public sealed class CursorSmoother
    {
        /// <summary>What is drawn lies this far back: two arrivals, so one that comes late or is skipped does not show.</summary>
        public const double Delay = 0.2;
        /// <summary>A longer way than this (world units) between two arrivals is a jump.</summary>
        public const float SnapDistance = 40f;
        /// <summary>Not heard from for this long (a still cursor is repeated every second): start again at the new spot.</summary>
        public const double GapSeconds = 3;
        const double SameMoment = 0.02;
        const int Cap = 16;

        sealed class Track
        {
            public readonly float[] X = new float[Cap], Y = new float[Cap], Z = new float[Cap];
            public readonly double[] T = new double[Cap];
            public int Count; public double Heard;

            public void Add(float x, float y, float z, double t)
            {
                if (Count == Cap)
                {
                    Array.Copy(X, 1, X, 0, Cap - 1); Array.Copy(Y, 1, Y, 0, Cap - 1); Array.Copy(Z, 1, Z, 0, Cap - 1); Array.Copy(T, 1, T, 0, Cap - 1);
                    Count--;
                }
                Put(Count++, x, y, z, t);
            }
            public void Put(int i, float x, float y, float z, double t) { X[i] = x; Y[i] = y; Z[i] = z; T[i] = t; }
        }

        readonly Dictionary<int, Track> _tracks = new Dictionary<int, Track>();

        public int Count { get { return _tracks.Count; } }

        /// <summary>A position arrived (the same one again counts as "still there"). Unusable numbers forget the player.</summary>
        public void Report(int player, float x, float y, float z, double now)
        {
            if (!PingBoard.Valid(x, y, z)) { _tracks.Remove(player); return; }
            Track k;
            if (!_tracks.TryGetValue(player, out k)) _tracks[player] = k = new Track();
            int last = k.Count - 1;
            if (last >= 0)
            {
                float dx = x - k.X[last], dy = y - k.Y[last], dz = z - k.Z[last];
                if (now < k.T[last] || now - k.Heard > GapSeconds || dx * dx + dy * dy + dz * dz > SnapDistance * SnapDistance) k.Count = 0;
                else if (dx == 0f && dy == 0f && dz == 0f) { k.Heard = now; return; }
                else if (last > 0 && now - k.T[last] < SameMoment) { k.Put(last, x, y, z, k.T[last]); k.Heard = now; return; }   // several at once after a stall: the last one counts
                // it stood still until now: the way starts from there, not from where it would have been had it moved all along
                else if (now - k.T[last] > Delay) k.Add(k.X[last], k.Y[last], k.Z[last], now - Delay);
            }
            k.Add(x, y, z, now);
            k.Heard = now;
        }

        /// <summary>Where to draw the player's cursor now. False: nothing has arrived.</summary>
        public bool TryGet(int player, double now, out float x, out float y, out float z)
        {
            Track k;
            if (!_tracks.TryGetValue(player, out k) || k.Count == 0) { x = y = z = 0f; return false; }
            double t = now - Delay;
            int i = k.Count - 1;
            while (i > 0 && k.T[i] > t) i--;   // the last arrival at or before t (or the first there is)
            x = k.X[i]; y = k.Y[i]; z = k.Z[i];
            if (i == k.Count - 1 || t <= k.T[i]) return true;
            float f = (float)((t - k.T[i]) / (k.T[i + 1] - k.T[i]));
            x += (k.X[i + 1] - x) * f; y += (k.Y[i + 1] - y) * f; z += (k.Z[i + 1] - z) * f;
            return true;
        }

        public void Forget(int player) { _tracks.Remove(player); }
        public void Clear() { _tracks.Clear(); }
    }
}
