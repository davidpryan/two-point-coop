using System;
using System.Collections.Generic;
using TwoPointCoop.Core.Coop;

namespace TpcCoop
{
    /// <summary>Apply handlers by ActionKind, Campus-only actions by op (ActionKind.GameSpecific + Args["op"]), and decision
    /// domains. One table per bridge (the Museum mod's registry is static; this one is an instance so tests can run several
    /// bridges in one process).</summary>
    public sealed class ActionTable
    {
        readonly Dictionary<ActionKind, ActionHandler> _byKind = new Dictionary<ActionKind, ActionHandler>();
        readonly Dictionary<string, ActionHandler> _byOp = new Dictionary<string, ActionHandler>(StringComparer.Ordinal);
        readonly Dictionary<string, DecisionHandler> _decisions = new Dictionary<string, DecisionHandler>(StringComparer.Ordinal);

        public void On(ActionKind kind, ActionHandler h)
        {
            if (kind == ActionKind.GameSpecific) throw new ArgumentException("use OnOp for GameSpecific actions");
            _byKind[kind] = h;
        }
        public void OnOp(string op, ActionHandler h) { _byOp[op] = h; }
        public void OnDecision(string domain, DecisionHandler h) { _decisions[domain] = h; }

        public bool TryGet(PlayerAction a, out ActionHandler h)
        {
            if (a.Kind == ActionKind.GameSpecific) return _byOp.TryGetValue(a.Get("op"), out h);
            return _byKind.TryGetValue(a.Kind, out h);
        }

        public bool TryGetDecision(string domain, out DecisionHandler h) { return _decisions.TryGetValue(domain ?? "", out h); }

        public int Count { get { return _byKind.Count + _byOp.Count; } }

        public static string Describe(PlayerAction a)
        {
            return a.Kind == ActionKind.GameSpecific ? "op '" + a.Get("op") + "'" : a.Kind.ToString();
        }

        /// <summary>A GameSpecific action with that op and key/value args.</summary>
        public static PlayerAction Op(string op, params string[] kv)
        {
            var a = new PlayerAction { Kind = ActionKind.GameSpecific };
            a.Args["op"] = op;
            for (int i = 0; i + 1 < kv.Length; i += 2) a.Args[kv[i]] = kv[i + 1];
            return a;
        }
    }
}
