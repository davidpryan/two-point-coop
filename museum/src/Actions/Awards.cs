using System;
using HarmonyLib;
using TPS.Game;

namespace TpmCoop
{
    /// <summary>Batch 31a: end-of-year awards (<c>EndOfYearAwards</c>) are the host's.
    ///
    /// Before: <c>OnYearEnd(year)</c> ran on every copy at its own year end and called <c>CalculateAwards</c>, which draws with
    /// RandomUtils over each copy's own MuseumStatsManager values, so the placings (<c>AwardData</c>, five bools) could differ.
    /// <c>GiveRewards</c> (trophy items through the static <c>GiveReward</c>, an InventoryItem_Item each) ran on each copy when
    /// its own player closed the ceremony (<c>CloseAwardsMenu</c>) or answered the inbox message (<c>OnMessageChoice</c>), so the
    /// items came at different times, with local ids, and both players' closes could each give them.
    ///
    /// Now:
    ///   decision awards.year (seeded, HostOnly): int year, then the host's AwardData (5 bools) after its OnYearEnd. A client's own
    ///       OnYearEnd is skipped (HostOnly.Pre); the host's is replayed under the host's seed, and <c>CalculateAwards</c>'s
    ///       postfix overwrites the client's result with the host's placings before the rest of OnYearEnd (the awards message)
    ///       reads them. The calculation itself still runs on the client, in case it has side effects [guess].
    ///   decision awards.reward (seeded, HostOnly, id counter pinned): the host's AwardData. A client's own GiveRewards is
    ///       skipped; the host's is replayed, so the trophy items get the host's ids. Given at most once per year-end per copy
    ///       (<see cref="_given"/>, also checked before the native <c>_rewardsGiven</c> flag, whose reset point is not known).
    ///   op awards.claim (client request, no args): a client whose player closes the ceremony (its GiveRewards, skipped) asks the
    ///       host to give the rewards, so it does not matter which player closes first. The host runs GiveRewards (a no-op when
    ///       already given), which emits awards.reward. The replayed op itself does nothing on the client.
    /// Money: if GiveRewards also pays money, the client's replay pays it too, but the host's balance overwrites the client's on
    /// every host state (4 Hz), so it is not kept twice. The ceremony UI stays local on both screens. Not live-tested.</summary>
    public static class Awards
    {
        /// <summary>The host's placings while a client replays awards.year (read by the CalculateAwards postfix).</summary>
        internal static bool HasPending;
        internal static EndOfYearAwards.Data Pending;

        /// <summary>Rewards of the current year-end already given on this copy (reset by each OnYearEnd and a level load).</summary>
        internal static bool _given;

        public static void Register()
        {
            HostOnly.On("awards.year", (sub, r) =>
            {
                int year = r.I();
                var d = Read(r);
                var m = EndOfYearAwards.Instance;
                if (m == null) { CoopPlugin.Say("[coop] awards " + year + ": no EndOfYearAwards here, skipped"); return; }
                Pending = d; HasPending = true;
                try { m.OnYearEnd(year); }
                finally { HasPending = false; }
                Set(m, d);   // also when OnYearEnd returned before CalculateAwards (awards off on this copy) [guess]
                CoopPlugin.Say("[coop] awards " + year + " from the host: " + Text(d));
            });
            HostOnly.On("awards.reward", (sub, r) =>
            {
                var d = Read(r);
                var m = EndOfYearAwards.Instance;
                if (m == null) { CoopPlugin.Say("[coop] awards rewards: no EndOfYearAwards here, skipped"); return; }
                if (_given) { CoopPlugin.Say("[coop] awards rewards already given on this copy, skipped"); return; }
                Set(m, d);
                m._rewardsGiven = false;   // the host gave them, so this copy gives them once now, whatever its own flag says
                m.GiveRewards();
                CoopPlugin.Say("[coop] awards rewards from the host: " + Text(d));
            });
            ActionRegistry.OnOp("awards.claim", Sys.H(ApplyClaim));
        }

        static bool ApplyClaim(TwoPointCoop.Core.Coop.PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (replay) return true;   // the rewards come as awards.reward
            var m = EndOfYearAwards.Instance;
            if (m == null) { refuse = "no awards in this museum"; return false; }
            if (_given) return true;   // the host's player or an earlier claim got them already: nothing to do
            m.GiveRewards();           // HostOnly: emits awards.reward
            return true;
        }

        internal static void Reset() { _given = false; HasPending = false; }

        internal static void Write(Sys.W w, EndOfYearAwards.Data d)
        {
            w.B(d.MuseumOfTheYear).B(d.BestWorkplace).B(d.GuestsChoice).B(d.RisingStar).B(d.DiscoveryOfTheYear);
        }

