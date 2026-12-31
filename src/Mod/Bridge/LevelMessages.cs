using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TH20;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Probes;

namespace TwoPointCoop.Mod.Bridge
{
    // Level-script messages that hold the script (TH20.BTA.ShowMessage with _showImmediately: the welcome / story popups, a
    // NotificationObjectiveComplete). The node returns Running until its message is dismissed, so the level's next objectives are created
    // only after that click. Every copy runs its own level script, so a client whose player had not closed its own copy of the message
    // stayed an objective behind the host for good (PC run, coop-career on level 906: host LevelObjective[SubGoalResearchProject,
    // SubGoalDiagnosePatients], client none; no resync, since nothing compared them). Now the host's dismissal is a decision ("lsmsg",
    // key = message definition | node name); a client closes its own copy the same way (default choice), or does so as soon as its
    // script reaches that message if it has not yet.
    //
    // Sweep 15: the reverse. A client whose player closed its copy first ran its level script ahead of the host for as long as the host's
    // player left theirs open (for good, if never). Now a client's close is a request (ChallengeResponse stage "lsmsg", always allowed):
    // the client's popup goes away but its script stays held; the host closes its own copy (or does so when its script reaches it) and
    // the resulting "lsmsg" decision releases the client. Whoever closes first closes it for everyone, and no copy runs ahead.

    public sealed partial class GameBridge
    {
        internal const string LevelMessageDomain = "lsmsg";

        readonly HashSet<string> _lsmsgPending = new HashSet<string>(StringComparer.Ordinal);   // closed elsewhere, not yet open here
        readonly Dictionary<string, object> _lsmsgAwaiting = new Dictionary<string, object>(StringComparer.Ordinal);   // client: closed here, held for the host
        readonly HashSet<string> _lsmsgClosed = new HashSet<string>(StringComparer.Ordinal);   // host: already closed and sent
        // S23-R2: a key can show again on the host while a client's close of the earlier showing is still in flight. The host numbers
        // its closes per key and sends the number with the decision; the client sends the last number it saw with its close, so a
        // close sent before the host's decision for that showing (seen < host's count) is stale and ignored. No record = unknown, taken.
        readonly Dictionary<string, int> _lsmsgCloses = new Dictionary<string, int>(StringComparer.Ordinal);   // host: closes sent per key
        readonly Dictionary<string, int> _lsmsgSeen = new Dictionary<string, int>(StringComparer.Ordinal);     // client: last close number seen
        // S25-P4/P5: host, per player: the close counts when that player's copy was saved for it (it never got the decisions before),
        // taken from the counts at the last SaveSnapshot when the player's load ends (Core MessageCloses)
        readonly Dictionary<int, Dictionary<string, int>> _lsmsgBase = new Dictionary<int, Dictionary<string, int>>();
        Dictionary<string, int> _lsmsgSnap;
        object _lsmsgLevel;

        /// <summary>EndSession (Role is already Solo): what the session held on this copy goes back to the game. A client's level
        /// script held for the host's "lsmsg" decision goes on (its player closed the message), and the host's patients parked here
        /// are removed, instead of staying hidden and frozen in the character manager for as long as the hospital stays loaded.
        /// The host's sim-spawned item set is forgotten, so joining another host starts from its set alone (sweep 21, S21-L1/L2/L5).</summary>
        void EndSessionLeftovers(Core.Coop.Role was, string why)
        {
            if (was != Core.Coop.Role.Client) return;
            foreach (var kv in new List<KeyValuePair<string, object>>(_lsmsgAwaiting))
            {
                ApplyDepth++;
                try { Respond(kv.Value, 0); Log.Write("BRIDGE level message " + kv.Key + ": session ended (" + why + ") before the host answered; this copy's script goes on"); }
                catch (Exception ex) { Log.Error("EndSession level message", ex); }
                finally { ApplyDepth--; }
            }
            _lsmsgAwaiting.Clear(); _lsmsgPending.Clear();
            StartHeldThreats(why);
            if (HostLevelShown)
                foreach (int id in new List<int>(Sim.Parked.Keys)) ReleaseParked(id, "session ended");
            SimSpawned.ForgetHost();
        }

