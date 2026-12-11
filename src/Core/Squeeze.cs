using System;
using System.IO;
using System.IO.Compression;

namespace TwoPointCoop.Core
{
    /// <summary>
    /// Deflate for the join snapshot (the game's level save is JSON text of 5-15 MB in a late-game hospital, which streams to a
    /// joiner over a home upload). Game-free; System.IO.Compression is in Mono's System.dll, the game's too (no new reference).
    /// The host packs once per join, the client unpacks once after the last chunk. A save that does not get smaller (it was
    /// already compressed) goes raw: Pack returns null then.
    /// </summary>
    public static class Squeeze
    {
        /// <summary>The largest save a peer will inflate: a bad length in a Welcome-time message must not make a joiner allocate gigabytes.</summary>
        public const long MaxRaw = 512L * 1024 * 1024;
        /// <summary>A save is only sent packed when it is at least this much smaller (the joiner's unpack time is not worth a few percent).</summary>
        public const double MinGain = 0.9;

        /// <summary>Hello join facts key: "z=1" = this copy can inflate a deflated save (Works() passed). A host only packs for a joiner that says so.</summary>
        public const string FactKey = "z";

        static int _works;   // 0 = not tried, 1 = works, -1 = broken

        /// <summary>True when DeflateStream works in this runtime. Mono's DeflateStream is a P/Invoke into the native MonoPosixHelper library
        /// (CreateZStream); a Unity player that ships without it throws DllNotFoundException (or a TypeInitializationException) on first use.
        /// Tried once (pack and unpack of a small buffer), cached; never throws.</summary>
        public static bool Works()
        {
            if (_works == 0)
            {
                try
                {
                    var probe = new byte[8192];
                    for (int i = 0; i < probe.Length; i++) probe[i] = (byte)("{\"coop\":1}"[i % 10]);
                    byte[] z = Pack(probe), back = Unpack(z, probe.Length);
                    bool same = back.Length == probe.Length;
                    for (int i = 0; same && i < probe.Length; i++) same = back[i] == probe[i];
                    _works = same ? 1 : -1;
                }
                catch (Exception) { _works = -1; }
            }
            return _works > 0;
        }

        /// <summary>Tests: pretend DeflateStream is (un)available in this runtime (null = probe again).</summary>
        internal static void ForceWorks(bool? works) { _works = works == null ? 0 : works.Value ? 1 : -1; }

        /// <summary>How many whole saves were packed in this process (tests: one pack per snapshot, however many joiners share it).</summary>
        public static int Packs;

        public static byte[] Pack(byte[] raw)
        {
            if (raw == null) return null;
            System.Threading.Interlocked.Increment(ref Packs);
            var ms = new MemoryStream(raw.Length / 3 + 1024);
            using (var z = new DeflateStream(ms, CompressionMode.Compress, true)) z.Write(raw, 0, raw.Length);
            return ms.ToArray();
        }

        /// <summary>The packed form when it is worth sending (smaller than MinGain of raw), else null.</summary>
        public static byte[] PackIfSmaller(byte[] raw)
        {
            if (raw == null || raw.Length < 4096) return null;
            // a probe of the first 256 KB tells an already-compressed save in a few milliseconds, before packing all of it
            int probe = Math.Min(raw.Length, 256 * 1024);
            var pm = new MemoryStream(probe / 2 + 1024);
            using (var z = new DeflateStream(pm, CompressionMode.Compress, true)) z.Write(raw, 0, probe);
            if (pm.Length > probe * MinGain) return null;
            byte[] packed = Pack(raw);
            return packed.Length < raw.Length * MinGain ? packed : null;
        }

        /// <summary>The original bytes; throws InvalidDataException when the data does not inflate to exactly rawLength bytes.</summary>
        public static byte[] Unpack(byte[] packed, long rawLength)
        {
            if (packed == null) throw new InvalidDataException("No packed data");
            if (rawLength < 0 || rawLength > MaxRaw) throw new InvalidDataException("Bad unpacked size " + rawLength);
            var result = new byte[rawLength];
            using (var z = new DeflateStream(new MemoryStream(packed, false), CompressionMode.Decompress))
            {
                int at = 0;
                while (at < result.Length)
                {
                    int n = z.Read(result, at, result.Length - at);
                    if (n <= 0) throw new InvalidDataException("Packed data ends after " + at + " of " + rawLength + " bytes");
                    at += n;
                }
                if (z.ReadByte() >= 0) throw new InvalidDataException("Packed data is longer than " + rawLength + " bytes");
            }
            return result;
        }
    }
}
