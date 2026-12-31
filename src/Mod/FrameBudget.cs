using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using TwoPointCoop.Core.Coop;
using UnityEngine;

namespace TwoPointCoop.Mod
{
    /// <summary>
    /// Sweep 35 (S35-F1): where a slow frame's time went. The mod's own per-frame work is split into sections (session, net, apply,
    /// decide, hoststate, entities, digest, snapshot, pump, sim, bot, ui, log). Enter/Exit switch the running section; time is
    /// exclusive (a Digest() inside the bot step counts as digest, not bot). Everything else in the frame is "game".
    /// The first Enter of a frame closes the previous one: its real length is Time.unscaledDeltaTime read then (the time from the
    /// previous frame's start to this one's). A closed frame of SlowFrameMs or more, in a level and not loading, logs one line:
    ///   [coop] slow frame 212 ms (mod 31.4 ms: apply 25.0, digest 4.1, session 1.2; game 180.6 ms; actions BuildRoom; decisions ispawn x3) f12345
    /// (the first 10, then at most one a minute, with the count held back). The worst frame since the last summary goes into the
    /// runner's "[coop] cost:" pass as "[coop] worst frame: ..."; the worst of the whole run into the bot's TIMING lines.
    /// Main thread only (other threads are ignored); no garbage per frame (fixed arrays; strings only when a line is written).
    /// </summary>
    internal static class FrameBudget
    {
        public enum S { Game, Session, Net, Apply, Decide, HostState, Entities, Digest, Snapshot, Pump, Sim, Bot, Ui, Log }
        static readonly string[] Names = { "game", "session", "net", "apply", "decide", "hoststate", "entities", "digest", "snapshot", "pump", "sim", "bot", "ui", "log" };
        const int N = 14;
        public const double SlowFrameMs = 100;
        const int FreeLines = 10;
        const double LineEverySeconds = 60;
        const int MaxTags = 4;

        static readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;
        static int _main = -1;
        static int _cur;            // running section (0 = game)
        static int _depth;
        static long _mark;
        static int _frame = int.MinValue;
        static bool _prevLoading = true;

        /// <summary>One frame's figures: section ticks and the action kinds / decision domains applied in it.</summary>
        sealed class Rec
        {
            public readonly long[] Ticks = new long[N];
            public readonly string[] Actions = new string[MaxTags], Decisions = new string[MaxTags];
            public readonly int[] ActionN = new int[MaxTags], DecisionN = new int[MaxTags];
            public int Actionc, Decisionc;
            public double Ms; public int Frame; public bool Set;

            public void Clear()
            {
                Array.Clear(Ticks, 0, N);
                for (int i = 0; i < MaxTags; i++) { Actions[i] = Decisions[i] = null; ActionN[i] = DecisionN[i] = 0; }
                Actionc = Decisionc = 0; Ms = 0; Frame = 0; Set = false;
            }

            public void CopyFrom(Rec o)
            {
                Array.Copy(o.Ticks, Ticks, N);
                Array.Copy(o.Actions, Actions, MaxTags); Array.Copy(o.Decisions, Decisions, MaxTags);
                Array.Copy(o.ActionN, ActionN, MaxTags); Array.Copy(o.DecisionN, DecisionN, MaxTags);
                Actionc = o.Actionc; Decisionc = o.Decisionc; Ms = o.Ms; Frame = o.Frame; Set = o.Set;
            }

            public long Mod { get { long t = 0; for (int i = 1; i < N; i++) t += Ticks[i]; return t; } }
        }

        static readonly Rec _now = new Rec(), _worstPeriod = new Rec(), _worstRun = new Rec();
        static int _slowPeriod, _slowRun, _lines, _held;
        static long _nextLineAt;
        static readonly StringBuilder _sb = new StringBuilder(256);
        static readonly int[] _order = new int[N];
        static readonly Dictionary<int, string> _kindNames = new Dictionary<int, string>();

        /// <summary>Starts a section; returns the token for Exit. Cheap: one timestamp, one frame number.</summary>
        public static int Enter(S s)
        {
            if (_main < 0) _main = Thread.CurrentThread.ManagedThreadId;
            else if (Thread.CurrentThread.ManagedThreadId != _main) return -1;
            long t = Stopwatch.GetTimestamp();
            Roll();
            _now.Ticks[_cur] += t - _mark;
            _mark = t;
            int prev = _cur;
            _cur = (int)s; _depth++;
            return prev;
        }

        public static void Exit(int token)
        {
            if (token < 0 || _depth == 0 || Thread.CurrentThread.ManagedThreadId != _main) return;
            long t = Stopwatch.GetTimestamp();
            _now.Ticks[_cur] += t - _mark;
            _mark = t;
            _cur = token; _depth--;
        }

        /// <summary>An action applied this frame (host apply or client replay).</summary>
        public static void NoteAction(ActionKind k)
        {
            if (_depth == 0 || Thread.CurrentThread.ManagedThreadId != _main) return;
            string name;
            if (!_kindNames.TryGetValue((int)k, out name)) { name = k.ToString(); _kindNames[(int)k] = name; }
            Tag(_now.Actions, _now.ActionN, ref _now.Actionc, name);
        }

