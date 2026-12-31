using System;
using System.Collections.Concurrent;
using System.Threading;
using System.IO;
using System.Text;
using UnityEngine;

namespace TwoPointCoop.Mod
{
    /// <summary>
    /// Appends to Mods/TwoPointCoop/probe.log: "[time] [frame] message". Never throws. Safe from any thread: the file
    /// write is locked; UMM's logger and Time.frameCount are main-thread only, so a line written on another thread (UPnP)
    /// is queued for UMM and handed over on the main thread (next Write there, or Flush from the runner's Update).
    /// One StreamWriter stays open (shared read/write/delete so the PC scripts can copy it) instead of opening the file
    /// per line. S33-7: no AutoFlush; the file is flushed once a frame (CoopRunner.Update -> Flush), at once on Error, on quit
    /// and mod stop (FlushFile), and from Write when the last flush is over a second old (no runner, e.g. the mod off); at startup a log over 20 MB becomes probe.log.1 (one kept) so long play does not grow it forever (S23-G4).
    /// </summary>
    internal static class Log
    {
        static readonly object Gate = new object();
        static string _path;
        static StreamWriter _w;
        const long RotateBytes = 20L * 1024 * 1024;
        static int _mainThread = -1;
        static readonly ConcurrentQueue<string> Pending = new ConcurrentQueue<string>();
        static int _lastFlush;
        static bool _dirty;

        public static string FilePath { get { return _path; } }

        public static void Init(string modFolder)
        {
            _mainThread = Thread.CurrentThread.ManagedThreadId;
            try
            {
                string path = Path.Combine(modFolder, "probe.log");
                lock (Gate)
                {
                    if (_w != null) { try { _w.Dispose(); } catch (Exception) { } _w = null; }
                    try
                    {
                        var fi = new FileInfo(path);
                        if (fi.Exists && fi.Length > RotateBytes)
                        {
                            string old = path + ".1";
                            if (File.Exists(old)) File.Delete(old);
                            File.Move(path, old);
                        }
                    }
                    catch (Exception) { }   // rotation is best effort: keep appending to the big file
                    var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    _w = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = false };
                    _path = path;
                    _w.Write(Environment.NewLine + "==== session start " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ====" + Environment.NewLine);
                    _w.Flush(); _lastFlush = Environment.TickCount;
                }
            }
            catch (Exception) { _path = null; _w = null; }
        }

        static bool OnMain { get { return _mainThread < 0 || Thread.CurrentThread.ManagedThreadId == _mainThread; } }

        public static int Frame { get { if (!OnMain) return -1; try { return Time.frameCount; } catch (Exception) { return -1; } } }

        public static void Write(string msg)
        {
            try
            {
                bool main = OnMain;
                string line = "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] [f" + Frame + "] " + msg + Environment.NewLine;
                lock (Gate)
                {
                    if (_w != null)
                    {
                        try { _w.Write(line); _dirty = true; } catch (Exception) { }
                        if (unchecked(Environment.TickCount - _lastFlush) > 1000) FlushFileLocked();
                    }
                }
                if (!main) { Pending.Enqueue(msg); return; }
                FlushPending();
                if (Main.Entry != null) Main.Entry.Logger.Log(msg);
            }
            catch (Exception) { }
        }

        /// <summary>Writes buffered lines to probe.log. Any thread.</summary>
        public static void FlushFile() { try { lock (Gate) FlushFileLocked(); } catch (Exception) { } }

        static void FlushFileLocked()
        {
            _lastFlush = Environment.TickCount;
            if (_w == null || !_dirty) return;
            _dirty = false;
            try { _w.Flush(); } catch (Exception) { }
        }

        /// <summary>Per frame from the runner: flushes probe.log (S33-7). Main thread: also hands lines written on other
        /// threads to UMM's logger (already in the file).</summary>
        public static void Flush()
        {
            FlushFile();
            FlushPending();
        }

        static void FlushPending()
        {
            if (!OnMain || Pending.IsEmpty) return;
            try
            {
                string m;
                while (Pending.TryDequeue(out m)) if (Main.Entry != null) Main.Entry.Logger.Log(m);
            }
            catch (Exception) { }
        }

        public static void Error(string msg, Exception ex = null) { Write("ERROR " + msg + (ex != null ? ": " + ex : "")); FlushFile(); }
    }
}
