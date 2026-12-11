using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

namespace TpcCoop.Game
{
    /// <summary>Every game type and member the Campus plugin touches, by name, found at runtime in the Il2CppInterop proxy
    /// assemblies (BepInEx\interop). Nothing here is confirmed for Two Point Campus yet: the names are what Two Point Hospital
    /// (TH20, Mono) and Two Point Museum (TPS.Game, IL2CPP) call the same thing, see campus/hooks/candidates.md. The first run
    /// on the PC writes BepInEx\campus-recon.txt saying which resolved; fix this table, not the code that uses it.
    ///
    /// A type is matched by simple name in any non-Unity, non-System interop assembly; with several matches the first one
    /// whose namespace is in <see cref="PreferredNamespaces"/> wins and the rest are listed in the recon file.</summary>
    public static class Names
    {
        public static readonly string[] PreferredNamespaces = { "TPS.Game", "TPC", "TPC.Game", "TH20", "TPS.Core" };

        // time
        public static readonly string[] GameTime = { "GameTime" };
        public static readonly string[] PausedProp = { "IsPausedByUser", "PausedByUser" };
        public static readonly string[] SpeedProp = { "TimeScaleIndex", "SpeedIndex" };
        public static readonly string[] TogglePause = { "TogglePause" };
        public static readonly string[] SpeedUp = { "IncreaseTimeScale" };
        public static readonly string[] SpeedDown = { "DecreaseTimeScale" };
        /// <summary>Methods that run on the GameTime object soon after a level loads; a postfix captures the instance.</summary>
        public static readonly string[] GameTimeAlive = { "Init", "Update", "Tick" };

        // money
        public static readonly string[] FinanceManager = { "FinanceManager" };
        public static readonly string[] BalanceProp = { "Balance" };

        // level
        public static readonly string[] LevelManager = { "LevelManager" };
        public static readonly string[] LevelProp = { "Level", "CurrentLevel" };
        public static readonly string[] LevelConfigProp = { "LevelConfig", "Config" };
        public static readonly string[] Instance = { "Instance", "instance", "Current" };
        public static readonly string[] LoadingProp = { "LoadingLevel", "IsLoading", "Loading" };

        // The app object. Hospital 1.30.0 [IL]: TH20.App (singleton) with Level, IsLoading, QuitToMenuDontSave();
        // Level has GameTime and FinanceManager properties (GameTime is not a singleton there). Museum: GameApp.Instance.
        public static readonly string[] AppTypes = { "GameApp", "App" };
        public static readonly string[] AppLevelProp = { "Level", "CurrentLevel" };
        public static readonly string[] LevelGameTimeProp = { "GameTime" };
        public static readonly string[] LevelFinanceProp = { "FinanceManager" };

        // A client leaving the host's campus goes back to the main menu WITHOUT saving. Only no-save variants are listed:
        // Hospital's App.QuitToMenu() saves first. Hospital: App.QuitToMenuDontSave() [IL]; Museum: GameApp.Debug_QuitToMenuDontSave().
        public static readonly string[] QuitToMenuTypes = { "GameApp", "App" };
        public static readonly string[] QuitToMenu = { "QuitToMenuDontSave", "Debug_QuitToMenuDontSave" };

        // Level object-id counter (src/Game/ReflectIds.cs). Museum [IL-names]: TPS.Core.Entities.ManagedEntityDirectory.NextLevelID,
        // TryGetReference(long, out ManagedEntity, bool). Hospital has per-type ids only (RoomItem._nextID).
        public static readonly string[] IdDirectory = { "ManagedEntityDirectory" };
        public static readonly string[] IdNext = { "NextLevelID", "NextID" };
        public static readonly string[] IdLookup = { "TryGetReference" };

        // Save entry points skipped while SaveGuard.Blocked (client in a session, a join, the host's campus loaded).
        // Hospital 1.30.0 [IL] App: AutoSaveDeferred, AutoSaveWithOverlay, QuickSaveInstantly, QuickSaveDeferred, Save(name),
        // SaveMetagameInstantly, SaveMetagameDeferred. Museum [IL-names] LevelManager: RequestSave, QuickSave.
        // Only void methods are patched (a skipped method returning a coroutine or a value could break its caller).
        public static readonly string[] SaveTypes = { "GameApp", "App", "LevelManager" };
        public static readonly string[] SaveMethods =
        {
            "AutoSave", "AutoSaveDeferred", "AutoSaveWithOverlay", "QuickSave", "QuickSaveInstantly", "QuickSaveDeferred", "Save",
            "SaveMetagameInstantly", "SaveMetagameDeferred", "RequestSave",
        };

