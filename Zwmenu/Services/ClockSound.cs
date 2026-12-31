using System.IO;
using System.Windows.Media;

namespace Zwmenu.Services;

/// <summary>Один плеер на звонок. Повтор крутит тот же файл, без опроса каждую секунду если событие конца пришло само.</summary>
sealed class ClockSound : IDisposable
{
    readonly MediaPlayer _player = new();
    bool _loop;
    bool _disposed;
    bool _opened;
    bool _triedFallback;
    bool _ended = true;
    int _suppressEnded;
    DateTime _ignoreEndedUntil;

    public ClockSound()
    {
        _player.MediaOpened += (_, _) =>
        {
            _opened = true;
            _ended = false;
            try
            {
                _player.Position = TimeSpan.Zero;
                _player.Play();
            }
            catch
            {
                _ended = true;
                Ended?.Invoke();
            }
        };

        _player.MediaEnded += (_, _) =>
        {
            if (_suppressEnded > 0 || DateTime.UtcNow < _ignoreEndedUntil || _ended)
                return;

            if (_loop)
            {
                try
                {
                    _player.Position = TimeSpan.Zero;
                    _player.Play();
                    _ended = false;
                    return;
                }
                catch
                {
                    // дальше сообщим, что трек кончился
                }
            }

            _ended = true;
            Ended?.Invoke();
        };

        _player.MediaFailed += (_, _) =>
        {
            if (_triedFallback)
            {
                _ended = true;
                Ended?.Invoke();
                return;
            }

            var fallback = DefaultTrackPath;
            if (string.IsNullOrWhiteSpace(fallback))
            {
                _ended = true;
                Ended?.Invoke();
                return;
            }

            _triedFallback = true;
            OpenFile(fallback);
        };
    }

    public event Action? Ended;
    public bool HasEnded => _ended;

    public static string DefaultTrackPath
    {
        get
        {
            var media = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media");
            string[] names = ["Alarm01.wav", "Alarm02.wav", "Ring01.wav", "notify.wav"];
            foreach (var name in names)
            {
                var path = Path.Combine(media, name);
                if (File.Exists(path))
                    return path;
            }

            return "";
        }
    }

    public static string ResolveTrack(string? trackPath)
    {
        if (!string.IsNullOrWhiteSpace(trackPath) && File.Exists(trackPath))
            return trackPath;
        return DefaultTrackPath;
    }

    public void Play(string? trackPath, int volumePercent, bool loop)
    {
        var path = ResolveTrack(trackPath);
        if (string.IsNullOrWhiteSpace(path))
        {
            _ended = true;
            Ended?.Invoke();
            return;
        }

        _loop = loop;
        _ended = false;
        _opened = false;
        _triedFallback = false;
        _player.Volume = Math.Clamp(volumePercent, 0, 100) / 100.0;
        OpenFile(path);
    }

    public void SetVolumePercent(int volumePercent)
    {
        _player.Volume = Math.Clamp(volumePercent, 0, 100) / 100.0;
    }

    public void Pause()
    {
        try { _player.Pause(); } catch { /* плеер уже закрыт */ }
    }

    public bool TryResume()
    {
        if (_ended)
            return false;
        try
        {
            _player.Volume = Math.Max(_player.Volume, 0.01);
            _player.Play();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Stop()
    {
        _loop = false;
        _ended = true;
        try { _player.Stop(); } catch { /* плеер уже закрыт */ }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
        try { _player.Close(); } catch { /* плеер уже закрыт */ }
    }

    void OpenFile(string path)
    {
        _suppressEnded++;
        _ignoreEndedUntil = DateTime.UtcNow.AddSeconds(1);
        try
        {
            try { _player.Stop(); } catch { /* ещё не открывали */ }
            try { _player.Close(); } catch { /* ещё не открывали */ }
        }
        finally
        {
            _suppressEnded--;
        }

        _ended = false;
        _opened = false;
        try
        {
            _player.Open(new Uri(path, UriKind.Absolute));
            _player.Position = TimeSpan.Zero;
            if (_opened)
                _player.Play();
        }
        catch
        {
            _ended = true;
            Ended?.Invoke();
        }
    }
}
