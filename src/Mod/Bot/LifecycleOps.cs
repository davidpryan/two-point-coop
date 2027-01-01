using System;
using System.IO;
using System.Linq;
using System.Text;
using TH20;
using TwoPointCoop.Core.Coop;

namespace TwoPointCoop.Mod.Bot
{
    /// <summary>Steps for the session lifecycle (docs/LIFECYCLE.md): leave and rejoin, a killed link, quickload on the host (the client
    /// follows) and on a client (ClientLoadGuard refuses), and a check that the client's own save files are untouched. Each calls the
    /// code the UI or the game calls.</summary>
    public static class LifecycleOps
    {
        static string _savesMark;

        /// <summary>keep-solo (former client, after the host has gone for good): the banner's "Keep playing solo" button. Waits until
        /// the runner has stopped retrying, presses it, and passes once the hospital is saved as this copy's own, saves are allowed,
        /// co-op is off and the game runs. Address it with a name filter ([B]): the role is Solo by then.</summary>
        public static StepResult KeepSolo(StepCtx c)
        {
            var b = Bridge.GameBridge.Instance;
            var ctl = Settings.Ctl;
            if (b == null) return StepResult.Fail("no bridge");
            if (!c.State.ContainsKey("pressed"))
            {
                if (!ctl.Stopped || !b.CanKeepSolo)
                {
                    c.Note = "waiting for the session to end for good; stopped=" + ctl.Stopped + " canKeepSolo=" + b.CanKeepSolo + " mode=" + ctl.Mode;
                    return StepResult.Pending;
                }
                string why = LifecycleUi.KeepSolo(b, ctl);
                if (why != null) return StepResult.Fail("Keep playing solo refused: " + why);
                c.State["pressed"] = true;
                return StepResult.Pending;
            }
            if (ctl.Mode != CoopMode.Off) { c.Note = "co-op mode is still " + ctl.Mode; return StepResult.Pending; }
            if (Bridge.GameBridge.SavesBlocked) return StepResult.Fail("saves are still blocked after Keep playing solo");
            var app = Game.App;
            if (app == null || app.Level == null) return StepResult.Fail("the hospital was unloaded (Leave quit to the menu?)");
            var gt = Game.GameTime;
            if (gt != null && gt.IsPausedByUser) return StepResult.Fail("the game is still paused");
            string saved;
            if (SandboxSaveManager.CurrentSettings != null)
            {
                var h = app.SaveSystem.GetSaveForSandbox(SandboxSaveManager.CurrentSettings);
                if (h == null) return StepResult.Fail("no save for the new sandbox " + SandboxSaveManager.CurrentSettings.Name);
                saved = "sandbox " + SandboxSaveManager.CurrentSettings.DisplayName + " (" + h.FilePath + ")";
            }
            else
            {
                int slot = app.SaveSystem.CurrentSaveSlot;
                if (app.SaveSystem.LoadMetagameSaveHeaderIfExists(slot) == null) return StepResult.Fail("no career save in slot " + (slot + 1));
                saved = "career slot " + (slot + 1);
            }
            return StepResult.Pass("own solo game, saved as " + saved + "; level " + app.Level.UniqueID);
        }

        /// <summary>leave-session (client): the co-op window's Leave button. A client in the host's hospital goes to the main menu
        /// without saving. Passes at the main menu. Address it with a name filter ([B]) from here on: the role is Solo afterwards.</summary>
        public static StepResult Leave(StepCtx c)
        {
            if (Settings.Role == Role.Host) return StepResult.Skip("host: use stop-hosting scenarios elsewhere");
            if (c.First)
            {
                if (Settings.Role == Role.Solo) return StepResult.Fail("not in a session");
                Settings.Ctl.Leave();
                return StepResult.Pending;
            }
            c.Note = "waiting for the main menu; mode=" + Settings.Ctl.Mode + " role=" + Settings.Role;
            return Settings.Ctl.Mode == CoopMode.Off && Ops.AtMainMenu() && Net.CoopRunner.Session == null ? StepResult.Pass("left, at the main menu") : StepResult.Pending;
        }