        /// <summary>A resignation threat whose warning letter was closed here waits for the host's "rthreat start" (Bridge_SimThreatStart).
        /// With the host gone nothing starts it: it stayed in a kept hospital for good, and that staff member could never threaten
        /// to leave again. The game's own next step runs now.</summary>
        void StartHeldThreats(string why)
        {
            var lsm = Game.Level == null ? null : Game.Level.LevelScriptManager;
            if (lsm == null) return;
            foreach (LevelObjective o in lsm.ActiveObjectives.ToArray())
            {
                var rs = o as StaffChallengeResignation;
                if (rs == null || rs.State != Objective.ObjectiveState.Unstarted) continue;
                ApplyDepth++;
                try
                {
                    if (Refl.Get(rs, "_introMessage") != null) continue;   // its letter is still open: closing it starts the threat
                    rs.Start();
                    Log.Write("BRIDGE resignation threat of staff " + Nid(rs.Staff) + ": session ended (" + why + ") before the host started it; it goes on here");
                }
                catch (Exception ex) { Log.Error("EndSession resignation threat", ex); }
                finally { ApplyDepth--; }
            }
        }

        void LevelMessageScope()
        {
            if (ReferenceEquals(_lsmsgLevel, Game.Level)) return;
            _lsmsgPending.Clear(); _lsmsgAwaiting.Clear(); _lsmsgClosed.Clear(); _lsmsgCloses.Clear(); _lsmsgSeen.Clear(); _lsmsgLevel = Game.Level;
            _lsmsgBase.Clear(); _lsmsgSnap = null;
        }

        /// <summary>Host: a save of this level is being made for a joining or resyncing player: remember the close counts it holds.</summary>
        internal void LevelMessageSnapshot()
        {
            if (!IsHost) return;
            LevelMessageScope();
            _lsmsgSnap = new Dictionary<string, int>(_lsmsgCloses, StringComparer.Ordinal);
        }

        /// <summary>Host: <paramref name="player"/> finished loading (join or resync): its baseline is the close counts of the save it got.</summary>
        internal void LevelMessagePlayerLoaded(int player)
        {
            if (!IsHost) return;
            LevelMessageScope();
            if (_lsmsgBase.Count < 64 || _lsmsgBase.ContainsKey(player)) _lsmsgBase[player] = new Dictionary<string, int>(_lsmsgSnap ?? _lsmsgCloses, StringComparer.Ordinal);
        }

        // TH20.BTA.ShowMessage derives from a Behavior Designer type this build does not reference: reached by reflection
        internal static readonly Type ShowMessageType = typeof(App).Assembly.GetType("TH20.BTA.ShowMessage");
        static readonly BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static object Field(object sm, string name) { var f = ShowMessageType == null ? null : ShowMessageType.GetField(name, F); return f == null ? null : f.GetValue(sm); }
        internal static bool ShowsImmediately(object sm) { object v = Field(sm, "_showImmediately"); return v is bool && (bool)v; }

        internal static string LevelMessageKey(object sm)
        {
            if (sm == null || ShowMessageType == null || !ShowMessageType.IsInstanceOfType(sm)) return null;
            object def = null;
            try
            {
                object inst = Field(sm, "_messageInstance");
                if (inst != null) { var ip = inst.GetType().GetProperty("Instance", F); def = ip == null ? null : ip.GetValue(inst, null); }
                if (def == null) def = Field(sm, "_message");
            }
            catch (Exception) { }
            string d = def == null ? "" : Defs.Name(def);
            // a message definition inlined in the level script has no asset name (906's welcome popup: PC run, key ""): its title's
            // localisation term (never the translated text) names it on every copy
            if (d.Length == 0 && def != null) d = TitleTerm(def);
            string n = Field(sm, "_name") as string ?? "";
            if (d.Length > 0 || n.Length > 0) return d + "|" + n;
            // last resort: the Behavior Designer task id (serialized with the level's script, the same on every copy) in its tree
            string t = TaskId(sm);
            if (t.Length > 0) return "task|" + t;
            if (_keyless++ < 5) Log.Write("BRIDGE level message: no key for a show-immediately message (no definition name, title term, node name or task id); it is not shared");
            return null;
        }

