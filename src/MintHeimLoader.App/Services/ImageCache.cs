using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using MintHeimLoader.Core;

namespace MintHeimLoader.App.Services;

/// <summary>
/// Downloads and decodes remote images (mod icons, README pictures). Originals are kept on disk so each
/// image is fetched once, and decoded bitmaps are remembered in memory. Failures return null, never throw.
/// </summary>
public static class ImageCache
{
    private const long MaxBytes = 12 * 1024 * 1024;

    private static readonly HttpClient Http = CreateClient();
    private static readonly SemaphoreSlim Gate = new(6);
    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> Decoded = new();

    private static string Directory_ => Path.Combine(AppPaths.CacheDirectory, "images");

    /// <summary>
    /// Loads <paramref name="url"/>, decoded no wider than <paramref name="decodeWidth"/> pixels so that
    /// large README pictures do not sit in memory at full size.
    /// </summary>
    public static Task<Bitmap?> LoadAsync(string? url, int decodeWidth = 512)
    {
        if (!LinkOpener.IsWebUrl(url)) return Task.FromResult<Bitmap?>(null);

        return Decoded.GetOrAdd($"{decodeWidth}|{url}", _ => FetchAsync(url!, decodeWidth));
    }

    private static async Task<Bitmap?> FetchAsync(string url, int decodeWidth)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var bytes = await ReadBytesAsync(url).ConfigureAwait(false);
            if (bytes is null) return null;

            using var stream = new MemoryStream(bytes);
            return Bitmap.DecodeToWidth(stream, decodeWidth);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException
                                       or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null; // unsupported format (SVG badges, say), network trouble, corrupt file
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<byte[]?> ReadBytesAsync(string url)
    {
        var path = Path.Combine(Directory_, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url))));
        if (File.Exists(path)) return await File.ReadAllBytesAsync(path).ConfigureAwait(false);

        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        if (response.Content.Headers.ContentLength > MaxBytes) return null;

        var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        if (bytes.LongLength > MaxBytes) return null;

        System.IO.Directory.CreateDirectory(Directory_);
        var temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, bytes).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
        return bytes;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MintHeimLoader/0.1");
        return client;
    }
}
