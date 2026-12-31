using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>
    /// Lobby passwords without sending the password. The host sends each new connection a one-time challenge (MsgType
    /// Challenge); the joiner answers in its Hello with HMAC-SHA256(key = SHA-256("twopointcoop:" + password),
    /// challenge + "|" + its player key). A Hello seen on the wire is useless on any other connection (another challenge),
    /// and the password is never on the wire. Wrong answers are counted: after MaxFailures in Window seconds every answer is
    /// refused until the window has passed (slows guessing to a few tries a minute). Game-free.
    /// </summary>
    public static class SessionAuth
    {
        /// <summary>The join fact (Hello JoinFacts) that carries the answer.</summary>
        public const string ProofKey = "pw";
        public const int MaxFailures = 5;
        public const double Window = 60;

        public static string NewChallenge()
        {
            var b = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return Hex(b);
        }

        public static string Proof(string password, string challenge, string who)
        {
            byte[] key;
            using (var sha = SHA256.Create()) key = sha.ComputeHash(Encoding.UTF8.GetBytes("twopointcoop:" + (password ?? "")));
            using (var h = new HMACSHA256(key)) return Hex(h.ComputeHash(Encoding.UTF8.GetBytes((challenge ?? "") + "|" + (who ?? ""))));
        }

        /// <summary>Same text, in time that does not depend on where they differ.</summary>
        public static bool Same(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int d = 0;
            for (int i = 0; i < a.Length; i++) d |= a[i] ^ b[i];
            return d == 0;
        }

        static string Hex(byte[] b)
        {
            var sb = new StringBuilder(b.Length * 2);
            foreach (byte x in b) sb.Append(x.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    /// <summary>Counts wrong answers in a sliding window.</summary>
    public sealed class AuthFailures
    {
        readonly Queue<double> _at = new Queue<double>();
        public void Add(double now) { _at.Enqueue(now); }
        public bool Locked(double now)
        {
            while (_at.Count > 0 && now - _at.Peek() >= SessionAuth.Window) _at.Dequeue();
            return _at.Count >= SessionAuth.MaxFailures;
        }
    }

    /// <summary>Player names and keys as they come off the wire: printable, no rich-text tags, bounded.</summary>
    public static class PlayerNames
    {
        public const int MaxLength = 32, MaxKeyLength = 128;
        public static string Clean(string s, int max = MaxLength)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder();
            foreach (char c in s) { if (c >= ' ' && c != '\u007f' && c != '<' && c != '>' && !char.IsSurrogate(c)) sb.Append(c); if (sb.Length >= max) break; }
            return sb.ToString().Trim();
        }

        /// <summary>A coordinate from the wire: finite and within a million, else 0.</summary>
        public static float Coord(float f) { return float.IsNaN(f) || float.IsInfinity(f) || Math.Abs(f) > 1e6f ? 0f : f; }
    }
}
