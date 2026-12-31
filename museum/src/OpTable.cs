using System;
using System.Collections.Generic;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>What the co-op window has to know about each Museum action: which permission holds it back, how the "who did what" list
    /// says it, how a refusal names it, and whether the asking player's screen already shows the change (so a refusal needs the host's
    /// values again). Most Museum actions travel as ActionKind.GameSpecific with a name in Args["op"], which Core cannot sort by itself.
    /// Game-free; tests/MuseumOpsTest.cs checks that every op registered in src/Actions is listed here.</summary>
    public static class OpTable
    {
        public sealed class Op
        {
            public PermCategory Need;
            /// <summary>For the feed: Verb + "the X" with a known name, else Verb + Plain. Verb null = no line.</summary>
            public string Verb, Plain;
            /// <summary>In a refusal: "The host couldn't do that (Label): ...".</summary>
            public string Label;
            /// <summary>The game made the change on this copy before the host was asked.</summary>
            public bool Local;
        }

        static readonly Dictionary<string, Op> _ops = new Dictionary<string, Op>(StringComparer.Ordinal);

        static void Add(PermCategory need, string op, string label, string verb, string plain, bool local)
        {
            _ops[op] = new Op { Need = need, Label = label, Verb = verb, Plain = plain, Local = local };
        }
        static void B(string op, string label, string verb, string plain, bool local = false) { Add(PermCategory.Build, op, label, verb, plain, local); }
        static void S(string op, string label, string verb, string plain, bool local = false) { Add(PermCategory.Staff, op, label, verb, plain, local); }
        static void M(string op, string label, string verb, string plain, bool local = false) { Add(PermCategory.Finance, op, label, verb, plain, local); }
        /// <summary>On purpose behind no permission: the copies tell each other something, or it is no decision a host would hold back.</summary>
        static void Free(string op, string label, string verb = null, string plain = null) { Add(PermCategory.None, op, label, verb, plain, false); }

        static OpTable()
        {
            // rooms and buildings
            B("room.move", "move room", "moved ", "a room");
            B("room.open", "open or close room", "opened or closed ", "a room");
            B("room.perm", "room setting", "changed who may use ", "a room");
            B("room.spirit", "room theme", "changed the theme of ", "a room");
            B("rename.room", "rename room", "renamed ", "a room");   // batch 34a
            B("plot.start", "start building on plot", "started building on ", "a plot");
            B("level.nuke", "demolish everything", "demolished ", "everything");
            B("tiles", "floor tiles", "changed ", "floor tiles");
            B("wallpaper", "wallpaper", "changed ", "wallpaper");
            B("itemwp", "wallpaper", "changed ", "wallpaper");
            B("landscape", "landscaping", "changed ", "the landscaping");
            B("lecture.topic", "lecture topic", "changed ", "a lecture topic", true);
            B("cafe.menu", "cafe menu", "changed ", "a cafe menu", true);
            B("cafe.slot", "cafe menu", "changed ", "a cafe menu");

            // items and exhibits
            B("proc", "place item", "placed ", "an item");
            B("cust", "customise item", "customised ", "an item");
            B("tint", "colour item", "recoloured ", "an item");
            B("upgrade", "upgrade item", "started upgrading ", "an item");
            B("upgrade.cancel", "cancel upgrade", "cancelled the upgrade of ", "an item");
            B("item.maint", "maintenance request", "asked for maintenance of ", "an item", true);
            B("item.collect", "donation collection", "asked to collect donations from ", "a donation stand", true);
            B("item.fullrepair", "full repair", "changed the repair setting of ", "an item", true);
            B("item.archetype", "guest choice", "changed who is drawn to ", "an item", true);
            B("enh.type", "enhancement", "changed the enhancement of ", "an exhibit");
            B("mia.plaque", "plaque", "changed the plaque of ", "an exhibit");
            B("queue", "queue", "changed the queue of ", "an exhibit");
            B("exhibit.temp", "exhibit temperature", null, null);   // a slider
            B("rename.exhibit", "rename exhibit", "renamed ", "an exhibit");
            B("wild.theme", "habitat theme", "changed the habitat theme of ", "an exhibit");
            B("gear.equip", "use exhibit gear", "gave a staff member the gear of ", "an exhibit");
            B("gear.unequip", "put back exhibit gear", "put back the gear of ", "an exhibit");
            B("perk.add", "add perk", "added a perk to ", "an exhibit");
            B("perk.remove", "remove perk", "removed a perk from ", "an exhibit");
            B("dice.spin", "spin dice", "spun ", "the dice exhibit");
            B("temple.act", "temple", "activated ", "a temple");
            B("theme.claim", "claim reward", "claimed ", "a knowledge reward");
            B("stage.emotion", "stage setting", "changed ", "a stage's settings", true);
            B("stage.perf", "stage performance", "changed ", "a stage's performance", true);
            B("inv.sell", "sell stored items", "sold ", "items from storage");
            B("inv.cash", "sell stored items", "sold ", "an item from storage");   // not Local: the item was this player's own, a reload cannot bring it back

            // rides and tours
            B("track", "ride track", "changed the track of ", "a ride");
            B("ride.open", "open or close ride", "opened or closed ", "a ride");
            B("ride.reset", "reset ride", "reset ", "a ride");
            B("ride.regular", "ride setting", "changed a setting of ", "a ride");
            B("tour.edit", "edit tour", "edited ", "a tour");
            B("tour.pause", "pause tour", "paused or resumed ", "a tour", true);

            // animals
            B("animal.remove", "remove animal", "removed ", "an animal");
            B("vet.send", "send animal to the vet", "sent an animal to ", "the vet");
            B("adopt.animal", "adopt animal", "adopted ", "an animal");
            B("adopt.dismiss", "dismiss animal", "turned down ", "an animal");
            M("adopt.advert", "animal advert", "advertised for ", "an animal");

            // staff
            S("staff.count", "number of staff", "changed how many staff work at ", "a room or stage");
            S("staff.break", "staff break", "changed a break of ", "a staff member");
            S("staff.jobs", "staff jobs", "changed the jobs of ", "a staff member", true);
            S("staff.fantasy", "staff points", "spent staff points of ", "a staff member", true);
            S("staff.reject", "dismiss applicant", "turned down ", "an applicant");
            S("staff.advert", "job advert", "placed ", "a job advert");
            S("staff.traincancel", "cancel training", "cancelled ", "a training course", true);   // the inspector's button stops it here first
            S("job.assign", "assign staff", "gave a job to ", "a staff member");
            S("job.unassign", "unassign staff", "took a staff member off ", "a job");
            S("breaks.slider", "break setting", null, null);   // a slider
            S("zone.set", "staff zone", "changed ", "a staff zone", true);
            S("zone.name", "rename staff zone", "renamed ", "a staff zone");
            S("zone.destroy", "remove staff zone", "removed ", "a staff zone");
            S("char.drop", "move staff", null, null, true);   // picked up and put down: happens all the time
            S("rename.char", "rename", "renamed ", "someone");
            // the second half of a hire the host already allowed: CategoryOf lets the player who holds the applicant finish it
            S("hire.place", "place new staff", null, null);
            S("hire.cancel", "cancel hire", null, null);
            S("hire.hold", "hire in progress", null, null);   // host only: re-sends a hire in flight after a load (batch 31b)
            S("staff.leaving", "staff walking out", null, null);   // host only: re-sends fired staff still walking out after a load (batch 35b)

            // money, research, expeditions
            M("staff.payrise", "pay rise", "answered ", "a pay rise request");   // batch 31c: raises a salary, as SetSalary (Money) does
            M("price.global", "change prices", "changed ", "prices");
            M("price.item", "change price", "changed the price of ", "an item");
            M("marketing.autooff", "marketing", "changed ", "a marketing setting");
            M("sponsor.answer", "sponsor", "answered ", "a sponsor");
            M("sponsor.cancel", "cancel sponsor", "cancelled ", "a sponsorship");
            M("inbox", "answer message", "answered ", "a message");   // sponsor, auction and exhibit offers: each starts a deal
            M("auction.accept", "auction", "accepted ", "an auction offer");
            M("research.greenlight", "start research project", "approved ", "a research project");
            M("analysis.cancel", "cancel analysis", "cancelled ", "an exhibit analysis");
            M("workshop.start", "workshop project", "started ", "a workshop project");
            M("workshop.cancel", "cancel workshop project", "cancelled ", "a workshop project");
            M("exped.start", "start expedition", "started ", "an expedition");
            M("exped.cancel", "cancel expedition", "cancelled ", "an expedition");
            M("exped.dilemma", "expedition choice", "answered ", "an expedition event");
            M("exped.claim", "claim expedition rewards", "claimed ", "expedition rewards");

            // behind no permission
            Free("awards.claim", "year-end awards", "collected ", "the year's awards");   // batch 31a: the host gives them once to both copies
            Free("guest.reveal", "reveal thief", "revealed ", "a thief");
            Free("visitor.request", "start visit", "started ", "a visit");
            Free("applicant.resync", "applicant list");
            Free("cons", "building progress"); Free("upgrade.done", "upgrade progress");
            Free("reno.area", "renovation"); Free("reno.drop", "renovation"); Free("reno.done", "renovation");
        }

        public static ICollection<string> Names { get { return _ops.Keys; } }

        /// <summary>The entry of a GameSpecific action, or null (another kind, or an op this table does not know).</summary>
        public static Op Of(PlayerAction a)
        {
            Op o;
            return a != null && a.Kind == ActionKind.GameSpecific && _ops.TryGetValue(a.Get("op") ?? "", out o) ? o : null;
        }

        /// <summary>For SessionOptions.CategoryOf. An op nobody classified needs everything, so a new one is never let through by a switch
        /// that is off. <paramref name="finishingHire"/>: this player holds the applicant (HirePlace), so the host already allowed the hire.</summary>
        public static PermCategory CategoryOf(PlayerAction a, Func<PlayerAction, bool> finishingHire)
        {
            if (a == null) return PermCategory.All;
            if (a.Kind != ActionKind.GameSpecific) return Permissions.CategoryOf(a.Kind);
            string op = a.Get("op") ?? "";
            if ((op == "hire.place" || op == "hire.cancel") && finishingHire != null && finishingHire(a)) return PermCategory.None;
            Op o = Of(a);
            return o == null ? PermCategory.All : o.Need;
        }

        public static string DescribeCategory(PermCategory c)
        {
            switch (c)
            {
                case PermCategory.Build: return "build, edit or sell rooms, items and exhibits";
                case PermCategory.Staff: return "hire, fire or manage staff";
                case PermCategory.Finance: return "change prices, salaries, loans, marketing, sponsors, research, the workshop or expeditions";
                default: return Permissions.Describe(c);
            }
        }

        /// <summary>One line for the feed ("moved the Cafe"), or null for what is not worth one. <paramref name="noun"/>: the game's own name
        /// of the room, item or person.</summary>
        public static string Describe(PlayerAction a, Func<PlayerAction, string> noun)
        {
            if (a == null || a.Get("silent") == "1") return null;
            string n = null;
            if (noun != null) { try { n = noun(a); } catch (Exception) { } }
            if (ActivityText.IsMissing(n)) n = null; else n = CoopText.NoMarkup(PresenceText.Clean(n));
            if (a.Kind == ActionKind.GameSpecific)
            {
                Op o = Of(a);
                if (o == null || o.Verb == null) return null;
                string verb = o.Verb;
                if (a.Get("op") == "room.open" || a.Get("op") == "ride.open") verb = a.Get("open") == "0" ? "closed " : "opened ";
                if (string.IsNullOrEmpty(n)) return verb + o.Plain;
                if (IsPerson(a)) return verb + n;
                return verb + (a.Get("op") == "proc" ? ActivityText.Art(n, null) : ActivityText.The(n));
            }
            switch (a.Kind)
            {
                case ActionKind.BuyPlot: return "bought a plot";
                case ActionKind.AssignStaffJob: return string.IsNullOrEmpty(n) ? "changed the zone of a staff member" : "changed the zone of " + n;
                case ActionKind.SetPrice: return "changed the ticket price";
                case ActionKind.AssignResearch: return a.Get("end") == "1" ? "stopped a research project" : string.IsNullOrEmpty(n) ? "started a research project" : "started research: " + n;
                case ActionKind.SetSalary: return string.IsNullOrEmpty(n) ? "changed a salary" : "changed the salary of " + n;
                case ActionKind.FireStaff: return string.IsNullOrEmpty(n) ? "fired a staff member" : "fired " + n;
                case ActionKind.TrainStaff: return string.IsNullOrEmpty(n) ? "sent staff to train" : "sent " + n + " to train";
                case ActionKind.HireStaff: return "hired a staff member";
            }
            // the shared words; they fall back to Args["def"], which is a number in this game
            var copy = new PlayerAction { Kind = a.Kind, Player = a.Player };
            foreach (var kv in a.Args) if (kv.Key != "def" || !string.IsNullOrEmpty(n)) copy.Args[kv.Key] = kv.Value;
            string name = n;
            return ActivityText.Describe(copy, x => name);
        }

        /// <summary>Args that name a person: no "the" before the name.</summary>
        static bool IsPerson(PlayerAction a)
        {
            string op = a.Get("op") ?? "";
            return op.StartsWith("staff.", StringComparison.Ordinal) && op != "staff.count" || op == "job.assign" || op == "rename.char";
        }

        /// <summary>The short name of an action in a refusal, or null for the shared one made from its kind.</summary>
        public static string Label(PlayerAction a)
        {
            Op o = Of(a);
            return o != null ? o.Label : a != null && a.Kind == ActionKind.GameSpecific ? "museum action" : null;
        }

        /// <summary>The copies telling each other something, not a choice of the player: no "waiting for the host" for it.</summary>
        public static bool IsBackground(PlayerAction a) { Op o = Of(a); return o != null && o.Need == PermCategory.None && o.Verb == null; }

        /// <summary>A refusal leaves this copy showing something the host does not have, so the host's values are needed again.</summary>
        public static bool NeedsRestore(PlayerAction a, string reason)
        {
            Op o = Of(a);
            if (o == null || !o.Local) return false;
            string r = reason ?? "";
            // picked up and put down happens all the time, and the host's positions pull staff back by themselves (GuestSync.SnapStaff):
            // a reload only when the drop also gave a staff zone, which nothing else puts back
            int zone;
            if (a.Get("op") == "char.drop" && !(int.TryParse(a.Get("zone"), out zone) && zone > 0)) return false;
            return !r.StartsWith("the game was reloaded", StringComparison.Ordinal) && !r.StartsWith("not in step", StringComparison.Ordinal);
        }
    }
}
