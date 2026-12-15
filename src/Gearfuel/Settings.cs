using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gearfuel;

// Yellow is no longer offered, as it reads as running low; kept so a saved choice of it loads, as the default.
enum RingColor { Automatic, Accent, Blue, Purple, Pink, Yellow }

/// <summary>
/// Choices made in the tray menu. Starting with Windows isn't one: it is the registry's Run entry itself. Files from
/// versions before 1.12 may also hold DaysAtYourPace, a choice no longer offered, which is skipped.
/// </summary>
sealed record Settings(RingColor RingColor = RingColor.Automatic, bool ChargeReminders = true)
{
    public static string DefaultPath => Path.Combine(AppInfo.DataDirectory, "settings.json");

    static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    public static Settings Load(string path)
    {
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Json) ?? new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Diagnostics.Report($"Starting with default settings: {e.Message}");
        }
        return new();
    }

    public void Save(string path)
    {
        try
        {
            WholeFile.Write(path, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Report($"Couldn't save settings: {e.Message}");
        }
    }
}
