namespace ScreenWatcher.GunSwap;

/// <summary>Hidden owner gate: the gun swap exists only while this file is in the data folder.
/// Checked once at start; without it no row is shown and no gun swap object is created.</summary>
public static class OwnerFeatures
{
    public const string FlagName = "owner-features.flag";

    public static bool Enabled(string dataRoot) => File.Exists(Path.Combine(dataRoot, FlagName));
}
