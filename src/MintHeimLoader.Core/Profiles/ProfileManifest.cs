namespace MintHeimLoader.Core.Profiles;

public sealed class InstalledMod
{
    public required string FullName { get; set; }
    public required string Version { get; set; }
    public bool Enabled { get; set; } = true;

    /// <summary>True when installed only because another mod needs it.</summary>
    public bool IsDependency { get; set; }

    /// <summary>Paths relative to the profile overlay, as originally extracted (never the ".old" form).</summary>
    public List<string> Files { get; set; } = [];
}

public sealed class ProfileManifest
{
    public required string Name { get; set; }

    /// <summary>
    /// The user's preferred load order, first loads first. BepInEx always sorts by declared plugin
    /// dependencies first, so this only decides between mods that do not depend on each other.
    /// </summary>
    public List<InstalledMod> Mods { get; set; } = [];

    public InstalledMod? Find(string fullName) =>
        Mods.FirstOrDefault(m => string.Equals(m.FullName, fullName, StringComparison.OrdinalIgnoreCase));
}
