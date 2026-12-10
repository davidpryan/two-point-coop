using System;
using System.Collections.Generic;
using System.Text;
using TH20;

namespace TwoPointCoop.Mod
{
    /// <summary>Handles on the running game. App is captured by a postfix on MainScript.Update (MainScript._app is private).</summary>
    public static class Game
    {
        public static readonly string[] TestedVersions = { "1.30.0" };

        public static App App { get; internal set; }
        public static Level Level { get { return App == null ? null : App.Level; } }
        public static WorldState WorldState { get { Level l = Level; return l == null ? null : l.WorldState; } }
        public static FinanceManager FinanceManager { get { Level l = Level; return l == null ? null : l.FinanceManager; } }
        public static GameTime GameTime { get { Level l = Level; return l == null ? null : l.GameTime; } }
        public static CursorManager CursorManager { get { Level l = Level; return l == null ? null : l.CursorManager; } }
        public static TimelineManager TimelineManager { get { Level l = Level; return l == null ? null : l.TimelineManager; } }

        public static string VersionString { get { VersionNumber v = GameVersionNumber.Version; return v.Major + "." + v.Minor + "." + v.Patch; } }
        public static bool VersionTested { get { return Array.IndexOf(TestedVersions, VersionString) >= 0; } }

        static bool _dlcLogged;
        internal static void LogDlcOnce()
        {
            if (_dlcLogged || App == null || App.DLCManager == null) return;
            _dlcLogged = true;
            try
            {
                var sb = new StringBuilder("DLC list:");
                foreach (var item in App.DLCManager.AvailableItems)
                {
                    DLCItemDefinition d = item.Instance;
                    string name; try { name = d.Name.Translation; } catch (Exception) { name = "?"; }
                    sb.Append("\n    ").Append(name).Append(" installed=").Append(App.DLCManager.IsDLCInstalled(d));
                }
                Log.Write(sb.ToString());
            }
            catch (Exception ex) { Log.Error("DLC list", ex); }
        }
    }
}
