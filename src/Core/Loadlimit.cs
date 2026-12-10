// Issue #397: the limits for "still loading, keep waiting" scale with the loads measured on the slower copy.
//
// Before, every limit was a fixed number chosen from the early test save (the host waits 300 s for a silent player who
// said it is loading, a client 240 s for a loading host, the loading pause is let go after 240 s, the host waits 120 s
// for a player still loading the last save, the test bot holds its steps 240-300 s). Game runs on 2026-12-02 saw loads
// of 28 s to 927 s on the same two computers, so a fixed number was either far too long or too short.
//
// Each copy keeps the most recent loads it measured itself (wall clock: its own loading screens, which are one long
// frame on that copy), sends the longest in its keep-alive, and takes the other side's number too. A limit is then
//   max(floor, min(Ceiling, Factor x longest load))
// where the floor is the old fixed number: a limit never gets shorter than before, and a load that hangs for ever is
// still given up at the ceiling. Only the last few loads count (and are remembered across sessions in a small file),
// so one slow load under memory pressure does not make every later wait half an hour long. Game-free.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TwoPointCoop.Core
{
    public sealed class Loadlimit
    {
        /// <summary>A limit is this many times the longest load measured.</summary>
        public const double Factor = 2;
        /// <summary>No limit is raised past this (seconds); a limit whose floor is higher keeps its floor.</summary>
        public const double Ceiling = 1800;
        /// <summary>How many of this copy's own most recent loads count (and are remembered).</summary>
        public const int Keep = 6;
        /// <summary>A measured load shorter than this is not a loading screen worth counting (seconds).</summary>
        public const double MinLoad = 1;

        readonly List<double> _own = new List<double>();
        double _peer;

        /// <summary>Whether the limits scale at all (the feature switch; false: every limit is its floor).</summary>
        public Func<bool> Enabled = () => true;

        /// <summary>This copy's longest load among the last Keep (0 when none was measured).</summary>
        public double OwnLongest { get { return _own.Count == 0 ? 0 : _own.Max(); } }
        /// <summary>The other side's longest load as it last said (the host: the slowest player's).</summary>
        public double PeerLongest { get { return _peer; } }
        /// <summary>The longest load either side measured: the slower copy's.</summary>
        public double Longest { get { return Math.Max(OwnLongest, _peer); } }
        /// <summary>This copy's own loads, oldest first (for the file and the tests).</summary>
        public IList<double> Own { get { return _own.AsReadOnly(); } }

        /// <summary>A load this copy measured itself (seconds of wall clock). Bad numbers and short blips are ignored;
        /// one longer than the ceiling (a computer that slept) counts as the ceiling.</summary>
        public bool NoteOwn(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < MinLoad) return false;
            _own.Add(Math.Min(seconds, Ceiling));
            while (_own.Count > Keep) _own.RemoveAt(0);
            return true;
        }

        /// <summary>The other side's longest load from its keep-alive. The host keeps the largest any player said
        /// since it was last forgotten (ForgetPeer); a bad number is ignored.</summary>
        public void NotePeer(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return;
            _peer = Math.Max(_peer, Math.Min(seconds, Ceiling));
        }

        /// <summary>Forget the other side's number (a new session).</summary>
        public void ForgetPeer() { _peer = 0; }

        /// <summary>The limit for a wait whose fixed value was <paramref name="floor"/> seconds.</summary>
        public double Scale(double floor)
        {
            if (!Enabled()) return floor;
            return Of(floor, Longest);
        }

        /// <summary>The rule itself: max(floor, min(Ceiling, Factor x longest)).</summary>
        public static double Of(double floor, double longest)
        {
            if (double.IsNaN(longest) || longest <= 0) return floor;
            return Math.Max(floor, Math.Min(Ceiling, Factor * longest));
        }

        /// <summary>The file text: this copy's own loads, one number per line, oldest first.</summary>
        public string Write() { return string.Join("\n", _own.Select(s => s.ToString("0.#", CultureInfo.InvariantCulture)).ToArray()) + "\n"; }

        /// <summary>Takes the loads from a file text written by Write (bad lines are skipped); null or empty: none.</summary>
        public void Read(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            foreach (string line in text.Split('\n'))
            {
                double s;
                if (double.TryParse(line.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out s)) NoteOwn(s);
            }
        }

        /// <summary>"about 3 min" / "about 45 s" for a line in the mod window.</summary>
        public static string Say(double seconds)
        {
            if (seconds >= 90) return "about " + Math.Round(seconds / 60).ToString(CultureInfo.InvariantCulture) + " min";
            return "about " + ((int)Math.Round(seconds)).ToString(CultureInfo.InvariantCulture) + " s";
        }
    }
}
