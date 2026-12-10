using System;
using System.Collections.Generic;
using System.Reflection;

namespace TpcCoop.Game
{
    /// <summary>ICampusGame over the real game, by reflection on the Il2CppInterop proxies named in <see cref="Names"/>.
    /// Reflection rather than compile-time references so the plugin builds before anyone has looked at Campus's types, and a
    /// renamed member costs one feature, not the build. Hot paths are cached; nothing here runs more than a few times a second.
    ///
    /// Not done yet (plan step 3): SaveLevel/LoadLevel. Until then a client cannot join (the host's session refuses it with a
    /// clear reason) and the plugin is useful for recon and for solo/host testing of the intercepts.</summary>
    public sealed class ReflectGame : ICampusGame
    {
        readonly string _version;
        public ReflectGame(string version) { _version = version; Resolve(); }

        /// <summary>Set by the GameTime postfix in Patches; cleared when it is destroyed or a level unloads.</summary>
        public static object GameTimeObj;

        Type _gameTime, _finance, _level;
        PropertyInfo _paused, _speed, _balance, _levelProp, _levelConfig;

        void Resolve()
        {
            _gameTime = Names.Find(Names.GameTime);
            _paused = Names.Prop(_gameTime, Names.PausedProp);
            _speed = Names.Prop(_gameTime, Names.SpeedProp);
            _finance = Names.Find(Names.FinanceManager);
            _balance = Names.Prop(_finance, Names.BalanceProp);
            _level = Names.Find(Names.LevelManager);
            _levelProp = Names.Prop(_level, Names.LevelProp);
            _levelConfig = Names.Prop(_level, Names.LevelConfigProp);
        }

        public Type GameTimeType { get { return _gameTime; } }

        object LevelObj()
        {
            var lm = Names.Singleton(_level);
            if (lm == null || _levelProp == null) return null;
            try { return _levelProp.GetValue(lm, null); } catch (Exception) { return null; }
        }

        public bool InLevel
        {
            get
            {
                if (GameTimeObj == null) return false;
                if (_level == null || _levelProp == null) return true;   // no level manager found: GameTime alone decides
                return LevelObj() != null;
            }
        }

        public string LevelId
        {
            get
            {
                try
                {
                    var lm = Names.Singleton(_level);
                    var cfg = lm != null && _levelConfig != null ? _levelConfig.GetValue(lm, null) : null;
                    if (cfg != null) return cfg.ToString();
                    var lv = LevelObj();
                    return lv != null ? lv.ToString() : "";
                }
                catch (Exception) { return ""; }
            }
        }

        public string GameVersion { get { return _version; } }
        public IList<string> OwnedDlc { get { return new List<string>(); } }   // TODO: DLC (Space Academy, School Spirits, Medieval) for Joincheck

        public long Balance
        {
            get { var fm = Names.Singleton(_finance); return fm != null && _balance != null ? Convert.ToInt64(_balance.GetValue(fm, null)) : 0; }
            set { var fm = Names.Singleton(_finance); if (fm != null && _balance != null && _balance.CanWrite) _balance.SetValue(fm, Convert.ChangeType(value, _balance.PropertyType), null); }
        }

        public int SpeedIndex
        {
            get { return GameTimeObj != null && _speed != null ? Convert.ToInt32(_speed.GetValue(GameTimeObj, null)) : 0; }
            set { if (GameTimeObj != null && _speed != null && _speed.CanWrite) _speed.SetValue(GameTimeObj, Convert.ChangeType(value, _speed.PropertyType), null); }
        }

        public bool PausedByUser
        {
            get { return GameTimeObj != null && _paused != null && (bool)_paused.GetValue(GameTimeObj, null); }
            set { if (GameTimeObj != null && _paused != null && _paused.CanWrite) _paused.SetValue(GameTimeObj, value, null); }
        }

        public void ReadCalendar(out int year, out int month, out int day) { year = 0; month = 0; day = 0; }   // TODO: TimelineManager / academic year
        public int Rating { get { return -1; } }   // TODO: campus star rating

        public byte[] SaveLevel()
        {
            CampusLog.Say("[coop] join by save is not built for Campus yet (plan step 3)");
            return null;
        }

        public void LoadLevel(byte[] save, Action<bool> done) { done(false); }
    }
}
