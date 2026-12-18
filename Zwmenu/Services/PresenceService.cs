using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Zwmenu.Services;

public sealed class PresenceMachine
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public int Ago { get; set; }
}

public sealed class PresenceSnapshot
{
    public int Online { get; set; }
    public int Day { get; set; }
    public List<PresenceMachine> Machines { get; set; } = new();
}

/// <summary>
/// Отмечает, что Zwmenu запущен, и приносит список таких компьютеров.
/// Сеть не важна: отметка уходит на свой счётчик.
/// </summary>
public static class PresenceService
{
    const string Endpoint = "http://195.181.247.48:8791";
    const string Key = "9112c862342e5a7bc8c35c8ed47c596ab76e68a53e094de6";
    internal static string Root => Endpoint;
    internal static string Gate => Key;

    static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(4),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(20)
    })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = 128 * 1024
    };

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    static int _started;
    static int _stopped;
    static int _busy;
    static CancellationTokenSource? _life;

    public static string MachineId { get; } = LoadId();
    public static PresenceSnapshot? Latest { get; private set; }
    public static bool LinkDown { get; private set; }
    public static event Action? Changed;

    public static void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;
        _life = new CancellationTokenSource();
        var token = _life.Token;
        _ = Task.Run(() => Loop(token));
    }

    public static void Stop()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
            return;
        try { _life?.Cancel(); } catch { /* уже остановлен */ }
        try { Bye(); } catch { /* выход не ждёт сеть */ }
    }

    public static async Task Refresh()
    {
        if (Volatile.Read(ref _stopped) != 0)
            return;
        if (Interlocked.Exchange(ref _busy, 1) != 0)
            return;
        try
        {
            await Send(HttpMethod.Get, "/online", null, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    static async Task Loop(CancellationToken token)
    {
        await Beat(token).ConfigureAwait(false);
        if (!Listed() || LinkDown)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(4), token).ConfigureAwait(false); }
            catch { return; }
            await Beat(token).ConfigureAwait(false);
        }

        while (!token.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromHours(2), token).ConfigureAwait(false); }
            catch { return; }
            await Beat(token).ConfigureAwait(false);
        }
    }

    static bool Listed()
    {
        var snap = Latest;
        if (snap == null)
            return false;
        foreach (var machine in snap.Machines)
        {
            if (string.Equals(machine.Id, MachineId, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    static async Task Beat(CancellationToken token)
    {
        if (Volatile.Read(ref _stopped) != 0 || token.IsCancellationRequested)
            return;
        if (Interlocked.Exchange(ref _busy, 1) != 0)
            return;
        try
        {
            await Send(HttpMethod.Post, "/beat", Body(), token).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    static void Bye()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
        Send(HttpMethod.Post, "/bye", Body(), cancel.Token).GetAwaiter().GetResult();
    }

    static async Task Send(HttpMethod method, string path, string? body, CancellationToken token)
    {
        try
        {
            using var req = new HttpRequestMessage(method, Endpoint + path);
            req.Headers.TryAddWithoutValidation("X-Zwmenu-Key", Key);
            if (body != null)
                req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var res = await Http.SendAsync(req, token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                Fail();
                return;
            }

            string json = await res.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            var snap = JsonSerializer.Deserialize<PresenceSnapshot>(json, JsonOpts);
            if (snap == null)
            {
                Fail();
                return;
            }

            snap.Machines ??= new List<PresenceMachine>();
            Latest = snap;
            LinkDown = false;
            Changed?.Invoke();
        }
        catch
        {
            Fail();
        }
    }

    static void Fail()
    {
        if (LinkDown && Latest == null)
            return;
        LinkDown = true;
        Changed?.Invoke();
    }

    static string Body()
    {
        return JsonSerializer.Serialize(new
        {
            id = MachineId,
            name = CleanName(Environment.MachineName),
            version = AppVersion()
        });
    }

    static string AppVersion()
    {
        var version = typeof(PresenceService).Assembly.GetName().Version;
        if (version == null)
            return "";
        if (version.Build < 0)
            return version.Major + "." + version.Minor;
        return version.Major + "." + version.Minor + "." + version.Build;
    }

    static string CleanName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "Компьютер";
        var chars = new StringBuilder(Math.Min(raw.Length, 32));
        foreach (char ch in raw.Trim())
        {
            if (!char.IsControl(ch))
                chars.Append(ch);
            if (chars.Length >= 32)
                break;
        }

        string name = chars.ToString().Trim();
        return name.Length == 0 ? "Компьютер" : name;
    }

    static string LoadId()
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zwmenu");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "presence.id");
            if (File.Exists(path))
            {
                string got = File.ReadAllText(path).Trim().ToLowerInvariant();
                if (got.Length == 32 && got.All(Uri.IsHexDigit))
                    return got;
            }

            string made = Guid.NewGuid().ToString("N");
            File.WriteAllText(path, made);
            return made;
        }
        catch
        {
            return Guid.NewGuid().ToString("N");
        }
    }
}
