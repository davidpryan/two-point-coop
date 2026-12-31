using System;
using System.Collections.Generic;
using TwoPointCoop.Core.Net;

// The contract between the game-free session (src/Core/Coop, owned by the session code) and the
// game side (src/Mod/Bridge, which implements IGameBridge against Two Point Hospital).
// Keep it free of UnityEngine and game types. Change it only in its own small PR.
namespace TwoPointCoop.Core.Coop
{
    public enum Role { Solo, Host, Client }

    /// <summary>Every player-initiated change that must go to the host first (request first, change nothing
    /// locally: Kingmaker lesson 1). Pause and speed are actions too: any player may ask.</summary>
    public enum ActionKind
    {
        BuildRoom, EditRoom, DeleteRoom,
        PlaceItem, MoveItem, SellItem,
        BuyPlot, SellPlot,
        HireStaff, FireStaff, SetSalary, TrainStaff, PromoteStaff, AssignStaffJob,
        SetPrice, StartCampaign, TakeLoan, RepayLoan, AssignResearch,
        SetSpeed, SetPause,
        RoomCosmetic, OpenCloseRoom,
        // appended (never renumber): policy, challenge notice/debrief answers, plot challenge start
        HospitalPolicy, ChallengeResponse, PlotChallenge,
        // a game-specific action (Two Point Museum: expeditions, exhibits, tours...): Args["op"] names it
        GameSpecific,
        // appended (never renumber): player choices on sim objects (src/Mod/Bridge/Sim)
        PatientSendHome, Vaccinate,
        // appended: room edit lock (acquire/release), item repair/upgrade buttons, "who can use this room" toggles, staff resignation,
        // staff/patient/room rename, robo-janitor kit (select = request, spawn = the host's result)
        EditLock, ItemMaintenance, RoomWhoCanUse, StaffResign, RenameCharacter, RoboJanitor,
        // appended (W5/W6): patient orders (send for treatment, decision letters, queue moves; Args["order"] names it), optional objective offers
        PatientOrder, ObjectiveAccept,
        // appended: room settings (high-priority jobs, extra staff, use type, era, queue order; Args setting/value absolute), DLC actions (Args op)
        RoomSetting, DlcAction,
        // appended: staff management (src/Mod/Bridge/StaffManagement.cs): job exclusions, work-life balance, applicant reject, break toggle, outfits
        StaffJobs, StaffWorkLife, RejectApplicant, StaffBreak, StaffOutfit,
        // appended: a client's kudosh purchase (Args token = "Type|asset name", the career mirror's token); the host spends and unlocks
        KudoshUnlock,
    }

    /// <summary>One requested action. Objects are named by NetId (host-assigned), never by the game's Entity.ID.
    /// Args holds small typed values as strings (invariant culture); Blob carries a serialized payload such as a
    /// room blueprint.</summary>
    public class PlayerAction
    {
        public int Player;            // peer index, 0 = host
        public long RequestId;        // unique per player, for idempotent Hostask handling
        public ActionKind Kind;
        public Dictionary<string, string> Args = new Dictionary<string, string>(StringComparer.Ordinal);
        public byte[] Blob;

        public string Get(string k, string dflt = "") { string v; return Args.TryGetValue(k, out v) ? v : dflt; }
    }

    /// <summary>A request of this client the host has not answered yet, and when it was first sent (session clock).</summary>
    public struct WaitingRequest { public PlayerAction Action; public double SentAt; }

