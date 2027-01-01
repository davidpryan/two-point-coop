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
        public static readonly string[] Keys = { "balance", "day", "rooms", "items", "hospital-items", "staff", "patients", "speed", "paused", "gamehours", "outcomes", "cured", "died", "queued", "requeueable" };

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
                case "staff": value = Bridge.GameBridge.StaffCountInStep(l.CharacterManager); return true;   // the host's new hire on its cursor is not hired yet (as people.staff)
                case "patients": value = l.CharacterManager.Patients.Count; return true;
                case "gamehours": value = GameHours(l); return true;
                case "speed": value = l.GameTime.TimeScaleIndex; return true;
                case "paused": value = l.GameTime.IsPausedByUser ? 1 : 0; return true;
                case "outcomes": return Outcomes(l, 0, out value);
                case "cured": return Outcomes(l, 1, out value);
                case "died": return Outcomes(l, 2, out value);
                case "queued": value = OrderOps.CountQueued(l, false); return true;        // in a room's queue (not a reception's); local sim
                case "requeueable": value = OrderOps.CountQueued(l, true); return true;   // ...while another room of that type exists (patient-order requeue)
                // S43-2: single HospitalPolicy values, for wait-until after a client's policy change (text key "policy" holds them all)
                case "policy.dx": value = Math.Round(l.HospitalPolicy.DiagnosisCertainty); return true;
                case "policy.queue": value = l.HospitalPolicy.QueueWarningLength; return true;
                case "policy.auto": value = l.HospitalPolicy.AutoSendForTreatment ? 1 : 0; return true;
                case "policy.leave": value = l.HospitalPolicy.StaffLeaveRooms ? 1 : 0; return true;
                case "policy.trainreq": value = l.HospitalPolicy.StaffTrainingRequests ? 1 : 0; return true;
                case "policy.promo": value = l.HospitalPolicy.StaffPromotion ? 1 : 0; return true;
            }
            return false;
        }

        // ---- patient outcomes: the level's own cumulative totals (LevelStatsDatabase.GetCumulativeLevelStats: treatment cures, deaths,
        // patients sent home, rage quits). They are saved with the level, so they survive a join or a resync on every copy (event
        // counters started at 0 after each reload), and the host mirrors them to clients ("mstats" cum, SimStats.cs) every 15 s.
        static bool Outcomes(Level l, int which, out double value)
        {
            value = 0;
            var db = l.LevelStatsDatabase;
            var c = db == null ? null : db.GetCumulativeLevelStats();
            if (c == null) return false;
            switch (which)
            {
                case 1: value = c.NumberOfTreatmentCures; break;
                case 2: value = c.NumberOfPatientDeaths; break;
                default: value = (double)c.NumberOfTreatmentCures + c.NumberOfPatientDeaths + c.NumberOfPatientsSentHome + c.NumberOfPatientRageQuits; break;
            }
            return true;
        }

        // S33-2: one bridge Digest() per answer or compare (each world./people. key used to build the whole digest again).
        static bool _batch, _batchHave;
        static IDictionary<string, string> _batchDigest;

        /// <summary>Starts a run of TryGetText calls that share one bridge digest; EndBatch ends it.</summary>
        public static void BeginBatch() { _batch = true; _batchHave = false; _batchDigest = null; }
        public static void EndBatch() { _batch = false; _batchHave = false; _batchDigest = null; }

        static IDictionary<string, string> BridgeDigest(TwoPointCoop.Mod.Bridge.GameBridge b)
        {
            if (!_batch) return b.Digest();
            if (!_batchHave) { _batchHave = true; _batchDigest = b.Digest(); }   // a throw leaves it null: every key then reads unknown
            return _batchDigest;
        }

        /// <summary>Value of any key as text: a bot key (number) or a key of the bridge's own digest (world.roomsettings, people.staffjobs,
        /// people.patients, world.items, ...; strings, hashes).</summary>
        public static bool TryGetText(string key, out string text)
        {
            double d;
            if (TryGet(key, out d)) { text = d.ToString("R", CultureInfo.InvariantCulture); return true; }
            text = null;
            if (string.Equals(key, "objectives", StringComparison.OrdinalIgnoreCase)) return Objectives(out text);
            // host rolls (Bridge/Sim/SimHostRolls.cs): raccoon raids "raccoons now/bins left", aliens "NetId:days to the next flash",
            // low-hygiene effects "NetId:effect"
            try
            {
                switch (key.ToLowerInvariant())
                {
                    case "racoons": text = TwoPointCoop.Mod.Bridge.GameBridge.RacoonDigest(); return true;
                    case "aliens": text = TwoPointCoop.Mod.Bridge.GameBridge.AlienDigest(); return true;
                    case "hygiene": text = TwoPointCoop.Mod.Bridge.GameBridge.HygieneDigest(); return true;
                    case "applicants": text = TwoPointCoop.Mod.Bridge.GameBridge.ApplicantDigest(); return true;
                }
            }
            catch (Exception ex) { text = "error: " + ex.GetType().Name; return true; }
            try { if (DigestPlayer.TryGet(key, out text) || ExtraOps.TryDigest(key, out text) || EventOps.TryDigest(key, out text) || GapOps.TryDigest(key, out text)) return true; }   // names, training, marketing, policy (DigestPlayer.cs)
            catch (Exception ex) { text = "error: " + ex.GetType().Name; return true; }
            try
            {
                var b = TwoPointCoop.Mod.Bridge.GameBridge.Instance;
                if (b == null) return false;
                string v;
                IDictionary<string, string> all = BridgeDigest(b);
                if (all != null && all.TryGetValue(key, out v)) { text = v; return true; }
            }
            catch (Exception) { }
            return false;
        }

        /// <summary>"objectives": each live objective and staff challenge with its sub-goals' progress (percent, 1 decimal), in the
        /// level script's order. Sub-goals that each copy recomputes from its own world every frame (attractiveness, thermal comfort)
        /// are left out, as the host does not mirror them (Sim/SimSubGoals.cs).</summary>
        static bool Objectives(out string text)
        {
            text = null;
            var lsm = Game.Level == null ? null : Game.Level.LevelScriptManager;
            if (lsm == null) return false;
            var sb = new StringBuilder();
            foreach (LevelObjective o in System.Linq.Enumerable.Concat(lsm.ActiveObjectives, System.Linq.Enumerable.Cast<LevelObjective>(lsm.StaffChallenges)))
            {
                if (o == null || o.State != Objective.ObjectiveState.Active || o.SubGoals == null) continue;
                sb.Append(o.GetType().Name).Append('[');
                foreach (ObjectiveSubGoal sg in o.SubGoals)
                {
                    if (sg == null) continue;
                    string t = sg.GetType().Name;
                    if (t.IndexOf("Attractiveness", StringComparison.Ordinal) >= 0 || t.IndexOf("ThermalComfort", StringComparison.Ordinal) >= 0) continue;
                    float pc; try { pc = sg.PercentComplete(); } catch (Exception) { pc = -1; }
                    sb.Append(t).Append('=').Append((Math.Round(pc * 1000) / 10).ToString("0.0", CultureInfo.InvariantCulture)).Append(';');
                }
                sb.Append(']');
            }
            text = sb.Length == 0 ? "none" : sb.ToString();
            return true;
        }

        /// <summary>True when the key is a bridge digest key (the ordered-stream ones; compared once the client applied the host's number).</summary>
        public static bool IsBridgeKey(string key) { return key.StartsWith("world.", StringComparison.OrdinalIgnoreCase) || key.StartsWith("people.", StringComparison.OrdinalIgnoreCase); }

        /// <summary>True for the value TryGetText gives when a digest threw ("error: X"); never equal to anything.</summary>
        public static bool IsError(string v) { return v != null && v.StartsWith("error:", StringComparison.Ordinal); }

        public static bool TextEquals(string a, string b)
        {
            double x, y;
            if (double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out x) && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out y)) return Math.Abs(x - y) <= 0.0001;
            return string.Equals(a, b, StringComparison.Ordinal);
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
            // SyncedRooms: a room in blueprint edit is out of AllRooms on the editor's copy only (as world.rooms counts it)
            foreach (Room r in TwoPointCoop.Mod.Bridge.GameBridge.SyncedRooms(l.WorldState, l))
                if (!r.Definition.IsHospitalOrBay && !r.Definition.IsHospitalUnbuilt) n++;
            return n;
        }

        static int CountItems(Level l, bool hospital)
        {
            int n = 0;
            foreach (Room r in TwoPointCoop.Mod.Bridge.GameBridge.SyncedRooms(l.WorldState, l))
            {
                bool isHosp = r.Definition.IsHospitalOrBay || r.Definition.IsHospitalUnbuilt;
                if (isHosp == hospital && r.FloorPlan != null && !(r.FloorPlan is BlueprintFloorPlan)) n += TwoPointCoop.Mod.Bridge.SimItems.CountPersistent(r.FloorPlan);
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
