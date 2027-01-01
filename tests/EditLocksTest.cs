using System;
using TwoPointCoop.Core.Coop;

/// <summary>The per-room edit lock table (src/Core/Coop/EditLocks.cs).</summary>
static class EditLocksTest {
    static int failed;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + "[editlocks] " + what); if (!ok) failed++; }
    static string Name(int p) { return p == 0 ? "Host" : p == 1 ? "Ann" : null; }

    public static int Run() {
        try {
            var t = new EditLocks(); int h;
            Check(t.TryAcquire(7, 1, out h) && h == 1 && t.HolderOf(7) == 1 && t.RoomOf(1) == 7, "a free room is taken");
            Check(t.TryAcquire(7, 1, out h), "taking it again is fine");
            Check(!t.TryAcquire(7, 0, out h) && h == 1, "another player is refused and told who holds it");
            Check(t.Check(7, 0, Name) == "Ann is editing this room", "refusal text names the holder");
            Check(t.Check(7, 1, Name) == null && t.Check(8, 0, Name) == null, "the holder and other rooms pass");
            Check(new EditLocks().Check(1, 0, null) == null, "an empty table passes");
            t.TryAcquire(9, 2, out h);
            Check(t.Check(9, 0, Name) == "player 3 is editing this room", "an unnamed holder falls back to the player number");
            Check(!t.Release(7, 0) && t.HolderOf(7) == 1, "only the holder can release");
            Check(t.Release(7, 1) && t.HolderOf(7) == -1, "release frees the room");
            Check(t.TryAcquire(7, 0, out h), "then the other player can take it");
            t.TryAcquire(8, 0, out h);
            Check(t.HolderOf(7) == -1 && t.RoomOf(0) == 8, "a player holds one room at a time: taking a new one releases the old");
            t.TryAcquire(10, 3, out h); t.TryAcquire(11, 1, out h);
            var freed = t.ReleaseAll(3);
            Check(freed.Count == 1 && freed[0] == 10 && t.HolderOf(10) == -1 && t.HolderOf(11) == 1, "a leaving player frees its room only");
            t.Forget(11); Check(t.HolderOf(11) == -1, "a deleted room is forgotten");
            t.Clear(); Check(t.Count == 0, "clear empties");
            // S41-L1: a lock request racing another player's change of the room is refused
            t.NoteChange(5, 0, 100.0);
            Check(t.RecentChange(5, 1, 100.5, Name) == "Host just changed this room", "a change just now refuses another player's lock");
            Check(t.RecentChange(5, 0, 100.5, Name) == null, "the player's own change does not");
            Check(t.RecentChange(5, 1, 100.0 + EditLocks.RaceWindow + 0.1, Name) == null, "an older change does not");
            Check(t.RecentChange(6, 1, 100.5, Name) == null, "another room does not");
            t.Forget(5); Check(t.RecentChange(5, 1, 100.5, Name) == null, "forget drops the change");
        } catch (Exception ex) { Check(false, "unexpected exception " + ex); }
        Console.WriteLine(failed == 0 ? "EDITLOCKS PASSED" : "EDITLOCKS: " + failed + " FAILED");
        return failed;
    }
}
