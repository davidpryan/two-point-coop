using System.Diagnostics;
using System.Globalization;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>What co-op costs in the running game: time per frame, on average and at worst, for one part (the session and the bridge, the
    /// interface). A part that runs several times a frame (OnGUI) counts as one. Main thread only; no garbage per frame.</summary>
    public sealed class CostMeter
    {
        readonly string _name;
        readonly Stopwatch _w = new Stopwatch();
        int _frame = -1, _frames, _slow;
        double _this, _sum, _worst;
        int _depth;
        /// <summary>A frame above this counts as a stutter (half of a 60 fps frame).</summary>
        public const double SlowMs = 8;

        public CostMeter(string name) { _name = name; }

        public int Frames { get { return _frames; } }
        public double Worst { get { return _worst > _this ? _worst : _this; } }
        public double Average { get { return _frames == 0 ? 0 : (_sum + _this) / _frames; } }
        public int Slow { get { return _slow + (_this > SlowMs ? 1 : 0); } }

        public void Begin(int frame)
        {
            if (_depth++ > 0) return;
            if (frame != _frame) { Close(); _frame = frame; _frames++; }
            _w.Reset(); _w.Start();
        }

        public void End()
        {
            if (_depth == 0 || --_depth > 0) return;
            _w.Stop(); Add(_w.Elapsed.TotalMilliseconds);
        }

        public void Add(double ms) { _this += ms; }

        void Close()
        {
            _sum += _this; if (_this > _worst) _worst = _this;
            if (_this > SlowMs) _slow++;
            _this = 0;
        }

        /// <summary>"interface 0.21 ms a frame (worst 3.4, 0 over 8 ms, 5400 frames)".</summary>
        public override string ToString()
        {
            var c = CultureInfo.InvariantCulture;
            return _name + " " + Average.ToString("0.00", c) + " ms a frame (worst " + Worst.ToString("0.0", c) + ", " + Slow + " over " + SlowMs.ToString("0", c) + " ms, " + _frames + " frames)";
        }

        public void Reset() { _frame = -1; _frames = _slow = 0; _this = _sum = _worst = 0; _depth = 0; }
    }
}
