using System.IO;
using System.Text.Json;

namespace Zwmenu.Services;

sealed class ClockVoiceClip
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "Фраза";
    public string FileName { get; set; } = "";
}

/// <summary>Фразы старых часов. Читаем их папку, чтобы мотивация не потеряла записи.</summary>
static class ClockVoices
{
    static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static string RootFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TimeOverlay",
        "voices");

    public static List<ClockVoiceClip> Load()
    {
        try
        {
            var catalog = Path.Combine(RootFolder, "catalog.json");
            if (!File.Exists(catalog))
                return [];
            var list = JsonSerializer.Deserialize<List<ClockVoiceClip>>(File.ReadAllText(catalog), Options);
            return list ?? [];
        }
        catch
        {
            return [];
        }
    }

    public static string PathOf(ClockVoiceClip clip) => Path.Combine(RootFolder, clip.FileName ?? "");
}
