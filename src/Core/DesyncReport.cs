using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace TwoPointCoop.Core
{
    /// <summary>
    /// The "Report a desync" bundle (game-free, tests/DesyncReportTest.cs). One report id is shared by every copy in the session; each copy writes
    /// "CoopReports/&lt;id&gt;-&lt;name&gt;/" next to the game with its own log tail, digest lines and summary.txt. Never throws; writes only under the given root.
    /// </summary>
    public static class DesyncReport
    {
        public const int LogTailLines = 400;
        public const int MaxTailBytes = 256 * 1024;

        /// <summary>"20261211-143005": sorts by time, safe in a folder name.</summary>
        public static string NewId(DateTime now) { return now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture); }

        /// <summary>A report id from another copy is text from the network: letters, digits and dashes only, at most 32 characters; else "".</summary>
        public static string CleanId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 32) return "";
            foreach (char c in id) if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'z') && !(c >= 'A' && c <= 'Z') && c != '-') return "";
            return id;
        }

        /// <summary>A player name as a folder part: letters, digits, "-" and "_" only (others become "_"), at most 20 characters, never empty.</summary>
        public static string SafeName(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name ?? "")
            {
                if (sb.Length >= 20) break;
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '-' || c == '_';
                sb.Append(ok ? c : '_');
            }
            return sb.Length == 0 ? "player" : sb.ToString();
        }

        public static string FolderName(string id, string playerName) { return id + "-" + SafeName(playerName); }

        /// <summary>Digest keys that differ between two digests (sorted), as "key: here=... other=...". Keys on one side only show "(missing)".</summary>
        public static List<string> DigestDiff(IDictionary<string, string> mine, IDictionary<string, string> other)
        {
            var keys = new SortedSet<string>(StringComparer.Ordinal);
            if (mine != null) foreach (var k in mine.Keys) keys.Add(k);
            if (other != null) foreach (var k in other.Keys) keys.Add(k);
            var res = new List<string>();
            foreach (string k in keys)
            {
                string a = null, b = null;
                bool ha = mine != null && mine.TryGetValue(k, out a), hb = other != null && other.TryGetValue(k, out b);
                if (ha && hb && a == b) continue;
                res.Add(k + ": here=" + (ha ? a : "(missing)") + " other=" + (hb ? b : "(missing)"));
            }
            return res;
        }

        /// <summary>"key=value" per line, sorted by key.</summary>
        public static string DigestText(IDictionary<string, string> digest)
        {
            var sb = new StringBuilder();
            if (digest == null) return "(no digest: not in a level)\n";
            foreach (var kv in digest.OrderBy(x => x.Key, StringComparer.Ordinal)) sb.Append(kv.Key).Append('=').Append(kv.Value ?? "").Append('\n');
            return sb.ToString();
        }

        public sealed class Facts
        {
            public string Game = "Two Point Hospital", ReportId = "", Name = "", Role = "", ModVersion = "", GameVersion = "", AskedBy = "";
            public DateTime Date;
            public IList<string> Players = new List<string>();
            public IList<string> ResyncReasons = new List<string>();
            public IList<string> MismatchKeys = new List<string>();
        }

        public static string Summary(Facts f)
        {
            var sb = new StringBuilder();
            sb.Append(f.Game).Append(" co-op desync report\n");
            sb.Append("Report id: ").Append(f.ReportId).Append('\n');
            sb.Append("Date: ").Append(f.Date.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("This copy: ").Append(f.Name).Append(" (").Append(f.Role).Append(")\n");
            if (!string.IsNullOrEmpty(f.AskedBy)) sb.Append("Asked by: ").Append(f.AskedBy).Append('\n');
            sb.Append("Mod version: ").Append(f.ModVersion).Append('\n');
            sb.Append("Game version: ").Append(f.GameVersion).Append('\n');
            sb.Append("Players: ").Append(f.Players.Count == 0 ? "-" : string.Join(", ", f.Players.ToArray())).Append('\n');
            sb.Append("Last resync reasons:\n");
            if (f.ResyncReasons.Count == 0) sb.Append("  (none)\n"); else foreach (string r in f.ResyncReasons) sb.Append("  ").Append(r).Append('\n');
            sb.Append("Last digest mismatch keys:\n");
            if (f.MismatchKeys.Count == 0) sb.Append("  (none)\n"); else foreach (string k in f.MismatchKeys) sb.Append("  ").Append(k).Append('\n');
            return sb.ToString();
        }

        /// <summary>The last lines of a text file (read shared, so the open log is fine), at most <see cref="MaxTailBytes"/> bytes; "" when unreadable.</summary>
        public static string Tail(string path, int lines)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long start = Math.Max(0, fs.Length - MaxTailBytes);
                    fs.Seek(start, SeekOrigin.Begin);
                    string text = new StreamReader(fs, Encoding.UTF8).ReadToEnd();
                    string[] all = text.Replace("\r\n", "\n").Split('\n');
                    int skip = start > 0 ? 1 : 0;   // the first line may be cut
                    var keep = all.Skip(skip).ToList();
                    if (keep.Count > 0 && keep[keep.Count - 1].Length == 0) keep.RemoveAt(keep.Count - 1);
                    if (keep.Count > lines) keep = keep.Skip(keep.Count - lines).ToList();
                    return string.Join("\n", keep.ToArray()) + (keep.Count > 0 ? "\n" : "");
                }
            }
            catch (Exception) { return ""; }
        }

        /// <summary>Writes the bundle under reportsRoot and returns its folder, or null when it could not be written.
        /// otherDigest (host: a client's digest lines, when known) adds digest-other.txt and digest-diff.txt.</summary>
        public static string Write(string reportsRoot, Facts f, string logPath, IDictionary<string, string> digest, IDictionary<string, string> otherDigest)
        {
            try
            {
                string id = CleanId(f.ReportId);
                if (id.Length == 0 || string.IsNullOrEmpty(reportsRoot)) return null;
                string dir = Path.Combine(reportsRoot, FolderName(id, f.Name));
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "summary.txt"), Summary(f), Encoding.UTF8);
                File.WriteAllText(Path.Combine(dir, "digest.txt"), DigestText(digest), Encoding.UTF8);
                File.WriteAllText(Path.Combine(dir, "mod-log-tail.txt"), Tail(logPath, LogTailLines), Encoding.UTF8);
                if (otherDigest != null)
                {
                    File.WriteAllText(Path.Combine(dir, "digest-other.txt"), DigestText(otherDigest), Encoding.UTF8);
                    File.WriteAllText(Path.Combine(dir, "digest-diff.txt"), string.Join("\n", DigestDiff(digest, otherDigest).ToArray()) + "\n", Encoding.UTF8);
                }
                return dir;
            }
            catch (Exception) { return null; }
        }
    }
}
