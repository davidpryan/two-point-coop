using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>What a player is doing, as the game side saw it. The words are made here so every game says it the same way.</summary>
    public enum PresenceKind { None, BuildRoom, EditRoom, PlaceItem, MoveItem, Carry, Menu }

    /// <summary>A player's current activity ("editing the GP's Office"), shown next to their name. Travels in the optional "do" field.</summary>
    public static class PresenceText
    {
        public const int MaxLength = 40;
        public const string Away = "away";

        /// <summary>One short printable line: no control, formatting (right-to-left marks...) or tag characters, blanks collapsed.</summary>
        public static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder();
            bool space = false;
            int seen = 0;
            foreach (char c in s)
            {
                if (++seen > 400 || sb.Length >= MaxLength) break;
                if (char.IsWhiteSpace(c)) { space = sb.Length > 0; continue; }
                if (c == '<' || c == '>' || char.IsControl(c) || char.IsSurrogate(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format) continue;
                if (space) { sb.Append(' '); space = false; if (sb.Length >= MaxLength) break; }
                sb.Append(c);
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>The words for an activity. <paramref name="noun"/> is the room, item or person (empty = unknown), or for Menu the whole phrase ("in the staff menu").</summary>
        public static string Of(PresenceKind kind, string noun)
        {
            string n = Clean(noun);
            switch (kind)
            {
                case PresenceKind.BuildRoom: return Clean("building " + ActivityText.Art(n, "a room"));
                case PresenceKind.EditRoom: return Clean("editing " + (n.Length == 0 ? "a room" : ActivityText.The(n)));
                case PresenceKind.PlaceItem: return Clean("placing " + ActivityText.Art(n, "an item"));
                case PresenceKind.MoveItem: return Clean("moving " + ActivityText.Art(n, "an item"));
                case PresenceKind.Carry: return Clean("placing " + (n.Length == 0 ? "someone" : n));
                case PresenceKind.Menu: return n;
                default: return "";
            }
        }

        /// <summary>What to show after a player's name, "" = nothing (a loading player's activity is the loading).</summary>
        public static string Shown(PlayerInfo p) { return p == null || p.Loading ? "" : Clean(p.Doing); }

        /// <summary>The label at another player's cursor: the name, then what they hold in brackets, else what they are doing.</summary>
        public static string CursorLabel(PlayerInfo p)
        {
            string name = string.IsNullOrEmpty(p.Name) ? "Player " + (p.Index + 1) : p.Name;
            if (!string.IsNullOrEmpty(p.Held)) return name + " [" + p.Held + "]";
            string d = Shown(p);
            return d.Length == 0 ? name : name + " (" + d + ")";
        }

        /// <summary>A player's cursor position is known (nothing has been heard yet = exactly 0, 0, 0).</summary>
        public static bool HasSpot(PlayerInfo p) { return p != null && !p.Loading && (p.CursorX != 0f || p.CursorY != 0f || p.CursorZ != 0f) && PingBoard.Valid(p.CursorX, p.CursorY, p.CursorZ); }
    }

    /// <summary>This player's own activity: the game side reports input every frame and what it sees a few times a second; "away" after two
    /// minutes without input. The text changes at most once per <see cref="MinSeconds"/> so flicking through menus sends little.</summary>
    public sealed class PresenceTracker
    {
        public double AwaySeconds = 120, MinSeconds = 1;
        double _lastInput = double.NaN, _changedAt = double.NegativeInfinity;
        string _seen = "", _text = "";

        public void Input(double now) { _lastInput = now; }
        public void Report(string text) { _seen = PresenceText.Clean(text); }

        public string Current(double now)
        {
            if (double.IsNaN(_lastInput) || now < _lastInput) _lastInput = now;
            string want = now - _lastInput >= AwaySeconds ? PresenceText.Away : _seen;
            // coming back from "away" shows at once
            if (want != _text && (_text == PresenceText.Away || now - _changedAt >= MinSeconds || now < _changedAt)) { _text = want; _changedAt = now; }
            return _text;
        }

        public void Reset() { _lastInput = double.NaN; _changedAt = double.NegativeInfinity; _seen = _text = ""; }
    }

    /// <summary>Other players' pings: when to say so in words, and the latest one for the "look" key (kept longer than its marker lives).</summary>
    public sealed class PingNotes
    {
        /// <summary>One line per player per this many seconds, however often they ping.</summary>
        public double QuietSeconds = 12;
        /// <summary>How long the "look" key still goes to a ping.</summary>
        public double KeepSeconds = 120;
        readonly Dictionary<int, double> _told = new Dictionary<int, double>();
        PingMark _latest;

        /// <summary>A ping arrived. Returns the feed text after the player's name ("pinged a spot. H to look"), or null for none
        /// (this player's own, or that player was announced a moment ago). <paramref name="key"/>: the look key's name, "" when it is off.</summary>
        public string Add(int from, int local, string name, float x, float y, float z, double now, string key)
        {
            if (from == local || from < 0 || !PingBoard.Valid(x, y, z)) return null;
            _latest = new PingMark { From = from, Name = name ?? "", X = x, Y = y, Z = z, Born = now };
            double t;
            if (_told.TryGetValue(from, out t) && now >= t && now - t < QuietSeconds) return null;
            _told[from] = now;
            return "pinged a spot" + (string.IsNullOrEmpty(key) ? "" : ". " + key + " to look");
        }

        /// <summary>The newest ping of another player, or null when there is none or it is too old.</summary>
        public PingMark Latest(double now) { return _latest != null && now - _latest.Born <= KeepSeconds ? _latest : null; }

        public void Clear() { _told.Clear(); _latest = null; }
    }

    /// <summary>A button that needs a second click: the first arms it for a few seconds. A double click does not count as both.</summary>
    public sealed class ConfirmClick
    {
        public double ArmedSeconds = 5, MinGap = 0.4;
        string _key; double _at;

        public bool Armed(string key, double now) { return _key != null && _key == key && now - _at < ArmedSeconds && now >= _at; }

        /// <summary>True on the confirming click.</summary>
        public bool Click(string key, double now)
        {
            if (!Armed(key, now)) { _key = key; _at = now; return false; }
            if (now - _at < MinGap) return false;
            _key = null;
            return true;
        }
    }
}
