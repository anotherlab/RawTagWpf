using System.IO;
using System.Text.Json;
using RawTagWpf.Models;

namespace RawTagWpf.Services;

public sealed class AppSettings
{
    public string SourceFolder { get; set; } = "";
    public string SourcePattern { get; set; } = "*.jpg";
    public string DestinationFolder { get; set; } = "";
    public string DestinationPattern { get; set; } = "*.arw";
    public bool OnlyUnlocated { get; set; } = true;
    public bool SelectClosestMatch { get; set; } = true;
    public double TimeDifferenceHours { get; set; } = TimeDifference.DefaultHours;
    public int MatchWindowMinutes { get; set; } = MatchWindow.DefaultMinutes;
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Width { get; set; } = 1280;
    public double Height { get; set; } = 820;
    public bool Maximized { get; set; }
}

public sealed class SettingsService
{
    private readonly string _path;

    public SettingsService(string? path = null) => _path = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RawTag", "settings.json");

    public AppSettings Load(out string? warning)
    {
        warning = null;
        try
        {
            var settings = File.Exists(_path)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path)) ?? new()
                : new AppSettings();
            if (!TimeDifference.IsValid(settings.TimeDifferenceHours))
                settings.TimeDifferenceHours = TimeDifference.DefaultHours;
            if (!MatchWindow.IsValid(settings.MatchWindowMinutes))
                settings.MatchWindowMinutes = MatchWindow.DefaultMinutes;
            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            warning = $"Saved settings could not be read: {ex.Message}";
            return new();
        }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporaryPath = _path + ".tmp";
        var options = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, options));
        File.Move(temporaryPath, _path, overwrite: true);
    }
}
