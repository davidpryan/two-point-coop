using System;
using System.Collections.Generic;
using System.IO;
using TH20;
using UnityEngine;

namespace TwoPointCoop.Mod.Bridge
{
    public sealed partial class GameBridge
    {
        // Snapshot = our own tiny header + the game's own level save file (SaveSystem.SaveLevelImplementationInner), written to a
        // scratch file in Application.temporaryCachePath (never a Slot folder, so Steam Cloud / the player's saves are untouched).
        // Header: int magic, string levelId, int epoch, byte[] saveFile.

        const int SnapMagic = 0x43534E50;   // "CSNP"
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
                BindByOrder(null);   // host: new epoch, number rooms/items/staff/patients in save order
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
                return new W().I(SnapMagic).S(LevelId).I(Ids.Epoch).Bytes(file).ToArray();
            }
            catch (Exception ex) { Log.Error("SaveSnapshot", ex); SnapshotRedirect = null; return null; }
        }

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
                if (r.I() != SnapMagic) { Log.Write("BRIDGE LoadSnapshot: bad magic"); done(false); return; }
                string levelId = r.S(); int epoch = r.I(); byte[] file = r.Bytes();
                LevelConfig cfg = app.Metagame.LevelList.GetLevelConfigByID(levelId);
                if (cfg == null) { Log.Write("BRIDGE LoadSnapshot: this copy has no level " + levelId); done(false); return; }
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
            BindByOrder(_loadEpoch);
            FinishLoad(restored);
        }

        void FinishLoad(bool ok)
        {
            var d = _loadDone; _loadDone = null;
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
