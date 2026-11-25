using System.Diagnostics.CodeAnalysis;

namespace MintHeimLoader.Core.Thunderstore;

/// <summary>Thunderstore's strict major.minor.patch version.</summary>
public readonly record struct PackageVersion(int Major, int Minor, int Patch) : IComparable<PackageVersion>
{
    public static bool TryParse(string? text, out PackageVersion version)
    {
        version = default;
        if (text is null) return false;

        var parts = text.Split('.');
        if (parts.Length != 3
            || !int.TryParse(parts[0], out var major)
            || !int.TryParse(parts[1], out var minor)
            || !int.TryParse(parts[2], out var patch))
            return false;

        version = new PackageVersion(major, minor, patch);
        return true;
    }

    public static PackageVersion Parse(string text) =>
        TryParse(text, out var v) ? v : throw new FormatException($"Invalid package version '{text}'.");

    public int CompareTo(PackageVersion other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        return c != 0 ? c : Patch.CompareTo(other.Patch);
    }

    public static bool operator <(PackageVersion a, PackageVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(PackageVersion a, PackageVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(PackageVersion a, PackageVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(PackageVersion a, PackageVersion b) => a.CompareTo(b) >= 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}

/// <summary>
/// A reference of the form <c>Owner-Name-1.2.3</c>, as used in Thunderstore dependency lists.
/// Owner names cannot contain '-', and neither can package names, so the last two dashes split it.
/// </summary>
public readonly record struct PackageReference(string Owner, string Name, PackageVersion Version)
{
    /// <summary>The version-less identity, e.g. <c>denikson-BepInExPack_Valheim</c>.</summary>
    public string FullName => $"{Owner}-{Name}";

    public static bool TryParse(string? text, [NotNullWhen(true)] out PackageReference? reference)
    {
        reference = null;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var last = text.LastIndexOf('-');
        if (last <= 0) return false;
        var first = text.LastIndexOf('-', last - 1);
        if (first <= 0) return false;

        if (!PackageVersion.TryParse(text[(last + 1)..], out var version)) return false;

        reference = new PackageReference(text[..first], text[(first + 1)..last], version);
        return true;
    }

    public override string ToString() => $"{Owner}-{Name}-{Version}";
}
