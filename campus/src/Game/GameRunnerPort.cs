using System;
using System.Reflection;
using TwoPointCoop.Core.Coop;

namespace TpcCoop.Game
{
    /// <summary>IRunnerGame for the real game. Busy and "back to the main menu" are found by name (Names.LoadingProp,
    /// Names.QuitToMenu); unconfirmed until the recon run. Join flow hooks come with plan step 3.</summary>
    public sealed class GameRunnerPort : IRunnerGame
    {
        readonly Type _level, _app;
        readonly PropertyInfo _loading, _appLoading;

        public GameRunnerPort()
        {
            _level = Names.Find(Names.LevelManager);
            _loading = Names.Prop(_level, Names.LoadingProp);
            _app = Names.Find(Names.AppTypes);
            _appLoading = Names.Prop(_app, Names.LoadingProp);   // Hospital: App.IsLoading [IL]
        }

        public bool Busy { get { return Flag(_level, _loading) || Flag(_app, _appLoading); } }

        static bool Flag(Type t, PropertyInfo p)
        {
            if (t == null || p == null) return false;
            try { var o = Names.Singleton(t); return o != null && Convert.ToBoolean(p.GetValue(o, null)); }
            catch (Exception) { return false; }
        }

        /// <summary>Only quits to the menu when the host's campus may be loaded (JoinMachine.HostDataLoaded): a player who
        /// is still in their own campus stays there.</summary>
        public void LeaveHostGame() { CampusPlugin.GameImpl.Join.LeaveHostGame(); }

        /// <summary>Back to the main menu by name (Names.QuitToMenu); false when no such method was found.</summary>
        public static bool QuitToMenu()
        {
            foreach (var t in Names.All(Names.QuitToMenuTypes))
            {
                var m = Names.Method(t, Names.QuitToMenu);
                if (m == null || m.GetParameters().Length != 0) continue;
                try
                {
                    object target = m.IsStatic ? null : Names.Singleton(t);
                    if (!m.IsStatic && target == null) continue;
                    CampusLog.Say("[coop] back to the main menu via " + t.FullName + "." + m.Name);
                    m.Invoke(target, null);
                    return true;
                }
                catch (Exception ex) { CampusLog.Error("quit to menu via " + t.FullName + "." + m.Name, ex); }
            }
            CampusLog.Say("[coop] could not find a quit-to-menu method (see campus-recon.txt); the host's campus stays loaded and saving stays blocked");
            return false;
        }

        public void CancelJoin(string why) { CampusPlugin.GameImpl.Join.Cancel(why); }
        public string JoinPhase { get { return CampusPlugin.GameImpl.Join.Phase; } }
        public void Toast(string text, ToastKind kind) { CoopWindow.Toast(text, kind); }
    }
}
