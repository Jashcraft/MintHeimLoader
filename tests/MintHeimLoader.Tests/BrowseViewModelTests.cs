using MintHeimLoader.App.ViewModels;

namespace MintHeimLoader.Tests;

public class BrowseViewModelTests
{
    /// <summary>Set MINTHEIM_SAMPLE_CATALOG to a downloaded package list to run this.</summary>
    [Fact]
    public async Task BrowseListsPackagesAndSearchFilters()
    {
        var sample = Environment.GetEnvironmentVariable("MINTHEIM_SAMPLE_CATALOG");
        if (sample is null || !File.Exists(sample)) return;

        using var dir = new TempDir();
        var cache = System.IO.Path.Combine(dir.Path, "MintHeimLoader", "cache");
        Directory.CreateDirectory(cache);
        File.Copy(sample, System.IO.Path.Combine(cache, "valheim-packages.json"));
        File.WriteAllText(System.IO.Path.Combine(cache, "valheim-packages.json.last-modified"),
            DateTimeOffset.UtcNow.ToString("R"));
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", dir.Path);

        var vm = new MainViewModel();
        await vm.InitializeAsync();

        Console.WriteLine("STATUS: " + vm.Status);
        Assert.NotEmpty(vm.Browse);

        vm.SearchText = "epic";
        Console.WriteLine($"epic -> {vm.Browse.Count}: {string.Join(", ", vm.Browse.Take(5).Select(b => b.Package.FullName))}");
        Assert.NotEmpty(vm.Browse);
    }
}
