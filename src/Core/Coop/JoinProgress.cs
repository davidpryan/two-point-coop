using System;
using System.Collections.Generic;
using System.Globalization;
using TwoPointCoop.Core.Net;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>How far the host's save has come in: percent, megabytes, speed and time left, for the joining player. Fed with the
    /// session's LoadProgress; the clock is passed in.</summary>
    public sealed class JoinProgress
    {
        /// <summary>The speed is that of the last few seconds, so it follows a line that slows down.</summary>
        public const double WindowSeconds = 6;
        struct Mark { public double At; public long Got; }
        readonly Queue<Mark> _marks = new Queue<Mark>();
        Mark _last;

        public long Got { get; private set; }
        public long Total { get; private set; }

        public void Reset() { _marks.Clear(); _last = new Mark(); Got = Total = 0; }

        public void Report(long got, long total, double now)
        {
            if (total <= 0 || got < 0) return;
            if (got < Got || total != Total) _marks.Clear();   // another save (a resync, a level change)
            Got = Math.Min(got, total); Total = total;
            _last = new Mark { At = now, Got = Got };
            _marks.Enqueue(_last);
            while (_marks.Count > 2 && now - _marks.Peek().At > WindowSeconds) _marks.Dequeue();
        }

        /// <summary>Bytes are still coming.</summary>
        public bool Receiving { get { return Total > 0 && Got < Total; } }
        public float Fraction { get { return Total <= 0 ? 0f : (float)((double)Got / Total); } }
        /// <summary>0 to 100, rounded down: 100 only when everything is here.</summary>
        public int Percent { get { return Total <= 0 ? 0 : (int)(Got * 100 / Total); } }

        /// <summary>Bytes a second, or 0 when it is too early to tell. Falls while nothing arrives.</summary>
        public double Speed(double now)
        {
            if (_marks.Count < 2) return 0;
            var first = _marks.Peek();
            double t = Math.Max(_last.At, now - 1.5) - first.At;   // chunks come in lumps: up to 1.5 s of silence is normal
            return t < 0.5 ? 0 : (_last.Got - first.Got) / t;
        }

        /// <summary>"43%   12.4 of 28.9 MB   1.6 MB/s   about 10 seconds left"</summary>
        public string Text(double now)
        {
            if (Total <= 0) return "";
            string s = Percent + "%   " + Amount(Got, Total);
            if (!Receiving) return s;
            double v = Speed(now);
            if (v <= 0) return s;
            s += "   " + SpeedText(v);
            double left = (Total - Got) / v;
            return left < 6 * 3600 ? s + "   " + Left(left) : s;
        }

        static string N(double v, string f) { return v.ToString(f, CultureInfo.InvariantCulture); }

        static string Amount(long got, long total)
        {
            const double MB = 1024 * 1024;
            if (total < MB) return N(got / 1024.0, "0") + " of " + N(Math.Ceiling(total / 1024.0), "0") + " KB";
            return N(Math.Floor(got / MB * 10) / 10, "0.0") + " of " + N(total / MB, "0.0") + " MB";
        }

        public static string SpeedText(double bytesPerSecond)
        {
            double kb = bytesPerSecond / 1024;
            return kb >= 1000 ? N(kb / 1024, "0.0") + " MB/s" : N(Math.Max(1, kb), "0") + " KB/s";
        }

        public static string Left(double seconds)
        {
            if (seconds < 5) return "a few seconds left";
            if (seconds < 55) return "about " + N(Math.Ceiling(seconds / 5) * 5, "0") + " seconds left";
            int m = (int)Math.Max(1, Math.Round(seconds / 60));
            return "about " + m + (m == 1 ? " minute left" : " minutes left");
        }
    }

    public sealed partial class CoopSession
    {
        /// <summary>Host: how much of the save a loading player has been sent, 0 to 100, or -1 when it is not loading. Bytes still
        /// waiting on this computer do not count. 100: it has the save and is opening it.</summary>
        public int LoadPercentOf(int index)
        {
            if (_role != Role.Host) return -1;
            foreach (var p in _peers)
            {
                if (p.Index != index || p.Dropped || !p.Loading) continue;
                if (p.Drained) return 100;
                if (p.Save == null || p.Save.Length == 0) return 0;
                var unsent = _t as IBulkUnsent; var lanes = _t as ISendLanes;
                long waiting = unsent != null ? unsent.BulkBytesUnsent(p.Conn) : lanes != null ? lanes.BulkBytesWaiting(p.Conn) : 0;
                long at = Math.Max(0, p.SaveAt - waiting);
                return (int)Math.Min(99, at * 100 / p.Save.Length);
            }
            return -1;
        }
    }
}
