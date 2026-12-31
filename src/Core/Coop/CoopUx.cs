using System;
using System.Collections.Generic;
using System.Text;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>What a player may do, as host-controlled switches (W7). Game-free; the host session checks them before it
    /// hands a request to the bridge. The host itself is never restricted.</summary>
    [Flags]
    public enum PermCategory
    {
        None = 0,
        /// <summary>Build, edit, sell rooms and items, buy plots, room settings and cosmetics.</summary>
        Build = 1,
        /// <summary>Hire, fire, train, promote and manage staff.</summary>
        Staff = 2,
        /// <summary>Loans, prices, salaries, marketing, research, policies.</summary>
        Finance = 4,
        /// <summary>Game speed and pause.</summary>
        Speed = 8,
        All = Build | Staff | Finance | Speed,
    }

    public static class Permissions
    {
        public static readonly PermCategory[] Each = { PermCategory.Build, PermCategory.Staff, PermCategory.Finance, PermCategory.Speed };

        public static string Label(PermCategory c)
        {
            switch (c)
            {
                case PermCategory.Build: return "Build";
                case PermCategory.Staff: return "Staff";
                case PermCategory.Finance: return "Money";
                case PermCategory.Speed: return "Speed";
                default: return c.ToString();
            }
        }

        /// <summary>The permission an action needs (None = always allowed: patient orders, challenge answers, edit locks of the player's own, DLC actions).</summary>
        public static PermCategory CategoryOf(ActionKind k)
        {
            switch (k)
            {
                case ActionKind.BuildRoom: case ActionKind.EditRoom: case ActionKind.DeleteRoom:
                case ActionKind.PlaceItem: case ActionKind.MoveItem: case ActionKind.SellItem:
                case ActionKind.BuyPlot: case ActionKind.SellPlot:
                case ActionKind.RoomCosmetic: case ActionKind.OpenCloseRoom: case ActionKind.RoomWhoCanUse: case ActionKind.RoomSetting:
                case ActionKind.ItemMaintenance: case ActionKind.EditLock: case ActionKind.RoboJanitor: case ActionKind.PlotChallenge:
                    return PermCategory.Build;
                case ActionKind.HireStaff: case ActionKind.FireStaff: case ActionKind.TrainStaff: case ActionKind.PromoteStaff:
                case ActionKind.AssignStaffJob: case ActionKind.StaffResign: case ActionKind.StaffJobs: case ActionKind.StaffWorkLife:
                case ActionKind.RejectApplicant: case ActionKind.StaffBreak: case ActionKind.StaffOutfit:
                    return PermCategory.Staff;
                case ActionKind.SetPrice: case ActionKind.SetSalary: case ActionKind.TakeLoan: case ActionKind.RepayLoan:
                case ActionKind.StartCampaign: case ActionKind.AssignResearch: case ActionKind.HospitalPolicy: case ActionKind.KudoshUnlock:
                    return PermCategory.Finance;
                case ActionKind.SetSpeed: case ActionKind.SetPause:
                    return PermCategory.Speed;
                default: return PermCategory.None;
            }
        }

        public static string Describe(PermCategory c)
        {
            switch (c)
            {
                case PermCategory.Build: return "build, edit or sell rooms and items";
                case PermCategory.Staff: return "hire, fire or manage staff";
                case PermCategory.Finance: return "change loans, prices, salaries, marketing, research or policies";
                case PermCategory.Speed: return "change the game speed or pause";
                default: return "do that";
            }
        }

        /// <summary>Null when <paramref name="mask"/> allows the action, else the reason the host's refusal shows.</summary>
        public static string Deny(ActionKind k, int mask)
        {
            PermCategory need = CategoryOf(k);
            return need == PermCategory.None || Has(mask, need) ? null : NotAllowed + Describe(need);
        }

        /// <summary>How every permission refusal starts.</summary>
        public const string NotAllowed = "the host has not allowed you to ";

        /// <summary>As above for one action, with a game's own categories and words (SessionOptions; null = the standard ones). A category
        /// rule that fails counts as "needs everything": it must not open a door the host closed.</summary>
        public static string Deny(PlayerAction a, int mask, Func<PlayerAction, PermCategory> categoryOf, Func<PermCategory, string> describe)
        {
            PermCategory need;
            try { need = categoryOf == null ? CategoryOf(a.Kind) : categoryOf(a); } catch (Exception) { need = PermCategory.All; }
            if (need == PermCategory.None || Has(mask, need)) return null;
            string words = null;
            if (describe != null) { try { words = describe(need); } catch (Exception) { } }
            return NotAllowed + (words ?? Describe(need));
        }

        public static bool Has(int mask, PermCategory c) { return (mask & (int)c) == (int)c; }
        public static int With(int mask, PermCategory c, bool on) { return on ? (mask | (int)c) : (mask & ~(int)c); }

        /// <summary>"B S M P" style letters for the player list: what is allowed, "-" for what is not.</summary>
        public static string Short(int mask)
        {
            if ((mask & (int)PermCategory.All) == (int)PermCategory.All) return "all";
            var sb = new StringBuilder();
            foreach (var c in Each) sb.Append(Has(mask, c) ? Label(c) : "no " + Label(c)).Append(' ');
            return sb.ToString().TrimEnd();
        }

        /// <summary>Compact text of what is switched off ("no Build, no Money"), "" when everything is on.</summary>
        public static string Denied(int mask)
        {
            var parts = new List<string>();
            foreach (var c in Each) if (!Has(mask, c)) parts.Add("no " + Label(c));
            return string.Join(", ", parts.ToArray());
        }
    }

    /// <summary>The host's per-player switches, keyed by the player's stable key so they survive a reconnect.</summary>
    public sealed class PermissionTable
    {
        readonly Dictionary<string, int> _mask = new Dictionary<string, int>(StringComparer.Ordinal);
        public int DefaultMask = (int)PermCategory.All;

        public int Get(string key) { int m; return key != null && _mask.TryGetValue(key, out m) ? m : DefaultMask; }
        public void Set(string key, int mask) { if (key != null) _mask[key] = mask & (int)PermCategory.All; }
        public void Toggle(string key, PermCategory c) { Set(key, Permissions.With(Get(key), c, !Permissions.Has(Get(key), c))); }
        /// <summary>Null = allowed; otherwise the refusal text.</summary>
        public string Check(string key, ActionKind k) { return Permissions.Deny(k, Get(key)); }
        public string Check(string key, PlayerAction a, SessionOptions o) { return Permissions.Deny(a, Get(key), o == null ? null : o.CategoryOf, o == null ? null : o.DescribeCategory); }
    }

    /// <summary>Text chat helpers: cleaning, rate limit, a bounded log. The host relays; nothing here knows the network.</summary>
    public static class ChatText
    {
        public const int MaxLength = 200;

        /// <summary>Control characters dropped, runs of blanks collapsed, trimmed, cut to <see cref="MaxLength"/>; "" when nothing is left.</summary>
        public static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder();
            bool space = false;
            foreach (char c in s)
            {
                if (char.IsWhiteSpace(c)) { space = sb.Length > 0; continue; }
                if (char.IsControl(c)) continue;
                if (space) { sb.Append(' '); space = false; }
                sb.Append(c);
                if (sb.Length >= MaxLength) break;
            }
            return sb.ToString();
        }
    }

    /// <summary>At most <see cref="Count"/> messages per <see cref="Window"/> seconds per sender.</summary>
    public sealed class ChatLimiter
    {
        public int Count = 5; public double Window = 5;
        readonly Dictionary<string, Queue<double>> _sent = new Dictionary<string, Queue<double>>(StringComparer.Ordinal);

        public bool Allow(string sender, double now)
        {
            Queue<double> q;
            if (!_sent.TryGetValue(sender ?? "", out q)) { q = new Queue<double>(); _sent[sender ?? ""] = q; }
            while (q.Count > 0 && now - q.Peek() >= Window) q.Dequeue();
            if (q.Count >= Count) return false;
            q.Enqueue(now);
            return true;
        }
    }

    /// <summary>One manual resync per <see cref="Seconds"/> per player (the Resync button): the client greys its button for that long,
    /// and the host applies the same limit to each client so one cannot make it save the hospital over and over.</summary>
    public sealed class ResyncGate
    {
        public double Seconds = 10;
        readonly Dictionary<string, double> _last = new Dictionary<string, double>(StringComparer.Ordinal);

        /// <summary>Seconds until this player may ask again (0 = now).</summary>
        public double Remaining(string who, double now)
        {
            double t;
            if (!_last.TryGetValue(who ?? "", out t)) return 0;
            return Math.Max(0, Seconds - (now - t));
        }

        /// <summary>True (and starts the cooldown) when this player may ask now.</summary>
        public bool Allow(string who, double now)
        {
            if (Remaining(who, now) > 0) return false;
            _last[who ?? ""] = now;
            return true;
        }
    }

    public sealed class ChatLine { public int From; public string Name = "", Text = ""; public double Born; }

    public sealed class ChatLog
    {
        readonly List<ChatLine> _lines = new List<ChatLine>();
        public int Max = 100;
        public void Add(int from, string name, string text, double now)
        {
            _lines.Add(new ChatLine { From = from, Name = name ?? "", Text = text ?? "", Born = now });
            while (_lines.Count > Max) _lines.RemoveAt(0);
        }
        public int Count { get { return _lines.Count; } }
        public ChatLine this[int i] { get { return _lines[i]; } }
        /// <summary>The newest lines (at most n), oldest first; with maxAge &gt; 0 only those younger than that.</summary>
        public List<ChatLine> Recent(double now, int n, double maxAge)
        {
            var res = new List<ChatLine>();
            for (int i = _lines.Count - 1; i >= 0 && res.Count < n; i--)
            {
                if (maxAge > 0 && now - _lines[i].Born > maxAge) break;
                res.Insert(0, _lines[i]);
            }
            return res;
        }
        public void Clear() { _lines.Clear(); }
    }

    public sealed class ActivityEntry { public int Player; public string Name = "", Text = ""; public int Count = 1; public double Born; }

    /// <summary>Who did what: the last applied actions, newest last. The same text from the same player within <see cref="CoalesceSeconds"/> becomes "x2".</summary>
    public sealed class ActivityFeed
    {
        readonly List<ActivityEntry> _items = new List<ActivityEntry>();
        public int Max = 30; public double CoalesceSeconds = 4;

        public void Add(int player, string name, string text, double now)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (_items.Count > 0)
            {
                var last = _items[_items.Count - 1];
                if (last.Player == player && last.Text == text && now - last.Born < CoalesceSeconds) { last.Count++; last.Born = now; return; }
            }
            _items.Add(new ActivityEntry { Player = player, Name = name ?? "", Text = text, Born = now });
            while (_items.Count > Max) _items.RemoveAt(0);
        }

        public int Count { get { return _items.Count; } }

        /// <summary>The newest entries (at most n) younger than maxAge seconds (0 = any age), oldest first.</summary>
        public List<ActivityEntry> Recent(double now, int n, double maxAge)
        {
            var res = new List<ActivityEntry>();
            for (int i = _items.Count - 1; i >= 0 && res.Count < n; i--)
            {
                if (maxAge > 0 && now - _items[i].Born > maxAge) break;
                res.Insert(0, _items[i]);
            }
            return res;
        }

        public void Clear() { _items.Clear(); }

        /// <summary>"B built GP Office" / "C hired Doctor (x2)"</summary>
        public static string Line(ActivityEntry e) { return (string.IsNullOrEmpty(e.Name) ? "Player " + (e.Player + 1) : e.Name) + " " + e.Text + (e.Count > 1 ? " (x" + e.Count + ")" : ""); }
    }

    /// <summary>Turns an applied action into a short phrase for the feed. <c>noun</c> may name the object (the game side knows definitions); null = generic.</summary>
    public static class ActivityText
    {
        /// <summary>Null = not worth a line (lock bookkeeping, slider drags, the join pause the host itself makes).</summary>
        public static string Describe(PlayerAction a, Func<PlayerAction, string> noun = null)
        {
            if (a == null || a.Get("sys") == "1") return null;
            string n = null;
            if (noun != null) { try { n = noun(a); } catch (Exception) { n = null; } }
            if (string.IsNullOrEmpty(n) && !NameFromGame(a.Kind)) n = Clean(a.Get("def"));
            switch (a.Kind)
            {
                case ActionKind.EditLock: case ActionKind.StaffWorkLife: case ActionKind.StaffBreak: case ActionKind.PatientOrder: case ActionKind.ItemMaintenance:
                case ActionKind.RoboJanitor: case ActionKind.RenameCharacter: case ActionKind.ChallengeResponse: case ActionKind.ObjectiveAccept: case ActionKind.RejectApplicant:
                    return null;
                case ActionKind.BuildRoom: return "built " + Art(n, "a room");
                case ActionKind.EditRoom: return "edited " + (string.IsNullOrEmpty(n) ? "a room" : The(n));
                case ActionKind.DeleteRoom: return string.IsNullOrEmpty(n) ? "sold a room" : "sold " + The(n);
                case ActionKind.PlaceItem: return "placed " + Art(n, "an item");
                case ActionKind.MoveItem: return string.IsNullOrEmpty(n) ? "moved an item" : "moved " + The(n);
                case ActionKind.SellItem: return string.IsNullOrEmpty(n) ? "sold an item" : "sold " + Art(n, "an item");
                case ActionKind.BuyPlot: return "bought a plot";
                case ActionKind.SellPlot: return "sold a plot";
                case ActionKind.HireStaff: { string role = HireRole(a); return "hired " + (role == null ? "a staff member" : Art(role, "a staff member")); }
                case ActionKind.FireStaff: return "fired a staff member";
                case ActionKind.SetSalary: return "changed a salary";
                case ActionKind.TrainStaff: return a.Get("cancel") == "1" ? "cancelled a training course" : "sent staff to train";
                case ActionKind.PromoteStaff: return "promoted a staff member";
                case ActionKind.AssignStaffJob:
                {
                    // the game side may add the room the staff member was dropped in: "name\u0001room"
                    string who = n, where = null;
                    int sep = n == null ? -1 : n.IndexOf('\u0001');
                    if (sep >= 0) { who = n.Substring(0, sep); where = n.Substring(sep + 1); }
                    if (string.IsNullOrEmpty(who)) return string.IsNullOrEmpty(where) ? "gave staff a job" : "put a staff member in " + The(where);
                    return string.IsNullOrEmpty(where) ? "gave " + who + " a job" : "put " + who + " to work in " + The(where);
                }
                case ActionKind.StaffResign: return "had a staff member resign";
                case ActionKind.StaffJobs: return string.IsNullOrEmpty(n) ? "changed staff jobs" : "changed the jobs of " + n;
                case ActionKind.StaffOutfit: return string.IsNullOrEmpty(n) ? "changed an outfit" : "changed the outfit of " + n;
                case ActionKind.KudoshUnlock: return "spent kudosh on an unlock";
                case ActionKind.SetPrice: return string.IsNullOrEmpty(n) ? "changed a price" : "changed the price of " + n;
                case ActionKind.StartCampaign: return a.Get("cancel") == "1" ? "cancelled a campaign" : "started a campaign";
                case ActionKind.TakeLoan: return string.IsNullOrEmpty(a.Get("amount")) ? "took a loan" : "took a loan of " + a.Get("amount");
                case ActionKind.RepayLoan: return "repaid a loan";
                case ActionKind.AssignResearch: return a.Get("remove") == "1" ? "removed a research project" : "queued research";
                case ActionKind.SetSpeed: return string.IsNullOrEmpty(a.Get("speed")) ? "changed the speed" : "set speed to " + a.Get("speed");
                case ActionKind.SetPause: return a.Get("paused") == "1" ? "paused" : "resumed";
                case ActionKind.RoomCosmetic: return string.IsNullOrEmpty(n) ? "redecorated a room" : "redecorated " + The(n);
                case ActionKind.OpenCloseRoom: return (a.Get("open") == "0" ? "closed " : "opened ") + (string.IsNullOrEmpty(n) ? "a room" : The(n));
                case ActionKind.HospitalPolicy: return string.IsNullOrEmpty(a.Get("name")) ? "changed a policy" : "changed the " + PolicyName(a.Get("name")) + " policy";
                case ActionKind.RoomWhoCanUse: return "changed who may use a room";
                case ActionKind.RoomSetting: return string.IsNullOrEmpty(n) ? "changed a room setting" : "changed a setting of " + The(n);
                case ActionKind.PlotChallenge: return "started a plot challenge";
                case ActionKind.PatientSendHome: return "sent a patient home";
                case ActionKind.DlcAction: return DlcText(a);
                case ActionKind.Vaccinate: return "vaccinated";
                default: return CoopText.Nice(a.Kind.ToString());
            }
        }

        /// <summary>"Ward" -> "a Ward", "Item" starting with a vowel -> "an ...". Empty noun = the default text.</summary>
        internal static string Art(string noun, string dflt)
        {
            if (string.IsNullOrEmpty(noun)) return dflt;
            if (noun.EndsWith("s", StringComparison.OrdinalIgnoreCase) && !noun.EndsWith("ss", StringComparison.OrdinalIgnoreCase)) return noun;   // "Toilets", "Wards": plural, no article
            return (AnSound(noun) ? "an " : "a ") + noun;
        }

        public static string AOrAn(string noun) { return (AnSound(noun) ? "an " : "a ") + noun; }

        /// <summary>True when the word is spoken with a vowel sound: vowels, plus "X-Ray" ("ex"); "Uni..." / "One" are spoken with a consonant.</summary>
        public static bool AnSound(string noun)
        {
            if (string.IsNullOrEmpty(noun)) return false;
            if (noun.StartsWith("x", StringComparison.OrdinalIgnoreCase)) return true;
            if (noun.StartsWith("uni", StringComparison.OrdinalIgnoreCase) || noun.StartsWith("one", StringComparison.OrdinalIgnoreCase) || noun.StartsWith("use", StringComparison.OrdinalIgnoreCase)) return false;
            return "AEIOUaeiou".IndexOf(noun[0]) >= 0;
        }

        /// <summary>A localised name that can be shown: empty or "&lt;!-Missing Translation []-!&gt;" text gives a readable name made from the
        /// definition key / type instead ("ChallengeElectricityConfig" -> "Electricity"); null when neither is usable.</summary>
        public static string SafeName(string localised, string fallbackKey)
        {
            if (!IsMissing(localised)) return localised.Trim();
            string k = Clean(fallbackKey);
            foreach (string pre in new[] { "Challenge ", "Config " }) if (k.StartsWith(pre, StringComparison.Ordinal) && k.Length > pre.Length) k = k.Substring(pre.Length);
            foreach (string suf in new[] { " Config", " Definition", " Challenge" }) if (k.EndsWith(suf, StringComparison.Ordinal) && k.Length > suf.Length) k = k.Substring(0, k.Length - suf.Length);
            return k.Length == 0 ? null : k;
        }

        /// <summary>True for empty text or the game's "&lt;!-Missing Translation []-!&gt;" placeholder.</summary>
        public static bool IsMissing(string localised) { string l = (localised ?? "").Trim(); return l.Length == 0 || l.IndexOf("Missing Translation", StringComparison.OrdinalIgnoreCase) >= 0 || l.StartsWith("<!-", StringComparison.Ordinal); }

        /// <summary>Room type keys whose bare word is not a room name: "Training" -> "Training Room".</summary>
        public static string RoomFallback(string key)
        {
            string c = Clean(key);
            switch (c) { case "Training": case "Research": case "Marketing": case "Staff": case "Ward": return c == "Ward" ? c : c + " Room"; }
            return c;
        }

        /// <summary>"the Ward"; plural names ("Toilets") get no article, a name already starting with "the" is left alone.</summary>
        internal static string The(string noun)
        {
            if (string.IsNullOrEmpty(noun) || noun.StartsWith("the ", StringComparison.OrdinalIgnoreCase)) return noun;
            return noun.EndsWith("s", StringComparison.OrdinalIgnoreCase) && !noun.EndsWith("ss", StringComparison.OrdinalIgnoreCase) ? noun : "the " + noun;
        }

        /// <summary>These kinds name a staff member / room / illness / policy from the game side; a def key is never shown for them.</summary>
        static bool NameFromGame(ActionKind k)
        {
            return k == ActionKind.SetPrice || k == ActionKind.RoomCosmetic || k == ActionKind.AssignStaffJob || k == ActionKind.StaffJobs
                || k == ActionKind.StaffOutfit || k == ActionKind.RoomSetting;
        }

        /// <summary>"StaffLeaveRooms" -> "staff leave rooms".</summary>
        public static string PolicyName(string key) { return Pretty(key).ToLowerInvariant(); }

        /// <summary>A DLC action by its op (and sub-kind): what the player did, never "dlc action".</summary>
        static string DlcText(PlayerAction a)
        {
            switch (a.Get("op"))
            {
                case "elec": return "changed the electricity supply";
                case "amb": return a.Get("mode") == "0" || a.Get("mode") == "2" ? "recalled an ambulance" : "dispatched an ambulance";
                case "pest": return "used pest control";
                default: return "used a DLC feature";
            }
        }

        /// <summary>The role of a hire from the applicant key ("e1.Doctor.3"); null when the key has no word in it.</summary>
        static string HireRole(PlayerAction a)
        {
            string r = a.Get("role");
            if (!string.IsNullOrEmpty(r)) return r;
            string k = a.Get("applicant");
            if (string.IsNullOrEmpty(k)) return null;
            var parts = k.Split('.');
            if (parts.Length < 2 || parts[1].Length == 0) return null;
            foreach (char c in parts[1]) if (!char.IsLetter(c)) return null;
            return parts[1];
        }

        /// <summary>A definition key as player-facing words, when no localised name is reachable: "Room_DT_Ward" -> "Ward", "Item_Bench_TwoSeater" -> "Bench Two Seater".</summary>
        public static string Clean(string def)
        {
            string p = Pretty(def);
            if (p.Length == 0) return p;
            var words = new List<string>(p.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            if (words.Count > 1 && (words[0] == "Room" || words[0] == "Item")) words.RemoveAt(0);
            if (words.Count > 1 && (words[0] == "D" || words[0] == "DT" || words[0] == "T")) words.RemoveAt(0);
            return string.Join(" ", words.ToArray());
        }

        static string A(string noun, string dflt) { return string.IsNullOrEmpty(noun) ? dflt : noun; }

        /// <summary>"GPOffice" -> "GP Office", "ward_general" -> "ward general": a definition key as words.</summary>
        public static string Pretty(string def)
        {
            if (string.IsNullOrEmpty(def)) return "";
            var sb = new StringBuilder();
            for (int i = 0; i < def.Length; i++)
            {
                char c = def[i];
                if (c == '_') { sb.Append(' '); continue; }
                if (i > 0 && char.IsUpper(c) && (char.IsLower(def[i - 1]) || (char.IsUpper(def[i - 1]) && i + 1 < def.Length && char.IsLower(def[i + 1])))) sb.Append(' ');
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }
    }

    /// <summary>Pause, resume and speed changes toggle often (a held key, a slider drag): they are folded per player and shown once, as the final
    /// state, after the player's time state has been stable for <see cref="QuietSeconds"/>. A burst that ends where it started shows nothing.</summary>
    public sealed class TimeFeedFold
    {
        sealed class St { public string Name = ""; public double Last = double.NegativeInfinity; public bool PauseDirty, SpeedDirty; public bool? PauseStart, PauseNow, PauseKnown; public string SpeedStart, SpeedNow, SpeedKnown; public Dictionary<string, string[]> Pol = new Dictionary<string, string[]>(); }   // Pol: setting -> [start (null = unknown), now, known]
        readonly Dictionary<int, St> _p = new Dictionary<int, St>();
        public double QuietSeconds;
        public TimeFeedFold(double quietSeconds) { QuietSeconds = quietSeconds; }

        /// <summary>Records a SetPause / SetSpeed action (other kinds are ignored). Returns true when it was taken.</summary>
        public bool Add(int player, string name, PlayerAction a, double now)
        {
            if (a == null || (a.Kind != ActionKind.SetPause && a.Kind != ActionKind.SetSpeed && a.Kind != ActionKind.HospitalPolicy) || a.Get("sys") == "1") return false;
            if (a.Kind == ActionKind.HospitalPolicy && (string.IsNullOrEmpty(a.Get("name")) || a.Get("value") == null)) return false;
            St s; if (!_p.TryGetValue(player, out s)) _p[player] = s = new St();
            s.Name = name ?? ""; s.Last = now;
            if (a.Kind == ActionKind.HospitalPolicy)
            {
                string key = a.Get("name"), v = a.Get("value"); string[] ps;
                if (!s.Pol.TryGetValue(key, out ps)) s.Pol[key] = ps = new string[] { null, null, null };
                if (ps[1] == null) ps[0] = ps[2] ?? (v == "1" ? "0" : v == "0" ? "1" : null);   // a toggle's start is the other state
                ps[1] = v;
                return true;
            }
            if (a.Kind == ActionKind.SetPause)
            {
                bool paused = a.Get("paused") == "1";
                if (!s.PauseDirty) { s.PauseDirty = true; s.PauseStart = s.PauseKnown ?? !paused; }
                s.PauseNow = paused;
            }
            else
            {
                string sp = a.Get("speed"); if (string.IsNullOrEmpty(sp)) sp = a.Get("index");
                if (string.IsNullOrEmpty(sp)) return false;
                if (!s.SpeedDirty) { s.SpeedDirty = true; s.SpeedStart = s.SpeedKnown; }
                s.SpeedNow = sp;
            }
            return true;
        }

        /// <summary>Lines (player, name, text) whose player has been quiet long enough; call once per frame.</summary>
        public List<ActivityEntry> Due(double now)
        {
            var res = new List<ActivityEntry>();
            foreach (var kv in _p)
            {
                var s = kv.Value;
                if (!(s.PauseDirty || s.SpeedDirty || PolDirty(s)) || now - s.Last < QuietSeconds && now >= s.Last) continue;
                if (s.PauseDirty)
                {
                    if (s.PauseNow != s.PauseStart) res.Add(new ActivityEntry { Player = kv.Key, Name = s.Name, Text = s.PauseNow == true ? "paused" : "resumed" });
                    s.PauseKnown = s.PauseNow; s.PauseDirty = false;
                }
                if (PolDirty(s))
                {
                    foreach (var pk in s.Pol) if (pk.Value[1] != null && pk.Value[1] != pk.Value[0]) res.Add(new ActivityEntry { Player = kv.Key, Name = s.Name, Text = "changed the " + ActivityText.PolicyName(pk.Key) + " policy" });
                    foreach (var pk in s.Pol) { pk.Value[2] = pk.Value[1]; pk.Value[1] = null; }
                }
                if (s.SpeedDirty)
                {
                    if (s.SpeedNow != s.SpeedStart) res.Add(new ActivityEntry { Player = kv.Key, Name = s.Name, Text = "set speed to " + s.SpeedNow });
                    s.SpeedKnown = s.SpeedNow; s.SpeedDirty = false;
                }
            }
            return res;
        }
        static bool PolDirty(St s) { foreach (var pk in s.Pol) if (pk.Value[1] != null) return true; return false; }
        public void Clear() { _p.Clear(); }
    }

    /// <summary>Optimistic local changes (the local write stays while the request is out): when the host refuses one, the copy must go back to the host's value.</summary>
    public static class RestorePolicy
    {
        public static bool IsOptimistic(ActionKind k)
        {
            switch (k)
            {
                case ActionKind.HospitalPolicy: case ActionKind.RoomCosmetic: case ActionKind.PatientOrder: case ActionKind.StaffJobs:
                case ActionKind.StaffWorkLife: case ActionKind.StaffOutfit: case ActionKind.AssignStaffJob: case ActionKind.RoomWhoCanUse:
                    return true;
                // RoomSetting is not optimistic: the client's gate skips the game's change (it waits for the host's replay), and the
                // inspector reads its labels from the room each frame, so a refusal leaves nothing to put back (it used to resync).
                default: return false;
            }
        }

        /// <summary>True when a refusal of this action should make the client ask the host for fresh state: the action was optimistic and the
        /// refusal is not "the game is being reloaded anyway".</summary>
        public static bool NeedsRestore(PlayerAction a, string reason)
        {
            if (a == null || !IsOptimistic(a.Kind)) return false;
            // only a queue move is applied locally before the host answers; a letter answer or a send-for-treatment waits for the host's
            // replay, so a refusal ("that letter was already answered": two players answered it) leaves nothing to put back (S27-S1)
            if (a.Kind == ActionKind.PatientOrder)
            {
                string o = a.Get("order");
                if (o != "queue" && o != "requeue") return false;
            }
            // actions that carry their old value ("was") are put back locally by the bridge on refusal; no resync needed for those
            if (a.Args != null && a.Args.ContainsKey("was")) return false;
            string r = reason ?? "";
            if (r.StartsWith("the game was reloaded", StringComparison.Ordinal) || r.StartsWith("not in step", StringComparison.Ordinal)) return false;
            // the patient or staff member is on the way out on the host: they leave this copy too, so whatever the order changed goes with
            // them (PC run, coop-random-long -Net bad-link: two full reloads for "the patient is leaving" while the order was in transit)
            if (r.EndsWith(" is leaving", StringComparison.Ordinal) || r.EndsWith(" is already leaving", StringComparison.Ordinal)) return false;
            // the room, item or person is gone on the host: its removal is in this copy's stream too (or already applied), and takes the
            // changed setting with it. PC run, coop-random-long -Net bad-link: a full reload for "RoomWhoCanUse: unknown room 326", a
            // Staff Room the host sold while the client's change was on its way, already sold on the client as well.
            if (r.StartsWith("unknown room ", StringComparison.Ordinal) || r.StartsWith("unknown item ", StringComparison.Ordinal)
                || r.StartsWith("unknown staff ", StringComparison.Ordinal) || r.StartsWith("unknown patient ", StringComparison.Ordinal)) return false;
            // a staff drop or queue move into a room another player is editing, or a drop of someone the host carries: the staff spot and
            // the queue are this copy's own sim (no job was given here, the host's next replay or the digest puts any drift right); a full
            // reload for a cursor race was far too much (S27-S2)
            if ((a.Kind == ActionKind.AssignStaffJob || a.Kind == ActionKind.PatientOrder)
                && (r.EndsWith(" is editing this room", StringComparison.Ordinal) || r == "the host is moving that staff member")) return false;
            return true;
        }
    }

    /// <summary>How well a copy is in step, for the window and the Tab overlay.</summary>
    public enum SyncLevel { Ok = 0, Busy = 1, Bad = 2 }

    public static class SyncText
    {
        public static string Of(SyncLevel l) { return l == SyncLevel.Ok ? "in sync" : l == SyncLevel.Busy ? "syncing" : "out of sync"; }
    }

    /// <summary>The held-object label on a remote cursor: one short printable line (what travels in the optional "hd" field).</summary>
    public static class HeldText
    {
        public const int MaxLength = 24;
        public static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new System.Text.StringBuilder();
            foreach (char c in s) { if (c >= ' ' && c != '\u007f' && c != '<' && c != '>') sb.Append(c); if (sb.Length >= MaxLength) break; }
            return sb.ToString().Trim();
        }
    }

    public sealed class PingMark { public int From; public string Name = ""; /* what its marker says, no markup */ public string Label = ""; public float X, Y, Z; public double Born; }

    /// <summary>Live ping markers: one per player (a new ping replaces that player's old one), gone after <see cref="Life"/> seconds.</summary>
    public sealed class PingBoard
    {
        public const double Life = 5.0;
        /// <summary>The host lets one player send at most MaxPerWindow pings per Window seconds.</summary>
        public const int MaxPerWindow = 3; public const double Window = 6.0;
        readonly List<PingMark> _marks = new List<PingMark>();

        public static bool Valid(float x, float y, float z)
        {
            return IsOk(x) && IsOk(y) && IsOk(z);
        }
        static bool IsOk(float f) { return !float.IsNaN(f) && !float.IsInfinity(f) && Math.Abs(f) < 100000f; }

        public void Add(int from, string name, float x, float y, float z, double now)
        {
            _marks.RemoveAll(m => m.From == from);
            _marks.Add(new PingMark { From = from, Name = name ?? "", Label = CoopText.NoMarkup(name) + ": ping", X = x, Y = y, Z = z, Born = now });
        }
        /// <summary>Markers kept (some may have expired since): 0 = nothing to draw.</summary>
        public int Count { get { return _marks.Count; } }
        /// <summary>The markers still alive at <paramref name="now"/> (expired ones are dropped).</summary>
        public List<PingMark> Active(double now)
        {
            _marks.RemoveAll(m => now - m.Born >= Life);
            return new List<PingMark>(_marks);
        }
        public void Clear() { _marks.Clear(); }
    }
}
