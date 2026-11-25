using System;
using System.Diagnostics;

namespace MintHeimLoader.App.Services;

public static class LinkOpener
{
    /// <summary>Only plain web addresses are ever opened or fetched; README content is untrusted.</summary>
    public static bool IsWebUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    /// <summary>Replaced in tests so a click does not start a browser.</summary>
    public static Action<string> Launcher { get; set; } = Launch;

    public static void Open(string? url)
    {
        if (IsWebUrl(url)) Launcher(url!);
    }

    private static void Launch(string url)
    {
        try
        {
            var start = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            start.ArgumentList.Add(url); // as an argument, never through a shell
            Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // No default browser configured; nothing sensible to do.
        }
    }
}
