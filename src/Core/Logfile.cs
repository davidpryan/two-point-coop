using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace TwoPointCoop.Core
{
    /// <summary>
    /// Thread "logfile" (issue #153): the mod's own log through one writer that stays open, instead of opening and
    /// closing the file for every line. Game-free (tests/LogfileTest.cs).
    ///
    /// Rules:
    /// - a line that reads like a problem (<see cref="Urgent"/>), the first <see cref="EagerLines"/> lines of the
    ///   process and every line while <see cref="Eager"/> is set (the game is closing) reach the disk at once;
    /// - any other line reaches it within <see cref="FlushSeconds"/>: at once when the last flush is older than that,
    ///   else with the next line or the next <see cref="Tick"/> after that time. A crash loses at most that second;
    /// - past <see cref="CapBytes"/> the file is closed and "...-2.log", "...-3.log" follow; the first part and the
    ///   two newest are kept (<see cref="KeepParts"/> files per process), older middle parts are deleted;
    /// - any failure of the open writer: close it and write line by line the old way (open, append, close) from then
    ///   on; when that fails too the log is <see cref="Dead"/> and Write returns false. Nothing here throws.
    /// </summary>
    public sealed class Logfile
    {
        public const long DefaultCapBytes = 20L * 1024 * 1024;
        public const int KeepParts = 3;
        public const int EagerLines = 200;
        public const double FlushSeconds = 1.0;
        const int BufferChars = 16 * 1024;

        readonly object _lock = new object();
        readonly string _folder, _name;
        readonly char[] _stamp = new char[13];   // "HH:mm:ss.fff "
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        readonly System.Diagnostics.Stopwatch _watch = System.Diagnostics.Stopwatch.StartNew();

        StreamWriter _writer;
        long _bytes;
        double _lastFlush;
        bool _dirty;

        /// <summary>Part size limit; a test sets it small.</summary>
        public long CapBytes = DefaultCapBytes;
        /// <summary>Every line is flushed at once (set when the game is closing: no tick may follow).</summary>
        public volatile bool Eager;
        /// <summary>Test hooks: the wall clock for the line's time, the seconds counter for the flush rule, and how a part is opened.</summary>
        public Func<DateTime> Clock = () => DateTime.Now;
        /// <summary>#260: the time with its UTC offset, for the line at the top of each part (a test sets it).</summary>
        public Func<DateTimeOffset> ZoneClock = () => DateTimeOffset.Now;
        public Func<double> Seconds;
        public Func<string, Stream> Open = path => new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 4096);

        /// <summary>Counters for tests and the bot's "logfile" line.</summary>
        public int Lines, Flushes, Part = 1, PartsDeleted;
        /// <summary>The open writer failed once: lines are appended one by one, as before #153.</summary>
        public bool Plain;
        /// <summary>Appending failed too: nothing is written any more.</summary>
        public bool Dead;
        public string LastError = "";

        /// <param name="folder">Created when missing.</param>
        /// <param name="name">File name without ".log"; later parts add "-2", "-3", ...</param>
        public Logfile(string folder, string name)
        {
            _folder = folder; _name = name;
            Seconds = () => _watch.Elapsed.TotalSeconds;
        }

        public static string PartPath(string folder, string name, int part) { return System.IO.Path.Combine(folder, name + (part <= 1 ? "" : "-" + part) + ".log"); }
        /// <summary>The part being written.</summary>
        public string Path { get { return PartPath(_folder, _name, Part); } }

        /// <summary>#260: "log part 2 opened 2026-11-30T23:40:12.345Z, local time UTC-06:00 (line times are local)". Written
        /// at the top of each new part (not again when an existing file is reopened), so two machines' logs can be put
        /// on one time line. No date or zone was in the log before.</summary>
        public static string ZoneLine(DateTimeOffset now, int part)
        {
            return "log part " + part.ToString(System.Globalization.CultureInfo.InvariantCulture) + " opened " + ZoneText(now) + " (line times are local)";
        }

        /// <summary>#260: "2026-11-30T23:40:12.345Z, local time UTC-06:00", for any header that gives a time.</summary>
        public static string ZoneText(DateTimeOffset now)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            TimeSpan off = now.Offset;
            string zone = "UTC" + (off < TimeSpan.Zero ? "-" : "+") + Math.Abs(off.Hours).ToString("00", inv) + ":" + Math.Abs(off.Minutes).ToString("00", inv);
            return now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff", inv) + "Z, local time " + zone;
        }

        /// <summary>Reads a ZoneLine back (with or without the time stamp in front): the UTC moment and the offset. False for any other line.</summary>
        public static bool TryParseZoneLine(string line, out DateTime utc, out TimeSpan offset)
        {
            utc = default(DateTime); offset = TimeSpan.Zero;
            if (line == null) return false;
            var m = System.Text.RegularExpressions.Regex.Match(line, @"log part \d+ opened (\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3})Z, local time UTC([+-])(\d\d):(\d\d) ");
            if (!m.Success) return false;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (!DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd'T'HH:mm:ss.fff", inv, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out utc)) return false;
            offset = new TimeSpan(int.Parse(m.Groups[3].Value, inv), int.Parse(m.Groups[4].Value, inv), 0);
            if (m.Groups[2].Value == "-") offset = -offset;
            return true;
        }

        /// <summary>A line that must not wait in the buffer: anything that reads like a warning, an error or a failure.</summary>
        public static bool Urgent(string line)
        {
            if (line == null) return false;
            // One pass, no allocation (five case-blind IndexOf calls cost more than the write itself).
            for (int i = 0, n = line.Length - 3; i < n; i++)
            {
                switch (line[i] | 0x20)
                {
                    case 'f': if (At(line, i, "fail")) return true; break;
                    case 'e': if (At(line, i, "error") || At(line, i, "exception")) return true; break;
                    case 'w': if (At(line, i, "warn")) return true; break;
                    case 'c': if (At(line, i, "could not")) return true; break;
                }
            }
            return false;
        }

        /// <summary>True when the lower-case ASCII word stands at this place, in any letter case.</summary>
        static bool At(string line, int at, string word)
        {
            if (at + word.Length > line.Length) return false;
            for (int k = 1; k < word.Length; k++) { char c = line[at + k]; if (c != word[k] && (c | 0x20) != word[k]) return false; }
            return true;
        }

        /// <summary>Writes "HH:mm:ss.fff text" and a line end. False when the log is dead (the caller stops logging to a file).</summary>
        public bool Write(string text)
        {
            lock (_lock)
            {
                if (Dead) return false;
                if (text == null) text = "";
                DateTime now;
                try { now = Clock(); } catch (Exception) { now = DateTime.Now; }
                Stamp(now);
                if (!Plain)
                {
                    try
                    {
                        if (_writer != null && _bytes >= CapBytes) NextPart();
                        if (_writer == null) OpenPart();
                        _writer.Write(_stamp, 0, _stamp.Length);
                        _writer.Write(text);
                        _writer.Write(Environment.NewLine);
                        _bytes += _stamp.Length + Utf8.GetByteCount(text) + Environment.NewLine.Length;
                        _dirty = true;
                        Lines++;
                        double t = Seconds();
                        if (Eager || Lines <= EagerLines || t - _lastFlush >= FlushSeconds || Urgent(text)) FlushOpen(t);
                        return true;
                    }
                    catch (Exception ex) { GoPlain(ex); }
                }
                try
                {
                    Directory.CreateDirectory(_folder);
                    File.AppendAllText(Path, new string(_stamp) + text + Environment.NewLine);
                    Lines++;
                    return true;
                }
                catch (Exception ex) { Dead = true; LastError = ex.GetType().Name + ": " + ex.Message; return false; }
            }
        }

        /// <summary>Once a frame is fine: flushes when something waits and the last flush is a second old. Costs a lock and a compare otherwise.</summary>
        public void Tick()
        {
            if (!_dirty) return;
            lock (_lock)
            {
                if (!_dirty || _writer == null) return;
                double t = Seconds();
                if (t - _lastFlush < FlushSeconds) return;
                try { FlushOpen(t); } catch (Exception ex) { GoPlain(ex); }
            }
        }

        /// <summary>Everything written so far is in the file when this returns (quit, unload, "Save my logs").</summary>
        public void Flush()
        {
            lock (_lock)
            {
                if (_writer == null || !_dirty) return;
                try { FlushOpen(Seconds()); } catch (Exception ex) { GoPlain(ex); }
            }
        }

        /// <summary>Flushes and closes; the next line opens the same part again and appends.</summary>
        public void Close()
        {
            lock (_lock)
            {
                if (_writer == null) return;
                try { _writer.Flush(); Flushes++; } catch (Exception) { }
                try { _writer.Dispose(); } catch (Exception) { }
                _writer = null; _dirty = false;
            }
        }

        public string Describe()
        {
            lock (_lock)
                return (Dead ? "dead (" + LastError + ")" : Plain ? "line by line after a failure (" + LastError + ")" : "open writer") + ", part " + Part + ", " + Lines + " line(s), " + Flushes + " flush(es), "
                    + _bytes + " bytes in this part" + (PartsDeleted > 0 ? ", " + PartsDeleted + " middle part(s) deleted" : "");
        }

        void Stamp(DateTime now)
        {
            int h = now.Hour, m = now.Minute, s = now.Second, ms = now.Millisecond;
            _stamp[0] = (char)('0' + h / 10); _stamp[1] = (char)('0' + h % 10); _stamp[2] = ':';
            _stamp[3] = (char)('0' + m / 10); _stamp[4] = (char)('0' + m % 10); _stamp[5] = ':';
            _stamp[6] = (char)('0' + s / 10); _stamp[7] = (char)('0' + s % 10); _stamp[8] = '.';
            _stamp[9] = (char)('0' + ms / 100); _stamp[10] = (char)('0' + ms / 10 % 10); _stamp[11] = (char)('0' + ms % 10);
            _stamp[12] = ' ';
        }

        void OpenPart()
        {
            Directory.CreateDirectory(_folder);
            Stream stream = Open(Path);
            try { _bytes = stream.CanSeek ? stream.Length : 0; } catch (Exception) { _bytes = 0; }
            _writer = new StreamWriter(stream, Utf8, BufferChars);
            _lastFlush = Seconds();
            // #260: where this part sits in UTC, at the top of a new part. Stamped like any line; not counted in Lines.
            if (_bytes > 0) return;
            DateTimeOffset zoned;
            try { zoned = ZoneClock(); } catch (Exception) { zoned = DateTimeOffset.Now; }
            string head = ZoneLine(zoned, Part);
            _writer.Write(_stamp, 0, _stamp.Length);
            _writer.Write(head);
            _writer.Write(Environment.NewLine);
            _bytes += _stamp.Length + head.Length + Environment.NewLine.Length;
        }

        void FlushOpen(double t)
        {
            _writer.Flush();
            _dirty = false; _lastFlush = t; Flushes++;
        }

        /// <summary>The part is full: close it, start the next, and delete the part that is neither the first nor one of the two newest.</summary>
        void NextPart()
        {
            _writer.Flush(); Flushes++;
            _writer.Dispose();
            _writer = null; _dirty = false;
            Part++;
            int drop = Part - (KeepParts - 1);
            if (drop >= 2)
            {
                try { string old = PartPath(_folder, _name, drop); if (File.Exists(old)) { File.Delete(old); PartsDeleted++; } }
                catch (Exception) { }   // a part that cannot be deleted stays; the log goes on
            }
        }

        void GoPlain(Exception ex)
        {
            Plain = true; LastError = ex.GetType().Name + ": " + ex.Message;
            try { if (_writer != null) _writer.Dispose(); } catch (Exception) { }
            _writer = null; _dirty = false;
        }
    }

    /// <summary>Issue #153, point 4: one log line for a batch of copied story flags instead of one line each.</summary>
    public static class LogBatch
    {
        public const int NamedMax = 8;

        /// <summary>"Story flags copied from host: 37 (first: A=1 (was 0), B=2 (was not set), ...)"; null for an empty batch.</summary>
        public static string Line(string what, List<string> items)
        {
            if (items == null || items.Count == 0) return null;
            var sb = new StringBuilder(what.Length + 32 + 40 * Math.Min(items.Count, NamedMax));
            sb.Append(what).Append(": ").Append(items.Count).Append(items.Count > NamedMax ? " (first: " : " (");
            for (int i = 0; i < items.Count && i < NamedMax; i++) { if (i > 0) sb.Append(", "); sb.Append(items[i]); }
            if (items.Count > NamedMax) sb.Append(", ...");
            return sb.Append(')').ToString();
        }
    }

    /// <summary>
    /// Issue #392: the mod's logs folder (Mods/KingmakerCoop/logs) is tidied once at start, on a worker thread. Only
    /// the mod's own files at the top of the folder are looked at: process logs (coop-&lt;date&gt;-&lt;time&gt;-&lt;pid&gt;.log with
    /// their "-2", "-3" parts, as one), "Save my logs" bundles (coop-logs-&lt;stamp&gt;.zip, a coop-logs-&lt;stamp&gt; folder, a
    /// left-over .zip.part) and the diff-, precheck-, autonomy- and statehash- reports. Anything else, recordings/
    /// included (Blackbox.Prune keeps those), is never touched.
    ///
    /// Rules, in this order:
    /// - never deleted: anything written in the last <see cref="SpareHours"/> hours (this session, and another copy
    ///   running from the same folder), this process's own log, and the newest bundle;
    /// - by age: of each kind the newest <see cref="KeepNewestPerKind"/> stay whatever their age; the others go once
    ///   older than <see cref="MaxAgeDays"/> days;
    /// - by size: while what is left is larger than <see cref="MaxTotalBytes"/>, the oldest that may go goes, of any kind.
    /// Game-free (tests/LogfileTest.cs). Nothing here throws out of <see cref="Run"/>.
    /// </summary>
    public static class LogPrune
    {
        public const int MaxAgeDays = 14;
        public const int KeepNewestPerKind = 5;
        public const long MaxTotalBytes = 1024L * 1024 * 1024;
        public const double SpareHours = 24;
        /// <summary>An empty file of this name in the mod's folder (beside logs/) turns the tidying off.</summary>
        public const string KeepAllFile = "logs-keep-all.txt";

        static readonly System.Text.RegularExpressions.Regex ProcessLog = new System.Text.RegularExpressions.Regex(@"^coop-(\d{8}-\d{6}-(\d+))(?:-\d+)?\.log$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        static readonly System.Text.RegularExpressions.Regex Bundle = new System.Text.RegularExpressions.Regex(@"^coop-logs-([0-9-]+)(\.zip|\.zip\.part)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        static readonly System.Text.RegularExpressions.Regex Report = new System.Text.RegularExpressions.Regex(@"^(diff|precheck|autonomy|statehash)-.*\.txt$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>One thing that is kept or deleted whole: a process log with its parts, a bundle, a report.</summary>
        public sealed class Group
        {
            public string Kind = "", Key = "";
            public int Pid = -1;
            /// <summary>A bundle that is a folder (Paths holds the folder).</summary>
            public bool Folder;
            public readonly List<string> Paths = new List<string>();
            public long Bytes;
            public int Files;
            public DateTime NewestUtc = DateTime.MinValue;
            public override string ToString() { return Kind + ":" + Key; }
        }

        /// <summary>The mod's own files at the top of the folder, grouped. Unreadable entries are left out (so never deleted).</summary>
        public static List<Group> Scan(string folder)
        {
            var groups = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
            var dir = new DirectoryInfo(folder);
            if (!dir.Exists) return new List<Group>();
            foreach (FileSystemInfo e in dir.GetFileSystemInfos())
            {
                try
                {
                    string name = e.Name, kind, key; int pid = -1;
                    bool isDir = (e.Attributes & FileAttributes.Directory) != 0;
                    System.Text.RegularExpressions.Match m;
                    if (!isDir && (m = ProcessLog.Match(name)).Success) { kind = "log"; key = m.Groups[1].Value; int.TryParse(m.Groups[2].Value, out pid); }
                    else if ((m = Bundle.Match(name)).Success)
                    {
                        string ext = m.Groups[2].Value.ToLowerInvariant();
                        if (isDir ? ext != "" : ext == "") continue;   // a folder named like a zip, or a file without .zip: not ours
                        kind = ext == ".zip.part" ? "part" : "bundle"; key = name;
                    }
                    else if (!isDir && (m = Report.Match(name)).Success) { kind = m.Groups[1].Value.ToLowerInvariant(); key = name; }
                    else continue;
                    Group g;
                    if (!groups.TryGetValue(kind + "|" + key, out g)) groups[kind + "|" + key] = g = new Group { Kind = kind, Key = key, Pid = pid, Folder = isDir };
                    g.Paths.Add(e.FullName);
                    if (isDir)
                    {
                        foreach (FileInfo f in ((DirectoryInfo)e).GetFiles("*", SearchOption.AllDirectories))
                        {
                            g.Bytes += f.Length; g.Files++;
                            if (f.LastWriteTimeUtc > g.NewestUtc) g.NewestUtc = f.LastWriteTimeUtc;
                        }
                        if (e.LastWriteTimeUtc > g.NewestUtc) g.NewestUtc = e.LastWriteTimeUtc;
                    }
                    else
                    {
                        g.Bytes += ((FileInfo)e).Length; g.Files++;
                        if (e.LastWriteTimeUtc > g.NewestUtc) g.NewestUtc = e.LastWriteTimeUtc;
                    }
                }
                catch (Exception) { }
            }
            return groups.Values.ToList();
        }

        /// <summary>Which groups go, by the rules above. `pid`: this process (its log is kept).</summary>
        public static List<Group> ToRemove(List<Group> groups, DateTime nowUtc, int pid)
        {
            return ToRemove(groups, nowUtc, pid, MaxAgeDays, KeepNewestPerKind, MaxTotalBytes, SpareHours);
        }

        public static List<Group> ToRemove(List<Group> groups, DateTime nowUtc, int pid, int maxAgeDays, int keepNewest, long maxTotal, double spareHours)
        {
            var spared = new HashSet<Group>();
            foreach (Group g in groups)
                if (g.NewestUtc > nowUtc.AddHours(-spareHours) || (g.Kind == "log" && g.Pid == pid)) spared.Add(g);
            Group newestBundle = groups.Where(g => g.Kind == "bundle").OrderByDescending(g => g.NewestUtc).ThenByDescending(g => g.Key, StringComparer.Ordinal).FirstOrDefault();
            if (newestBundle != null) spared.Add(newestBundle);

            var gone = new List<Group>();
            foreach (var kind in groups.GroupBy(g => g.Kind))
            {
                int n = 0;
                foreach (Group g in kind.OrderByDescending(g => g.NewestUtc).ThenByDescending(g => g.Key, StringComparer.Ordinal))
                {
                    if (n++ < Math.Max(0, keepNewest) || spared.Contains(g)) continue;
                    if (g.NewestUtc < nowUtc.AddDays(-maxAgeDays)) gone.Add(g);
                }
            }
            long left = groups.Sum(g => g.Bytes) - gone.Sum(g => g.Bytes);
            foreach (Group g in groups.Where(g => !spared.Contains(g) && !gone.Contains(g)).OrderBy(g => g.NewestUtc).ThenBy(g => g.Key, StringComparer.Ordinal))
            {
                if (left <= maxTotal) break;
                gone.Add(g); left -= g.Bytes;
            }
            return gone;
        }

        /// <summary>
        /// Tidies the folder and returns one line for the log: what was removed and what is left. Never throws.
        /// </summary>
        public static string Run(string folder, DateTime nowUtc, int pid)
        {
            try
            {
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;
                List<Group> groups = Scan(folder);
                int files = 0, failed = 0; long freed = 0;
                foreach (Group g in ToRemove(groups, nowUtc, pid))
                {
                    bool ok = true;
                    foreach (string p in g.Paths)
                    {
                        try { if (g.Folder) Directory.Delete(p, true); else File.Delete(p); }
                        catch (Exception) { ok = false; }
                    }
                    if (ok) { files += g.Files; freed += g.Bytes; } else failed++;
                }
                long total = groups.Sum(g => g.Bytes) - freed;
                return "Co-op: logs folder tidied (#392): " + files + " old files removed (" + Mb(freed) + "), " + Mb(total) + " of the mod's logs and reports kept"
                    + (failed > 0 ? "; " + failed + " could not be removed" : "")
                    + " (keeping " + KeepNewestPerKind + " of each kind, anything younger than " + MaxAgeDays + " days, at most " + Mb(MaxTotalBytes) + ")";
            }
            catch (Exception ex) { return "Co-op: could not tidy the logs folder: " + ex.Message; }
        }

        static string Mb(long bytes) { return (bytes / (1024.0 * 1024)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB"; }
    }
}
