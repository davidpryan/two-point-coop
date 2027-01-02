using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Core;
using TwoPointCoop.Mod.Probes;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Bridge
{
    // Sweep 29 (research and marketing). [IL] only: built from the decompile, never run in the game.
    //   * "rpts" (S29-R3): research progress was never mirrored; each copy's own sim moved the bar, and a client's replays no longer add
    //     points (S29-R1). Every 10 s the host sends the projects whose ResearchedPoints changed (every 6th send all of them that are
    //     under way); a client sets them, held under ResearchHold.Cap (the completion stays the host's "research" decision).
    //   * "cend" (S29-R2): a campaign's natural end ran on each copy's own day count (MarketingCampaignComponent.OnTimelineUpdated
    //     counts a day only while staff work in the room, so copies drift). The host's EndCampaign(false) is sent (item NetId); a client's
    //     own is blocked outside that decision.
    //   * "cdays" (S29-R2): with "rpts", the host's days remaining per running campaign (item NetId, days); a client writes them.

    internal static class SimMirrorDomains { public const string ResearchPoints = "rpts", CampaignEnd = "cend", CampaignDays = "cdays"; }

    /// <summary>Host: last sent value per key, to send only what changed.</summary>
    internal sealed class SentFloats
    {
        readonly Dictionary<string, float> _sent = new Dictionary<string, float>(StringComparer.Ordinal);
        public bool Changed(string k, float v, bool full)
        {
            float old;
            bool known = _sent.TryGetValue(k, out old);
            if (!known && v <= 0f) return false;   // never sent and nothing yet: every copy starts there
            if (!full && known && Math.Abs(old - v) < 0.01f) return false;
            _sent[k] = v;
            return true;
        }
        public void Forget(string k) { if (k != null) _sent.Remove(k); }
        public void Clear() { _sent.Clear(); }
    }

    public sealed partial class GameBridge
    {
        readonly SentFloats _resBook = new SentFloats(), _campBook = new SentFloats();
        float _nextResMirror;
        int _resMirrorTick;

        /// <summary>Client: inside the host's campaign end (Bridge_EndCampaign lets EndCampaign(false) run).</summary>
        internal static bool CampaignEnding;

        // S66-2: the career mirror's research bookkeeping (CareerMirror.cs) belongs to the level it was made in. It was keyed by the metagame
        // object only, which a client keeps across the host's level changes, so a project a host decision completed in one level stayed
        // "never taken back" in the next one even when the host's new level (another career or sandbox save) lacked it.
        void ResearchMirrorReset() { _resBook.Clear(); _campBook.Clear(); _nextResMirror = 0f; _resMirrorTick = 0; _researchDecided.Clear(); _researchMirrored.Clear(); _researchDecidedFor = null; }

        /// <summary>Host, every frame: research points and campaign days, every 10 s (all of them every 6th send).</summary>
        internal void SimResearchMirrorTick(float now)
        {
            if (_nextResMirror == 0f) _nextResMirror = now + 5f;   // S33-5: 5 s after SimItemsTick (both every 10 s), not in the same frame
            if (now < _nextResMirror || !SimGate.HostReports || Game.Level == null) return;
            _nextResMirror = now + 10f;
            try
            {
                bool full = ++_resMirrorTick % 6 == 0;
                var rm = Game.Level.ResearchManager;
                var projects = rm == null ? null : Refl.Get(rm, "_projects") as Dictionary<ResearchProjectDefinition, ResearchProject>;
                if (projects != null)
                {
                    var w = new W(); var lines = new List<KeyValuePair<string, float>>();
                    foreach (var kv in projects)
                    {
                        ResearchProject p = kv.Value;
                        if (p == null || p.Definition == null || p.IsComplete()) continue;
                        string def = Defs.Name(p.Definition);
                        if (def == "") continue;
                        if (_resBook.Changed(def, p.ResearchedPoints, full)) lines.Add(new KeyValuePair<string, float>(def, p.ResearchedPoints));
                    }
                    if (lines.Count > 0)
                    {
                        w.I(lines.Count);
                        foreach (var l in lines) w.S(l.Key).F(l.Value);
                        SimGate.HostEmit(SimMirrorDomains.ResearchPoints, "p", w.ToArray());
                    }
                }
                var days = new List<KeyValuePair<int, int>>();
                foreach (Room r in SyncedRooms(Game.WorldState, Game.Level))
                {
                    if (r.FloorPlan == null) continue;
                    foreach (RoomItem it in r.FloorPlan.Items)
                    {
                        var c = it.GetComponent<MarketingCampaignComponent>();
                        if (c == null || c.ActiveCampaign == null) continue;
                        int id = Ids.IdOf(it); if (id == 0) continue;
                        // every running campaign every tick (few items): a day counts down only while staff are in the room, decided on each copy,
                        // so a client can drift while the host's value stands still, and slow.campaigns would resync after 30 s (S30-2)
                        if (_campBook.Changed(Inv.S(id), c.TimeRemainingInDays, true)) days.Add(new KeyValuePair<int, int>(id, c.TimeRemainingInDays));
                    }
                }
                if (days.Count > 0)
                {
                    var w = new W().I(days.Count);
                    foreach (var d in days) w.I(d.Key).I(d.Value);
                    SimGate.HostEmit(SimMirrorDomains.CampaignDays, "d", w.ToArray());
                }
            }
            catch (Exception ex) { Log.Error("SimResearchMirrorTick", ex); }
        }

        // rpts: count, then (project definition, points)
        void ApplyResearchPointsDecision(byte[] payload)
        {
            var r = new R(payload);
            var rm = Game.Level == null ? null : Game.Level.ResearchManager;
            int n = r.I(), applied = 0;
            for (int i = 0; i < n; i++)
            {
                string def = r.S(); float host = r.F();
                var d = Defs.Find<ResearchProjectDefinition>(def);
                ResearchProject p = d == null || rm == null ? null : rm.GetProject(d);
                if (p == null || p.IsComplete()) continue;
                // held under the cap like the client's own points (ResearchHold): reaching the total is the host's "research" decision
                float v = Math.Min(Math.Max(host, 0f), d.ResearchPoints * ResearchHold.Cap);
                if (Math.Abs(p.ResearchedPoints - v) < 0.01f) continue;
                p.ResearchedPoints = v;
                applied++;
            }
            if (applied > 0) Sim.Counters.Applied(SimMirrorDomains.ResearchPoints);
        }

        // cdays: count, then (item NetId, days remaining)
        void ApplyCampaignDaysDecision(byte[] payload)
        {
            var r = new R(payload);
            int n = r.I(), applied = 0;
            for (int i = 0; i < n; i++)
            {
                int id = r.I(), days = r.I();
                RoomItem it = Find<RoomItem>(id);
                var c = it == null ? null : it.GetComponent<MarketingCampaignComponent>();
                if (c == null || c.ActiveCampaign == null || days <= 0 || c.TimeRemainingInDays == days) continue;
                Refl.Set(c, "_timeRemainingInDays", days);
                var h = c.OnTimeRemainingChanged;
                if (h != null) { try { h(); } catch (Exception ex) { Log.Error("campaign OnTimeRemainingChanged", ex); } }
                applied++;
            }
            if (applied > 0) Sim.Counters.Applied(SimMirrorDomains.CampaignDays);
        }

        /// <summary>Host: a campaign ended on its timer.</summary>
        internal void EmitCampaignEnd(RoomItem item)
        {
            int id = Ids.IdOf(item);
            if (id == 0) return;
            _campBook.Forget(Inv.S(id));
            SimGate.HostEmit(SimMirrorDomains.CampaignEnd, Inv.S(id), new W().I(id).ToArray());
        }

        // cend: item NetId
        void ApplyCampaignEndDecision(byte[] payload)
        {
            int id = new R(payload).I();
            RoomItem it = Find<RoomItem>(id);
            var c = it == null ? null : it.GetComponent<MarketingCampaignComponent>();
            if (c == null || c.ActiveCampaign == null) { Sim.Counters.Skipped(SimMirrorDomains.CampaignEnd); Log.Write("BRIDGE sim: campaign end for item net=" + id + ": " + (c == null ? "no marketing item here" : "no campaign running here")); return; }
            CampaignEnding = true;
            try { c.EndCampaign(false); }
            finally { CampaignEnding = false; }
            Sim.Counters.Applied(SimMirrorDomains.CampaignEnd);
            Log.Write("BRIDGE sim: campaign on item net=" + id + " ended (host)");
        }

        bool ApplyMirrorDecision(string domain, byte[] payload)
        {
            switch (domain)
            {
                case SimMirrorDomains.ResearchPoints: ApplyResearchPointsDecision(payload); return true;
                case SimMirrorDomains.CampaignDays: ApplyCampaignDaysDecision(payload); return true;
                case SimMirrorDomains.CampaignEnd: ApplyCampaignEndDecision(payload); return true;
                default: return false;
            }
        }
    }

    /// <summary>MarketingCampaignComponent.OnTimelineUpdated (S32-4). The game ends a campaign only when its day count reaches exactly 0;
    /// a client's own end is blocked (Bridge_EndCampaign: the host's "cend"), so its count would go on below 0. Client: at 0 (or
    /// below) with a campaign running, the day is skipped, so the count stays at 0 until the host's cend (or cdays) comes.</summary>
    [HarmonyPatch] static class Bridge_SimCampaignDay
    {
        static MethodBase TargetMethod() { return P.Find(typeof(MarketingCampaignComponent), "OnTimelineUpdated"); }
        static bool Prefix(MarketingCampaignComponent __instance, ref int ____timeRemainingInDays)
        {
            try
            {
                if (!ResearchGate.ClientInLevel || __instance.ActiveCampaign == null || ____timeRemainingInDays > 0) return true;
                ____timeRemainingInDays = 0;
                return false;
            }
            catch (Exception ex) { Log.Error("Bridge_SimCampaignDay", ex); return true; }
        }
    }
}
