using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Zwmenu.Services;

public sealed class DeskPetSettings
{
    public bool Enabled { get; set; } = true;
    public bool Chase { get; set; }
    public bool Roam { get; set; } = true;
    public string Kind { get; set; } = "tooth";
    public double X { get; set; } = double.NaN;
    public double Y { get; set; } = double.NaN;
}

/// <summary>Где лежит Зубастик: %LOCALAPPDATA%\Zwmenu\desk-pet.json.</summary>
public static class DeskPetStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static DeskPetSettings _cache = new();
    private static bool _loaded;

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Zwmenu",
        "desk-pet.json");

    public static DeskPetSettings Current
    {
        get
        {
            if (!_loaded)
                Reload();
            return _cache;
        }
    }

    public static void Reload()
    {
        _loaded = true;
        try
        {
            if (!File.Exists(FilePath))
            {
                _cache = new DeskPetSettings();
                return;
            }

            _cache = JsonSerializer.Deserialize<DeskPetSettings>(File.ReadAllText(FilePath), Options)
                     ?? new DeskPetSettings();
        }
        catch
        {
            _cache = new DeskPetSettings();
        }
    }

    public static void Save(DeskPetSettings settings)
    {
        _cache = settings;
        _loaded = true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Options));
        }
        catch
        {
            // без файла зверёк просто останется там, где его отпустили
        }
    }
}
