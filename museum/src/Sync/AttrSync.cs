using System;
using System.Collections.Generic;
using System.IO;
using TPS.Game;
using Entity = Unity.Entities.Entity;

namespace TpmCoop
{
    /// <summary>Slow host stream of generic attribute values, against drift from simulation the mod cannot reach.
    ///
    /// Item condition, exhibit buzz and knowledge, staff needs and similar stats are generic attributes (the EDBGenericAttribute
    /// buffer on the entity), and most of their changes happen in Burst jobs that run on every copy with different inputs (clients
    /// show guest puppets, so guest-driven changes never happen there). The managed API reads and writes them without generics:
    /// <c>GenericAttributeLogic.CreateSaveData(Entity)</c> (every attribute: id, value, ...) and
    /// <c>GenericAttributeLogic.TrySetValueByID(Entity, long, ref float)</c> [IL signatures, build 12.1.249096].
    ///
    /// Host: each host state (SessionOptions.HostStateHz, 4 per second) carries the attributes of the next few level objects in a
    /// round robin over every item and staff member (guests are left out: clients only show puppets of them). Key "attr" in
    /// HostState.Extra, base64 of: int count, then per object long hostId, int n, n x (long attributeId, float value).
    /// Client: each value that differs from the local one is set. A full cycle over 400 objects takes about 12 seconds.
    ///
    /// coop.cfg: attr_sync=1 (0 = off), attr_per_tick=8.</summary>
    public static class AttrSync
    {
        public const string Key = "attr";
        const double RebuildSeconds = 10;
        const float Epsilon = 0.0001f;

        static bool _cfgRead, _on = true;
        static int _perTick = 8;
        static readonly List<long> _ids = new List<long>();
        static int _cursor;
        static float _rebuiltAt = -1000f;
        static int _errors;

        static void Cfg()
        {
            if (_cfgRead) return;
            _cfgRead = true;
            try
            {
                var c = CoopCfg.Current;
                if (c == null || string.IsNullOrEmpty(c.Path) || !File.Exists(c.Path)) return;
                foreach (var raw in File.ReadAllLines(c.Path))
                {
                    var line = raw.Trim();
                    int h = line.IndexOf('#'); if (h >= 0) line = line.Substring(0, h).Trim();
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant(), v = line.Substring(eq + 1).Trim();
                    if (k == "attr_sync") _on = v != "0";
                    else if (k == "attr_per_tick") { int n; if (int.TryParse(v, out n) && n > 0 && n <= 64) _perTick = n; }
                }
            }
            catch (Exception ex) { CoopPlugin.Error("attr sync config", ex); }
        }

        static void Rebuild()
        {
            _ids.Clear();
            foreach (var it in GameIds.All<GameItemInstance>()) { long id = GameIds.HostId(it); if (id != 0) _ids.Add(id); }
            foreach (var s in GameIds.All<StaffInstance>()) { long id = GameIds.HostId(s); if (id != 0) _ids.Add(id); }
            _ids.Sort();
            if (_cursor >= _ids.Count) _cursor = 0;
            _rebuiltAt = Sys.Now;
        }

        /// <summary>Host: the next chunk, or null.</summary>
        public static string Read()
        {
            Cfg();
            if (!_on || !Runner.IsHost) return null;
            try
            {
                if (Sys.Now - _rebuiltAt > RebuildSeconds || _ids.Count == 0) Rebuild();
                if (_ids.Count == 0) return null;
                var body = new Sys.W();
                int count = 0, tried = 0;
                while (count < _perTick && tried < _ids.Count)
                {
                    tried++;
                    long id = _ids[_cursor];
                    _cursor = (_cursor + 1) % _ids.Count;
                    Entity e;
                    if (!GameIds.TryEntity(id, out e)) continue;
                    var arr = GenericAttributeLogic.CreateSaveData(e);
                    if (arr == null || arr.Length == 0) continue;
                    body.L(id).I(arr.Length);
                    for (int i = 0; i < arr.Length; i++) body.L(arr[i].AttributeDefID).F(arr[i].Value);
                    count++;
                }
                if (count == 0) return null;
                var head = new Sys.W().I(count).ToArray();
                var b = body.ToArray();
                var all = new byte[head.Length + b.Length];
                Buffer.BlockCopy(head, 0, all, 0, head.Length);
                Buffer.BlockCopy(b, 0, all, head.Length, b.Length);
                return Convert.ToBase64String(all);
            }
            catch (Exception ex) { if (_errors++ < 5) CoopPlugin.Error("attr sync read", ex); return null; }
        }

        /// <summary>Client: set every value that differs.</summary>
        public static void Apply(string v)
        {
            Cfg();
            if (!_on || !Runner.IsClient || string.IsNullOrEmpty(v)) return;
            var b = MuseumBridge.Instance;
            if (b == null || !b.InLevel) return;
            try
            {
                var r = new Sys.R(Convert.FromBase64String(v));
                int count = r.I();
                for (int k = 0; k < count; k++)
                {
                    long id = r.L();
                    int n = r.I();
                    Entity e;
                    bool have = GameIds.TryEntity(id, out e);
                    for (int i = 0; i < n; i++)
                    {
                        long attr = r.L();
                        float val = r.F();
                        if (!have) continue;
                        GenericAttributeValue cur;
                        if (!GenericAttributeLogic.TryGetValueByID(e, attr, out cur)) continue;
                        if (Math.Abs(cur.UnclampedValue - val) <= Epsilon) continue;
                        GenericAttributeLogic.TrySetValueByID(e, attr, ref val);
                    }
                }
            }
            catch (Exception ex) { if (_errors++ < 5) CoopPlugin.Error("attr sync apply", ex); }
        }
    }
}
