extern alias unitycore;
using System;
using System.Collections.Generic;
using System.Linq;
using TPS.Core.Entities;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>Targeted repair of placed items, instead of a whole-museum resync, when only the item count is off.
    ///
    /// Run AN: the host resynced the client 5 times for n.items, and each reload was out of step again within seconds. A reload
    /// costs the client its view and its state for tens of seconds. Here, on a client's first n.items mismatch the host emits
    /// decision items.list (at most every 30 s): every placed item that is not a creature, with id, definition, floor area,
    /// position, rotation and variation. Decisions ride the ordered stream, so when a client handles it, it has applied the same
    /// actions the host had. The client then removes items the host does not have and creates the ones it lacks (with the host's
    /// ids), as long as the difference is small (MaxFix); a larger one is left to the resync.</summary>
    public static class ItemRepair
    {
        const int MaxFix = 30;
        const float MinGap = 30f;
        static float _sentAt = -100f;

        public static void Register()
        {
            DecisionHub.On("items.list", OnList);
        }

        static float Now() { try { return unitycore::UnityEngine.Time.realtimeSinceStartup; } catch (Exception) { return 0f; } }

        /// <summary>Host: a player finished loading the museum (join or resync). Run AT: after each reload the client had the same
        /// two procedural hedges the host does not count, and session-life's digest check (525) caught it before the first
        /// mismatch asked for a repair. The list goes out about 3 s after the load instead.</summary>
        public static void HostSendAfterLoad()
        {
            if (!DecisionHub.HostLive) return;
            BuildNet.LaterFrames(180, () => HostSend(true));
        }

        /// <summary>Host: called from the digest diff hook when a client's n.items differs.</summary>
        public static void HostSend() { HostSend(false); }

        /// <summary>Host, bot only (force items-list): send now, ignoring the minimum gap.</summary>
        internal static void ForceSend() { HostSend(true); }

        static void HostSend(bool force)
        {
            if (!DecisionHub.HostLive) return;
            float now = Now();
            if (!force && now - _sentAt < MinGap && now >= _sentAt) return;
            _sentAt = now;
            try
            {
                var w = new Sys.W();
                var list = Placed();
                w.I(list.Count);
                foreach (var it in list)
                {
                    var a = new PlayerAction();
                    Items.Describe(it, it.FloorArea, a);
                    w.S(a.Get("item")).S(a.Get("def")).S(a.Get("area")).S(a.Get("lp")).S(a.Get("rot")).S(a.Get("var"));
                }
                DecisionHub.Emit("items.list", "", w.ToArray());
                Testing.Bot.Trace("[coop] items.list sent: " + list.Count + " placed items, for a client whose n.items differs");
            }
            catch (Exception ex) { CoopPlugin.Error("items.list send", ex); }
        }

        /// <summary>Placed items counted by n.items: in a floor area, added to the world, not creatures.</summary>
        static List<GameItemInstance> Placed()
        {
            var res = new List<GameItemInstance>();
            var dir = ManagedEntityDirectory._lookupLevel;
            if (dir == null) return res;
            foreach (var kv in dir)
            {
                var it = kv.Value != null ? kv.Value.TryCast<GameItemInstance>() : null;
                if (it == null || it.FloorArea == null) continue;
                bool inWorld = true;
                try { inWorld = it.AddedToWorld; } catch (Exception) { }
                if (!inWorld || DigestCounts.Creature(it)) continue;
                res.Add(it);
            }
            return res;
        }

        sealed class Rec { public long Id; public string Def, Area, Lp, Rot, Var; }

        static void OnList(string subject, int occ, byte[] payload)
        {
            if (!DecisionHub.ClientLive) return;
            var r = new Sys.R(payload);
            int n = r.Count(6, 200000, "items.list");   // batch 29a: six strings per item
            var host = new Dictionary<long, Rec>();
            for (int i = 0; i < n; i++)
            {
                var rec = new Rec();
                rec.Id = BuildNet.L(r.S()); rec.Def = r.S(); rec.Area = r.S(); rec.Lp = r.S(); rec.Rot = r.S(); rec.Var = r.S();
                if (rec.Id != 0) host[rec.Id] = rec;
            }
            var mine = new Dictionary<long, GameItemInstance>();
            foreach (var it in Placed())
            {
                long id = GameIds.HostId(it);
                if (id != 0) mine[id] = it;
            }
            var extra = mine.Keys.Where(k => !host.ContainsKey(k)).OrderBy(k => k).ToList();
            var missing = host.Keys.Where(k => !mine.ContainsKey(k)).OrderBy(k => k).ToList();
            if (extra.Count == 0 && missing.Count == 0) { Testing.Bot.Trace("[coop] items.list: same " + n + " items here"); return; }
            if (extra.Count + missing.Count > MaxFix)
            {
                Testing.Bot.Trace("[coop] items.list: " + extra.Count + " extra and " + missing.Count + " missing here, too many to repair (left to a resync)");
                return;
            }
            bool was = MuseumBridge.Applying;
            MuseumBridge.Applying = true;
            var removed = new List<string>(); var made = new List<string>(); var failed = new List<string>();
            try
            {
                foreach (var id in extra)
                {
                    var it = mine[id];
                    string what = id + ":" + Def(it);
                    try { Items.InRoomOp++; BuildLogic.SellItem(it, true, false, false, true); removed.Add(what); }
                    catch (Exception ex) { failed.Add(what + " (" + ex.GetType().Name + ")"); }
                    finally { Items.InRoomOp--; }
                }
                foreach (var id in missing)
                {
                    var rec = host[id];
                    var def = BuildNet.Def<GameItemDefinition>(BuildNet.L(rec.Def));
                    var area = BuildNet.Area(BuildNet.L(rec.Area));
                    if (def == null || area == null) { failed.Add(id + " (no " + (def == null ? "definition " + rec.Def : "floor area " + rec.Area) + ")"); continue; }
                    try
                    {
                        var it = Items.Spawn(def, area, BuildNet.V(rec.Lp), BuildNet.Fl(rec.Rot), BuildNet.I(rec.Var, -1), id, false);
                        if (it != null) made.Add(id + ":" + def.name); else failed.Add(id + ":" + def.name + " (not created)");
                    }
                    catch (Exception ex) { failed.Add(id + " (" + ex.GetType().Name + ")"); }
                }
            }
            finally { MuseumBridge.Applying = was; DigestCounts.Invalidate(); }
            Testing.Bot.Trace("[coop] items.list repair: removed " + removed.Count + " [" + string.Join(" ", removed.ToArray()) + "], created "
                + made.Count + " [" + string.Join(" ", made.ToArray()) + "]" + (failed.Count > 0 ? ", failed [" + string.Join(" ", failed.ToArray()) + "]" : ""));
        }

        static string Def(GameItemInstance it) { try { return it.Definition != null ? it.Definition.name : "?"; } catch (Exception) { return "?"; } }
    }
}
