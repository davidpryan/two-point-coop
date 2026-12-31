using System;
using System.Collections.Generic;
using System.Globalization;
using TPS.Game;

namespace TpmCoop
{
    /// <summary>Batch 30d: the client's calendar follows the host's.
    ///
    /// <c>Timeline</c> (day, month, year) ran on every copy by itself: only speed and the user pause are mirrored, so a menu that
    /// pauses one copy (IsPausedByMenu, SuperPause), a pause or speed change a host state late, and frame timing moved the client's
    /// date away from the host's for good. Every month and year boundary then ran at a different moment on each copy: salaries and
    /// running costs (FinanceManager, balance put back by the next host state), loan payments (LoanManager.OnMonthEnd: n.loans can
    /// differ for as long as the dates do, a fast digest key), year-end awards, and month-driven inbox and subgoal state.
    ///
    /// <c>Timeline.OnUpdate</c> [asm, GameAssembly of 2026-12]: <c>_elapsedDayTime += GameTime.deltaTime</c>, then <c>while
    /// (_elapsedDayTime &gt;= SecondsPerDay)</c> { subtract a day, Day++, OnNextDay, month and year roll-over with OnYearEnd,
    /// OnYearStart, OnTimelineUpdated and OnMonthStart }. So a client behind the host only has its <c>_elapsedDayTime</c> raised by
    /// the gap: its next OnUpdate runs the missed days with every listener, outside any apply, like its own time would have. A client
    /// ahead cannot run a boundary back: within the day its <c>_elapsedDayTime</c> is lowered by the gap; past a day boundary it is
    /// held at the start of its day (set to 0 on each host state) until the host's date reaches it. Differences below about a real
    /// second of game time (latency, the 4 Hz host state) are left alone. A catch-up is at most a month per host state.
    ///
    /// HostState.Extra "cal" = "TotalDays elapsedDayTime". No patch.</summary>
    public static class Calendar
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        internal const string Key = "cal";

        public static void Read(Dictionary<string, string> x)
        {
            try
            {
                var tl = Timeline.Instance;
                if (tl == null) return;
                x[Key] = tl.TotalDays.ToString(Inv) + " " + tl._elapsedDayTime.ToString("R", Inv);
            }
            catch (Exception ex) { if (_errors++ < 3) CoopPlugin.Error("calendar read", ex); }
        }

        static int _errors, _bad, _said;
        static float _saidAt = -1000f;

        public static void Apply(Dictionary<string, string> x, GameTime time)
        {
            string v;
            if (x == null || !x.TryGetValue(Key, out v) || string.IsNullOrEmpty(v)) return;
            try
            {
                var tl = Timeline.Instance;
                if (tl == null) return;
                int sp = v.IndexOf(' ');
                int hd; double he;
                if (sp <= 0 || !int.TryParse(v.Substring(0, sp), NumberStyles.Integer, Inv, out hd)
                    || !double.TryParse(v.Substring(sp + 1), NumberStyles.Float, Inv, out he) || hd < 0 || double.IsNaN(he) || double.IsInfinity(he))
                { if (_bad++ < 3) Sys.Bad("calendar " + v); return; }
                double spd = Timeline.SecondsPerDay;
                if (!(spd > 0)) return;
                int md = tl.TotalDays;
                double me = tl._elapsedDayTime;
                double diff = (hd - md) * spd + (he - me);   // game seconds; > 0: this copy is behind
                float scale = 1f;
                try { if (time != null) scale = time.CurrentTimeScaleIfRunning; } catch (Exception) { }
                double tol = Math.Max(0.5, 1.0 * scale);
                if (Math.Abs(diff) <= tol) return;
                if (diff > 0)
                {
                    double add = Math.Min(diff, Math.Max(1, Timeline.DaysPerMonth) * spd);
                    tl._elapsedDayTime = me + add;
                    Say(diff, spd, "behind the host: catching up");
                }
                else
                {
                    double back = me + diff;
                    tl._elapsedDayTime = back >= 0 ? back : 0;
                    if (back < 0) Say(diff, spd, "ahead of the host: holding at the start of the day");
                }
            }
            catch (Exception ex) { if (_errors++ < 3) CoopPlugin.Error("calendar apply", ex); }
        }

        /// <summary>One line per gap of a day or more, at most every 10 s and 50 in all.</summary>
        static void Say(double diff, double spd, string what)
        {
            if (Math.Abs(diff) < spd || _said >= 50) return;
            float now = Sys.Now;
            if (now - _saidAt < 10f && now >= _saidAt) return;
            _saidAt = now; _said++;
            CoopPlugin.Say("[coop] calendar " + (Math.Abs(diff) / spd).ToString("0.0", Inv) + " days " + what);
        }

        /// <summary>The month count, for the test bot's digest (host-mirrored: compared with retries, not in the session digest).</summary>
        internal static string Months()
        {
            var tl = Timeline.Instance;
            return tl == null ? "-" : tl.TotalMonths.ToString(Inv);
        }
    }
}
