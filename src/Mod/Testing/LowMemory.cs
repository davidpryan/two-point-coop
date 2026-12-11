// Test-only: a low-memory video/audio profile for test copies, so 3-4 copies of the game fit next to each other on one PC.
// Active ONLY when the game folder holds coop-test.flag AND that file has the line "lowmem=1" (run-autotest.ps1 -LowMemory writes it into
// the test copies it starts; it never touches the real install). Without both, Apply() does nothing.
//
// How the game loads graphics settings (decompiled build 1.30.0, [IL]):
//   App creates TH20.LocalPreferences through the static LocalPreferences.LoadOrCreateNew(), which reads
//   <GameOutputDirectory>\localpreferences.json (persistentDataPath: per copy, because the copy's product name differs) and then
//   calls VideoPreferences.Apply(). VideoPreferences holds a quality level (QualitySettingsIndex -> QualitySettings.SetQualityLevel) and
//   "Custom*" overrides on top of it (master texture limit 0-3 = full/half/quarter/eighth textures, shadow quality and resolution, vsync,
//   LOD bias, anisotropic filtering), plus game switches (bloom, ambient occlusion, antialiasing, depth of field, particle quality,
//   shadow/light fade distance, hospital lighting quality, character draw distance, maximum FPS (30..300)).
//   LoadOrCreateNew also honours the command line words "--force-very-low-quality" (quality level 0) and "--force-vsync-off".
// This class postfixes LoadOrCreateNew and sets the lowest of everything through the game's own property setters, so the game applies it
// the way the options menu would. Nothing here changes game logic or the simulation.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;

namespace TwoPointCoop.Mod.Testing
{
    public static class LowMemory
    {
        public static bool Enabled;
        /// <summary>"mute=1" in coop-test.flag: all the game's volumes at 0 (test copies only; the harness writes it unless -Sound).</summary>
        public static bool Mute;
        /// <summary>"noinput=1" in coop-test.flag: while the test bot runs, the game ignores keyboard and gamepad (UiInput.Unattended).</summary>
        public static bool NoInput;
        public static int Fps = 30, TextureLimit = 3;
        static Action<string> _log;
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        /// <summary>Reads "lowmem=1", "lowmem-fps=N" (30..300) and "lowmem-texlimit=0..3" from coop-test.flag; true when the patch is on.</summary>
        public static bool Apply(Harmony harmony, Action<string> log)
        {
            _log = log;
            string dir = SecondInstance.GameFolder();
            if (!SecondInstance.FlagPresent(dir)) return false;
            try
            {
                foreach (string raw in File.ReadAllLines(Path.Combine(dir, SecondInstance.FlagFile)))
                {
                    string l = raw.Trim().ToLowerInvariant(); int eq = l.IndexOf('='); if (eq <= 0) continue;
                    string k = l.Substring(0, eq).Trim(), v = l.Substring(eq + 1).Trim(); int n;
                    if (k == "lowmem") Enabled = v == "1" || v == "true";
                    else if (k == "mute") Mute = v == "1" || v == "true";
                    else if (k == "noinput") NoInput = v == "1" || v == "true";
                    else if (k == "lowmem-fps" && int.TryParse(v, out n)) Fps = Math.Max(30, Math.Min(300, n));
                    else if (k == "lowmem-texlimit" && int.TryParse(v, out n)) TextureLimit = Math.Max(0, Math.Min(3, n));
                }
            }
            catch (Exception ex) { log?.Invoke("[LowMemory] cannot read the flag file: " + ex.Message); return false; }
            if (!Enabled && !Mute) return false;
            // the game saves these settings to persistentDataPath, which is per copy only because make-test-copies.ps1 patched the product
            // name ("TPH-Coop-Test-<name>"). A flag copied by hand into the real install must not lower (and mute) the owner's settings.
            string product = "";
            try { product = UnityEngine.Application.productName ?? ""; } catch (Exception) { }
            if (!product.StartsWith("TPH-Coop-Test", StringComparison.Ordinal))
            {
                Enabled = false; Mute = false; NoInput = false;
                log?.Invoke("[LowMemory] lowmem=1 / mute=1 ignored: product name '" + product + "' is not a test copy's (its settings are the real install's)");
                return false;
            }
            var t = AccessTools.TypeByName("TH20.LocalPreferences");
            var m = t == null ? null : AccessTools.Method(t, "LoadOrCreateNew");
            if (m == null) { log?.Invoke("[LowMemory] NOT FOUND: TH20.LocalPreferences.LoadOrCreateNew (game build changed?)"); return false; }
            harmony.Patch(m, postfix: new HarmonyMethod(typeof(LowMemory), nameof(After)));
            log?.Invoke("[LowMemory] " + (Enabled ? "low-memory profile on (max fps " + Fps + ", texture limit " + TextureLimit + ")" : "") + (Enabled && Mute ? "; " : "") + (Mute ? "muted (test harness)" : ""));
            return true;
        }