        static int _keyless;

        static string TitleTerm(object def)
        {
            try
            {
                var lt = typeof(NotificationMessages.Definition).GetField("LocalisedTitle", F);
                if (lt != null && def is NotificationMessages.Definition)
                {
                    object ls = lt.GetValue(def);
                    var term = ls == null ? null : ls.GetType().GetField("_term", F);
                    string v = term == null ? null : term.GetValue(ls) as string;
                    if (!string.IsNullOrEmpty(v)) return "t:" + v;
                }
                var old = typeof(NotificationMessages.Definition).GetField("_title", F);
                string o = old == null || !(def is NotificationMessages.Definition) ? null : old.GetValue(def) as string;
                return string.IsNullOrEmpty(o) ? "" : "o:" + o;
            }
            catch (Exception) { return ""; }
        }

        static string TaskId(object sm)
        {
            try
            {
                object id = null, owner = null;
                for (Type b = sm.GetType(); b != null && b != typeof(object) && id == null; b = b.BaseType)
                {
                    var f = b.GetField("id", F | BindingFlags.DeclaredOnly);
                    if (f != null) id = f.GetValue(sm);
                }
                var op = sm.GetType().GetProperty("Owner", F);
                if (op != null) owner = op.GetValue(sm, null);
                var uo = owner as UnityEngine.Object;
                return id == null ? "" : (uo != null ? uo.name : "") + "#" + id;
            }
            catch (Exception) { return ""; }
        }

        /// <summary>Host: this copy's ShowMessage was dismissed.</summary>
        internal void EmitLevelMessageClosed(object sm)
        {
            if (!ShowsImmediately(sm)) return;   // inbox messages do not hold the script
            string key = LevelMessageKey(sm); if (key == null) return;
            LevelMessageScope();
            int n; _lsmsgCloses.TryGetValue(key, out n);
            if (!_lsmsgClosed.Contains(key) && _lsmsgCloses.Count < 256) { n++; _lsmsgCloses[key] = n; }
            if (_lsmsgClosed.Count < 256) _lsmsgClosed.Add(key);
            Decide(LevelMessageDomain, key, new W().S(key).I(n).ToArray());
        }

        /// <summary>Client, from the ResponseDelegate prefix: this player closed an immediate level message. Ask the host to close it and keep
        /// this copy's script held until the host's decision; true = skip the native response.</summary>
        internal bool ClientClosingLevelMessage(object sm)
        {
            if (!IsClient || !Active || !ShowsImmediately(sm)) return false;
            string key = LevelMessageKey(sm); if (key == null) return false;
            LevelMessageScope();
            int seen; _lsmsgSeen.TryGetValue(key, out seen);   // always sent, 0 when none (S25-P5): the host has this player's baseline
            var args = Intercepts.Args("stage", "lsmsg", "key", key, "seen", Inv.S(seen));
            if (!Gate(ActionKind.ChallengeResponse, args)) return false;
            _lsmsgAwaiting[key] = sm;
            Log.Write("BRIDGE level message " + key + ": closed here, asked the host; the level script waits for its answer");
            return true;
        }

