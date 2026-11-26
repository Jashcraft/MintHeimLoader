using System.IO.Compression;
using MintHeimLoader.Core.Profiles;

namespace MintHeimLoader.Tests;

public class ProfileExportImportTests
{
    private const string Manifest = "mintheimloader-profile.json";

    private sealed class Scene : IDisposable
    {
        public TempDir Dir { get; } = new();
        public ProfileStore Store { get; }
        public ModInstaller Installer { get; }

        public Scene()
        {
            Store = new ProfileStore(System.IO.Path.Combine(Dir.Path, "data"));
            Installer = new ModInstaller(Store);
        }

        public string LoaderZip => Dir.Zip("loader.zip", ("manifest.json", "{}"),
            ("BepInExPack_Valheim/winhttp.dll", "x"), ("BepInExPack_Valheim/BepInEx/core/BepInEx.Preloader.dll", "x"));

        /// <summary>A profile with BepInEx, two mods (one disabled) and some settings.</summary>
        public ProfileManifest BuildSource(string name = "Source")
        {
            var profile = Store.Create(name);
            Installer.Install(profile, ModInstaller.LoaderPackage, "5.4.2360", LoaderZip, true);
            Installer.Install(profile, "Owner-Alpha", "1.0.0", Dir.Zip("alpha.zip", ("Alpha.dll", "a")), false);
            Installer.Install(profile, "Owner-Beta", "2.1.0", Dir.Zip("beta.zip", ("Beta.dll", "b")), false);
            Installer.SetEnabled(profile, profile.Find("Owner-Beta")!, false);

            var config = System.IO.Path.Combine(Store.OverlayPath(name), "BepInEx", "config");
            Directory.CreateDirectory(System.IO.Path.Combine(config, "sub"));
            File.WriteAllText(System.IO.Path.Combine(config, "owner.alpha.cfg"), "Speed = 9");
            File.WriteAllText(System.IO.Path.Combine(config, "sub", "extra.yml"), "a: 1");
            File.WriteAllText(System.IO.Path.Combine(config, "LogOutput.log"), "noise"); // not a settings file
            Store.Save(profile);
            return profile;
        }

        public string Export(ProfileManifest profile) =>
            Export(profile, System.IO.Path.Combine(Dir.Path, "out" + ProfileArchiveFile.Extension));

        public string Export(ProfileManifest profile, string path)
        {
            ProfileArchiveFile.Export(Store, profile, path);
            return path;
        }

        /// <summary>Zips by mod name for the importer to "download".</summary>
        public ModFetcher Fetch(
            Dictionary<string, (string Zip, string Version)>? available = null)
        {
            available ??= new()
            {
                [ModInstaller.LoaderPackage] = (LoaderZip, "5.4.2360"),
                ["Owner-Alpha"] = (Dir.Zip("alpha2.zip", ("Alpha.dll", "a"), ("Alpha.cfg", "default")), "1.0.0"),
                ["Owner-Beta"] = (Dir.Zip("beta2.zip", ("Beta.dll", "b")), "2.1.0"),
            };

            return (mod, _, _) => Task.FromResult(available.TryGetValue(mod.FullName, out var a) ? new FetchedMod(a.Zip, a.Version) : null);
        }

        public void Dispose() => Dir.Dispose();
    }

    private static string Overlay(Scene s, string name) => s.Store.OverlayPath(name);

    // ---- export & read ---------------------------------------------------------------------------

    [Fact]
    public void ExportThenReadRoundTripsTheRecipe()
    {
        using var scene = new Scene();
        var source = scene.BuildSource();

        var file = scene.Export(source);
        var archive = ProfileArchiveFile.Read(file);

        Assert.Equal("Source", archive.Name);
        Assert.Equal(
            [(ModInstaller.LoaderPackage, "5.4.2360", true, true), ("Owner-Alpha", "1.0.0", true, false), ("Owner-Beta", "2.1.0", false, false)],
            archive.Mods.Select(m => (m.FullName, m.Version, m.Enabled, m.IsDependency)));
        Assert.Equal(["owner.alpha.cfg", "sub/extra.yml"], archive.ConfigFiles.Order());
    }

