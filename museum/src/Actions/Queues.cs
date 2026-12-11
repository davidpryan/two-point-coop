using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TPS.Core.Grid;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>Authored queues (the drawn queue lanes of ticket desks, rides and other queue items) and their floor/fence
    /// customisation.
    ///
    /// Where the data lives [IL]: a queue belongs to an InteractionLocator (a ManagedEntity) of its item
    /// (GameItemInstance.ItemInteractions.Locators); the locator's AuthoredQueueBuilder keeps the lane in an ECS buffer
    /// (DynamicBuffer&lt;EDBAuthoredQueueNode&gt; on the builder's entity) plus an AuthoredQueueCustomization (fence item, lane
    /// floor). Both are saved through AuthoredQueueBuilder.Save/Load(ref InteractionLocatorSaveData): a node is just
    /// (GridCoord Cell, AuthoredQueueFlags Flags), the customisation (GameItemDefinitionID fence, int LaneBrushID). Using those
    /// two non-generic methods avoids touching the generic ECS API.
    ///
    /// So queues are mirrored as whole state, not as clicks:
    ///  * op=queue item=&lt;GameItemInstance.ID&gt; loc=&lt;locator transform name&gt; nodes="x,y,flags;..." fence=&lt;def id&gt; lane=&lt;brush id&gt;
    ///    [old=&lt;node count before&gt;]
    /// Locators are not saved with ids (InteractionLocatorSaveData has only a name hash), so they are named by item id + the
    /// locator's TransformName [IL].
    ///
    /// Intercepts [IL names]: CursorModeQueueBuild.FinishActiveQueuePlacement (add lane), RemoveNodesUntilEnd (cut the lane),
    /// ChangeEntrance; AuthoredQueueCustomization.SetFence(GameItemDefinition) / SetLaneBrush (inspector customisation).
    /// Each is snapshotted before and after. Host: a change is reported (done=1). Client: the change is sent as a request and
    /// the local queue is put back as it was on the next frame; the host's replay brings the new lane [guess: Load replaces
    /// the ECS buffer and Rebuild redraws lane and fence].
    /// Money: the host charges AuthoredQueueFloorDefinition.Cost per added node for a client's lane, after a funds check
    /// [guess: the cursor charges the same natively].</summary>
    public static class Queues
    {
        public static void Register()
        {
            ActionRegistry.OnOp("queue", Apply);
        }

        // ---- state

        public sealed class State
        {
            public string Nodes = "";
            public int Count;
            public long Fence;
            public int Lane;
            public bool Same(State o) { return o != null && o.Nodes == Nodes && o.Fence == Fence && o.Lane == Lane; }
        }

        public static State Read(AuthoredQueueBuilder b)
        {
            if (b == null) return null;
            try
            {
                var sd = new InteractionLocatorSaveData();
                b.Save(ref sd);
                var st = new State();
                var arr = sd.AuthoredQueue;
                var sb = new StringBuilder();
                if (arr != null)
                {
                    for (int i = 0; i < arr.Length; i++)
                    {
                        var n = arr[i];
                        if (sb.Length > 0) sb.Append(';');
                        sb.Append(BuildNet.S(n.Cell.X)).Append(',').Append(BuildNet.S(n.Cell.Y)).Append(',').Append(BuildNet.S((int)(ushort)n.Flags));
                    }
                    st.Count = arr.Length;
                }
                st.Nodes = sb.ToString();
                var c = sd.AuthoredQueueCustomization;
                st.Fence = c.FenceItemDefinitionID._id;
                st.Lane = c.LaneBrushID;
                return st;
            }
            catch (Exception ex) { CoopPlugin.Error("queue: read", ex); return null; }
        }

        public static void Write(AuthoredQueueBuilder b, State st)
        {
            var sd = new InteractionLocatorSaveData();
            try { b.Save(ref sd); } catch (Exception) { }   // keeps LocatorNameHash / IsReachable as they are
            var parts = string.IsNullOrEmpty(st.Nodes) ? new string[0] : st.Nodes.Split(';');
            var arr = new Il2CppStructArray<EDBAuthoredQueueNode.SaveData>(parts.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                var p = parts[i].Split(',');
                var n = new EDBAuthoredQueueNode.SaveData();
                n.Cell = new GridCoord(BuildNet.I(p.Length > 0 ? p[0] : ""), BuildNet.I(p.Length > 1 ? p[1] : ""));
                n.Flags = (AuthoredQueueFlags)(ushort)BuildNet.I(p.Length > 2 ? p[2] : "");
                arr[i] = n;
            }
            sd.AuthoredQueue = arr;
            var c = new AuthoredQueueCustomization.SaveData();
            c.FenceItemDefinitionID = new GameItemDefinitionID(st.Fence);
            c.LaneBrushID = st.Lane;
            sd.AuthoredQueueCustomization = c;
            b.Load(ref sd);
            try { if (b.Customization != null) b.Customization.Load(ref c); } catch (Exception ex) { CoopPlugin.Error("queue: customisation", ex); }
            try { b.Rebuild(); } catch (Exception ex) { CoopPlugin.Error("queue: rebuild", ex); }
            // an open queue cursor on this queue redraws its own preview
            try
            {
                var cm = BuildLogic.GetCursorModeQueueBuild();
                if (cm != null && cm._locator != null && cm._locator.AuthoredQueueBuilder != null && cm._locator.AuthoredQueueBuilder.Pointer == b.Pointer)
                { cm.OnQueueChanged(); cm.RebuildExistingNodeVisuals(); }
            }
            catch (Exception) { }
        }

        public static void Describe(PlayerAction a, InteractionLocator loc, State st)
        {
            a.Args["item"] = BuildNet.S(BuildNet.Id(loc._item));
            a.Args["loc"] = loc.TransformName ?? "";
            a.Args["nodes"] = st.Nodes;
            a.Args["fence"] = BuildNet.S(st.Fence);
            a.Args["lane"] = BuildNet.S(st.Lane);
        }

        static State FromArgs(PlayerAction a)
        {
            var nodes = a.Get("nodes");
            return new State
            {
                Nodes = nodes,
                Count = string.IsNullOrEmpty(nodes) ? 0 : nodes.Split(';').Length,
                Fence = BuildNet.L(a.Get("fence")),
                Lane = BuildNet.I(a.Get("lane")),
            };
        }

        // ---- lookup

        /// <summary>The queue locator of item <paramref name="itemId"/> with this transform name (or its only queue).</summary>
        public static InteractionLocator Find(long itemId, string name)
        {
            var it = BuildNet.Item(itemId);
            if (it == null) return null;
            InteractionLocator only = null;
            int n = 0;
            try
            {
                var ii = it.ItemInteractions;
                var d = ii == null ? null : ii.Locators;
                if (d == null) return null;
                foreach (var kv in d)
                {
                    var loc = kv.Value;
                    if (loc == null || !loc.HasAuthoredQueue || loc.AuthoredQueueBuilder == null) continue;
                    if (!string.IsNullOrEmpty(name) && loc.TransformName == name) return loc;
                    only = loc; n++;
                }
            }
            catch (Exception ex) { CoopPlugin.Error("queue: find locator", ex); }
            return n == 1 ? only : null;
        }

        // ---- handler

        static bool Apply(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (BuildNet.AlreadyDone(a, replay)) return true;
            var loc = Find(BuildNet.L(a.Get("item")), a.Get("loc"));
            if (loc == null)
            {
                if (replay) { CoopPlugin.Say("[coop] queue: no queue on item " + a.Get("item") + " here (skipped)"); return true; }
                refuse = "that queue no longer exists"; return false;
            }
            var b = loc.AuthoredQueueBuilder;
            var want = FromArgs(a);
            var have = Read(b);
            if (want.Same(have)) return true;
            if (!replay)
            {
                if (want.Count > 0 && loc.AuthoredQueueDefinition != null && loc.AuthoredQueueDefinition.MaxLength > 0 && want.Count > loc.AuthoredQueueDefinition.MaxLength + 1)
                { refuse = "that queue is too long"; return false; }
                long cost = Cost(want, have);
                if (!Funds.Check(cost, "the queue", out refuse)) return false;
                Write(b, want);
                BuildNet.Charge(cost, FinanceManager.BudgetType.ItemsBuildExpense);
                var got = Read(b);
                if (got != null) Describe(a, loc, got);   // clients replay what the host really has
                return true;
            }
            Write(b, want);
            return true;
        }

        static long Cost(State want, State have)
        {
            int added = want.Count - (have == null ? 0 : have.Count);
            if (added <= 0) return 0;
            try
            {
                AuthoredQueueFloorDefinition fd;
                if (LevelDatabaseUtils.TryGet(new AuthoredQueueFloorDefinitionID(want.Lane), out fd) && fd != null) return (long)fd.Cost * added;
            }
            catch (Exception) { }
            return 0;
        }

        // ---- intercept plumbing shared by the patches below

        internal sealed class Snap { public InteractionLocator Loc; public State Before; }

        internal static Snap Before(InteractionLocator loc)
        {
            if (loc == null || (!BuildNet.HostCapture && !BuildNet.ClientGate)) return null;
            var b = loc.AuthoredQueueBuilder;
            if (b == null) return null;
            var st = Read(b);
            return st == null ? null : new Snap { Loc = loc, Before = st };
        }

        internal static void After(Snap s)
        {
            if (s == null) return;
            try
            {
                var b = s.Loc.AuthoredQueueBuilder;
                var now = Read(b);
                if (now == null || now.Same(s.Before)) return;
                var a = BuildNet.Op("queue");
                Describe(a, s.Loc, now);
                if (BuildNet.HostCapture) { BuildNet.Report(a); return; }
                if (!BuildNet.Request(a)) return;
                // nothing changes here until the host answers: put the lane back
                var before = s.Before;
                BuildNet.Later(() => { try { Write(b, before); } catch (Exception ex) { CoopPlugin.Error("queue: restore", ex); } });
            }
            catch (Exception ex) { CoopPlugin.Error("queue: after", ex); }
        }

        internal static InteractionLocator OwnerOf(AuthoredQueueCustomization c)
        {
            if (c == null) return null;
            foreach (var loc in BuildNet.All<InteractionLocator>())
            {
                try
                {
                    var b = loc.AuthoredQueueBuilder;
                    if (b != null && b.Customization != null && b.Customization.Pointer == c.Pointer) return loc;
                }
                catch (Exception) { }
            }
            // locators may not be in the level directory [guess]: try the cursor's
            try
            {
                var cm = BuildLogic.GetCursorModeQueueBuild();
                var l = cm == null ? null : cm._locator;
                if (l != null && l.AuthoredQueueBuilder != null && l.AuthoredQueueBuilder.Customization != null && l.AuthoredQueueBuilder.Customization.Pointer == c.Pointer) return l;
            }
            catch (Exception) { }
            return null;
        }
    }

    // ---- intercepts

    [HarmonyPatch(typeof(CursorModeQueueBuild), nameof(CursorModeQueueBuild.FinishActiveQueuePlacement))]
    static class Queue_Finish
    {
        static void Prefix(CursorModeQueueBuild __instance, out object __state)
        {
            __state = null;
            try { __state = Queues.Before(__instance._locator); } catch (Exception ex) { CoopPlugin.Error("Queue_Finish", ex); }
        }
        static void Postfix(object __state) { Queues.After(__state as Queues.Snap); }
    }

    [HarmonyPatch(typeof(CursorModeQueueBuild), nameof(CursorModeQueueBuild.RemoveNodesUntilEnd))]
    static class Queue_Remove
    {
        static void Prefix(CursorModeQueueBuild __instance, out object __state)
        {
            __state = null;
            try { __state = Queues.Before(__instance._locator); } catch (Exception ex) { CoopPlugin.Error("Queue_Remove", ex); }
        }
        static void Postfix(object __state) { Queues.After(__state as Queues.Snap); }
    }

    [HarmonyPatch(typeof(CursorModeQueueBuild), nameof(CursorModeQueueBuild.ChangeEntrance))]
    static class Queue_Entrance
    {
        static void Prefix(CursorModeQueueBuild __instance, out object __state)
        {
            __state = null;
            try { __state = Queues.Before(__instance._locator); } catch (Exception ex) { CoopPlugin.Error("Queue_Entrance", ex); }
        }
        static void Postfix(object __state) { Queues.After(__state as Queues.Snap); }
    }

    /// <summary>Fence style (inspector). Two overloads exist [IL]; the GameItemDefinition one is the UI's [guess], the id one is
    /// used by Load. Only changes on a placed queue count.</summary>
    [HarmonyPatch(typeof(AuthoredQueueCustomization), nameof(AuthoredQueueCustomization.SetFence), new[] { typeof(GameItemDefinition) })]
    static class Queue_SetFence
    {
        static void Prefix(AuthoredQueueCustomization __instance, out object __state)
        {
            __state = null;
            try { if (Queue_MenuSelect.Depth == 0 && (BuildNet.HostCapture || BuildNet.ClientGate)) __state = Queues.Before(Queues.OwnerOf(__instance)); }
            catch (Exception ex) { CoopPlugin.Error("Queue_SetFence", ex); }
        }
        static void Postfix(object __state) { Queues.After(__state as Queues.Snap); }
    }

    [HarmonyPatch(typeof(AuthoredQueueCustomization), nameof(AuthoredQueueCustomization.SetLaneBrush))]
    static class Queue_SetLane
    {
        static void Prefix(AuthoredQueueCustomization __instance, out object __state)
        {
            __state = null;
            try { if (Queue_MenuSelect.Depth == 0 && (BuildNet.HostCapture || BuildNet.ClientGate)) __state = Queues.Before(Queues.OwnerOf(__instance)); }
            catch (Exception ex) { CoopPlugin.Error("Queue_SetLane", ex); }
        }
        static void Postfix(object __state) { Queues.After(__state as Queues.Snap); }
    }

    /// <summary>The queue menu's pick (fence or lane floor). SetLaneBrush is a three-instruction setter that the compiler inlined
    /// into QueueMenu.OnItemSelected, so the Queue_SetLane hook never fires: the whole pick is snapshotted here instead, for every
    /// queue of the menu's item. SetFence (still a real call) is covered by this snapshot while it runs.</summary>
    [HarmonyPatch(typeof(TPS.Game.UI.QueueMenu), nameof(TPS.Game.UI.QueueMenu.OnItemSelected))]
    static class Queue_MenuSelect
    {
        internal static int Depth;

        static void Prefix(TPS.Game.UI.QueueMenu __instance, out List<Queues.Snap> __state)
        {
            __state = null;
            Depth++;
            try
            {
                if (!BuildNet.HostCapture && !BuildNet.ClientGate) return;
                var item = __instance._item;
                var ints = item != null ? item.ItemInteractions : null;
                if (ints == null) return;
                var locs = new Il2CppSystem.Collections.Generic.List<InteractionLocator>();
                ints.GetAuthoredQueueLocators(locs);
                __state = new List<Queues.Snap>();
                for (int i = 0; i < locs.Count; i++) { var sn = Queues.Before(locs[i]); if (sn != null) __state.Add(sn); }
            }
            catch (Exception ex) { CoopPlugin.Error("Queue_MenuSelect", ex); }
        }

        static void Finalizer(List<Queues.Snap> __state)
        {
            if (Depth > 0) Depth--;
            if (__state == null) return;
            foreach (var sn in __state) Queues.After(sn);
        }
    }
}
