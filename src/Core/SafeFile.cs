// Issue #395: the mod's small state files (party-<campaign>.txt, switches.txt, coop-saves-made.txt,
// keep-coop-saves.txt) are replaced whole, never emptied and rewritten in place: a crash, a power cut or a full disk
// in the middle of a write leaves the previous file as it was. Game-free.
using System;
using System.IO;
using System.Text;

namespace TwoPointCoop.Core
{
    public static class SafeFile
    {
        /// <summary>Tests: opens the temporary file for writing (default: a new file, replacing a stale one).</summary>
        public static Func<string, Stream> Open = DefaultOpen;
        public static Stream DefaultOpen(string path) { return new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None); }

        public static string TempPath(string path) { return path + ".tmp"; }
        public static string BackupPath(string path) { return path + ".bak"; }

        /// <summary>
        /// Writes the text (UTF-8, no byte order mark, like File.WriteAllText) to path.tmp, then puts it in place of path,
        /// keeping the previous file as path.bak. When the temporary file cannot be written whole, path is left untouched,
        /// the temporary file is removed and the exception goes to the caller (who logs it).
        /// </summary>
        public static void Write(string path, string text)
        {
            string tmp = TempPath(path), bak = BackupPath(path);
            byte[] data = new UTF8Encoding(false).GetBytes(text ?? "");
            try
            {
                using (Stream s = Open(tmp)) { s.Write(data, 0, data.Length); s.Flush(); }
                if (new FileInfo(tmp).Length != data.Length) throw new IOException("the new " + Path.GetFileName(path) + " came out " + new FileInfo(tmp).Length + " of " + data.Length + " bytes");
            }
            catch (Exception)
            {
                TryDelete(tmp);
                throw;
            }
            if (!File.Exists(path)) { File.Move(tmp, path); return; }
            try { File.Replace(tmp, path, bak); return; }
            catch (Exception)
            {
                // Replace is not available everywhere (or the backup could not be made): copy, then swap by hand. Between
                // the delete and the move only path.tmp and path.bak exist, and Read falls back to the backup.
                if (!File.Exists(tmp)) { if (File.Exists(path)) return; throw; }
            }
            try { File.Copy(path, bak, true); } catch (Exception) { }
            File.Delete(path);
            File.Move(tmp, path);
        }

        /// <summary>
        /// #396: copies a file (a save kept for taking turns at hosting) to a path that must not exist yet: first to
        /// path.tmp, checked for its length, then moved into place. A copy cut short (a full disk) leaves nothing behind
        /// and the exception goes to the caller; an existing file at path is never written over.
        /// </summary>
        public static void Copy(string source, string path)
        {
            if (File.Exists(path)) throw new IOException(Path.GetFileName(path) + " is there already");
            string tmp = TempPath(path);
            long want = new FileInfo(source).Length;
            try
            {
                using (var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (Stream to = Open(tmp))
                {
                    var buffer = new byte[81920];
                    int n;
                    while ((n = from.Read(buffer, 0, buffer.Length)) > 0) to.Write(buffer, 0, n);
                    to.Flush();
                }
                long got = new FileInfo(tmp).Length;
                if (got != want) throw new IOException("the copy of " + Path.GetFileName(source) + " came out " + got + " of " + want + " bytes");
            }
            catch (Exception)
            {
                TryDelete(tmp);
                throw;
            }
            File.Move(tmp, path);
        }

        /// <summary>The file's text, or null when there is none. When the file is missing while its temporary file is
        /// there (a swap that stopped between removing the old file and moving the new one in), the backup's text. A file
        /// the player deleted (no temporary file) stays deleted: "delete it to have the defaults" keeps working. An empty
        /// file is read as empty: an empty text is a valid state (nobody assigned).</summary>
        public static string Read(string path)
        {
            if (File.Exists(path)) return File.ReadAllText(path);
            string bak = BackupPath(path);
            return File.Exists(TempPath(path)) && File.Exists(bak) ? File.ReadAllText(bak) : null;
        }

        /// <summary>True when Read finds a text.</summary>
        public static bool Exists(string path) { return File.Exists(path) || (File.Exists(TempPath(path)) && File.Exists(BackupPath(path))); }

        static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { } }
    }
}