    [Fact]
    public void ExportHoldsOnlyTheRecipeAndSettingsNotTheModsThemselves()
    {
        using var scene = new Scene();
        var file = scene.Export(scene.BuildSource());

        using var zip = ZipFile.OpenRead(file);

        Assert.Equal(["config/owner.alpha.cfg", "config/sub/extra.yml", Manifest], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ExportReportsWhatItSkippedAndLeavesNoTempFile()
    {
        using var scene = new Scene();
        var source = scene.BuildSource();
        var path = System.IO.Path.Combine(scene.Dir.Path, "x" + ProfileArchiveFile.Extension);

        var summary = ProfileArchiveFile.Export(scene.Store, source, path);

        Assert.Equal(new ExportSummary(3, 2, 1), summary); // the .log was skipped
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void ExportNeverFollowsALinkOutOfTheConfigFolder()
    {
        if (OperatingSystem.IsWindows()) return;
        using var scene = new Scene();
        var source = scene.BuildSource();
        var secret = System.IO.Path.Combine(scene.Dir.Path, "secret.txt");
        File.WriteAllText(secret, "private");
        File.CreateSymbolicLink(System.IO.Path.Combine(Overlay(scene, "Source"), "BepInEx", "config", "leak.cfg"), secret);

        var archive = ProfileArchiveFile.Read(scene.Export(source));

        Assert.DoesNotContain("leak.cfg", archive.ConfigFiles);
    }

    [Fact]
    public void ExportingAProfileWithNoSettingsWorks()
    {
        using var scene = new Scene();
        var profile = scene.Store.Create("Empty");

        var archive = ProfileArchiveFile.Read(scene.Export(profile));

        Assert.Empty(archive.Mods);
        Assert.Empty(archive.ConfigFiles);
    }

    private static string Craft(Scene s, string json, params (string Entry, string Content)[] files)
    {
        var all = new List<(string, string)> { (Manifest, json) };
        all.AddRange(files);
        return s.Dir.Zip($"{Guid.NewGuid():N}.zip", all.ToArray());
    }

    private const string GoodJson = """{"Format":1,"Name":"Shared","Mods":[{"FullName":"Owner-Alpha","Version":"1.0.0"}]}""";

    [Fact]
    public void AcceptsAMinimalHandWrittenFile()
    {
        using var scene = new Scene();

        var archive = ProfileArchiveFile.Read(Craft(scene, GoodJson, ("config/a.cfg", "x")));

        Assert.Equal("Shared", archive.Name);
        var mod = Assert.Single(archive.Mods);
        Assert.True(mod.Enabled); // enabled unless the file says otherwise
    }

    [Theory]
    [InlineData("config/../evil.cfg")]
    [InlineData("config/sub/../../evil.cfg")]
    [InlineData("config//double.cfg")]
    [InlineData("config/back\\slash.cfg")]
    [InlineData("config/C:/win.cfg")]
    [InlineData("/etc/passwd.cfg")]
    [InlineData("plugins/Sneaky.cfg")]
    [InlineData("config/ . /x.cfg")]
    public void RefusesUnsafePaths(string entry)
    {
        using var scene = new Scene();

        var ex = Assert.Throws<ProfileArchiveException>(() => ProfileArchiveFile.Read(Craft(scene, GoodJson, (entry, "x"))));

        Assert.Contains("unsafe", ex.Message);
    }

    [Theory]
    [InlineData("config/Evil.dll")]
    [InlineData("config/run.sh")]
    [InlineData("config/noextension")]
    [InlineData("config/payload.exe")]
    public void RefusesFilesThatAreNotSettings(string entry)
    {
        using var scene = new Scene();

        var ex = Assert.Throws<ProfileArchiveException>(() => ProfileArchiveFile.Read(Craft(scene, GoodJson, (entry, "x"))));

        Assert.Contains("isn't a settings file", ex.Message);
    }

    [Theory]
    [InlineData("""{"Format":1,"Mods":[{"FullName":"no-dash-here!","Version":"1.0.0"}]}""", "valid Thunderstore")]
    [InlineData("""{"Format":1,"Mods":[{"FullName":"Owner-Name","Version":"banana"}]}""", "invalid version")]
    [InlineData("""{"Format":1,"Mods":[{"FullName":"../../Owner-Name","Version":"1.0.0"}]}""", "valid Thunderstore")]
    [InlineData("""{"Format":2,"Mods":[]}""", "newer version")]
    [InlineData("""{"Format":0,"Mods":[]}""", "damaged")]
    [InlineData("not json at all", "damaged")]
    public void RefusesBadManifests(string json, string expectedInMessage)
    {
        using var scene = new Scene();

        var ex = Assert.Throws<ProfileArchiveException>(() => ProfileArchiveFile.Read(Craft(scene, json)));

        Assert.Contains(expectedInMessage, ex.Message);
    }

    [Fact]
    public void RefusesFilesThatAreNotProfilesAtAll()
    {
        using var scene = new Scene();
        var notZip = System.IO.Path.Combine(scene.Dir.Path, "notes.mhprofile");
        File.WriteAllText(notZip, "hello");

        Assert.Contains("isn't a MintHeimLoader profile", Assert.Throws<ProfileArchiveException>(() => ProfileArchiveFile.Read(notZip)).Message);

        var otherZip = scene.Dir.Zip("other.zip", ("readme.txt", "x"));
        Assert.Contains("no profile description", Assert.Throws<ProfileArchiveException>(() => ProfileArchiveFile.Read(otherZip)).Message);

        Assert.Throws<FileNotFoundException>(() => ProfileArchiveFile.Read(System.IO.Path.Combine(scene.Dir.Path, "missing.mhprofile")));
    }

    [Fact]
    public void RefusesAbsurdSizesAndCounts()
    {
        using var scene = new Scene();

        var huge = Assert.Throws<ProfileArchiveException>(() =>
            ProfileArchiveFile.Read(Craft(scene, GoodJson, ("config/big.cfg", new string('a', 9 * 1024 * 1024)))));
        Assert.Contains("too large", huge.Message);

        var manyMods = "[" + string.Join(",", Enumerable.Range(0, 501).Select(i => $$"""{"FullName":"O-M{{i}}","Version":"1.0.0"}""")) + "]";
        Assert.Contains("more than expected", Assert.Throws<ProfileArchiveException>(() =>
            ProfileArchiveFile.Read(Craft(scene, $$"""{"Format":1,"Mods":{{manyMods}}}"""))).Message);

        var manyFiles = Enumerable.Range(0, 1001).Select(i => ($"config/f{i}.cfg", "x")).ToArray();
        Assert.Contains("far more", Assert.Throws<ProfileArchiveException>(() => ProfileArchiveFile.Read(Craft(scene, GoodJson, manyFiles))).Message);
    }

    [Fact]
    public void IgnoresDuplicateModsAndNamesAnUnnamedProfile()
    {
        using var scene = new Scene();
        var json = """{"Format":1,"Name":"  ","Mods":[{"FullName":"A-B","Version":"1.0.0"},{"FullName":"a-b","Version":"2.0.0"}]}""";

        var archive = ProfileArchiveFile.Read(Craft(scene, json));

        Assert.Equal("Imported profile", archive.Name);
        Assert.Equal("1.0.0", Assert.Single(archive.Mods).Version);
    }

    // ---- import ----------------------------------------------------------------------------------

    private static ProfileImporter Importer(Scene s) => new(s.Store, s.Installer);

    [Fact]
    public async Task ImportsAsANewProfileWithModsInOrderSettingsAndDisabledState()
    {
        using var scene = new Scene();
        var file = scene.Export(scene.BuildSource());
        var archive = ProfileArchiveFile.Read(file);

        var result = await Importer(scene).ImportAsync(file, archive, "Copy", ImportMode.CreateNew, scene.Fetch());

        Assert.True(result.Completed);
        Assert.Equal(3, result.ModsInstalled);
        Assert.Equal(2, result.ConfigFiles);
        Assert.Empty(result.Failed);

        var imported = scene.Store.Load("Copy");
        Assert.Equal("Copy", imported.Name);
        Assert.Equal([ModInstaller.LoaderPackage, "Owner-Alpha", "Owner-Beta"], imported.Mods.Select(m => m.FullName));
        Assert.True(imported.Find(ModInstaller.LoaderPackage)!.IsDependency);
        Assert.False(imported.Find("Owner-Beta")!.Enabled);

        var plugins = System.IO.Path.Combine(Overlay(scene, "Copy"), "BepInEx", "plugins");
        Assert.True(File.Exists(System.IO.Path.Combine(plugins, "Owner-Alpha", "Alpha.dll")));
        Assert.True(File.Exists(System.IO.Path.Combine(plugins, "Owner-Beta", "Beta.dll.old")));
        Assert.False(File.Exists(System.IO.Path.Combine(plugins, "Owner-Beta", "Beta.dll")));
    }

    [Fact]
    public async Task SavedSettingsOverrideTheDefaultsAModShips()
    {
        using var scene = new Scene();
        var file = scene.Export(scene.BuildSource());
        // The re-downloaded Alpha ships its own default "owner.alpha.cfg"; the user's version must win.
        var fetch = scene.Fetch(new()
        {
            [ModInstaller.LoaderPackage] = (scene.LoaderZip, "5.4.2360"),
            ["Owner-Alpha"] = (scene.Dir.Zip("a3.zip", ("Alpha.dll", "a"), ("owner.alpha.cfg", "Speed = 1")), "1.0.0"),
            ["Owner-Beta"] = (scene.Dir.Zip("b3.zip", ("Beta.dll", "b")), "2.1.0"),
        });

        await Importer(scene).ImportAsync(file, ProfileArchiveFile.Read(file), "Copy", ImportMode.CreateNew, fetch);

        Assert.Equal("Speed = 9", File.ReadAllText(System.IO.Path.Combine(Overlay(scene, "Copy"), "BepInEx", "config", "owner.alpha.cfg")));
        Assert.Equal("a: 1", File.ReadAllText(System.IO.Path.Combine(Overlay(scene, "Copy"), "BepInEx", "config", "sub", "extra.yml")));
    }

    [Fact]
    public async Task InstallsTheNewestVersionAndSaysSoWhenTheRecordedOneIsGone()
    {
        using var scene = new Scene();
        var file = scene.Export(scene.BuildSource());
        var fetch = scene.Fetch(new()
        {
            [ModInstaller.LoaderPackage] = (scene.LoaderZip, "5.4.2360"),
            ["Owner-Alpha"] = (scene.Dir.Zip("a4.zip", ("Alpha.dll", "a")), "1.4.0"),
            ["Owner-Beta"] = (scene.Dir.Zip("b4.zip", ("Beta.dll", "b")), "2.1.0"),
        });

        var result = await Importer(scene).ImportAsync(file, ProfileArchiveFile.Read(file), "Copy", ImportMode.CreateNew, fetch);

        Assert.Equal("1.4.0", scene.Store.Load("Copy").Find("Owner-Alpha")!.Version);
        var note = Assert.Single(result.Notes);
        Assert.Contains("1.0.0", note);
        Assert.Contains("1.4.0", note);
    }

    [Fact]
    public async Task ANewProfileStillCompletesWhenAModIsMissingAndListsIt()
    {
        using var scene = new Scene();
        var file = scene.Export(scene.BuildSource());
        var fetch = scene.Fetch(new()
        {
            [ModInstaller.LoaderPackage] = (scene.LoaderZip, "5.4.2360"),
            ["Owner-Alpha"] = (scene.Dir.Zip("a5.zip", ("Alpha.dll", "a")), "1.0.0"),
        });

        var result = await Importer(scene).ImportAsync(file, ProfileArchiveFile.Read(file), "Copy", ImportMode.CreateNew, fetch);

        Assert.True(result.Completed);
        Assert.Equal(2, result.ModsInstalled);
        Assert.Contains("Owner-Beta", Assert.Single(result.Failed));
        Assert.Equal(["Source", "Copy"], scene.Store.List().Order(Comparer<string>.Create((a, b) => a == "Source" ? -1 : 1)));
    }

    [Fact]
    public async Task ADownloadErrorCountsAsAFailedMod()
    {
        using var scene = new Scene();
        var file = scene.Export(scene.BuildSource());

        var result = await Importer(scene).ImportAsync(file, ProfileArchiveFile.Read(file), "Copy", ImportMode.CreateNew,
            (mod, dl, _) => mod.FullName == "Owner-Alpha" ? throw new HttpRequestException("offline") : scene.Fetch()(mod, dl, default));

        Assert.Contains("offline", Assert.Single(result.Failed));
        Assert.True(result.Completed);
    }

    [Fact]
    public async Task ReplacingSwapsTheWholeProfileAndLeavesNoOldFilesOrBackups()
    {
        using var scene = new Scene();
        var file = scene.Export(scene.BuildSource());
        // An existing profile with a different mod and a stale setting.
        var target = scene.Store.Create("Target");
        scene.Installer.Install(target, "Owner-Old", "1.0.0", scene.Dir.Zip("old.zip", ("Old.dll", "o")), false);
        var oldConfig = System.IO.Path.Combine(Overlay(scene, "Target"), "BepInEx", "config");
        Directory.CreateDirectory(oldConfig);
        File.WriteAllText(System.IO.Path.Combine(oldConfig, "stale.cfg"), "x");

        var result = await Importer(scene).ImportAsync(file, ProfileArchiveFile.Read(file), "Target", ImportMode.Replace, scene.Fetch());

        Assert.True(result.Completed);
        var replaced = scene.Store.Load("Target");
        Assert.Equal("Target", replaced.Name);
        Assert.DoesNotContain(replaced.Mods, m => m.FullName == "Owner-Old");
        Assert.False(Directory.Exists(System.IO.Path.Combine(Overlay(scene, "Target"), "BepInEx", "plugins", "Owner-Old")));
        Assert.False(File.Exists(System.IO.Path.Combine(oldConfig, "stale.cfg")));
        Assert.True(File.Exists(System.IO.Path.Combine(oldConfig, "owner.alpha.cfg")));
        Assert.Equal(["Source", "Target"], scene.Store.List());
        Assert.Empty(Directory.GetDirectories(System.IO.Path.Combine(scene.Dir.Path, "data", "profiles"), "*.replaced-*"));
    }

    [Fact]
    public async Task AReplaceThatCannotGetEveryModChangesNothing()
    {
        using var scene = new Scene();
        var file = scene.Export(scene.BuildSource());
        var target = scene.Store.Create("Target");
        scene.Installer.Install(target, "Owner-Old", "1.0.0", scene.Dir.Zip("old.zip", ("Old.dll", "o")), false);
        var fetch = scene.Fetch(new() { [ModInstaller.LoaderPackage] = (scene.LoaderZip, "5.4.2360") }); // Alpha & Beta missing

        var result = await Importer(scene).ImportAsync(file, ProfileArchiveFile.Read(file), "Target", ImportMode.Replace, fetch);

        Assert.False(result.Completed);
        Assert.Equal(2, result.Failed.Count);
        Assert.Equal(["Owner-Old"], scene.Store.Load("Target").Mods.Select(m => m.FullName));
        Assert.True(File.Exists(System.IO.Path.Combine(Overlay(scene, "Target"), "BepInEx", "plugins", "Owner-Old", "Old.dll")));
        Assert.Equal(["Source", "Target"], scene.Store.List());
        Assert.Empty(Directory.GetDirectories(System.IO.Path.Combine(scene.Dir.Path, "data", "profiles"), ".import-*"));
    }

    [Fact]
    public async Task RefusesToCreateOverAnExistingNameOrReplaceAMissingOne()
    {
        using var scene = new Scene();
        var file = scene.Export(scene.BuildSource());
        var archive = ProfileArchiveFile.Read(file);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Importer(scene).ImportAsync(file, archive, "Source", ImportMode.CreateNew, scene.Fetch()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Importer(scene).ImportAsync(file, archive, "Nope", ImportMode.Replace, scene.Fetch()));
        Assert.Equal(["Source"], scene.Store.List());
    }

    private sealed class Reports : IProgress<ImportProgress>
    {
        public List<ImportProgress> Seen { get; } = [];
        public void Report(ImportProgress value) => Seen.Add(value);
    }

    [Fact]
    public async Task ImportReportsEachModAndHowFarAlongItIs()
    {
        using var scene = new Scene();
        var file = scene.Export(scene.BuildSource());
        var inner = scene.Fetch();
        var reports = new Reports();

        await Importer(scene).ImportAsync(file, ProfileArchiveFile.Read(file), "Copy", ImportMode.CreateNew,
            (mod, download, ct) => { download.Report(0.5); return inner(mod, download, ct); }, reports);

        // Three mods: each starts, shows its download, then finishes.
        foreach (var index in new[] { 0, 1, 2 })
        {
            var forMod = reports.Seen.Where(r => r.ModIndex == index).ToList();
            Assert.Equal(ModImportState.Downloading, forMod[0].State);
            Assert.Contains(forMod, r => r.State == ModImportState.Downloading && r.ModFraction == 0.5);
            Assert.Equal(ModImportState.Installed, forMod[^1].State);
            Assert.Contains($"({index + 1}/3)", forMod[0].Message);
        }

        // Overall progress only moves forward, and ends complete.
        Assert.Equal(reports.Seen.Select(r => r.Fraction).Order(), reports.Seen.Select(r => r.Fraction));
        Assert.Equal(1, reports.Seen[^1].Fraction);
        Assert.Contains(reports.Seen, r => r.Message == "Applying settings…");
    }

    [Fact]
    public async Task ImportReportsAModThatCouldNotBeFetchedAsFailed()
    {
        using var scene = new Scene();
        var file = scene.Export(scene.BuildSource());
        var reports = new Reports();
        var fetch = scene.Fetch(new() { [ModInstaller.LoaderPackage] = (scene.LoaderZip, "5.4.2360") }); // Alpha & Beta missing

        await Importer(scene).ImportAsync(file, ProfileArchiveFile.Read(file), "Copy", ImportMode.CreateNew, fetch, reports);

        Assert.Equal(ModImportState.Installed, reports.Seen.Last(r => r.ModIndex == 0).State);
        Assert.Equal(ModImportState.Failed, reports.Seen.Last(r => r.ModIndex == 1).State);
        Assert.Equal(ModImportState.Failed, reports.Seen.Last(r => r.ModIndex == 2).State);
    }

    [Fact]
    public async Task CancellingCleansUpTheStagingProfile()
    {
        using var scene = new Scene();
        var file = scene.Export(scene.BuildSource());
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Importer(scene).ImportAsync(file, ProfileArchiveFile.Read(file), "Copy", ImportMode.CreateNew,
                (mod, dl, ct) => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return scene.Fetch()(mod, dl, ct); }, null, cts.Token));

        Assert.Equal(["Source"], scene.Store.List());
        Assert.Empty(Directory.GetDirectories(System.IO.Path.Combine(scene.Dir.Path, "data", "profiles"), ".import-*"));
    }

    [Fact]
    public void StagingProfilesAreHiddenAndLeftoversAreSwept()
    {
        using var scene = new Scene();
        scene.Store.Create("Real");
        var staging = scene.Store.CreateStaging();
        var backup = System.IO.Path.Combine(scene.Dir.Path, "data", "profiles", "Real.replaced-abc");
        Directory.CreateDirectory(backup);

        Assert.Equal(["Real"], scene.Store.List());

        scene.Store.DiscardLeftovers();

        Assert.False(Directory.Exists(System.IO.Path.Combine(scene.Dir.Path, "data", "profiles", staging.Name)));
        Assert.False(Directory.Exists(backup));
        Assert.True(scene.Store.Exists("Real"));
    }

    [Fact]
    public void PromoteRefusesDotNamesAndUnintendedOverwrites()
    {
        using var scene = new Scene();
        scene.Store.Create("Taken");
        var staging = scene.Store.CreateStaging();

        Assert.Throws<ArgumentException>(() => scene.Store.Promote(staging.Name, ".sneaky", replace: false));
        Assert.Throws<InvalidOperationException>(() => scene.Store.Promote(staging.Name, "Taken", replace: false));
    }
}
