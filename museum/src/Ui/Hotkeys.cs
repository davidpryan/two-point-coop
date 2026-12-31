using System;
using System.Collections.Generic;
using TwoPointCoop.Core.Coop;
using UnityEngine.InputSystem;

namespace TpmCoop.Ui
{
    /// <summary>Keys read once per frame from the Input System (the game's own input stack; legacy UnityEngine.Input may be
    /// disabled). The F8 ones work with or without the window, so they are also fallback (b) when the window cannot draw.
    ///   F8 (coop.cfg hotkey=)   open / close the co-op window
    ///   Ctrl+F8                 host on coop.cfg port (needs a museum loaded; waits for one otherwise)
    ///   Shift+F8                join coop.cfg ip:port
    ///   Ctrl+Shift+F8           leave / stop hosting
    /// In a running session, never while a text is typed (ours or the game's):
    ///   Enter, T                chat
    ///   Tab (held)              the players
    ///   G (pingkey=)            ping the spot under the pointer
    ///   H (jumpkey=)            look at the newest ping of another player
    /// T, G and H give way when the game's own controls use them (PickKeys).</summary>
    public static class Hotkeys
    {
        static Key _key = Key.F8, _chat = Key.T, _ping = Key.G, _jump = Key.H;
        static bool _inited;

        static string Text(Key k) { return k == Key.None ? "" : KeyNames.Label(k.ToString()) ?? k.ToString(); }
        public static string KeyName { get { return Text(_key); } }
        public static string PingName { get { return Text(_ping); } }
        public static string JumpName { get { return Text(_jump); } }
        public static string ChatName { get { return Text(_chat); } }

        /// <summary>The key in use for a setting of the window. Outside a session the ping and look keys are not picked yet: what coop.cfg says.</summary>
        public static string Shown(string setting)
        {
            if (setting == PlayerSettings.WindowKey) return _key.ToString();
            if (Runner.Session != null && setting == PlayerSettings.PingKey) return _ping.ToString();
            if (Runner.Session != null && setting == PlayerSettings.LookKey) return _jump.ToString();
            return CoopCfg.Current.Get(setting);
        }

        /// <summary>The Settings changed a key: it counts at once.</summary>
        public static void Changed() { ReadWindowKey(); PickKeys(); }
        public static string Help { get { return KeyName + " window, Ctrl+" + KeyName + " host, Shift+" + KeyName + " join, Ctrl+Shift+" + KeyName + " leave"; } }
        public static string InGameHelp
        {
            get
            {
                return (_chat == Key.None ? "Enter" : "Enter or " + ChatName) + ": chat.  Hold Tab: players and ping." + (_ping == Key.None ? "" : "  " + PingName + ": ping the spot under the pointer.")
                    + (_jump == Key.None ? "" : "  " + JumpName + ": look at the latest ping.");
            }
        }

        /// <summary>At the start of a session: the chat, ping and look keys, clear of the keys the game uses itself.</summary>
        public static void PickKeys()
        {
            try
            {
                var c = CoopCfg.Current;
                if (c == null) return;
                var used = new HashSet<string>(LocalView.UsedKeys(), StringComparer.Ordinal) { _key.ToString().ToLowerInvariant() };
                _chat = Take("chat", "T", false, used);
                if (c.JumpKeyChosen) used.Add(c.JumpKey.ToLowerInvariant());   // the player's own choice: ping must not move onto it
                _ping = Take("ping", c.PingKey, c.PingKeyChosen, used, "B", "N", "J", "K", "L", "P", "U", "Y");
                _jump = Take("look", c.JumpKey, c.JumpKeyChosen, used, "J", "K", "L", "Y", "U", "N", "M");
            }
            catch (Exception ex) { CoopPlugin.Error("hotkeys", ex); }
        }

        static Key Take(string what, string want, bool chosen, HashSet<string> used, params string[] others)
        {
            string got = GameKeys.Pick(want, chosen, used, others);
            Key k;
            if (got.Length == 0) k = Key.None;
            else if (!Enum.TryParse(got, true, out k) || !Enum.IsDefined(typeof(Key), k)) { CoopPlugin.Say("[coop] coop.cfg: there is no key '" + got + "' for " + what + "; that key is off"); k = Key.None; }
            if (!string.Equals(got, want, StringComparison.OrdinalIgnoreCase)) CoopPlugin.Say("[coop] the " + what + " key " + want + " is a key of the game: " + (k == Key.None ? "off" : "using " + k + " instead"));
            if (k != Key.None) used.Add(k.ToString().ToLowerInvariant());
            return k;
        }

        public static void Tick()
        {
            if (!_inited) { _inited = true; ReadWindowKey(); }
            if (UiInput.JustChoseKey) return;   // the key was pressed for the Settings
            if (UiInput.Pressed(_key)) WindowKey();
            if (Runner.Session == null || UiInput.JustTyped || LocalView.GameEditingText()) return;
            if (UiInput.Held(Key.LeftCtrl) || UiInput.Held(Key.RightCtrl) || UiInput.Held(Key.LeftAlt)) return;
            if (CoopUi.CanOpenChat && (UiInput.Pressed(Key.Enter) || UiInput.Pressed(Key.NumpadEnter) || UiInput.Pressed(_chat))) CoopUi.OpenChat();
            else if (UiInput.Pressed(_ping)) CoopUi.PingHere();
            else if (UiInput.Pressed(_jump)) CoopUi.LookAtPing();
        }

        static void ReadWindowKey()
        {
            var cfg = CoopCfg.Current;
            Key k;
            if (cfg != null && Enum.TryParse(cfg.Hotkey, true, out k) && Enum.IsDefined(typeof(Key), k) && k != Key.None) _key = k;
            else if (cfg != null) CoopPlugin.Say("[coop] coop.cfg: bad hotkey '" + cfg.Hotkey + "', using " + _key);
        }

        static void WindowKey()
        {
            bool ctrl = UiInput.Held(Key.LeftCtrl) || UiInput.Held(Key.RightCtrl), shift = UiInput.Held(Key.LeftShift) || UiInput.Held(Key.RightShift);
            var cfg = CoopCfg.Current;
            string err = null;
            if (ctrl && shift) { CoopCfg.Ctl.Leave(); CoopUi.Toast("Co-op: leaving", ToastKind.Info); }
            else if (ctrl)
            {
                if (CoopCfg.Ctl.TryHost(LinkKind.Tcp, cfg.Port, out err)) CoopUi.Toast("Co-op: hosting on port " + cfg.Port, ToastKind.Info);
            }
            else if (shift)
            {
                string wait = JoinFlow.JoinBlocked();
                if (wait != null) CoopUi.Toast("Co-op: wait a moment, " + wait, ToastKind.Warn);
                else if (CoopCfg.Ctl.TryJoin(LinkKind.Tcp, cfg.HostIp, cfg.Port, out err)) CoopUi.Toast("Co-op: joining " + CoopCfg.Ctl.Address + ":" + CoopCfg.Ctl.Port, ToastKind.Info);
            }
            else CoopUi.ToggleWindow();
            if (err != null) CoopUi.Toast(err, ToastKind.Error);
        }
    }
}
