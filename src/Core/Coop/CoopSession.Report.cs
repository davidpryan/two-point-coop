using System;
using System.Collections.Generic;
using System.Linq;

namespace TwoPointCoop.Core.Coop
{
    // "Report a desync": one button asks every copy to write its own bundle (see DesyncReport) under the same report id.
    // Same shape as the ping marker: client -> host (id), host -> everybody (id, from, name); the host also raises it for itself.
    public sealed partial class CoopSession
    {
        /// <summary>A report was requested (by this copy or another). Arguments: report id, who asked. The listener writes this copy's bundle.</summary>
        public event Action<string, string> ReportRequested;
        readonly ChatLimiter _reportLimit = new ChatLimiter { Count = 2, Window = 10 };
        readonly List<string> _resyncReasons = new List<string>();
        List<string> _mismatchKeys = new List<string>();
        const int KeepReasons = 8;

        /// <summary>The last few resync lines this copy logged (newest last).</summary>
        public IList<string> RecentResyncReasons { get { return _resyncReasons.ToList(); } }
        /// <summary>Digest keys of the last mismatch this copy saw.</summary>
        public IList<string> LastMismatchKeys { get { return _mismatchKeys.ToList(); } }
        /// <summary>This copy's digest right now (null outside a level).</summary>
        public IDictionary<string, string> CurrentDigest() { try { return _bridge.Digest(); } catch (Exception) { return null; } }

        void NoteResync(string line)
        {
            if (line.IndexOf("resync", StringComparison.OrdinalIgnoreCase) < 0) return;
            _resyncReasons.Add(line);
            if (_resyncReasons.Count > KeepReasons) _resyncReasons.RemoveAt(0);
        }

        /// <summary>The report button: every copy (this one included) writes a bundle for <paramref name="id"/>. False when not connected.</summary>
        public bool SendReport(string id)
        {
            id = DesyncReport.CleanId(id);
            if (_disposed || id.Length == 0) return false;
            if (_role == Role.Host) { HostReport(0, _o.Name, id); return true; }
            if (State != ClientState.Active || _hostConn < 0) return false;
            Send(_hostConn, Wire.Report, new Dictionary<string, string> { { "id", id } });
            return true;
        }

        void HostReport(int from, string name, string id)
        {
            var data = Wire.Encode(Wire.Report, new Dictionary<string, string> { { "id", id }, { "f", Wire.S(from) }, { "n", name ?? "" } });
            foreach (var p in _peers) if (p.Active && !p.Dropped) _t.Send(p.Conn, data);
            RaiseReport(id, name);
        }

        void RaiseReport(string id, string name)
        {
            var h = ReportRequested;
            if (h != null) { try { h(id, name ?? ""); } catch (Exception) { } }
        }

        void HostOnReport(Peer p, Dictionary<string, string> v)
        {
            string id = DesyncReport.CleanId(Wire.Get(v, "id"));
            if (!p.Active || id.Length == 0 || !_reportLimit.Allow(p.Key, _now)) return;
            HostReport(p.Index, p.Name, id);
        }

        void ClientOnReport(Dictionary<string, string> v)
        {
            string id = DesyncReport.CleanId(Wire.Get(v, "id"));
            if (id.Length == 0) return;
            RaiseReport(id, Wire.Get(v, "n"));
        }
    }
}
