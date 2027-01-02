using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TH20;
using UnityEngine;

namespace TwoPointCoop.Mod.Probes
{
    // Log-only probes. No behaviour change: each Prefix/Postfix only writes to probe.log and never throws.
    // Every class resolves its target in TargetMethod() so private members and overloads are explicit.
    // Keep this list in step with Expected below and with tools/hook-inventory (it reads the [HarmonyPatch] classes).

    [HarmonyPatch] static class Probe_ModifyBalance
    {
        static MethodBase TargetMethod() { return P.Find(typeof(FinanceManager), "ModifyBalance"); }   // private, ModifyBalanceParams (private nested)
        static void Prefix(object __instance, object[] __args)
        {
            P.Hit("FinanceManager.ModifyBalance", () =>
            {
                object p = __args[0];
                return "amount=" + P.Str(P.Member(p, "Amount")) + " earned=" + P.Str(P.Member(p, "ConsiderAsEarned"))
                    + " regular=" + P.Str(P.Member(p, "ConsiderAsRegularExpense")) + " room=" + P.Room(P.Member(p, "Room") as Room) + " balanceBefore=" + P.Bal();
            });
        }
    }

    [HarmonyPatch] static class Probe_ApplyRoomChanges
    {
        static MethodBase TargetMethod() { return P.Find(typeof(BuildingLogic), "ApplyRoomChanges"); }   // private
        static void Prefix(Room roomBeingEdited, FloorPlan newFloorPlan)
        {
            P.Hit("BuildingLogic.ApplyRoomChanges", () => "edited=" + P.Room(roomBeingEdited) + " newRoom=" + (roomBeingEdited == null) + " floorPlan=" + P.Str(newFloorPlan) + " balance=" + P.Bal());
        }
    }

    [HarmonyPatch] static class Probe_DeleteRoomInternal
    {
        static MethodBase TargetMethod() { return P.Find(typeof(BuildEvents), "DeleteRoomInternal"); }   // private, runs after the confirm popup
        static void Prefix(Room room) { P.Hit("BuildEvents.DeleteRoomInternal", () => P.Room(room) + " balance=" + P.Bal()); }
    }

