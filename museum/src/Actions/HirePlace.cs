extern alias unitycore;
using System;
using System.Collections.Generic;
using TPS.Game;
using TwoPointCoop.Core.Coop;

namespace TpmCoop
{
    /// <summary>Hiring is two steps in the game: the CV's Hire button raises Staff/Hire, whose listener CharacterLogic.OnStaffHire
    /// creates the StaffInstance, spawns it hidden and pushes a CursorModePlaceCharacter onto the LOCAL cursor [xref]; the staff
    /// member only joins the museum (StaffManager.Staff, Staff/HireCompleted) when the player drops it (PlaceInWorld).
    ///
    /// Live 2026-12-14 (museum-all round 14): every copy that applied a hire got the new staff member stuck on its own cursor, so
    /// nobody was ever hired (n.staff stayed 0), and the same applicant could then be hired again while still on a cursor, which
    /// crashed the client.
    ///
    /// Now: only the hiring player's copy runs the hire when it is requested (the host checks it and reserves the applicant for
    /// that player; a client's own request runs the hire when it comes back). When that player drops the staff member,
    /// op hire.place (applicant + where) goes out; every other copy then runs the same hire under the host's ids and drops it at
    /// once at that spot through the same cursor mode (SetPosition + PlaceInWorld), so the game's own placement code runs
    /// everywhere. The mode is only on another player's cursor between the hire and the drop (normally the same frame; at most
    /// <see cref="PlaceSeconds"/> if the game pushes cursor modes a frame later). Not live-tested.</summary>
    public static class HirePlace
    {
        const float ReserveSeconds = 180f, PlaceSeconds = 5f;
        sealed class Res { public int Player; public float At; }
        sealed class Pending
        {
            public string Key; public unitycore::UnityEngine.Vector3 Pos; public int Zone; public float At;
            public bool Raised = true; public JobApplicant Ap; public long Nid; public PlayerAction A;   // deferred raise (busy cursor)
        }
        const float DeferSeconds = 120f;
        static readonly Dictionary<string, Res> _reserved = new Dictionary<string, Res>(StringComparer.Ordinal);
        static readonly List<Pending> _pending = new List<Pending>();
        static bool _tick;

        public static void Register()
        {
            ActionRegistry.OnOp("hire.place", Sys.H(ApplyPlace));
            ActionRegistry.OnOp("hire.cancel", Sys.H(ApplyCancel));
            ActionRegistry.OnOp("hire.hold", Sys.H(ApplyHold));
        }

        internal static void Reset() { _reserved.Clear(); _pending.Clear(); _remoteDrops.Clear(); _hostSal.Clear(); TpmCoop.Actions.HireCursorTrace.Aborted.Clear(); }

        /// <summary>A spot a person can stand on for the bot's drop: where a guest is now, else where the game spawned the character.</summary>
        internal static unitycore::UnityEngine.Vector3 DropSpot(CursorModePlaceCharacter m)
        {
            try
            {
                var cm = CharacterManager.Instance;
                var sg = cm != null ? cm.SpawnedGuestInstances : null;
                if (sg != null) for (int i = 0; i < sg.Count; i++) { var g = sg[i]; if (g != null && !g.IsDestroying) return g.Position; }
            }
            catch (Exception) { }
            return m.OriginalPosition;
        }

        // ---- reservations: an applicant on some player's cursor cannot be hired by anyone else

        internal static void Reserve(string key, int player) { Reserve(key, player, 0f); }

        static void Reserve(string key, int player, float age)
        {
            if (string.IsNullOrEmpty(key)) return;
            _reserved[key] = new Res { Player = player, At = Sys.Now - age };
        }

        internal static void Unreserve(string key) { if (key != null) _reserved.Remove(key); }

        /// <summary>Host: its own hire did not happen (never reached the cursor, or the step gave up). Runs BA-BC: the host freed
        /// its reservation, but every client kept the one its replayed HireStaff made for up to 180 s, so the client's n.staff
        /// (staff + hires in flight) read one ahead and cost resyncs that could not cure it. hire.cancel frees it everywhere.</summary>
        internal static void CancelOwn(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            Unreserve(key);
            DigestCounts.Invalidate();
            if (Runner.IsHost && Sys.Active) Sys.Op("hire.cancel", "name", key);
        }

