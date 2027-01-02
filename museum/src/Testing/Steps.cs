extern alias unitycore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TPS.Game;
using TpmCoop.Ui;
using TwoPointCoop.Core.Coop;

namespace TpmCoop.Testing
{
    // digest: MuseumBridge.Digest (stream-ordered: ticket, n.*) plus balance, speed, paused read here
    /// <summary>Step vocabulary of the Museum bot (museum/AUTOTEST.md has the table). Player actions go through the same game
    /// methods a button press reaches (GameTime.IncreaseTimeScale / TogglePause, ...), so on a client the co-op patches turn them
    /// into requests exactly as for a human.</summary>
    public static partial class Steps
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly HashSet<string> Verbs = new HashSet<string>
        {
            "log", "quicksave", "quickload", "exped", "career-level", "fake-version", "draw", "focus", "wait-seconds", "new-sandbox", "ensure-career", "join", "wait-until", "wait-session", "expect-peer", "speed", "pause", "ticket",
            "digest", "expect", "expect-same-digest", "barrier", "expect-no-resync", "quit", "to-menu", "resync",
            "hire", "sell-item", "act", "pin", "unpin", "force", "fuzz", "room-plan", "leave", "window", "status", "expect-ui", "ui-ping", "wait-clients", "expect-toast", "mark", "expect-change", "hold", "include", "section", // hold runs in Bot; include/section are handled by Bot.Expand at load; never run
        };

        public static bool Known(string verb) { return Verbs.Contains(verb); }

        public static double DefaultTimeout(string verb)
        {
            switch (verb)
            {
                case "new-sandbox": return 300;
                case "ensure-career": return 300;
                case "wait-until": return 180;
                case "wait-session": return 600;
                case "barrier": return 300;
                case "hire": return 120;
                case "fuzz": return 3600;
                case "wait-clients": return 120;
                case "expect-toast": return 30;
                case "sell-item": return 60;
                case "expect-change": return 90;
                case "expect": return 120;
                case "expect-same-digest": return 30;
                case "speed": case "pause": case "ticket": return 30;
                case "quicksave": return 120;
                case "quickload": return 300;
                case "exped": return 120;
                case "career-level": return 300;
                case "to-menu": return 180;
                case "resync": return 300;
                case "wait-seconds": return 100000;
                case "hold": return 1e9;
                default: return 30;
            }
        }

        public static bool IsCritical(string verb) { return verb == "new-sandbox" || verb == "ensure-career" || verb == "join" || verb == "wait-session" || verb == "wait-until"; }
        public static bool YieldAfter(string verb) { return verb != "log" && verb != "expect" && verb != "digest"; }

        internal static bool InLevel { get { var b = MuseumBridge.Instance; return b != null && b.InLevel && MuseumBridge.Time != null; } }

        public static StepResult Run(StepCtx c)
        {
            var s = c.Line;
            switch (s.Verb)
            {
                case "log": Bot.Out("LOG " + string.Join(" ", s.Args.ToArray()).Replace("%role", Bot.Role).Replace("%name", Bot.Name)); return StepResult.Pass();
                case "quicksave": return QuickSave(c);
                case "quickload": return QuickLoad(c);
                case "exped": return Exped(c);
                case "career-level": return CareerLevel(c);
                case "fake-version": return FakeVersion(c);
                case "draw": return Draw(c);
                case "focus": return Focus(c);
                case "wait-seconds":
                    // a co-op wait is pointless once the other side is gone (its outcome is already known): end it early
                    if (Bot.Role == "host" && Sync.PeerDone != null) return StepResult.Skip(Sync.PeerDone);
                    if (Bot.Role == "client" && Runner.FatalError != null) return StepResult.Skip("co-op stopped: " + Runner.FatalError);
                    // Batch 38a: quick=M is the wait inside an "include ... quick=1" (museum-all); alone or queued it is N
                    double secs = s.Quick && s.Opts.ContainsKey("quick") ? s.OptNum("quick", Num(s.Arg(0), 1)) : Num(s.Arg(0), 1);
                    return c.Elapsed >= secs ? StepResult.Pass(s.Quick && s.Opts.ContainsKey("quick") ? "quick: " + secs.ToString("0.#", Inv) + " s" : "") : StepResult.Pending;
                case "new-sandbox": return Unattended.NewSandbox(c);
                case "ensure-career": return Unattended.EnsureCareer(c);
                case "join": return Join(c);
                case "wait-until": return WaitUntil(c);
                case "wait-session": return WaitSession(c);
                case "expect-peer": return ExpectPeer(c);
                case "speed": return Speed(c);
                case "pause": return Pause(c);
                case "ticket": return Ticket(c);
                case "hire": return Hire(c);
                case "act": return Act(c);
                case "pin": return Pin(c, true);
                case "unpin": return Pin(c, false);
                case "room-plan": return RoomPlanStep(c);
                case "force": return Force(c);
                case "fuzz": return Fuzz.Run(c);
                case "to-menu": return ToMenu(c);
                case "resync": return ResyncStep(c);
                case "leave": CoopCfg.Ctl.Leave(); return StepResult.Pass("left; " + StatusLine());
                case "window": CoopUi.WindowOpen = c.Line.Arg(0) != "close"; return StepResult.Pass("window " + (CoopUi.WindowOpen ? "open" : "closed"));
                case "status": Bot.Out("STATUS " + StatusLine()); return StepResult.Pass();
                case "expect-ui": return ExpectUi(c);
                case "ui-ping": return UiPing(c);
                case "wait-clients": return WaitClients(c);
                case "expect-toast": return ExpectToast(c);
                case "sell-item": return SellItem(c);
                case "mark": return MarkKey(c);
                case "expect-change": return ExpectChange(c);
                case "digest": Bot.Out("DIGEST " + DigestLine()); return StepResult.Pass();
                case "expect": return Expect(c);
                case "expect-same-digest": return Sync.SameDigest(c);
                case "barrier": return Sync.Barrier(c);
                case "expect-no-resync": return Sync.NoResync(c);
                case "quit": return StepResult.Pass("quitting");
                default: return StepResult.Fail("unknown step '" + s.Verb + "'");
            }
        }

        /// <summary>quicksave: LevelManager.QuickSave(), as the quick-save key does. Live coop-two: the host died right after its
        /// first QuickSave while hosting (when the client copy started), so host-idle calls it on purpose.</summary>
        static StepResult QuickSave(StepCtx c)
        {
            if (!InLevel) return StepResult.Pending;
            var lm = LevelManager.Instance;
            if (lm == null) return StepResult.Fail("no LevelManager");
            lm.QuickSave();
            return StepResult.Pass("QuickSave() returned");
        }

        /// <summary>focus off|on: GameApp.OnApplicationFocus(false/true), what Unity sends when another window (the second copy)
        /// takes the focus.</summary>
        static StepResult Focus(StepCtx c)
        {
            var app = GameApp.Instance;
            if (app == null) return StepResult.Fail("no GameApp");
            bool on = c.Line.Arg(0) != "off";
            app.OnApplicationFocus(on);
            return StepResult.Pass("OnApplicationFocus(" + (on ? "true" : "false") + ") returned");
        }

        public static double Num(string t, double dflt) { double d; return double.TryParse(t, NumberStyles.Float, Inv, out d) ? d : dflt; }

        // ---- digest (MuseumBridge.Digest: balance, speed, paused, ticket, n.rooms, n.items, n.staff, n.exped, n.loans, n.research)

