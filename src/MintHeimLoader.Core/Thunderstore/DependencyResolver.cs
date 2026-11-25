namespace MintHeimLoader.Core.Thunderstore;

public sealed record ResolvedPackage(ModPackage Package, ModVersion Version, bool IsDependency)
{
    public PackageReference Reference => new(Package.Owner, Package.Name, Version.Version);
}

public sealed record VersionConflict(string FullName, PackageVersion Chosen, IReadOnlyList<PackageVersion> Wanted);

public sealed record ResolutionResult(
    /// <summary>Packages to install or upgrade, dependencies before dependents.</summary>
    IReadOnlyList<ResolvedPackage> Install,
    /// <summary>Dependencies that do not exist in the catalog (removed, or from another community).</summary>
    IReadOnlyList<PackageReference> Missing,
    /// <summary>Packages needed at several versions; the highest was chosen.</summary>
    IReadOnlyList<VersionConflict> Conflicts,
    /// <summary>Packages that will be installed but are marked deprecated.</summary>
    IReadOnlyList<ModPackage> Deprecated);

public sealed record AvailableUpdate(string FullName, PackageVersion Installed, ModVersion Latest);

public static class DependencyResolver
{
    /// <summary>
    /// Works out everything that must be installed so that <paramref name="requests"/> run correctly.
    /// A request without a version means "latest". Anything already in <paramref name="installed"/>
    /// at a sufficient version is left alone.
    /// </summary>
    public static ResolutionResult Resolve(
        Catalog catalog,
        IEnumerable<(string FullName, PackageVersion? Version)> requests,
        IReadOnlyDictionary<string, PackageVersion>? installed = null)
    {
        installed ??= new Dictionary<string, PackageVersion>();

        var chosen = new Dictionary<string, ModVersion>(StringComparer.OrdinalIgnoreCase);
        var wanted = new Dictionary<string, HashSet<PackageVersion>>(StringComparer.OrdinalIgnoreCase);
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<PackageReference>();
        var work = new Queue<(string FullName, PackageVersion Version)>();

        foreach (var (fullName, version) in requests)
        {
            var package = catalog.Find(fullName);
            if (package is null)
            {
                missing.Add(ToReference(fullName, version ?? default));
                continue;
            }

            roots.Add(package.FullName);
            work.Enqueue((package.FullName, version ?? package.Latest.Version));
        }

        // Worklist: a package is (re)visited whenever a higher version than the current choice is demanded.
        while (work.Count > 0)
        {
            var (fullName, version) = work.Dequeue();
            var package = catalog.Find(fullName)!;

            if (!wanted.TryGetValue(package.FullName, out var set))
                wanted[package.FullName] = set = [];
            set.Add(version);

            if (installed.TryGetValue(package.FullName, out var have) && have >= version) continue;
            if (chosen.TryGetValue(package.FullName, out var current) && current.Version >= version) continue;

            var modVersion = package.Find(version);
            if (modVersion is null)
            {
                missing.Add(ToReference(package.FullName, version));
                continue;
            }

            chosen[package.FullName] = modVersion;

            foreach (var dep in modVersion.Dependencies)
            {
                if (catalog.Find(dep.FullName) is null)
                {
                    if (!missing.Contains(dep)) missing.Add(dep);
                    continue;
                }

                work.Enqueue((dep.FullName, dep.Version));
            }
        }

        var order = TopologicalOrder(catalog, chosen);
        var install = order
            .Select(name => new ResolvedPackage(catalog.Find(name)!, chosen[name], !roots.Contains(name)))
            .ToList();

        var conflicts = wanted
            .Where(kv => kv.Value.Count > 1 && chosen.ContainsKey(kv.Key))
            .Select(kv => new VersionConflict(kv.Key, chosen[kv.Key].Version, kv.Value.Order().ToList()))
            .ToList();

        return new ResolutionResult(
            install, missing, conflicts,
            install.Where(i => i.Package.IsDeprecated).Select(i => i.Package).ToList());
    }

    /// <summary>Dependencies first. Cycles are tolerated: a back-edge is simply ignored.</summary>
    private static List<string> TopologicalOrder(Catalog catalog, Dictionary<string, ModVersion> chosen)
    {
        var order = new List<string>();
        var state = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase); // false = visiting, true = done

        void Visit(string name)
        {
            if (state.TryGetValue(name, out _)) return;
            state[name] = false;

            foreach (var dep in chosen[name].Dependencies)
                if (chosen.ContainsKey(dep.FullName)) Visit(dep.FullName);

            state[name] = true;
            order.Add(name);
        }

        foreach (var name in chosen.Keys.Order(StringComparer.OrdinalIgnoreCase)) Visit(name);
        return order;
    }

    /// <summary>Installed packages that have a newer version in the catalog.</summary>
    public static IReadOnlyList<AvailableUpdate> FindUpdates(
        Catalog catalog, IReadOnlyDictionary<string, PackageVersion> installed)
    {
        var updates = new List<AvailableUpdate>();
        foreach (var (fullName, have) in installed)
            if (catalog.Find(fullName) is { } package && package.Latest.Version > have)
                updates.Add(new AvailableUpdate(package.FullName, have, package.Latest));

        return updates.OrderBy(u => u.FullName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Installed packages that depend (directly) on <paramref name="fullName"/>, i.e. what would
    /// break if it were removed.
    /// </summary>
    public static IReadOnlyList<string> FindDependents(
        Catalog catalog, IReadOnlyDictionary<string, PackageVersion> installed, string fullName)
    {
        var dependents = new List<string>();
        foreach (var (name, version) in installed)
        {
            if (string.Equals(name, fullName, StringComparison.OrdinalIgnoreCase)) continue;
            var deps = catalog.Find(name)?.Find(version)?.Dependencies;
            if (deps is not null && deps.Any(d => string.Equals(d.FullName, fullName, StringComparison.OrdinalIgnoreCase)))
                dependents.Add(name);
        }

        return dependents.Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static PackageReference ToReference(string fullName, PackageVersion version)
    {
        var split = fullName.IndexOf('-');
        return new PackageReference(fullName[..split], fullName[(split + 1)..], version);
    }
}
