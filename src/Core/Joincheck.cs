using System;
using System.Collections.Generic;
using System.Linq;

namespace TwoPointCoop.Core
{
    /// <summary>
    /// What one copy says about itself at join, beside the Hello's game version, mod version and DLC: its
    /// system ("mac", "windows", "linux" or "") and its both-copies switches (the names of the options that are on,
    /// comma-separated, "-" for none; null or "" when the sender did not send them). Travels in the Hello as one
    /// short text (JoinCheck.Encode).
    /// </summary>
    public sealed class JoinFacts
    {
        public string Game = "";
        public string Mod = "";
        public string Os = "";
        /// <summary>Null: not known (an older build sent no list).</summary>
        public List<string> Dlcs;
        /// <summary>Null or "": not known (an older build).</summary>
        public string Switches;
    }

    /// <summary>
    /// At join the host compares both copies' game release, co-op mod version, DLC and both-copies switches and
    /// lists, in one go, every change player 2 must make. Game-free.
    /// A Mac and a Windows copy of one game release may carry different endings after the release number: only the
    /// release number counts (JoinCheck.ReleaseOf).
    /// </summary>
    public static class JoinCheck
    {
        public const string OsKey = "os", SwitchesKey = "sw";
        /// <summary>Appended by newer clients: SessionOptions.RunId (not a join check; older hosts keep and ignore it).</summary>
        public const string RunKey = "run";
        /// <summary>Hello join fact: the joiner's random installation id (Coop/RemovedPlayers.cs InstallId).</summary>
        public const string InstallKey = "inst";
        /// <summary>Hello join fact: this copy could not read its DLC list, so an empty list means "not known", not "none".</summary>
        public const string NoDlcKey = "nodlc";
        /// <summary>Most items listed; the rest are counted.</summary>
        public const int MaxItems = 8;

        /// <summary>
        /// The release number of a game version text: "1.30.0 (Windows 1234)" and "1.30.0-mac" are both "1.30.0".
        /// Cut at the first space, '-', '+' or '('.
        /// </summary>
        public static string ReleaseOf(string version)
        {
            string v = (version ?? "").Trim();
            int cut = v.IndexOfAny(new[] { ' ', '-', '+', '(' });
            return (cut < 0 ? v : v.Substring(0, cut)).Trim();
        }

        static HashSet<string> SwitchSet(string text)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (string p in (text ?? "").Split(','))
            {
                string t = p.Trim();
                if (t != "" && t != "-") set.Add(t);
            }
            return set;
        }