        // per-frame pump fallback if BasePlugin.AddComponent fails (ClassInjector broke on Museum's Unity 6, not expected on Unity 2020)
        public static readonly string[] AppUpdate = { "GameApp", "App" };

        // Campus-only areas for recon (not used by code yet; listed so the first run reports them)
        public static readonly string[] ReconOnly =
        {
            "CourseManager", "Course", "CourseDefinition", "CurriculumManager", "TuitionManager", "StudentManager", "Student",
            "ClubManager", "Club", "PartyManager", "EventManager", "AcademicYear", "TermManager", "TimelineManager",
            "JobApplicantManager", "StaffManager", "CharacterManager", "ResearchManager", "LoanManager", "MarketingManager",
            "BuildingLogic", "CursorModePlaceItem", "CursorModeRoomBuild", "SaveSystem", "SaveManager", "LevelSaveDataCreator",
            "KudoshManager", "ObjectiveManager", "WorldState", "ManagedEntityDirectory", "InWorldMessages",
            "MetagameMapManager", "GameModeFrontend", "GameModeManager", "SaveFileHeader", "LevelSaveData", "QuitGame", "GameEvents",
        };

        static List<Type> _all;

        /// <summary>Every type in the game's interop assemblies (not UnityEngine*, Unity.*, System*, Il2Cpp*, mscorlib, BepInEx).</summary>
        public static List<Type> GameTypes
        {
            get
            {
                if (_all != null) return _all;
                _all = new List<Type>();
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    string n = asm.GetName().Name ?? "";
                    if (n.StartsWith("UnityEngine") || n.StartsWith("Unity.") || n.StartsWith("System") || n.StartsWith("Il2Cpp")
                        || n.StartsWith("mscorlib") || n.StartsWith("BepInEx") || n.StartsWith("0Harmony") || n.StartsWith("Mono")
                        || n.StartsWith("TpcCoop") || n.StartsWith("netstandard") || n.StartsWith("Microsoft")) continue;
                    try { _all.AddRange(asm.GetTypes()); }
                    catch (ReflectionTypeLoadException ex) { _all.AddRange(ex.Types.Where(t => t != null)); }
                    catch (Exception) { }
                }
                return _all;
            }
        }

        public static List<Type> All(string[] names)
        {
            return GameTypes.Where(t => names.Contains(t.Name)).ToList();
        }

        public static Type Find(string[] names)
        {
            var hits = All(names);
            if (hits.Count == 0) return null;
            foreach (var ns in PreferredNamespaces) { var t = hits.FirstOrDefault(h => h.Namespace == ns); if (t != null) return t; }
            return hits[0];
        }

        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        public static PropertyInfo Prop(Type t, string[] names)
        {
            if (t == null) return null;
            foreach (var n in names) { var p = t.GetProperty(n, Any); if (p != null) return p; }
            return null;
        }

        /// <summary>First non-generic method with one of these names (fewest parameters first), declared on the type itself
        /// before any inherited one: patching a base-class method would hook every other type that shares it.</summary>
        public static MethodInfo Method(Type t, string[] names)
        {
            if (t == null) return null;
            foreach (var declaredOnly in new[] { true, false })
            {
                foreach (var n in names)
                {
                    var m = t.GetMethods(Any | (declaredOnly ? BindingFlags.DeclaredOnly : 0))
                        .Where(x => x.Name == n && !x.IsGenericMethodDefinition && !x.IsAbstract)
                        .OrderBy(x => x.GetParameters().Length).FirstOrDefault();
                    if (m != null) return m;
                }
            }
            return null;
        }

        /// <summary>Static singleton of a type (Instance property or field), or null.</summary>
        public static object Singleton(Type t)
        {
            if (t == null) return null;
            for (var cur = t; cur != null; cur = cur.BaseType)
            {
                foreach (var n in Instance)
                {
                    var p = cur.GetProperty(n, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.FlattenHierarchy);
                    if (p != null && p.GetIndexParameters().Length == 0) { try { var v = p.GetValue(null, null); if (v != null) return v; } catch (Exception) { } }
                    var f = cur.GetField(n, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.FlattenHierarchy);
                    if (f != null) { try { var v = f.GetValue(null); if (v != null) return v; } catch (Exception) { } }
                }
            }
            return null;
        }