        static void After(object __result)
        {
            try { ApplyTo(__result); }
            catch (Exception ex) { _log?.Invoke("[LowMemory] failed: " + ex); }
        }

        /// <summary>Sets the lowest settings on a LocalPreferences instance.</summary>
        public static void ApplyTo(object prefs)
        {
            if (prefs == null) return;
            object video = Get(prefs, "Video"), audio = Get(prefs, "Audio");
            var done = new List<string>(); var failed = new List<string>();
            if (video != null && Enabled)
            {
                // the quality level first: it resets the custom values to that level's defaults, then ours go on top
                Set(video, "QualitySettingsIndex", 0, done, failed);
                Set(video, "Bloom", false, done, failed);
                Set(video, "AmbientOcclusion", false, done, failed);
                Set(video, "Antialiasing", false, done, failed);
                Set(video, "DepthOfField", false, done, failed);
                Set(video, "Particles", 0, done, failed);                    // ParticleQualityMode.Low
                Set(video, "ShadowFadeDistance", 0, done, failed);           // Near
                Set(video, "LightFadeDistance", 0, done, failed);            // Near
                Set(video, "HospitalLightingQuality", 0, done, failed);      // Low
                Set(video, "CustomMasterTextureLimit", TextureLimit, done, failed);   // 0 full .. 3 eighth-size textures
                Set(video, "CustomShadowQuality", 0, done, failed);          // ShadowQuality.Disable
                Set(video, "CustomVSyncCount", 0, done, failed);
                Set(video, "CustomAnisotropicFiltering", 0, done, failed);   // Disable
                Set(video, "MaximumFPS", Fps, done, failed);
                var apply = video.GetType().GetMethod("Apply", All, null, Type.EmptyTypes, null);
                if (apply != null) { try { apply.Invoke(video, null); done.Add("Apply()"); } catch (Exception ex) { failed.Add("Apply(): " + (ex.InnerException ?? ex).Message); } }
            }
            if (audio != null && (Enabled || Mute))
                foreach (string n in new[] { "MasterVolume", "MusicVolume", "SFXVolume", "TannoyVolume", "DJVolume" }) Set(audio, n, 0f, done, failed);
            _log?.Invoke("[LowMemory] applied: " + string.Join(", ", done.ToArray()) + (failed.Count > 0 ? " | FAILED: " + string.Join("; ", failed.ToArray()) : ""));
        }

        static object Get(object o, string name)
        {
            var p = o.GetType().GetProperty(name, All);
            return p == null ? null : p.GetValue(o, null);
        }

        static void Set(object o, string name, object value, List<string> done, List<string> failed)
        {
            try
            {
                var p = o.GetType().GetProperty(name, All);
                var setter = p == null ? null : p.GetSetMethod(true);
                if (setter == null) { failed.Add(name + " (no setter)"); return; }
                Type pt = p.PropertyType, real = Nullable.GetUnderlyingType(pt) ?? pt;
                object v = value;
                if (real.IsEnum) v = Enum.ToObject(real, Convert.ToInt32(value));
                else if (real != value.GetType()) v = Convert.ChangeType(value, real);
                setter.Invoke(o, new[] { v });   // a boxed T goes into a Nullable<T> parameter as it is
                done.Add(name + "=" + value);
            }
            catch (Exception ex) { failed.Add(name + ": " + (ex.InnerException ?? ex).Message); }
        }
    }
}