        public static IDictionary<string, string> Digest()
        {
            try
            {
                var b = MuseumBridge.Instance;
                var d = b == null ? new Dictionary<string, string>() : new Dictionary<string, string>(b.Digest());
                // host-mirrored values, not in the session digest (they lag on purpose): the bot compares them with retries
                if (b != null && b.InLevel && MuseumBridge.Time != null)
                {
                    var fm = FinanceManager.Instance;
                    if (fm != null) d["balance"] = fm.Balance.ToString(Inv);
                    d["speed"] = MuseumBridge.Time.TimeScaleIndex.ToString(Inv);
                    d["paused"] = MuseumBridge.Time.IsPausedByUser ? "1" : "0";
                    try
                    {
                        long sal = 0; var sm = StaffManager.Instance;
                        var each = new List<string>();
                        if (sm != null && sm.Staff != null) foreach (var st in sm.Staff) if (StaffSync.Counted(st)) { sal += st.Salary; each.Add(GameIds.HostId(st).ToString(Inv) + ":" + st.Salary.ToString(Inv)); }
                        d["sum.salary"] = sal.ToString(Inv);
                        each.Sort(StringComparer.Ordinal);
                        d["staff.sal"] = string.Join(" ", each.ToArray());   // which staff member's salary differs (runs R-V: the client's sum is double)
                        int building = 0, owned = 0, open = 0;
                        foreach (var pl in GameIds.All<FloorAreaPlotInstance>()) { if (pl == null) continue; if (pl.IsBeingBuilt) building++; if (pl.IsBuildableUpon) owned++; }
                        foreach (var r in GameIds.All<RoomInstance>()) if (r != null && r.IsOpen) open++;
                        d["plots.building"] = building.ToString(Inv);
                        d["plots.owned"] = owned.ToString(Inv);
                        d["rooms.open"] = open.ToString(Inv);
                        // one guard per key: run AM2 had ev.sponsors, ev.adoptads and n.campaigns missing on the host only (one
                        // throw skipped the rest); a failing key now reads "err:<type>" so the copies' reasons show in the log
                        // which kinds of placed item differ when n.items drifts (run AN: the host resynced the client 5 times,
                        // "out of step again after its resync (n.items)"): placed items by class, compared in the digest step logs
                        Key(d, "n.creatures", () => DigestCounts.Creatures.ToString(Inv));
                        Key(d, "cal.month", Calendar.Months);   // batch 30d: game month (host-mirrored calendar)
                        Key(d, "items.kinds", () =>
                        {
                            var byKind = new SortedDictionary<string, int>(StringComparer.Ordinal);
                            var dir = TPS.Core.Entities.ManagedEntityDirectory._lookupLevel;
                            if (dir == null) return null;
                            foreach (var kv in dir)
                            {
                                var it = kv.Value != null ? kv.Value.TryCast<GameItemInstance>() : null;
                                if (it == null || it.FloorArea == null) continue;
                                string k = it.GetIl2CppType().Name;
                                int cnt; byKind.TryGetValue(k, out cnt); byKind[k] = cnt + 1;
                            }
                            return string.Join(",", byKind.Select(kv => kv.Key + ":" + kv.Value.ToString(Inv)).ToArray());
                        });
                        // the applicant pools (gaps U2): per-pool counts, and every applicant's name key, so a pool
                        // refresh or clear on the host that the client missed shows up before a client hire picks a ghost
                        Key(d, "n.applicants", () =>
                        {
                            var jm = JobApplicantManager.Instance;
                            if (jm == null || jm.Pools == null) return null;
                            var parts = new List<string>();
                            for (int p = 0; p < jm.Pools.Count; p++) { var pl = jm.Pools[p]; parts.Add(p.ToString(Inv) + ":" + (pl == null || pl.Applicants == null ? 0 : pl.Applicants.Count).ToString(Inv) + "/" + (pl == null || pl._jobAdvertApplicants == null ? 0 : pl._jobAdvertApplicants.Count).ToString(Inv)); }
                            return string.Join(" ", parts.ToArray());
                        });
                        Key(d, "applicants", () =>
                        {
                            var jm = JobApplicantManager.Instance;
                            if (jm == null || jm.Pools == null) return null;
                            var names = new List<string>();
                            for (int p = 0; p < jm.Pools.Count; p++)
                            {
                                var pl = jm.Pools[p]; if (pl == null || pl.Applicants == null) continue;
                                foreach (var ap in pl.Applicants) if (ap != null) names.Add(p.ToString(Inv) + "=" + StaffSync.NameKey(ap.Name));
                            }
                            names.Sort(StringComparer.Ordinal);
                            return string.Join(",", names.ToArray());
                        });
                        Key(d, "exped", ExpedDigest);
                        Key(d, "staff.lv", StaffLevels);
                        Key(d, "zones", ZonesDigest);
                        Key(d, "queues", QueuesDigest);
                        Key(d, "track.h", TrackDigest);
                        Key(d, "track.tint", TintDigest);   // batch 41a
                        Key(d, "dice", DiceDigest);   // sweep 42: each dice exhibit's shown number (dice.result)
                        Key(d, "ev.tempexhibit", () => { var tx = TemporaryExhibitManager.Instance; return tx == null ? null : tx.Offer != null ? "1" : "0"; });
                        Key(d, "ev.auction", () => { var au = AuctionsManager.Instance; return au == null ? null : au.HasActiveAuction ? "1" : "0"; });
                        Key(d, "ev.visits", () => { var vm = VisitorManager.Instance; return vm == null || vm._schedules == null ? null : vm._schedules.Count.ToString(Inv); });
                        Key(d, "ev.sponsors", () => { var sp = SponsorshipManager.Instance; return sp == null ? null : sp._offers == null ? "0" : sp._offers.Count.ToString(Inv); });
                        Key(d, "n.campaigns", () => { var mc = MarketingCampaignManager.Instance; return mc == null ? null : mc._campaigns == null ? "0" : mc._campaigns.Count.ToString(Inv); });
                        Key(d, "awards", AwardsDigest);   // end-of-year placings + rewards given (awards.year/reward/claim, force year-end)
                        Key(d, "stolen", () =>   // placed exhibits marked stolen (crime.steal, force steal/unsteal)
                        {
                            var ids = new List<string>();
                            foreach (var it in GameIds.All<GameItemInstance>())
                            {
                                ECExhibit ex;
                                if (it != null && it.FloorArea != null && TPS.Core.Entities.EntityManager.TryGetComponentData<ECExhibit>(it.Entity, out ex) && ex.StolenOrFakeRevealed)
                                    ids.Add(GameIds.HostId(it).ToString(Inv));
                            }
                            ids.Sort(StringComparer.Ordinal);
                            return ids.Count == 0 ? "-" : string.Join(",", ids.ToArray());
                        });
                        // competing upgrades and trainings (conflicts): how many placed items are being upgraded, how many staff
                        // members have a qualification in training
                        Key(d, "n.upgrading", () =>
                        {
                            int n = 0;
                            foreach (var it in GameIds.All<GameItemInstance>())
                                if (it != null && it.FloorArea != null && GameIds.HostId(it) < GameIds.ClientLocalBase && UiActions.Has<ECItemUpgrade>(it.Entity)) n++;
                            return n.ToString(Inv);
                        });
                        Key(d, "n.training", () =>
                        {
                            int n = 0; var sm = StaffManager.Instance;
                            if (sm == null || sm.Staff == null) return null;
                            foreach (var st in sm.Staff)
                            {
                                var qs = st == null ? null : st.Qualifications;
                                if (qs == null || qs._qualifications == null) continue;
                                foreach (var q in qs._qualifications) if (q != null && q.IsTraining) { n++; break; }
                            }
                            return n.ToString(Inv);
                        });
                        Key(d, "ev.adoptads", () => { var ad = AnimalAdoptionManager.Instance; return ad == null ? null : ad.AdvertCount.ToString(Inv); });
                        // batch 33b (drift nobody saw): staff zone assignment (AssignStaffJob; zone ids are made on each copy
                        // by zone painting, so not a session key), storage (inv.sell, inventory placement, expedition rewards;
                        // TotalItems counts the player's career perks too, so not a session key) and guests (host-owned
                        // puppets on clients: arrivals and departures lag)
                        Key(d, "staff.zone", () =>
                        {
                            var sm = StaffManager.Instance;
                            if (sm == null || sm.Staff == null) return null;
                            var parts = new List<string>();
                            foreach (var st in sm.Staff) if (st != null) parts.Add(GameIds.HostId(st).ToString(Inv) + ":" + st.ZoneID.ToString(Inv));
                            parts.Sort(StringComparer.Ordinal);
                            return parts.Count == 0 ? "-" : string.Join(",", parts.ToArray());
                        });
                        Key(d, "inv", () =>
                        {
                            var iv = Inventory.Instance;
                            if (iv == null) return null;
                            return iv.TotalItems.ToString(Inv) + "/" + (iv.ReturnedEntities == null ? 0 : iv.ReturnedEntities.Count).ToString(Inv);
                        });
                        Key(d, "n.guests", () => { var cm = CharacterManager.Instance; return cm == null || cm.GuestInstances == null ? null : cm.GuestInstances.Count.ToString(Inv); });
                        // batch 34a (shops, cafes, decor, names): player settings the drift review found no key for. Prices only (sales
                        // and ratings move with the simulation); hashes keep the digest line short, a mismatch names the key
                        Key(d, "prices", () =>
                        {
                            var fm = FinanceManager.Instance; var gp = fm == null ? null : fm.GlobalPrices;
                            if (gp == null || gp._prices == null) return null;
                            var parts = new List<string>();
                            foreach (var kv in gp._prices) parts.Add(kv.Key._id.ToString(Inv) + ":" + kv.Value.Price.ToString(Inv));
                            parts.Sort(StringComparer.Ordinal);
                            return parts.Count == 0 ? "-" : string.Join(",", parts.ToArray());
                        });
                        Key(d, "price.items", () =>
                        {
                            var parts = new List<string>();
                            foreach (var it in GameIds.All<GameItemInstance>())
                            {
                                ECIndividualPricing pr;
                                if (it != null && it.FloorArea != null && TPS.Core.Entities.EntityManager.TryGetComponentData<ECIndividualPricing>(it.Entity, out pr))
                                    parts.Add(GameIds.HostId(it).ToString(Inv) + ":" + pr.PriceData.Price.ToString(Inv));
                            }
                            return Hashed(parts);
                        });
                        Key(d, "cafe.menu", () =>
                        {
                            var parts = new List<string>();
                            foreach (var r in GameIds.All<RoomInstance>())
                            {
                                if (r == null) continue;
                                var e = r.Entity;
                                int n = UiActions.BufLen<EDBCafeFoodOptionSlot>(e);
                                if (n <= 0) continue;
                                var sb = new System.Text.StringBuilder(GameIds.HostId(r).ToString(Inv)).Append('=');
                                for (int i = 0; i < n && i < 32; i++)
                                {
                                    CafeFoodOptionDefinitionID fid;
                                    if (i > 0) sb.Append('/');
                                    sb.Append(CafeUtils.TryGetFoodOptionDefinitionIDInSlot(e, i, out fid) ? fid._id.ToString(Inv) : "0");
                                }
                                parts.Add(sb.ToString());
                            }
                            parts.Sort(StringComparer.Ordinal);
                            return parts.Count == 0 ? "-" : string.Join(",", parts.ToArray());
                        });
                        Key(d, "room.names", () =>
                        {
                            var parts = new List<string>();
                            foreach (var r in GameIds.All<RoomInstance>()) if (r != null) parts.Add(GameIds.HostId(r).ToString(Inv) + "=" + (r.DisplayName ?? ""));
                            return Hashed(parts);
                        });
                        Key(d, "decor", DecorDigest);
                        Key(d, "looks", () =>   // swatch and tint of placed items (cust, tint, placement looks)
                        {
                            var parts = new List<string>();
                            foreach (var it in GameIds.All<GameItemInstance>())
                            {
                                if (it == null || it.FloorArea == null) continue;
                                var cu = it.Customisation;
                                string t = "-";
                                try { var tc = it.TintColors; if (tc != null && tc.HasValue) { var v = tc.Value; t = Math.Round(v.Color.r, 2).ToString(Inv) + "," + Math.Round(v.Color.g, 2).ToString(Inv) + "," + Math.Round(v.Color.b, 2).ToString(Inv) + "," + ((int)v.Property).ToString(Inv); } }
                                catch (NullReferenceException) { }   // no tint: the interop's Nullable getter throws (ItemsExtra.DescribeLook)
                                if (cu == null && t == "-") continue;
                                parts.Add(GameIds.HostId(it).ToString(Inv) + "=" + (cu == null ? "0" : cu.ID.ToString(Inv)) + ";" + t);
                            }
                            return Hashed(parts);
                        });
                        var nw = PlacedItem(true);
                        if (nw != null)
                        {
                            var wp = nw.WorldPosition;
                            d["newest.id"] = GameIds.HostId(nw).ToString(Inv);
                            d["newest.pos"] = Math.Round(wp.x, 1).ToString(Inv) + "," + Math.Round(wp.z, 1).ToString(Inv);
                            d["newest.rot"] = Math.Round(nw.LocalRotation).ToString(Inv);
                        }
                    }
                    catch (Exception) { }
                }
                return d;
            }
            catch (Exception ex) { return new Dictionary<string, string> { { "error", ex.Message } }; }
        }

        /// <summary>"count:fnv32" of the sorted parts (batch 34a: keys whose plain form would be long or hold player text).</summary>
        static string Hashed(List<string> parts)
        {
            parts.Sort(StringComparer.Ordinal);
            uint h = 2166136261;
            foreach (var p in parts) { foreach (char ch in p) { h ^= ch; h *= 16777619; } h ^= '|'; h *= 16777619; }
            return parts.Count.ToString(Inv) + ":" + h.ToString("x8", Inv);
        }

        /// <summary>batch 34a: floor tiles and wallpaper of every floor area (tiles, wallpaper, itemwp ops). Per area: the tile palette and
        /// up to 20000 tile indices, the wallpaper palette, and the wall coordinate counts and index sums.</summary>
        static string DecorDigest()
        {
            var parts = new List<string>();
            foreach (var fa in BuildNet.All<FloorAreaInstance>())
            {
                if (fa == null) continue;
                var sb = new System.Text.StringBuilder(fa.ID.ToString(Inv)).Append('=');
                var tm = fa.TileMaterials;
                if (tm != null)
                {
                    if (tm.Materials != null) foreach (var m in tm.Materials) sb.Append(m._id.ToString(Inv)).Append('.');
                    var mi = tm.MaterialIndices;
                    if (mi != null) { int n = Math.Min(mi.Count, 20000); sb.Append('#').Append(mi.Count.ToString(Inv)).Append(':'); for (int i = 0; i < n; i++) sb.Append((char)('A' + (mi[i] & 31))); }
                }
                var wp = fa.Wallpaper;
                if (wp != null)
                {
                    sb.Append('|');
                    if (wp.Materials != null) foreach (var m in wp.Materials) sb.Append(m._id.ToString(Inv)).Append('.');
                    foreach (var dict in new[] { wp.Coords, wp.InternalCoords })
                    {
                        if (dict == null) { sb.Append("/-"); continue; }
                        long sum = 0; foreach (var kv in dict) sum += kv.Value;
                        sb.Append('/').Append(dict.Count.ToString(Inv)).Append('+').Append(sum.ToString(Inv));
                    }
                }
                parts.Add(sb.ToString());
            }
            return Hashed(parts);
        }

