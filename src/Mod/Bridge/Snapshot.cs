using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using TH20;
using TwoPointCoop.Core;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    public sealed partial class GameBridge
    {
        // Snapshot = our own tiny header + the game's own level save file (SaveSystem.SaveLevelImplementationInner), written to a
        // scratch file in Application.temporaryCachePath (never a Slot folder, so Steam Cloud / the player's saves are untouched).
        // Header: int magic, string levelId, int epoch, bool sandbox, [sandbox only: byte[] sandbox settings, the game's own
        // sandbox.set bytes, see JoinFlow.cs], int dlcCount + uint[] dlc (AppIDs the level needs), byte[] saveFile,
        // byte[] bindManifest (NetIds: see Entities.cs). Older layouts ("CSNP", "PNS2") are refused.

        const int SnapMagic = 0x33534E50;   // "PNS3"
        internal static string SnapshotRedirect;     // set while saving: SaveSystem.GetFullPathFromSaveName answers with this path
        // Scratch names are per process and role: test copies on one PC share one temporaryCachePath, so a host writing its
        // snapshot for a third copy must not rewrite the file a second copy is still loading (sweep 24, S24-S2).
        internal const string ScratchPrefix = "coopsnap";
        static readonly int Pid = CurrentPid();
        /// <summary>Host: the save name given to SaveLevelImplementationInner (Bridge_SnapshotPath redirects it).</summary>
        internal static readonly string SnapshotName = ScratchPrefix + "-" + Pid + "-host";
        /// <summary>Client: the host's level save is written under this name for App.LoadLevel.</summary>
        internal static readonly string JoinSnapName = ScratchPrefix + "-" + Pid + "-join";
        internal static readonly string JoinSandboxFile = "coopsandbox-" + Pid + ".set";

        static int CurrentPid()
        {
            try { return System.Diagnostics.Process.GetCurrentProcess().Id; } catch (Exception) { return new System.Random().Next(1, int.MaxValue); }
        }

        static bool _staleSwept;

        static string ScratchDir()
        {
            string d = Path.Combine(Application.temporaryCachePath, "coop");
            Directory.CreateDirectory(d);
            if (!_staleSwept)
            {
                // once per process: leftovers of copies that crashed or were killed, older than a day (never a live copy's)
                _staleSwept = true;
                try
                {
                    foreach (string f in Directory.GetFiles(d))
                    {
                        string n = Path.GetFileName(f);
                        if (!n.StartsWith(ScratchPrefix, StringComparison.Ordinal) && !n.StartsWith("coopsandbox", StringComparison.Ordinal)) continue;
                        try { if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromDays(1)) File.Delete(f); } catch (Exception) { }
                    }
                }
                catch (Exception) { }
            }
            return d;
        }

        /// <summary>Deletes this process's scratch files: the host's snapshot (and any backups the save wrote next to it)
        /// and/or the client's copy of the host's save and sandbox settings. Never another process's.</summary>
        static void DeleteScratch(bool host, bool join)
        {
            try
            {
                string d = Path.Combine(Application.temporaryCachePath, "coop");
                if (!Directory.Exists(d)) return;
                var globs = new List<string>();
                if (host) globs.Add(SnapshotName + "*");
                if (join) { globs.Add(JoinSnapName + "*"); globs.Add(JoinSandboxFile); }
                foreach (string g in globs)
                    foreach (string f in Directory.GetFiles(d, g)) { try { File.Delete(f); } catch (Exception) { } }
            }
            catch (Exception) { }
        }

        public byte[] SaveSnapshot()
        {
            int fb = FrameBudget.Enter(FrameBudget.S.Snapshot);   // S35-F1
            try { return SaveSnapshotBody(); }
            finally { FrameBudget.Exit(fb); }
        }

        byte[] SaveSnapshotBody()
        {
            if (!InLevel) return null;
            try { LevelMessageSnapshot(); } catch (Exception ex) { Log.Error("LevelMessageSnapshot", ex); }   // the level-message closes this save holds (S25-P5)
            HeldForSave held = PutHeldItemBack();   // the item the host is moving: saved where it was lifted from, not sold on load
            try
            {
                BindManifest manifest = HostNumber();   // host: stable NetIds (new objects only) for rooms/items/staff/patients, manifest rides with the save
                string path = Path.Combine(ScratchDir(), SnapshotName + ".sav");
                DeleteScratch(true, false);
                var app = Game.App;
                object saveData = Refl.Call(app, "CreateSaveData");
                SnapshotRedirect = path;
                bool ok;
                try { ok = (bool)Refl.Call(app.SaveSystem, "SaveLevelImplementationInner", saveData, SnapshotName, 0); }
                finally { SnapshotRedirect = null; }
                if (!ok || !File.Exists(path)) { Log.Write("BRIDGE SaveSnapshot: game wrote no file (bankrupt level?)"); return null; }
                byte[] file = File.ReadAllBytes(path);
                DeleteScratch(true, false);   // the bytes are in memory now: nothing on disk is needed to send them (S24-S3)
                Log.Write("BRIDGE SaveSnapshot: " + file.Length + " bytes, epoch " + Ids.Epoch);
                SandboxSettings sandbox = SandboxSaveManager.CurrentSettings;
                var w = new W().I(SnapMagic).S(LevelId).I(Ids.Epoch).B(sandbox != null);
                if (sandbox != null) w.Bytes(HostSandboxBlob(sandbox));   // what the host's level runs with, not unapplied menu edits (S34-B1)
                List<uint> dlc = RequiredDlc();
                w.I(dlc.Count); foreach (uint d in dlc) w.I(unchecked((int)d));
                return w.Bytes(file).Bytes(manifest.Encode()).ToArray();
            }
            catch (Exception ex) { Log.Error("SaveSnapshot", ex); SnapshotRedirect = null; DeleteScratch(true, false); return null; }
            finally { TakeHeldItemAgain(held); }
        }

        // A placed item the host is moving (BuildEvents.StartItemEdit, non-blueprint) is off its floor plan and referenced by
        // BuildEvents._itemBeingEdited, which is saved: BuildEvents.Initialise on the loading copy sells and destroys it, so a player
        // joining or resyncing while the host held an item lost it (and HostNumber, which walks the floor plans, dropped its NetId,
        // so the host's drop then named an id nobody knew). For the save the item goes back on its floor plan where it was lifted
        // (recorded by Bridge_StartItemEdit; where the cursor has it when the pickup predates the record) and _itemBeingEdited is
        // cleared; right after, the cursor gets it back as it was. Only list bookkeeping (AddItemNoValidation/RemoveItemNoValidation,
        // no events, no world/navigation change), all in one frame.
        sealed class HeldForSave { public RoomItem Item; public FloorPlan Fp; public Vector3 Pos; public float Rot; public bool Added; public BuildEvents Events; }

        HeldForSave PutHeldItemBack()
        {
            try
            {
                CursorRoomItem cur;
                RoomItem item = HeldItem(out cur);
                BuildEvents be = Game.Level != null ? Game.Level.BuildEvents : null;
                if (item == null || be == null || !ReferenceEquals(Refl.Get(be, "_itemBeingEdited"), item)) return null;
                var h = new HeldForSave { Item = item, Fp = item.FloorPlan, Pos = item.LocalPosition, Rot = item.Rotation, Events = be };
                MoveOrigin o;
                FloorPlan fp = _moveOrigins.TryGetValue(item, out o) ? o.Fp : item.FloorPlan;
                if (fp == null) return null;
                if (o != null) { item.FloorPlan = o.Fp; item.LocalPosition = o.Pos; item.Rotation = o.Rot; }
                if (!fp.Items.Contains(item)) { fp.AddItemNoValidation(item); h.Added = true; }
                Refl.Set(be, "_itemBeingEdited", null);
                Log.Write("BRIDGE SaveSnapshot: the item the host is moving (" + Defs.Name(item.Definition) + ") is saved " + (o != null ? "where it was picked up" : "where the cursor has it"));
                return h;
            }
            catch (Exception ex) { Log.Error("PutHeldItemBack", ex); return null; }
        }

        static void TakeHeldItemAgain(HeldForSave h)
        {
            if (h == null) return;
            try
            {
                FloorPlan fp = h.Item.FloorPlan;
                if (h.Added && fp != null) fp.RemoveItemNoValidation(h.Item);
                h.Item.FloorPlan = h.Fp; h.Item.LocalPosition = h.Pos; h.Item.Rotation = h.Rot;
                Refl.Set(h.Events, "_itemBeingEdited", h.Item);
            }
            catch (Exception ex) { Log.Error("TakeHeldItemAgain", ex); }
        }

        /// <summary>DLC AppIDs the running level needs: the level's own pack plus every room, item and illness (level pools and live patients) definition that names one.</summary>
        List<uint> RequiredDlc()
        {
            var set = new SortedSet<uint>();
            try
            {
                var lv = Game.Level;
                DLCItemDefinition lp = lv == null ? null : lv.Config.GetRequiredDlcPack();
                if (lp != null) set.Add(lp.AppID);
                if (Game.WorldState != null)
                    foreach (Room r in SyncedRooms(Game.WorldState, lv))
                    {
                        if (r.Definition.DlcPackRequired != null && !r.Definition.DlcPackRequired.IsNull()) set.Add(r.Definition.DlcPackRequired.Instance.AppID);
                        if (r.FloorPlan != null)
                            foreach (RoomItem it in r.FloorPlan.Items)
                                if (it.Definition.DlcPackRequired != null && !it.Definition.DlcPackRequired.IsNull()) set.Add(it.Definition.DlcPackRequired.Instance.AppID);
                    }
                var cm = lv == null ? null : lv.CharacterManager;
                if (cm != null)
                {
                    // the level's illness pools (walk-in, time portal, ambulance) and every live patient's illness
                    foreach (string f in new[] { "_illnesses", "_illnessesTimePortal", "_illnessesAmbulance" })
                    {
                        var pool = Refl.TryGet<Dictionary<IllnessDefinition, WeightedIllness>>(cm, f);
                        if (pool != null) foreach (IllnessDefinition ill in pool.Keys) AddIllnessDlc(set, ill);
                    }
                    if (cm.Patients != null) foreach (Patient p in cm.Patients) if (p != null) AddIllnessDlc(set, p.Illness);
                }
            }
            catch (Exception ex) { Log.Error("RequiredDlc", ex); }
            return set.ToList();
        }

        static void AddIllnessDlc(SortedSet<uint> set, IllnessDefinition ill)
        {
            if (ill != null && ill.DLCPackRequired != null && !ill.DLCPackRequired.IsNull()) set.Add(ill.DLCPackRequired.Instance.AppID);
        }

        Action<bool> _loadDone;
        bool _sawLoading;
        float _loadStarted;

        /// <summary>Client: load the host's snapshot. Decodes the header, then the join flow (JoinFlow.cs) brings this copy into
        /// the right context across frames (main menu -> the host's game mode, a fresh sandbox metagame or this player's own
        /// career) and loads the host's level save with App.LoadLevel(..., saveOldLevel:false), so no slot of the player is
        /// written. Calls done(true) when OnLevelLoaded fired, done(false) when a step failed, timed out or was refused.</summary>
        public void LoadSnapshot(byte[] save, Action<bool> done)
        {
            int fb = FrameBudget.Enter(FrameBudget.S.Snapshot);   // S35-F1
            try { LoadSnapshotBody(save, done); }
            finally { FrameBudget.Exit(fb); }
        }

        void LoadSnapshotBody(byte[] save, Action<bool> done)
        {
            if (done == null) done = ok => { };
            try
            {
                var app = Game.App;
                if (app == null) { Log.Write("BRIDGE LoadSnapshot refused: the game is not up yet"); done(false); return; }
                if (_loadDone != null) { Log.Write("BRIDGE LoadSnapshot refused: load already pending"); done(false); return; }
                var r = new R(save);
                if (r.I() != SnapMagic) { Log.Write("BRIDGE LoadSnapshot: bad magic (a snapshot from another mod version?)"); done(false); return; }
                var plan = new JoinPlan();
                plan.LevelId = r.S(); int epoch = r.I(); plan.Sandbox = r.B();
                if (plan.Sandbox) plan.SandboxBlob = r.Bytes();
                int nd = r.I(); for (int i = 0; i < nd; i++) plan.Dlc.Add(unchecked((uint)r.I()));
                plan.File = r.Bytes();
                BindManifest manifest = BindManifest.Decode(r.Bytes());
                manifest.Epoch = epoch;
                plan.Manifest = manifest;
                _loadDone = done;
                BeginJoin(plan);
            }
            catch (Exception ex) { Log.Error("LoadSnapshot", ex); FinishLoad(false); }
        }

        void OnLevelLoadedForSnapshot(Level level, bool restored)
        {
            if (_loadDone == null) return;
            try { OnHostLevelLoaded(level, restored); } catch (Exception ex) { Log.Error("LoadSnapshot: level loaded", ex); }
            try { EndLoadedPickups(); } catch (Exception ex) { Log.Error("LoadSnapshot: pickups", ex); }   // SnapshotHeld.cs
            BindManifest m = _join != null ? _join.Manifest : null;
            if (m != null) ClientBind(m);
            _joinLoadInFlight = false;   // the game's load is over (EndJoin deletes the scratch save and settings)
            FinishLoad(restored);
        }

        void FinishLoad(bool ok)
        {
            var d = _loadDone; _loadDone = null;
            if (ok) JoinTimeline.Mark("loaded");
            EndJoin(ok);
            if (Game.App != null) Game.App.OnLevelLoaded -= OnLevelLoadedForSnapshot;
            // test only (bot step hold-ready, autotests only): the next successful load tells the session "loaded" N s late, so the
            // host's join pause lasts long enough for a host step to act during it (S63-8)
            if (ok && d != null && TestHoldReadySeconds > 0 && !string.IsNullOrEmpty(TwoPointCoop.Mod.Settings.AutoTest))
            {
                float hold = TestHoldReadySeconds; TestHoldReadySeconds = 0;
                _heldDone = d; _heldUntil = Time.realtimeSinceStartup + hold;
                Log.Write("BRIDGE LoadSnapshot: test hold, telling the session loaded in " + hold.ToString("0.#") + " s");
                return;
            }
            if (d != null) { try { d(ok); } catch (Exception ex) { Log.Error("LoadSnapshot callback", ex); } }
        }

        /// <summary>Test only (bot step hold-ready; ignored outside autotests): seconds the next successful snapshot load waits
        /// before it reports done; one-shot.</summary>
        internal static float TestHoldReadySeconds;
        Action<bool> _heldDone;
        float _heldUntil;

        void HeldDoneTick()
        {
            if (_heldDone == null || Time.realtimeSinceStartup < _heldUntil) return;
            var d = _heldDone; _heldDone = null;
            Log.Write("BRIDGE LoadSnapshot: test hold over, loaded");
            try { d(true); } catch (Exception ex) { Log.Error("LoadSnapshot callback", ex); }
        }

        /// <summary>Once per frame (MainScript.Update postfix): drives the join flow, and notices a level load that finished
        /// without OnLevelLoaded (it failed).</summary>
        internal void Pump()
        {
            Nested = 0;   // a native action that threw must not leave the suppression counter raised
            LifecycleTick(); LifecycleClientTick();   // Lifecycle/: the host's level coming and going, the client's hold
            var app = Game.App; if (app == null) return;
            JoinLoadTick(app);   // JoinFlow.cs: the BackupSaveBox guard ends with the game's load coroutine
            OrphanTick(app);     // JoinFlow.cs: a host level that arrived after its session ended (S27-J1)
            HeldDoneTick();      // test hold of the "loaded" report (hold-ready, S63-8)
            if (_loadDone == null) return;
            if (!JoinLoading) { AdvanceJoin(); return; }
            if (app.IsLoading) _sawLoading = true;
            else if (_sawLoading || Time.realtimeSinceStartup - _loadStarted > 5f) { Log.Write("BRIDGE LoadSnapshot: load ended without OnLevelLoaded"); FinishLoad(false); }
        }
    }
}