        /// <summary>Host: a client closed its copy of a level message (ChallengeResponse stage "lsmsg"). Close this copy and send the decision,
        /// or remember it until this copy's script reaches that message. Clients ignore the replay (the decision releases them).</summary>
        internal bool ApplyLevelMessageRequest(PlayerAction a, out string refuse)
        {
            refuse = null;
            if (Role != Core.Coop.Role.Host) return true;
            string key = a.Get("key");
            if (key.Length == 0) { refuse = "no level message named"; return false; }
            LevelMessageScope();
            int seen, closes; Dictionary<string, int> baseOf;
            int.TryParse(a.Get("seen"), out seen);   // missing (an older client) = 0
            _lsmsgCloses.TryGetValue(key, out closes);
            _lsmsgBase.TryGetValue(a.Player, out baseOf);
            int baseline = MessageCloses.BaselineOf(baseOf, key);
            switch (MessageCloses.Judge(seen, closes, baseline, _lsmsgClosed.Contains(key)))
            {
                case MessageCloses.Verdict.Stale:
                    // sent before the client saw the host's close number `closes`: a close of an earlier showing, not of the one open now
                    Log.Write("BRIDGE level message " + key + ": player " + a.Player + "'s close is for an earlier showing (seen " + seen + ", host closed " + closes + "): ignored");
                    return true;
                case MessageCloses.Verdict.Resend:
                    // the player loaded after the host closed it, so it never got that decision and its copy shows it held: send it again
                    // (clients that already had close `closes` ignore the repeat) (S25-P4)
                    Decide(LevelMessageDomain, key, new W().S(key).I(closes).ToArray());
                    Log.Write("BRIDGE level message " + key + ": player " + a.Player + " loaded after the host closed it (close " + closes + "); decision sent again");
                    return true;
                case MessageCloses.Verdict.Later:
                    if (_lsmsgPending.Count < 32) _lsmsgPending.Add(key);
                    Log.Write("BRIDGE level message " + key + ": player " + a.Player + " closed a newer showing (seen " + seen + "); it will close here when this copy's script shows it again");
                    return true;
            }
            object sm;
            if (DismissLevelMessage(key, null, out sm)) { EmitLevelMessageClosed(sm); return true; }
            if (_lsmsgPending.Count < 32) _lsmsgPending.Add(key);
            Log.Write("BRIDGE level message " + key + ": player " + a.Player + " closed it; it will close here when this copy's script reaches it");
            return true;
        }

        internal bool ApplyLevelMessageDecision(string domain, byte[] payload)
        {
            if (domain != LevelMessageDomain) return ApplyRoomIdDecision(domain, payload);   // src/Mod/Bridge/RoomIds.cs
            var rd = new R(payload);
            string key = rd.S();
            LevelMessageScope();
            if (rd.More && Role != Core.Coop.Role.Host)
            {
                int n = rd.I(), had;
                if (!_lsmsgSeen.TryGetValue(key, out had)) had = -1;
                // a decision the host sent again for a player that loaded after it (S25-P4): this copy already had it
                if (MessageCloses.IsRepeat(n, had)) { Log.Write("BRIDGE level message " + key + ": close " + n + " again (sent for a later joiner); already had it"); return true; }
                if (_lsmsgSeen.Count < 256 || _lsmsgSeen.ContainsKey(key)) _lsmsgSeen[key] = n;
            }
            object held;
            if (_lsmsgAwaiting.TryGetValue(key, out held))
            {
                _lsmsgAwaiting.Remove(key);
                ApplyDepth++;
                try { Respond(held, 0); } finally { ApplyDepth--; }
                Log.Write("BRIDGE level message " + key + ": the host closed it; this copy's script goes on");
                return true;
            }
            object sm;
            if (DismissLevelMessage(key, null, out sm)) return true;
            if (_lsmsgPending.Count < 32) _lsmsgPending.Add(key);
            Log.Write("BRIDGE level message " + key + ": the host closed it; it will close here when this copy's script reaches it");
            return true;
        }

        /// <summary>This copy's ShowMessage just opened its message; close it at once if another copy already has (client: the host's
        /// decision; host: a client's request, then the decision goes out).</summary>
        internal void LevelMessageOpened(object sm)
        {
            // Host: a message showing again under a key closed before (the same task run again, or another task showing the same
            // definition with no node name) is a new showing. Without this, "closed already" in ApplyLevelMessageRequest swallowed a
            // client's close of the second showing and held the client's script until the host's own player closed it (sweep 20, S20-S3).
            if (IsHost && _lsmsgClosed.Count > 0 && ShowsImmediately(sm))
            {
                LevelMessageScope();
                string again = LevelMessageKey(sm);
                if (again != null && _lsmsgClosed.Remove(again)) Log.Write("BRIDGE level message " + again + " shows again here: a new showing");
            }
            if (_lsmsgPending.Count == 0 || !ReferenceEquals(_lsmsgLevel, Game.Level)) return;
            string key = LevelMessageKey(sm);
            object closed;
            if (key != null && _lsmsgPending.Remove(key) && DismissLevelMessage(key, sm, out closed) && IsHost) EmitLevelMessageClosed(closed);
        }

