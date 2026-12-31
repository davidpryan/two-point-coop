using System;
using System.Collections.Generic;
using HarmonyLib;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>Research projects and workshop projects.
    ///
    /// Actions:
    ///   AssignResearch: room, project (ResearchProjectDefinition id)   (ResearchManager.StartProject)
    ///   AssignResearch with end=1: room                                (ResearchManager.EndProject, player cancel)
    ///   op research.greenlight: project                                (ResearchManager.Greenlight)
    ///   op workshop.start: room, def (WorkshopProjectDefinition id), count (WorkshopManager.TryStartProject)
    ///   op workshop.cancel: room                                       (WorkshopManager.RemoveProject(cancelled:true))
    /// Research projects live in the METAGAME (Metagame.AllResearchProjects, keyed by definition id) [IL], so each player's copy
    /// has its own project list (from its own career save). Policy: the HOST's project ids drive.
    ///  * A client's request for a project the host's career does not have is refused with a clear reason (toast).
    ///  * A client replaying a host project its own career does not have accepts the action without starting anything and remembers
    ///    it as a "foreign" project for that room (<see cref="Foreign"/>; counted in the digest so it does not look like drift).
    ///  * Progress is host-owned: clients do not run ResearchManager.Contribute themselves (blocked); the host's points per room go out
    ///    in HostState.Extra["rsch"] ("room:project:points;..."), and a completion goes out as decision research.done (room, project,
    ///    points before, points added, host seed and id counter), which the client replays through Contribute so the game's own completion
    ///    runs [asm: completion and its rewards happen inside Contribute when the points reach the cost].</summary>
    public static class Research
    {
        public static void Register()
        {
            ActionRegistry.On(ActionKind.AssignResearch, Sys.H(ApplyResearch));
            ActionRegistry.OnOp("research.greenlight", Sys.H((PlayerAction a, bool replay, out string refuse) =>
            {
                var p = Project(Sys.L(a.Get("project")), out refuse);
                if (p == null && replay) { Unknown(Sys.L(a.Get("project")), a.Player); refuse = null; return true; }
                if (p == null) return false;
                ResearchManager.Greenlight(p);
                return true;
            }));
            DecisionHub.On("research.done", OnDone);
            ActionRegistry.OnOp("workshop.start", Sys.H(ApplyWorkshopStart));
            ActionRegistry.OnOp("workshop.cancel", Sys.H((PlayerAction a, bool replay, out string refuse) =>
            {
                refuse = null;
                var wm = WorkshopManager.Instance;
                var room = GameIds.Room(Sys.L(a.Get("room")));
                if (wm == null || room == null) { refuse = "no such workshop"; return false; }
                // run AJ2: the host died silently (-36863) a second after gaps-sweep's room ops on a plain room; only cancel a
                // project that exists
                if (!wm.HasActiveProjectInRoom(room)) { if (replay) return true; refuse = "no workshop project there"; return false; }
                wm.RemoveProject(room, true);
                return true;
            }));
        }

        static ResearchProject Project(long defId, out string refuse)
        {
            refuse = null;
            var mg = Metagame.Instance;
            ResearchProject p;
            if (mg != null && mg.AllResearchProjects != null && mg.AllResearchProjects.TryGetValue(new ResearchProjectDefinitionID(defId), out p) && p != null) return p;
            refuse = Runner.IsHost ? "the host's career does not have that research project (" + defId + ")" : "this copy does not have research project " + defId;
            return null;
        }

        /// <summary>Client: host research room id -> host project id for projects this copy's career does not have.</summary>
        public static readonly Dictionary<long, long> Foreign = new Dictionary<long, long>();
        static readonly HashSet<long> _warned = new HashSet<long>();

        static void Unknown(long defId, int player)
        {
            if (_warned.Add(defId))
            {
                // batch 31b: with three or more players the project may be another client's, not the host's
                string who = player <= 0 ? "The host" : "Player " + (player + 1);
                CoopPlugin.Say("[coop] research: player " + (player + 1) + " uses project " + defId + ", which this career does not have; shown as idle here");
                Ui.CoopUi.Toast(who + " researches a project your career does not have; it shows as idle here", ToastKind.Info);
            }
        }

        static bool ApplyResearch(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var rm = ResearchManager.Instance;
            long roomId = Sys.L(a.Get("room"));
            var room = GameIds.Room(roomId);
            if (rm == null || room == null) { refuse = "no such research room"; return false; }
            Foreign.Remove(roomId);
            if (a.Get("end") == "1")
            {
                // run AJ2: see workshop.cancel; end only a project that runs in that room
                ResearchProjectDefinition cur; ResearchProject running = null;
                try { running = rm.GetActiveProject(room, out cur); } catch (Exception) { }
                if (running == null) { if (replay) return true; refuse = "no research there"; return false; }
                rm.EndProject(room);
                return true;
            }
            long defId = Sys.L(a.Get("project"));
            var p = Project(defId, out refuse);
            if (p == null && replay)
            {
                // the host's project is not in this career: keep the room idle here and remember what the host runs in it
                rm.EndProject(room);
                Foreign[roomId] = defId;
                Unknown(defId, a.Player);
                refuse = null;
                return true;
            }
            if (p == null) return false;
            if (!replay && !rm.CanStart(p)) { refuse = "that project cannot start"; return false; }
            rm.StartProject(room, p);
            return true;
        }

        /// <summary>Rooms with an active project as the host sees them (this copy's own + foreign ones): digest count.</summary>
        public static int ActiveCount()
        {
            var rm = ResearchManager.Instance;
            int n = 0;
            try { if (rm != null && rm._projects != null) n = rm._projects.Count; } catch (Exception) { }
            return n + Foreign.Count;
        }

        // ---- host-owned progress

        /// <summary>Host: "room:project:points;..." for every active research project (HostState.Extra["rsch"]).</summary>
        public static string ReadProgress()
        {
            var rm = ResearchManager.Instance;
            if (rm == null || rm._projects == null) return "";
            var sb = new System.Text.StringBuilder();
            foreach (var kv in rm._projects)
            {
                if (kv.Key == null || kv.Value == null) continue;
                if (sb.Length > 0) sb.Append(';');
                sb.Append(Sys.S(GameIds.HostId(kv.Key))).Append(':').Append(Sys.S(kv.Value.DefinitionID.ID)).Append(':').Append(Sys.S(kv.Value.Points));
            }
            return sb.ToString();
        }

        /// <summary>Client: take the host's points for projects that match.</summary>
        public static void ApplyProgress(string v)
        {
            var rm = ResearchManager.Instance;
            if (rm == null || string.IsNullOrEmpty(v)) return;
            foreach (var part in v.Split(';'))
            {
                var f = part.Split(':');
                if (f.Length != 3) continue;
                var room = GameIds.Room(Sys.L(f[0]));
                if (room == null) continue;
                ResearchProjectDefinition def;
                var p = rm.GetActiveProject(room, out def);
                if (p == null || p.DefinitionID.ID != Sys.L(f[1])) continue;
                float pts = Sys.F(f[2], p.Points);
                if (pts != p.Points) p.Points = pts;
            }
        }

        /// <summary>Record: long room, long project, float points before, float points added, then (batch 27c, optional so an
        /// older peer's record still reads) the HostOnly.SeedWithCounter record from before Contribute. Completion runs
        /// RewardUtils.GiveAllRewards(def.Rewards, ...) inside Contribute [asm 0x3298ef0: points reach ResearchPoints -&gt;
        /// GiveAllRewards, EndProject, Complete = true, then the deferred events], and rewards can create level objects (items,
        /// staff) and draw random numbers, so the client replays under the host's random state and id counter.</summary>
        internal static void EmitDone(RoomInstance room, long defId, float before, float points, byte[] seed)
        {
            if (!DecisionHub.HostLive || room == null) return;
            long id = GameIds.HostId(room);
            var w = new Sys.W().L(id).L(defId).F(before).F(points);
            if (seed != null) { var r = new Sys.R(seed); HostOnly.WriteSeed(w, HostOnly.ReadSeed(r)); w.L(r.L()); }
            DecisionHub.Emit("research.done", Sys.S(id), w.ToArray());
        }

        static void OnDone(string subject, int occ, byte[] payload)
        {
            var r = new Sys.R(payload);
            long roomId = r.L(), defId = r.L(); float before = r.F(), points = r.F();
            byte[] seed = null; long nid = 0;
            if (r.More) { seed = HostOnly.ReadSeed(r); nid = r.L(); }
            if (!Sys.Finite(before) || !Sys.Finite(points)) { Sys.Bad("research.done points " + before + "+" + points); return; }   // batch 29a
            var rm = ResearchManager.Instance;
            var room = GameIds.Room(roomId);
            if (rm == null || room == null) return;
            long foreign;
            if (Foreign.TryGetValue(roomId, out foreign)) { if (foreign == defId) Foreign.Remove(roomId); return; }
            ResearchProjectDefinition def;
            var p = rm.GetActiveProject(room, out def);
            if (p == null || p.DefinitionID.ID != defId) { CoopPlugin.Say("[coop] research.done: room " + roomId + " runs no project " + defId + " here"); return; }
            p.Points = before;
            if (seed == null) { rm.Contribute(points, room); return; }   // Applying: the client-side block lets it through
            byte[] mine = HostOnly.Seed();
            HostOnly.SetSeed(seed);
            try { using (HostOnly.EnterReplay(nid)) rm.Contribute(points, room); }   // same points, seed and ids: same completion and rewards; batch 29c: a seeded replay, so generators the rewards reach run (the host counted them in its depth and did not emit them)
            finally { HostOnly.SetSeed(mine); }
        }

        internal static void ResetForeign() { Foreign.Clear(); }

        static bool ApplyWorkshopStart(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var wm = WorkshopManager.Instance;
            var room = GameIds.Room(Sys.L(a.Get("room")));
            var def = GameIds.Def<WorkshopProjectDefinition>(Sys.L(a.Get("def")));
            int count = Sys.I(a.Get("count"), 1);
            if (wm == null || room == null || def == null) { refuse = "no such workshop or project"; return false; }
            if (!replay && !wm.CanStartProject(room, def, count)) { refuse = "that project cannot start"; return false; }
            bool ok = wm.TryStartProject(room, def, count);
            if (!ok && !replay) { refuse = "the project did not start"; return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.StartProject))]
    static class Res_Start
    {
        static bool Prefix(RoomInstance room, ResearchProject project, out bool __state)
        {
            __state = false;
            if (room == null || project == null) return true;
            return Sys.Run(out __state, ActionKind.AssignResearch, "room", Sys.S(GameIds.HostId(room)), "project", Sys.S(project.DefinitionID.ID));
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.EndProject))]
    static class Res_End
    {
        static bool Prefix(RoomInstance room, out bool __state)
        {
            __state = false;
            if (room == null || Res_EndUi.Depth == 0) return true;   // room destroyed or research finished: simulation
            return Sys.Run(out __state, ActionKind.AssignResearch, "room", Sys.S(GameIds.HostId(room)), "end", "1");
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.Greenlight))]
    static class Res_Greenlight
    {
        static bool Prefix(ResearchProject project)
        {
            if (project == null) return true;
            return !Sys.Op("research.greenlight", "project", Sys.S(project.DefinitionID.ID));
        }
    }

    /// <summary>Points arriving (and the completion they trigger) are simulation. Host: runs, and a completion (the room's project
    /// changed or became Complete) goes out as research.done. Client: skipped (progress and completion come from the host).</summary>
    [HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.Contribute))]
    static class Res_ContributeScope
    {
        public struct St { public bool On; public ResearchProject P; public long Def; public float Before; public HostOnly.St H; public byte[] Seed; }
        static bool Prefix(ResearchManager __instance, float points, RoomInstance room, out St __state)
        {
            __state = default(St);
            if (DecisionHub.BlockLocal) return false;
            Sys.SimDepth++;
            __state.On = true;
            if (DecisionHub.HostLive && room != null)
            {
                try
                {
                    ResearchProjectDefinition def;
                    var p = __instance.GetActiveProject(room, out def);
                    if (p != null) { __state.P = p; __state.Def = p.DefinitionID.ID; __state.Before = p.Points; }
                    // Batch 27c: a call that will complete the project (the game's test: points + added >= ResearchPoints) runs the
                    // rewards inside it. Count it in the HostOnly depth (a generator a reward reaches, e.g. RewardCrime_StartRaid, is
                    // then replayed by the client's research.done rather than also sent on its own) and keep the seed and id counter.
                    if (p != null && def != null && p.Points + points >= def.ResearchPoints - 0.001f)
                    {
                        HostOnly.Pre(out __state.H);
                        __state.Seed = __state.H.Emit ? __state.H.Seed : HostOnly.SeedWithCounter();
                    }
                }
                catch (Exception) { }
            }
            return true;
        }
        static void Postfix(ResearchManager __instance, float points, RoomInstance room, St __state)
        {
            if (!__state.On || __state.P == null) return;
            try
            {
                ResearchProjectDefinition def;
                var now = __instance.GetActiveProject(room, out def);
                bool done = __state.P.Complete || now == null || now.Pointer != __state.P.Pointer;
                if (done) Research.EmitDone(room, __state.Def, __state.Before, points, __state.Seed);
            }
            catch (Exception ex) { CoopPlugin.Error("research done", ex); }
        }
        /// <summary>The sim scope ends here, not in the postfix: a finalizer also runs when Contribute throws.</summary>
        static void Finalizer(St __state) { if (__state.On && Sys.SimDepth > 0) Sys.SimDepth--; HostOnly.End(__state.H); }
    }

    /// <summary>The player ends research from the research widget's confirmation (the only UI caller of EndProject). Room
    /// destruction and a finished Contribute also call EndProject, as simulation. Res_End captures only inside this scope, so
    /// no hook is needed on the OnRoomDestroyed listener (a ref-struct event parameter breaks the native hook).</summary>
    [HarmonyPatch(typeof(TPS.Game.UI.WidgetResearch), nameof(TPS.Game.UI.WidgetResearch._OnEndProject_b__22_0))]
    static class Res_EndUi
    {
        public static int Depth;
        static void Prefix() { Depth++; }
        static void Finalizer() { if (Depth > 0) Depth--; }
    }

    [HarmonyPatch(typeof(WorkshopManager), nameof(WorkshopManager.TryStartProject))]
    static class Work_Start
    {
        static bool Prefix(RoomInstance workshopRoom, WorkshopProjectDefinition projectDef, int projectCount, ref bool __result, out bool __state)
        {
            __state = false;
            if (workshopRoom == null || projectDef == null) return true;
            if (Sys.RunOp(out __state, "workshop.start", "room", Sys.S(GameIds.HostId(workshopRoom)), "def", Sys.S(GameIds.DefId(projectDef)), "count", Sys.S(projectCount))) return true;
            __result = true;
            return false;
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(WorkshopManager), nameof(WorkshopManager.RemoveProject))]
    static class Work_Cancel
    {
        static bool Prefix(RoomInstance workshopRoom, bool cancelled, ref bool __result, out bool __state)
        {
            __state = false;
            if (!cancelled || workshopRoom == null || Work_CancelUi.Depth == 0) return true;   // room destroyed, project done: simulation
            if (Sys.RunOp(out __state, "workshop.cancel", "room", Sys.S(GameIds.HostId(workshopRoom)))) return true;
            __result = true;
            return false;
        }
        static void Finalizer(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(WorkshopManager), nameof(WorkshopManager.UpdateActiveProjects))]
    static class Work_UpdateScope
    {
        static void Prefix() { Sys.SimDepth++; }
        static void Finalizer() { if (Sys.SimDepth > 0) Sys.SimDepth--; }
    }

    /// <summary>The player stops a workshop project from the workstation widget (the only UI caller of RemoveProject). Room and
    /// item destruction and completion also remove projects, as simulation: Work_Cancel captures only inside this scope, so the
    /// OnRoomDestroyed/OnItemDestroyed listeners (ref-struct event parameters) need no hooks.</summary>
    [HarmonyPatch(typeof(TPS.Game.UI.WidgetWorkstation.__c__DisplayClass34_0), nameof(TPS.Game.UI.WidgetWorkstation.__c__DisplayClass34_0._OnStartStopProjectClicked_b__0))]
    static class Work_CancelUi
    {
        public static int Depth;
        static void Prefix() { Depth++; }
        static void Finalizer() { if (Depth > 0) Depth--; }
    }
}
