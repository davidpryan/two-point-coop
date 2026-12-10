using System;
using System.Collections.Generic;
using System.Globalization;
using TwoPointCoop.Core.Coop;

namespace TpcCoop
{
    /// <summary>A host-owned number the players can change (a fee, a budget, a slider): any player asks with op
    /// "set.&lt;name&gt;" (Args value), the host checks the range and sets it, every client mirrors it. The game side supplies
    /// a getter and a setter; the intercept on the game's setter calls <see cref="Request"/>.</summary>
    public sealed class ValueFeature : ICampusFeature
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        readonly string _name;
        readonly Func<long> _get;
        readonly Action<long> _set;
        readonly long _min, _max;

        public ValueFeature(string name, Func<long> get, Action<long> set, long min, long max)
        {
            _name = name; _get = get; _set = set; _min = min; _max = max;
        }

        public string Name { get { return _name; } }
        public string Op { get { return "set." + _name; } }
        string Key { get { return "v." + _name; } }

        public void Register(ActionTable t) { t.OnOp(Op, Apply); }

        /// <summary>Intercept helper: true when the game's own setter must be skipped (a client asked the host instead).</summary>
        public bool Request(CampusBridge b, long value) { return b.GateOp(Op, "value", value.ToString(Inv)); }

        bool Apply(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            long v;
            if (!long.TryParse(a.Get("value"), NumberStyles.Integer, Inv, out v)) { refuse = "bad " + _name; return false; }
            if (v < _min || v > _max) { refuse = _name + " must be between " + _min + " and " + _max; return false; }
            _set(v);
            return true;
        }

        public void ReadMirror(IDictionary<string, string> extra) { extra[Key] = _get().ToString(Inv); }

        public void ApplyMirror(IDictionary<string, string> extra)
        {
            string s; long v;
            if (extra.TryGetValue(Key, out s) && long.TryParse(s, NumberStyles.Integer, Inv, out v) && v != _get()) _set(v);
        }

        public void Digest(IDictionary<string, string> d) { d[_name] = _get().ToString(Inv); }
    }

    /// <summary>A Campus-only player action handled by one delegate (add a course, start a party, expel a student...).
    /// No mirror: the result travels as the replayed action itself; an optional digest reads the outcome.</summary>
    public sealed class OpFeature : ICampusFeature
    {
        readonly string _name;
        readonly Dictionary<string, ActionHandler> _ops = new Dictionary<string, ActionHandler>(StringComparer.Ordinal);
        readonly Action<IDictionary<string, string>> _digest;

        public OpFeature(string name, Action<IDictionary<string, string>> digest = null) { _name = name; _digest = digest; }

        public OpFeature With(string op, ActionHandler h) { _ops[op] = h; return this; }

        public string Name { get { return _name; } }
        public void Register(ActionTable t) { foreach (var kv in _ops) t.OnOp(kv.Key, kv.Value); }
        public void ReadMirror(IDictionary<string, string> extra) { }
        public void ApplyMirror(IDictionary<string, string> extra) { }
        public void Digest(IDictionary<string, string> d) { if (_digest != null) _digest(d); }
    }
}
