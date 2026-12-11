using System;
using System.IO;
using System.Text;

namespace TpcCoop
{
    /// <summary>The game's random generator state, read and set as bytes. The game side wraps UnityEngine.Random.state
    /// (and any other global generator the game turns out to use).</summary>
    public interface IRandomState
    {
        byte[] Capture();
        void Set(byte[] state);
    }

    /// <summary>Seeded replay for host-only generation (Museum's HostOnly, game-free). Host: the prefix of a generator
    /// captures the random state and the id counter before the outermost call, the game runs it, and the postfix emits
    /// domain/subject with that record and the domain's own fields. Client: its own call is skipped
    /// (<see cref="CampusBridge.BlockLocalGeneration"/>); the decision handler sets the host's random state, pins the id
    /// counter, calls the same generator (the bridge is Applying, so it runs) and gives the client its own state back.
    /// Same state and same inputs give the same result [guess until checked in Campus].
    ///
    /// Record: int n, n bytes random state (n = 0: none), long host id counter (-1: none), then the domain's fields.
    /// Use: Pre in a Harmony prefix (false = skip), End in a finalizer (always), Post in a postfix.</summary>
    public sealed class HostOnly
    {
        readonly CampusBridge _bridge;
        int _depth, _errors;

        public HostOnly(CampusBridge bridge) { _bridge = bridge; }

        /// <summary>Null until the game side found a generator to wrap: records then carry no state (outcomes still replay).</summary>
        public IRandomState Random;

        public struct St { public bool Counted, Emit; public byte[] Record; }

        public int Depth { get { return _depth; } }

        bool HostLive { get { return _bridge.Role == CampusRole.Host && _bridge.DecisionSink != null; } }

        /// <summary>Prefix body. False = skip the call (a client's own generation).</summary>
        public bool Pre(out St st)
        {
            st = default(St);
            if (_bridge.BlockLocalGeneration) return false;
            if (!HostLive) return true;
            st.Counted = true;
            if (_depth++ == 0) { st.Emit = true; st.Record = Head(); }
            return true;
        }

        /// <summary>Finalizer body: ends what <see cref="Pre"/> counted (runs when the generator throws too).</summary>
        public void End(St st) { if (st.Counted && _depth > 0) _depth--; }

        public void ResetDepth() { _depth = 0; }

        /// <summary>Postfix body: emits the record followed by <paramref name="extra"/> (the domain's own fields).</summary>
        public void Post(St st, string domain, string subject, byte[] extra = null)
        {
            if (!st.Counted || !st.Emit || st.Record == null) return;
            byte[] tail = extra ?? new byte[0];
            var all = new byte[st.Record.Length + tail.Length];
            Buffer.BlockCopy(st.Record, 0, all, 0, st.Record.Length);
            Buffer.BlockCopy(tail, 0, all, st.Record.Length, tail.Length);
            _bridge.Emit(domain, subject, all);
        }

        byte[] Head()
        {
            byte[] seed = Capture();
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write(seed.Length); w.Write(seed);
                w.Write(_bridge.Ids.HostNextOrNone());
                w.Flush();
                return ms.ToArray();
            }
        }

        byte[] Capture()
        {
            var r = Random;
            if (r == null) return new byte[0];
            try { return r.Capture() ?? new byte[0]; }
            catch (Exception ex) { if (_errors++ < 3) CampusLog.Error("read random state", ex); return new byte[0]; }
        }

        void Set(byte[] s)
        {
            var r = Random;
            if (r == null || s == null || s.Length == 0) return;
            try { r.Set(s); }
            catch (Exception ex) { if (_errors++ < 3) CampusLog.Error("set random state", ex); }
        }

        /// <summary>Client: run <paramref name="call"/> under the host's random state and id counter. The reader is positioned
        /// after the record head, at the domain's own fields.</summary>
        public void Replay(byte[] payload, Action<BinaryReader> call)
        {
            using (var r = new BinaryReader(new MemoryStream(payload ?? new byte[0]), Encoding.UTF8))
            {
                int n = r.ReadInt32();
                if (n < 0 || n > r.BaseStream.Length - r.BaseStream.Position - 8) throw new InvalidDataException("bad seed length " + n);
                byte[] host = r.ReadBytes(n);
                long nid = r.ReadInt64();
                byte[] mine = n > 0 ? Capture() : null;
                if (n > 0) Set(host);
                try { using (_bridge.Ids.Pin(nid)) call(r); }
                finally { if (mine != null) Set(mine); }
            }
        }

        /// <summary>Registers a decision domain whose handler is a seeded replay.</summary>
        public void On(string domain, Action<string, BinaryReader> call)
        {
            _bridge.Table.OnDecision(domain, (subject, occ, payload) => Replay(payload, r => call(subject, r)));
        }
    }
}
