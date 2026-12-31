using System;
using System.Text;
using TPS.Game;
using Summary = TPS.Game.FinanceManager.Summary;

namespace TpmCoop
{
    /// <summary>Batch 37b: a client's monthly finance report is the host's. Guest income (tickets, shops, donations, ...) is earned
    /// on the host only (GuestEconomy skips it on clients; the balance is mirrored), so the client's own
    /// <c>FinanceManager.MonthlySummary</c> left it out, and replayed work could add expenses the host booked differently.
    /// The host state carries <c>fsum</c> = the host's current-month and last-month Summary (all fields; read with the other extras
    /// at most every 0.2 s). The client writes each one only into its own record of the same year and month:
    /// <c>MonthlySummary</c>, <c>LastMonthlySummary</c>, and the matching entry of <c>MonthlySummaries</c> (so a month that just
    /// ended gets the host's final figures). Display only: Balance (FinanceManager), MonthlyEarnedRevenue and the other running
    /// totals are not touched [guess: objectives may read MonthlyEarnedRevenue; left alone].</summary>
    public static class FinanceSummaries
    {
        public const string Key = "fsum";
        const int N = 21;
        static string _last;
        static int _bad, _writes;

        static long[] Pack(Summary s)
        {
            return new long[] { s.Year, s.Month, s.Balance, s.CafeSales, s.Donations, s.GiftShopSales, s.ItemsExpense, s.ItemsIncome,
                s.LoanInterest, s.LoanRepayments, s.MarketingCampaigns, s.MonthlyAllowance, s.MonthlyGrant, s.OtherIn, s.OtherOut,
                s.Penalties, s.RideTickets, s.Sponsorship, s.TicketSales, s.Tours, s.Wages };
        }

        static void Unpack(long[] v, ref Summary s)
        {
            s.Balance = v[2]; s.CafeSales = v[3]; s.Donations = v[4]; s.GiftShopSales = v[5]; s.ItemsExpense = v[6]; s.ItemsIncome = v[7];
            s.LoanInterest = v[8]; s.LoanRepayments = v[9]; s.MarketingCampaigns = v[10]; s.MonthlyAllowance = v[11]; s.MonthlyGrant = v[12];
            s.OtherIn = v[13]; s.OtherOut = v[14]; s.Penalties = v[15]; s.RideTickets = v[16]; s.Sponsorship = v[17]; s.TicketSales = v[18];
            s.Tours = v[19]; s.Wages = v[20];
        }

        static bool Same(long[] v, Summary s)
        {
            var o = Pack(s);
            for (int i = 2; i < N; i++) if (o[i] != v[i]) return false;
            return true;
        }

        /// <summary>Host: "cur|last", each N comma-separated integers.</summary>
        public static string Read()
        {
            var fm = FinanceManager.Instance;
            if (fm == null) return null;
            return Join(Pack(fm.MonthlySummary)) + "|" + Join(Pack(fm.LastMonthlySummary));
        }

        static string Join(long[] v)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < v.Length; i++) { if (i > 0) sb.Append(','); sb.Append(v[i].ToString(System.Globalization.CultureInfo.InvariantCulture)); }
            return sb.ToString();
        }

        static long[] Parse(string s)
        {
            var p = s.Split(',');
            if (p.Length != N) return null;
            var v = new long[N];
            for (int i = 0; i < N; i++)
                if (!long.TryParse(p[i], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out v[i])) return null;
            return v;
        }

        /// <summary>Client: write the host's figures into the records of the same month (unchanged payloads are skipped).</summary>
        public static void Apply(string payload)
        {
            if (!Runner.IsClient || string.IsNullOrEmpty(payload) || payload == _last) return;
            var fm = FinanceManager.Instance;
            if (fm == null) return;
            _last = payload;
            foreach (var part in payload.Split('|'))
            {
                var v = Parse(part);
                if (v == null) { if (_bad++ < 3) Sys.Bad("finance summary " + part); continue; }
                Write(fm, v);
            }
        }

        static void Write(FinanceManager fm, long[] v)
        {
            int y = (int)v[0], m = (int)v[1];
            var cur = fm.MonthlySummary;
            if (cur.Year == y && cur.Month == m && !Same(v, cur)) { Unpack(v, ref cur); fm.MonthlySummary = cur; Note(y, m, "current"); }
            var last = fm.LastMonthlySummary;
            if (last.Year == y && last.Month == m && !Same(v, last)) { Unpack(v, ref last); fm.LastMonthlySummary = last; Note(y, m, "last"); }
            var list = fm.MonthlySummaries;
            if (list == null) return;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var e = list[i];
                if (e.Year != y || e.Month != m) continue;
                if (!Same(v, e)) { Unpack(v, ref e); list[i] = e; Note(y, m, "history"); }
                break;
            }
        }

        static void Note(int y, int m, string which)
        {
            if (_writes++ < 5) CoopPlugin.Say("[coop] finance: " + which + " summary " + y + "/" + m + " set to the host's");
        }

        /// <summary>Level load: the next payload is applied even if it is the same text.</summary>
        internal static void Reset() { _last = null; }
    }
}
