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
    /// </summary>
    internal static class Log
    {
        static readonly object Gate = new object();
        static string _path;
        static int _mainThread = -1;
        static readonly ConcurrentQueue<string> Pending = new ConcurrentQueue<string>();

        public static string FilePath { get { return _path; } }

        public static void Init(string modFolder)
        {
            _mainThread = Thread.CurrentThread.ManagedThreadId;
            try
            {
                _path = Path.Combine(modFolder, "probe.log");
                File.AppendAllText(_path, Environment.NewLine + "==== session start " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ====" + Environment.NewLine);
            }
            catch (Exception) { _path = null; }
        }

        static bool OnMain { get { return _mainThread < 0 || Thread.CurrentThread.ManagedThreadId == _mainThread; } }

        public static int Frame { get { if (!OnMain) return -1; try { return Time.frameCount; } catch (Exception) { return -1; } } }

        public static void Write(string msg)
        {
            try
            {
                bool main = OnMain;
                string line = "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] [f" + Frame + "] " + msg + Environment.NewLine;
                lock (Gate) { if (_path != null) File.AppendAllText(_path, line, Encoding.UTF8); }
                if (!main) { Pending.Enqueue(msg); return; }
                Flush();
                if (Main.Entry != null) Main.Entry.Logger.Log(msg);
            }
            catch (Exception) { }
        }

        /// <summary>Main thread only: hands lines written on other threads to UMM's logger (already in the file).</summary>
        public static void Flush()
        {
            if (!OnMain || Pending.IsEmpty) return;
            try
            {
                string m;
                while (Pending.TryDequeue(out m)) if (Main.Entry != null) Main.Entry.Logger.Log(m);
            }
            catch (Exception) { }
        }

        public static void Error(string msg, Exception ex = null) { Write("ERROR " + msg + (ex != null ? ": " + ex : "")); }
    }
}
