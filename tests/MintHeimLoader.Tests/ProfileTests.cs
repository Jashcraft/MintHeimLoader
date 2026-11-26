using System.IO.Compression;
using MintHeimLoader.Core.Game;
using MintHeimLoader.Core.Profiles;

namespace MintHeimLoader.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(), "mintheim-tests-" + Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
    }

    public string Zip(string name, params (string Entry, string Content)[] entries)
    {
        var path = System.IO.Path.Combine(Path, name);
        // Several helpers may ask for the same name; keep each zip distinct instead of failing.
        for (var n = 2; File.Exists(path); n++)
            path = System.IO.Path.Combine(Path, $"{System.IO.Path.GetFileNameWithoutExtension(name)}-{n}{System.IO.Path.GetExtension(name)}");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, content) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
            writer.Write(content);
        }

        return path;
    }
}

public class ModInstallerRoutingTests
{
    [Theory]
    [InlineData("manifest.json", "A-B", null)]
    [InlineData("README.md", "A-B", null)]
    [InlineData("icon.png", "A-B", null)]
    [InlineData("B.dll", "A-B", "BepInEx/plugins/A-B/B.dll")]
    [InlineData("plugins/B.dll", "A-B", "BepInEx/plugins/A-B/B.dll")]
    [InlineData("patchers/P.dll", "A-B", "BepInEx/patchers/A-B/P.dll")]
    [InlineData("monomod/M.mm.dll", "A-B", "BepInEx/monomod/A-B/M.mm.dll")]
    [InlineData("config/B.cfg", "A-B", "BepInEx/config/B.cfg")]
    [InlineData("BepInEx/plugins/X.dll", "A-B", "BepInEx/plugins/X.dll")]
    [InlineData("assets/bundle", "A-B", "BepInEx/plugins/A-B/assets/bundle")]
    [InlineData("plugins\\B.dll", "A-B", "BepInEx/plugins/A-B/B.dll")]
    public void RoutesEntries(string entry, string fullName, string? expected) =>
        Assert.Equal(expected, ModInstaller.Route(entry, fullName));

    [Theory]
    [InlineData("manifest.json", null)]
    [InlineData("BepInExPack_Valheim/winhttp.dll", "winhttp.dll")]
    [InlineData("BepInExPack_Valheim/BepInEx/core/BepInEx.dll", "BepInEx/core/BepInEx.dll")]
    public void UnwrapsTheLoaderPack(string entry, string? expected) =>
        Assert.Equal(expected, ModInstaller.Route(entry, ModInstaller.LoaderPackage));
}

public class ProfileTests
{
    private static (TempDir Dir, ProfileStore Store, ModInstaller Installer) Setup()
    {
        var dir = new TempDir();
        var store = new ProfileStore(System.IO.Path.Combine(dir.Path, "data"));
        return (dir, store, new ModInstaller(store));
    }

    [Fact]
    public void CreatesListsClonesAndDeletesProfiles()
    {
        var (dir, store, installer) = Setup();
        using var _ = dir;

        var vanilla = store.Create("Vanilla+");
        installer.Install(vanilla, "A-B", "1.0.0", dir.Zip("b.zip", ("B.dll", "x")), isDependency: false);

        store.Clone("Vanilla+", "Experiments");

        Assert.Equal(["Experiments", "Vanilla+"], store.List());
        Assert.True(File.Exists(System.IO.Path.Combine(store.OverlayPath("Experiments"), "BepInEx/plugins/A-B/B.dll")));
        Assert.Single(store.Load("Experiments").Mods);

        store.Delete("Experiments");
        Assert.Equal(["Vanilla+"], store.List());
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("a/b")]
    public void RejectsUnsafeProfileNames(string name)
    {
        var (dir, store, _) = Setup();
        using var _ = dir;

        Assert.Throws<ArgumentException>(() => store.Create(name));
    }

    [Fact]
    public void InstallRecordsFilesAndUninstallRemovesThemAndEmptyFolders()
    {
        var (dir, store, installer) = Setup();
        using var _ = dir;
        var profile = store.Create("p");

        installer.Install(profile, "A-B", "1.0.0",
            dir.Zip("b.zip", ("manifest.json", "{}"), ("plugins/B.dll", "x"), ("config/B.cfg", "c")), false);

        var overlay = store.OverlayPath("p");
        Assert.True(File.Exists(System.IO.Path.Combine(overlay, "BepInEx/plugins/A-B/B.dll")));
        Assert.Equal(2, profile.Find("A-B")!.Files.Count);

        installer.Uninstall(profile, "A-B");

        Assert.Empty(profile.Mods);
        Assert.Empty(Directory.EnumerateFileSystemEntries(overlay));
    }

    [Fact]
    public void UpgradeReplacesOldFilesAndKeepsPosition()
    {
        var (dir, store, installer) = Setup();
        using var _ = dir;
        var profile = store.Create("p");

        installer.Install(profile, "A-First", "1.0.0", dir.Zip("1.zip", ("Old.dll", "x")), false);
        installer.Install(profile, "A-Second", "1.0.0", dir.Zip("2.zip", ("S.dll", "x")), false);
        installer.Install(profile, "A-First", "2.0.0", dir.Zip("3.zip", ("New.dll", "x")), false);

        var overlay = store.OverlayPath("p");
        Assert.False(File.Exists(System.IO.Path.Combine(overlay, "BepInEx/plugins/A-First/Old.dll")));
        Assert.True(File.Exists(System.IO.Path.Combine(overlay, "BepInEx/plugins/A-First/New.dll")));
        Assert.Equal(["A-First", "A-Second"], profile.Mods.Select(m => m.FullName));
        Assert.Equal("2.0.0", profile.Mods[0].Version);
    }

