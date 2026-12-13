using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TH20;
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

    public sealed partial class GameBridge
    {
        internal const string LevelMessageDomain = "lsmsg";

        readonly HashSet<string> _lsmsgPending = new HashSet<string>(StringComparer.Ordinal);
        object _lsmsgLevel;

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
            string n = Field(sm, "_name") as string ?? "";
            return d.Length == 0 && n.Length == 0 ? null : d + "|" + n;
        }

        /// <summary>Host: this copy's ShowMessage was dismissed.</summary>
        internal void EmitLevelMessageClosed(object sm)
        {
            if (!ShowsImmediately(sm)) return;   // inbox messages do not hold the script
            string key = LevelMessageKey(sm); if (key == null) return;
            Decide(LevelMessageDomain, key, new W().S(key).ToArray());
        }

        internal bool ApplyLevelMessageDecision(string domain, byte[] payload)
        {
            if (domain != LevelMessageDomain) return false;
            string key = new R(payload).S();
            if (!ReferenceEquals(_lsmsgLevel, Game.Level)) { _lsmsgPending.Clear(); _lsmsgLevel = Game.Level; }
            if (DismissLevelMessage(key, null)) return true;
            if (_lsmsgPending.Count < 32) _lsmsgPending.Add(key);
            Log.Write("BRIDGE level message " + key + ": the host closed it; it will close here when this copy's script reaches it");
            return true;
        }

        /// <summary>Client: this copy's ShowMessage just opened its message; close it at once if the host already has.</summary>
        internal void LevelMessageOpened(object sm)
        {
            if (_lsmsgPending.Count == 0 || !ReferenceEquals(_lsmsgLevel, Game.Level)) return;
            string key = LevelMessageKey(sm);
            if (key != null && _lsmsgPending.Remove(key)) DismissLevelMessage(key, sm);
        }

        /// <summary>Remove this copy's message for <paramref name="key"/> (from <paramref name="only"/> when given) and answer it with its
        /// default choice, as the message's own close does; false when it is not showing here.</summary>
        bool DismissLevelMessage(string key, object only)
        {
            Notifications box = Game.Level == null ? null : Game.Level.Notifications;
            if (box == null) return false;
            var all = new List<NotificationMessage>(box.NotificationMessages);
            var pop = Refl.Get(box, "_popupMessages") as List<NotificationMessage>;
            if (pop != null) all.AddRange(pop);
            if (box.OpenMessage != null) all.Add(box.OpenMessage);
            foreach (NotificationMessage m in all)
            {
                if (m == null || m.HasBeenDestroyed() || m.Delegate == null) continue;
                object sm = m.Delegate.Target;
                if (sm == null || ShowMessageType == null || !ShowMessageType.IsInstanceOfType(sm) || (only != null && !ReferenceEquals(sm, only)) || LevelMessageKey(sm) != key) continue;
                box.Remove(m);
                int choice = 0; try { choice = m.Definition.DefaultChoice; } catch (Exception) { }
                ApplyDepth++;
                try { m.Delegate(choice); } finally { ApplyDepth--; }
                Log.Write("BRIDGE level message " + key + " closed here (the host closed it)");
                return true;
            }
            return false;
        }
    }

    [HarmonyPatch] static class Bridge_ShowMessageDismissed
    {
        static bool Prepare() { return GameBridge.ShowMessageType != null; }
        static MethodBase TargetMethod() { return P.Find(GameBridge.ShowMessageType, "ResponseDelegate"); }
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
            try { if (GameBridge.IsClient) GameBridge.Instance.LevelMessageOpened(__instance); }
            catch (Exception ex) { Log.Error("ShowMessage start", ex); }
        }
    }
}
