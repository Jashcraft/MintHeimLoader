using System.Text.RegularExpressions;
using MintHeimLoader.Core.Profiles;

namespace MintHeimLoader.Core.Diagnostics;

public enum CheckState { Pass, Fail, Warning, Unknown }

/// <param name="Fix">What to do about it, or null when there is nothing to do.</param>
/// <param name="Copy">Text worth putting on the clipboard to carry out the fix, if any.</param>
/// <param name="DisableMods">Full names of mods the user can switch off to act on this check (suspects), if any.</param>
/// <param name="OffersGameFolder">The fix is to point the app at the Valheim folder, so offer to do that.</param>
public sealed record CheckResult(
    string Title, CheckState State, string Detail, string? Fix = null, string? Copy = null,
    IReadOnlyList<string>? DisableMods = null, bool OffersGameFolder = false);

public sealed record ModLoadStatus(string FullName, string Name, CheckState State, string Detail);

public sealed record SetupReport(
    IReadOnlyList<CheckResult> Checks,
    IReadOnlyList<ModLoadStatus> Mods,
    LaunchLog? Log,
    IReadOnlyList<LaunchRecord>? History = null)
{
    /// <summary>Checks that need attention (failed or warned), not merely unknown.</summary>
    public int IssueCount => Checks.Count(c => c.State is CheckState.Fail or CheckState.Warning);

    public bool AllSetUp => Checks.Take(4).All(c => c.State == CheckState.Pass);
}

/// <param name="GameDirectory">Valheim's install folder, or null if it wasn't found.</param>
/// <param name="ActiveOverlay">The profile overlay currently linked into the game folder, if any.</param>
public sealed record SetupInputs(
    string? GameDirectory,
    ProfileManifest? Profile,
    string? OverlayPath,
    string? ActiveOverlay,
    LaunchOptionsLookup LaunchOptions,
    LaunchLog? Log,
    LaunchMode Mode = LaunchMode.Proton,
    IReadOnlyList<LaunchRecord>? History = null,
    bool GameRunning = false,
    DateTimeOffset? Now = null);

/// <summary>
/// Works out, in the order things must happen, whether BepInEx and the selected profile's mods are really
/// going to load, and (from the last launch's log) whether they actually did.
/// </summary>
public static partial class SetupChecker
{
    /// <summary>The launch option for the Windows build under Proton.</summary>
    public const string RecommendedLaunchOption = "WINEDLLOVERRIDES=\"winhttp=n,b\" %command%";

    /// <summary>The launch option for the native Linux build.</summary>
    public const string NativeLaunchOption = "./start_game_bepinex.sh %command%";

    public const string NativeScript = "start_game_bepinex.sh";

    public static string LaunchOptionFor(LaunchMode mode) =>
        mode == LaunchMode.Native ? NativeLaunchOption : RecommendedLaunchOption;

    private static string[] RequiredLoaderFiles(LaunchMode mode) => mode == LaunchMode.Native
        ? [NativeScript, "doorstop_libs/libdoorstop_x64.so", "BepInEx/core/BepInEx.Preloader.dll"]
        : ["winhttp.dll", "doorstop_config.ini", "BepInEx/core/BepInEx.Preloader.dll"];

    [GeneratedRegex(@"winhttp\s*=\s*n", RegexOptions.IgnoreCase)]
    private static partial Regex WinHttpOverride();

    [GeneratedRegex(@"start_game_bepinex\.sh")]
    private static partial Regex NativeScriptLaunch();

    public static SetupReport Evaluate(SetupInputs input)
    {
        var game = CheckGame(input);
        var loader = CheckLoader(input);
        var active = CheckActive(input);
        var launch = CheckLaunchOption(input);
        var ready = game.State == CheckState.Pass && loader.State == CheckState.Pass
                                                  && active.State == CheckState.Pass && launch.State == CheckState.Pass;

        var outcome = input.Log is null
            ? (LaunchOutcome?)null
            : LaunchHistory.Classify(input.Log, input.GameRunning, input.Now ?? DateTimeOffset.UtcNow);
        var suspects = outcome == LaunchOutcome.Stalled ? SuspectsFor(input) : [];

        var checks = new List<CheckResult> { game, loader, active, launch, CheckStarted(input, ready, outcome, suspects) };
        return new SetupReport(checks, ModStatuses(input, outcome, suspects), input.Log, input.History);
    }

