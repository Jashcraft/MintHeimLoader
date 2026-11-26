using System.Text.Json;

namespace MintHeimLoader.Core;

/// <summary>Things the user has chosen that the app can't work out for itself.</summary>
public sealed class AppSettings
{
    /// <summary>A Valheim folder picked by hand, used instead of automatic detection. Null means detect it.</summary>
    public string? GameDirectory { get; set; }
}

/// <summary>Keeps <see cref="AppSettings"/> in a small JSON file.</summary>
public sealed class AppSettingsStore(string path)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public AppSettings Load()
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new AppSettings()
                : new AppSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new AppSettings(); // a damaged settings file shouldn't stop the app; start from the defaults
        }
    }

    /// <exception cref="IOException">The file couldn't be written.</exception>
    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, Json));
            File.Move(temp, path, overwrite: true);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException(ex.Message, ex);
        }
    }
}
