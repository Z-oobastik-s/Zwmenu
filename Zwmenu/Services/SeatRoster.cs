using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Zwmenu.Services;

sealed class SeatCard
{
    public string Seat { get; set; } = "";
    public string Name { get; set; } = "";
    public string User { get; set; } = "";
    public string Domain { get; set; } = "";
    public string Model { get; set; } = "";
    public string Cpu { get; set; } = "";
    public string Ram { get; set; } = "";
    public string Screen { get; set; } = "";
    public string Os { get; set; } = "";
    public string Lang { get; set; } = "";
    public string Format { get; set; } = "";
    public string Region { get; set; } = "";
    public string Date { get; set; } = "";
    public string Time { get; set; } = "";
    public string Zone { get; set; } = "";
    public string Version { get; set; } = "";
    public string Local { get; set; } = "";
    public long Seen { get; set; }
}

/// <summary>
/// Сведения о компьютере для страницы доступа.
/// Это подсказка с того ПК, а не доказательство личности. Доступ по прежнему решает ключ.
/// </summary>
static class SeatRoster
{
    static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(3),
        MaxResponseContentBufferSize = 256 * 1024
    };

    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    static readonly object Gate = new();
    static Dictionary<string, SeatCard> _cards = new(StringComparer.Ordinal);
    static bool _loaded;
    static long _sent;
    static bool _hwReady;
    static string _hwDomain = "";
    static string _hwModel = "";
    static string _hwCpu = "";
    static string _hwRam = "";
    static string _hwOs = "";
    static string _hwLang = "";
    static string _hwFormat = "";
    static string _hwRegion = "";

    public static void RememberMine()
    {
        try { Remember(Collect()); } catch { /* свои сведения покажем при следующем открытии */ }
    }

    public static void ReportSoon()
    {
        long now = Environment.TickCount64;
        if (_sent != 0 && now - _sent < 300000)
            return;
        _sent = now;
        _ = Task.Run(() =>
        {
            try { Report(); } catch { /* без сети сведения подождут */ }
        });
    }

    public static void Report()
    {
        SeatCard card = Collect();
        if (card.Seat.Length != 32)
            return;
        Remember(card);
        try { EdgeShareService.Shared.PushSeatInfo(Export(card)); } catch { /* связи может не быть */ }
        string body = Wire(card, seen: false);
        using var req = new HttpRequestMessage(HttpMethod.Post, PresenceService.Root + "/seat-info");
        req.Headers.TryAddWithoutValidation("X-Zwmenu-Key", PresenceService.Gate);
        req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var res = Http.Send(req);
    }

    public static void Pull()
    {
        Load();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, PresenceService.Root + "/seat-info");
            req.Headers.TryAddWithoutValidation("X-Zwmenu-Key", PresenceService.Gate);
            using var res = Http.Send(req);
            if (!res.IsSuccessStatusCode)
                return;
            string raw = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(raw);
            if (!doc.RootElement.TryGetProperty("machines", out var list) || list.ValueKind != JsonValueKind.Array)
                return;
            foreach (var item in list.EnumerateArray())
            {
                var card = Read(item);
                if (card != null)
                    Remember(card);
            }
        }
        catch
        {
            // остаётся местный запас
        }
    }

    public static void Accept(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var card = Read(doc.RootElement);
            if (card != null)
                Remember(card);
        }
        catch
        {
            // чужой кадр не нужен
        }
    }

    public static SeatCard? Find(string seat)
    {
        Load();
        seat = SeatLock.Compact(seat);
        lock (Gate)
            return _cards.TryGetValue(seat, out var card) ? Clone(card) : null;
    }

    public static SeatCard Collect()
    {
        WarmHardware();
        DateTime now = DateTime.Now;
        string date = now.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        string time = now.ToString("HH:mm", CultureInfo.InvariantCulture);
        string zone = Clean(TimeZoneInfo.Local.DisplayName, 80, "");
        return new SeatCard
        {
            Seat = SeatLock.Seat(),
            Name = Clean(Environment.MachineName, 32, "Компьютер"),
            User = Clean(Environment.UserName, 32, "Пользователь"),
            Domain = _hwDomain,
            Model = _hwModel,
            Cpu = _hwCpu,
            Ram = _hwRam,
            Screen = Clean(ReadScreen(), 32, ""),
            Os = _hwOs,
            Lang = _hwLang,
            Format = _hwFormat,
            Region = _hwRegion,
            Date = date,
            Time = time,
            Zone = zone,
            Version = Clean(ReadVersion(), 16, ""),
            Local = Clean(date + " " + time + (zone.Length == 0 ? "" : " " + zone), 120, ""),
            Seen = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        };
    }

    public static string Export(SeatCard card) => Wire(card, seen: true);

    public static void SelfCheck()
    {
        SeatCard card = Collect();
        if (card.Seat.Length != 32)
            throw new InvalidOperationException("seat info id");
        if (card.Name.Length == 0 || card.Os.Length == 0 || card.Date.Length == 0 || card.Time.Length == 0)
            throw new InvalidOperationException("seat info fields");
        string raw = Export(card);
        if (raw.Length < 40 || raw.Length > 2200)
            throw new InvalidOperationException("seat info size");
        using var doc = JsonDocument.Parse(raw);
        var back = Read(doc.RootElement);
        if (back == null || back.Name != card.Name || back.Os != card.Os || back.Date != card.Date)
            throw new InvalidOperationException("seat info roundtrip");
    }

    public static string Ago(long seen)
    {
        if (seen <= 0)
            return "время неизвестно";
        long ago = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - seen;
        if (ago < 0)
            ago = 0;
        if (ago < 90)
            return "только что";
        if (ago < 3600)
            return (ago / 60) + " мин назад";
        if (ago < 86400)
            return (ago / 3600) + " ч назад";
        return (ago / 86400) + " дн назад";
    }

    public static string When(long seen)
    {
        if (seen <= 0)
            return "время неизвестно";
        var local = DateTimeOffset.FromUnixTimeSeconds(seen).ToLocalTime();
        return local.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + ", " + Ago(seen);
    }

    static string Wire(SeatCard card, bool seen)
    {
        if (seen)
        {
            return JsonSerializer.Serialize(new
            {
                seat = card.Seat,
                name = card.Name,
                user = card.User,
                domain = card.Domain,
                model = card.Model,
                cpu = card.Cpu,
                ram = card.Ram,
                screen = card.Screen,
                os = card.Os,
                lang = card.Lang,
                format = card.Format,
                region = card.Region,
                date = card.Date,
                time = card.Time,
                zone = card.Zone,
                version = card.Version,
                local = card.Local,
                seen = card.Seen
            });
        }

        return JsonSerializer.Serialize(new
        {
            seat = card.Seat,
            name = card.Name,
            user = card.User,
            domain = card.Domain,
            model = card.Model,
            cpu = card.Cpu,
            ram = card.Ram,
            screen = card.Screen,
            os = card.Os,
            lang = card.Lang,
            format = card.Format,
            region = card.Region,
            date = card.Date,
            time = card.Time,
            zone = card.Zone,
            version = card.Version,
            local = card.Local
        });
    }

    static void Remember(SeatCard card)
    {
        Load();
        lock (Gate)
        {
            if (_cards.TryGetValue(card.Seat, out var old) && old.Seen > card.Seen && card.Seen > 0)
                return;
            _cards[card.Seat] = Clone(card);
            Save();
        }
    }

    static void Load()
    {
        lock (Gate)
        {
            if (_loaded)
                return;
            _loaded = true;
            try
            {
                string path = CachePath();
                if (!File.Exists(path))
                    return;
                var list = JsonSerializer.Deserialize<List<SeatCard>>(File.ReadAllText(path), Json);
                if (list == null)
                    return;
                foreach (var card in list)
                {
                    if (card != null && card.Seat.Length == 32)
                        _cards[card.Seat] = FillClock(card);
                }
            }
            catch
            {
                // битый запас не мешает
            }
        }
    }

    static void Save()
    {
        try
        {
            Directory.CreateDirectory(SeatLock.Folder);
            File.WriteAllText(CachePath(), JsonSerializer.Serialize(_cards.Values.ToList()));
        }
        catch
        {
            // без файла сведения живут до закрытия
        }
    }

    static string CachePath() => Path.Combine(SeatLock.Folder, "seat-info.json");

    static SeatCard? Read(JsonElement item)
    {
        string seat = SeatLock.Compact(item.TryGetProperty("seat", out var s) ? s.GetString() : "");
        if (seat.Length != 32 || !seat.All(Uri.IsHexDigit))
            return null;
        long seen = 0;
        if (item.TryGetProperty("seen", out var seenEl))
            seenEl.TryGetInt64(out seen);
        if (seen <= 0)
            seen = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return FillClock(new SeatCard
        {
            Seat = seat,
            Name = Clean(Text(item, "name"), 32, "Компьютер"),
            User = Clean(Text(item, "user"), 32, ""),
            Domain = Clean(Text(item, "domain"), 48, ""),
            Model = Clean(Text(item, "model"), 80, ""),
            Cpu = Clean(Text(item, "cpu"), 80, ""),
            Ram = Clean(Text(item, "ram"), 24, ""),
            Screen = Clean(Text(item, "screen"), 32, ""),
            Os = Clean(Text(item, "os"), 96, ""),
            Lang = Clean(Text(item, "lang"), 48, ""),
            Format = Clean(Text(item, "format"), 48, ""),
            Region = Clean(Text(item, "region"), 48, ""),
            Date = Clean(Text(item, "date"), 16, ""),
            Time = Clean(Text(item, "time"), 16, ""),
            Zone = Clean(Text(item, "zone"), 80, ""),
            Version = Clean(Text(item, "version"), 16, ""),
            Local = Clean(Text(item, "local"), 120, ""),
            Seen = seen
        });
    }

    static SeatCard FillClock(SeatCard card)
    {
        if (card.Date.Length == 0 && card.Local.Length >= 10)
            card.Date = card.Local[..10];
        if (card.Time.Length == 0 && card.Local.Length >= 16)
            card.Time = card.Local.Substring(11, 5);
        if (card.Zone.Length == 0 && card.Local.Length > 17)
            card.Zone = card.Local[17..].Trim();
        return card;
    }

    static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var el) ? el.GetString() ?? "" : "";

    static SeatCard Clone(SeatCard card) => new()
    {
        Seat = card.Seat,
        Name = card.Name,
        User = card.User,
        Domain = card.Domain,
        Model = card.Model,
        Cpu = card.Cpu,
        Ram = card.Ram,
        Screen = card.Screen,
        Os = card.Os,
        Lang = card.Lang,
        Format = card.Format,
        Region = card.Region,
        Date = card.Date,
        Time = card.Time,
        Zone = card.Zone,
        Version = card.Version,
        Local = card.Local,
        Seen = card.Seen
    };

    static void WarmHardware()
    {
        if (_hwReady)
            return;
        _hwDomain = Clean(ReadDomain(), 48, "");
        _hwModel = Clean(ReadModel(), 80, "");
        _hwCpu = Clean(ReadCpu(), 80, "");
        _hwRam = Clean(ReadRam(), 24, "");
        _hwOs = Clean(ReadOs(), 96, "Windows");
        _hwLang = Clean(ReadLang(), 48, "язык неизвестен");
        _hwFormat = Clean(ReadFormat(), 48, "");
        _hwRegion = Clean(ReadRegion(), 48, "");
        _hwReady = true;
    }

    static string ReadOs()
    {
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string name = key?.GetValue("ProductName") as string ?? "Windows";
            string display = key?.GetValue("DisplayVersion") as string ?? "";
            string build = key?.GetValue("CurrentBuild") as string ?? "";
            string ubr = key?.GetValue("UBR")?.ToString() ?? "";
            string arch = RuntimeInformation.OSArchitecture.ToString();
            if (int.TryParse(build, out int buildNo) && buildNo >= 22000
                && name.Contains("Windows 10", StringComparison.OrdinalIgnoreCase))
                name = name.Replace("Windows 10", "Windows 11", StringComparison.OrdinalIgnoreCase);
            string text = name.Trim();
            if (display.Length > 0)
                text += " " + display.Trim();
            if (build.Length > 0)
                text += " сборка " + build.Trim() + (ubr.Length > 0 ? "." + ubr.Trim() : "");
            if (arch.Length > 0)
                text += " " + arch;
            return text;
        }
        catch
        {
            return RuntimeInformation.OSDescription;
        }
    }

    static string ReadLang()
    {
        try
        {
            var ui = CultureInfo.CurrentUICulture;
            var installed = CultureInfo.InstalledUICulture;
            string text = ui.DisplayName + " " + ui.Name;
            if (!string.Equals(ui.Name, installed.Name, StringComparison.OrdinalIgnoreCase))
                text += ", система " + installed.DisplayName + " " + installed.Name;
            return text;
        }
        catch
        {
            return "";
        }
    }

    static string ReadFormat()
    {
        try
        {
            var culture = CultureInfo.CurrentCulture;
            return culture.DisplayName + " " + culture.Name;
        }
        catch
        {
            return "";
        }
    }

    static string ReadRegion()
    {
        try
        {
            var region = RegionInfo.CurrentRegion;
            return region.DisplayName + " " + region.TwoLetterISORegionName;
        }
        catch
        {
            return "";
        }
    }

    static string ReadDomain()
    {
        try
        {
            string domain = Environment.UserDomainName ?? "";
            if (domain.Length == 0)
                return "";
            if (string.Equals(domain, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                return "этот компьютер";
            return domain;
        }
        catch
        {
            return "";
        }
    }

    static string ReadModel()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            string maker = (key?.GetValue("SystemManufacturer") as string ?? "").Trim();
            string product = (key?.GetValue("SystemProductName") as string ?? "").Trim();
            string family = (key?.GetValue("SystemFamily") as string ?? "").Trim();
            string board = (key?.GetValue("BaseBoardProduct") as string ?? "").Trim();
            var parts = new List<string>();
            if (maker.Length > 0 && !maker.Equals("System manufacturer", StringComparison.OrdinalIgnoreCase)
                && !maker.Equals("To Be Filled By O.E.M.", StringComparison.OrdinalIgnoreCase))
                parts.Add(maker);
            if (product.Length > 0 && !product.Equals("System Product Name", StringComparison.OrdinalIgnoreCase)
                && !product.Equals("To Be Filled By O.E.M.", StringComparison.OrdinalIgnoreCase))
                parts.Add(product);
            else if (family.Length > 0)
                parts.Add(family);
            if (parts.Count == 0 && board.Length > 0)
                parts.Add(board);
            return string.Join(" ", parts);
        }
        catch
        {
            return "";
        }
    }

    static string ReadCpu()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return (key?.GetValue("ProcessorNameString") as string ?? "").Trim();
        }
        catch
        {
            return "";
        }
    }

    static string ReadRam()
    {
        try
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (!GlobalMemoryStatusEx(ref status) || status.TotalPhys == 0)
                return "";
            double gb = status.TotalPhys / (1024d * 1024d * 1024d);
            if (gb >= 10)
                return Math.Round(gb).ToString(CultureInfo.InvariantCulture) + " ГБ";
            return gb.ToString("0.0", CultureInfo.InvariantCulture) + " ГБ";
        }
        catch
        {
            return "";
        }
    }

    static string ReadScreen()
    {
        try
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            if (screens.Length == 0)
                return "";
            var main = System.Windows.Forms.Screen.PrimaryScreen ?? screens[0];
            string text = main.Bounds.Width + "x" + main.Bounds.Height;
            if (screens.Length > 1)
                text += ", экранов " + screens.Length;
            return text;
        }
        catch
        {
            return "";
        }
    }

    static string ReadVersion()
    {
        var version = typeof(SeatRoster).Assembly.GetName().Version;
        if (version == null)
            return "";
        if (version.Build < 0)
            return version.Major + "." + version.Minor;
        return version.Major + "." + version.Minor + "." + version.Build;
    }

    static string Clean(string? raw, int max, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;
        var sb = new StringBuilder(Math.Min(raw.Length, max));
        foreach (char ch in raw.Trim())
        {
            if (!char.IsControl(ch))
                sb.Append(ch);
            if (sb.Length >= max)
                break;
        }

        string text = sb.ToString().Trim();
        return text.Length == 0 ? fallback : text;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
