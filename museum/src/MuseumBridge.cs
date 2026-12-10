using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TPS.Game;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using PlayerInfo = TwoPointCoop.Core.Coop.PlayerInfo;

namespace TpmCoop
{
    /// <summary>IGameBridge for Two Point Museum (skeleton). Covers what the first co-op milestone needs:
    /// shared pause and speed (any player may ask; the host decides), host-owned balance and ticket price mirrored to
    /// clients, and a digest for drift. Everything else is refused with "not yet".
    ///
    /// Model (same as Hospital): the host's game runs natively and is the truth. On a client, Patches.cs blocks the local
    /// player's pause/speed/price changes and turns them into requests; the host applies them through the game's own
    /// methods and the result comes back in HostState.
    ///
    /// Join is a stand-in: SaveSnapshot sends only a marker naming the host's level, and the client must already be in a
    /// museum (both players load the same save by hand). Streaming the host's real save is the next milestone.
    ///
    /// Singletons: managers derive from TPS.Core.StaticGameSystem&lt;T&gt; (static Instance). GameTime is not one; it is
    /// cached by the GameTime.Init / Destroy postfixes.</summary>
    public sealed class MuseumBridge : IGameBridge
    {
        public static MuseumBridge Instance { get; private set; }
        public static GameTime Time;           // set by Patches (GameTime.Init postfix), cleared on Destroy

        /// <summary>True while the bridge itself calls game methods, so the intercepts let those calls through.</summary>
        public static bool Applying;

        readonly string _version;
        public int LocalPlayer = -1;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        const string SnapMarker = "TPM-COOP-NOSAVE-1\n";

        MuseumBridge(string version) { _version = version; }
        public static void Create(string version) { if (Instance == null) Instance = new MuseumBridge(version); }

        public event Action<PlayerAction> LocalAction;

        /// <summary>Client intercepts call this: returns true when the local change must be blocked (it became a request).</summary>
        public bool Gate(ActionKind kind, params string[] kv)
        {
            if (Applying || !Runner.IsClient || LocalAction == null) return false;
            var a = new PlayerAction { Kind = kind, Player = LocalPlayer };
            for (int i = 0; i + 1 < kv.Length; i += 2) a.Args[kv[i]] = kv[i + 1];
            CoopPlugin.Say("[coop] request " + kind + " " + string.Join(",", kv));
            LocalAction(a);
            return true;
        }

        // ---- level

        public bool InLevel
        {
            get
            {
                try
                {
                    var lm = LevelManager.Instance;
                    return lm != null && lm.Level != null && !lm.LoadingLevel && Time != null;
                }
                catch (Exception) { return false; }
            }
        }

        public string LevelId
        {
            get
            {
                try { var lm = LevelManager.Instance; return lm != null && lm.Level != null ? lm.Level.ToString() : ""; }
                catch (Exception) { return ""; }
            }
        }

        public string GameVersion { get { return _version; } }

        /// <summary>TODO: read owned DLC (TPS.Core.DLC). Empty means Joincheck compares nothing.</summary>
        public IList<string> InstalledDlc { get { return new List<string>(); } }

        // ---- actions

        public bool Apply(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (!InLevel) { refuse = "not in a museum"; return false; }
            Applying = true;
            try
            {
                switch (a.Kind)
                {
                    case ActionKind.SetPause:
                        Time.IsPausedByUser = a.Get("paused") == "1";
                        return true;
                    case ActionKind.SetSpeed:
                    {
                        int idx = I(a.Get("index", a.Get("speed")), Time.TimeScaleIndex);
                        int max = Time.TimeScales != null ? Time.TimeScales.Length - 1 : idx;
                        Time.TimeScaleIndex = Math.Max(0, Math.Min(max, idx));
                        if (a.Get("unpause") == "1" && Time.IsPausedByUser) Time.IsPausedByUser = false;
                        return true;
                    }
                    case ActionKind.SetPrice:
                    {
                        var tp = TicketPriceManager.Instance;
                        if (tp == null) { refuse = "no ticket price manager"; return false; }
                        tp.SetTicketPrice(I(a.Get("price"), tp.TicketPrice));
                        return true;
                    }
                    default:
                        refuse = a.Kind + " is not supported in Two Point Museum co-op yet";
                        return false;
                }
            }
            catch (Exception ex) { refuse = "threw: " + ex.Message; CoopPlugin.Error("apply " + a.Kind, ex); return false; }
            finally { Applying = false; }
        }