        static EndOfYearAwards.Data Read(Sys.R r)
        {
            var d = new EndOfYearAwards.Data();
            d.MuseumOfTheYear = r.B(); d.BestWorkplace = r.B(); d.GuestsChoice = r.B(); d.RisingStar = r.B(); d.DiscoveryOfTheYear = r.B();
            return d;
        }

        internal static void Set(EndOfYearAwards m, EndOfYearAwards.Data d)
        {
            try { m.AwardData = d; }
            catch (Exception ex) { CoopPlugin.Error("awards set", ex); }
        }

        internal static string Text(EndOfYearAwards.Data d)
        {
            return "museum=" + (d.MuseumOfTheYear ? 1 : 0) + " workplace=" + (d.BestWorkplace ? 1 : 0) + " guests=" + (d.GuestsChoice ? 1 : 0)
                + " rising=" + (d.RisingStar ? 1 : 0) + " discovery=" + (d.DiscoveryOfTheYear ? 1 : 0);
        }
    }

    /// <summary>Year end: host-only, emitted with the host's placings (awards.year). Target needs a patchcheck run.</summary>
    [HarmonyPatch(typeof(EndOfYearAwards), nameof(EndOfYearAwards.OnYearEnd))]
    static class Awards_YearEnd
    {
        static bool Prefix(EndOfYearAwards __instance, out HostOnly.St __state)
        {
            bool run = HostOnly.Pre(out __state);
            if (run && !DecisionHub.ClientLive) Awards._given = false;   // host (or solo): a new year-end, rewards not given yet
            // batch 37a: the GiveRewards postfix sends awards.reward only when the native flag was clear; a new year-end clears it
            if (run && DecisionHub.HostLive) { try { __instance._rewardsGiven = false; } catch (Exception) { } }
            if (run && HostOnly.Replaying) Awards._given = false;        // client: the host's year-end replayed
            return run;
        }
        static void Postfix(EndOfYearAwards __instance, int year, HostOnly.St __state)
        {
            if (!__state.Emit) return;
            try
            {
                var w = new Sys.W().I(year);
                Awards.Write(w, __instance.AwardData);
                HostOnly.Post(__state, "awards.year", Sys.S(year), w);
            }
            catch (Exception ex) { CoopPlugin.Error("awards year emit", ex); }
        }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }

    /// <summary>Client replay of awards.year: the host's placings replace the client's own draw. Target needs a patchcheck run.</summary>
    [HarmonyPatch(typeof(EndOfYearAwards), nameof(EndOfYearAwards.CalculateAwards))]
    static class Awards_Calculate
    {
        static void Postfix(EndOfYearAwards __instance)
        {
            if (!Awards.HasPending || !HostOnly.Replaying) return;
            Awards.Set(__instance, Awards.Pending);
        }
    }

    /// <summary>Rewards: host-only, given once per year-end (awards.reward); a client's close asks the host (awards.claim).
    /// Target needs a patchcheck run.</summary>
    [HarmonyPatch(typeof(EndOfYearAwards), nameof(EndOfYearAwards.GiveRewards))]
    static class Awards_GiveRewards
    {
        static bool Prefix(EndOfYearAwards __instance, out HostOnly.St __state)
        {
            __state = default(HostOnly.St);
            _ran = false;
            if (Awards._given) return false;   // this year-end's rewards are already on this copy
            if (DecisionHub.ClientLive && !HostOnly.Replaying)
            {
                // the client's player closed the ceremony or answered the message: the host gives the rewards to both copies
                if (!MuseumBridge.Applying && BuildNet.Request(BuildNet.Op("awards.claim"))) CoopPlugin.Say("[coop] awards rewards asked from the host");
                return false;
            }
            if (!HostOnly.Pre(out __state)) return false;
            // Batch 37a: _given is reset by a level load, the native flag comes from the save. A close or awards.claim after a
            // load (the message still in the inbox) ran the native no-op here but emitted awards.reward, and every client
            // (which clears its native flag for the replay) gave the trophies a second time.
            _nativeBefore = false;
            try { _nativeBefore = __instance._rewardsGiven; } catch (Exception) { }
            _ran = true;
            return true;
        }
        static bool _ran, _nativeBefore;
        static void Postfix(EndOfYearAwards __instance, HostOnly.St __state)
        {
            if (!_ran) return;   // skipped above (already given, a client's own close, or HostOnly refused): nothing was given
            _ran = false;
            Awards._given = true;
            try { __instance._rewardsGiven = true; } catch (Exception) { }
            if (!__state.Emit) return;
            if (_nativeBefore) { CoopPlugin.Say("[coop] awards rewards were already given in this save: not sent again"); return; }
            try
            {
                var w = new Sys.W();
                Awards.Write(w, __instance.AwardData);
                HostOnly.Post(__state, "awards.reward", "", w);
            }
            catch (Exception ex) { CoopPlugin.Error("awards reward emit", ex); }
        }
        static void Finalizer(HostOnly.St __state) { HostOnly.End(__state); }
    }
}