    private static CheckResult CheckGame(SetupInputs i) =>
        i.GameDirectory is null
            ? new("Valheim is installed", CheckState.Fail, "Valheim wasn't found in any Steam library.",
                "If Valheim is installed, choose its folder (the one containing valheim.x86_64). Otherwise install it through Steam first.",
                OffersGameFolder: true)
            : new("Valheim is installed", CheckState.Pass, i.GameDirectory);

    private static CheckResult CheckLoader(SetupInputs i)
    {
        const string title = "BepInEx is in this profile";

        if (i.Profile is null || i.OverlayPath is null)
            return new(title, CheckState.Unknown, "No profile is selected.", "Select or create a profile first.");

        var loader = i.Profile.Find(ModInstaller.LoaderPackage);
        if (loader is null)
            return new(title, CheckState.Fail, $"'{i.Profile.Name}' has no BepInEx yet, so nothing can load.",
                "Install any mod from Browse. BepInEx is added automatically.");

        var missing = RequiredLoaderFiles(i.Mode)
            .Where(f => !File.Exists(Path.Combine(i.OverlayPath, f)) && !File.Exists(Path.Combine(i.OverlayPath, f + ".old")))
            .ToList();

        if (missing.Count > 0)
            return new(title, CheckState.Fail, $"BepInEx {loader.Version} is listed but these files are missing: {string.Join(", ", missing)}.",
                "Uninstall BepInEx from the Installed tab and install a mod again to bring it back.");

        // Steam runs the script directly, and zips don't preserve the executable bit.
        var script = Path.Combine(i.OverlayPath, NativeScript);
        if (i.Mode == LaunchMode.Native && File.Exists(script) && !ScriptPermissions.IsExecutable(script))
            return new(title, CheckState.Fail, $"{NativeScript} isn't marked executable, so Steam can't run it.",
                "Click \"Activate selected profile\"; that fixes the permission.");

        return new(title, CheckState.Pass, $"BepInEx {loader.Version} is installed in '{i.Profile.Name}'.");
    }

    private static CheckResult CheckActive(SetupInputs i)
    {
        const string title = "This profile is active in Valheim's folder";

        if (i.GameDirectory is null || i.OverlayPath is null)
            return new(title, CheckState.Unknown, "Needs Valheim and a profile first.");

        var overlay = Path.GetFullPath(i.OverlayPath);

        if (i.ActiveOverlay is null)
            return new(title, CheckState.Fail, "No profile is linked into Valheim's folder, so the game starts without mods.",
                "Click \"Activate selected profile\" in the sidebar.");

        if (!SamePath(i.ActiveOverlay, overlay))
        {
            var other = Directory.GetParent(i.ActiveOverlay)?.Name ?? "another profile";
            return new(title, CheckState.Fail, $"'{other}' is the active profile, not this one.",
                "Click \"Activate selected profile\" to switch.");
        }

        var entries = Directory.EnumerateFileSystemEntries(overlay).Select(Path.GetFileName).OfType<string>().ToList();
        if (entries.Count == 0)
            return new(title, CheckState.Warning, "This profile is active but empty.", "Install a mod from Browse.");

        var broken = entries.Where(e => !IsLinkInto(Path.Combine(i.GameDirectory, e), Path.Combine(overlay, e))).ToList();
        return broken.Count > 0
            ? new(title, CheckState.Fail, $"These links in Valheim's folder are missing or changed: {string.Join(", ", broken.Take(5))}.",
                "Click \"Activate selected profile\" again to repair them.")
            : new(title, CheckState.Pass, "The profile is linked into Valheim's folder.");
    }

