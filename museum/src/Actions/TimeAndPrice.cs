using System;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>Pause, speed and ticket price (intercepts in Patches.cs).</summary>
    public static class TimeAndPrice
    {
        public static void Register()
        {
            ActionRegistry.On(ActionKind.SetPause, (PlayerAction a, bool replay, out string refuse) =>
            {
                refuse = null;
                MuseumBridge.Time.IsPausedByUser = a.Get("paused") == "1";
                return true;
            });
            ActionRegistry.On(ActionKind.SetSpeed, (PlayerAction a, bool replay, out string refuse) =>
            {
                refuse = null;
                var t = MuseumBridge.Time;
                int idx = MuseumBridge.I(a.Get("index", a.Get("speed")), t.TimeScaleIndex);
                int max = t.TimeScales != null ? t.TimeScales.Length - 1 : idx;
                t.TimeScaleIndex = Math.Max(0, Math.Min(max, idx));
                if (a.Get("unpause") == "1" && t.IsPausedByUser) t.IsPausedByUser = false;
                return true;
            });
            ActionRegistry.On(ActionKind.SetPrice, (PlayerAction a, bool replay, out string refuse) =>
            {
                refuse = null;
                if (a.Get("what", "ticket") != "ticket") { refuse = "unknown price '" + a.Get("what") + "'"; return false; }
                var tp = TicketPriceManager.Instance;
                if (tp == null) { refuse = "no ticket price manager"; return false; }
                tp.SetTicketPrice(MuseumBridge.I(a.Get("price"), tp.TicketPrice));
                return true;
            });
        }
    }
}
