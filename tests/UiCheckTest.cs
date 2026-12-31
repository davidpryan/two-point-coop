using System;
using TwoPointCoop.Core.Coop;

/// <summary>The bot's walk through the co-op window: passes on a healthy interface and names each thing that can be wrong.</summary>
static class UiCheckTest
{
    static int failed;
    static void Check(bool ok, string what) { if (!ok) failed++; Console.WriteLine((ok ? "ok   " : "FAIL ") + "[uicheck] " + what); }

    sealed class Fake
    {
        public bool Open, Chat, Keys, Live = true, Draws = true, StuckKeys, NoKeys;
        public int Errors; public string Fit, ErrorAt = "", IgnoreAt = "";
        public string Seen = "";
        public UiCheckHost Host()
        {
            return new UiCheckHost
            {
                Show = p =>
                {
                    Seen += p + " ";
                    if (p == ErrorAt) Errors++;
                    if (p == IgnoreAt) return;
                    if (p == "window") Open = true; else if (p == "closed") { Open = false; if (!StuckKeys) Keys = false; }
                    if (p == "chat" || p == "key") Keys = !NoKeys;
                    if (p == "chat") Chat = true;
                    if (p == "nochat") Chat = false;
                    if ((p == "nochat" || p == "nokey") && !StuckKeys) Keys = false;
                },
                WindowOpen = () => Open, ChatOpen = () => Chat, Errors = () => Errors, Drawing = () => Draws, Fit = () => Fit, KeysHeld = () => Keys, Live = () => Live,
            };
        }
        public string Run(out UiCheck c)
        {
            c = new UiCheck(Host());
            for (double t = 0; t < 30; t += 0.05) { string r = c.Step(t); if (r != null) return r; }
            return "never ends";
        }
        public string Run() { UiCheck c; return Run(out c); }
    }

    public static int Run()
    {
        failed = 0;
        UiCheck c;
        Check(new Fake { Errors = 3 }.Run(out c) == "" && c.Done == "window help settings key nokey closed chat nochat", "a healthy interface passes, old errors do not count: " + c.Done);
        Check(new Fake { Live = false }.Run(out c) == "" && c.Done.EndsWith("closed"), "without a session the chat is left out: " + c.Done);
        Check(new Fake { StuckKeys = true }.Run().Contains("still held back"), "keys that stay held are found");
        Check(new Fake { NoKeys = true }.Run().Contains("still gets the keys"), "keys that reach the game are found");
        Check(new Fake { ErrorAt = "help" }.Run().StartsWith("help: 1 drawing error"), "an error names its part");
        Check(new Fake { Draws = false }.Run().Contains("nothing is drawn"), "no drawing");
        Check(new Fake { Fit = "too tall" }.Run() == "window: too tall", "a window that does not fit");
        Check(new Fake { IgnoreAt = "closed" }.Run().Contains("still open"), "a window that does not close");
        var f = new Fake { IgnoreAt = "chat" };
        Check(f.Run().Contains("not open") && f.Seen.EndsWith("nokey nochat closed ") && !f.Open, "a chat box that does not open; the interface is closed again after a failure");
        var m = new CostMeter("part");
        m.Begin(1); m.Begin(1); m.End(); m.End(); m.Add(2); m.Begin(1); m.End(); m.Add(2);
        Check(m.Frames == 1 && m.Average >= 4 && m.Average < 6, "several runs in a frame are one frame: " + m);
        m.Begin(2); m.Add(20); m.End();
        Check(m.Frames == 2 && m.Slow == 1 && m.Worst >= 20 && m.Average >= 12, "the worst and the slow frames: " + m);
        m.Reset(); m.End();
        Check(m.Frames == 0 && m.Average == 0 && m.Worst == 0 && m.Slow == 0, "reset inside a frame: " + m);
        Console.WriteLine(failed == 0 ? "UICHECK PASSED" : "UICHECK: " + failed + " FAILED");
        return failed;
    }
}
