using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace TwoPointCoop.Mod
{
    /// <summary>Appends to Mods/TwoPointCoop/probe.log: "[time] [frame] message". Never throws.</summary>
    internal static class Log
    {
        static readonly object Gate = new object();
        static string _path;

        public static string FilePath { get { return _path; } }

        public static void Init(string modFolder)
        {
            try
            {
                _path = Path.Combine(modFolder, "probe.log");
                File.AppendAllText(_path, Environment.NewLine + "==== session start " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ====" + Environment.NewLine);
            }
            catch (Exception) { _path = null; }
        }

        public static int Frame { get { try { return Time.frameCount; } catch (Exception) { return -1; } } }

        public static void Write(string msg)
        {
            try
            {
                string line = "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] [f" + Frame + "] " + msg + Environment.NewLine;
                lock (Gate) { if (_path != null) File.AppendAllText(_path, line, Encoding.UTF8); }
                if (Main.Entry != null) Main.Entry.Logger.Log(msg);
            }
            catch (Exception) { }
        }

        public static void Error(string msg, Exception ex = null) { Write("ERROR " + msg + (ex != null ? ": " + ex : "")); }
    }
}
