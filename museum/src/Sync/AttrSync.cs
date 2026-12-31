using System;
using System.Collections.Generic;
using System.IO;
using TPS.Game;
using Entity = Unity.Entities.Entity;
using EM = TPS.Core.Entities.EntityManager;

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
    /// Host: each host state (SessionOptions.HostStateHz, 4 per second; MuseumSystems.ReadExtra reads at most every 0.2 s) carries the attributes of the next few level objects in a
    /// round robin over every item and staff member (guests are left out: clients only show puppets of them). Key "attr" in
    /// HostState.Extra, base64 of: int count, then per object long hostId, int n, n x (long attributeId, float value), int flags
    /// (1 = ECExhibit buzz/thrill/prestige/views follow, 2 = ECFlammable fire state follows, 4 = ECWildlifeAnimal needs and
    /// breeding clocks follow; wildlife animals are in the round robin too; 8 = staff qualifications follow, see
    /// StaffExtras.WriteQuals: the host's XP, level and training flag, batch 26c).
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
                    else if (k == "attr_per_tick") { int n; if (int.TryParse(v, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out n) && n > 0 && n <= 64) _perTick = n; }
                }
            }
            catch (Exception ex) { CoopPlugin.Error("attr sync config", ex); }
        }

        static void Rebuild()
        {
            _ids.Clear();
            // Batch 28b: one pass over the level's entity directory instead of three (items, staff, characters); the ids are
            // sorted below, so the order they are found in does not matter. Same set as before: placed and carried items, staff,
            // and non-staff characters with ECWildlifeAnimal (guests and staff are not wildlife).
            try
            {
                var d = TPS.Core.Entities.ManagedEntityDirectory._lookupLevel;
                if (d != null)
                    foreach (var kv in d)
                    {
                        var me = kv.Value;
                        if (me == null) continue;
                        if (me.TryCast<GameItemInstance>() != null) { long id = GameIds.HostId(me); if (id != 0) _ids.Add(id); continue; }
                        var c = me.TryCast<CharacterInstance>();
                        if (c == null) continue;
                        if (c.TryCast<StaffInstance>() == null)
                        {
                            // wildlife (habitat, terrarium) animals: characters with ECWildlifeAnimal; guests are left out
                            ECWildlifeAnimal w;
                            try { if (!EM.TryGetComponentData<ECWildlifeAnimal>(c.Entity, out w)) continue; } catch (Exception) { continue; }
                        }
                        long cid = GameIds.HostId(c); if (cid != 0) _ids.Add(cid);
                    }
            }
            catch (Exception ex) { CoopPlugin.Error("scan entities", ex); }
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
                    int n = arr == null ? 0 : arr.Length;
                    ECExhibit ex; ECFlammable fl; ECWildlifeAnimal wa;
                    bool hasEx = EM.TryGetComponentData<ECExhibit>(e, out ex), hasFl = EM.TryGetComponentData<ECFlammable>(e, out fl);
                    bool hasWa = EM.TryGetComponentData<ECWildlifeAnimal>(e, out wa);
                    var st = GameIds.Staff(id);
                    var quals = st != null ? new Sys.W() : null;
                    bool hasQ = quals != null && StaffExtras.WriteQuals(quals, st);
                    if (n == 0 && !hasEx && !hasFl && !hasWa && !hasQ) continue;
                    body.L(id).I(n);
                    for (int i = 0; i < n; i++) body.L(arr[i].AttributeDefID).F(arr[i].Value);
                    body.I((hasEx ? 1 : 0) | (hasFl ? 2 : 0) | (hasWa ? 4 : 0) | (hasQ ? 8 : 0));
                    if (hasEx) WriteExhibit(body, ex);
                    if (hasFl) WriteFlammable(body, fl);
                    if (hasWa) WriteWildlife(body, wa);
                    if (hasQ) body.Raw(quals.ToArray());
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

        // ---- ECS components kept outside generic attributes (written by Burst jobs on every copy). Only the simulated fields are
        // sent: ids, theft flags and upgrade level come through player actions. TryGet/SetComponentData of both types are in the
        // game's own code [annot usages].

        static void WriteExhibit(Sys.W w, ECExhibit x)
        {
            w.F(x.BuzzRating).F(x.PotentialBuzzRating).F(x.BuzzMultiplier).F(x.PreviousBuzzRating).F(x.BuzzBaseRating)
             .F(x.ThrillRating).F(x.PotentialThrillRating).F(x.ThrillMultiplier).F(x.PreviousThrillRating).F(x.ThrillBaseRating)
             .F(x.Prestige).F(x.PredictedPrestige).F(x.PrestigeModifier).I(x.NumberOfViews);
        }

        static void ReadExhibit(Sys.R r, bool have, Entity e)
        {
            float[] f = new float[13];
            for (int i = 0; i < 13; i++) f[i] = r.F();
            int views = r.I();
            ECExhibit x;
            for (int i = 0; i < 13; i++) if (!Sys.Finite(f[i])) { Sys.Bad("exhibit stats of an object"); return; }   // batch 29a
            if (!have || !EM.TryGetComponentData<ECExhibit>(e, out x)) return;
            if (Math.Abs(x.BuzzRating - f[0]) <= Epsilon && Math.Abs(x.ThrillRating - f[5]) <= Epsilon && Math.Abs(x.Prestige - f[10]) <= Epsilon
                && Math.Abs(x.PotentialBuzzRating - f[1]) <= Epsilon && x.NumberOfViews == views) return;
            x.BuzzRating = f[0]; x.PotentialBuzzRating = f[1]; x.BuzzMultiplier = f[2]; x.PreviousBuzzRating = (int)f[3]; x.BuzzBaseRating = f[4];
            x.ThrillRating = f[5]; x.PotentialThrillRating = f[6]; x.ThrillMultiplier = f[7]; x.PreviousThrillRating = (int)f[8]; x.ThrillBaseRating = f[9];
            x.Prestige = f[10]; x.PredictedPrestige = f[11]; x.PrestigeModifier = f[12]; x.NumberOfViews = views;
            EM.SetComponentData<ECExhibit>(e, x);
        }

        static void WriteFlammable(Sys.W w, ECFlammable x)
        {
            w.B(x.IsBurning).B(x.Level.Disabled).F(x.Level.ChangeOverTime).F(x.Level._Value_k__BackingField).F(x.Level._LastValue_k__BackingField).F(x.PreviousValue);
        }

        static void ReadFlammable(Sys.R r, bool have, Entity e)
        {
            bool burning = r.B(), disabled = r.B();
            float cot = r.F(), val = r.F(), last = r.F(), prev = r.F();
            ECFlammable x;
            if (!Sys.Finite(cot) || !Sys.Finite(val) || !Sys.Finite(last) || !Sys.Finite(prev)) { Sys.Bad("fire state of an object"); return; }   // batch 29a
            if (!have || !EM.TryGetComponentData<ECFlammable>(e, out x)) return;
            if (x.IsBurning == burning && Math.Abs(x.Level._Value_k__BackingField - val) <= Epsilon) return;
            x.IsBurning = burning;
            var lv = x.Level;
            lv.Disabled = disabled; lv.ChangeOverTime = cot; lv._Value_k__BackingField = val; lv._LastValue_k__BackingField = last;
            x.Level = lv;
            x.PreviousValue = prev;
            EM.SetComponentData<ECFlammable>(e, x);
        }

        // ECWildlifeAnimal: the needs and breeding clocks the wildlife job runs on every copy. Entity links (mate, parents, exhibit),
        // sex and tuning stay as they are. The exhibit definition is sent so a client never writes onto a different animal that
        // happens to hold the id (animals bred on one copy only).
        static void WriteWildlife(Sys.W w, ECWildlifeAnimal x)
        {
            w.L(x.ExhibitDefinitionID.ID).F(x.Health).F(x.Food).F(x.Environment).F(x.DecorationEnvironment).B(x.IsBaby).F(x.BabyTime)
             .F(x.BreedingTime).I(x.NumberOfFailedBreedingAttempts).F(x.CarePoints).F(x.BiodiversityContribution);
        }

        static void ReadWildlife(Sys.R r, bool have, Entity e)
        {
            long def = r.L();
            float health = r.F(), food = r.F(), env = r.F(), deco = r.F();
            bool baby = r.B();
            float babyTime = r.F(), breed = r.F();
            int fails = r.I();
            float care = r.F(), bio = r.F();
            ECWildlifeAnimal x;
            foreach (float f in new[] { health, food, env, deco, babyTime, breed, care, bio })
                if (!Sys.Finite(f)) { Sys.Bad("animal needs of an object"); return; }   // batch 29a
            if (!have || !EM.TryGetComponentData<ECWildlifeAnimal>(e, out x) || x.ExhibitDefinitionID.ID != def) return;
            if (Math.Abs(x.Health - health) <= Epsilon && Math.Abs(x.Food - food) <= Epsilon && Math.Abs(x.Environment - env) <= Epsilon
                && x.IsBaby == baby && Math.Abs(x.BreedingTime - breed) <= Epsilon) return;
            x.Health = health; x.Food = food; x.Environment = env; x.DecorationEnvironment = deco; x.IsBaby = baby; x.BabyTime = babyTime;
            x.BreedingTime = breed; x.NumberOfFailedBreedingAttempts = fails; x.CarePoints = care; x.BiodiversityContribution = bio;
            EM.SetComponentData<ECWildlifeAnimal>(e, x);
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
                int count = r.Count(16, 4096, "attr objects");   // batch 29a: id, attribute count and flags per object
                for (int k = 0; k < count; k++)
                {
                    long id = r.L();
                    int n = r.Count(12, 1024, "attr values");
                    Entity e;
                    bool have = GameIds.TryEntity(id, out e);
                    for (int i = 0; i < n; i++)
                    {
                        long attr = r.L();
                        float val = r.F();
                        if (!have) continue;
                        if (!Sys.Finite(val)) { Sys.Bad("attribute " + attr + " of " + id + " = " + val); continue; }   // batch 29a
                        GenericAttributeValue cur;
                        if (!GenericAttributeLogic.TryGetValueByID(e, attr, out cur)) continue;
                        if (Math.Abs(cur.UnclampedValue - val) <= Epsilon) continue;
                        GenericAttributeLogic.TrySetValueByID(e, attr, ref val);
                    }
                    int flags = r.I();
                    if ((flags & 1) != 0) ReadExhibit(r, have, e);
                    if ((flags & 2) != 0) ReadFlammable(r, have, e);
                    if ((flags & 4) != 0) ReadWildlife(r, have, e);
                    if ((flags & 8) != 0) StaffExtras.ReadQuals(r, id);
                }
            }
            catch (Exception ex) { if (_errors++ < 5) CoopPlugin.Error("attr sync apply", ex); }
        }
    }
}
