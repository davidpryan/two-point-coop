using System.Collections.Generic;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>Client side of "+1 / -1" buttons whose request carries an ABSOLUTE target (game speed, electricity units, extra staff
    /// slots). The client's own value only moves when the host's replay arrives, so a second click before that sent the same target
    /// again and the click was lost (three quick clicks = one step on any link slower than the clicks). The last target sent is the
    /// base for the next click until the local value catches up with it, or it goes stale (a refusal or a lost answer). Game-free.</summary>
    public sealed class PendingTargets
    {
        sealed class Entry { public int Value; public double At; }
        readonly Dictionary<string, Entry> _sent = new Dictionary<string, Entry>();
        readonly double _hold;

        public PendingTargets(double holdSeconds = 2.0) { _hold = holdSeconds; }

        public int Count { get { return _sent.Count; } }

        /// <summary>The value the next step starts from: the last target sent for this key while it is still on its way, else the current value.</summary>
        public int Base(string key, int current, double now)
        {
            Entry e;
            if (key == null || !_sent.TryGetValue(key, out e)) return current;
            if (e.Value == current || now - e.At > _hold || now < e.At) { _sent.Remove(key); return current; }
            return e.Value;
        }

        /// <summary>A target was sent for this key.</summary>
        public void Note(string key, int target, double now) { if (key != null) _sent[key] = new Entry { Value = target, At = now }; }

        /// <summary>The request for this key was refused: the next click starts from the real value again.</summary>
        public void Forget(string key) { if (key != null) _sent.Remove(key); }

        public void Clear() { _sent.Clear(); }
    }
}