        // ---- host state

        public HostState ReadHostState()
        {
            var s = new HostState { LevelId = LevelId };
            if (!InLevel) return s;
            var fm = FinanceManager.Instance;
            if (fm != null) s.Balance = fm.Balance;
            s.SpeedIndex = Time.TimeScaleIndex;
            s.Paused = Time.IsPausedByUser;
            var tp = TicketPriceManager.Instance;
            if (tp != null) s.Extra["ticket"] = tp.TicketPrice.ToString(Inv);
            s.Extra["t"] = GameTime.time.ToString("R", Inv);
            return s;
        }

        public void ApplyHostState(HostState s)
        {
            if (!InLevel) return;
            Applying = true;
            try
            {
                var fm = FinanceManager.Instance;
                if (fm != null && fm.Balance != s.Balance) fm.Balance = s.Balance;
                if (Time.TimeScaleIndex != s.SpeedIndex) Time.TimeScaleIndex = s.SpeedIndex;
                if (Time.IsPausedByUser != s.Paused) Time.IsPausedByUser = s.Paused;
                string v;
                var tp = TicketPriceManager.Instance;
                if (tp != null && s.Extra.TryGetValue("ticket", out v))
                {
                    int price = I(v, tp.TicketPrice);
                    if (price != tp.TicketPrice) tp.SetTicketPrice(price);
                }
            }
            catch (Exception ex) { CoopPlugin.Error("apply host state", ex); }
            finally { Applying = false; }
        }

        // ---- not yet: decisions, entities

        public void ApplyDecision(string domain, string subject, int occurrence, byte[] payload) { }
        public IList<EntityState> ReadEntities() { return new List<EntityState>(); }
        public void ApplyEntities(IList<EntityState> host) { }

        public IDictionary<string, string> Digest()
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!InLevel) return d;
            var fm = FinanceManager.Instance;
            if (fm != null) d["balance"] = fm.Balance.ToString(Inv);
            d["speed"] = Time.TimeScaleIndex.ToString(Inv);
            d["paused"] = Time.IsPausedByUser ? "1" : "0";
            var tp = TicketPriceManager.Instance;
            if (tp != null) d["ticket"] = tp.TicketPrice.ToString(Inv);
            return d;
        }

        // ---- join (stand-in, see class summary)

        public byte[] SaveSnapshot() { return Encoding.UTF8.GetBytes(SnapMarker + LevelId); }

        public void LoadSnapshot(byte[] save, Action<bool> done)
        {
            string text = save == null ? "" : Encoding.UTF8.GetString(save);
            if (!text.StartsWith(SnapMarker, StringComparison.Ordinal))
            {
                CoopPlugin.Say("[coop] join: unknown snapshot format");
                done(false); return;
            }
            string hostLevel = text.Substring(SnapMarker.Length);
            if (!InLevel)
            {
                CoopPlugin.Say("[coop] join: load the same museum as the host first (host is in '" + hostLevel + "'); save streaming is not built yet");
                done(false); return;
            }
            if (LevelId != hostLevel) CoopPlugin.Say("[coop] join: warning, host is in '" + hostLevel + "' and this copy is in '" + LevelId + "'");
            done(true);
        }

        // ---- cursors (not yet)

        public void ShowCursors(IList<PlayerInfo> players) { }
        public PlayerInfo LocalCursor() { return new PlayerInfo { Index = LocalPlayer }; }

        static int I(string s, int dflt)
        {
            int v;
            return int.TryParse(s, NumberStyles.Integer, Inv, out v) ? v : dflt;
        }
    }
}
