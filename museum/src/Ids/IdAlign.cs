extern alias unitycore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using TPS.Core.Entities;
using TPS.Game;

namespace TpmCoop
{
    /// <summary>Live 2026-12-15 (run S): after every load of the host's save, the client held ~1046 objects (567 GameItemInstance,
    /// 412 ProceduralConnectionPoint, 16 RoomInstance, 16 FloorAreaPlotInstance, 22 InteractionInstance, 14 InteractionLocator)
    /// in ids from the host's counter up. The game gives these objects fresh ids from the save's counter when a level loads, so
    /// the client's ids for them are not the host's: host actions on museum items, rooms and plots that were there before the
    /// join found nothing ("no such plot"), and the host's next ids were already taken on the client ("host counter N is taken
    /// here by a GameItemInstance").
    ///
    /// Two parts:
    /// * Host, when the snapshot's save data is made: the host's counter jumps past the range the joiner's load will number
    ///   (save counter + every level object + a margin), so the host never hands out an id the joiner's reload took.
    /// * The snapshot carries a table of the host's items, rooms and plots (kind, definition, place -> host id). Once the level is
    ///   up, the client builds the same keys and maps every object whose id differs (GameIds.Map), so host ids find them.</summary>
    public static class IdAlign
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        const int Margin = 256;

        // ---- host

        /// <summary>Host, right after LevelSaveDataCreator.CreateSaveData: the table for the snapshot, and the counter jump.
        /// Returns the table bytes; saveNext is the counter the save carries.</summary>
        public static byte[] HostCapture(out long saveNext)
        {
            saveNext = GameIds.Next;
            byte[] table = null;
            try { table = Write(Keys()); }
            catch (Exception ex) { CoopPlugin.Say("[coop] ids: the id table failed: " + ex.Message); }
            try
            {
                int total = 0;
                var d = ManagedEntityDirectory._lookupLevel;
                if (d != null) total = d.Count;
                long target = saveNext + total + Margin;
                if (GameIds.Next < target)
                {
                    GameIds.Next = target;
                    CoopPlugin.Say("[coop] ids: host counter moved from " + saveNext + " to " + target + " (past the ids a joiner's load gives " + total + " level objects)");
                }
            }
            catch (Exception ex) { CoopPlugin.Say("[coop] ids: moving the host counter failed: " + ex.Message); }
            return table;
        }

        // ---- client

        /// <summary>Client, once the host's level is up (after GameIds.Reset): map every item, room and plot whose id differs.</summary>
        public static void ClientApply(byte[] table)
        {
            if (table == null || table.Length == 0) { CoopPlugin.Say("[coop] ids: the host sent no id table"); return; }
            Dictionary<string, List<long>> host;
            try { host = Read(table); }
            catch (Exception ex) { CoopPlugin.Say("[coop] ids: unreadable id table: " + ex.Message); return; }
            var mine = Keys();
            int hostN = 0, same = 0, mapped = 0, missing = 0, extra = 0;
            var samples = new List<string>();
            foreach (var kv in host)
            {
                var h = kv.Value; h.Sort(); hostN += h.Count;
                List<long> l;
                if (!mine.TryGetValue(kv.Key, out l)) { missing += h.Count; if (samples.Count < 8) samples.Add("missing " + Named(kv.Key) + " x" + h.Count + " (host " + h[0] + ")"); continue; }
                l.Sort();
                int n = Math.Min(h.Count, l.Count);
                for (int i = 0; i < n; i++)
                {
                    if (h[i] == l[i]) { same++; continue; }
                    GameIds.Map(h[i], l[i], false); mapped++;
                }
                if (h.Count > n) { missing += h.Count - n; if (samples.Count < 8) samples.Add("short " + Named(kv.Key) + " " + l.Count + "/" + h.Count); }
                if (l.Count > n) extra += l.Count - n;
            }
            foreach (var kv in mine) if (!host.ContainsKey(kv.Key)) { extra += kv.Value.Count; if (samples.Count < 10) samples.Add("extra " + Named(kv.Key)); }
            // run T: once the client's reload brought up its OWN museum (same level id, 30 rooms and 1276 items against the host's 24
            // and 933): nothing matched. That is not the host's save: ask for it again as soon as this load is declared done.
            if (hostN >= 50 && same + mapped < hostN / 4)
            {
                CoopPlugin.Say("[coop] ids: only " + (same + mapped) + " of the host's " + hostN + " objects are here: this is not the host's museum; asking for the host's save again");
                _askAgain = true;
                if (!_tick) { _tick = true; Sys.OnTick(AskTick); }
            }
            CoopPlugin.Say("[coop] ids: aligned with the host's table: " + hostN + " host objects, " + same + " same id, " + mapped + " mapped, "
                + missing + " not found here, " + extra + " only here" + (samples.Count > 0 ? " (" + string.Join("; ", samples.ToArray()) + ")" : ""));
        }

