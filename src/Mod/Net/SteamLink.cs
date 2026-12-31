using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TwoPointCoop.Core.Net;
using UnityEngine;

namespace TwoPointCoop.Mod.Net
{
    /// <summary>The game's side of "Host via Steam / Join Steam friend": starts SteamBackend (src/Core/Net/SteamTransport.cs,
    /// the game's own Steam session) once Steam is up, and builds P2PTransport hosts and joiners over it. Every call that
    /// names a Steamworks type sits in its own method (NoInlining) behind a try, so a game without Steam only turns the
    /// feature off and never breaks the mod. Steam lobbies are friends-only; the lobby code can be given to anyone.
    /// EXPERIMENTAL: the transport and its tests are complete, but it has not been run between two real Steam accounts yet.</summary>
    public static class SteamLink
    {
        public const string ModTag = "TwoPointCoop";
        static bool _installed, _dead;
        static float _nextTry;
        static string _why = "Steam has not started yet";
        static SteamBackend _backend;

        public static bool Ready { get { return _installed; } }
        /// <summary>Why Steam cannot be used now (empty when Ready).</summary>
        public static string Why { get { return _installed ? "" : _why; } }

        /// <summary>Call about once a frame: retries starting Steam every few seconds until the game has it up.</summary>
        public static void Tick(float now)
        {
            if (_installed) { try { P2PTransport.PumpClosings(); } catch (Exception ex) { Log.Error("steam closings", ex); } return; }   // S34-N2
            if (_dead || now < _nextTry) return;
            _nextTry = now + 3f;
            try { InstallInner(); _installed = true; _why = ""; Log.Write("[coop] Steam ready: " + PersonaName()); }
            catch (InvalidOperationException ex) { _why = "Steam is not ready yet (" + ex.Message + ")"; }
            catch (Exception ex) { _dead = true; _why = "Steam is not available in this copy of the game (" + ex.GetType().Name + ")"; Log.Write("[coop] " + _why); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)] static void InstallInner() { SteamBackend.Install(); _backend = new SteamBackend(); }

        [MethodImpl(MethodImplOptions.NoInlining)] static string PersonaInner() { return SteamBackend.PersonaName(); }
        public static string PersonaName() { try { return _installed ? PersonaInner() : ""; } catch (Exception) { return ""; } }

        [MethodImpl(MethodImplOptions.NoInlining)] static string KeyInner() { return SteamBackend.MyKey(); }
        public static string MyKey() { try { return _installed ? KeyInner() : ""; } catch (Exception) { return ""; } }

        /// <summary>A lobby the player was invited to (or the game was started from "Join Game"): 0 when none. Reading it clears it.</summary>
        public static ulong TakePendingLobby() { try { return _installed ? PendingInner() : 0UL; } catch (Exception) { return 0UL; } }
        [MethodImpl(MethodImplOptions.NoInlining)] static ulong PendingInner() { return SteamBackend.TakePendingLobby(); }

        public static List<KeyValuePair<ulong, string>> Friends()
        {
            try { return _installed ? _backend.OnlineFriends() : new List<KeyValuePair<ulong, string>>(); }
            catch (Exception ex) { Log.Error("steam friends", ex); return new List<KeyValuePair<ulong, string>>(); }
        }

        /// <summary>The lobby a friend is hosting now (0 when none is known).</summary>
        public static ulong FriendLobby(ulong friend)
        {
            try { return _installed ? FriendLobbyInner(friend) : 0UL; } catch (Exception ex) { Log.Error("steam friend lobby", ex); return 0UL; }
        }
        [MethodImpl(MethodImplOptions.NoInlining)] static ulong FriendLobbyInner(ulong f) { return SteamBackend.FriendLobby(f); }

        /// <summary>Opens a friends-only lobby; the transport reports Error events when Steam cannot.</summary>
        public static P2PTransport CreateHost() { return P2PTransport.Host(_backend, ModTag, Main.ModVersion); }
        public static P2PTransport CreateJoin(ulong lobby) { return P2PTransport.Join(_backend, lobby, ModTag, Main.ModVersion); }
    }
}
