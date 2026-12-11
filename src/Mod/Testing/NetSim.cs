// Simulated network for test copies: "netsim=<profile or numbers>" in coop-test.flag (run-autotest.ps1 -Net bad-link).
// The real transport (TCP or Steam) is wrapped in the same LagTransport the game-free tests use, so the session sees
// delay, jitter, loss and a capped upload. Test copies only: ignored unless the product name is a test copy's.
using System;
using System.IO;
using TwoPointCoop.Core.Net;

namespace TwoPointCoop.Mod.Testing
{
    public static class NetSim
    {
        static bool _read;
        static string _spec;

        /// <summary>The netsim= text from this copy's coop-test.flag, or null (no flag, no line, or not a test copy).</summary>
        public static string Spec
        {
            get
            {
                if (_read) return _spec;
                _read = true;
                try
                {
                    string dir = SecondInstance.GameFolder();
                    if (!SecondInstance.FlagPresent(dir)) return null;
                    foreach (string raw in File.ReadAllLines(Path.Combine(dir, SecondInstance.FlagFile)))
                    {
                        string l = raw.Trim(); int eq = l.IndexOf('=');
                        if (eq > 0 && l.Substring(0, eq).Trim().ToLowerInvariant() == "netsim") _spec = l.Substring(eq + 1).Trim();
                    }
                    if (string.IsNullOrEmpty(_spec)) { _spec = null; return null; }
                    string product = "";
                    try { product = UnityEngine.Application.productName ?? ""; } catch (Exception) { }
                    if (!product.StartsWith("TPH-Coop-Test", StringComparison.Ordinal))
                    {
                        Log.Write("[NetSim] netsim= ignored: product name '" + product + "' is not a test copy's");
                        _spec = null;
                    }
                }
                catch (Exception ex) { Log.Write("[NetSim] cannot read the flag file: " + ex.Message); _spec = null; }
                return _spec;
            }
        }

        /// <summary>Wraps the transport when this copy has a valid netsim= line; otherwise returns it unchanged.</summary>
        public static ITransport Wrap(ITransport inner, Func<double> clock)
        {
            string spec = Spec;
            if (spec == null) return inner;
            double lat, jit, loss, up, packet;
            if (!LagTransport.TryParseSettings(spec, out lat, out jit, out loss, out up, out packet))
            {
                Log.Write("[NetSim] netsim='" + spec + "' is not a profile name or numbers; network NOT simulated");
                return inner;
            }
            var lag = new LagTransport(inner, lat / 1000, jit / 1000, loss / 100, clock)
            {
                BytesPerSecond = up * 1024,
                PacketBytes = packet < 0 ? LagTransport.SteamPacketBytes : (int)packet,
            };
            Log.Write("[NetSim] simulated network on: " + lat + " +/- " + jit + " ms one way, " + loss + "% loss, upload "
                + (up > 0 ? up + " KB/s" : "unlimited") + " (test copy)");
            return lag;
        }
    }
}
