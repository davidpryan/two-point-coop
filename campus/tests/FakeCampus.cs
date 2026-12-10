using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using TpcCoop;
using TwoPointCoop.Core.Coop;

/// <summary>A pretend Two Point Campus for the game-free tests: money, time, a tuition fee, a course list and a student count
/// from a host-only yearly intake. The "player" methods behave like the game's own UI code with an intercept in front:
/// they ask the bridge's Gate first and only change local state when the gate lets them.</summary>
sealed class FakeCampus : ICampusGame
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public readonly string Name;
    public CampusBridge Bridge;
    public ValueFeature Tuition;

    public bool InLevelFlag = true;
    public long Money = 50000;
    public int Speed = 1;
    public bool Paused;
    public long Fee = 9000;
    public readonly List<string> Courses = new List<string>();
    public int Students;
    public int Year = 1;
    public int Loads;
    readonly Random _rng;

    public FakeCampus(string name, int seed)
    {
        Name = name;
        _rng = new Random(seed);
        Bridge = new CampusBridge(this);
        Tuition = new ValueFeature("tuition", () => Fee, v => Fee = v, 0, 50000);
        Bridge.Add(Tuition);
        Bridge.Add(new OpFeature("courses", d => { d["courses"] = string.Join("|", Courses.ToArray()); })
            .With("course.add", AddCourse));
        Bridge.Table.OnDecision("intake", (subj, occ, payload) => { Students += BitConverter.ToInt32(payload, 0); });
        Bridge.Add(new OpFeature("students", d => { d["students"] = Students.ToString(Inv); }));
    }

    // ---- ICampusGame
    public bool InLevel { get { return InLevelFlag; } }
    public string LevelId { get { return "freshleigh"; } }
    public string GameVersion { get { return "test-1"; } }
    public IList<string> OwnedDlc { get { return new List<string>(); } }
    public long Balance { get { return Money; } set { Money = value; } }
    public int SpeedIndex { get { return Speed; } set { Speed = value; } }
    public bool PausedByUser { get { return Paused; } set { Paused = value; } }
    public void ReadCalendar(out int year, out int month, out int day) { year = Year; month = 9; day = 1; }
    public int Rating { get { return 2; } }

    public byte[] SaveLevel()
    {
        var s = string.Join("\n", new[] { Money.ToString(Inv), Speed.ToString(Inv), Paused ? "1" : "0", Fee.ToString(Inv), Students.ToString(Inv), string.Join("|", Courses.ToArray()) });
        return Encoding.UTF8.GetBytes(s);
    }

    public void LoadLevel(byte[] save, Action<bool> done)
    {
        var l = Encoding.UTF8.GetString(save).Split('\n');
        Money = long.Parse(l[0], Inv); Speed = int.Parse(l[1], Inv); Paused = l[2] == "1"; Fee = long.Parse(l[3], Inv);
        Students = int.Parse(l[4], Inv);
        Courses.Clear(); if (l[5].Length > 0) Courses.AddRange(l[5].Split('|'));
        InLevelFlag = true; Loads++;
        done(true);
    }

    // ---- what the game's own code would do (the intercept is the Gate call)
    public void PlayerTogglePause() { if (!Bridge.Gate(ActionKind.SetPause, "paused", Paused ? "0" : "1")) Paused = !Paused; }
    public void PlayerSetSpeed(int i) { if (!Bridge.Gate(ActionKind.SetSpeed, "index", i.ToString(Inv))) { Paused = false; Speed = i; } }
    public void PlayerSetTuition(long v) { if (!Tuition.Request(Bridge, v)) Fee = v; }
    public void PlayerAddCourse(string c)
    {
        if (Bridge.GateOp("course.add", "course", c)) return;
        string why; if (!CanAdd(c, out why)) return;
        Courses.Add(c); Money -= 5000;
    }

    bool CanAdd(string c, out string why)
    {
        why = null;
        if (Courses.Contains(c)) why = c + " is already taught";
        else if (Money < 5000) why = "not enough money";
        return why == null;
    }

    bool AddCourse(PlayerAction a, bool replay, out string refuse)
    {
        string c = a.Get("course");
        if (!replay && !CanAdd(c, out refuse)) return false;
        refuse = null;
        if (!Courses.Contains(c)) Courses.Add(c);
        Money -= 5000;
        return true;
    }

    /// <summary>The game's yearly intake, a host-only random outcome: the host rolls and emits it; a client's own roll is blocked.</summary>
    public void NewYear()
    {
        Year++;
        if (Bridge.BlockLocalGeneration) return;
        int n = 20 + _rng.Next(30);
        Students += n;
        Bridge.Emit("intake", "year" + Year, BitConverter.GetBytes(n));
    }

    public string DigestText()
    {
        return string.Join(",", Bridge.Digest().OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value).ToArray());
    }
}
