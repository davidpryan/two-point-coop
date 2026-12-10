using System;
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
    /// has its own project list and progress. Replays look the project up by definition id; a copy without it logs and skips.
    /// Completion runs as simulation on every copy (points come from staff work, which diverges slightly) [guess].</summary>
    public static class Research
    {
        public static void Register()
        {
            ActionRegistry.On(ActionKind.AssignResearch, Sys.H(ApplyResearch));
            ActionRegistry.OnOp("research.greenlight", Sys.H((PlayerAction a, bool replay, out string refuse) =>
            {
                var p = Project(Sys.L(a.Get("project")), out refuse);
                if (p == null) return false;
                ResearchManager.Greenlight(p);
                return true;
            }));
            ActionRegistry.OnOp("workshop.start", Sys.H(ApplyWorkshopStart));
            ActionRegistry.OnOp("workshop.cancel", Sys.H((PlayerAction a, bool replay, out string refuse) =>
            {
                refuse = null;
                var wm = WorkshopManager.Instance;
                var room = Sys.Ref<RoomInstance>(Sys.L(a.Get("room")));
                if (wm == null || room == null) { refuse = "no such workshop"; return false; }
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
            refuse = "this copy does not have research project " + defId;
            return null;
        }

        static bool ApplyResearch(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var rm = ResearchManager.Instance;
            var room = Sys.Ref<RoomInstance>(Sys.L(a.Get("room")));
            if (rm == null || room == null) { refuse = "no such research room"; return false; }
            if (a.Get("end") == "1") { rm.EndProject(room); return true; }
            var p = Project(Sys.L(a.Get("project")), out refuse);
            if (p == null) return false;
            if (!replay && !rm.CanStart(p)) { refuse = "that project cannot start"; return false; }
            rm.StartProject(room, p);
            return true;
        }

        static bool ApplyWorkshopStart(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var wm = WorkshopManager.Instance;
            var room = Sys.Ref<RoomInstance>(Sys.L(a.Get("room")));
            var def = Sys.Def<WorkshopProjectDefinition>(Sys.L(a.Get("def")));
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
            return Sys.Run(out __state, ActionKind.AssignResearch, "room", Sys.S(Sys.IdOf(room)), "project", Sys.S(project.DefinitionID.ID));
        }
        static void Postfix(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.EndProject))]
    static class Res_End
    {
        static bool Prefix(RoomInstance room, out bool __state)
        {
            __state = false;
            if (room == null) return true;
            return Sys.Run(out __state, ActionKind.AssignResearch, "room", Sys.S(Sys.IdOf(room)), "end", "1");
        }
        static void Postfix(bool __state) { Sys.Unnest(__state); }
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

    /// <summary>Points arriving (and the completion they trigger) and room destruction end projects as simulation.</summary>
    [HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.Contribute))]
    static class Res_ContributeScope
    {
        static void Prefix() { Sys.SimDepth++; }
        static void Postfix() { if (Sys.SimDepth > 0) Sys.SimDepth--; }
    }

    [HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.OnRoomDestroyed))]
    static class Res_RoomScope
    {
        static void Prefix() { Sys.SimDepth++; }
        static void Postfix() { if (Sys.SimDepth > 0) Sys.SimDepth--; }
    }

    [HarmonyPatch(typeof(WorkshopManager), nameof(WorkshopManager.TryStartProject))]
    static class Work_Start
    {
        static bool Prefix(RoomInstance workshopRoom, WorkshopProjectDefinition projectDef, int projectCount, ref bool __result, out bool __state)
        {
            __state = false;
            if (workshopRoom == null || projectDef == null) return true;
            if (Sys.RunOp(out __state, "workshop.start", "room", Sys.S(Sys.IdOf(workshopRoom)), "def", Sys.S(Sys.DefId(projectDef)), "count", Sys.S(projectCount))) return true;
            __result = true;
            return false;
        }
        static void Postfix(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(WorkshopManager), nameof(WorkshopManager.RemoveProject))]
    static class Work_Cancel
    {
        static bool Prefix(RoomInstance workshopRoom, bool cancelled, ref bool __result, out bool __state)
        {
            __state = false;
            if (!cancelled || workshopRoom == null) return true;
            if (Sys.RunOp(out __state, "workshop.cancel", "room", Sys.S(Sys.IdOf(workshopRoom)))) return true;
            __result = true;
            return false;
        }
        static void Postfix(bool __state) { Sys.Unnest(__state); }
    }

    [HarmonyPatch(typeof(WorkshopManager), nameof(WorkshopManager.UpdateActiveProjects))]
    static class Work_UpdateScope
    {
        static void Prefix() { Sys.SimDepth++; }
        static void Postfix() { if (Sys.SimDepth > 0) Sys.SimDepth--; }
    }

    [HarmonyPatch(typeof(WorkshopManager), nameof(WorkshopManager.OnRoomDestroyed))]
    static class Work_RoomScope
    {
        static void Prefix() { Sys.SimDepth++; }
        static void Postfix() { if (Sys.SimDepth > 0) Sys.SimDepth--; }
    }

    [HarmonyPatch(typeof(WorkshopManager), nameof(WorkshopManager.OnItemDestroyed))]
    static class Work_ItemScope
    {
        static void Prefix() { Sys.SimDepth++; }
        static void Postfix() { if (Sys.SimDepth > 0) Sys.SimDepth--; }
    }
}
