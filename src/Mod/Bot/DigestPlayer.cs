using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TH20;
using TwoPointCoop.Core;
using TwoPointCoop.Mod.Bridge;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>Bot text keys for player-set state that no session digest key covers (sweep 12): a replay of these actions that failed
    /// or never arrived left the copies different with nothing to notice it. Compared by coop-features after each section; never part
    /// of the resync digest.
    ///   names     NetId:user-given name of every renamed character and room ("r" prefix for rooms)
    ///   training  staff NetId:rank/qualification[~ while training],... (rank, promotion, training)
    ///   marketing item NetId:campaign/months (active campaigns)
    ///   policy    the HospitalPolicy values</summary>
    static class DigestPlayer
    {
        public static bool TryGet(string key, out string text)
        {
            text = null;
            var l = Game.Level; var b = GameBridge.Instance;
            if (l == null || b == null) return false;
            switch (key.ToLowerInvariant())
            {
                case "names": text = Names(l, b); return true;
                case "training": text = Training(l, b); return true;
                case "marketing": text = Marketing(l, b); return true;
                case "policy": text = Policy(l); return true;
                case "prices": text = Prices(); return true;
            }
            return false;
        }

        static string Names(Level l, GameBridge b)
        {
            var pairs = new List<KeyValuePair<int, string>>();
            foreach (Character c in l.CharacterManager.AllCharacters)
            {
                string n = c == null ? null : c.GetUserSpecifiedName();
                if (!string.IsNullOrEmpty(n)) pairs.Add(new KeyValuePair<int, string>(b.Ids.IdOf(c), n));
            }
            string chars = RollDigest.Line(pairs);
            pairs.Clear();
            foreach (Room r in l.WorldState.AllRooms)
            {
                string n = r == null ? null : r.GetUserSpecifiedName();
                if (!string.IsNullOrEmpty(n)) pairs.Add(new KeyValuePair<int, string>(b.Ids.IdOf(r), n));
            }
            return chars + "|r" + RollDigest.Line(pairs);
        }

        static string Training(Level l, GameBridge b)
        {
            var pairs = new List<KeyValuePair<int, string>>();
            foreach (Staff s in l.CharacterManager.StaffMembers)
            {
                if (s == null) continue;
                var q = s.Qualifications.Where(x => x != null && x.Definition != null)
                    .Select(x => Defs.Name(x.Definition) + (x.FractionComplete >= 1f ? "" : "~"))   // "~" in training: the progress itself runs per copy
                    .OrderBy(x => x, StringComparer.Ordinal);
                pairs.Add(new KeyValuePair<int, string>(b.Ids.IdOf(s), s.Rank.ToString(CultureInfo.InvariantCulture) + "/" + string.Join(",", q.ToArray())));
            }
            return RollDigest.Line(pairs);
        }

        static string Marketing(Level l, GameBridge b)
        {
            var pairs = new List<KeyValuePair<int, string>>();
            foreach (Room r in l.WorldState.AllRooms)
            {
                if (r == null || r.FloorPlan == null) continue;
                foreach (RoomItem it in r.FloorPlan.Items)
                {
                    var mc = it == null ? null : it.GetComponent<MarketingCampaignComponent>();
                    if (mc == null || mc.ActiveCampaign == null) continue;
                    pairs.Add(new KeyValuePair<int, string>(b.Ids.IdOf(it), Defs.Name(mc.ActiveCampaign) + "/" + mc.DurationInMonths.ToString(CultureInfo.InvariantCulture)));
                }
            }
            return RollDigest.Line(pairs);
        }

        /// <summary>"prices": every price modifier set (PriceModifiers._modifiers), "Name=value" sorted. Prices are optimistic on the
        /// requester, so compare after the host's answer (a barrier).</summary>
        static string Prices()
        {
            var fm = Game.FinanceManager; if (fm == null || fm.PriceModifiers == null) return "";
            var dict = HarmonyLib.AccessTools.Field(typeof(PriceModifiers), "_modifiers").GetValue(fm.PriceModifiers) as System.Collections.IDictionary;
            if (dict == null) return "?";
            var parts = new List<string>();
            foreach (System.Collections.DictionaryEntry e in dict)
                parts.Add(Defs.Name(e.Key) + "=" + Convert.ToInt32(e.Value).ToString(CultureInfo.InvariantCulture));
            parts.Sort(StringComparer.Ordinal);
            return string.Join(",", parts.ToArray());
        }

        static string Policy(Level l)
        {
            var p = l.HospitalPolicy; if (p == null) return "";
            return "dx=" + ((int)Math.Round(p.DiagnosisCertainty)).ToString(CultureInfo.InvariantCulture) + ",auto=" + (p.AutoSendForTreatment ? 1 : 0)
                + ",queue=" + p.QueueWarningLength.ToString(CultureInfo.InvariantCulture) + ",leave=" + (p.StaffLeaveRooms ? 1 : 0)
                + ",trainreq=" + (p.StaffTrainingRequests ? 1 : 0) + ",promo=" + (p.StaffPromotion ? 1 : 0);
        }
    }
}