        /// <summary>The both-copies switches that differ, each with the host's state; null when either side did not say.</summary>
        public static List<KeyValuePair<string, bool>> BothCopiesDiffer(string host, string joiner)
        {
            if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(joiner)) return null;
            HashSet<string> h = SwitchSet(host), j = SwitchSet(joiner);
            var list = new List<KeyValuePair<string, bool>>();
            foreach (string n in h.Except(j).OrderBy(x => x, StringComparer.Ordinal)) list.Add(new KeyValuePair<string, bool>(n, true));
            foreach (string n in j.Except(h).OrderBy(x => x, StringComparer.Ordinal)) list.Add(new KeyValuePair<string, bool>(n, false));
            return list;
        }

        /// <summary>The Hello's extra text: "os=windows;sw=castfix,pithost". Values never hold ';' or '='.</summary>
        public static string Encode(string os, string switches)
        {
            return OsKey + "=" + Clean(os) + ";" + SwitchesKey + "=" + Clean(switches);
        }

        static string Clean(string s) { return (s ?? "").Replace(";", "").Replace("=", "").Replace("\n", "").Trim(); }

        /// <summary>Reads Encode's text; unknown keys are kept (a newer build may send more), bad parts skipped.</summary>
        public static Dictionary<string, string> Decode(string text)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string part in (text ?? "").Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string k = part.Substring(0, eq).Trim(), v = part.Substring(eq + 1).Trim();
                if (k.Length > 20 || v.Length > 400 || d.ContainsKey(k)) continue;
                d[k] = v;
            }
            return d;
        }

        /// <summary>"a Mac", "Windows", "Linux" or "" for a system word.</summary>
        public static string OsName(string os)
        {
            switch ((os ?? "").Trim().ToLowerInvariant())
            {
                case "mac": return "a Mac";
                case "windows": return "Windows";
                case "linux": return "Linux";
                default: return "";
            }
        }

        /// <summary>Which installer a copy on this system uses for the co-op mod.</summary>
        static string InstallerFor(string os, string version)
        {
            switch ((os ?? "").Trim().ToLowerInvariant())
            {
                case "windows": return "unzip TwoPointCoop-" + version + "-Windows.zip and double-click its installer";
                // Unzipping installs nothing on a Mac: the installer must run again. No version in the zip name, since the Mac
                // zip is named after the Hospital mod version and also carries Museum (another version).
                case "mac": return "unzip the newest TwoPointCoop-...-Mac.zip and open \"Install Two Point Co-op.command\" in it again (unzipping alone installs nothing)";
                default: return "install the TwoPointCoop " + version + " zip";
            }
        }

        static string GameUpdateHow(string os)
        {
            return (os ?? "").Trim().ToLowerInvariant() == "mac" ? "Steam updates it by itself; restart Steam if it does not"
                : "Steam updates it by itself; restart Steam if it does not";
        }

        /// <summary>
        /// Every change player 2 (named <paramref name="who"/>) must make to play with this host, in the order to do
        /// them; empty when none. otherModsAllowed: the host lets other mod versions in, so the mod version is not
        /// listed. Unknown facts (an older build, a value not read) are never listed as a change.
        /// </summary>
        public static List<string> MustChange(JoinFacts host, JoinFacts joiner, string who, bool otherModsAllowed)
        {
            var items = new List<string>();
            if (host == null || joiner == null) return items;
            string name = string.IsNullOrEmpty(who) ? "player 2" : who;
            string hostRel = ReleaseOf(host.Game), theirRel = ReleaseOf(joiner.Game);
            if (hostRel != "" && theirRel != "" && hostRel != theirRel)
                items.Add("the game: the host has release " + hostRel + ", " + name + " " + theirRel + ": update the older one so both have the same release (" + GameUpdateHow(joiner.Os) + ")");

            string hostMod = (host.Mod ?? "").Trim(), theirMod = (joiner.Mod ?? "").Trim();
            if (!otherModsAllowed && hostMod != "" && theirMod != hostMod)
                items.Add("the co-op mod: " + name + " runs " + (theirMod == "" ? "an unknown version" : theirMod) + ", the host " + hostMod + ": " + InstallerFor(joiner.Os, hostMod) + ", restart the game");

            if (host.Dlcs != null && joiner.Dlcs != null)
            {
                var a = new HashSet<string>(host.Dlcs.Where(x => !string.IsNullOrEmpty(x)), StringComparer.Ordinal);
                var b = new HashSet<string>(joiner.Dlcs.Where(x => !string.IsNullOrEmpty(x)), StringComparer.Ordinal);
                foreach (string d in a.Except(b).OrderBy(x => x, StringComparer.Ordinal))
                    items.Add("DLC " + d + ": on for the host, off for " + name + ": install or enable it (Steam: the game's Properties > DLC), or play without it on both");
                foreach (string d in b.Except(a).OrderBy(x => x, StringComparer.Ordinal))
                    items.Add("DLC " + d + ": on for " + name + ", off for the host: the host enables it too, or " + name + " turns it off");
            }

            List<KeyValuePair<string, bool>> sw = BothCopiesDiffer(host.Switches, joiner.Switches);
            if (sw != null)
                foreach (KeyValuePair<string, bool> s in sw)
                    items.Add("switch " + s.Key + ": turn it " + (s.Value ? "on" : "off") + " on " + name + "'s copy (mod window), as on the host");

            if (items.Count > MaxItems)
            {
                int more = items.Count - MaxItems;
                items = items.Take(MaxItems).ToList();
                items.Add(more + " more (Check before playing lists them)");
            }
            return items;
        }

        /// <summary>A note on the two systems when they differ (fine in itself), or "".</summary>
        public static string SystemsNote(JoinFacts host, JoinFacts joiner, string who)
        {
            string h = OsName(host == null ? "" : host.Os), j = OsName(joiner == null ? "" : joiner.Os);
            if (h == "" || j == "" || h == j) return "";
            string hostFull = host.Game ?? "", theirFull = joiner.Game ?? "";
            string versions = hostFull != "" && theirFull != "" && hostFull != theirFull && ReleaseOf(hostFull) == ReleaseOf(theirFull)
                ? " (game " + hostFull + " / " + theirFull + ": the same release)" : "";
            return "the host plays on " + h + ", " + (string.IsNullOrEmpty(who) ? "player 2" : who) + " on " + j + versions;
        }

        /// <summary>The host's line: "To play, P2 must change: 1) ...; 2) ...", or "" when nothing.</summary>
        public static string HostLine(string who, List<string> items)
        {
            if (items == null || items.Count == 0) return "";
            return "To play, " + (string.IsNullOrEmpty(who) ? "player 2" : who) + " must change: " + Numbered(items);
        }

        /// <summary>The joiner's line, sent with the refusal or the welcome, or "" when nothing.</summary>
        public static string JoinerLine(List<string> items, bool joined)
        {
            if (items == null || items.Count == 0) return "";
            return (joined ? "To play in step, change: " : "Everything to change before joining again: ") + Numbered(items);
        }

        static string Numbered(List<string> items)
        {
            var parts = new List<string>();
            for (int i = 0; i < items.Count; i++) parts.Add((i + 1) + ") " + items[i]);
            return string.Join("; ", parts.ToArray()) + ".";
        }
    }
}
