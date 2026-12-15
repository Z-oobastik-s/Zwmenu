using NAudio.Wave;

namespace Zwmenu.Services;

/// <summary>
/// Тихий переход между ноутбуками.
/// Короткий мягкий тон без глиссандо и без жёстких обертонов.
/// </summary>
static class EdgeChime
{
    private const int Rate = 44100;
    private static readonly byte[] LeavePcm = Build(leave: true);
    private static readonly byte[] ArrivePcm = Build(leave: false);
    private static readonly object Gate = new();
    private static Player? _leave;
    private static Player? _arrive;
    private static long _last;
    private static int _kind;
    private static int _warm;

    public static void Warm()
    {
        if (Interlocked.Exchange(ref _warm, 1) != 0)
            return;
        _ = Task.Run(() =>
        {
            try
            {
                lock (Gate)
                {
                    _leave ??= new Player(LeavePcm);
                    _arrive ??= new Player(ArrivePcm);
                }
            }
            catch
            {
                // без звука переход всё равно работает
            }
        });
    }

    public static void Leave() => Play(leave: true);

    public static void Arrive() => Play(leave: false);

    private static void Play(bool leave)
    {
        if (!UiSounds.Enabled || UiSounds.Suspended)
            return;
        long now = Environment.TickCount64;
        int want = leave ? 1 : 2;
        if (now - Volatile.Read(ref _last) < 500 && Volatile.Read(ref _kind) == want)
            return;
        Volatile.Write(ref _last, now);
        Volatile.Write(ref _kind, want);
        Warm();
        _ = Task.Run(() =>
        {
            try
            {
                lock (Gate)
                {
                    var player = leave
                        ? (_leave ??= new Player(LeavePcm))
                        : (_arrive ??= new Player(ArrivePcm));
                    if (player.Busy)
                        return;
                    player.Replay();
                }
            }
            catch
            {
                // без звука переход всё равно работает
            }
        });
    }

    /// <summary>
    /// Мягкий короткий «капель»: тише, короче, одна частота.
    /// Уход чуть выше, возврат чуть ниже.
    /// </summary>
    private static byte[] Build(bool leave)
    {
        const double seconds = 0.11;
        int n = (int)(Rate * seconds);
        var pcm = new byte[n * 2];
        double f = leave ? 612.0 : 488.0;
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Rate;
            double attack = 1.0 - Math.Exp(-t / 0.012);
            double release = Math.Exp(-t * 16.5);
            double env = attack * release;
            // Чистый тон плюс едва слышный мягкий верх, без резких гармоник.
            double s = Math.Sin(2 * Math.PI * f * t);
            s += 0.045 * Math.Sin(2 * Math.PI * f * 2 * t);
            double v = s * env * 0.032;
            short sample = (short)Math.Clamp(v * short.MaxValue, short.MinValue, short.MaxValue);
            pcm[i * 2] = (byte)sample;
            pcm[i * 2 + 1] = (byte)(sample >> 8);
        }

        return pcm;
    }

    private sealed class Player
    {
        private readonly WaveOutEvent _out;
        private readonly MemoryStream _stream;
        private readonly RawSourceWaveStream _raw;

        public Player(byte[] pcm)
        {
            _stream = new MemoryStream(pcm, writable: false);
            _raw = new RawSourceWaveStream(_stream, new WaveFormat(Rate, 16, 1));
            _out = new WaveOutEvent { DesiredLatency = 60, NumberOfBuffers = 2 };
            _out.Init(_raw);
        }

        public bool Busy => _out.PlaybackState == PlaybackState.Playing;

        public void Replay()
        {
            if (_out.PlaybackState == PlaybackState.Playing)
                return;
            _stream.Position = 0;
            _raw.Position = 0;
            _out.Play();
        }
    }
}