        /// <summary>join-host: the Join button with the address from coop.cfg (ip, port). Follow with wait-session.</summary>
        public static StepResult JoinHost(StepCtx c)
        {
            if (Settings.Role == Role.Host) return StepResult.Skip("host");
            // password=<pw|none>: join with that lobby password (kept for later joins); expect=refused: pass once the host refuses
            // (wrong password; the reason is in the message log), fail if this copy gets in
            bool wantRefusal = string.Equals(c.Line.Opt("expect"), "refused", StringComparison.OrdinalIgnoreCase);
            if (c.First)
            {
                string pw = c.Line.Opt("password");
                if (pw.Length > 0) Settings.Password = pw == "none" ? "" : pw;
                c.State["mark"] = MessageLog.Seq;
                string err;
                if (!Settings.Ctl.TryJoin(LinkKind.Tcp, Settings.HostIp, Settings.Port, out err)) return wantRefusal ? StepResult.Pass("join refused at once: " + err) : StepResult.Fail("join refused: " + err);
                if (!wantRefusal) return StepResult.Pass("joining " + Settings.HostIp + ":" + Settings.Port);
                return StepResult.Pending;
            }
            int keep = MessageLog.Mark; MessageLog.Mark = c.Get<int>("mark");
            string why = MessageLog.Find("refused|rejected|password|wrong", null);
            MessageLog.Mark = keep;
            if (why != null) return StepResult.Pass("refused as expected: " + why);
            var s = Net.CoopRunner.Session;
            if (s != null && s.State == ClientState.Active) return StepResult.Fail("joined although a refusal was expected");
            c.Note = "waiting for the host's refusal";
            return StepResult.Pending;
        }

