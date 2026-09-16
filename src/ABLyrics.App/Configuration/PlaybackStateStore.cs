using System.IO;
using System.Text.Json;

namespace ABLyrics.App.Configuration;

public sealed class PlaybackStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _path;

    public PlaybackStateStore() : this(DefaultPath) { }

    public PlaybackStateStore(string path)
    {
        _path = path;
    }

    public static string DefaultPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ABLyrics",
            "playback-state.json");

    public PlaybackSettings Load()
    {
        PlaybackSettings? loaded = null;
        try
        {
            if (File.Exists(_path))
            {
                loaded = JsonSerializer.Deserialize<PlaybackSettings>(
                    File.ReadAllText(_path), JsonOptions);
            }
        }
        catch
        {
            loaded = null;
        }

        var result = loaded ?? new PlaybackSettings();

        // 迁移：旧 "Spotify" 或任何非 SystemMedia 值 → SystemMedia
        if (!string.Equals(result.ActiveSource, "SystemMedia", StringComparison.Ordinal))
        {
            result.ActiveSource = "SystemMedia";
        }

        return result;
    }

    public void Save(PlaybackSettings settings)
    {
        // 防回滚：ActiveSource 永远是 SystemMedia
        settings.ActiveSource = "SystemMedia";

        var dir = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(dir);
        File.WriteAllText(_path, JsonSerializer.Serialize(settings, JsonOptions));
    }
}
