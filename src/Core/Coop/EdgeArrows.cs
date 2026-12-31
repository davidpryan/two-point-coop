using System;
using System.Collections.Generic;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>Where a world point is drawn: at its own place on screen, or as an arrow at the screen edge pointing to it.</summary>
    public struct EdgePoint
    {
        /// <summary>False: the numbers were unusable, draw nothing.</summary>
        public bool Valid;
        public bool OnScreen;
        /// <summary>Pixels from the bottom left corner (as Unity's WorldToScreenPoint).</summary>
        public float X, Y;
        /// <summary>Direction of the arrow in degrees, counter-clockwise, 0 = right, 90 = up.</summary>
        public float Angle;
    }

    /// <summary>Screen maths for the arrows at the screen edge. Game-free: takes what the camera's world-to-screen call returned.</summary>
    public static class EdgeArrows
    {
        /// <summary><paramref name="sx"/>, <paramref name="sy"/> (pixels, bottom left origin) and <paramref name="depth"/> as
        /// WorldToScreenPoint gives them. Behind the camera (depth at or below 0) its x and y come out mirrored through the screen
        /// centre, so they are mirrored back and the point is never "on screen".</summary>
        public static EdgePoint Place(float sx, float sy, float depth, float width, float height, float margin)
        {
            var r = new EdgePoint();
            if (float.IsNaN(sx) || float.IsNaN(sy) || float.IsNaN(depth) || !(width > 0f) || !(height > 0f) || float.IsInfinity(width) || float.IsInfinity(height)) return r;
            r.Valid = true;
            bool front = depth > 0f;
            if (front && sx >= 0f && sx <= width && sy >= 0f && sy <= height) { r.OnScreen = true; r.X = sx; r.Y = sy; return r; }
            double cx = width / 2.0, cy = height / 2.0;
            double dx = Limit(sx - cx), dy = Limit(sy - cy);
            if (!front) { dx = -dx; dy = -dy; }
            if (Math.Abs(dx) < 1e-3 && Math.Abs(dy) < 1e-3) { dx = 0; dy = -1; }   // straight behind: "turn round", drawn at the bottom
            double hw = Math.Max(1.0, cx - margin), hh = Math.Max(1.0, cy - margin);
            double t = Math.Min(Math.Abs(dx) < 1e-9 ? double.MaxValue : hw / Math.Abs(dx), Math.Abs(dy) < 1e-9 ? double.MaxValue : hh / Math.Abs(dy));
            r.X = (float)(cx + dx * t); r.Y = (float)(cy + dy * t);
            r.Angle = (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI);
            return r;
        }

        // a point almost in the camera's plane projects to huge or infinite numbers: keep the direction, avoid infinity / infinity
        static double Limit(double d) { return d > 1e9 ? 1e9 : d < -1e9 ? -1e9 : d; }

        /// <summary>Moves an arrow away from ones already placed (two players off screen in the same direction) so the names stay
        /// readable: up or down towards the middle of the screen in steps of <paramref name="gapY"/>. Adds the result to the list.</summary>
        public static EdgePoint Spread(EdgePoint p, List<EdgePoint> placed, float height, float gapX, float gapY)
        {
            float step = p.Y > height / 2f ? -gapY : gapY;
            for (int guard = 0; guard < 16; guard++)
            {
                bool hit = false;
                foreach (var q in placed) if (Math.Abs(q.X - p.X) < gapX && Math.Abs(q.Y - p.Y) < gapY - 0.01f) { hit = true; break; }
                if (!hit) break;
                p.Y += step;
            }
            placed.Add(p);
            return p;
        }
    }
}