        static bool ApplyCancel(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            string key = a.Get("name");
            if (ReservedBy(key) >= 0) Testing.Bot.Trace("[coop] hire.cancel " + key + ": reservation of player " + (a.Player + 1) + " freed");
            Unreserve(key);
            DigestCounts.Invalidate();
            return true;
        }

        /// <summary>Host: a player (re)loaded the museum or left, so nothing of theirs is on a cursor any more. Live 2026-12-15 (O1):
        /// a reservation kept for a client that had reloaded counted as a hire in flight on the host only (n.staff host=N+1 for the
        /// rest of the run) and blocked the host's own hire of that applicant for 180 s.
        /// Batch 31b (three or more players): PlayerJoined/PlayerLeft fire on the host only, but every client keeps the reservations
        /// its replayed HireStaff made, so a third copy kept the leaver's for up to 180 s (n.staff one ahead of the host there).
        /// The host now frees each one everywhere with hire.cancel.</summary>
        internal static void DropPlayer(int player)
        {
            var gone = new List<string>();
            foreach (var kv in _reserved) if (kv.Value.Player == player) gone.Add(kv.Key);
            foreach (var k in gone) _reserved.Remove(k);
            if (gone.Count > 0) { DigestCounts.Invalidate(); CoopPlugin.Say("[coop] hires: dropped " + gone.Count + " reservation(s) of player " + player + " (reloaded or left)"); }
            if (Runner.IsHost && Sys.Active) foreach (var k in gone) Sys.Op("hire.cancel", "name", k);
        }

        /// <summary>Host, Session.PlayerJoined (a join or a resync load is complete). Batch 31b: the save a copy loads carries no
        /// reservations, so a joiner (or a client that reloaded) counted none for the hires other players still had on their
        /// cursors, and its n.staff read one behind the host's until that drop (with two copies only after a join during the host's
        /// own hire; with three also another client's). The host re-sends every live reservation, with its age, as hire.hold.</summary>
        internal static void PlayerJoined(int player)
        {
            DropPlayer(player);
            int n = ResendHolds();
            if (n > 0) CoopPlugin.Say("[coop] hires: " + n + " reservation(s) re-sent for player " + player + "'s load");
        }

        /// <summary>Host: every live reservation, with its age, as hire.hold (also the test bot's "force hire-hold").
        /// Returns how many went out (-1 when this copy is not a live host).</summary>
        internal static int ResendHolds()
        {
            if (!Runner.IsHost || !Sys.Active) return -1;
            InFlight();   // drops expired ones first
            var live = new List<KeyValuePair<string, Res>>(_reserved);
            foreach (var kv in live)
                Sys.Op("hire.hold", "name", kv.Key, "p", Sys.S(kv.Value.Player), "age", Sys.S(Math.Max(0f, Sys.Now - kv.Value.At)));
            return live.Count;
        }

        static bool ApplyHold(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            if (!replay) { refuse = "only the host sends hire holds"; return false; }   // the host's own goes out done (never applied there)
            int p = Sys.I(a.Get("p"), -1);
            float age = Sys.F(a.Get("age"));
            if (p < 0 || age < 0f || age >= ReserveSeconds) return true;   // nothing (left) to hold
            // the stream is ordered: a hire.place or hire.cancel the host takes later frees it here too
            Reserve(a.Get("name"), p, age);
            DigestCounts.Invalidate();
            return true;
        }

        /// <summary>Hires in flight: applicants reserved for some player who has not dropped them yet (expired ones are dropped).
        /// Live 2026-12-15 (L2): during a hire the host counted the new staff member a second before the client got its
        /// hire.place, which raised a desync notice.</summary>
        internal static int InFlight()
        {
            int n = 0;
            if (_reserved.Count == 0) return 0;   // batch 28b: called for every digest; nothing to allocate when nothing is reserved
            var gone = new List<string>();
            foreach (var kv in _reserved)
            {
                var r = kv.Value;
                if (Sys.Now - r.At > ReserveSeconds || Sys.Now < r.At) gone.Add(kv.Key); else n++;
            }
            foreach (var k in gone) _reserved.Remove(k);
            return n;
        }

