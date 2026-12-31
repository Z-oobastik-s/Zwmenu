using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using Zwmenu.Overlay;

namespace Zwmenu.Services;

/// <summary>Включает туннель на весь компьютер и следит, чтобы маршруты вернулись назад.</summary>
static class ProxyHost
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    public static bool Dirty => File.Exists(ProxyStore.DirtyPath);

    public static bool HelperAlive
    {
        get
        {
            try
            {
                return Process.GetProcessesByName("Zwmenu.Vpn").Length > 0;
            }
            catch
            {
                return false;
            }
        }
    }

    public static bool IsOn
    {
        get
        {
            try
            {
                if (!File.Exists(ProxyStore.StatusPath))
                    return false;
                using var doc = JsonDocument.Parse(File.ReadAllText(ProxyStore.StatusPath));
                string state = doc.RootElement.TryGetProperty("state", out var s) ? s.GetString() ?? "" : "";
                return state == "on" && HelperAlive;
            }
            catch
            {
                return false;
            }
        }
    }

    public static string StatusText
    {
        get
        {
            try
            {
                if (!File.Exists(ProxyStore.StatusPath))
                    return Dirty ? "Прокси остался после сбоя. Нажми выключить." : "Выключен";
                using var doc = JsonDocument.Parse(File.ReadAllText(ProxyStore.StatusPath));
                string message = doc.RootElement.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
                if (message.Length > 0)
                    return message;
            }
            catch
            {
                // статус необязателен
            }

            return IsOn ? "Включён" : "Выключен";
        }
    }

    public static async Task<string> EnableAsync()
    {
        var endpoint = ProxyStore.ToEndpoint(ProxyStore.Current);
        if (endpoint.Host.Length == 0)
            return "Сначала укажи адрес прокси.";

        var probe = await ProxySocks.TestAsync(endpoint, CancellationToken.None).ConfigureAwait(true);
        if (!probe.Ok)
            return probe.Message;

        try { if (File.Exists(ProxyStore.StopPath)) File.Delete(ProxyStore.StopPath); } catch { /* старый флаг */ }
        try { if (File.Exists(ProxyStore.StatusPath)) File.Delete(ProxyStore.StatusPath); } catch { /* старый статус не должен решать за новый запуск */ }

        string? helper = FindHelper();
        if (helper == null)
            return "Не найден файл Zwmenu.Vpn.exe рядом с программой.";

        try
        {
            var start = new ProcessStartInfo
            {
                FileName = helper,
                Arguments = "--on --watch " + Environment.ProcessId,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(helper) ?? AppContext.BaseDirectory
            };
            Process.Start(start)?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception)
        {
            return "Windows не дала права администратора. Без них нельзя пустить через прокси весь компьютер.";
        }

        for (int i = 0; i < 80; i++)
        {
            await Task.Delay(250).ConfigureAwait(true);
            if (IsOn)
            {
                string? ip = await TryPublicIpAsync().ConfigureAwait(true);
                return string.IsNullOrWhiteSpace(ip)
                    ? "Прокси включён на весь компьютер."
                    : "Прокси включён. Внешний адрес сейчас " + ip + ".";
            }

            string text = StatusText;
            if (i > 8 && (text.StartsWith("Не ", StringComparison.Ordinal) || text.Contains("ошиб", StringComparison.OrdinalIgnoreCase) || text.Contains("остановился", StringComparison.Ordinal)))
                return text;
        }

        return HelperAlive ? "Туннель ещё поднимается. Подожди пару секунд." : StatusText;
    }

    public static async Task<string> DisableAsync()
    {
        try
        {
            Directory.CreateDirectory(ProxyStore.DirectoryPath);
            File.WriteAllText(ProxyStore.StopPath, "stop");
        }
        catch
        {
            // дальше всё равно ждём
        }

        for (int i = 0; i < 24; i++)
        {
            if (!HelperAlive && !Dirty)
                return "Прокси выключен. Компьютер снова ходит напрямую.";
            await Task.Delay(250).ConfigureAwait(true);
        }

        if (Dirty || HelperAlive)
        {
            string? helper = FindHelper();
            if (helper == null)
                return "Не удалось выключить: нет Zwmenu.Vpn.exe.";
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = helper,
                    Arguments = "--off",
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = Path.GetDirectoryName(helper) ?? AppContext.BaseDirectory
                })?.Dispose();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return "Чтобы вернуть обычную сеть, Windows снова просит права администратора.";
            }

            for (int i = 0; i < 24; i++)
            {
                if (!Dirty && !HelperAlive)
                    return "Прокси выключен. Компьютер снова ходит напрямую.";
                await Task.Delay(250).ConfigureAwait(true);
            }
        }

        return Dirty ? "Маршруты ещё не вернулись. Нажми выключить ещё раз." : "Прокси выключен.";
    }

    public static void StopForExit()
    {
        try
        {
            if (!HelperAlive && !Dirty)
                return;
            Directory.CreateDirectory(ProxyStore.DirectoryPath);
            File.WriteAllText(ProxyStore.StopPath, "stop");
            for (int i = 0; i < 20 && (HelperAlive || Dirty); i++)
                Thread.Sleep(200);
        }
        catch
        {
            // выход важнее
        }
    }

    public static void RepairSoon()
    {
        if (!Dirty || HelperAlive)
            return;
        try
        {
            TrayMenuWindow.Toast("Прокси оборвался. Возвращаю обычную сеть.");
        }
        catch
        {
            // тост необязателен
        }

        _ = DisableAsync();
    }

    public static async Task<string?> TryPublicIpAsync()
    {
        try
        {
            string text = (await Http.GetStringAsync("https://api.ipify.org").ConfigureAwait(false)).Trim();
            return text.Length is > 0 and < 64 ? text : null;
        }
        catch
        {
            return null;
        }
    }

    static string? FindHelper()
    {
        string[] roots =
        [
            AppContext.BaseDirectory,
            Path.GetDirectoryName(Environment.ProcessPath) ?? ""
        ];
        foreach (string root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            string path = Path.Combine(root, "Zwmenu.Vpn.exe");
            if (File.Exists(path))
                return path;
        }

        return null;
    }
}