        /// <summary>Recon report: what each name resolved to, plus the member lists of the matched types.</summary>
        public static string Report()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Two Point Campus co-op recon (names only; edit campus/src/Game/Names.cs to fix misses)");
            sb.AppendLine("# game types scanned: " + GameTypes.Count);
            var groups = new[]
            {
                new KeyValuePair<string, string[]>("GameTime", GameTime), new KeyValuePair<string, string[]>("FinanceManager", FinanceManager),
                new KeyValuePair<string, string[]>("LevelManager", LevelManager), new KeyValuePair<string, string[]>("AppUpdate", AppUpdate),
            };
            foreach (var g in groups)
            {
                var hits = All(g.Value);
                sb.AppendLine((hits.Count > 0 ? "OK      " : "MISSING ") + g.Key + " -> " + string.Join(", ", hits.Select(h => h.FullName + " [" + h.Assembly.GetName().Name + "]").ToArray()));
            }
            var gt = Find(GameTime);
            sb.AppendLine(Line("GameTime.paused", Prop(gt, PausedProp))); sb.AppendLine(Line("GameTime.speed", Prop(gt, SpeedProp)));
            sb.AppendLine(Line("GameTime.TogglePause", Method(gt, TogglePause))); sb.AppendLine(Line("GameTime.SpeedUp", Method(gt, SpeedUp)));
            sb.AppendLine(Line("GameTime.SpeedDown", Method(gt, SpeedDown))); sb.AppendLine(Line("GameTime.alive", Method(gt, GameTimeAlive)));
            var fm = Find(FinanceManager);
            sb.AppendLine(Line("FinanceManager.Balance", Prop(fm, BalanceProp)));
            var lm = Find(LevelManager);
            sb.AppendLine(Line("LevelManager.Level", Prop(lm, LevelProp)));
            sb.AppendLine(Line("LevelManager.loading", Prop(lm, LoadingProp)));
            var app = Find(AppTypes);
            sb.AppendLine(Line("App.Level", Prop(app, AppLevelProp))); sb.AppendLine(Line("App.loading", Prop(app, LoadingProp)));
            sb.AppendLine(Line("App.quit to menu without saving", Method(app, QuitToMenu)));
            sb.AppendLine(Line("ids: counter", Prop(Find(IdDirectory), IdNext))); sb.AppendLine(Line("ids: lookup", Method(Find(IdDirectory), IdLookup)));
            var lvType = Prop(app, AppLevelProp);
            if (lvType != null) { sb.AppendLine(Line("Level.GameTime", Prop(lvType.PropertyType, LevelGameTimeProp))); sb.AppendLine(Line("Level.FinanceManager", Prop(lvType.PropertyType, LevelFinanceProp))); }
            foreach (var n in ReconOnly)
            {
                var hits = All(new[] { n });
                sb.AppendLine((hits.Count > 0 ? "found   " : "absent  ") + n + (hits.Count > 0 ? " -> " + string.Join(", ", hits.Select(h => h.FullName).ToArray()) : ""));
            }
            sb.AppendLine();
            sb.AppendLine("# members of matched types");
            foreach (var t in new[] { gt, fm, lm }.Concat(ReconOnly.Select(n => Find(new[] { n }))).Where(t => t != null).Distinct())
            {
                sb.AppendLine("## " + t.FullName);
                foreach (var m in t.GetMethods(Any).Where(m => m.DeclaringType == t && !m.Name.StartsWith("get_") && !m.Name.StartsWith("set_")).Select(m => m.Name).Distinct().OrderBy(x => x))
                    sb.AppendLine("  m " + m);
                foreach (var p in t.GetProperties(Any).Where(p => p.DeclaringType == t).Select(p => p.PropertyType.Name + " " + p.Name).OrderBy(x => x))
                    sb.AppendLine("  p " + p);
            }
            return sb.ToString();
        }

        static string Line(string what, MemberInfo m)
        {
            return (m != null ? "OK      " : "MISSING ") + what + (m != null ? " -> " + m.DeclaringType.Name + "." + m.Name : "");
        }
    }
}