        /// <summary>The player who has this applicant on their cursor, or -1.</summary>
        internal static int ReservedBy(string key)
        {
            Res r;
            if (string.IsNullOrEmpty(key) || !_reserved.TryGetValue(key, out r)) return -1;
            if (Sys.Now - r.At > ReserveSeconds || Sys.Now < r.At) { _reserved.Remove(key); return -1; }   // cancelled or lost: free again
            return r.Player;
        }

        /// <summary>HireStaff handler body. Host for a client: check and reserve, the requester hires on its own copy. Replay: our
        /// own request runs the game's hire (onto our cursor); someone else's only reserves until their hire.place.</summary>
        internal static bool ApplyHire(PlayerAction a, bool replay, out string refuse)
        {
            var ap = StaffSync.FindApplicant(a, out refuse);
            var b = MuseumBridge.Instance;
            bool mine = b != null && a.Player == b.LocalPlayer;
            if (ap == null)
            {
                // Another player's hire replayed here only reserves the applicant. If it is already gone on this copy (pools
                // drifted, round 17), the reservation does not matter: the hire.place that follows decides, and only a real
                // staff difference should cost a resync.
                if (replay && !mine)
                {
                    // reserved here too, so the digest's hires in flight match the host's (live 2026-12-15 P1: n.staff host=N+1)
                    Reserve(a.Get("name"), a.Player);
                    CoopPlugin.Say("[coop] hire by player " + (a.Player + 1) + ": " + refuse + " here; waiting for its hire.place");
                    refuse = null; return true;
                }
                return false;
            }
            string key = StaffSync.ApplicantKey(ap);
            if (!replay)
            {
                var jm = JobApplicantManager.Instance;
                if (jm != null && !jm.CanSpawnMoreStaff) { refuse = "the museum cannot take more staff"; return false; }
                int by = ReservedBy(key);
                if (by >= 0 && by != a.Player) { refuse = "another player is placing that applicant"; return false; }
            }
            // Every copy keeps the applicant reserved for the hiring player until its hire.place (the hiring copy until its own drop),
            // so the digest's n.staff (staff + hires in flight, DigestCounts) reads the same on every copy during a hire.
            Reserve(key, a.Player);
            if (mine) StaffSync.RaiseHire(ap);
            return true;
        }

        // ---- the drop

        /// <summary>CursorModePlaceCharacter.PlaceInWorld postfix for a new hire (JobApplicant set): send where it was dropped.</summary>
        internal static void Placed(CursorModePlaceCharacter m)
        {
            var ap = m.JobApplicant;
            var c = m.Character;
            if (ap == null || c == null) return;
            string key = StaffSync.ApplicantKey(ap);
            Unreserve(key);
            var st = c.TryCast<StaffInstance>();
            if (_remoteDrops.Remove(key))
            {
                // another player's hire landing here: they already sent it
                int sal;
                if (_hostSal.TryGetValue(key, out sal)) { _hostSal.Remove(key); if (st != null && st.Salary != sal) { CoopPlugin.Say("[coop] hire.place " + key + ": salary " + st.Salary + " here, the host's " + sal); st.Salary = sal; } }
                else HostSalary(st);   // host: a client's hire, which that client already has
                return;
            }
            var args = Staff_Hire.StaffSync_Args(ap);
            if (args == null) return;   // an applicant in no shared pool (Twitch): local only
            var p = c.Position;
            int zone = -1;
            try { zone = m._dropStaffZoneID; } catch (Exception) { }
            var all = new List<string>(args);
            all.AddRange(new[] { "x", Sys.S(p.x), "y", Sys.S(p.y), "z", Sys.S(p.z), "zone", Sys.S(zone) });
            all.AddRange(new[] { "app", StaffSync.Pack(ap) });
            if (Runner.IsHost && st != null) all.AddRange(new[] { "sal", Sys.S(st.Salary) });   // the host's own hire: its salary rides along
            Sys.Op("hire.place", all.ToArray());
        }

