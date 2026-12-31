using System;
using System.Collections.Generic;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>"Alice is editing", to be drawn at a room.</summary>
    public sealed class EditSign
    {
        public int Player; public long Room; public string Text = "";
        /// <summary>False: this copy does not have the room (yet), draw nothing.</summary>
        public bool HasSpot;
        public float X, Y, Z;
        /// <summary>0, or 1, 2... when others are in the same room: one line lower each.</summary>
        public int Row;
        internal string Name;
    }

    /// <summary>Which rooms the other players are editing (PlayerInfo.EditRoom in the player list), with the room's place looked up twice a
    /// second instead of every frame. Game-free; draws nothing.</summary>
    public sealed class EditSigns
    {
        public delegate bool SpotOf(long room, out float x, out float y, out float z);
        public const double LookEvery = 0.5;

        readonly SpotOf _spot;
        readonly List<EditSign> _signs = new List<EditSign>();
        double _next = double.NegativeInfinity; double _last;

        public EditSigns(SpotOf spot) { _spot = spot; }

        public int Count { get { return _signs.Count; } }
        public EditSign this[int i] { get { return _signs[i]; } }

        /// <summary>The other players as they arrived (up to 10 times a second).</summary>
        public void Set(IList<PlayerInfo> players, int me)
        {
            int n = 0; bool changed = false;
            if (players != null)
                for (int i = 0; i < players.Count; i++)
                {
                    var p = players[i];
                    if (p == null || p.Index == me || p.Loading || p.EditRoom <= 0) continue;
                    if (n == _signs.Count) _signs.Add(new EditSign());
                    var s = _signs[n++];
                    if (s.Text.Length > 0 && s.Player == p.Index && s.Room == p.EditRoom && s.Name == p.Name) continue;
                    s.Player = p.Index; s.Room = p.EditRoom; s.Name = p.Name; s.HasSpot = false; changed = true;
                    s.Text = CoopText.NoMarkup(string.IsNullOrEmpty(p.Name) ? "Player " + (p.Index + 1) : p.Name) + " is editing";
                }
            if (n < _signs.Count) { _signs.RemoveRange(n, _signs.Count - n); changed = true; }
            if (!changed) return;
            _next = double.NegativeInfinity;
            for (int i = 0; i < n; i++)
            {
                _signs[i].Row = 0;
                for (int k = 0; k < i; k++) if (_signs[k].Room == _signs[i].Room) _signs[i].Row++;
            }
        }

        /// <summary>Every drawn frame: looks the rooms up when it is time.</summary>
        public void Update(double now)
        {
            if (_signs.Count == 0 || (now < _next && now >= _last)) return;
            _next = now + LookEvery; _last = now;
            for (int i = 0; i < _signs.Count; i++)
            {
                var s = _signs[i];
                try { s.HasSpot = _spot != null && _spot(s.Room, out s.X, out s.Y, out s.Z) && PingBoard.Valid(s.X, s.Y, s.Z); } catch (Exception) { s.HasSpot = false; }
            }
        }

        public void Clear() { _signs.Clear(); _next = double.NegativeInfinity; }
    }
}
