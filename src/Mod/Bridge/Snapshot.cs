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
        internal const string SnapshotName = "coopsnap";

        static string ScratchDir()
        {
            string d = Path.Combine(Application.temporaryCachePath, "coop");
            Directory.CreateDirectory(d);
            return d;
        }

        public byte[] SaveSnapshot()
        {
            if (!InLevel) return null;
            HeldForSave held = PutHeldItemBack();   // the item the host is moving: saved where it was lifted from, not sold on load
            try
            {
                BindManifest manifest = HostNumber();   // host: stable NetIds (new objects only) for rooms/items/staff/patients, manifest rides with the save
                string path = Path.Combine(ScratchDir(), SnapshotName + ".sav");
                foreach (string f in Directory.GetFiles(Path.GetDirectoryName(path), SnapshotName + "*")) { try { File.Delete(f); } catch (Exception) { } }
                var app = Game.App;
                object saveData = Refl.Call(app, "CreateSaveData");
                SnapshotRedirect = path;
                bool ok;
                try { ok = (bool)Refl.Call(app.SaveSystem, "SaveLevelImplementationInner", saveData, SnapshotName, 0); }
                finally { SnapshotRedirect = null; }
                if (!ok || !File.Exists(path)) { Log.Write("BRIDGE SaveSnapshot: game wrote no file (bankrupt level?)"); return null; }
                byte[] file = File.ReadAllBytes(path);
                Log.Write("BRIDGE SaveSnapshot: " + file.Length + " bytes, epoch " + Ids.Epoch);
                SandboxSettings sandbox = SandboxSaveManager.CurrentSettings;
                var w = new W().I(SnapMagic).S(LevelId).I(Ids.Epoch).B(sandbox != null);
                if (sandbox != null) w.Bytes(EncodeSandboxSettings(sandbox));
                List<uint> dlc = RequiredDlc();
                w.I(dlc.Count); foreach (uint d in dlc) w.I(unchecked((int)d));
                return w.Bytes(file).Bytes(manifest.Encode()).ToArray();
            }
            catch (Exception ex) { Log.Error("SaveSnapshot", ex); SnapshotRedirect = null; return null; }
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

        /// <summary>DLC AppIDs the running level needs: the level's own pack plus every room and item definition that names one.</summary>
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
            }
            catch (Exception ex) { Log.Error("RequiredDlc", ex); }
            return set.ToList();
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
            FinishLoad(restored);
        }

        void FinishLoad(bool ok)
        {
            var d = _loadDone; _loadDone = null;
            EndJoin(ok);
            if (Game.App != null) Game.App.OnLevelLoaded -= OnLevelLoadedForSnapshot;
            if (d != null) { try { d(ok); } catch (Exception ex) { Log.Error("LoadSnapshot callback", ex); } }
        }

        /// <summary>Once per frame (MainScript.Update postfix): drives the join flow, and notices a level load that finished
        /// without OnLevelLoaded (it failed).</summary>
        internal void Pump()
        {
            Nested = 0;   // a native action that threw must not leave the suppression counter raised
            LifecycleTick(); LifecycleClientTick();   // Lifecycle/: the host's level coming and going, the client's hold
            if (_loadDone == null) return;
            var app = Game.App; if (app == null) return;
            if (!JoinLoading) { AdvanceJoin(); return; }
            if (app.IsLoading) _sawLoading = true;
            else if (_sawLoading || Time.realtimeSinceStartup - _loadStarted > 5f) { Log.Write("BRIDGE LoadSnapshot: load ended without OnLevelLoaded"); FinishLoad(false); }
        }
    }
}