        static void Key(Dictionary<string, string> d, string key, Func<string> get)
        {
            try { var v = get(); if (v != null) d[key] = v; }
            catch (Exception ex) { d[key] = "err:" + ex.GetType().Name; }
        }

        public static string DigestLine()
        {
            var d = Digest();
            return d.Count == 0 ? "(not in a museum)" : string.Join(" ", d.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value).ToArray());
        }

        public static bool TryGet(string key, out string v) { return Digest().TryGetValue(key, out v); }

        public static bool Compare(double have, string op, double want)
        {
            switch (op)
            {
                case "=": case "==": return Math.Abs(have - want) < 1e-6;
                case "!=": return Math.Abs(have - want) >= 1e-6;
                case ">=": return have >= want;
                case "<=": return have <= want;
                case ">": return have > want;
                case "<": return have < want;
                default: throw new ArgumentException("unknown operator '" + op + "' (= != >= <= > <)");
            }
        }

        // ---- co-op

        static StepResult Join(StepCtx c)
        {
            var cfg = CoopCfg.Current;
            if (cfg == null) return StepResult.Fail("no coop.cfg");
            string ip = c.Line.Opt("ip", cfg.HostIp);
            int port = (int)c.Line.OptNum("port", cfg.Port);
            string err;
            string wait = JoinFlow.JoinBlocked();
            if (wait != null)
            {
                c.Note = "join waits: " + wait;
                return c.Elapsed > 120 ? StepResult.Fail("join still blocked after 120 s: " + wait) : StepResult.Pending;
            }
            if (!CoopCfg.Ctl.TryJoin(LinkKind.Tcp, ip, port, out err)) return StepResult.Fail("TryJoin: " + err);
            return StepResult.Pass("joining " + ip + ":" + port);
        }

        static StepResult WaitUntil(StepCtx c)
        {
            string cond = c.Line.Arg(0).ToLowerInvariant();
            switch (cond)
            {
                case "in-level": return InLevel ? StepResult.Pass() : StepResult.Pending;
                case "main-menu": return Unattended.AtFrontend() ? StepResult.Pass() : StepResult.Pending;
                case "session": return WaitSession(c);
                case "no-session":
                    c.Note = StatusLine();
                    return Runner.Session == null || (Bot.Role == "client" && Runner.Session.State == ClientState.Closed) ? StepResult.Pass(c.Note) : StepResult.Pending;
            }
            // batch 28b: a digest-key wait read the whole bot digest (several passes over the level's entities) every frame;
            // it now looks at most every WaitPollSeconds (the first look is at once)
            if (!c.First && c.Elapsed < c.Get<double>("poll")) return StepResult.Pending;
            c.State["poll"] = c.Elapsed + WaitPollSeconds;
            string have;
            if (!TryGet(cond, out have)) { c.Note = "no digest key '" + cond + "' yet"; return StepResult.Pending; }
            double h = Num(have, double.NaN), want = Num(c.Line.Arg(2), 0);
            return !double.IsNaN(h) && Compare(h, c.Line.Arg(1, ">="), want) ? StepResult.Pass(cond + "=" + have) : StepResult.Pending;
        }

        const double WaitPollSeconds = 0.2;

        static StepResult WaitSession(StepCtx c)
        {
            if (Bot.Role == "solo") return StepResult.Skip("role=solo");
            if (Runner.FatalError != null) return StepResult.Fail("co-op stopped: " + Runner.FatalError);
            c.Note = Runner.Status;
            var s = Runner.Session;
            if (s == null) return StepResult.Pending;
            if (Bot.Role == "host")
            {
                int want = (int)c.Line.OptNum("clients", 1);
                var act = s.ActivePlayers;
                c.Note = act.Count + "/" + want + " client(s) active; " + Runner.Status;
                if (act.Count < want && Sync.PeerDone != null) return StepResult.Fail(Sync.PeerDone);
                return act.Count >= want ? StepResult.Pass(act.Count + " client(s) active") : StepResult.Pending;
            }
            return s.State == ClientState.Active && InLevel ? StepResult.Pass("joined as player " + s.LocalIndex) : StepResult.Pending;
        }

        static StepResult ExpectPeer(StepCtx c)
        {
            var s = Runner.Session;
            if (s == null) return StepResult.Fail("no co-op session");
            int want = (int)Num(c.Line.Arg(0), 2);
            int have = Bot.Role == "host" ? s.ActivePlayers.Count + 1 : s.Players.Count;
            c.Note = have + " player(s)";
            return have >= want ? StepResult.Pass(have + " players") : StepResult.Pending;
        }

        /// <summary>Co-op copies wait while joining or resyncing instead of failing with "not in a museum".</summary>
        static bool Settled(StepCtx c)
        {
            if (Bot.Role == "solo" || Runner.Session == null) return InLevel;
            if (Bot.Role == "host") return InLevel;
            var s = Runner.Session;
            bool ok = InLevel && s.State == ClientState.Active;
            if (!ok) c.Note = "waiting for the host's museum (" + s.State + "); " + Runner.Status;
            return ok;
        }

        static StepResult Expect(StepCtx c)
        {
            if (Runner.FatalError != null) return StepResult.Fail("co-op stopped: " + Runner.FatalError);
            if (!Settled(c)) return StepResult.Pending;
            string key = c.Line.Arg(0), op = c.Line.Arg(1, "=");
            double want = Num(c.Line.Arg(2), double.NaN);
            if (double.IsNaN(want)) return StepResult.Fail("usage: expect <key> <op> <number> (keys: " + string.Join(",", Digest().Keys.ToArray()) + ")");
            string have;
            if (!TryGet(key, out have)) return StepResult.Fail("unknown digest key '" + key + "' (keys: " + string.Join(",", Digest().Keys.ToArray()) + ")");
            double h = Num(have, double.NaN);
            bool ok;
            try { ok = Compare(h, op, want); } catch (ArgumentException ex) { return StepResult.Fail(ex.Message); }
            string m = key + "=" + have + " " + op + " " + want.ToString("0.##", Inv);
            return ok ? StepResult.Pass(m) : StepResult.Fail(m);
        }

        static readonly Dictionary<string, double> Marks = new Dictionary<string, double>();

        /// <summary>"mark &lt;key&gt;": remembers a digest number for expect-change (waits while joining).</summary>
        static StepResult MarkKey(StepCtx c)
        {
            if (!Settled(c)) return StepResult.Pending;
            string key = c.Line.Arg(0), have;
            if (!TryGet(key, out have)) return StepResult.Fail("unknown digest key '" + key + "'");
            double h = Num(have, double.NaN);
            if (double.IsNaN(h)) return StepResult.Fail(key + "=" + have + " is not a number");
            Marks[key] = h;
            return StepResult.Pass(key + "=" + have);
        }

        /// <summary>"expect-change &lt;key&gt; &lt;delta&gt; [settle=5]": waits until the key is exactly mark+delta and stays there for
        /// settle seconds; fails at once if it goes past (e.g. two hires of one applicant when both copies pressed at once).</summary>
        static StepResult ExpectChange(StepCtx c)
        {
            if (Runner.FatalError != null) return StepResult.Fail("co-op stopped: " + Runner.FatalError);
            if (!Settled(c)) return StepResult.Pending;
            string key = c.Line.Arg(0), have;
            double mark, delta = Num(c.Line.Arg(1), double.NaN);
            if (double.IsNaN(delta)) return StepResult.Fail("usage: expect-change <key> <delta> [settle=5]");
            if (!Marks.TryGetValue(key, out mark)) return StepResult.Fail("no mark for '" + key + "' (run: mark " + key + ")");
            if (!TryGet(key, out have)) return StepResult.Fail("unknown digest key '" + key + "'");
            double d = Num(have, double.NaN) - mark;
            c.Note = key + " changed by " + d.ToString("0.##", Inv) + ", want " + delta.ToString("0.##", Inv);
            if (Math.Abs(d) > Math.Abs(delta) + 1e-6 && Math.Sign(d) == Math.Sign(delta == 0 ? d : delta)) return StepResult.Fail(c.Note);
            if (Math.Abs(d - delta) > 1e-6) { c.State.Remove("at"); return StepResult.Pending; }
            if (!c.State.ContainsKey("at")) c.State["at"] = c.Elapsed;
            return c.Elapsed - c.Get<double>("at") >= c.Line.OptNum("settle", 5) ? StepResult.Pass(c.Note) : StepResult.Pending;
        }

        // ---- player actions (the button paths)

        /// <summary>speed N|max: presses + or - (GameTime.IncreaseTimeScale / DecreaseTimeScale) one step at a time until TimeScaleIndex is N
        /// (max: until CanIncreaseTimeScale is false; the release game stops at index 2, PC run 2026-12-14), unpausing first. On a client each press is a request and the host's mirrored speed moves the index.</summary>
        static StepResult Speed(StepCtx c)
        {
            if (!Settled(c)) return StepResult.Pending;
            var t = MuseumBridge.Time;
            bool max = c.Line.Arg(0).Equals("max", StringComparison.OrdinalIgnoreCase);
            int want = max ? int.MaxValue : (int)Num(c.Line.Arg(0), -1);
            if (want < 0) return StepResult.Fail("usage: speed <index>|max");
            if (t.IsPausedByUser && c.Get<double>("lastPress", -10) + 1.5 < c.Elapsed) { t.TogglePause(); c.State["lastPress"] = c.Elapsed; c.Note = "unpausing"; return StepResult.Pending; }
            int now = t.TimeScaleIndex;
            if (now == want && !t.IsPausedByUser) return StepResult.Pass("TimeScaleIndex=" + now);
            // let a request round-trip (client); the host's (or solo) own press applies at once, so it waits a few frames only (Batch 38a)
            if (c.Elapsed - c.Get<double>("lastPress", -10) < (Bot.Role != "client" ? 0.3 : 1.5)) return StepResult.Pending;
            if (max && !t.IsPausedByUser && !t.CanIncreaseTimeScale()) return StepResult.Pass("TimeScaleIndex=" + now + " (max)");
            if (now < want && !t.CanIncreaseTimeScale()) return StepResult.Fail("cannot increase past index " + now + " (wanted " + want + ")");
            if (now > want && !t.CanDecreaseTimeScale()) return StepResult.Fail("cannot decrease past index " + now + " (wanted " + want + ")");
            if (now < want) t.IncreaseTimeScale(); else if (now > want) t.DecreaseTimeScale();
            c.State["lastPress"] = c.Elapsed;
            c.Note = "index " + now + " -> " + want;
            return StepResult.Pending;
        }

        /// <summary>pause on|off: GameTime.TogglePause (the pause button) until IsPausedByUser matches.</summary>
        static StepResult Pause(StepCtx c)
        {
            if (!Settled(c)) return StepResult.Pending;
            string v = c.Line.Arg(0).ToLowerInvariant();
            if (v != "on" && v != "off") return StepResult.Fail("usage: pause on|off");
            var t = MuseumBridge.Time;
            bool want = v == "on";
            if (t.IsPausedByUser == want) return StepResult.Pass("IsPausedByUser=" + want);
            if (c.Elapsed - c.Get<double>("lastPress", -10) < 1.5) return StepResult.Pending;
            t.TogglePause();
            c.State["lastPress"] = c.Elapsed;
            return StepResult.Pending;
        }

        /// <summary>ticket N: TicketPriceManager.SetTicketPrice (what the price widget calls) until TicketPrice is N; on a client the
        /// call becomes a request (Gate_SetTicketPrice) and the host's answer comes back in its state.</summary>
        static StepResult Ticket(StepCtx c)
        {
            if (!Settled(c)) return StepResult.Pending;
            int want = (int)Num(c.Line.Arg(0), -1);
            if (want < 0) return StepResult.Fail("usage: ticket <price>");
            var tp = TicketPriceManager.Instance;
            if (tp == null) return c.Elapsed > 10 ? StepResult.Fail("no TicketPriceManager") : StepResult.Pending;
            if (tp.TicketPrice == want) return StepResult.Pass("TicketPrice=" + want);
            if (c.Elapsed - c.Get<double>("lastPress", -10) < 2) return StepResult.Pending;   // let a request round-trip
            tp.SetTicketPrice(want);
            c.State["lastPress"] = c.Elapsed;
            c.Note = "price " + tp.TicketPrice + " -> " + want;
            return StepResult.Pending;
        }
    
        /// <summary>"hire [pool=N] [race=ok] [same=1]": opens the CV of the first applicant (any pool, or pool N of JobApplicantManager.Pools) and
        /// presses Hire (HireMenuCVUI.OpenMenu + OnHire, what the button calls), then waits until n.staff goes up. On a client
        /// the press is a request the host carries out. Covers Staff_HireCreate (the held hire event, PR 129).</summary>
        static StepResult Hire(StepCtx c)
        {
            if (!Settled(c)) return StepResult.Pending;
            string v; long n;
            // the staff members themselves: the digest's n.staff also counts hires still on someone's cursor (DigestCounts)
            long staff = -1;
            try { var smi = StaffManager.Instance; if (smi != null && smi.Staff != null) staff = smi.Staff.Count; } catch (Exception) { }
            if (staff < 0) staff = TryGet("n.staff", out v) && long.TryParse(v, NumberStyles.Integer, Inv, out n) ? n : -1;
            if (c.State.ContainsKey("before"))
            {
                long before = c.Get<long>("before");
                // The hire puts the new staff member on this copy's cursor (on a client once the host has answered); drop it where
                // a guest is standing, as a player's click would (RequestExit). The drop is what adds it to the museum (and goes out as hire.place).
                if (!c.State.ContainsKey("dropped"))
                {
                    var cm = CursorManager.Instance;
                    var pm = cm != null ? HirePlace.FindMode(cm, c.Get<string>("key"), true) : null;
                    if (pm != null && (pm._exiting || HirePlace.Drop(pm, HirePlace.DropSpot(pm)))) c.State["dropped"] = true;   // retried each frame until accepted
                }
                // only after the drop: CursorModePlaceCharacter.OnHUDFocusChanged calls AbortPickup (call graph), so closing a HUD
                // menu while the new hire is still on the cursor ends the pickup
                if (c.State.ContainsKey("cvOpen") && c.State.ContainsKey("dropped"))
                {
                    c.State.Remove("cvOpen");
                    try { var cv0 = StaffExtras.FindUi<TPS.Game.UI.HireMenuCVUI>(); if (cv0 != null) cv0.CloseMenu(null); } catch (Exception) { }
                }
                // Our own staff member, by name: run AN, the host's first of two back-to-back hire steps passed when the client's
                // hire landed (n.staff rose), with its own still on the cursor; the next press then lost that one (failed at 303/492).
                if (c.State.ContainsKey("key") && HasStaff(c.Get<string>("key"))) return StepResult.Pass("hired " + c.Get<string>("key") + " (n.staff " + before + " -> " + staff + ")");
                c.Note = "n.staff " + staff + ", was " + before + (c.State.ContainsKey("dropped") ? ", dropped" : ", waiting for the staff member on the cursor");
                // The applicant is gone here without becoming our staff member (run AS: the host refused a stale applicant and
                // the client removed it): pick another, up to 3 times
                if (!c.State.ContainsKey("dropped") && c.State.ContainsKey("key") && c.Get<int>("tries", 0) < 3
                    && c.Elapsed - c.Get<double>("pressedAt", c.Elapsed) > 1 && !HasStaff(c.Get<string>("key")) && !ApplicantThere(c.Get<string>("key"))
                    && HirePlace.ReservedBy(c.Get<string>("key")) < 0)
                {
                    Bot.Trace("[coop] hire step: " + c.Get<string>("key") + " is no longer an applicant here, choosing another");
                    c.State.Remove("before"); c.State.Remove("pressedAt"); c.State.Remove("key");
                    c.State["tries"] = c.Get<int>("tries", 0) + 1;
                    return StepResult.Pending;
                }
                // Runs BD-BE: the game aborted the host's pickup inside OnHire for many applicants (BE: every one tried, so
                // skipping them drained the pools). The CV menu was closed in the same frame as OnHire; it now closes once the
                // staff member is dropped. An abort is only traced now.
                if (!c.State.ContainsKey("abortSaid") && c.State.ContainsKey("key"))
                {
                    float ab;
                    if (TpmCoop.Actions.HireCursorTrace.Aborted.TryGetValue(c.Get<string>("key"), out ab) && ab >= c.Get<float>("pressedNow", float.MaxValue) && !c.State.ContainsKey("dropped"))
                    { c.State["abortSaid"] = true; Bot.Trace("[coop] hire step: the game aborted the pickup of " + c.Get<string>("key") + " before our drop"); }
                }
                // Lost a race: another player is placing the applicant we pressed (run AM2, both copies pressed pool 0 idx 0 at
                // once and the host refused ours). Pick another applicant instead of waiting out the timeout.
                if (!c.State.ContainsKey("dropped") && staff <= before && c.State.ContainsKey("key"))
                {
                    var br = MuseumBridge.Instance;
                    int by = HirePlace.ReservedBy(c.Get<string>("key"));
                    int tries = c.Get<int>("tries", 0);
                    if (br != null && by >= 0 && by != br.LocalPlayer && c.Line.Opt("race", "retry") == "ok")
                        return StepResult.Pass("lost the race for " + c.Get<string>("key") + " to player " + (by + 1) + " (race=ok)");
                    if (br != null && by >= 0 && by != br.LocalPlayer && tries < 3 && c.Elapsed - c.Get<double>("pressedAt", c.Elapsed) > 2)
                    {
                        Bot.Trace("[coop] hire step: player " + (by + 1) + " is placing " + c.Get<string>("key") + ", choosing another applicant");
                        c.State.Remove("before"); c.State.Remove("pressedAt"); c.State.Remove("key");
                        c.State["tries"] = tries + 1;
                        return StepResult.Pending;
                    }
                }
                // run AM2: 8 hires sat 120 s each waiting for a cursor that never came (about 16 minutes of the run); a hire
                // reaches the cursor within a few seconds (a client's after the host's answer), so give up after 20 s
                // run AO: the other copy's hire raised n.staff meanwhile, so "staff <= before" kept this from firing (120 s waits)
                if (!c.State.ContainsKey("dropped") && c.Elapsed - c.Get<double>("pressedAt", c.Elapsed) > 20)
                {
                    if (c.Line.Opt("race", "retry") == "ok" && staff > before) return StepResult.Pass("the other player's hire won (n.staff " + before + " -> " + staff + ", race=ok)");
                    bool full = false; try { var jm0 = JobApplicantManager.Instance; full = jm0 != null && !jm0.CanSpawnMoreStaff; } catch (Exception) { }
                    // free our own reservation: run AY's failed host hires left "reserved 1, 2, 3", each counted as a hire in flight
                    if (c.State.ContainsKey("key") && Bot.Role == "host") { HirePlace.CancelOwn(c.Get<string>("key")); }
                    if (c.State.ContainsKey("cvOpen")) { c.State.Remove("cvOpen"); try { var cv1 = StaffExtras.FindUi<TPS.Game.UI.HireMenuCVUI>(); if (cv1 != null) cv1.CloseMenu(null); } catch (Exception) { } }
                    return StepResult.Fail("the hire never reached the cursor in 20 s (n.staff " + staff + (full ? ", the museum cannot take more staff" : "") + "; " + HirePlace.CursorReport() + ")");
                }
                // dropped by us and counted (the name check above can miss if the staff member's name record differs)
                if (c.State.ContainsKey("dropped") && staff > before) return StepResult.Pass("dropped; n.staff " + before + " -> " + staff);
                return !c.State.ContainsKey("key") && staff > before ? StepResult.Pass("n.staff " + before + " -> " + staff) : StepResult.Pending;
            }
            var m = JobApplicantManager.Instance;
            if (m == null || m.Pools == null) { c.Note = "no JobApplicantManager"; return StepResult.Pending; }
            int want = (int)c.Line.OptNum("pool", -1);
            // same=1 (conflicts): the first applicant even if another player is placing it, so both copies press the same one
            // (run AP: the second press skipped the reserved applicant and hired another, n.staff +2)
            bool same = c.Line.Opt("same", "0") == "1";
            JobApplicant a = null;
            for (int i = 0; i < m.Pools.Count && a == null; i++)
            {
                if (want >= 0 && i != want) continue;
                var l = m.Pools[i].Applicants;
                if (l == null) continue;
                foreach (var x in l)   // not one that a player is still placing (it is still in the pool until dropped)
                    if (x != null && (same || HirePlace.ReservedBy(StaffSync.ApplicantKey(x)) < 0)) { a = x; break; }
            }
            if (a == null) { c.Note = "no applicants yet in " + (want >= 0 ? "pool " + want : m.Pools.Count + " pool(s)"); return StepResult.Pending; }
            if (staff < 0) { c.Note = "no n.staff in the digest yet"; return StepResult.Pending; }
            bool cap = false; try { cap = !m.CanSpawnMoreStaff; } catch (Exception) { }
            if (cap) return StepResult.Fail("the museum cannot take more staff (n.staff " + staff + ")");
            var cv = StaffExtras.FindUi<TPS.Game.UI.HireMenuCVUI>();
            if (cv == null) return StepResult.Fail("no HireMenuCVUI loaded");
            {
                // a hire left on the cursor by an earlier step goes down first (a new press would replace it), and a press waits
                // up to 5 s for another cursor mode (room build in run AN) to finish
                var cm = CursorManager.Instance;
                var left = cm != null ? HirePlace.FindMode(cm, null, true) : null;
                if (left != null) { if (!left._exiting) HirePlace.Drop(left, HirePlace.DropSpot(left)); c.Note = "dropping a hire left on the cursor"; return StepResult.Pending; }
                string top = cm != null && cm._mode != null ? cm._mode.GetIl2CppType().Name : "";
                if (top.Length > 0 && top != "CursorModeSelect")
                {
                    if (!c.State.ContainsKey("modeWait")) c.State["modeWait"] = c.Elapsed;
                    if (c.Elapsed - c.Get<double>("modeWait") < 5) { c.Note = "waiting for the cursor to leave " + top; return StepResult.Pending; }
                    if (!c.State.ContainsKey("popped") && top == "CursorModeRoomBuild")
                    {
                        // a hire pressed in room build mode never reached the cursor (run AO, 238/301/303): leave that mode, as
                        // a player would before hiring
                        c.State["popped"] = true;
                        try { cm.PopMode<CursorModeRoomBuild>(); } catch (Exception ex) { Bot.Trace("[coop] hire step: leaving " + top + " threw " + ex.GetType().Name); }
                        Bot.Trace("[coop] hire step: left " + top + " (cursor now " + (cm._mode != null ? cm._mode.GetIl2CppType().Name : "none") + ")");
                        c.State["modeWait"] = c.Elapsed - 3;   // 2 s more for the mode to go
                        return StepResult.Pending;
                    }
                    Bot.Trace("[coop] hire step: pressing with the cursor in " + top);
                }
            }
            c.State["pressedNow"] = Sys.Now;   // before OnHire: the game's AbortPickup came inside it (run BD)
            cv.OpenMenu(a);
            cv.OnHire();
            c.State["cvOpen"] = true;   // closed later (see above): closing it in the same frame may end the pickup
            c.State["before"] = staff;
            c.State["pressedAt"] = c.Elapsed;
            c.State["key"] = StaffSync.ApplicantKey(a);
            c.Note = "pressed Hire; n.staff " + staff;
            return StepResult.Pending;
        }

        static bool ApplicantThere(string key)
        {
            try
            {
                var m = JobApplicantManager.Instance;
                if (m == null || m.Pools == null) return false;
                for (int i = 0; i < m.Pools.Count; i++)
                {
                    var l = m.Pools[i].Applicants;
                    if (l == null) continue;
                    foreach (var x in l) if (x != null && StaffSync.ApplicantKey(x) == key) return true;
                }
            }
            catch (Exception) { }
            return false;
        }

        static bool HasStaff(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            try { var sm = StaffManager.Instance; if (sm != null && sm.Staff != null) foreach (var st in sm.Staff) if (st != null && StaffSync.StaffKey(st) == key) return true; }
            catch (Exception) { }
            return false;
        }

        /// <summary>"sell-item": sells the placed, sellable item with the lowest entity id (the same item on every copy, ids are
        /// shared after the join) through BuildLogic.SellItem, the sell button's call, and waits until it is gone. On a client
        /// it is a request. Run on both copies at once it is a competing sell of one item.</summary>
        /// "sell-item item=$sellable" sells that item (pinned before the go barrier): batch 35c, run BG Conflicts#2 "n.items -1
        /// changed by -2": with the lowest id picked when the step started, the copy that had already applied the other's sale
        /// picked the next item, so two items went. An item that is already gone passes (the other copy's sale got there first).
        static StepResult SellItem(StepCtx c)
        {
            if (!Settled(c)) return StepResult.Pending;
            if (c.State.ContainsKey("id"))
            {
                long id = c.Get<long>("id");
                return GameIds.Item(id) == null ? StepResult.Pass("item " + id + " gone (" + c.Get<string>("what") + ")") : StepResult.Pending;
            }
            GameItemInstance best;
            string want = c.Line.Opt("item");
            if (want.Length > 0)
            {
                string r = Resolve(want);
                long wid; if (r == null || !long.TryParse(r, NumberStyles.Integer, Inv, out wid)) wid = 0;
                if (wid == 0) return StepResult.Fail("nothing for " + want);
                best = GameIds.Item(wid);
                if (best == null) return StepResult.Pass("item " + wid + " already gone (the other copy's sale came first)");
            }
            else best = LowestSellable();
            if (best == null) return c.Elapsed > 10 ? StepResult.Fail("no placed item that can be sold") : StepResult.Pending;
            string what = (best.Definition != null ? best.Definition.name : "?") + (best.HasBeenPurchased ? "" : ", not purchased");
            c.State["id"] = best.ID;
            c.State["what"] = what;
            c.Note = "selling item " + best.ID + " (" + what + ")";
            BuildLogic.SellItem(best, true, false, false, true);
            return StepResult.Pending;
        }

        /// <summary>The placed, sellable item with the lowest entity id (not an animal): the same item on every copy.</summary>
        static GameItemInstance LowestSellable()
        {
            GameItemInstance best = null;
            foreach (var it in GameIds.All<GameItemInstance>())
            {
                if (it == null || it.FloorArea == null || !it.AddedToWorld || !it.CanBeSold) continue;
                if (it.GetIl2CppType().Name.IndexOf("Animal", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (best == null || it.ID < best.ID) best = it;
            }
            return best;
        }

        // ---- generic actions, session control and what the player sees

        static string StatusLine()
        {
            var ctl = CoopCfg.Ctl;
            var s = Runner.Session;
            return "phase=" + Runner.Phase + " mode=" + ctl.Mode + " stopped=" + ctl.Stopped + " lastError='" + ctl.LastError + "' fatal='" + Runner.FatalError
                + "' session=" + (s == null ? "none" : Bot.Role == "client" ? s.State.ToString() : s.ActivePlayers.Count + " client(s)") + " status='" + Runner.Status + "'";
        }

        /// <summary>"act &lt;ActionKind|op&gt; key=value ...": submits one synced action the way a player's request is submitted
        /// (client: a request to the host; host: applied here and broadcast). Tests the handler and the replay, not the button's
        /// intercept. Values: $staff = the staff member with the lowest host id, $staff2 = the second, $item = the placed item
        /// with the lowest id, $room = the room with the lowest id.</summary>
        static StepResult Act(StepCtx c)
        {
            if (Runner.FatalError != null) return StepResult.Fail("co-op stopped: " + Runner.FatalError);
            if (!Settled(c)) return StepResult.Pending;
            var s = Runner.Session;
            if (s == null) return StepResult.Fail("act needs a co-op session (role=" + Bot.Role + ")");
            string kind = c.Line.Arg(0);
            if (kind.Length == 0) return StepResult.Fail("usage: act <ActionKind|op> key=value ...");
            var a = new PlayerAction();
            ActionKind k;
            if (Enum.TryParse(kind, true, out k) && char.IsUpper(kind[0])) a.Kind = k;
            else { a.Kind = ActionKind.GameSpecific; a.Args["op"] = kind; }
            foreach (var kv in c.Line.Opts)
            {
                if (kv.Key == "timeout" || kv.Key == "critical" || kv.Key == "if-any") continue;
                string v = Resolve(kv.Value);
                if (v == null) return c.Line.OptNum("if-any", 0) != 0 ? StepResult.Skip("nothing for " + kv.Value + " in this museum") : StepResult.Fail("nothing for " + kv.Value);   // sweep 42: if-any=1
                a.Args[kv.Key.ToLowerInvariant()] = v;
            }
            if (Bot.Role == "client") { var b = MuseumBridge.Instance; if (b != null) a.Player = b.LocalPlayer; }
            s.Submit(a);
            return StepResult.Pass("submitted " + a.Kind + " " + string.Join(",", a.Args.Select(x => x.Key + "=" + x.Value).ToArray()));
        }

        /// <summary>"pin $var" / "unpin [$var]": hold what a $var resolves to now, so a later step on this copy uses the same
        /// object even after another copy's action changed what it would resolve to (run AF: "both delete $newroom at once"
        /// had the client resolve it after the host's delete had already arrived, so it deleted a second room).</summary>
        static readonly Dictionary<string, string> Pinned = new Dictionary<string, string>(StringComparer.Ordinal);

        static StepResult Pin(StepCtx c, bool pin)
        {
            string v = c.Line.Arg(0);
            if (!pin)
            {
                if (v.Length == 0) Pinned.Clear(); else Pinned.Remove(v);
                return StepResult.Pass("unpinned " + (v.Length == 0 ? "all" : v));
            }
            if (!v.StartsWith("$", StringComparison.Ordinal)) return StepResult.Fail("usage: pin $var");
            Pinned.Remove(v);
            string r = Resolve(v);
            if (r == null) return StepResult.Fail("nothing for " + v);
            Pinned[v] = r;
            return StepResult.Pass(v + " = " + r);
        }

        internal static string Resolve(string v)
        {
            if (!v.StartsWith("$", StringComparison.Ordinal)) return v;
            try
            {
                string pinned;
                if (Pinned.TryGetValue(v, out pinned)) return pinned;
                if (v == "$staff" || v == "$staff2")
                {
                    var ids = new List<long>();
                    var sm = StaffManager.Instance;
                    // not someone already fired (run AT: staff-ops 157 fired 3510, which 151 had fired and was still walking out,
                    // so both fires were refused as already leaving and n.staff -1 never came) nor a copy-only id
                    if (sm != null && sm.Staff != null) foreach (var st in sm.Staff)
                    {
                        if (st == null) continue;
                        long hid = GameIds.HostId(st);
                        if (hid >= GameIds.ClientLocalBase || StaffSync.IsFired(hid) || !StaffSync.Counted(st)) continue;   // run BH: also walkers by the game's own leaving mark
                        ids.Add(hid);
                    }
                    ids.Sort();
                    int n = v == "$staff" ? 0 : 1;
                    return ids.Count > n ? ids[n].ToString(Inv) : null;
                }
                if (v == "$newest" || v.StartsWith("$itemdef", StringComparison.Ordinal) || v.StartsWith("$itemarea", StringComparison.Ordinal) || v.StartsWith("$itemlp", StringComparison.Ordinal))
                {
                    var it = v == "$newest" ? PlacedItem(true) : PlacedItem(false);
                    if (it == null) return null;
                    if (v == "$newest") return GameIds.HostId(it).ToString(Inv);
                    if (v.StartsWith("$itemdef", StringComparison.Ordinal)) return BuildNet.DefId(it.Definition).ToString(Inv);
                    if (v.StartsWith("$itemarea", StringComparison.Ordinal)) return GameIds.HostId(it.FloorArea).ToString(Inv);
                    // $itemlp or $itemlp+N: the item's local position moved N along x
                    double dx = v.Length > 7 ? Num(v.Substring(7), 0) : 0;
                    var lp = it.LocalPosition;
                    lp.x += (float)dx;
                    return BuildNet.V(lp);
                }
                if (v.StartsWith("$staffpos.", StringComparison.Ordinal))   // $staffpos.x|y|z: where $staff stands (char.drop in place)
                {
                    var st = GameIds.Staff(Sys.L(Resolve("$staff") ?? "0"));
                    if (st == null) return null;
                    var wp = st.Position;
                    char ax = v[v.Length - 1];
                    return (ax == 'x' ? wp.x : ax == 'y' ? wp.y : wp.z).ToString("R", Inv);
                }
                if (v.StartsWith("$def:", StringComparison.Ordinal))
                {
                    // $def:TypeName[:n] = the n-th (from 0) loaded TPS.Game definition of that type by id: the same one on every copy
                    var parts = v.Substring(5).Split(':');
                    var type = typeof(GameItemDefinition).Assembly.GetType("TPS.Game." + parts[0]);
                    if (type == null) { Bot.Out("resolve " + v + ": no type TPS.Game." + parts[0]); return null; }
                    int n = parts.Length > 1 ? (int)Num(parts[1], 0) : 0;
                    var all = unitycore::UnityEngine.Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.From(type));
                    var ids = new List<long>();
                    if (all != null)
                        foreach (var o in all)
                        {
                            var so = o == null ? null : o.TryCast<TPS.Core.Serialisation.ScriptableObjectWithID>();
                            if (so != null && so.ID != 0) ids.Add(so.ID);
                        }
                    ids = ids.Distinct().OrderBy(x => x).ToList();
                    return ids.Count > n ? ids[n].ToString(Inv) : null;
                }
                if (v == "$upgradable")   // run BH: $item (6) had no further upgrade, so the competing-upgrade block tested nothing
                {
                    long best = long.MaxValue;
                    foreach (var it in GameIds.All<GameItemInstance>())
                    {
                        if (it == null || it.FloorArea == null) continue;
                        long id = GameIds.HostId(it);
                        if (id <= 0 || id >= GameIds.ClientLocalBase || id >= best) continue;
                        bool up = false;
                        try { up = it.Definition != null && it.Definition.GetNextUpgrade(it.UpgradeLevel) != null && !UiActions.Has<ECItemUpgrade>(it.Entity); } catch (Exception) { }
                        if (up) best = id;
                    }
                    return best == long.MaxValue ? null : best.ToString(Inv);
                }
                if (v == "$dice")   // sweep 42: an exhibit with dice (ECPExhibitDice on its definition), so dice.spin reaches dice.result
                {
                    long best = long.MaxValue;
                    foreach (var it in GameIds.All<GameItemInstance>())
                    {
                        if (it == null || it.FloorArea == null) continue;
                        long id = GameIds.HostId(it);
                        if (id <= 0 || id >= GameIds.ClientLocalBase || id >= best) continue;
                        ECPExhibitDice dc = null;
                        try { if (it.Definition != null && it.Definition.GetComponent<ECPExhibitDice>(out dc) && dc != null) best = id; } catch (Exception) { }
                    }
                    return best == long.MaxValue ? null : best.ToString(Inv);
                }
                if (v == "$sellable")   // batch 35c: what sell-item would sell (pin it before a competing sell)
                {
                    var si = LowestSellable();
                    return si == null ? null : si.ID.ToString(Inv);
                }
                if (v == "$sponsor")   // batch 35c: lowest definition id among the sponsorship offers on this copy (a real offer to answer/cancel)
                {
                    var sm = SponsorshipManager.Instance;
                    if (sm == null || sm._offers == null) return null;
                    long best = long.MaxValue;
                    foreach (var kv in sm._offers) { if (kv.Key == null) continue; long id = GameIds.DefId(kv.Key); if (id > 0 && id < best) best = id; }
                    return best == long.MaxValue ? null : best.ToString(Inv);
                }
                if (v == "$plot")
                {
                    long best = long.MaxValue;
                    foreach (var pl in GameIds.All<FloorAreaPlotInstance>())
                    {
                        if (pl == null || pl.IsBeingBuilt || pl.IsBuildableUpon) continue;
                        long id = GameIds.HostId(pl);
                        if (id > 0 && id < best) best = id;
                    }
                    return best == long.MaxValue ? null : best.ToString(Inv);
                }
                if (v == "$area")
                {
                    long best = long.MaxValue;
                    foreach (var fa in GameIds.All<FloorAreaInstance>()) { if (fa == null) continue; long id = GameIds.HostId(fa); if (id > 0 && id < best) best = id; }
                    return best == long.MaxValue ? null : best.ToString(Inv);
                }
                if (v == "$newroom")
                {
                    long best = 0;
                    foreach (var r in GameIds.All<RoomInstance>()) { if (r == null) continue; long id = GameIds.HostId(r); if (id > best) best = id; }
                    return best > 0 ? best.ToString(Inv) : null;
                }
                if (v == "$newroomarea")   // the floor area of $newroom (place an item inside the newest room)
                {
                    var room = GameIds.Room(Sys.L(Resolve("$newroom") ?? "0"));
                    var fa = room == null ? null : room.FloorArea;
                    long id = fa == null ? 0 : GameIds.HostId(fa);
                    return id > 0 ? id.ToString(Inv) : null;
                }
                if (v == "$item" || v == "$room")
                {
                    long best = long.MaxValue;
                    foreach (var e in GameIds.All<TPS.Core.Entities.ManagedEntity>())
                    {
                        if (e == null) continue;
                        bool ok = v == "$room" ? e.TryCast<RoomInstance>() != null : (e.TryCast<GameItemInstance>() != null && e.TryCast<GameItemInstance>().FloorArea != null);
                        if (!ok) continue;
                        long id = GameIds.HostId(e);
                        if (id > 0 && id < best) best = id;
                    }
                    return best == long.MaxValue ? null : best.ToString(Inv);
                }
            }
            catch (Exception ex) { Bot.Out("resolve " + v + ": " + ex.Message); }
            return null;
        }

        /// <summary>The placed item with the lowest (or highest) host id: the same item on every copy.</summary>
        internal static GameItemInstance PlacedItem(bool newest)
        {
            GameItemInstance best = null; long bestId = 0;
            foreach (var it in GameIds.All<GameItemInstance>())
            {
                if (it == null || it.FloorArea == null || !it.AddedToWorld) continue;
                long id = GameIds.HostId(it);
                // run AQ: the client's own litter (local ids, 2^40 and up) was always its "newest" item (newest.id 169/174/190);
                // simulation items and items only this copy has are not what the steps place
                if (id <= 0 || id >= GameIds.ClientLocalBase || DigestCounts.Creature(it)) continue;
                if (best == null || (newest ? id > bestId : id < bestId)) { best = it; bestId = id; }
            }
            return best;
        }

        /// <summary>"wait-clients N" (host): exactly N clients active, e.g. 0 after the client left.</summary>
        static StepResult WaitClients(StepCtx c)
        {
            if (Bot.Role != "host") return StepResult.Skip("host only");
            int want = (int)Num(c.Line.Arg(0), 0);
            var s = Runner.Session;
            int have = s == null ? 0 : s.ActivePlayers.Count;
            c.Note = have + " client(s) active, want " + want + "; " + StatusLine();
            return have == want ? StepResult.Pass(c.Note) : StepResult.Pending;
        }

        /// <summary>"expect-toast &lt;text&gt;": a notice containing the text was shown on this copy (any time so far).</summary>
        /// <summary>ui-ping: pings where this copy's camera looks (the ping key; no mouse moves in a test).</summary>
        static StepResult UiPing(StepCtx c)
        {
            var s = Runner.Session;
            if (s == null) return StepResult.Fail("no co-op session");
            var at = LocalView.CameraSpot();
            return s.SendPing(at.x, at.y, at.z) ? StepResult.Pass("pinged " + at.x.ToString("0.0", Inv) + ", " + at.z.ToString("0.0", Inv)) : StepResult.Fail("the ping was not sent");
        }

        /// <summary>expect-ui [errors|parts|look|players|editing|waiting]: errors (default): nothing went wrong while drawing so far. parts: opens the
        /// window, help, settings, a key choice and the chat, and checks each for errors, fit and who has the keyboard (Core UiCheck). look: the look
        /// key brings the camera to another player's ping. players: every other player has a name and a known spot. editing / waiting: such a sign
        /// has been on this copy's screen since the start (waiting: passes with a note when the link was too fast for one).</summary>
        static StepResult ExpectUi(StepCtx c)
        {
            string what = c.Line.Arg(0);
            if (CoopUi.DrawErrors + Overlay.Errors > 0) return StepResult.Fail(CoopUi.DrawErrors + " window and " + Overlay.Errors + " overlay drawing error(s), see LogOutput");
            if (what == "" || what == "errors") return UiHost.Dead ? StepResult.Fail("the co-op window cannot draw (OnGUI never arrived)") : StepResult.Pass(UiHost.Drawing ? "drawing" : "no draw yet");
            object o;
            if (what == "parts")
            {
                UiCheck ui;
                if (c.State.TryGetValue("ui", out o)) ui = (UiCheck)o; else c.State["ui"] = ui = new UiCheck(CoopUi.TestHost());
                string r = ui.Step(Runner.Now);
                c.Note = "at " + ui.Part;
                return r == null ? StepResult.Pending : r.Length == 0 ? StepResult.Pass(ui.Done) : StepResult.Fail(r);
            }
            var s = Runner.Session;
            if (s == null) return StepResult.Fail("no co-op session");
            switch (what)
            {
                case "look":
                    if (!c.State.TryGetValue("to", out o))
                    {
                        var to = CoopUi.TestLook();
                        if (to == null) c.Note = "no ping of another player yet"; else c.State["to"] = to.Value;
                        return StepResult.Pending;
                    }
                    var want = (unitycore::UnityEngine.Vector3)o; var at = LocalView.CameraSpot();
                    double d = Math.Sqrt((at.x - want.x) * (at.x - want.x) + (at.z - want.z) * (at.z - want.z));
                    c.Note = "the camera is " + d.ToString("0.0", Inv) + " m from the ping";
                    return d < 3 ? StepResult.Pass(c.Note) : StepResult.Pending;
                case "players":
                    int n = 0; bool all = true; c.Note = "";
                    foreach (var p in s.Players)
                    {
                        if (p.Index == s.LocalIndex) continue;
                        n++; bool spot = PresenceText.HasSpot(p);
                        if (!spot || string.IsNullOrEmpty(p.Name)) all = false;
                        c.Note += CoopText.Row(p, s.LocalIndex) + (spot ? "  " : " (no spot)  ");
                    }
                    return n > 0 && all ? StepResult.Pass(c.Note) : StepResult.Pending;
                case "editing": c.Note = "no editing sign seen"; return Overlay.MostEditing > 0 ? StepResult.Pass(Overlay.MostEditing + " at once") : StepResult.Pending;
                case "waiting": return StepResult.Pass(Overlay.MostWaiting > 0 ? Overlay.MostWaiting + " at once" : "none: no request waited long enough for a marker (fast link)");
            }
            return StepResult.Fail("usage: expect-ui [errors|parts|look|players|editing|waiting]");
        }

        static StepResult ExpectToast(StepCtx c)
        {
            string want = string.Join(" ", c.Line.Args.ToArray());
            foreach (var t in CoopUi.ToastLog) if (t.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0) return StepResult.Pass(t);
            c.Note = CoopUi.ToastLog.Count + " notice(s), none with '" + want + "'";
            return StepResult.Pending;
        }

        /// <summary>"force vip|inspection|sponsor|tempexhibit|adoption|auction|raid" (host): runs the game's own generator now
        /// instead of waiting for the level to. Its HostOnly hook seeds and emits it, so the client gets the same result.</summary>
        /// <summary>to-menu: leave the level for the main menu the way the game's own Quit to Menu does
        /// (GameApp.SwitchGameModeToFrontEnd). Passes once the main menu is up. Isolates the level-exit quit (AUTOTEST round 17).</summary>
        static StepResult ToMenu(StepCtx c)
        {
            if (Unattended.AtFrontend()) return c.State.ContainsKey("asked") ? StepResult.Pass("at the main menu") : StepResult.Pass("already at the main menu");
            if (!c.State.ContainsKey("asked"))
            {
                var app = GameApp.Instance;
                if (app == null || app.IsLoading) return StepResult.Pending;
                c.State["asked"] = true;
                Bot.Out("LOG to-menu: SwitchGameModeToFrontEnd from " + (app.GameMode == null ? "no mode" : app.GameMode.GetIl2CppType().Name));
                app.SwitchGameModeToFrontEnd();
            }
            return StepResult.Pending;
        }

        /// <summary>resync (client): ask the host for a full resync, as the co-op window's button does, then wait until the
        /// client is back in the host's museum.</summary>
        static StepResult ResyncStep(StepCtx c)
        {
            if (Bot.Role != "client") return StepResult.Skip("client only");
            var s = Runner.Session;
            if (!c.State.ContainsKey("asked"))
            {
                if (s == null) return StepResult.Fail("no session");
                c.State["asked"] = true;
                c.State["rsAt"] = c.Elapsed;
                s.RequestResync("autotest resync step");
                return StepResult.Pending;
            }
            if (JoinFlow.InProgress) c.State["reloading"] = true;
            if (!c.State.ContainsKey("reloading"))
            {
                // round 19: the first resync step "passed" in 5 s with no reload at all; only a reload counts now
                c.Note = "waiting for the host's save (no reload started yet)";
                return StepResult.Pending;
            }
            var b = MuseumBridge.Instance;
            bool back = s != null && !JoinFlow.InProgress && b != null && b.InLevel;
            return back ? StepResult.Pass("back in the host's museum after a reload") : StepResult.Pending;
        }

        static StepResult Force(StepCtx c)
        {
            string what = c.Line.Arg(0).ToLowerInvariant();
            bool either = what == "awards-close" || what == "calendar-skew";   // client-side (calendar-skew: either side)
            if (Bot.Role == "client" && !either) return StepResult.Skip("host only");
            if (!Settled(c)) return StepResult.Pending;
            try
            {
                switch (what)
                {
                    case "vip": { var m = VisitorManager.Instance; if (m == null) return StepResult.Fail("no VisitorManager"); m.CreateVIP(); break; }
                    case "inspection": { var m = VisitorManager.Instance; if (m == null) return StepResult.Fail("no VisitorManager"); m.CreateInspection(); break; }
                    case "sponsor": { var m = SponsorshipManager.Instance; if (m == null) return StepResult.Fail("no SponsorshipManager"); return StepResult.Pass("GenerateRandomOffer=" + m.GenerateRandomOffer(0f)); }
                    case "tempexhibit": { var m = TemporaryExhibitManager.Instance; if (m == null) return StepResult.Fail("no TemporaryExhibitManager"); m.GenerateOffer(); break; }
                    case "adoption": { var m = AnimalAdoptionManager.Instance; if (m == null) return StepResult.Fail("no AnimalAdoptionManager"); return StepResult.Pass("GenerateAdoption=" + m.GenerateAdoption()); }
                    case "auction": { var m = AuctionsManager.Instance; if (m == null) return StepResult.Fail("no AuctionsManager"); return StepResult.Pass("StartAuction=" + m.StartAuction(false)); }
                    case "raid": { var m = CrimeManager.Instance; if (m == null) return StepResult.Fail("no CrimeManager"); m.StartRandomRaid(); break; }
                    case "sponsor-initial": { var m = SponsorshipManager.Instance; if (m == null) return StepResult.Fail("no SponsorshipManager"); m.GenerateInitialOffers(); break; }
                    case "bankrupt-offer": { var m = SponsorshipManager.Instance; if (m == null) return StepResult.Fail("no SponsorshipManager"); m.GenerateBankruptcyOffer(0f); break; }
                    case "tempexhibit-end": { var m = TemporaryExhibitManager.Instance; if (m == null) return StepResult.Fail("no TemporaryExhibitManager"); m.EndOffer(c.Line.Arg(1, "1") == "1"); break; }
                    case "adopt-pool": { var m = AnimalAdoptionManager.Instance; if (m == null) return StepResult.Fail("no AnimalAdoptionManager"); m.RegeneratePool(); break; }
                    case "applicants-refill": { var m = JobApplicantManager.Instance; if (m == null) return StepResult.Fail("no JobApplicantManager"); m.RefillAllPools(); break; }
                    case "applicants-clear":
                    {
                        var m = JobApplicantManager.Instance; if (m == null || m.Pools == null) return StepResult.Fail("no JobApplicantManager");
                        string which = c.Line.Arg(1, "all"); int cleared = 0;
                        for (int p = 0; p < m.Pools.Count; p++) if (which == "all" || which == p.ToString(Inv)) { m.Pools[p].RemoveAllApplicants(); cleared++; }
                        if (cleared == 0) return StepResult.Fail("no applicant pool " + which + " (there are " + m.Pools.Count + ")");
                        return StepResult.Pass("cleared " + cleared + " applicant pool(s)");
                    }
                    case "applicants-remove":   // the first applicant of a pool, as when one gives up waiting
                    {
                        var m = JobApplicantManager.Instance; if (m == null || m.Pools == null) return StepResult.Fail("no JobApplicantManager");
                        int pi = Sys.I(c.Line.Arg(1, "0")); if (pi < 0 || pi >= m.Pools.Count) return StepResult.Fail("no applicant pool " + pi);
                        var pl = m.Pools[pi]; if (pl.Applicants == null || pl.Applicants.Count == 0) return StepResult.Skip("pool " + pi + " is empty");
                        string nk = StaffSync.NameKey(pl.Applicants[0].Name); pl.RemoveApplicant(pl.Applicants[0]);
                        return StepResult.Pass("removed applicant " + nk + " from pool " + pi);
                    }
                    case "raid-end": { var m = CrimeManager.Instance; if (m == null) return StepResult.Fail("no CrimeManager"); m.EndCurrentRaid(); break; }
                    case "event": case "event-stop":
                    {
                        var m = LevelWideEventsManager.Instance; if (m == null) return StepResult.Fail("no LevelWideEventsManager");
                        string id = Resolve("$def:LevelWideEventDefinition:" + c.Line.Arg(1, "0"));
                        var def = id == null ? null : GameIds.Def<LevelWideEventDefinition>(Sys.L(id));
                        if (def == null) return StepResult.Fail("no LevelWideEventDefinition " + c.Line.Arg(1, "0"));
                        if (what == "event") m.Start(def); else m.Stop(def);
                        break;
                    }
                    case "staff-xp": case "staff-xp-local": case "research": case "award": case "repossess": case "steal": case "unsteal": case "visitor": case "permanent-inspection": case "items-list":
                    case "year-end": case "awards-close": case "calendar-skew": case "hire-hold": case "hire-hold-end": return ForceGap(c, what);
                    default: return StepResult.Fail("usage: force staff-xp [staff] [xp=n]|staff-xp-local [staff] [xp=n]|research [points=n]|award [n]|repossess|vip|inspection|sponsor|sponsor-initial|bankrupt-offer|tempexhibit|tempexhibit-end [1|0]|adoption|adopt-pool|auction|raid|raid-end|event [n]|event-stop [n]|applicants-refill|applicants-clear [pool|all]|applicants-remove [pool]|year-end [year=n]|awards-close [via=message choice=n]|calendar-skew <days>|hire-hold|hire-hold-end");
                }
            }
            catch (Exception ex) { return StepResult.Fail(what + " threw: " + ex.Message); }
            return StepResult.Pass(what + " generated");
        }

        /// <summary>"room-plan copy|move [src=$room] [dx=12] [dz=0]": copy = a BuildRoom request for a copy of the source room
        /// (floor area, room and its items) moved dx/dz world units; move = a room.move request that moves the source room itself.
        /// Builds the same RoomPlan blob the room cursor's intercept sends (Building.cs). copy (Batch 35a) takes the free spot nearest
        /// dx/dz under the source's parent (CopySpot) and, without src=, prefers real rooms to plots / buildings.
        /// Then waits for n.rooms to go up (copy) or the room to stand at the new spot (move).</summary>
        static StepResult RoomPlanStep(StepCtx c)
        {
            if (Runner.FatalError != null) return StepResult.Fail("co-op stopped: " + Runner.FatalError);
            if (!Settled(c)) return StepResult.Pending;
            string mode = c.Line.Arg(0, "copy");
            var s = Runner.Session;
            if (s == null) return StepResult.Fail("room-plan needs a co-op session");
            string v; long n;
            long rooms = TryGet("n.rooms", out v) && long.TryParse(v, NumberStyles.Integer, Inv, out n) ? n : -1;
            if (c.State.ContainsKey("sent"))
            {
                if (mode == "copy") { c.Note = "n.rooms " + rooms + ", was " + c.Get<long>("before") + (c.State.ContainsKey("spot") ? "; " + c.State["spot"] : ""); return rooms > c.Get<long>("before") ? StepResult.Pass(c.Note) : StepResult.Pending; }
                var fa0 = GameIds.FloorArea(c.Get<long>("area"));
                if (fa0 == null) return StepResult.Fail("the room's floor area is gone");
                if (mode == "grow")   // gaps-career: this check sat after the move-only "want" below (null for grow) and threw
                {
                    int now = TileCount(fa0);
                    c.Note = "room tiles " + now + ", was " + c.Get<int>("tiles");
                    return now > c.Get<int>("tiles") ? StepResult.Pass(c.Note) : StepResult.Pending;
                }
                var want = c.Get<V3w>("want");
                var lp = fa0.LocalPosition;
                c.Note = "at " + lp.x.ToString("0.0", Inv) + "," + lp.z.ToString("0.0", Inv) + ", want " + want.X.ToString("0.0", Inv) + "," + want.Z.ToString("0.0", Inv);
                return Math.Abs(lp.x - want.X) < 0.05 && Math.Abs(lp.z - want.Z) < 0.05 ? StepResult.Pass(c.Note) : StepResult.Pending;
            }
            float dx = (float)c.Line.OptNum("dx", 12), dz = (float)c.Line.OptNum("dz", 0);
            RoomInstance room; FloorAreaInstance fa; RoomPlan plan;
            if (mode == "copy")
            {
                // Batch 35a (run BG): $room (the lowest-id RoomInstance) is the starting museum building / plot of a new sandbox
                // (every room at level load is one), far wider than 12 m, so a copy 12 m along overlapped its own source and the
                // host's overlap check (27a) refused every copy ("would overlap floor area 3"). Pick a source and a spot the way
                // a player's cursor would: the nearest offset to dx/dz whose tiles are free in the parent (the host's check).
                string why;
                if (!CopySpot(c, dx, dz, out room, out fa, out plan, out why)) return StepResult.Fail("room-plan copy: " + why);
            }
            else if (mode == "move")
            {
                // run BH: a fixed dx/dz move put area 15308 on top of the client's own copy and touching its source; the host
                // applied it unchecked and the client died 0.3 s later. The host now refuses an overlapping move (PR 382), so the
                // step picks the free spot nearest dx/dz the same way the copy does, with the moving room's own tiles left free.
                string why;
                if (!CopySpot(c, dx, dz, out room, out fa, out plan, out why, true)) return StepResult.Fail("room-plan move: " + why);
            }
            else
            {
                string srcId = Resolve(c.Line.Opt("src", "$room"));
                room = srcId == null ? null : GameIds.Room(Sys.L(srcId));
                if (room == null) return StepResult.Fail("no source room (" + c.Line.Opt("src", "$room") + ")");
                fa = room.FloorArea;
                if (fa == null) return StepResult.Fail("the source room has no floor area");
                plan = RoomPlan.Capture(fa, room);
                if (mode == "grow") return RoomGrow(c, s, room, fa, plan);
                plan.Lp = new unitycore::UnityEngine.Vector3(plan.Lp.x + dx, plan.Lp.y, plan.Lp.z + dz);
                // run AF: the host moved the area (room move 1-5) but the game puts a floor area where its LocalAnchorGrid says, so
                // with the anchor unchanged it went back to the old spot and the host's final plan (sent to the client) had it
                // there. The room cursor moves both; move the anchor by the same distance in tiles (2 world units a tile here).
                float tile = TileSize(fa);
                var anc = plan.Anchor;
                anc.X += (int)Math.Round(dx / tile);
                anc.Y += (int)Math.Round(dz / tile);
                plan.Anchor = anc;
            }
            plan.Full = false;
            PlayerAction a;
            if (mode == "copy")
            {
                plan.AreaId = 0; plan.RoomId = 0;
                foreach (var it in plan.Items) it.Id = 0;
                a = new PlayerAction { Kind = ActionKind.BuildRoom };
                a.Args["cost"] = plan.Cost.ToString(Inv);
                c.State["before"] = rooms;
            }
            else if (mode == "move")
            {
                a = new PlayerAction { Kind = ActionKind.GameSpecific };
                a.Args["op"] = "room.move";
                a.Args["area"] = GameIds.HostId(fa).ToString(Inv);
                c.State["area"] = GameIds.HostId(fa);
                c.State["want"] = new V3w { X = plan.Lp.x, Z = plan.Lp.z };
            }
            else return StepResult.Fail("usage: room-plan copy|move|grow [src=$room] [dx=12] [dz=0]");
            a.Blob = plan.ToBytes();
            if (Bot.Role == "client") { var b = MuseumBridge.Instance; if (b != null) a.Player = b.LocalPlayer; }
            s.Submit(a);
            c.State["sent"] = true;
            c.Note = mode + " sent";
            return StepResult.Pending;
        }

        sealed class V3w { public float X, Z; }

        /// <summary>World units per tile of an area's parent grid (LocalPosition / LocalAnchorGrid; 2 in the sandbox).</summary>
        static float TileSize(FloorAreaInstance fa)
        {
            var an = fa.LocalAnchorGrid; var lp = fa.LocalPosition;
            float tile = an.X != 0 ? lp.x / an.X : an.Y != 0 ? lp.z / an.Y : 2f;
            if (tile <= 0.01f || float.IsNaN(tile) || float.IsInfinity(tile)) tile = 2f;
            return tile;
        }

        /// <summary>Batch 35a, room-plan copy: the source room (src=, else rooms by host id with real rooms before plots and
        /// buildings that hold other areas) and the free spot nearest dx/dz (world units) for its copy. A spot is free when no
        /// tile meets a sibling area under the same parent (Renovations.Overlap, what the host refuses on) and, in the first
        /// pass, every tile lies on the parent's tiles (the bot's edge guess, as room-plan grow uses). Deterministic, so the
        /// host and the client pick the same spot from the same state (conflicts: the host refuses the later of the two).</summary>
        static bool CopySpot(StepCtx c, float dx, float dz, out RoomInstance room, out FloorAreaInstance fa, out RoomPlan plan, out string why, bool move = false)
        {
            room = null; fa = null; plan = null; why = "no rooms";
            List<RoomInstance> srcs;
            string src = c.Line.Opt("src", move ? "$room" : "");
            if (src != "")
            {
                string id = Resolve(src);
                var r = id == null ? null : GameIds.Room(Sys.L(id));
                if (r == null || r.FloorArea == null) { why = "no source room (" + src + ")"; return false; }
                srcs = new List<RoomInstance> { r };
            }
            else
            {
                var all = GameIds.All<FloorAreaInstance>().Where(x => x != null).ToList();
                Func<RoomInstance, int> rank = r =>
                {
                    int k = 0;
                    try { if (r.FloorArea.TryCast<FloorAreaPlotInstance>() != null) k += 2; } catch (Exception) { }
                    try { var p = r.FloorArea.Pointer; if (all.Any(x => x.ParentFloorArea != null && x.ParentFloorArea.Pointer == p)) k += 1; } catch (Exception) { }
                    return k;
                };
                srcs = GameIds.All<RoomInstance>().Where(r => r != null && r.FloorArea != null && GameIds.HostId(r) > 0)
                    .OrderBy(rank).ThenBy(r => GameIds.HostId(r)).ToList();
            }
            var notes = new List<string>();
            foreach (var r in srcs)
            {
                var f = r.FloorArea;
                FloorAreaInstance parent = null;
                try { parent = f.ParentFloorArea; } catch (Exception) { }
                var p = RoomPlan.Capture(f, r);
                var tiles = BuildNet.Tiles(p.Tiles);
                if (parent == null || tiles == null) { notes.Add(GameIds.HostId(r) + ": no parent or tiles"); continue; }
                float tile = TileSize(f);
                int wantX = (int)Math.Round(dx / tile), wantY = (int)Math.Round(dz / tile);
                // tiles of the other areas under the same parent (the source is one of them: a copy must not overlap it)
                var occ = new HashSet<long>();
                foreach (var sib in GameIds.All<FloorAreaInstance>())
                {
                    if (sib == null || sib.ParentFloorArea == null || sib.ParentFloorArea.Pointer != parent.Pointer) continue;
                    if (move && sib.Pointer == f.Pointer) continue;   // a move leaves its own tiles
                    var st = sib.TilesSelf; var an = sib.LocalAnchorGrid;
                    if (st == null) continue;
                    for (int y = 0; y < st.Height; y++) for (int x = 0; x < st.Width; x++) if (st[x, y]) occ.Add(Key(an.X + x, an.Y + y));
                }
                var mine = new List<int[]>();
                for (int y = 0; y < tiles.Height; y++) for (int x = 0; x < tiles.Width; x++) if (tiles[x, y]) mine.Add(new[] { x, y });
                if (mine.Count == 0) { notes.Add(GameIds.HostId(r) + ": no tiles"); continue; }
                var pt = parent.TilesSelf;
                int a0x = p.Anchor.X, a0y = p.Anchor.Y;
                int span = Math.Max(Math.Max(pt != null ? pt.Width : 0, pt != null ? pt.Height : 0), Math.Max(tiles.Width, tiles.Height) * 3);
                span = Math.Min(Math.Max(span, 16), 160);
                for (int pass = 0; pass < 2; pass++)
                {
                    bool edges = pass == 0;
                    if (edges && pt == null) continue;
                    int bx = 0, by = 0, bd = int.MaxValue; bool found = false;
                    for (int oy = -span; oy <= span; oy++)
                        for (int ox = -span; ox <= span; ox++)
                        {
                            if (ox == 0 && oy == 0) continue;
                            int d = (ox - wantX) * (ox - wantX) + (oy - wantY) * (oy - wantY);
                            if (d >= bd) continue;   // ties keep the first in scan order: the same on every copy
                            bool ok = true;
                            foreach (var t in mine)
                            {
                                int px = a0x + ox + t[0], py = a0y + oy + t[1];
                                if (occ.Contains(Key(px, py))) { ok = false; break; }
                                if (edges && (px < 0 || py < 0 || px >= pt.Width || py >= pt.Height || !pt[px, py])) { ok = false; break; }
                            }
                            if (!ok) continue;
                            bx = ox; by = oy; bd = d; found = true;
                        }
                    if (!found) continue;
                    var anc = p.Anchor; anc.X = a0x + bx; anc.Y = a0y + by; p.Anchor = anc;
                    p.Lp = new unitycore::UnityEngine.Vector3(p.Lp.x + bx * tile, p.Lp.y, p.Lp.z + by * tile);
                    string hit = Renovations.Overlap(parent, move ? f : null, p, false);
                    if (hit != null) { notes.Add(GameIds.HostId(r) + ": the host check still sees " + hit); break; }
                    room = r; fa = f; plan = p;
                    c.State["spot"] = "room " + GameIds.HostId(r) + " (" + tiles.Width + "x" + tiles.Height + " tiles, area " + GameIds.HostId(f) + ") moved "
                        + bx + "," + by + " tiles (asked " + wantX + "," + wantY + ")" + (edges ? "" : ", edge check off");
                    Bot.Out("room-plan " + (move ? "move" : "copy") + ": " + c.State["spot"]);
                    return true;
                }
                if (notes.Count == 0 || !notes[notes.Count - 1].StartsWith(GameIds.HostId(r) + ":", StringComparison.Ordinal))
                    notes.Add(GameIds.HostId(r) + ": no free spot within " + span + " tiles");
                if (src != "" || notes.Count >= 6) break;
            }
            why = "no room has a free spot for a " + (move ? "move" : "copy") + " [" + string.Join("; ", notes.ToArray()) + "]";
            return false;
        }

        static long Key(int x, int y) { return ((long)x << 32) ^ (uint)y; }

        /// <summary>room-plan grow (gaps U5): a renovation request that widens the room by one tile column on its +x side, as the
        /// room cursor's renovation mode sends it (EditRoom reno=1, Renovations.ApplyRequest on the host; no new items, no tile
        /// cost). Waits for the room's floor area to have more tiles. A refusal (the new column overlaps something) fails the step.</summary>
        static StepResult RoomGrow(StepCtx c, CoopSession s, RoomInstance room, FloorAreaInstance fa, RoomPlan plan)
        {
            // run AW: the lowest-id room grew into its neighbour (no check then) and the client crashed at the next resync load.
            // Without src=, take the lowest-id room whose new column is free, as a player's cursor would only allow that.
            bool pick = c.Line.Opt("src", "") == "";
            var rooms = pick ? GameIds.All<RoomInstance>().Where(r => r != null && r.FloorArea != null).OrderBy(r => GameIds.HostId(r)).ToList() : new List<RoomInstance> { room };
            string why = "no rooms";
            foreach (var r in rooms)
            {
                var p = r == room ? plan : RoomPlan.Capture(r.FloorArea, r);
                var g0 = BuildNet.Tiles(p.Tiles);
                if (g0 == null) continue;
                var big = Wider(g0);
                p.Tiles = BuildNet.Tiles(big);
                string hit = Renovations.Overlap(r.FloorArea, p, true);
                if (hit != null) { why = "room " + GameIds.HostId(r) + " would overlap " + hit; continue; }
                room = r; fa = r.FloorArea; plan = p;
                why = null;
                break;
            }
            if (why != null) return StepResult.Skip("no room can grow one tile without overlapping another (" + why + ")");
            var g = BuildNet.Tiles(RoomPlan.Capture(fa, room).Tiles);
            int w = g.Width, h = g.Height;
            plan.Items.Clear();
            plan.Full = false;
            var a = new PlayerAction { Kind = ActionKind.EditRoom };
            a.Args["room"] = GameIds.HostId(room).ToString(Inv);
            a.Args["reno"] = "1";
            a.Args["rnew"] = "";
            a.Args["tilecost"] = "0";
            a.Args["cost"] = "0";
            a.Blob = plan.ToBytes();
            if (Bot.Role == "client") { var b = MuseumBridge.Instance; if (b != null) a.Player = b.LocalPlayer; }
            c.State["area"] = GameIds.HostId(fa);
            c.State["tiles"] = TileCount(fa);
            s.Submit(a);
            c.State["sent"] = true;
            c.Note = "renovation sent: " + w + "x" + h + " -> " + (w + 1) + "x" + h + " tiles, room " + GameIds.HostId(room);
            return StepResult.Pending;
        }

        static TPS.Core.Grid.GridArray<bool> Wider(TPS.Core.Grid.GridArray<bool> g)
        {
            int w = g.Width, h = g.Height;
            var bigger = new TPS.Core.Grid.GridArray<bool>(w + 1, h);
            for (int y = 0; y < h; y++) { for (int x = 0; x < w; x++) bigger[x, y] = g[x, y]; bigger[w, y] = g[w - 1, y]; }
            return bigger;
        }

        static int TileCount(FloorAreaInstance fa)
        {
            var g = fa == null ? null : fa.TilesSelf;
            if (g == null) return -1;
            int n = 0;
            for (int y = 0; y < g.Height; y++) for (int x = 0; x < g.Width; x++) if (g[x, y]) n++;
            return n;
        }
}
}