        /// <summary>kill-link (client): closes the connection with no goodbye. The runner then reconnects as after a lost link.
        /// when=loading [after=S]: wait until this copy is loading the host's level (the join flow's App.LoadLevel ran and the game's
        /// load coroutine runs), then cut min(S, 0.2) seconds into it (S41-L2: on a fast link the whole load takes under 2 s, so a
        /// cut S=2 s in missed it; after= is only an upper bound now). Fails when the load ends before the cut. Give it a timeout that covers the save transfer (timeout=300).</summary>
        public static StepResult KillLink(StepCtx c)
        {
            bool whenLoading = string.Equals(c.Line.Opt("when"), "loading", StringComparison.OrdinalIgnoreCase);
            // right after join-host the runner may not have taken the join yet (role still Solo): only the host skips then
            if (whenLoading ? Settings.Role == Role.Host : Settings.Role != Role.Client) return StepResult.Skip("client only");
            if (!whenLoading)
                return Net.CoopRunner.KillLink() ? StepResult.Pass("connection killed") : StepResult.Fail("no connection to kill");
            var app = Game.App;
            bool inFlight = Bridge.GameBridge.JoinLevelLoadInFlight, loading = app != null && app.IsLoading;
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (!c.State.ContainsKey("seen"))
            {
                if (!inFlight || !loading) { c.Note = "waiting for the host's level load to start here; in flight=" + inFlight + " loading=" + loading + "; " + Net.CoopRunner.Phase; return StepResult.Pending; }
                c.State["seen"] = now;
                Log.Write("[coop] test bot: the host's level load started here; cutting the link in " + CutDelay(c).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s");
            }
            if (!inFlight || !loading) return StepResult.Fail("the level load ended before the cut (in flight=" + inFlight + " loading=" + loading + ")");
            float into = now - c.Get<float>("seen");
            if (into < CutDelay(c)) { c.Note = "loading the host's level, " + into.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s in"; return StepResult.Pending; }
            if (!Net.CoopRunner.KillLink()) return StepResult.Fail("loading the host's level but no connection to kill (" + Net.CoopRunner.Phase + ")");
            Log.Write("[coop] test bot: LINK CUT DURING THE CLIENT'S LEVEL LOAD (" + into.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s into the load)");
            return StepResult.Pass("connection killed during the client's level load, " + into.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s in");
        }

        /// <summary>kill-link when=loading: seconds into the load before the cut (after=, default 2, clamped to 0.2).</summary>
        static float CutDelay(StepCtx c) { return Math.Min(Math.Max(0f, (float)c.Line.OptNum("after", 2)), 0.2f); }

        /// <summary>wait-clients N (host): exactly N clients Active (0 = the dropped client is gone and the host still runs).</summary>
        public static StepResult WaitClients(StepCtx c)
        {
            if (Settings.Role != Role.Host) return StepResult.Skip("host only");
            var s = Net.CoopRunner.Session;
            if (s == null) return StepResult.Fail("no co-op session");
            int want = (int)c.Line.OptNum("n", c.Line.Arg(0).Length > 0 ? int.Parse(c.Line.Arg(0)) : 1);
            int have = s.ActivePlayers.Count;
            c.Note = have + " active, want " + want;
            return have == want ? StepResult.Pass(have + " client(s) active") : StepResult.Pending;
        }

        /// <summary>wait-reload (client): the host loaded something; this copy leaves Active or the level, then is Active in a level again.</summary>
        public static StepResult WaitReload(StepCtx c)
        {
            if (Settings.Role != Role.Client) return StepResult.Skip("client only");
            var s = Net.CoopRunner.Session;
            if (c.First) c.State["lvl"] = Ops.InLevel() ? Game.App.Level : null;
            bool ready = s != null && s.State == ClientState.Active && Ops.InLevel();
            bool changed = !ready || !ReferenceEquals(Game.App.Level, c.State["lvl"]);
            if (changed) c.State["seen"] = true;
            bool seen = c.Get<bool>("seen");
            c.Note = (seen ? "reloading" : "waiting for the host's load to reach this copy") + "; " + Net.CoopRunner.Phase;
            return seen && ready && !Game.App.IsLoading ? StepResult.Pass("reloaded into the host's level") : StepResult.Pending;
        }

        /// <summary>sandbox-apply (client, in the host's sandbox): what the town map's sandbox menu does when settings are applied to the
        /// running level, SandboxMenu.ApplyAndSaveSettings with a changed patient arrival rate. Guard_ClientSandboxApply must refuse it
        /// (toast "Only the host can change this sandbox's settings"): the refusal counter rises, the call returns false and the level's
        /// arrival multiplier stays. The settings field is put back afterwards. Follow it with a barrier and expect-no-resync.</summary>
        static float ArrivalMultiplier(App app)
        {
            // the property's getter is private (CharacterManager.PatientArrivalRateMultiplier { private get; set; })
            var pi = typeof(CharacterManager).GetProperty("PatientArrivalRateMultiplier", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            return (float)pi.GetGetMethod(true).Invoke(app.Level.CharacterManager, null);
        }

        public static StepResult SandboxApply(StepCtx c)
        {
            if (Settings.Role != Role.Client) return StepResult.Skip("client only (the host's apply resyncs every client)");
            var app = Game.App;
            if (!Ops.InLevel()) return StepResult.Fail("not in a level");
            if (c.First)
            {
                SandboxSettings st = SandboxSaveManager.CurrentSettings;
                if (st == null) return StepResult.Fail("no current sandbox settings (is the host in a career?)");
                var mi = typeof(SandboxMenu).GetMethod("ApplyAndSaveSettings", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                if (mi == null) return StepResult.Fail("SandboxMenu.ApplyAndSaveSettings not found");
                SandboxMenu menu = null;
                if (typeof(UnityEngine.Object).IsAssignableFrom(typeof(SandboxMenu)))
                {
                    var all = UnityEngine.Resources.FindObjectsOfTypeAll(typeof(SandboxMenu));
                    if (all != null && all.Length > 0) menu = all[0] as SandboxMenu;
                }
                if (menu == null) menu = (SandboxMenu)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(SandboxMenu));
                float rate = st.PatientArrivalRate;
                float live = ArrivalMultiplier(app);
                object oldField = TwoPointCoop.Mod.Bridge.Refl.Get(menu, "_settings");
                int before = TwoPointCoop.Mod.Bridge.GameBridge.LoadRefusals;
                object res;
                try
                {
                    TwoPointCoop.Mod.Bridge.Refl.Set(menu, "_settings", st);
                    st.PatientArrivalRate = rate + 0.5f;
                    var ps = mi.GetParameters();
                    var args = new object[ps.Length];
                    for (int k = 0; k < ps.Length; k++) args[k] = ps[k].ParameterType.IsValueType ? Activator.CreateInstance(ps[k].ParameterType) : null;
                    res = mi.Invoke(menu, args);
                }
                catch (Exception ex) { return StepResult.Fail("ApplyAndSaveSettings threw " + (ex.InnerException ?? ex).GetType().Name + " (the guard let it through?)"); }
                finally
                {
                    st.PatientArrivalRate = rate;
                    try { TwoPointCoop.Mod.Bridge.Refl.Set(menu, "_settings", oldField); } catch (Exception) { }
                }
                int n = TwoPointCoop.Mod.Bridge.GameBridge.LoadRefusals - before;
                if (n < 1) return StepResult.Fail("not refused (result " + res + ")");
                if (res is bool && (bool)res) return StepResult.Fail("refused but returned true");
                c.State["live"] = live;
                return StepResult.Pending;
            }
            if (c.Elapsed < 3f) return StepResult.Pending;
            float was = c.Get<float>("live"), now = ArrivalMultiplier(app);
            if (Math.Abs(was - now) > 0.0001f) return StepResult.Fail("arrival multiplier changed " + was + " -> " + now);
            return StepResult.Pass("refused (\"" + LoadGuard.HostOwnsSandbox + "\"), arrival multiplier still " + now);
        }

        /// <summary>quickload: App.QuickLoad, what the quickload key does. Host: the level is replaced (passes once the new level is up).
        /// Client: ClientLoadGuard must refuse it (and App.Load, GameMode.RestartLevel): the refusal counter rises and the level stays.</summary>
        public static StepResult QuickLoad(StepCtx c)
        {
            if (c.First && !Ops.InLevel()) return StepResult.Fail("not in a level");
            var app = Game.App;
            bool client = Settings.Role == Role.Client;
            if (c.First)
            {
                c.State["lvl"] = app.Level; c.State["ref"] = TwoPointCoop.Mod.Bridge.GameBridge.LoadRefusals;
                app.QuickLoad();
                if (client)
                {
                    try { app.Load(app.SaveSystem.MostRecentSave); } catch (Exception ex) { return StepResult.Fail("Load threw " + ex.GetType().Name); }
                    try { app.GameMode.RestartLevel(); } catch (Exception ex) { return StepResult.Fail("RestartLevel threw " + ex.GetType().Name); }
                }
                return StepResult.Pending;
            }
            var old = c.State["lvl"];
            if (client)
            {
                int n = TwoPointCoop.Mod.Bridge.GameBridge.LoadRefusals - c.Get<int>("ref");
                c.Note = n + " refusal(s)";
                if (c.Elapsed < 5f) return StepResult.Pending;     // give a wrongly allowed load time to start
                if (app.IsLoading || !ReferenceEquals(app.Level, old)) return StepResult.Fail("a load started on the client (" + n + " refusals)");
                return n >= 3 ? StepResult.Pass("refused " + n + " times, level unchanged") : StepResult.Fail("only " + n + " of 3 refusals");
            }
            c.Note = app.IsLoading ? "loading" : "waiting for the load to start (is there a quicksave?)";
            if (!app.IsLoading && ReferenceEquals(app.Level, old) && c.Elapsed > 20f) return StepResult.Fail("QuickLoad did nothing (no recent save?)");
            if (app.IsLoading || app.Level == null || ReferenceEquals(app.Level, old) || !Ops.InLevel()) return StepResult.Pending;
            int bal = Game.Level.FinanceManager.Balance;
            // not-money=N: the balance set after the quicksave must be gone (the save's own state came back)
            string notMoney = c.Line.Opt("not-money");
            if (notMoney != "" && notMoney == bal.ToString(System.Globalization.CultureInfo.InvariantCulture)) return StepResult.Fail("level reloaded but the balance is still " + bal + " (not the saved one)");
            return StepResult.Pass("level reloaded from the quicksave, balance " + bal);
        }

        static string _qsHash;
        static int _qsSeq;

        /// <summary>S48-3 quicksave-refused (client): presses the pause menu's Quicksave (PauseMenu wires the button to
        /// App.QuickSaveDeferred, the same handler the options menu uses) while in the host's hospital. Passes once the refusal toast
        /// (LoadGuard.NoClientSaves, shown by GameBridge.NoteSaveRefused from the Bridge_QuickSaveDeferred prefix) has appeared and, 2 s
        /// after the press, no file under SaveSystem.SaveLocation was added, removed or rewritten.</summary>
        public static StepResult QuickSaveRefused(StepCtx c)
        {
            if (Settings.Role != Role.Client) return StepResult.Skip("client step (role " + Settings.Role + ")");
            if (!Ops.InLevel()) return StepResult.Fail("not in a level");
            if (c.First)
            {
                _qsHash = SavesHash();
                _qsSeq = MessageLog.Seq;
                try { Game.App.QuickSaveDeferred(); }   // [IL] the pause menu button's listener (PauseMenu.cs:48)
                catch (Exception ex) { return StepResult.Fail("QuickSaveDeferred threw " + ex.GetType().Name + ": " + ex.Message); }
            }
            string toast = MessageLog.FindSince(_qsSeq, "saving off someone else's game", "toast");
            if (toast == null)
            {
                c.Note = "no refusal toast yet; shown since the press: " + MessageLog.RecentSince(_qsSeq, 4);
                return c.Elapsed > 10f ? StepResult.Fail("no refusal toast 10 s after the quicksave press (was the save let through?)") : StepResult.Pending;
            }
            if (c.Elapsed < 2f) { c.Note = "toast seen; checking the save files 2 s after the press"; return StepResult.Pending; }
            return SavesHash() == _qsHash ? StepResult.Pass(toast + "; save files unchanged")
                                          : StepResult.Fail("the refusal toast was shown but a save file changed: " + toast);
        }

        static string SavesHash()
        {
            var sb = new StringBuilder();
            string dir = SaveSystem.SaveLocation;
            if (Directory.Exists(dir))
                foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
                {
                    var fi = new FileInfo(f);
                    sb.Append(f.Substring(dir.Length)).Append('|').Append(fi.Length).Append('|').Append(fi.LastWriteTimeUtc.Ticks).Append('\n');
                }
            return sb.ToString();
        }

        /// <summary>saves-mark: remember this copy's save files (name, size, time).</summary>
        public static StepResult SavesMark(StepCtx c)
        {
            _savesMark = SavesHash();
            return StepResult.Pass(_savesMark.Split('\n').Length - 1 + " save file(s) under " + SaveSystem.SaveLocation);
        }

        /// <summary>expect-saves-unchanged: no file added, removed or rewritten since saves-mark (client: the host's data is never saved here).</summary>
        public static StepResult SavesUnchanged(StepCtx c)
        {
            if (_savesMark == null) return StepResult.Fail("no saves-mark before this");
            string now = SavesHash();
            return now == _savesMark ? StepResult.Pass("save files unchanged") : StepResult.Fail("save files changed since saves-mark");
        }
    }
}
