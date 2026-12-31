using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Zwmenu.Services;

sealed class ProxySettings
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 1080;
    public string User { get; set; } = "";
    public string Secret { get; set; } = "";
}

/// <summary>Данные SOCKS5 лежат в профиле, пароль закрыт DPAPI.</summary>
static class ProxyStore
{
    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    static ProxySettings? _cache;

    public static string DirectoryPath => MenuStore.DirectoryPath;
    public static string FilePath => Path.Combine(DirectoryPath, "proxy.json");
    public static string StatusPath => Path.Combine(DirectoryPath, "vpn-status.json");
    public static string StopPath => Path.Combine(DirectoryPath, "vpn-stop.flag");
    public static string DirtyPath => Path.Combine(DirectoryPath, "vpn-dirty.flag");

    public static ProxySettings Current
    {
        get
        {
            _cache ??= Load();
            return _cache;
        }
    }

    public static ProxySettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var settings = JsonSerializer.Deserialize<ProxySettings>(File.ReadAllText(FilePath), Options);
                if (settings != null)
                {
                    Normalize(settings);
                    return settings;
                }
            }
        }
        catch
        {
            // Битый файл: откроем пустые поля.
        }

        return new ProxySettings();
    }

    public static void Save(ProxySettings settings)
    {
        Normalize(settings);
        Directory.CreateDirectory(DirectoryPath);
        string json = JsonSerializer.Serialize(settings, Options);
        string temp = FilePath + ".tmp";
        File.WriteAllText(temp, json);
        File.Copy(temp, FilePath, overwrite: true);
        File.Delete(temp);
        _cache = settings;
    }

    public static void Normalize(ProxySettings settings)
    {
        settings.Host = (settings.Host ?? "").Trim();
        settings.User = settings.User ?? "";
        settings.Secret = settings.Secret ?? "";
        settings.Port = Math.Clamp(settings.Port <= 0 ? 1080 : settings.Port, 1, 65535);
    }

    public static string Protect(string password)
    {
        if (string.IsNullOrEmpty(password))
            return "";
        byte[] data = ProtectedData.Protect(Encoding.UTF8.GetBytes(password), null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(data);
    }

    public static string Unprotect(string secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
            return "";
        try
        {
            byte[] data = ProtectedData.Unprotect(Convert.FromBase64String(secret), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }
        catch
        {
            return "";
        }
    }

    public static ProxySocks.Endpoint ToEndpoint(ProxySettings settings) => new()
    {
        Host = settings.Host,
        Port = settings.Port,
        User = settings.User,
        Password = Unprotect(settings.Secret)
    };
}