    [Fact]
    public void DisablingRenamesDllsAndEnablingRestoresThem()
    {
        var (dir, store, installer) = Setup();
        using var _ = dir;
        var profile = store.Create("p");
        var mod = installer.Install(profile, "A-B", "1.0.0", dir.Zip("b.zip", ("B.dll", "x"), ("data.txt", "y")), false);
        var dll = System.IO.Path.Combine(store.OverlayPath("p"), "BepInEx/plugins/A-B/B.dll");

        installer.SetEnabled(profile, mod, false);
        Assert.False(File.Exists(dll));
        Assert.True(File.Exists(dll + ".old"));
        Assert.False(store.Load("p").Mods[0].Enabled);

        installer.SetEnabled(profile, mod, true);
        Assert.True(File.Exists(dll));
    }

    [Fact]
    public void RejectsZipSlipEntries()
    {
        var (dir, store, installer) = Setup();
        using var _ = dir;
        var profile = store.Create("p");

        var zip = dir.Zip("evil.zip", ("../../escape.dll", "x"));

        Assert.Throws<InvalidDataException>(() => installer.Install(profile, "A-Evil", "1.0.0", zip, false));
    }

    [Fact]
    public void ActivatorSwapsProfilesAndRemovesOnlyItsOwnLinks()
    {
        var (dir, store, installer) = Setup();
        using var _ = dir;
        var game = System.IO.Path.Combine(dir.Path, "Valheim");
        Directory.CreateDirectory(game);
        File.WriteAllText(System.IO.Path.Combine(game, "valheim.exe"), "game");

        foreach (var name in new[] { "one", "two" })
        {
            var profile = store.Create(name);
            installer.Install(profile, "A-Mod", "1.0.0", dir.Zip($"{name}.zip", ($"{name}.dll", "x")), false);
            File.WriteAllText(System.IO.Path.Combine(store.OverlayPath(name), "winhttp.dll"), name);
        }

        var activator = new ProfileActivator(game);

        activator.Activate(store.OverlayPath("one"));
        Assert.True(File.Exists(System.IO.Path.Combine(game, "BepInEx/plugins/A-Mod/one.dll")));
        Assert.Equal("one", File.ReadAllText(System.IO.Path.Combine(game, "winhttp.dll")));

        activator.Activate(store.OverlayPath("two")); // hot swap
        Assert.False(File.Exists(System.IO.Path.Combine(game, "BepInEx/plugins/A-Mod/one.dll")));
        Assert.True(File.Exists(System.IO.Path.Combine(game, "BepInEx/plugins/A-Mod/two.dll")));
        Assert.Equal("two", File.ReadAllText(System.IO.Path.Combine(game, "winhttp.dll")));

        activator.Deactivate();
        Assert.False(Directory.Exists(System.IO.Path.Combine(game, "BepInEx")));
        Assert.True(File.Exists(System.IO.Path.Combine(game, "valheim.exe")));
        Assert.Null(activator.ActiveOverlay);
    }

    [Fact]
    public void ActivatorRefusesToOverwriteRealFilesAndChangesNothing()
    {
        var (dir, store, installer) = Setup();
        using var _ = dir;
        var game = System.IO.Path.Combine(dir.Path, "Valheim");
        Directory.CreateDirectory(System.IO.Path.Combine(game, "BepInEx")); // a manual install
        var profile = store.Create("p");
        installer.Install(profile, "A-Mod", "1.0.0", dir.Zip("m.zip", ("m.dll", "x")), false);
        File.WriteAllText(System.IO.Path.Combine(store.OverlayPath("p"), "winhttp.dll"), "x");

        var activator = new ProfileActivator(game);

        Assert.Throws<ProfileActivationException>(() => activator.Activate(store.OverlayPath("p")));
        Assert.False(File.Exists(System.IO.Path.Combine(game, "winhttp.dll")));
        Assert.True(Directory.Exists(System.IO.Path.Combine(game, "BepInEx")));
    }
}

public class GameLocatorTests
{
    [Fact]
    public void FindsGameInASecondaryLibraryFolder()
    {
        using var dir = new TempDir();
        var steam = System.IO.Path.Combine(dir.Path, "Steam");
        var library2 = System.IO.Path.Combine(dir.Path, "games");
        Directory.CreateDirectory(System.IO.Path.Combine(steam, "steamapps"));
        Directory.CreateDirectory(System.IO.Path.Combine(library2, "steamapps/common/Valheim"));
        File.WriteAllText(System.IO.Path.Combine(library2, "steamapps/common/Valheim/valheim.exe"), "");
        File.WriteAllText(System.IO.Path.Combine(steam, "steamapps/libraryfolders.vdf"),
            $$"""
            "libraryfolders" { "0" { "path" "{{steam}}" } "1" { "path" "{{library2}}" } }
            """);

        var found = GameLocator.FindValheim(steamRoots: [steam]);

        Assert.Equal(System.IO.Path.Combine(library2, "steamapps/common/Valheim"), found);
    }

    [Fact]
    public void ReturnsNullWhenNotInstalled()
    {
        using var dir = new TempDir();

        Assert.Null(GameLocator.FindValheim(steamRoots: [dir.Path]));
    }
}
