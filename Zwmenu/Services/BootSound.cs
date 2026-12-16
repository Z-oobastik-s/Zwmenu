using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using NAudio.Wave;

namespace Zwmenu.Services;

public sealed class BootSoundSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>0..100. Ползунок в настройках. Сами треки громкие, при воспроизведении ещё тише.</summary>
    public int Volume { get; set; } = 35;
}

/// <summary>Сопровождение запуска: %LOCALAPPDATA%\Zwmenu\boot-sound.json.</summary>
public static class BootSoundStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static BootSoundSettings _cache = new();
    private static bool _loaded;

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Zwmenu",
        "boot-sound.json");

    public static BootSoundSettings Current
    {
        get
        {
            if (!_loaded)
                Reload();
            return _cache;
        }
    }

    public static BootSoundSettings Reload()
    {
        _loaded = true;
        try
        {
            if (!File.Exists(FilePath))
            {
                _cache = new BootSoundSettings();
                return _cache;
            }

            string json = File.ReadAllText(FilePath);
            _cache = JsonSerializer.Deserialize<BootSoundSettings>(json, Options) ?? new BootSoundSettings();
            _cache.Volume = Math.Clamp(_cache.Volume, 0, 100);
            // Старый дефолт 50 орал. Один раз опускаем до нового спокойного.
            if (_cache.Volume == 50)
                _cache.Volume = 35;
            return _cache;
        }
        catch
        {
            _cache = new BootSoundSettings();
            return _cache;
        }
    }

    public static void Save(BootSoundSettings settings)
    {
        settings.Volume = Math.Clamp(settings.Volume, 0, 100);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string json = JsonSerializer.Serialize(settings, Options);
        string tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, FilePath, overwrite: true);
        _cache = settings;
        _loaded = true;
    }
}

/// <summary>
/// Один случайный трек при запуске.
/// К ползунку применяется тихий множитель: mp3 сами записаны громко.
/// </summary>
public static class BootSound
{
    /// <summary>Треки в Assets громкие. 0.32 при ползунке 100 не орёт в наушниках.</summary>
    const float SoftGain = 0.32f;

    private static readonly string[] TrackFiles =
    [
        "Zoobastiks один.mp3",
        "Zoobastiks два.mp3",
        "Zoobastiks три.mp3"
    ];

    private static readonly object Gate = new();
    private static WaveOutEvent? _output;
    private static AudioFileReader? _reader;
    private static bool _fromPreview;
    private static int _startupLive;

    public static string Folder => Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds");

    public static IReadOnlyList<string> TrackNames()
    {
        var names = new List<string>();
        foreach (string file in TrackFiles)
        {
            if (File.Exists(Path.Combine(Folder, file)))
                names.Add(Path.GetFileNameWithoutExtension(file));
        }

        return names;
    }

    public static void PlayStartup()
    {
        try
        {
            if (!BootSoundStore.Current.Enabled)
                return;
            _fromPreview = false;
            Interlocked.Exchange(ref _startupLive, 1);
            // Декод mp3 и WaveOut не на UI: иначе слабый ноут замирает до появления трея.
            _ = BootPace.RunLowAsync(() =>
            {
                try
                {
                    if (!BootSoundStore.Current.Enabled
                        || Volatile.Read(ref _startupLive) != 1
                        || _fromPreview)
                    {
                        Interlocked.Exchange(ref _startupLive, 0);
                        return;
                    }

                    if (PlayRandom() == null)
                        Interlocked.Exchange(ref _startupLive, 0);
                }
                catch
                {
                    Interlocked.Exchange(ref _startupLive, 0);
                }
            });
        }
        catch
        {
            // без трека программа всё равно стартует
        }
    }

    public static string? PlayRandom()
    {
        var ready = new List<string>();
        foreach (string file in TrackFiles)
        {
            string path = Path.Combine(Folder, file);
            if (File.Exists(path))
                ready.Add(path);
        }

        if (ready.Count == 0)
            return null;

        string pick = ready[Random.Shared.Next(ready.Count)];
        PlayFile(pick, SoftLevel(BootSoundStore.Current.Volume));
        return Path.GetFileNameWithoutExtension(pick);
    }

    /// <summary>Проба из настроек. Закрытие окна её гасит, трек запуска не трогает.</summary>
    public static string? PlayPreview()
    {
        string? name = PlayRandom();
        _fromPreview = name != null;
        return name;
    }

    public static void StopPreview()
    {
        if (!_fromPreview)
            return;
        Stop();
    }

    /// <summary>Гасит только трек запуска. Проба из настроек играет дальше.</summary>
    public static void StopStartup()
    {
        if (Interlocked.CompareExchange(ref _startupLive, 0, 1) != 1)
            return;

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(StopStartupNow);
            return;
        }

        StopStartupNow();
    }

    private static void StopStartupNow()
    {
        if (_fromPreview)
            return;
        Stop();
    }

    public static void SetVolume(int percent)
    {
        float volume = SoftLevel(percent);
        lock (Gate)
        {
            if (_reader != null)
                _reader.Volume = volume;
        }
    }

    static float SoftLevel(int percent) =>
        Math.Clamp(percent, 0, 100) / 100f * SoftGain;

    public static void Stop()
    {
        _fromPreview = false;
        Interlocked.Exchange(ref _startupLive, 0);
        WaveOutEvent? output;
        lock (Gate)
            output = _output;
        try { output?.Stop(); } catch { /* уже стоит */ }
    }

    private static void PlayFile(string path, float volume)
    {
        var reader = new AudioFileReader(path) { Volume = Math.Clamp(volume, 0f, 1f) };
        var output = new WaveOutEvent { DesiredLatency = 180 };
        output.Init(reader);
        output.PlaybackStopped += (_, _) => Finish(output, reader);

        WaveOutEvent? previous;
        lock (Gate)
        {
            previous = _output;
            _output = output;
            _reader = reader;
        }

        try { previous?.Stop(); } catch { /* старый трек уже закрыт */ }
        try
        {
            output.Play();
        }
        catch
        {
            Finish(output, reader);
        }
    }

    private static void Finish(WaveOutEvent output, AudioFileReader reader)
    {
        lock (Gate)
        {
            if (ReferenceEquals(_output, output))
            {
                _output = null;
                _reader = null;
            }
        }

        try { output.Dispose(); } catch { /* ignore */ }
        try { reader.Dispose(); } catch { /* ignore */ }
    }
}
