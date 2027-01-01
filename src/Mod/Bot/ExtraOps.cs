using System;
using System.Collections.Generic;
using System.Linq;
using TH20;
using TwoPointCoop.Core;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Mod.Bridge;
using UnityEngine;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>What this copy showed its player: toasts, the activity feed, chat lines and session notices. Every line also goes to
    /// autotest.log as "UI &lt;kind&gt;: text", so a PC run doubles as a usability review of the second player's messages.</summary>
    public static class MessageLog
    {
        sealed class Line { public int Seq; public string Kind, Text; }
        static readonly List<Line> _lines = new List<Line>();
        static int _seq;
        public static int Mark;

        public static void Add(string kind, string text)
        {
            try
            {
                if (!TestBot.Running || string.IsNullOrEmpty(text)) return;
                _lines.Add(new Line { Seq = ++_seq, Kind = kind, Text = text });
                if (_lines.Count > 400) _lines.RemoveAt(0);
                TestBot.Out("UI " + kind + ": " + text);
            }
            catch (Exception) { }
        }

        public static int Seq { get { return _seq; } }

        /// <summary>The first line since <see cref="Mark"/> containing every word of <paramref name="text"/> ('|' = alternatives), or null.</summary>
        public static string Find(string text, string kind)
        {
            string[] alts = (text ?? "").ToLowerInvariant().Split('|');
            foreach (Line l in _lines)
            {
                if (l.Seq <= Mark) continue;
                if (!string.IsNullOrEmpty(kind) && !string.Equals(kind, l.Kind, StringComparison.OrdinalIgnoreCase)) continue;
                string t = l.Text.ToLowerInvariant();
                foreach (string a in alts)
                    if (a.Length > 0 && a.Split(' ').Where(w => w.Length > 0).All(w => t.Contains(w))) return l.Kind + ": " + l.Text;
            }
            return null;
        }

        /// <summary>As <see cref="Find"/>, over the lines after <paramref name="seq"/> (leaves <see cref="Mark"/> alone).</summary>
        public static string FindSince(int seq, string text, string kind)
        {
            int m = Mark;
            try { Mark = seq; return Find(text, kind); } finally { Mark = m; }
        }

        public static string RecentSince(int seq, int n)
        {
            int m = Mark;
            try { Mark = seq; return Recent(n); } finally { Mark = m; }
        }

        public static string Recent(int n)
        {
            return string.Join(" | ", _lines.Where(l => l.Seq > Mark).Reverse().Take(n).Reverse().Select(l => l.Kind + ": " + l.Text).ToArray());
        }
    }

    /// <summary>Steps for systems no other scenario touched (the untested-systems sweep): what the second player is told, permissions,
    /// chat, a wrong lobby password, send home, vaccination, a room's who-can-use icons, challenges started on demand.</summary>
    static class ExtraOps
    {
        // ---- messages

        /// <summary>messages-mark: later expect-message steps look only at what was shown after this.</summary>
        public static StepResult MessagesMark(StepCtx c) { MessageLog.Mark = MessageLog.Seq; return StepResult.Pass("marked at " + MessageLog.Seq); }

        /// <summary>expect-message "words" [kind=toast|feed|chat|notice] [not=1]: a line shown since the mark contains all the words
        /// (alternatives with '|'). not=1: none does (checked once, at once).</summary>
        public static StepResult ExpectMessage(StepCtx c)
        {
            string want = c.Line.Arg(0), kind = c.Line.Opt("kind");
            if (want.Length == 0) return StepResult.Fail("usage: expect-message \"words\" [kind=toast|feed|chat|notice] [not=1]");
            string hit = MessageLog.Find(want, kind);
            if (c.Line.Opt("not") == "1")
                return hit == null ? StepResult.Pass("no message like '" + want + "'") : StepResult.Fail("shown although it should not be: " + hit);
            if (hit != null) return StepResult.Pass(hit);
            c.Note = "no message like '" + want + "' yet; shown since the mark: " + MessageLog.Recent(6);
            return StepResult.Pending;
        }

        // ---- permissions, chat, password

        /// <summary>set-perms &lt;player index&gt; all|none|build,staff,finance,speed (host): the F8 window's permission toggles.</summary>
        public static StepResult SetPerms(StepCtx c)
        {
            var s = Net.CoopRunner.Session;
            if (Settings.Role != Role.Host) return StepResult.Skip("host only");
            if (s == null) return StepResult.Fail("no co-op session");
            int idx; if (!int.TryParse(c.Line.Arg(0), out idx)) return StepResult.Fail("usage: set-perms <player index> all|none|build,staff,finance,speed");
            int mask = 0;
            foreach (string w in c.Line.Arg(1).ToLowerInvariant().Split(','))
            {
                switch (w.Trim())
                {
                    case "all": mask = (int)PermCategory.All; break;
                    case "none": case "": break;
                    case "build": mask |= (int)PermCategory.Build; break;
                    case "staff": mask |= (int)PermCategory.Staff; break;
                    case "finance": mask |= (int)PermCategory.Finance; break;
                    case "speed": mask |= (int)PermCategory.Speed; break;
                    default: return StepResult.Fail("unknown permission '" + w + "'");
                }
            }
            return s.SetPermissions(idx, mask) ? StepResult.Pass("player " + idx + " may: " + (mask == (int)PermCategory.All ? "all" : "all but " + Permissions.Denied(mask))) : StepResult.Fail("no connected client with index " + idx);
        }

        /// <summary>chat "text": the chat box's send.</summary>
        public static StepResult Chat(StepCtx c)
        {
            var s = Net.CoopRunner.Session;
            if (s == null) return StepResult.Skip("no co-op session");
            return s.SendChat(c.Line.Arg(0)) ? StepResult.Pass("sent") : StepResult.Fail("chat not sent (empty text or no link)");
        }

        /// <summary>set-password &lt;pw|none&gt; (host): the lobby password new joiners must give from now on.</summary>
        public static StepResult SetPassword(StepCtx c)
        {
            var s = Net.CoopRunner.Session;
            if (Settings.Role != Role.Host) return StepResult.Skip("host only");
            if (s == null) return StepResult.Fail("no co-op session");
            string pw = c.Line.Arg(0); if (pw == "none") pw = "";
            s.Options.Password = pw; Settings.Password = pw;
            return StepResult.Pass(pw.Length == 0 ? "no password" : "password set");
        }

        /// <summary>slow-key-seconds &lt;s|default&gt; (test only): how long a slow.* digest difference must last before it counts on this
        /// copy (SessionOptions.SlowKeySeconds, 30 s; read on every compare). coop-career's drift part shortens it so it does not
        /// sit out the full 30 s, then puts back the default (Sweep 24 S24-T5).</summary>
        public static StepResult SlowKeySeconds(StepCtx c)
        {
            var s = Net.CoopRunner.Session;
            if (s == null) return StepResult.Skip("no co-op session");
            string a = c.Line.Arg(0);
            double v;
            if (a == "default") v = new TwoPointCoop.Core.Coop.SessionOptions().SlowKeySeconds;
            else if (!double.TryParse(a, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) || v < 1 || v > 600)
                return StepResult.Fail("usage: slow-key-seconds <1-600|default>");
            double was = s.Options.SlowKeySeconds;
            s.Options.SlowKeySeconds = v;
            return StepResult.Pass("slow-key threshold " + was.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " -> " + v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s");
        }

        // ---- gameplay systems

        /// <summary>send-home [n=0]: Patient.SendHome on the n-th numbered patient that can be sent home (menu, inspector and
        /// notifications all end there; a client's becomes a PatientSendHome request).</summary>
        public static StepResult SendHome(StepLine s)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            int want = (int)s.OptNum("n", 0), k = 0;
            foreach (Patient p in l.CharacterManager.Patients.ToArray())
            {
                if (p == null || p.CurrentMode == Patient.Mode.Dead || p.CurrentMode == Patient.Mode.SentHome) continue;
                if (GameBridge.Instance != null && GameBridge.Instance.Nid(p) == 0) continue;
                if (k++ != want) continue;
                p.SendHome();
                return StepResult.Pass("sent home " + p.Name);
            }
            return StepResult.Fail("no patient to send home yet (open the hospital and wait for patients)");
        }

        /// <summary>vaccinate [n=0]: ChallengeEpidemic.VaccinateCharacter on the n-th infected numbered character of the running epidemic.</summary>
        public static StepResult Vaccinate(StepLine s)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            var ep = ActiveChallenges(l).OfType<ChallengeEpidemic>().FirstOrDefault();
            // an epidemic can resolve with nobody infected (a near-empty hospital, PC run 0.14.28 bad link): the step had nothing to do
            if (ep == null) return StepResult.Skip("no epidemic running (none started, or it already ended; it can end with nobody infected)");
            int want = (int)s.OptNum("n", 0), k = 0;
            foreach (Character ch in l.CharacterManager.AllCharacters.ToArray())
            {
                var mc = ch == null ? null : ch.ModifiersComponent;
                if (mc == null || !mc.StatusEffects.Keys.Any(SimEpidemic.IsInfection)) continue;
                if (GameBridge.Instance != null && GameBridge.Instance.Nid(ch) == 0) continue;
                if (k++ != want) continue;
                ep.VaccinateCharacter(ch);
                return StepResult.Pass("vaccinated " + ch.Name);
            }
            return StepResult.Pending;   // infection follows the epidemic notice (about 20 s on the PC): wait, the step timeout applies
        }

        /// <summary>room-who &lt;RoomType&gt; &lt;group&gt; &lt;member&gt; [room-n=0]: the room menu's who-can-use icon (WhoCanUseRoom.ToggleMember).</summary>
        public static StepResult RoomWho(StepLine s)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            Room r = ActionOps.FindBuiltRoom(l, s.Arg(0), (int)s.OptNum("room-n", 0), s.Opt("pick") == "lowest");
            if (r == null) return StepResult.Fail("no built room of type '" + s.Arg(0) + "'");
            if (r.WhoCanUse == null) return StepResult.Fail(s.Arg(0) + " has no who-can-use settings");
            int g, m;
            if (!int.TryParse(s.Arg(1), out g) || !int.TryParse(s.Arg(2), out m)) return StepResult.Fail("usage: room-who <RoomType> <group> <member>");
            var defs = r.WhoCanUse.Definition;
            if (defs == null)
            {
                // rooms such as GPOffice have no who-can-use icons (everyone may use them): name the built rooms that do
                var with = new List<string>();
                foreach (Room o in l.WorldState.AllRooms)
                    if (o.Definition != null && !o.Definition.IsHospitalOrBay && !o.Definition.IsHospitalUnbuilt && o.WhoCanUse != null && o.WhoCanUse.Definition != null)
                    { string n = o.Definition._type.ToString(); if (!with.Contains(n)) with.Add(n); }
                return StepResult.Fail(s.Arg(0) + " has no who-can-use icon groups (everyone may use it); built rooms with groups: " + (with.Count == 0 ? "none (try StaffRoom or Toilets)" : string.Join(", ", with.ToArray())));
            }
            if (g < 0 || g >= defs.Length || m < 0 || m >= defs[g].Members.Length) return StepResult.Fail("no group " + g + " member " + m + " in " + s.Arg(0));
            bool before = r.WhoCanUse.IsMember(g, m);
            r.WhoCanUse.ToggleMember(g, m);
            return StepResult.Pass(s.Arg(0) + " group " + g + " member " + m + " (" + defs[g].Members[m] + "): was " + (before ? "on" : "off"));
        }

        /// <summary>start-challenge "name" (host): ChallengeManager.CreateNewChallenge with a config found by localised name or asset name
        /// (from the level's challenge schedules; a sandbox has the ones its options allow), as the console's CreateChallenge. "list" names them.</summary>
        public static StepResult StartChallenge(StepCtx c)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            if (GameBridge.ClientLive) return StepResult.Skip("host-side step");
            string want = c.Line.Arg(0);
            var all = new List<ChallengeConfig>();
            try
            {
                var cfg = Refl.Get(l.ChallengeManager, "_config") as ChallengeManager.Config;
                if (cfg != null && cfg.Schedules != null)
                    foreach (var sd in cfg.Schedules) if (sd != null && sd.Challenges != null) foreach (var it in sd.Challenges) if (it.Config != null && it.Config.Instance != null && !all.Contains(it.Config.Instance)) all.Add(it.Config.Instance);
            }
            catch (Exception) { }
            int fromSchedules = all.Count;
            var fromLevel = new HashSet<ChallengeConfig>(all);
            // forced events: every loaded config of every concrete ChallengeConfig type (ambulance emergencies, ghosts, hordes,
            // raccoons, electricity...) that the sandbox schedules leave out, when the game has the asset in memory
            try
            {
                foreach (Type ct in typeof(ChallengeConfig).Assembly.GetTypes())
                {
                    if (ct.IsAbstract || !typeof(ChallengeConfig).IsAssignableFrom(ct)) continue;
                    foreach (object o in Defs.All(ct)) { var cc = o as ChallengeConfig; if (cc != null && !all.Contains(cc)) all.Add(cc); }
                }
                foreach (object o in Defs.All(typeof(ChallengeConfig))) { var cc = o as ChallengeConfig; if (cc != null && !all.Contains(cc)) all.Add(cc); }
            }
            catch (Exception ex) { Log.Write("start-challenge: config scan failed: " + ex.Message); }
            string type = c.Line.Opt("type", "");
            if (type.Length > 0)
                all = all.Where(cc => cc.GetType().Name.IndexOf(type, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            Func<ChallengeConfig, string> label = cc => { string n; try { n = cc.NameLocalised.ToString(); } catch (Exception) { n = ""; } return n + " [" + Defs.Name(cc) + ", " + cc.GetType().Name + "]"; };
            if (want == "list") return StepResult.Pass(all.Count + " challenge configs (" + fromSchedules + " from the level's schedules" + (type.Length > 0 ? ", type " + type : "") + "): " + string.Join("; ", all.Select(label).ToArray()) + "; by type: " + string.Join(", ", all.GroupBy(cc => cc.GetType().Name).Select(g => g.Key + " " + g.Count()).ToArray()));
            if (want.Length == 0 && type.Length == 0) return StepResult.Fail("usage: start-challenge <name|list> [type=<ConfigType>]");
            if (want.Length == 0 && all.Count == 0) return StepResult.Skip("no loaded challenge config of type '" + type + "' (not in this level's data)");
            ChallengeConfig pick = all.FirstOrDefault(cc => label(cc).IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0);
            // this level's own config first; otherwise one this level can run (a time-portal arrival needs the level's time portals:
            // ArrivalTimePortalComponent.RandomTransform asserted "Empty list" for Time Storm in a sandbox)
            if (pick == null && type.Length > 0 && all.Count > 0 && want.Length == 0)
            {
                pick = all.FirstOrDefault(fromLevel.Contains) ?? all.FirstOrDefault(cc => NeedsMissing(cc) == null);
                if (pick == null) return StepResult.Skip("no config of type '" + type + "' this level can run: " + NeedsMissing(all[0]));
            }
            if (pick != null && !fromLevel.Contains(pick) && NeedsMissing(pick) != null) return StepResult.Skip(label(pick) + ": " + NeedsMissing(pick));
            if (pick == null) return StepResult.Fail("no challenge config like '" + want + "' (" + all.Count + " known; start-challenge list names them)");
            // a config from another level can need what this level lacks: an ambulance emergency notifies the level's ambulance
            // departments (ChallengeManager.NotifyDepartments threw a NullReferenceException in the first run)
            if (pick is ChallengeAmbulanceEmergencyConfig && !fromLevel.Contains(pick))
            {
                var mc = Refl.Get(l.ChallengeManager, "_config") as ChallengeManager.Config;
                if (mc == null || !mc.UseAmbulanceDepartments) return StepResult.Skip("ambulance emergency " + label(pick) + ": this level has no ambulance departments");
            }
            int before = ActiveChallenges(l).Count();
            try { l.ChallengeManager.CreateNewChallenge(pick); }
            catch (Exception ex) { return StepResult.Fail("CreateNewChallenge(" + label(pick) + ") threw " + ex.GetType().Name + ": " + ex.Message + " (a config from another level?)"); }
            return StepResult.Pass("started " + label(pick) + "; active challenges " + before + " -> " + ActiveChallenges(l).Count());
        }

        /// <summary>end-challenge type=<ConfigOrChallengeType> (host): ends every active challenge of that type through the game's own
        /// end path (Challenge.Abandon -> FinishChallenge, as the objective menu's abandon does), so the client replays the end as the
        /// host's "chend" decision. Abandon, not ForceSuccess: an Abandoned end leaves the active list at once (Challenge.OnFinish), a
        /// successful one with a debrief stays there (and keeps Room.CanBeOpened false) until the debrief notice is answered. Skips when none is running (S46-1: coop-events ends the electricity challenge before gp2).</summary>
        public static StepResult EndChallenge(StepCtx c)
        {
            Level l = Game.Level; if (l == null) return StepResult.Fail("not in a level");
            if (GameBridge.ClientLive) return StepResult.Skip("host-side step");
            string type = c.Line.Opt("type", "");
            if (type.Length == 0) return StepResult.Fail("usage: end-challenge type=<ChallengeType>");
            Func<Challenge, bool> match = ch =>
            {
                if (ch.GetType().Name.IndexOf(type, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                object def; try { def = Refl.Get(ch, "_definition"); } catch (Exception) { def = null; }
                return def != null && def.GetType().Name.IndexOf(type, StringComparison.OrdinalIgnoreCase) >= 0;
            };
            var hits = ActiveChallenges(l).Where(match).ToList();
            if (hits.Count == 0) return StepResult.Skip("no active " + type + " challenge");
            int before = ActiveChallenges(l).Count();
            foreach (Challenge ch in hits)
            {
                try { ch.Abandon(); }
                catch (Exception ex) { return StepResult.Fail("Abandon on " + ch.GetType().Name + " threw " + ex.GetType().Name + ": " + ex.Message); }
            }
            int left = ActiveChallenges(l).Count(match);
            if (left > 0) return StepResult.Fail(left + " " + type + " challenge(s) still active after Abandon");
            return StepResult.Pass("ended " + hits.Count + " " + type + " challenge(s); active challenges " + before + " -> " + ActiveChallenges(l).Count());
        }

        /// <summary>What a config from another level needs that this level lacks, or null: an arrival through time portals
        /// (ChallengeEarthquakePatients / ChallengeSpecialPatient ArrivalMethod) on a level without ArrivalTimePortalComponents.</summary>
        static string NeedsMissing(ChallengeConfig cc)
        {
            try
            {
                foreach (var f in cc.GetType().GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                {
                    if (f.FieldType != typeof(FullInspector.SharedInstance<ArrivalMethodDefinition>)) continue;
                    var si = f.GetValue(cc) as FullInspector.SharedInstance<ArrivalMethodDefinition>;
                    var am = si == null ? null : si.Instance;
                    if (am is ArrivalMethodTimePortalDefinition && (ArrivalTimePortalComponent.Components == null || ArrivalTimePortalComponent.Components.Count == 0))
                        return "patients arrive through time portals and this level has none";
                }
            }
            catch (Exception) { }
            return null;
        }

        internal static IEnumerable<Challenge> ActiveChallenges(Level l)
        {
            var list = Refl.Get(l.ChallengeManager, "_activeChallengeList") as System.Collections.IEnumerable;
            if (list == null) yield break;
            foreach (object o in list) { var ch = o as Challenge; if (ch != null) yield return ch; }
        }

        /// <summary>Bot text key "challenges": the active challenges' config names, sorted; "whocanuse": room NetId:who-can-use bits.</summary>
        public static bool TryDigest(string key, out string text)
        {
            text = null;
            Level l = Game.Level; var b = GameBridge.Instance;
            if (l == null || b == null) return false;
            switch (key.ToLowerInvariant())
            {
                case "challenges":
                    text = string.Join(",", ActiveChallenges(l).Select(ch => { try { return Defs.Name(Refl.Get(ch, "_definition")); } catch (Exception) { return ch.GetType().Name; } }).OrderBy(x => x, StringComparer.Ordinal).ToArray());
                    return true;
                case "whocanuse":
                {
                    var pairs = new List<KeyValuePair<int, string>>();
                    foreach (Room r in l.WorldState.AllRooms)
                    {
                        var w = r == null ? null : r.WhoCanUse; if (w == null || w.Definition == null) continue;
                        var sb = new System.Text.StringBuilder();
                        for (int g = 0; g < w.Definition.Length; g++) { if (g > 0) sb.Append('/'); for (int m = 0; m < w.Definition[g].Members.Length; m++) sb.Append(w.IsMember(g, m) ? '1' : '0'); }
                        pairs.Add(new KeyValuePair<int, string>(b.Ids.IdOf(r), sb.ToString()));
                    }
                    text = RollDigest.Line(pairs);
                    return true;
                }
            }
            return false;
        }
    }
}