    [HarmonyPatch] static class Probe_PlaceItem
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CursorRoomItem), "PlaceItem"); }   // private bool PlaceItem()
        static void Prefix(object __instance)
        {
            P.Hit("CursorRoomItem.PlaceItem", () =>
            {
                RoomItem item = P.Member(__instance, "_roomItem") as RoomItem;
                object fp = P.Member(__instance, "_floorPlan");
                return "item=" + (item == null ? "null" : item.Name + " pos=" + item.WorldPosition + " rot=" + item.Rotation + " cost=" + item.Cost) + " floorPlan=" + P.Str(fp) + " mode=" + P.Str(P.Member(__instance, "_editMode"));
            });
        }
    }

    [HarmonyPatch] static class Probe_CursorDeleteObject
    {
        static MethodBase TargetMethod() { return P.Find(typeof(BuildEvents), "CursorDeleteObject"); }   // private, ICursorSelectable
        static void Prefix(object[] __args)
        {
            P.Hit("BuildEvents.CursorDeleteObject", () =>
            {
                object o = __args[0]; RoomItem ri = o as RoomItem;
                return "target=" + (o == null ? "null" : o.GetType().Name) + (ri != null ? " item=" + ri.Name + " pos=" + ri.WorldPosition : "");
            });
        }
    }

    [HarmonyPatch] static class Probe_PlotBuy
    {
        static MethodBase TargetMethod() { return P.Find(typeof(HospitalPlot), "Buy", Type.EmptyTypes); }   // public void Buy()
        static void Prefix(HospitalPlot __instance)
        {
            P.Hit("HospitalPlot.Buy", () =>
            {
                var ws = Game.WorldState; int idx = ws == null ? -1 : ws.HospitalPlots.IndexOf(__instance);
                return "plotIndex=" + idx + " cost=" + __instance.Definition.Cost + " name=" + __instance.Definition.NameLocalised.Translation + " balance=" + P.Bal();
            });
        }
    }

    [HarmonyPatch] static class Probe_CreatePatient
    {
        // the 7-parameter factory (CharacterManager.cs: CreatePatient(IllnessDefinition, Vector3, PatientDefinition, bool, bool, int, string))
        static MethodBase TargetMethod()
        {
            return P.Find(typeof(CharacterManager), "CreatePatient",
                new[] { typeof(IllnessDefinition), typeof(Vector3), typeof(PatientDefinition), typeof(bool), typeof(bool), typeof(int), typeof(string) });
        }
        static void Prefix(IllnessDefinition illnessDefinition, Vector3 position, int ambulanceID, string emergencyID)
        {
            P.Hit("CharacterManager.CreatePatient", () => "illness=" + P.Str(illnessDefinition) + " pos=" + position + " ambulanceId=" + ambulanceID + " emergency='" + emergencyID + "'");
        }
        static void Postfix(Patient __result) { P.Hit("CharacterManager.CreatePatient.result", () => __result == null ? "null" : "patientId=" + __result.ID + " name=" + __result.Name); }
    }

    [HarmonyPatch] static class Probe_DestroyCharacter
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "DestroyCharacter"); }   // public void DestroyCharacter(Character)
        static void Prefix(Character character) { P.Hit("CharacterManager.DestroyCharacter", () => character == null ? "null" : character.GetType().Name + "#" + character.ID + " " + character.Name); }
    }

    [HarmonyPatch] static class Probe_SpawnStaff
    {
        static MethodBase TargetMethod() { return P.Find(typeof(CharacterManager), "SpawnStaff"); }   // public Staff SpawnStaff(JobApplicant, Vector3, bool)
        static void Prefix(JobApplicant applicant, Vector3 position, bool navDisabled) { P.Hit("CharacterManager.SpawnStaff", () => "applicant=" + P.Str(applicant) + " pos=" + position + " navDisabled=" + navDisabled); }
        static void Postfix(Staff __result) { P.Hit("CharacterManager.SpawnStaff.result", () => __result == null ? "null" : "staffId=" + __result.ID + " name=" + __result.Name); }
    }

    [HarmonyPatch] static class Probe_AddApplicant
    {
        static MethodBase TargetMethod() { return P.Find(typeof(JobApplicantPool), "AddApplicant"); }   // public, one overload
        static void Postfix(JobApplicantPool __instance)
        {
            P.Hit("JobApplicantPool.AddApplicant", () =>
            {
                var list = P.Member(__instance, "Applicants") as System.Collections.ICollection;
                var def = P.Member(__instance, "_staffDefinition") as StaffDefinition;
                // S61-1: Harmony runs this postfix also when the bridge's prefix skipped the call (a client's own pool timer), so a
                // client's count of these lines is not the number of applicants it made (run 379 read "77 vs 62" as pool drift)
                bool skipped = TwoPointCoop.Mod.Bridge.GameBridge.IsClient && !TwoPointCoop.Mod.Bridge.GameBridge.Applying;
                return "pool=" + (def != null ? def._type.ToString() : "?") + " applicantsNow=" + (list == null ? "?" : list.Count.ToString()) + (skipped ? " (skipped: client, the host's pool decides)" : "");
            });
        }
    }

    [HarmonyPatch] static class Probe_StaffFire
    {
        static MethodBase TargetMethod() { return P.Find(typeof(Staff), "Fire"); }   // public void Fire()
        static void Prefix(Staff __instance) { P.Hit("Staff.Fire", () => "staffId=" + __instance.ID + " name=" + __instance.Name); }
    }

    [HarmonyPatch] static class Probe_UpdateTimeScale
    {
        static float _last = float.NaN;
        static MethodBase TargetMethod() { return P.Find(typeof(GameTime), "UpdateTimeScale"); }   // private
        static void Postfix(GameTime __instance)
        {
            try
            {
                float now = Time.timeScale;
                if (now == _last) return;   // log only on change
                float prev = _last; _last = now;
                Report(__instance, prev, now);
            }
            catch (Exception) { }
        }

        // S35-F2: the lambda's captures (the parameter among them) made a closure object on every call, change or not; in a method
        // of its own it is made only when the scale changed
        static void Report(GameTime gt, float prev, float now)
        {
            P.Hit("GameTime.UpdateTimeScale", () => "timeScale " + prev + " -> " + now + " index=" + gt.TimeScaleIndex + " pausedByUser=" + gt.IsPausedByUser
                + " pausedByMenu=" + gt.IsPausedByMenu + " superPaused=" + gt.IsSuperPaused);
        }
    }

    [HarmonyPatch] static class Probe_TimelineUpdate
    {
        static int _day = -1, _month = -1, _year = -1;
        static MethodBase TargetMethod() { return P.Find(typeof(TimelineManager), "Update"); }   // public void Update(float)
        static void Postfix(TimelineManager __instance)
        {
            try
            {
                if (__instance.Day == _day && __instance.Month == _month && __instance.Year == _year) return;
                _day = __instance.Day; _month = __instance.Month; _year = __instance.Year;
                Report(__instance);
            }
            catch (Exception) { }
        }

        // S35-F2: as Probe_UpdateTimeScale, the closure is made only on a new day, not every frame
        static void Report(TimelineManager tm)
        {
            P.Hit("TimelineManager.DayTick", () => "date=" + (_day + 1) + "/" + (_month + 1) + "/" + (_year + 1) + " totalDays=" + tm.TotalGameDaysPassed + " balance=" + P.Bal());
        }
    }

    [HarmonyPatch] static class Probe_AppLoad
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "Load"); }   // public void Load(SaveFileHeader)
        static void Prefix(object[] __args) { P.Hit("App.Load", () => "save=" + P.Str(P.Member(__args[0], "Name")) + " level=" + P.Str(P.Member(__args[0], "LevelID")) + " saveVersion=" + P.Str(P.Member(__args[0], "Version"))); }
    }

    [HarmonyPatch] static class Probe_QuickSave
    {
        static MethodBase TargetMethod() { return P.Find(typeof(App), "QuickSaveInstantly"); }   // public void QuickSaveInstantly()
        static void Prefix() { P.Hit("App.QuickSaveInstantly", () => "balance=" + P.Bal()); }
    }

    [HarmonyPatch] static class Probe_ChallengePlay
    {
        static MethodBase TargetMethod() { return P.Find(typeof(ChallengeSchedule), "Play"); }   // private void Play()
        static void Prefix() { P.Hit("ChallengeSchedule.Play", () => "(challenge chosen with GlobalRandomInstance)"); }
    }

    /// <summary>Capture of the App instance, and the per-frame heartbeat for logs that need it. Not a probe: changes nothing.</summary>
    [HarmonyPatch] static class Hook_MainScriptUpdate
    {
        static FieldInfo _appField;
        static MethodBase TargetMethod() { return P.Find(typeof(MainScript), "Update"); }   // private void Update()
        static void Postfix(MainScript __instance)
        {
            try
            {
                if (_appField == null) _appField = AccessTools.Field(typeof(MainScript), "_app");
                App a = _appField.GetValue(__instance) as App;
                if (a != null && !ReferenceEquals(a, Game.App))
                {
                    Game.App = a;
                    Log.Write("App captured; game version " + Game.VersionString + " tested=" + Game.VersionTested);
                    Game.LogDlcOnce();
                }
            }
            catch (Exception) { }
        }
    }

    internal static class ProbeSet
    {
        /// <summary>Every patch class we expect to be applied. A class that fails to patch is reported and fails the load.</summary>
        public static readonly Type[] Expected =
        {
            typeof(Probe_ModifyBalance), typeof(Probe_ApplyRoomChanges), typeof(Probe_DeleteRoomInternal), typeof(Probe_PlaceItem),
            typeof(Probe_CursorDeleteObject), typeof(Probe_PlotBuy), typeof(Probe_CreatePatient), typeof(Probe_DestroyCharacter),
            typeof(Probe_SpawnStaff), typeof(Probe_AddApplicant), typeof(Probe_StaffFire), typeof(Probe_UpdateTimeScale),
            typeof(Probe_TimelineUpdate), typeof(Probe_AppLoad), typeof(Probe_QuickSave), typeof(Probe_ChallengePlay), typeof(Hook_MainScriptUpdate)
        };
    }
}