        static bool _askAgain, _tick;

        static void AskTick()
        {
            if (!_askAgain) return;
            var s = Runner.Session;
            if (s == null) { _askAgain = false; return; }
            if (!s.InStep) return;
            _askAgain = false;
            s.RequestResync("the reload brought up a museum that is not the host's");
        }

        /// <summary>A key with the definition's name, for logs.</summary>
        static string Named(string key)
        {
            try
            {
                var parts = key.Split('|');
                if (parts.Length < 2) return key;
                long def; if (!long.TryParse(parts[1], NumberStyles.Integer, Inv, out def)) return key;
                string name = null;
                if (parts[0] == "i") { var d = BuildNet.Def<GameItemDefinition>(def); if (d != null) name = d.name; }
                return name != null ? key + " " + name : key;
            }
            catch (Exception) { return key; }
        }

        // ---- keys: kind | definition | place (positions in tenths, grid bounds as they are)

        static Dictionary<string, List<long>> Keys()
        {
            var res = new Dictionary<string, List<long>>(StringComparer.Ordinal);
            foreach (var it in GameIds.All<GameItemInstance>())
            {
                if (it == null) continue;
                string k = null;
                try
                {
                    var p = it.WorldPosition;
                    k = "i|" + GameIds.DefId(it.Definition).ToString(Inv) + "|" + T(p.x) + "," + T(p.y) + "," + T(p.z) + "|" + (((int)Math.Round(it.LocalRotation) % 360 + 360) % 360).ToString(Inv);
                }
                catch (Exception) { }
                Add(res, k, it);
            }
            foreach (var r in GameIds.All<RoomInstance>())
            {
                if (r == null) continue;
                string k = null;
                try { var fa = r.FloorArea; if (fa != null) k = "r|" + GameIds.DefId(r.Definition).ToString(Inv) + "|" + B(fa); } catch (Exception) { }
                Add(res, k, r);
            }
            foreach (var pl in GameIds.All<FloorAreaPlotInstance>())
            {
                if (pl == null) continue;
                string k = null;
                try { k = "p|" + GameIds.DefId(pl.Definition).ToString(Inv) + "|" + B(pl); } catch (Exception) { }
                Add(res, k, pl);
            }
            return res;
        }

        static void Add(Dictionary<string, List<long>> d, string k, ManagedEntity e)
        {
            if (k == null) return;
            long id = GameIds.Id(e);
            if (id == 0 || id >= GameIds.ClientLocalBase) return;   // client-only objects have no host twin
            List<long> l;
            if (!d.TryGetValue(k, out l)) d[k] = l = new List<long>();
            l.Add(id);
        }

        static string T(float v) { return ((long)Math.Round(v * 10f)).ToString(Inv); }

        static string B(FloorAreaInstance fa)
        {
            var b = fa.WorldBounds;
            return b.Min.X.ToString(Inv) + "," + b.Min.Y.ToString(Inv) + ":" + b.Max.X.ToString(Inv) + "," + b.Max.Y.ToString(Inv);
        }

        // ---- wire: count, then (key, n, ids...)

        static byte[] Write(Dictionary<string, List<long>> d)
        {
            var ms = new MemoryStream(); var w = new BinaryWriter(ms);
            w.Write(d.Count);
            foreach (var kv in d) { w.Write(kv.Key); w.Write(kv.Value.Count); foreach (var id in kv.Value) w.Write(id); }
            w.Flush(); return ms.ToArray();
        }

        static Dictionary<string, List<long>> Read(byte[] b)
        {
            var r = new BinaryReader(new MemoryStream(b));
            var d = new Dictionary<string, List<long>>(StringComparer.Ordinal);
            for (int n = r.ReadInt32(); n > 0; n--)
            {
                string k = r.ReadString(); int c = r.ReadInt32();
                // batch 29a: a count past what is left must not size the list (the caller's catch logs the refusal)
                long left = r.BaseStream.Length - r.BaseStream.Position;
                if (c < 0 || (long)c * 8 > left) throw new Sys.BadData("id table " + k + ": count " + c + " with " + left + " byte(s) left");
                var l = new List<long>(c); for (int i = 0; i < c; i++) l.Add(r.ReadInt64());
                d[k] = l;
            }
            return d;
        }
    }
}