        /// <summary>A host decision applied this frame (domain such as "ispawn").</summary>
        public static void NoteDecision(string domain)
        {
            if (_depth == 0 || domain == null || Thread.CurrentThread.ManagedThreadId != _main) return;
            Tag(_now.Decisions, _now.DecisionN, ref _now.Decisionc, domain);
        }

        static void Tag(string[] names, int[] counts, ref int used, string name)
        {
            for (int i = 0; i < used; i++) if (string.Equals(names[i], name)) { counts[i]++; return; }
            if (used < MaxTags) { names[used] = name; counts[used] = 1; used++; }
            else counts[MaxTags - 1]++;   // the last slot also counts the ones that did not fit ("x" is then "and others")
        }

        static void Roll()
        {
            int f;
            try { f = Time.frameCount; } catch (Exception) { return; }
            if (f == _frame) return;
            if (_depth > 0) { _depth = 0; _cur = 0; }   // a section left open in an earlier frame (cannot happen with try/finally): start clean
            bool loading = true;
            double dtMs = 0;
            try { var app = Game.App; loading = app == null || app.Level == null || app.IsLoading; dtMs = Time.unscaledDeltaTime * 1000.0; }
            catch (Exception) { }
            // only the frame just before this one has a known length; a load (and the frame it ends in) is not a hitch to explain
            if (f == _frame + 1 && !loading && !_prevLoading) Close(dtMs);
            _prevLoading = loading;
            _now.Clear();
            _frame = f;
        }

        static void Close(double ms)
        {
            _now.Ms = ms; _now.Frame = _frame; _now.Set = true;
            if (ms > _worstPeriod.Ms) _worstPeriod.CopyFrom(_now);
            if (ms > _worstRun.Ms) _worstRun.CopyFrom(_now);
            if (ms < SlowFrameMs) return;
            _slowPeriod++; _slowRun++;
            long t = Stopwatch.GetTimestamp();
            if (_lines >= FreeLines && t < _nextLineAt) { _held++; return; }
            _lines++;
            _nextLineAt = t + (long)(LineEverySeconds * Stopwatch.Frequency);
            string held = _held > 0 ? " (" + _held + " more since the last line)" : "";
            _held = 0;
            Log.Write("[coop] slow frame " + Describe(_now) + held);
        }

        /// <summary>"212 ms (mod 31.4 ms: apply 25.0, digest 4.1; game 180.6 ms; actions BuildRoom; decisions ispawn x3) f12345".</summary>
        static string Describe(Rec r)
        {
            var c = CultureInfo.InvariantCulture;
            double mod = r.Mod * MsPerTick, game = r.Ms - mod;
            if (game < 0) game = 0;
            _sb.Length = 0;
            _sb.Append(r.Ms.ToString("0", c)).Append(" ms (mod ").Append(mod.ToString("0.0", c)).Append(" ms");
            // sections of 0.1 ms or more, largest first (insertion sort over a fixed array)
            int n = 0;
            for (int i = 1; i < N; i++)
            {
                if (r.Ticks[i] * MsPerTick < 0.1) continue;
                int j = n++;
                while (j > 0 && r.Ticks[_order[j - 1]] < r.Ticks[i]) { _order[j] = _order[j - 1]; j--; }
                _order[j] = i;
            }
            for (int k = 0; k < n; k++) _sb.Append(k == 0 ? ": " : ", ").Append(Names[_order[k]]).Append(' ').Append((r.Ticks[_order[k]] * MsPerTick).ToString("0.0", c));
            _sb.Append("; game ").Append(game.ToString("0.0", c)).Append(" ms");
            Tags(" actions ", r.Actions, r.ActionN, r.Actionc);
            Tags(" decisions ", r.Decisions, r.DecisionN, r.Decisionc);
            _sb.Append(") f").Append(r.Frame);
            return _sb.ToString();
        }

        static void Tags(string head, string[] names, int[] counts, int used)
        {
            if (used == 0) return;
            _sb.Append(';').Append(head);
            for (int i = 0; i < used; i++)
            {
                _sb.Append(i == 0 ? "" : ", ").Append(names[i]);
                if (counts[i] > 1) _sb.Append(" x").Append(counts[i]);
            }
        }

        /// <summary>"worst frame: 212 ms (mod ...; game ... ms) f12345, 3 over 100 ms" for the frames since the last call, then starts
        /// a new period; "" when no frame in a level was measured.</summary>
        public static string PeriodSummary()
        {
            string s = _worstPeriod.Set ? "worst frame: " + Describe(_worstPeriod) + ", " + _slowPeriod + " over " + SlowFrameMs.ToString("0", CultureInfo.InvariantCulture) + " ms" : "";
            _worstPeriod.Clear(); _slowPeriod = 0;
            return s;
        }

        /// <summary>The same for the whole run (the bot's TIMING line); not reset.</summary>
        public static string RunSummary()
        {
            return _worstRun.Set ? "worst frame: " + Describe(_worstRun) + ", " + _slowRun + " over " + SlowFrameMs.ToString("0", CultureInfo.InvariantCulture) + " ms" : "";
        }
    }
}