        static readonly MethodInfo ResponseMethod = ShowMessageType == null ? null : ShowMessageType.GetMethod("ResponseDelegate", F);
        static void Respond(object sm, int choice) { if (ResponseMethod != null) ResponseMethod.Invoke(sm, new object[] { choice }); }

        /// <summary>Remove this copy's message for <paramref name="key"/> (from <paramref name="only"/> when given) and answer it with its
        /// default choice, as the message's own close does; false when it is not showing here.</summary>
        static List<NotificationMessage> AllMessages(Notifications box)
        {
            var all = new List<NotificationMessage>(box.NotificationMessages);
            var pop = Refl.Get(box, "_popupMessages") as List<NotificationMessage>;
            if (pop != null) all.AddRange(pop);
            if (box.OpenMessage != null) all.Add(box.OpenMessage);
            return all;
        }

        /// <summary>Bot (close-level-message): an open level-script message that holds the script on this copy, or null.</summary>
        internal static NotificationMessage OpenLevelMessage()
        {
            Notifications box = Game.Level == null ? null : Game.Level.Notifications;
            if (box == null) return null;
            foreach (NotificationMessage m in AllMessages(box))
            {
                if (m == null || m.HasBeenDestroyed() || m.Delegate == null) continue;
                object sm = m.Delegate.Target;
                if (sm != null && ShowMessageType != null && ShowMessageType.IsInstanceOfType(sm) && ShowsImmediately(sm)) return m;
            }
            return null;
        }

        /// <summary>Bot: the key of the level message <paramref name="m"/> belongs to, or "".</summary>
        internal static string LevelMessageKeyOf(NotificationMessage m) { return m == null || m.Delegate == null ? "" : LevelMessageKey(m.Delegate.Target) ?? ""; }

        bool DismissLevelMessage(string key, object only, out object closed)
        {
            closed = null;
            Notifications box = Game.Level == null ? null : Game.Level.Notifications;
            if (box == null) return false;
            foreach (NotificationMessage m in AllMessages(box))
            {
                if (m == null || m.HasBeenDestroyed() || m.Delegate == null) continue;
                object sm = m.Delegate.Target;
                if (sm == null || ShowMessageType == null || !ShowMessageType.IsInstanceOfType(sm) || (only != null && !ReferenceEquals(sm, only)) || LevelMessageKey(sm) != key) continue;
                box.Remove(m);
                int choice = 0; try { choice = m.Definition.DefaultChoice; } catch (Exception) { }
                ApplyDepth++;
                try { m.Delegate(choice); } finally { ApplyDepth--; }
                closed = sm;
                Log.Write("BRIDGE level message " + key + " closed here (" + (IsHost ? "a player" : "the host") + " closed it)");
                return true;
            }
            return false;
        }
    }

    [HarmonyPatch] static class Bridge_ShowMessageDismissed
    {
        static bool Prepare() { return GameBridge.ShowMessageType != null; }
        static MethodBase TargetMethod() { return P.Find(GameBridge.ShowMessageType, "ResponseDelegate"); }
        static bool Prefix(object __instance)
        {
            try { return !(GameBridge.IsClient && GameBridge.ApplyDepth == 0 && GameBridge.Instance.ClientClosingLevelMessage(__instance)); }
            catch (Exception ex) { Log.Error("ShowMessage closing", ex); return true; }
        }
        static void Postfix(object __instance)
        {
            try { if (GameBridge.IsHost && GameBridge.ApplyDepth == 0) GameBridge.Instance.EmitLevelMessageClosed(__instance); }
            catch (Exception ex) { Log.Error("ShowMessage dismissed", ex); }
        }
    }

    [HarmonyPatch] static class Bridge_ShowMessageStart
    {
        static bool Prepare() { return GameBridge.ShowMessageType != null; }
        static MethodBase TargetMethod() { return P.Find(GameBridge.ShowMessageType, "OnStart"); }
        static void Postfix(object __instance)
        {
            try { if (GameBridge.IsClient || GameBridge.IsHost) GameBridge.Instance.LevelMessageOpened(__instance); }
            catch (Exception ex) { Log.Error("ShowMessage start", ex); }
        }
    }
}
