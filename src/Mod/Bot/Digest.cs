using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TH20;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>Small comparable summary of the running level, for "expect" steps and for diffing two copies.
    /// Keys: balance, day, rooms, items, hospital-items, staff, patients, speed, paused, reputation (when readable).</summary>
    public static class Digest
    {
        public static readonly string[] Keys = { "balance", "day", "rooms", "items", "hospital-items", "staff", "patients", "speed", "paused", "gamehours" };

        public static bool TryGet(string key, out double value)
        {
            value = 0;
            Level l = Game.Level;
            if (l == null) return false;
            switch (key.ToLowerInvariant())
            {
                case "balance": value = l.FinanceManager.Balance; return true;
                case "day": value = l.TimelineManager.TotalGameDaysPassed; return true;
                case "rooms": value = CountRooms(l, false); return true;
                case "items": value = CountItems(l, false); return true;
                case "hospital-items": value = CountItems(l, true); return true;
                case "staff": value = l.CharacterManager.StaffMembers.Count; return true;
                case "patients": value = l.CharacterManager.Patients.Count; return true;
                case "gamehours": value = GameHours(l); return true;
                case "speed": value = l.GameTime.TimeScaleIndex; return true;
                case "paused": value = l.GameTime.IsPausedByUser ? 1 : 0; return true;
            }
            return false;
        }

        /// <summary>Total elapsed game time in hours: whole days * 24 + the clock inside the current day.</summary>
        public static double GameHours(Level l)
        {
            TimelineManager tm = l.TimelineManager;
            return tm.TotalGameDaysPassed * 24.0 + tm.Hour + tm.Minutes / 60.0;
        }

        static int CountRooms(Level l, bool hospital)
        {
            int n = 0;
            foreach (Room r in l.WorldState.AllRooms)
                if (!r.Definition.IsHospitalOrBay && !r.Definition.IsHospitalUnbuilt) n++;
            return n;
        }

        static int CountItems(Level l, bool hospital)
        {
            int n = 0;
            foreach (Room r in l.WorldState.AllRooms)
            {
                bool isHosp = r.Definition.IsHospitalOrBay || r.Definition.IsHospitalUnbuilt;
                if (isHosp == hospital && r.FloorPlan != null) n += TwoPointCoop.Mod.Bridge.SimItems.CountPersistent(r.FloorPlan);
            }
            return n;
        }

        public static string Line()
        {
            var sb = new StringBuilder("DIGEST");
            foreach (string k in Keys)
            {
                double v;
                sb.Append(' ').Append(k).Append('=').Append(TryGet(k, out v) ? v.ToString("0.##", CultureInfo.InvariantCulture) : "n/a");
            }
            return sb.ToString();
        }

        public static bool Compare(double have, string op, double want)
        {
            switch (op)
            {
                case "==": case "=": return Math.Abs(have - want) < 0.0001;
                case "!=": return Math.Abs(have - want) >= 0.0001;
                case ">=": return have >= want;
                case "<=": return have <= want;
                case ">": return have > want;
                case "<": return have < want;
            }
            throw new ArgumentException("unknown operator " + op);
        }
    }
}
