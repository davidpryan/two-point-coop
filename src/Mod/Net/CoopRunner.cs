using System;
using TwoPointCoop.Core.Coop;
using TwoPointCoop.Core.Net;
using TwoPointCoop.Mod.Bridge;
using UnityEngine;
using CoopRole = TwoPointCoop.Core.Coop.Role;

namespace TwoPointCoop.Mod.Net
{
    /// <summary>Owns the co-op session in the game: creates it from coop.cfg / settings, pumps it every frame on the
    /// main thread, and connects it to the game bridge. Host: starts listening once a level is loaded (the join flow
    /// needs a save to send). Client: connects once the game has reached the main menu or a level.
    /// Solo: does nothing, the game stays vanilla.</summary>
    public class CoopRunner : MonoBehaviour
    {
        public static CoopRunner Instance { get; private set; }
        public static CoopSession Session { get; private set; }
        ITransport _transport;
        float _nextTry;
        string _status = "off";
        public static string Status { get { return Instance == null ? "off" : Instance._status; } }

        public static void Create()
        {
            if (Instance != null || Settings.Role == Role.Solo) return;
            var go = new GameObject("TwoPointCoopRunner");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<CoopRunner>();
        }

        public static void Shutdown()
        {
            if (Instance == null) return;
            Instance.Stop("shutdown");
            Destroy(Instance.gameObject);
            Instance = null;
        }

        void Update()
        {
            try
            {
                var bridge = GameBridge.Instance;
                if (bridge == null || Game.App == null) return;
                if (Session == null)
                {
                    if (Time.unscaledTime < _nextTry) return;
                    _nextTry = Time.unscaledTime + 2f;
                    bool host = Settings.Role == Role.Host;
                    if (host && !bridge.InLevel) { _status = "host: waiting for a level"; return; }
                    if (!host && Game.App.IsLoading) return;
                    Begin(bridge, host);
                }
                if (Session != null) Session.Update();
            }
            catch (Exception ex) { Log.Error("coop update", ex); _status = "error: " + ex.Message; }
        }

        void Begin(GameBridge bridge, bool host)
        {
            var t = new Transport();
            _transport = t;
            string name = string.IsNullOrEmpty(Settings.PlayerName) ? (host ? "Host" : "Player") : Settings.PlayerName;
            var opt = new SessionOptions { Name = name, ModVersion = Main.ModVersion, Log = m => Log.Write("[coop] " + m) };
            bridge.Role = host ? CoopRole.Host : CoopRole.Client;
            bridge.LocalName = name;
            Session = new CoopSession(bridge, t, host ? CoopRole.Host : CoopRole.Client, opt, () => Time.realtimeSinceStartup);
            GameBridge.DecisionSink = (d, s, o, p) => { if (Session != null) Session.Decide(d, s, o, p); };
            bridge.ResyncWanted += why => { if (Session != null) Session.RequestResync(why); };
            Session.Joined += () => { bridge.LocalPlayer = Session.LocalIndex; Log.Write("[coop] joined as player " + Session.LocalIndex); };
            Session.Rejected += r => { Log.Write("[coop] rejected: " + r); _status = "rejected: " + r; };
            Session.Closed += r => { Log.Write("[coop] closed: " + r); _status = "closed: " + r; };
            Session.PlayerJoined += (i, n) => Log.Write("[coop] player " + i + " joined: " + n);
            Session.PlayerLeft += (i, n) => Log.Write("[coop] player " + i + " left: " + n);
            Session.ActionRefused += (a, r) => Log.Write("[coop] action " + a.Kind + " refused: " + r);
            Session.ActionRefused += (a, r) => bridge.OnActionRefused(a);   // e.g. a refused move puts the item back
            if (host) { t.Listen(Settings.Port); bridge.LocalPlayer = 0; _status = "host: listening on " + Settings.Port; }
            else { t.Connect(Settings.HostIp, Settings.Port); _status = "client: connecting to " + Settings.HostIp + ":" + Settings.Port; }
            Log.Write("[coop] " + _status + " as " + name);
        }

        void Stop(string why)
        {
            try { if (Session != null) Session.Dispose(); } catch (Exception ex) { Log.Error("coop dispose", ex); }
            Session = null;
            GameBridge.DecisionSink = null;
            var d = _transport as IDisposable; if (d != null) try { d.Dispose(); } catch (Exception) { }
            _transport = null;
            _status = "stopped: " + why;
        }

        void OnDestroy() { Stop("destroyed"); }
    }
}
