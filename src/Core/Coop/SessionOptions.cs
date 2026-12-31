using System;

namespace TwoPointCoop.Core.Coop
{
    public enum ClientState { Idle, Connecting, Handshake, Loading, Active, Closed }

    public sealed class SessionOptions
    {
        public string Name = "Player";
        /// <summary>Stable id of this player across reconnects (Steam id); "" = use the name. The same key gets the same player index back.</summary>
        public string PlayerKey = "";
        /// <summary>Which run of the game this is (random per process). Sent in the Hello so that, without a PlayerKey, the host
        /// can tell a namesake on another computer (a new player) from this copy reconnecting (which replaces its old connection).</summary>
        public string RunId = ProcessRunId;
        public static readonly string ProcessRunId = Guid.NewGuid().ToString("N").Substring(0, 12);
        /// <summary>Client: this installation's random id (InstallId.LoadOrCreate), so a host that removed this player knows them after a restart. "" = none.</summary>
        public string InstallId = "";
        public string ModVersion = "0.1.0";
        public string Os = "";
        /// <summary>Host + clients. The plan targets 4.</summary>
        public int MaxPlayers = 4;
        public double HostStateHz = 4, EntityHz = 2, CursorHz = 10, DigestSeconds = 1;
        /// <summary>Consecutive digest mismatches of one client before the host sends it a fresh snapshot.</summary>
        public int DesyncLimit = 3;
        /// <summary>A difference in a "slow.*" digest key (state each copy changes on its own clock, SlowKeys.cs) counts only after it has
        /// lasted this many seconds.</summary>
        public double SlowKeySeconds = 30;
        public double MinResyncSeconds = 5;
        /// <summary>A client out of step again with the same keys within this many seconds of finishing a resync load counts as a
        /// resync that did not help. Live 2026-12-15 (Museum run R): the host resynced a client twice within 6 s for the same n.staff
        /// difference and the client died in the second load. Each repeat holds the next automatic resync back: RepeatResyncWait
        /// seconds after the last load, doubling up to RepeatResyncMaxWait. A client's own resync request is not held.</summary>
        public double RepeatResyncWindow = 20, RepeatResyncWait = 30, RepeatResyncMaxWait = 300;
        /// <summary>How often the host looks for a change of its metagame progress (career/sandbox unlocks, kudosh, stars) to send to clients.</summary>
        public double MetaSeconds = 2;
        public double ActionSeconds = 10, LoadTimeoutSeconds = 120;
        /// <summary>Host: after a level change, how long a client may wait for the host's save of the new level when the game cannot
        /// give it at once (Two Point Museum saves asynchronously: the first request starts the save, a later one gets it). The host
        /// asks again every second; past this the client is dropped (it reconnects and joins).</summary>
        public double SaveWaitSeconds = 60;
        /// <summary>
        /// A link that has carried nothing for this long while both sides are in the level is taken as dead (a router that
        /// rebooted, a NAT that forgot the connection, a laptop that slept): the host drops that player, a client closes and
        /// its runner reconnects. Over the internet TCP may take minutes to notice by itself, Steam about 10-20 s. Clients
        /// send a heartbeat every second and the host its state 4 times a second, so normal play is never near it; it is
        /// not counted while the host is away from its level or a player loads. 0 = never.
        /// </summary>
        public double SilenceSeconds = 30;
        /// <summary>Lobby password. Host: "" = none, else a joiner must prove it knows it (SessionAuth: a one-time challenge, the
        /// password itself never travels). Client: what to answer with.</summary>
        public string Password = "";
        /// <summary>A client asks the host for a resync when the ordered stream has a gap this long.</summary>
        public double GapSeconds = 5;
        /// <summary>Client: a confirmed action that fails to replay here leaves this copy different from the host's in a way the
        /// digest (counts only) may never see, so the client asks for a resync, at most once per this many seconds. 0 = never.</summary>
        public double ReplayResyncSeconds = 30;
        /// <summary>A client whose link has more than this waiting to be sent (it is not reading, or cannot keep up) is dropped. 0 = never.</summary>
        public long MaxBacklogBytes = 8L * 1024 * 1024;
        public bool AllowOtherModVersion;
        /// <summary>Host: a joiner may own content packs the host lacks (its game takes the host's level as it is). Missing one the host has is refused either way.</summary>
        public bool JoinerMayHaveMoreDlc;
        /// <summary>What a level is called in messages for players ("hospital", "museum").</summary>
        public string Place = "hospital";
        /// <summary>The game's own rule for which permission an action needs; null = Permissions.CategoryOf by kind. A game that sends most
        /// actions as ActionKind.GameSpecific must give one, or the permission switches would not hold those back.</summary>
        public Func<PlayerAction, PermCategory> CategoryOf;
        /// <summary>The game's words for a permission ("build, edit or sell ..."), for refusals; null = Permissions.Describe.</summary>
        public Func<PermCategory, string> DescribeCategory;
        /// <summary>Decision domains sent at once even while the host applies an action. Every other decision made inside an apply goes out right
        /// after that action (the order the host lived through). For decisions the action itself depends on, such as a number the host gives an
        /// existing object that the action then carries (Hospital: "roomid").</summary>
        public string[] DecisionsBeforeAction = new string[0];
        /// <summary>Host: the room (NetId) a player edits by the game side's edit locks, 0 = none; shown to everyone (PlayerInfo.EditRoom). Null: the game has no such locks, each player says it themselves.</summary>
        public Func<int, long> EditRoomOf;
        public bool PauseDuringJoin = true;
        /// <summary>Host: when a player whose join holds the game paused loses the link (or is dropped with a "try again"), the join pause
        /// stays up to this many seconds for them to come back; the returning player's new join takes it over. 0 (the default) resumes at
        /// once, as before. A player who left on purpose (Bye) or was removed by the host never holds it.</summary>
        public double JoinPauseGraceSeconds = 0;
        /// <summary>Host: send the join snapshot deflated when it gets much smaller (protocol 2 peers only; always, there is no other kind).</summary>
        public bool PackSave = true;
        public int ChunkBytes = Protocol_ChunkBytes;
        public int ChunksPerUpdate = 4;
        public const int Protocol_ChunkBytes = 64 * 1024;
        public Action<string> Log;
    }
}
