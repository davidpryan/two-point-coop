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
        // Header: int magic, string levelId, int epoch, bool sandbox, int dlcCount + uint[] dlc (AppIDs the level needs),
        // byte[] saveFile, byte[] bindManifest (NetIds: see Entities.cs). The old "CSNP" layout is refused.

        const int SnapMagic = 0x32534E50;   // "PNS2"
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
                var w = new W().I(SnapMagic).S(LevelId).I(Ids.Epoch).B(SandboxSaveManager.CurrentSettings != null);
                List<uint> dlc = RequiredDlc();
                w.I(dlc.Count); foreach (uint d in dlc) w.I(unchecked((int)d));
                return w.Bytes(file).Bytes(manifest.Encode()).ToArray();
            }
            catch (Exception ex) { Log.Error("SaveSnapshot", ex); SnapshotRedirect = null; return null; }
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
                    foreach (Room r in Game.WorldState.AllRooms)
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

        BindManifest _loadManifest;
        Action<bool> _loadDone;
        int _loadEpoch;
        bool _sawLoading;
        float _loadStarted;

        /// <summary>Client: load the host's level save with App.LoadLevel(..., saveOldLevel:false), so the player's own slot is not
        /// auto-saved over. Calls done(true) when OnLevelLoaded fired, done(false) when the load failed or was refused.</summary>
        public void LoadSnapshot(byte[] save, Action<bool> done)
        {
            if (done == null) done = ok => { };
            try
            {
                var app = Game.App;
                if (app == null || app.IsLoading) { Log.Write("BRIDGE LoadSnapshot refused: app not ready"); done(false); return; }
                if (_loadDone != null) { Log.Write("BRIDGE LoadSnapshot refused: load already pending"); done(false); return; }
                var r = new R(save);
                if (r.I() != SnapMagic) { Log.Write("BRIDGE LoadSnapshot: bad magic (a snapshot from another mod version?)"); done(false); return; }
                string levelId = r.S(); int epoch = r.I(); bool hostSandbox = r.B();
                var dlc = new List<uint>(); int nd = r.I(); for (int i = 0; i < nd; i++) dlc.Add(unchecked((uint)r.I()));
                byte[] file = r.Bytes();
                BindManifest manifest = BindManifest.Decode(r.Bytes());
                manifest.Epoch = epoch;

                // No career check is made by App.LoadLevel itself (those live in the world-map menus), so a level this career has
                // not unlocked loads fine. What it does need is checked here, so a failure is a clean refusal and not a hung load.
                if (app.Metagame == null) { Log.Write("BRIDGE LoadSnapshot refused: no career or sandbox is loaded yet (open a game from the main menu first)"); done(false); return; }
                if (hostSandbox != (SandboxSaveManager.CurrentSettings != null)) { Log.Write("BRIDGE LoadSnapshot refused: host " + (hostSandbox ? "plays a sandbox" : "plays the career") + " and this copy does not (Level.IsSandbox() reads a static)"); done(false); return; }
                LevelConfig cfg = app.Metagame.LevelList.GetLevelConfigByID(levelId);
                if (cfg == null) { Log.Write("BRIDGE LoadSnapshot: this copy has no level " + levelId); done(false); return; }
                foreach (uint d in dlc)
                    if (!DLCUtils.IsDLCInstalled(d)) { Log.Write("BRIDGE LoadSnapshot refused: the save needs DLC " + d + " which is not installed here"); done(false); return; }
                if (Application.CanStreamedLevelBeLoaded(cfg.SceneName) == false) { Log.Write("BRIDGE LoadSnapshot refused: scene " + cfg.SceneName + " is not in this install"); done(false); return; }
                _loadManifest = manifest;
                string path = Path.Combine(ScratchDir(), SnapshotName + ".sav");
                File.WriteAllBytes(path, file);
                var header = new SaveFileHeader();
                header.SetFilePath(path, SnapshotName + ".sav");
                _loadDone = done; _loadEpoch = epoch; _sawLoading = false; _loadStarted = Time.realtimeSinceStartup;
                app.OnLevelLoaded += OnLevelLoadedForSnapshot;
                app.LoadLevel(cfg, header, false, false);
                if (app.MetagameMap != null && app.MetagameMap.IsVisible) app.MetagameMap.CloseAfterLoad();
            }
            catch (Exception ex) { Log.Error("LoadSnapshot", ex); FinishLoad(false); }
        }

        void OnLevelLoadedForSnapshot(Level level, bool restored)
        {
            if (_loadDone == null) return;
            if (_loadManifest != null) ClientBind(_loadManifest);
            _loadManifest = null;
            FinishLoad(restored);
        }

        void FinishLoad(bool ok)
        {
            var d = _loadDone; _loadDone = null; _loadManifest = null;
            if (Game.App != null) Game.App.OnLevelLoaded -= OnLevelLoadedForSnapshot;
            if (d != null) { try { d(ok); } catch (Exception ex) { Log.Error("LoadSnapshot callback", ex); } }
        }

        /// <summary>Once per frame (MainScript.Update postfix): notice a load that finished without OnLevelLoaded (it failed).</summary>
        internal void Pump()
        {
            Nested = 0;   // a native action that threw must not leave the suppression counter raised
            if (_loadDone == null) return;
            var app = Game.App; if (app == null) return;
            if (app.IsLoading) _sawLoading = true;
            else if (_sawLoading || Time.realtimeSinceStartup - _loadStarted > 5f) { Log.Write("BRIDGE LoadSnapshot: load ended without OnLevelLoaded"); FinishLoad(false); }
        }
    }
}
