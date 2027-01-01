using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>Batch 30c: the client side of a request's life after it is sent. Every client request goes out through
    /// <see cref="BuildNet.Request"/> or <see cref="MuseumBridge.Gate"/>; Core's session answers each one exactly once through
    /// ActionRefused (a host refusal, no answer after a retry, a reload or resync, the link lost, not in step, host away), so the
    /// refusal is handled here in one place:
    /// - one toast with the reason in plain words (CoopText.RefusedText), except the silent "already leaving" fire repeat
    ///   (Hospital's runner already skipped it; Museum's toasted it);
    /// - for the ops a client runs on its own copy first and only then sends (the inspector toggles, staff jobs, a staff drop,
    ///   a stage or lecture pick, a perk sale's money), the toast says the change stays on this copy only, since nothing undoes it;
    /// - a refused hire whose applicant is gone on the host is dropped here too (StaffSync.OnRefused);
    /// - the repeat guard forgets the refused request, so trying again at once is sent.
    /// The repeat guard drops a request identical to the one sent just before it (same kind and args, within
    /// <see cref="RepeatMs"/>): a double click on a menu button sent two requests, and some of them the host takes twice
    /// (a second hire of the applicant the same player just hired was accepted, a second loan, a second upgrade). Only the
    /// immediately previous request is compared, so on-off-on toggles always go out; ops whose repeats are meant
    /// (<see cref="Repeatable"/>: a +1 step, a second perk sale of the same price, a dice spin) are never dropped.
    /// Not live-tested.</summary>
    public static class ClientRequests
    {
        const int RepeatMs = 400;
        static readonly HashSet<string> Repeatable = new HashSet<string>(StringComparer.Ordinal) { "staff.count", "inv.cash", "dice.spin" };
        static string _lastSig;
        static int _lastAt;
        static int _dropped;

        /// <summary>A level load or a new session: nothing sent before counts as a repeat.</summary>
        internal static void Reset() { _lastSig = null; }

        internal static string Sig(PlayerAction a)
        {
            if (a == null) return "";
            var sb = new StringBuilder();
            sb.Append((int)a.Kind);
            foreach (var kv in a.Args.OrderBy(k => k.Key, StringComparer.Ordinal)) sb.Append('|').Append(kv.Key).Append('=').Append(kv.Value);
            if (a.Blob != null)   // a room's plan travels here: two different rooms can have equal args
            {
                uint h = 2166136261;
                foreach (byte x in a.Blob) h = unchecked((h ^ x) * 16777619);
                sb.Append("|blob=").Append(a.Blob.Length).Append(':').Append(h);
            }
            return sb.ToString();
        }

        /// <summary>Client, before sending: true when this request repeats the one sent just before it (the caller skips the
        /// game's code as if it had been sent).</summary>
        internal static bool Repeat(PlayerAction a)
        {
            if (a == null) return false;
            if (a.Kind == ActionKind.GameSpecific && Repeatable.Contains(a.Get("op") ?? "")) { _lastSig = null; return false; }
            string sig = Sig(a);
            int now = Environment.TickCount;
            if (sig == _lastSig && unchecked(now - _lastAt) >= 0 && unchecked(now - _lastAt) < RepeatMs)
            {
                int n = ++_dropped;
                if (n <= 30 || n % 100 == 0) CoopPlugin.Say("[coop] request " + a.Kind + (a.Kind == ActionKind.GameSpecific ? " " + a.Get("op") : "") + " repeated within " + RepeatMs + " ms: not sent again (" + n + " so far)");
                return true;
            }
            _lastSig = sig; _lastAt = now;
            return false;
        }

        /// <summary>Batch 41b (the 31c open note): the refusal the host would give for a permission this player lacks, or null. Checked
        /// on the client before a request is sent, against the permissions the host last sent (PlayerInfo.Perms) and the same rule
        /// (SessionOptions.CategoryOf), so the game's code is skipped and the player is told at once instead of after a round trip.
        /// Not for Local ops: their change is already on screen when they are sent, and the host's refusal brings the restore.</summary>
        internal static string LocalDeny(PlayerAction a) { return LocalDeny(a, false); }

        /// <summary>Batch 41c: <paramref name="local"/> also checks Local ops, for the prefixes that stop such a change before the game
        /// makes it (<see cref="Denied"/>).</summary>
        internal static string LocalDeny(PlayerAction a, bool local)
        {
            try
            {
                var s = Runner.Session;
                if (a == null || s == null || s.Role != Role.Client || s.LocalIndex <= 0 || (!local && IsLocalFirst(a))) return null;
                var o = s.Options;
                string deny = Permissions.Deny(a, s.PermissionsOf(s.LocalIndex), o == null ? null : o.CategoryOf, o == null ? null : o.DescribeCategory);
                if (deny != null) { int n = ++_denied; if (n <= 30 || n % 100 == 0) CoopPlugin.Say("[coop] request " + a.Kind + (a.Kind == ActionKind.GameSpecific ? " " + a.Get("op") : "") + " not sent: " + deny + " (" + n + " so far)"); }
                return deny;
            }
            catch (Exception) { return null; }   // the host still checks
        }
        static int _denied;

        /// <summary>Batch 41c: prefix of a Local op's UI hook (the game changes this copy first, then the postfix sends it). True when
        /// this client lacks the op's permission: the refusal toast shows and the prefix skips the game's code, so nothing changes
        /// here and no restore is needed. Pass the result to the postfix as __state so it sends nothing.</summary>
        internal static bool Denied(string op)
        {
            try
            {
                if (!Sys.Active || !Runner.IsClient) return false;
                var a = BuildNet.Op(op);
                string deny = LocalDeny(a, true);
                if (deny == null) return false;
                OnRefused(a, deny);
                return true;
            }
            catch (Exception) { return false; }   // the host still checks
        }

        internal static bool IsLocalFirst(PlayerAction a)
        {
            var o = OpTable.Of(a);   // batch 31c: one list (OpTable Local), so the toast and RestoreIfShown agree
            return o != null && o.Local;
        }

        /// <summary>The toast for a refused request, or null for none.</summary>
        internal static string RefusalToast(PlayerAction a, string reason)
        {
            if (a == null || CoopText.IsSilentRefusal(a, reason)) return null;
            string label = null;
            try { label = OpTable.Label(a); } catch (Exception) { }
            string t = CoopText.RefusedText(a, reason, label);
            if (IsLocalFirst(a)) t += " (the change stays on your screen only until the next resync)";
            return t;
        }

        /// <summary>Session ActionRefused (every refused, unanswered or dropped request of this copy).</summary>
        internal static void OnRefused(PlayerAction a, string reason)
        {
            if (a == null) return;
            CoopPlugin.Say("[coop] action " + a.Kind + (a.Kind == ActionKind.GameSpecific ? " " + a.Get("op") : "") + " refused: " + reason);
            try { if (_lastSig != null && _lastSig == Sig(a)) _lastSig = null; } catch (Exception) { }
            try { string t = RefusalToast(a, reason); if (t != null) Ui.CoopUi.Toast(t, ToastKind.Error); } catch (Exception) { }
            try { StaffSync.OnRefused(a, reason); } catch (Exception ex) { CoopPlugin.Error("refusal: staff", ex); }
        }
    }
}
