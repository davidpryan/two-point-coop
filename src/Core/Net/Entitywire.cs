using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace TwoPointCoop.Core.Net
{
    /// <summary>
    /// Compact encoding of entity frames (protocol 2): the pieces keyframes and deltas share. Game-free.
    ///   - unsigned varints (7 bits a byte) for counts and NetIds; ids go as a zigzag difference from the one before, so a list sorted by
    ///     NetId costs a byte an id;
    ///   - "words": the kinds and property names the game side uses all the time are one byte from a fixed table (append only; code 0 =
    ///     a literal string follows);
    ///   - property values: a whole number (as the bridge's quantised stats are: "57") is one or two bytes, a text is written once per
    ///     message and every later use is a reference to it ("Patient_Male_01" on 300 patients is paid for once).
    /// Value tag (varint): 0 = a new text follows (it takes the next table index), odd = whole number, zigzag((t - 1) / 2), even above 0 =
    /// text number (t - 2) / 2 of this message. A text that reads back differently from its number form ("007", "+5", "1.0") stays a text.
    /// </summary>
    internal static class EntityWire
    {
        /// <summary>Append only: the index + 1 is the code. Changing an entry or the order is a protocol version bump.</summary>
        static readonly string[] Words =
        {
            "staff", "patient", "visitor", "room", "item", "mode", "def", "illness", "hap", "nrg", "xp", "hp", "dx", "goto", "kind", "at", "mood", "treated",
        };
        static readonly Dictionary<string, int> WordIx = BuildIx();
        static Dictionary<string, int> BuildIx() { var d = new Dictionary<string, int>(StringComparer.Ordinal); for (int i = 0; i < Words.Length; i++) d[Words[i]] = i + 1; return d; }

        /// <summary>Most texts one message may hold (a bad frame must not make the reader allocate without end).</summary>
        public const int MaxTable = 1 << 20;
        /// <summary>Longest list of properties of one entity.</summary>
        public const int MaxProps = 4096;

        // ---------------------------------------------------------------- varints

        public static void WriteVar(BinaryWriter w, uint v)
        {
            while (v >= 0x80) { w.Write((byte)(v | 0x80)); v >>= 7; }
            w.Write((byte)v);
        }

        public static uint ReadVar(BinaryReader r)
        {
            uint v = 0; int shift = 0;
            while (true)
            {
                byte b = r.ReadByte();
                if (shift == 28 && (b & 0xF0) != 0) throw new InvalidDataException("Bad varint");
                v |= (uint)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return v;
                shift += 7;
            }
        }

        public static uint Zig(int v) { return (uint)((v << 1) ^ (v >> 31)); }
        public static int UnZig(uint v) { return (int)(v >> 1) ^ -(int)(v & 1); }

        /// <summary>A NetId as the difference from the previous one in the list.</summary>
        public static void WriteId(BinaryWriter w, int id, ref int prev) { WriteVar(w, Zig(unchecked(id - prev))); prev = id; }
        public static int ReadId(BinaryReader r, ref int prev) { prev = unchecked(prev + UnZig(ReadVar(r))); return prev; }

        // ---------------------------------------------------------------- words and values

        public static void WriteWord(BinaryWriter w, string s)
        {
            int code;
            if (s != null && WordIx.TryGetValue(s, out code)) { w.Write((byte)code); return; }
            w.Write((byte)0); w.Write(s ?? "");
        }

        public static string ReadWord(BinaryReader r, Func<string> readText)
        {
            int code = r.ReadByte();
            if (code == 0) return readText();
            if (code > Words.Length) throw new InvalidDataException("Unknown word " + code);
            return Words[code - 1];
        }

        /// <summary>True and the number when s is exactly what a whole number between -2^29 and 2^29 prints as.</summary>
        static bool WholeNumber(string s, out int n)
        {
            n = 0;
            if (s == null || s.Length == 0 || s.Length > 10) return false;
            int i = 0; bool neg = false;
            if (s[0] == '-') { neg = true; i = 1; if (s.Length == 1) return false; }
            if (s[i] == '0' && (s.Length > i + 1 || neg)) return false;   // "007", "-0"
            long v = 0;
            for (; i < s.Length; i++)
            {
                char c = s[i];
                if (c < '0' || c > '9') return false;
                v = v * 10 + (c - '0');
            }
            if (v >= (1 << 29)) return false;
            n = (int)(neg ? -v : v);
            return true;
        }

        public static void WriteValue(BinaryWriter w, string v, Dictionary<string, int> table)
        {
            v = v ?? "";
            int n;
            if (WholeNumber(v, out n)) { WriteVar(w, Zig(n) * 2 + 1); return; }
            int ix;
            if (v.Length >= 2 && table.TryGetValue(v, out ix)) { WriteVar(w, (uint)ix * 2 + 2); return; }
            WriteVar(w, 0); w.Write(v);
            if (v.Length >= 2 && table.Count < MaxTable) table[v] = table.Count;
        }

        public static string ReadValue(BinaryReader r, Func<string> readText, List<string> table)
        {
            uint t = ReadVar(r);
            if (t == 0)
            {
                string s = readText();
                if (s.Length >= 2 && table.Count < MaxTable) table.Add(s);
                return s;
            }
            if ((t & 1) != 0) return UnZig((t - 1) / 2).ToString(CultureInfo.InvariantCulture);
            uint ix = (t - 2) / 2;
            if (ix >= table.Count) throw new InvalidDataException("Bad text reference " + ix);
            return table[(int)ix];
        }

        // ---------------------------------------------------------------- property lists

        public static void WriteProps(BinaryWriter w, Dictionary<string, string> props, Dictionary<string, int> table)
        {
            WriteVar(w, (uint)props.Count);
            foreach (var kv in props) { WriteWord(w, kv.Key); WriteValue(w, kv.Value, table); }
        }

        public static void ReadProps(BinaryReader r, Func<string> readText, List<string> table, Dictionary<string, string> into)
        {
            uint n = ReadVar(r);
            if (n > MaxProps) throw new InvalidDataException("Bad property count " + n);
            for (uint i = 0; i < n; i++) { string k = ReadWord(r, readText); into[k] = ReadValue(r, readText, table); }
        }

        public static int ReadCount(BinaryReader r, int max)
        {
            uint n = ReadVar(r);
            if (n > (uint)max) throw new InvalidDataException("Bad list length " + n);
            return (int)n;
        }
    }
}