        /// <summary>A new hire's salary is the host's. The client joins in career mode (its game mode is GameModeCareer), so
        /// StaffUtils.CalculateSalary there never reads the host's sandbox rules (SandboxManager does not exist on it): runs
        /// R to Z, every client salary was double (exactly 2x, rounded from the same base). The host's own hire carries its
        /// salary in hire.place ("sal", set when it lands on the other copies); for a client's hire the host sends the salary it
        /// got as a SetSalary (silent) once its replayed drop lands (run AA: a SetSalary for the host's own hire arrived before
        /// the client had the staff member: "no such staff member", then a resync).</summary>
        static void HostSalary(StaffInstance st)
        {
            if (st == null || !Runner.IsHost) return;
            BuildNet.Later(() =>
            {
                // straight to the capture: the SetSalary intercept skips an unchanged salary
                try { Sys.Capture(ActionKind.SetSalary, "staff", Sys.S(GameIds.HostId(st)), "salary", Sys.S(st.Salary), "silent", "1"); }
                catch (Exception ex) { CoopPlugin.Error("hire: host salary", ex); }
            });
        }

        static bool ApplyPlace(PlayerAction a, bool replay, out string refuse)
        {
            refuse = null;
            var b = MuseumBridge.Instance;
            var ap = StaffSync.FindApplicant(a, out refuse);
            string key = ap != null ? StaffSync.ApplicantKey(ap) : a.Get("name");
            Unreserve(key);
            if (b != null && a.Player == b.LocalPlayer) { refuse = null; return true; }   // our own drop already happened here
            bool unpacked = false;
            if (ap == null) using (GameIds.Unpinned()) unpacked = StaffSync.Unpack(Sys.I(a.Get("pool"), -1), Sys.I(a.Get("list"), 0), a.Get("app"));
            if (unpacked)
            {
                ap = StaffSync.FindApplicant(a, out refuse);
                CoopPlugin.Say("[coop] hire.place " + key + ": the applicant was missing here; " + (ap != null ? "re-created it from the host's record" : "re-creating it failed (" + refuse + ")"));
                if (ap != null) refuse = null;
            }
            if (ap == null) return false;
            var cm = CursorManager.Instance;
            if (cm == null) { refuse = "no cursor manager"; return false; }
            if (FindMode(cm, key, false) != null) { refuse = "that applicant is already on this copy's cursor"; return false; }

            int hsal = Sys.I(a.Get("sal"), -1);
            if (hsal >= 0) _hostSal[key] = hsal;
            var pend = new Pending
            {
                Key = key, At = Sys.Now, Zone = Sys.I(a.Get("zone"), -1),
                Pos = new unitycore::UnityEngine.Vector3(Sys.F(a.Get("x")), Sys.F(a.Get("y")), Sys.F(a.Get("z"))),
            };
            pend.Nid = replay ? StaffSync.TakeHostCounter(key) : 0;
            pend.Ap = ap; pend.A = a;
            // Run AQ: the host died (access violation) applying a client's hire.place while its own hire was on its cursor: the
            // remote staff member's cursor mode went on top of ours, was dropped, and the stack under it broke. Another player's
            // hire waits until this copy's cursor is free (back in select mode, no staff member being placed).
            string busy = CursorBusy(cm);
            if (busy != null)
            {
                pend.Raised = false;
                _pending.Add(pend);
                if (!_tick) { _tick = true; Sys.OnTick(Tick); }
                Testing.Bot.Trace("[coop] hire.place " + key + " from player " + (a.Player + 1) + ": waiting, this copy's cursor is busy (" + busy + ")");
                return true;
            }
            Raise(pend);
            if (!TryDrop(pend))
            {
                _pending.Add(pend);
                if (!_tick) { _tick = true; Sys.OnTick(Tick); }
                CoopPlugin.Say("[coop] hire.place " + key + ": waiting for the cursor mode");
            }
            return true;
        }

