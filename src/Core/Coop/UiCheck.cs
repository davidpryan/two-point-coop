using System;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>What the test bot's check of the co-op interface needs from a game.</summary>
    public sealed class UiCheckHost
    {
        /// <summary>Shows a part: "window", "help", "settings", "key" (the Settings wait for a key), "nokey", "closed", "chat", "nochat".</summary>
        public Action<string> Show;
        /// <summary>The window is open; the chat box is.</summary>
        public Func<bool> WindowOpen, ChatOpen;
        /// <summary>Errors while drawing, since the start.</summary>
        public Func<int> Errors;
        /// <summary>The interface was drawn within the last frames.</summary>
        public Func<bool> Drawing;
        /// <summary>Null when the whole window is on the screen, else what is wrong.</summary>
        public Func<string> Fit;
        /// <summary>The game's own keys are held back now.</summary>
        public Func<bool> KeysHeld;
        /// <summary>In a running session (the chat exists).</summary>
        public Func<bool> Live;
    }

    /// <summary>Walks through the co-op window the way a player does and checks each part a moment later: it draws without errors, fits on the
    /// screen, and has the keyboard exactly while something is typed or a key is chosen. The keys that stay held after typing are the
    /// failure that would hurt most, so every part that takes them is followed by one that must have given them back. Game-free.</summary>
    public sealed class UiCheck
    {
        public const double PartSeconds = 0.8;
        static readonly string[] All = { "window", "help", "settings", "key", "nokey", "closed", "chat", "nochat" };

        readonly UiCheckHost _h;
        int _i = -1, _errors;
        double _at;
        public UiCheck(UiCheckHost h) { _h = h; Done = ""; }

        /// <summary>The parts that passed.</summary>
        public string Done { get; private set; }
        public string Part { get { return _i >= 0 && _i < All.Length ? All[_i] : ""; } }

        /// <summary>Once per frame. Null = not finished, "" = everything passed, else what failed (the interface is closed again).</summary>
        public string Step(double now)
        {
            if (_i < 0) { _errors = _h.Errors(); return Next(now); }
            if (now - _at < PartSeconds) return null;
            string bad = Wrong(All[_i]);
            if (bad != null)
            {
                bad = All[_i] + ": " + bad;
                foreach (string p in new[] { "nokey", "nochat", "closed" }) try { _h.Show(p); } catch (Exception) { }
                return bad;
            }
            Done += (Done.Length > 0 ? " " : "") + All[_i];
            return Next(now);
        }

        string Next(double now)
        {
            _i++;
            if (_i < All.Length && All[_i] == "chat" && !_h.Live()) _i = All.Length;
            if (_i >= All.Length) return "";
            _at = now;
            _h.Show(All[_i]);
            return null;
        }

        string Wrong(string part)
        {
            if (_h.Errors() != _errors) return (_h.Errors() - _errors) + " drawing error(s), see the log";
            if (!_h.Drawing()) return "nothing is drawn";
            bool chat = part == "chat", window = part != "closed" && part != "nochat" && !chat, keys = chat || part == "key";
            if (_h.WindowOpen() != window) return "the window is " + (window ? "closed" : "still open");
            if (_h.ChatOpen() != chat) return "the chat box is " + (chat ? "not open" : "still open");
            if (_h.KeysHeld() != keys) return keys ? "the game still gets the keys while the player types" : "the game's keys are still held back";
            return window ? _h.Fit() : null;
        }
    }
}