    private static CheckResult CheckLaunchOption(SetupInputs i)
    {
        const string title = "Steam launch option is set";
        var native = i.Mode == LaunchMode.Native;
        var wanted = LaunchOptionFor(i.Mode);
        var how = $"In Steam: right-click Valheim, Properties, General, Launch Options, then paste: {wanted}";

        var lookup = i.LaunchOptions;
        if (!lookup.ConfigFound)
            return new(title, CheckState.Unknown, "Couldn't read Steam's settings file to check.", how, wanted);

        var options = lookup.Options;
        if (string.IsNullOrWhiteSpace(options))
            return new(title, CheckState.Fail,
                native
                    ? "No launch option is set. Without it Steam starts Valheim directly and BepInEx never gets a chance to load."
                    : "No launch option is set. Without it Proton ignores BepInEx, so the game starts without mods.",
                how + " (If you just set it, Steam can take a moment, or a restart, to save it.)", wanted);

        var matches = native ? NativeScriptLaunch().IsMatch(options) : WinHttpOverride().IsMatch(options);
        if (!matches)
        {
            var wrongMode = native && WinHttpOverride().IsMatch(options);
            return new(title, CheckState.Fail,
                wrongMode
                    ? $"It's set to \"{options}\", which is the option for the Windows build under Proton. Your Valheim is the native Linux build, so it does nothing."
                    : $"It's set to \"{options}\", which doesn't enable BepInEx.",
                how, wanted);
        }

        return options.Contains("%command%", StringComparison.Ordinal)
            ? new(title, CheckState.Pass, options)
            : new(title, CheckState.Warning, $"\"{options}\" is missing %command%, so Steam won't start the game with it.", how, wanted);
    }

    private static IReadOnlyList<string> SuspectsFor(SetupInputs i)
    {
        if (i.Log is null) return [];
        var record = LaunchHistory.ToRecord(i.Profile?.Name ?? "", i.Log, LaunchOutcome.Stalled);
        return LaunchHistory.Suspects(i.History ?? [], record);
    }

    /// <summary>The profile's enabled mods whose logged plugin is one of the suspects.</summary>
    private static List<string> SuspectMods(SetupInputs i, IReadOnlyList<string> suspects)
    {
        var result = new List<string>();
        if (i.Profile is null || i.Log is null) return result;

        foreach (var mod in i.Profile.Mods.Where(m => m.Enabled
                     && !m.FullName.Equals(ModInstaller.LoaderPackage, StringComparison.OrdinalIgnoreCase)))
        {
            var plugin = BepInExLog.MatchPackage(i.Log, mod.FullName[(mod.FullName.IndexOf('-') + 1)..]);
            if (plugin is not null && suspects.Any(x => BepInExLog.Normalize(x) == BepInExLog.Normalize(plugin.Name)))
                result.Add(mod.FullName);
        }

        return result;
    }