        /// <summary>Host: a few frames after its own hire press, the applicant must be on its cursor. Run AS: three host hires
        /// (385, 490, 492) went out as HireStaff but never reached the host's cursor and left their reservations behind
        /// (reserved 1, 2, 3). If it is not there, say why it might be and free the reservation.</summary>
        internal static void CheckOwnHire(JobApplicant ap)
        {
            if (ap == null) return;
            string key = StaffSync.ApplicantKey(ap);
            BuildNet.LaterFrames(5, () =>
            {
                try
                {
                    var cm = CursorManager.Instance;
                    // run AY: five host hires never reached the cursor and this check said nothing, so every outcome is traced
                    if (cm != null && FindMode(cm, key, false) != null) { Testing.Bot.Trace("[coop] host hire of " + key + ": on the cursor"); return; }
                    if (_remoteDrops.Contains(key)) { Testing.Bot.Trace("[coop] host hire of " + key + ": already dropped by a remote player"); return; }
                    var sm = StaffManager.Instance;
                    if (sm != null && sm.Staff != null) foreach (var st in sm.Staff) if (st != null && StaffSync.StaffKey(st) == key) { Testing.Bot.Trace("[coop] host hire of " + key + ": already a staff member (" + GameIds.HostId(st) + ")"); return; }
                    long bal = 0; bool can = true; bool inPool = false; string why;
                    try { var fm = FinanceManager.Instance; if (fm != null) bal = fm.Balance; } catch (Exception) { }
                    try { var jm = JobApplicantManager.Instance; if (jm != null) can = jm.CanSpawnMoreStaff; } catch (Exception) { }
                    int p, l, i; inPool = StaffSync.Locate(ap, out p, out l, out i);
                    Testing.Bot.Trace("[coop] host hire of " + key + " did not reach the cursor: balance " + bal + ", can take more staff " + can
                        + ", still in pool " + inPool + ", cursor " + (cm != null && cm._mode != null ? cm._mode.GetIl2CppType().Name : "?") + "; reservation freed");
                    int by = ReservedBy(key);
                    if (by < 0 || by == (MuseumBridge.Instance != null ? MuseumBridge.Instance.LocalPlayer : 0)) CancelOwn(key);
                }
                catch (Exception ex) { CoopPlugin.Error("own hire check", ex); }
            });
        }

        /// <summary>Why another player's new staff member cannot go onto this copy's cursor now, or null if it can.</summary>
        static string CursorBusy(CursorManager cm)
        {
            try
            {
                string top = cm._mode != null ? cm._mode.GetIl2CppType().Name : "";
                if (top.Length > 0 && top != "CursorModeSelect") return top;
                if (FindMode(cm, null, false) != null) return "a staff member being placed";
            }
            catch (Exception) { }
            return null;
        }

        static void Raise(Pending p)
        {
            p.Raised = true;
            using (p.Nid > 0 ? GameIds.PinCounter(p.Nid) : GameIds.Pin(p.A))
            {
                var e = new GameEvent.Staff.Hire(); e.JobApplicant = p.Ap;
                GameEv.RaiseImmediate(e);   // CharacterLogic.OnStaffHire: the StaffInstance (host's id) and its cursor mode
            }
            p.At = Sys.Now;   // PlaceSeconds for the drop counts from here
        }

        static void Tick()
        {
            if (_pending.Count == 0) return;
            // Batch 26b: a raised drop's cursor mode and applicant belong to the level being torn down or reloaded (resync, leave):
            // never touch them there. The level load clears this list anyway (StaffSync.ResetHires -> Reset).
            if (!Sys.LevelUp)
            {
                CoopPlugin.Say("[coop] hire.place: the level is going away; " + _pending.Count + " waiting drop(s) dropped");
                _pending.Clear();
                return;
            }
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var p = _pending[i];
                if (!p.Raised)
                {
                    var cm = CursorManager.Instance;
                    if (cm == null || !(MuseumBridge.Instance != null && MuseumBridge.Instance.InLevel)) { _pending.RemoveAt(i); continue; }
                    if (CursorBusy(cm) != null)
                    {
                        if (Sys.Now - p.At > DeferSeconds || Sys.Now < p.At)
                        {
                            _pending.RemoveAt(i);
                            CoopPlugin.Say("[coop] hire.place " + p.Key + ": this copy's cursor stayed busy for " + DeferSeconds + " s; the staff member is not placed here");
                        }
                        continue;
                    }
                    string why;
                    var ap = p.A != null ? StaffSync.FindApplicant(p.A, out why) : null;
                    if (ap != null) p.Ap = ap;
                    try { Raise(p); }
                    catch (Exception ex) { CoopPlugin.Error("hire.place deferred raise", ex); _pending.RemoveAt(i); continue; }
                    Testing.Bot.Trace("[coop] hire.place " + p.Key + ": cursor free, placing it now");
                }
                bool done = false;
                try { done = TryDrop(p); } catch (Exception ex) { CoopPlugin.Error("hire.place drop", ex); done = true; }
                if (done) { _pending.RemoveAt(i); continue; }
                if (Sys.Now - p.At > PlaceSeconds || Sys.Now < p.At)
                {
                    _pending.RemoveAt(i);
                    CoopPlugin.Say("[coop] hire.place " + p.Key + ": no cursor mode for it after " + PlaceSeconds + " s; the staff member is not placed on this copy");
                }
            }
        }

