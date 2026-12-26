using System.IO;
using BepInEx;
using BepInEx.Unity.IL2CPP;

/// <summary>Loader test only: writes down where BepInEx thinks the game is, which proves that plugins are loaded.</summary>
[BepInPlugin("tpc.loaderprobe", "Loader probe", "1.0.0")]
public class LoaderProbe : BasePlugin
{
    public override void Load()
    {
        File.WriteAllText(Path.Combine(Paths.BepInExRootPath, "probe.txt"), "root=" + Paths.GameRootPath + "\ndata=" + Paths.GameDataPath + "\n");
    }
}
