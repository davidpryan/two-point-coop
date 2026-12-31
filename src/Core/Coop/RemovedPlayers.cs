using System;
using System.Collections.Generic;
using System.IO;

namespace TwoPointCoop.Core.Coop
{
    /// <summary>Someone the host removed, kept until the host allows them back or stops hosting.</summary>
    public sealed class RemovedPlayer
    {
        public int Id;
        public string Name = "";
        internal string Verified = "", Key = "", Install = "", Run = "";
    }

    /// <summary>The host's list of removed players. A joiner is recognised by any of: the account the network vouches for (Steam), the
    /// player key it sends (Steam id), the random id of its mod installation, the id of its running game. Over TCP all of these are
    /// the joiner's own word, so a changed mod can get round it (docs/SECURITY.md: use a password then). The address is not used: players
    /// in one house, or behind one provider, share it. The name counts only for a joiner that sends no id at all.</summary>
    public sealed class RemovedPlayers
    {
        readonly List<RemovedPlayer> _list = new List<RemovedPlayer>();
        int _next;

        public IList<RemovedPlayer> All { get { return _list.AsReadOnly(); } }

        public RemovedPlayer Add(string name, string verified, string key, string install, string run)
        {
            var r = new RemovedPlayer { Id = ++_next, Name = name ?? "", Verified = verified ?? "", Key = key ?? "", Install = install ?? "", Run = run ?? "" };
            _list.Add(r);
            return r;
        }

        /// <summary>The entry this joiner matches, or null.</summary>
        public RemovedPlayer Find(string name, string verified, string key, string install, string run)
        {
            bool noId = string.IsNullOrEmpty(verified) && string.IsNullOrEmpty(key) && string.IsNullOrEmpty(install) && string.IsNullOrEmpty(run);
            foreach (var r in _list)
            {
                if (Same(r.Verified, verified) || Same(r.Install, install) || Same(r.Run, run)) return r;
                // the key is only the joiner's word: where the network named both accounts, that decides (someone who used another
                // player's key must not get that player shut out)
                if (Same(r.Key, key) && (string.IsNullOrEmpty(r.Verified) || string.IsNullOrEmpty(verified))) return r;
                if (noId && Same(r.Name, name)) return r;
            }
            return null;
        }

        public bool Allow(int id) { return _list.RemoveAll(r => r.Id == id) > 0; }

        static bool Same(string a, string b) { return !string.IsNullOrEmpty(a) && a == b; }
    }

    /// <summary>A random id of this installation of the mod (not of the computer or the person), kept in a small file next to the mod, so
    /// a host that removed this player still knows them after a restart of the game. Sent to the host at join, never to other players.</summary>
    public static class InstallId
    {
        public const int Length = 32;

        public static bool Valid(string s)
        {
            if (s == null || s.Length != Length) return false;
            foreach (char c in s) if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            return true;
        }

        /// <summary>The id in the file, made (and written) when there is none. "" when it cannot be kept.</summary>
        public static string LoadOrCreate(string path)
        {
            try
            {
                // the second word ties the id to this computer and folder: a mod folder copied to a friend gets its own id
                string place = StateHash.Hash(Environment.MachineName + "|" + Path.GetFullPath(path).ToLowerInvariant());
                if (File.Exists(path))
                {
                    var old = File.ReadAllText(path).Trim().Split(' ');
                    if (old.Length == 2 && Valid(old[0]) && old[1] == place) return old[0];
                }
                string id = Guid.NewGuid().ToString("N");
                File.WriteAllText(path, id + " " + place);
                return id;
            }
            catch (Exception) { return ""; }
        }
    }
}
