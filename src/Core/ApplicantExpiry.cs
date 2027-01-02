using System;
using System.Collections.Generic;

namespace TwoPointCoop.Core
{
    /// <summary>
    /// Host: job applicants the game itself dropped from a pool a moment ago (JobApplicantPool.Update removes Applicants[0] every
    /// TimeUntilRemoveApplicant of game time while the host's hire menu is closed). A client hires or rejects by the host's key
    /// (Applicants[0] in the bot, usually the oldest in a player's menu too: exactly the one the timer drops next), and its request
    /// can cross the host's "applicant.remove" on the wire. Sweep 61 (S61-1, PC run 379, speed 4): the host dropped h1.13 while the
    /// client's hire of it was on the way and refused "unknown applicant h1.13". The host now honours a request for an applicant it
    /// dropped within <see cref="Window"/> real seconds; the client still has that applicant (pool, or its recently-removed list after
    /// the host's removal, or the hire's applicant data). Game-free.
    /// </summary>
    public sealed class ApplicantExpiry<T> where T : class
    {
        /// <summary>Real seconds a dropped applicant can still be hired (a slow link's round trip plus a frame or two).</summary>
        public double Window = 10;
        /// <summary>At most this many are kept (oldest forgotten first).</summary>
        public int Max = 32;

        struct Entry { public string Key; public T Obj; public double At; }
        readonly List<Entry> _list = new List<Entry>();

        public int Count { get { return _list.Count; } }

        /// <summary>The game dropped <paramref name="obj"/> (host key <paramref name="key"/>) at real time <paramref name="now"/>.</summary>
        public void Note(string key, T obj, double now)
        {
            if (string.IsNullOrEmpty(key) || obj == null) return;
            Forget(key);
            _list.Add(new Entry { Key = key, Obj = obj, At = now });
            while (_list.Count > Math.Max(1, Max)) _list.RemoveAt(0);
        }

        /// <summary>The dropped applicant under <paramref name="key"/> if it went at most <see cref="Window"/> s before
        /// <paramref name="now"/>; removed from the list either way (one hire or reject per applicant). Null when unknown or too old.</summary>
        public T Take(string key, double now)
        {
            Prune(now);
            if (string.IsNullOrEmpty(key)) return null;
            for (int i = 0; i < _list.Count; i++)
                if (string.Equals(_list[i].Key, key, StringComparison.Ordinal)) { T o = _list[i].Obj; _list.RemoveAt(i); return o; }
            return null;
        }

        /// <summary>True when <paramref name="key"/> was dropped within the window (does not take it).</summary>
        public bool Has(string key, double now)
        {
            Prune(now);
            foreach (Entry e in _list) if (string.Equals(e.Key, key, StringComparison.Ordinal)) return true;
            return false;
        }

        public void Forget(string key) { _list.RemoveAll(e => string.Equals(e.Key, key, StringComparison.Ordinal)); }

        /// <summary>New level, rejoin, resync: nothing from before stays hireable.</summary>
        public void Clear() { _list.Clear(); }

        void Prune(double now) { _list.RemoveAll(e => now - e.At > Window || now < e.At); }
    }
}