    private static CheckResult CheckStarted(SetupInputs i, bool ready, LaunchOutcome? outcome, IReadOnlyList<string> suspects)
    {
        const string title = "Game started and reached the main menu";
        var log = i.Log;

        if (log is null)
            return ready
                ? new(title, CheckState.Unknown, "No BepInEx log yet, so the game hasn't been started with this profile.",
                    "Launch Valheim from Steam, wait for the main menu, then come back here. This page refreshes when you return.")
                : new(title, CheckState.Unknown, "Fix the items above first, then launch Valheim.");

        var when = BepInExLog.FormatTime(log.Modified);

        if (log.FatalError)
            return new(title, CheckState.Fail, $"BepInEx hit a fatal error on {when}. See the problems below.");

        if (log.BepInExVersion is null && log.Plugins.Count == 0)
            return new(title, CheckState.Warning, $"The log from {when} doesn't show BepInEx starting.",
                "Check the launch option and that the profile is active, then launch again.");

        if (!log.ChainloaderFinished && log.Plugins.Count == 0)
            return new(title, CheckState.Warning,
                $"BepInEx {log.BepInExVersion} started on {when} but didn't finish loading. The game may have been closed early or crashed.");

        var plugins = $"{log.Plugins.Count} plugin{(log.Plugins.Count == 1 ? "" : "s")}";

        switch (outcome)
        {
            case LaunchOutcome.Running:
                return new(title, CheckState.Unknown,
                    $"Valheim is running. BepInEx {log.BepInExVersion} loaded {plugins} so far; this updates once the game reaches the main menu.");

            case LaunchOutcome.Stalled:
                var detail = $"BepInEx {log.BepInExVersion} loaded {plugins} on {when}, but the game never reached the main menu. " +
                             (i.GameRunning ? "It looks stuck while loading." : "It hung or was closed while loading.");

                if (suspects.Count > 0)
                    detail += $" Not seen in any launch that worked: {string.Join(", ", suspects)}.";
                else if (log.Plugins.Count > 0 && (i.History ?? []).All(r => r.Outcome != LaunchOutcome.ReachedMenu))
                    detail += " No launch has reached the menu yet, so there is nothing to compare against.";

                var toDisable = SuspectMods(i, suspects);
                var fix = suspects.Count > 0
                    ? toDisable.Count > 0
                        ? $"Disable {string.Join(" and ", suspects)}, then launch again. If it reaches the menu, that mod is the cause."
                        : $"{string.Join(" and ", suspects)} is already disabled. Launch again to confirm that fixes it."
                    : log.Plugins.Count > 0
                        ? "Disable your mods (all, then one at a time) in the Installed tab and launch again to find the one that stalls it."
                        : "Check the problems below, then launch again.";
                return new(title, CheckState.Warning, detail, fix, null, toDisable);

            default:
                return new(title, CheckState.Pass,
                    $"BepInEx {log.BepInExVersion} loaded {plugins} and the game reached the main menu on {when}.");
        }
    }

    private static List<ModLoadStatus> ModStatuses(SetupInputs i, LaunchOutcome? outcome, IReadOnlyList<string> suspects)
    {
        var result = new List<ModLoadStatus>();
        if (i.Profile is null) return result;

        foreach (var mod in i.Profile.Mods.Where(m => !m.FullName.Equals(ModInstaller.LoaderPackage, StringComparison.OrdinalIgnoreCase)))
        {
            var name = mod.FullName[(mod.FullName.IndexOf('-') + 1)..];

            if (!mod.Enabled)
            {
                result.Add(new(mod.FullName, name, CheckState.Unknown, "Disabled in this profile."));
                continue;
            }

            if (i.Log is null)
            {
                result.Add(new(mod.FullName, name, CheckState.Unknown, "Not launched yet."));
                continue;
            }

            var plugin = BepInExLog.MatchPackage(i.Log, name);

            if (plugin is not null && outcome == LaunchOutcome.Stalled
                && suspects.Any(x => BepInExLog.Normalize(x) == BepInExLog.Normalize(plugin.Name)))
            {
                result.Add(new(mod.FullName, name, CheckState.Warning,
                    $"Loaded as \"{plugin.Name}\" {plugin.Version}, but the game then never reached the main menu, and this mod hasn't been in a launch that did."));
                continue;
            }

            result.Add(plugin is not null
                ? new(mod.FullName, name, CheckState.Pass, $"Loaded as \"{plugin.Name}\" {plugin.Version}.")
                : new(mod.FullName, name, CheckState.Unknown,
                    "Not matched in the log. Some mods load under a different internal name, so check the full list of loaded plugins."));
        }

        return result;
    }

    private static bool IsLinkInto(string linkPath, string expectedTarget)
    {
        var info = new FileInfo(linkPath);
        var target = info.LinkTarget ?? new DirectoryInfo(linkPath).LinkTarget;
        return target is not null && SamePath(target, expectedTarget);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('/'), Path.GetFullPath(b).TrimEnd('/'), StringComparison.Ordinal);
}