    /// <summary>State the host owns and every client mirrors (latest value wins, resent periodically).</summary>
    public class HostState
    {
        public long Epoch;            // bumps on every level load / resync
        public string LevelId = "";
        public long Balance;
        public int Year, Month, Day;
        public int SpeedIndex;
        public bool Paused;
        public int Reputation;
        public Dictionary<string, string> Extra = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>Who each player is, for cursors, names and join checks. Up to 4 players (host + 3).</summary>
    public class PlayerInfo
    {
        public int Index;             // 0 = host
        public string Name = "";
        public float CursorX, CursorY, CursorZ;
        /// <summary>Short label of what this player holds on the cursor (a staff member, an item, a room, a patient); "" = nothing. Sent as the optional "hd" field: an older peer ignores it.</summary>
        public string Held = "";
        /// <summary>What this player is doing now ("editing the GP's Office", "in the staff menu", "away"); "" = nothing special (PresenceText). Optional "do" field.</summary>
        public string Doing = "";
        /// <summary>The room (NetId) this player is editing, 0 = none. From the host's edit locks where the game has them (SessionOptions.EditRoomOf), else as that player says. For showing only. Optional "er" field.</summary>
        public long EditRoom;
        /// <summary>Round trip to the host in milliseconds (0 for the host itself, -1 = not measured yet).</summary>
        public int PingMs = -1;
        /// <summary>True while this player is still getting the host's save (not yet in step).</summary>
        public bool Loading;
        /// <summary>While Loading: how much of the save it has (0 to 100; 100 = it is opening it), -1 = not known. Optional "lp" field.</summary>
        public int LoadPercent = -1;
        /// <summary>What the host lets this player do (<see cref="PermCategory"/> flags; everything by default).</summary>
        public int Perms = (int)PermCategory.All;
        /// <summary>0 = in step, 1 = loading / resyncing, 2 = out of sync (the host's digest checks differ). Host-measured, shown to everyone.</summary>
        public int Status;
    }

    /// <summary>Implemented by the game side. Called on the Unity main thread only.</summary>
    /// <summary>Diagnostics hook: called with the differing digest keys when a compare fails (host: a client's first mismatch in a
    /// streak; client: each failed compare, throttled by the hook). The mod logs detail the digest only hashes (staff roster).</summary>
    public static class DigestDiffHook
    {
        public static System.Action<string, System.Collections.Generic.IList<string>> OnDiff;
        public static void Raise(string who, System.Collections.Generic.IList<string> keys)
        {
            var h = OnDiff; if (h == null || keys == null || keys.Count == 0) return;
            try { h(who, keys); } catch (System.Exception) { }
        }
    }

    public interface IGameBridge
    {
        bool InLevel { get; }
        string LevelId { get; }
        string GameVersion { get; }
        /// <summary>Cleaned DLC ids the save/level needs (no blanks, no duplicates), for Joincheck. Null: this copy cannot tell (nothing is compared).</summary>
        IList<string> InstalledDlc { get; }

        /// <summary>Raised by game-side intercepts when the LOCAL player tries an action. On Solo the bridge lets
        /// the game do it; on Host/Client the game-side prefix blocked it and the session decides.</summary>
        event Action<PlayerAction> LocalAction;

        /// <summary>Host: validate and perform an action (from any player) through the game's own code paths.
        /// Client: replay an action the host confirmed. Returns false with a reason if refused.</summary>
        bool Apply(PlayerAction action, bool replay, out string refuse);

        HostState ReadHostState();
        void ApplyHostState(HostState s);

        /// <summary>Host-only random or AI outcomes (patient spawn, applicant, treatment result, events), as
        /// ordered decisions keyed (domain, subject, occurrence). The client applies them in host order.</summary>
        void ApplyDecision(string domain, string subject, int occurrence, byte[] payload);

        /// <summary>Snapshot of synced entities (rooms, items, staff, patients) keyed by NetId.</summary>
        IList<EntityState> ReadEntities();
        void ApplyEntities(IList<EntityState> host);

        /// <summary>Small digest for desync detection: key -> value (balance, day, room count, staff count...).</summary>
        IDictionary<string, string> Digest();

        /// <summary>Join and resync: host saves through the game's own save code to a scratch slot and returns the
        /// bytes; client loads them (never into the player's real slots).</summary>
        byte[] SaveSnapshot();
        void LoadSnapshot(byte[] save, Action<bool> done);

        void ShowCursors(IList<PlayerInfo> players);
        PlayerInfo LocalCursor();
    }

    /// <summary>Optional, for a bridge whose snapshot is taken in two steps (Museum: the level is captured, the game writes the
    /// file asynchronously, a later SaveSnapshot returns it). SnapshotSeq: the host stream number (<c>CoopSession.Seq</c>) the
    /// bytes last returned by SaveSnapshot were captured at; -1 = "now" (the default behaviour). The host then sends JoinInfo with
    /// that number and replays the ordered stream entries numbered after it from a short backlog, so the joiner misses none (batch 32b).</summary>
    public interface ISnapshotSeq
    {
        long SnapshotSeq { get; }
    }
}
