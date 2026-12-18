using System;
using TwoPointCoop.Core.Coop;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace TpmCoop.Ui
{
    /// <summary>Keys read once per frame from the Input System (the game's own input stack; legacy UnityEngine.Input may be
    /// disabled). They work with or without the window, so they are also fallback (b) when the window cannot draw.
    ///   F8 (coop.cfg hotkey=)   open / close the co-op window
    ///   Ctrl+F8                 host on coop.cfg port (needs a museum loaded; waits for one otherwise)
    ///   Shift+F8                join coop.cfg ip:port
    ///   Ctrl+Shift+F8           leave / stop hosting</summary>
    public static class Hotkeys
    {
        static Key _key = Key.F8;
        static bool _inited;

        public static string KeyName { get { return _key.ToString(); } }
        public static string Help { get { return KeyName + " window, Ctrl+" + KeyName + " host, Shift+" + KeyName + " join, Ctrl+Shift+" + KeyName + " leave"; } }

        public static void Tick()
        {
            if (!_inited)
            {
                _inited = true;
                var cfg = CoopCfg.Current;
                Key k;
                if (cfg != null && Enum.TryParse(cfg.Hotkey, true, out k) && k != Key.None) _key = k;
                else if (cfg != null) CoopPlugin.Say("[coop] coop.cfg: bad hotkey '" + cfg.Hotkey + "', using F8");
            }
            Keyboard kb;
            try { kb = Keyboard.current; } catch (Exception) { return; }
            if (kb == null) return;
            KeyControl kc = kb[_key];
            if (kc == null || !kc.wasPressedThisFrame) return;
            bool ctrl = kb.ctrlKey.isPressed, shift = kb.shiftKey.isPressed;
            var cfg2 = CoopCfg.Current;
            string err = null;
            if (ctrl && shift) { CoopCfg.Ctl.Leave(); CoopUi.Toast("Co-op: leaving", ToastKind.Info); }
            else if (ctrl)
            {
                if (CoopCfg.Ctl.TryHost(LinkKind.Tcp, cfg2.Port, out err)) CoopUi.Toast("Co-op: hosting on port " + cfg2.Port, ToastKind.Info);
            }
            else if (shift)
            {
                if (JoinFlow.JoinBlocked() != null) CoopUi.Toast("Co-op: wait a moment, " + JoinFlow.JoinBlocked(), ToastKind.Warn); else if (CoopCfg.Ctl.TryJoin(LinkKind.Tcp, cfg2.HostIp, cfg2.Port, out err)) CoopUi.Toast("Co-op: joining " + cfg2.HostIp + ":" + cfg2.Port, ToastKind.Info);
            }
            else CoopUi.ToggleWindow();
            if (err != null) CoopUi.Toast(err, ToastKind.Error);
        }
    }
}