        /// <summary>Drops the new staff member at the hiring player's spot through its own cursor mode, if that mode is the active
        /// one (PlaceInWorld pops the active mode, so it must be ours).</summary>
        static bool TryDrop(Pending p)
        {
            var cm = CursorManager.Instance;
            if (cm == null) return false;
            var m = FindMode(cm, p.Key, true);
            if (m == null) return false;
            if (m._exiting) return true;
            bool was = MuseumBridge.Applying;
            MuseumBridge.Applying = true;
            bool ok;
            try { ok = Drop(m, p.Pos); }
            finally { MuseumBridge.Applying = was; }
            if (!ok) return false;   // not accepted here yet: tried again next frame until PlaceSeconds
            _remoteDrops.Add(p.Key);   // its PlaceInWorld (frames later, when it lands) must not send hire.place again
            CoopPlugin.Say("[coop] hire.place " + p.Key + ": dropping");
            return true;
        }

        static readonly HashSet<string> _remoteDrops = new HashSet<string>(StringComparer.Ordinal);
        static readonly Dictionary<string, int> _hostSal = new Dictionary<string, int>(StringComparer.Ordinal);   // key -> the host's salary for a host hire landing here

        /// <summary>A player's click on the drop spot: CursorUpdate calls RequestExit when the button is pressed [asm]. RequestExit
        /// refuses while the mode shows a drop warning (an invalid spot) and otherwise sets _exiting and the target; the mode then
        /// lowers the character over the next frames and PlaceInWorld runs when it lands; StaffManager adds the staff member on
        /// Character/Arrived. (Round 16: calling PlaceInWorld directly placed nothing; nobody was ever added.) True once accepted.</summary>
        internal static bool Drop(CursorModePlaceCharacter m, unitycore::UnityEngine.Vector3 pos)
        {
            m.SetPosition(pos);
            m.RequestExit();
            if (m._exiting) return true;
            try { m._dropMessageWarning = false; } catch (Exception) { }   // the warning came from this copy's own mouse position
            m.SetPosition(pos);
            m.RequestExit();
            return m._exiting;
        }

        /// <summary>The CursorModePlaceCharacter holding this applicant: the active mode only, or anywhere on the stack.</summary>
        internal static CursorModePlaceCharacter FindMode(CursorManager cm, string key, bool activeOnly)
        {
            var top = cm._mode != null ? cm._mode.TryCast<CursorModePlaceCharacter>() : null;
            if (Holds(top, key)) return top;
            if (activeOnly || cm._modeStack == null) return null;
            foreach (var mode in cm._modeStack)
            {
                var pc = mode != null ? mode.TryCast<CursorModePlaceCharacter>() : null;
                if (Holds(pc, key)) return pc;
            }
            return null;
        }

        /// <summary>For a hire step that timed out: the cursor's active mode, the stack, and whether a hire sits under another mode.</summary>
        internal static string CursorReport()
        {
            try
            {
                var cm = CursorManager.Instance;
                if (cm == null) return "no cursor manager";
                string top = cm._mode != null ? cm._mode.GetIl2CppType().Name : "none";
                var parts = new List<string>();
                if (cm._modeStack != null) foreach (var mode in cm._modeStack) parts.Add(mode != null ? mode.GetIl2CppType().Name : "null");
                var under = FindMode(cm, null, false);
                return "cursor " + top + ", stack [" + string.Join(",", parts) + "]" + (under != null && under != FindMode(cm, null, true) ? ", a hire is under another mode" : "")
                    + ", reserved " + _reserved.Count;
            }
            catch (Exception ex) { return "cursor report failed: " + ex.GetType().Name; }
        }

