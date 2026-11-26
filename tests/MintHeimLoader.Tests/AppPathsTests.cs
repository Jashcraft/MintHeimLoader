using MintHeimLoader.Core;

namespace MintHeimLoader.Tests;

public class AppPathsTests
{
    [Fact]
    public void WithoutTheMarkerItFollowsXdgDataHome()
    {
        using var dir = new TempDir();

        Assert.Equal("/xdg/MintHeimLoader", AppPaths.ResolveDataRoot(dir.Path, "/xdg", "/home/me"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void WithoutXdgDataHomeItUsesTheHomeFolder(string? xdg)
    {
        using var dir = new TempDir();

        Assert.Equal("/home/me/.local/share/MintHeimLoader", AppPaths.ResolveDataRoot(dir.Path, xdg, "/home/me"));
    }

    [Fact]
    public void TheMarkerKeepsDataNextToTheProgramAndIgnoresTheHomeFolder()
    {
        using var dir = new TempDir();
        File.WriteAllText(System.IO.Path.Combine(dir.Path, AppPaths.PortableMarker), "");

        Assert.Equal(System.IO.Path.Combine(dir.Path, "data"), AppPaths.ResolveDataRoot(dir.Path, "/xdg", "/home/me"));
        Assert.Equal(System.IO.Path.Combine(dir.Path, "data"), AppPaths.ResolveDataRoot(dir.Path, null, "/home/me"));
    }

    [Fact]
    public void ADirectoryNamedLikeTheMarkerDoesNotCount()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(System.IO.Path.Combine(dir.Path, AppPaths.PortableMarker));

        Assert.Equal("/xdg/MintHeimLoader", AppPaths.ResolveDataRoot(dir.Path, "/xdg", "/home/me"));
    }

    [Fact]
    public void TestAndDevelopmentBuildsAreNeverPortable() => Assert.False(AppPaths.IsPortable);
}