        static bool Holds(CursorModePlaceCharacter m, string key)
        {
            if (m == null) return false;
            var ap = m.JobApplicant;
            return ap != null && (key == null || StaffSync.ApplicantKey(ap) == key);
        }
    }
}

namespace TpmCoop
{
    /// <summary>Run AO: the host's cursor sat in CursorModeRoomBuild for minutes during the run, and every hire pressed then never
    /// reached the cursor (238, 301, 303). A room build mode pushed while another player's action is applied would take this
    /// player's cursor away, so that push is skipped; every room build push and pop is traced with what was being applied, to
    /// find the action that leaves it.</summary>
    [HarmonyLib.HarmonyPatch(typeof(TPS.Game.CursorManager), nameof(TPS.Game.CursorManager.PushMode))]
    static class Cursor_RoomBuildPush
    {
        static bool Prefix(TPS.Game.CursorMode newMode)
        {
            try
            {
                if (newMode == null || newMode.TryCast<TPS.Game.CursorModeRoomBuild>() == null) return true;
                // run AP: BuildLogic.SellItem pushed it in replays of either player's sell (and the item repair sells too);
                // nothing applied for the session should change this player's cursor mode
                bool foreign = MuseumBridge.Applying;
                Testing.Bot.Trace("[coop] cursor: room build mode pushed" + (MuseumBridge.Applying ? " while applying " + MuseumBridge.ApplyingWhat : "")
                    + (foreign ? ": skipped (applied for the session, not this player's click)" : ""));
                return !foreign;
            }
            catch (System.Exception) { return true; }
        }
    }
}

namespace TpmCoop.Actions
{
    /// <summary>Runs AY-BC: some host hires queued Staff/Hire (OnStaffHire pushes a CursorModePlaceCharacter) yet five frames later
    /// the cursor was back on Select with the applicant still in the pool. These trace who ends a new hire's cursor early, with the
    /// managed callers (a co-op path shows there; a game path shows only the trampoline).</summary>
    [HarmonyLib.HarmonyPatch(typeof(TPS.Game.CursorModePlaceCharacter), nameof(TPS.Game.CursorModePlaceCharacter.AbortPickup))]
    static class Hire_AbortTrace
    {
        static void Prefix(TPS.Game.CursorModePlaceCharacter __instance, bool __0) { HireCursorTrace.Log(__instance, "AbortPickup(" + __0 + ")"); }
    }

    [HarmonyLib.HarmonyPatch(typeof(TPS.Game.CursorModePlaceCharacter), nameof(TPS.Game.CursorModePlaceCharacter.RequestExit))]
    static class Hire_ExitTrace
    {
        static void Prefix(TPS.Game.CursorModePlaceCharacter __instance) { HireCursorTrace.Log(__instance, "RequestExit"); }
    }

    static class HireCursorTrace
    {
        /// <summary>Applicant key -> when the game last aborted a new hire's pickup (AbortPickup before any drop of ours).</summary>
        internal static readonly System.Collections.Generic.Dictionary<string, float> Aborted = new System.Collections.Generic.Dictionary<string, float>(System.StringComparer.Ordinal);

        internal static void Log(TPS.Game.CursorModePlaceCharacter m, string what)
        {
            try
            {
                if (m == null || Runner.Session == null) return;
                var ap = m.JobApplicant;
                if (ap == null) return;
                if (what.StartsWith("AbortPickup", System.StringComparison.Ordinal) && !m._exiting) Aborted[StaffSync.ApplicantKey(ap)] = Sys.Now;
                var st = new System.Diagnostics.StackTrace(2, false);
                var frames = new System.Collections.Generic.List<string>();
                for (int i = 0; i < st.FrameCount && frames.Count < 4; i++)
                {
                    var mb = st.GetFrame(i).GetMethod();
                    if (mb != null && mb.DeclaringType != null) frames.Add(mb.DeclaringType.Name + "." + mb.Name);
                }
                Testing.Bot.Trace("[coop] hire cursor of " + StaffSync.ApplicantKey(ap) + ": " + what + " (applying " + MuseumBridge.Applying
                    + ", from " + (frames.Count == 0 ? "the game" : string.Join(" < ", frames.ToArray())) + ")");
            }
            catch (System.Exception) { }
        }
    }
}
