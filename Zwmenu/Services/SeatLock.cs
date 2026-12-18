using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Zwmenu.Services;

/// <summary>
/// Запуск только на разрешённых компьютерах.
/// ID считается из MachineGuid и SMBIOS UUID, файл presence.id не используется.
/// Чужой ПК без подписанного ключа не открывается. Старую политику клиент не принимает.
/// </summary>
static class SeatLock
{
    const string PubB64 = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE/qu3DChrKmsrpuJNMEDRZ+YGkaBtUvyVV+1SDVyvmp9asxKvvuh/rO40jN0mG4MRPz+4cq72MT1uAY2rZKTumQ==";
    const string OwnerSeat = "9b233fbb82eb6b9a8480916ecc2a41a0";
    static readonly byte[] Entropy = "zwmenu.seat.owner.v2"u8.ToArray();
    static readonly byte[] StateEntropy = "zwmenu.seat.state.v2"u8.ToArray();
    static readonly byte[] PubBlob = Convert.FromBase64String(PubB64);

    static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(2.5),
        MaxResponseContentBufferSize = 64 * 1024
    };

    static readonly object Gate = new();
    static string? _seat;
    static int _tries;
    static long _lockUntil;
    static Policy _policy = new();
    static string _ticket = "";
    static bool _loaded;

    public static event Action? AccessLost;

    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zwmenu");

    public static string Seat()
    {
        if (_seat != null)
            return _seat;
        string guid = ReadMachineGuid();
        string uuid = ReadSmbiosUuid();
        if (guid.Length == 0 || uuid.Length == 0)
        {
            _seat = "";
            return _seat;
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes("zwmenu.seat.v2|" + guid + "|" + uuid));
        _seat = Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant();
        return _seat;
    }

    public static string LegacySeat()
    {
        string guid = ReadMachineGuid();
        if (guid.Length == 0)
            return "";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes("zwmenu.seat.v2|" + guid + "|"));
        return Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant();
    }

    public static string SeatShown()
    {
        string id = Seat();
        if (id.Length != 32)
            return "нет ID";
        return id[..4] + " " + id[4..8] + " " + id[8..12] + " " + id[12..16]
            + " " + id[16..20] + " " + id[20..24] + " " + id[24..28] + " " + id[28..32];
    }

    public static bool IsOwner => string.Equals(Seat(), OwnerSeat, StringComparison.Ordinal);

    public static bool CanManage => IsOwner && LoadOwnerKey() != null;

    public static void Boot()
    {
        LoadState();
        try { PullPolicy(); } catch { /* без сети остаётся местная политика */ }
        NoteLost();
    }

    public static bool Allowed()
    {
        LoadState();
        string seat = Seat();
        lock (Gate)
        {
            if (seat.Length != 32)
                return false;
            if (IsOwner)
                return true;
            if (DeniedHere())
                return false;
            if (!TicketFits(_ticket))
                return false;
            if (_policy.Epoch > 0 && !ListedHere())
                return false;
            return true;
        }
    }

    public static bool TryActivate(string raw, out string error)
    {
        error = "";
        try { PullPolicy(); } catch { /* без сети проверяем местный запрет */ }
        LoadState();
        long now = Environment.TickCount64;
        if (now < _lockUntil)
        {
            error = "Слишком много попыток. Подожди минуту.";
            return false;
        }

        string seat = Seat();
        if (seat.Length != 32)
        {
            error = "Не удалось прочитать ID этого компьютера.";
            return false;
        }

        if (DeniedHere() || (_policy.Epoch > 0 && !ListedHere()))
        {
            error = "Этот компьютер снят с доступа.";
            return false;
        }

        string ticket = Squeeze(raw);
        if (ticket.Length is < 40 or > 220 || !TicketFits(ticket))
        {
            FailTry(now);
            error = "Ключ не подходит к этому компьютеру.";
            return false;
        }

        _ticket = ticket;
        _tries = 0;
        SaveState();
        return Allowed();
    }

    public static string? Issue(string seatRaw, out string error)
    {
        error = "";
        if (!CanManage)
        {
            error = "Ключ владельца на этом компьютере не найден.";
            return null;
        }

        string seat = Compact(seatRaw);
        if (!LooksSeat(seat))
        {
            error = "ID должен быть из 32 знаков.";
            return null;
        }

        using var key = LoadOwnerKey();
        if (key == null)
        {
            error = "Ключ владельца не открылся.";
            return null;
        }

        LoadState();
        _policy.Deny.Remove(seat);
        if (!_policy.Allow.Contains(seat))
            _policy.Allow.Add(seat);
        if (!_policy.Allow.Contains(OwnerSeat))
            _policy.Allow.Insert(0, OwnerSeat);
        _policy.Epoch++;
        if (!SavePolicy(key))
        {
            error = "Не удалось записать политику.";
            return null;
        }

        string ticket = SignTicket(key, seat, _policy.Epoch);
        PublishSoon();
        return ticket;
    }

    public static bool Revoke(string seatRaw, out string error)
    {
        error = "";
        if (!CanManage)
        {
            error = "Ключ владельца на этом компьютере не найден.";
            return false;
        }

        string seat = Compact(seatRaw);
        if (!LooksSeat(seat) || string.Equals(seat, OwnerSeat, StringComparison.Ordinal) || string.Equals(seat, Seat(), StringComparison.Ordinal))
        {
            error = LooksSeat(seat)
                ? "Компьютер владельца снять нельзя."
                : "ID должен быть из 32 знаков.";
            return false;
        }

        using var key = LoadOwnerKey();
        if (key == null)
        {
            error = "Ключ владельца не открылся.";
            return false;
        }

        LoadState();
        _policy.Allow.RemoveAll(x => string.Equals(x, seat, StringComparison.Ordinal));
        if (!_policy.Deny.Contains(seat))
            _policy.Deny.Add(seat);
        _policy.Epoch++;
        if (!SavePolicy(key))
        {
            error = "Не удалось записать политику.";
            return false;
        }

        PublishSoon();
        return true;
    }

    public static IReadOnlyList<string> KnownSeats()
    {
        LoadState();
        var list = new List<string> { Seat() };
        foreach (string seat in _policy.Allow)
        {
            if (!list.Contains(seat))
                list.Add(seat);
        }

        return list;
    }

    public static string ExportPolicy()
    {
        LoadState();
        return _policy.Raw;
    }

    public static bool AcceptPolicy(string raw)
    {
        if (!TryParsePolicy(raw, out var next))
            return false;
        LoadState();
        lock (Gate)
        {
            if (next.Epoch < _policy.Epoch)
                return false;
            if (next.Epoch == _policy.Epoch && _policy.Raw.Length > 0
                && !string.Equals(next.Raw, _policy.Raw, StringComparison.Ordinal))
                return false;
            _policy = next;
        }

        SaveState();
        NoteLost();
        return true;
    }

    public static void SelfCheck()
    {
        if (!LooksSeat(OwnerSeat) || Compact("9b23 3fbb 82eb 6b9a 8480 916e cc2a 41a0") != OwnerSeat)
            throw new InvalidOperationException("seat id");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string ticket = SignTicket(key, OwnerSeat, 3);
        if (!VerifyTicket(key, OwnerSeat, ticket, 0))
            throw new InvalidOperationException("ticket");
        if (VerifyTicket(key, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", ticket, 0))
            throw new InvalidOperationException("чужой seat");
        if (TryParsePolicy("zwmenu.policy.v1\n2\n" + OwnerSeat + "\n\nbad", out _))
            throw new InvalidOperationException("policy");
        if (TicketOk(OwnerSeat, ticket, 0))
            throw new InvalidOperationException("чужая подпись");
        if (TryParsePolicy("zwmenu.policy.v1\n2\n" + OwnerSeat + "\n" + OwnerSeat + "\nxx", out _))
            throw new InvalidOperationException("подпись политики");
        string fw = ReadFirmwareUuid();
        string wmi = ReadWmiUuid();
        if (fw.Length == 0 && wmi.Length == 0)
            throw new InvalidOperationException("uuid");
        if (fw.Length > 0 && wmi.Length > 0 && !string.Equals(fw, wmi, StringComparison.Ordinal))
            throw new InvalidOperationException("uuid mismatch");
        if (Seat().Length != 32)
            throw new InvalidOperationException("seat empty");
        if (LegacySeat().Length != 32)
            throw new InvalidOperationException("legacy seat");
    }

    static bool DeniedHere()
    {
        string seat = Seat();
        string legacy = LegacySeat();
        return _policy.Deny.Contains(seat) || (legacy.Length == 32 && _policy.Deny.Contains(legacy));
    }

    static bool ListedHere()
    {
        string seat = Seat();
        string legacy = LegacySeat();
        return _policy.Allow.Contains(seat) || (legacy.Length == 32 && _policy.Allow.Contains(legacy));
    }

    static bool TicketFits(string? ticket)
    {
        if (TicketOk(Seat(), ticket, 0))
            return true;
        string legacy = LegacySeat();
        return legacy.Length == 32 && TicketOk(legacy, ticket, 0);
    }

    static void FailTry(long now)
    {
        _tries++;
        if (_tries >= 8)
        {
            _lockUntil = now + 60_000;
            _tries = 0;
        }
    }

    static void NoteLost()
    {
        if (!_loaded || Allowed())
            return;
        try { AccessLost?.Invoke(); } catch { /* окно само закроется на следующей проверке */ }
    }

    static bool TicketOk(string seat, string? ticket, int minEpoch)
    {
        if (string.IsNullOrWhiteSpace(ticket) || !LooksSeat(seat))
            return false;
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(PubBlob, out _);
            return VerifyTicket(key, seat, ticket.Trim(), minEpoch);
        }
        catch
        {
            return false;
        }
    }

    static string SignTicket(ECDsa key, string seat, int epoch)
    {
        byte[] sig = key.SignData(TicketPayload(seat, epoch), HashAlgorithmName.SHA256);
        return "ZW2" + seat + epoch.ToString("x8") + B64(sig);
    }

    static bool VerifyTicket(ECDsa key, string seat, string ticket, int minEpoch)
    {
        if (ticket.Length < 50 || !ticket.StartsWith("ZW2", StringComparison.Ordinal))
            return false;
        string got = ticket[3..35];
        if (!string.Equals(got, seat, StringComparison.Ordinal))
            return false;
        if (!int.TryParse(ticket[35..43], System.Globalization.NumberStyles.HexNumber, null, out int epoch))
            return false;
        if (epoch < minEpoch || epoch < 1)
            return false;
        try
        {
            return key.VerifyData(TicketPayload(seat, epoch), UnB64(ticket[43..]), HashAlgorithmName.SHA256);
        }
        catch
        {
            return false;
        }
    }

    static byte[] TicketPayload(string seat, int epoch) =>
        Encoding.UTF8.GetBytes("zwmenu.ticket.v2|" + seat + "|" + epoch);

    static string BuildPolicy(ECDsa key, int epoch, IEnumerable<string> allow, IEnumerable<string> deny)
    {
        string body = "zwmenu.policy.v1\n" + epoch + "\n" + string.Join(",", allow) + "\n" + string.Join(",", deny);
        return body + "\n" + B64(key.SignData(Encoding.UTF8.GetBytes(body), HashAlgorithmName.SHA256));
    }

    static bool TryParsePolicy(string raw, out Policy policy)
    {
        policy = new Policy();
        try
        {
            string text = (raw ?? "").Replace("\r\n", "\n").Trim();
            if (text.Length is < 20 or > 60_000)
                return false;
            string[] lines = text.Split('\n');
            if (lines.Length != 5 || lines[0] != "zwmenu.policy.v1")
                return false;
            if (!int.TryParse(lines[1], out int epoch) || epoch < 1)
                return false;
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(PubBlob, out _);
            string body = lines[0] + "\n" + lines[1] + "\n" + lines[2] + "\n" + lines[3];
            if (!key.VerifyData(Encoding.UTF8.GetBytes(body), UnB64(lines[4]), HashAlgorithmName.SHA256))
                return false;
            policy.Epoch = epoch;
            policy.Raw = text;
            FillSeats(lines[2], policy.Allow);
            FillSeats(lines[3], policy.Deny);
            var denied = policy.Deny;
            policy.Allow.RemoveAll(seat => denied.Contains(seat));
            return true;
        }
        catch
        {
            return false;
        }
    }

    static void FillSeats(string csv, List<string> into)
    {
        foreach (string part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string seat = Compact(part);
            if (LooksSeat(seat) && !into.Contains(seat))
                into.Add(seat);
        }
    }

    static bool SavePolicy(ECDsa key)
    {
        try
        {
            _policy.Raw = BuildPolicy(key, _policy.Epoch, _policy.Allow, _policy.Deny);
            SaveState();
            return true;
        }
        catch
        {
            return false;
        }
    }

    static void LoadState()
    {
        lock (Gate)
        {
            if (_loaded)
                return;
            _loaded = true;
            try
            {
                string path = StatePath();
                if (!File.Exists(path))
                    return;
                byte[] plain = Dpapi.Unprotect(File.ReadAllBytes(path), StateEntropy);
                string text = Encoding.UTF8.GetString(plain);
                CryptographicOperations.ZeroMemory(plain);
                using var doc = JsonDocument.Parse(text);
                string policy = doc.RootElement.TryGetProperty("policy", out var p) ? p.GetString() ?? "" : "";
                string ticket = doc.RootElement.TryGetProperty("ticket", out var t) ? t.GetString() ?? "" : "";
                if (TryParsePolicy(policy, out var parsed))
                    _policy = parsed;
                _ticket = ticket;
            }
            catch
            {
                // битое состояние не открывает доступ
            }
        }
    }

    static void SaveState()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string json = JsonSerializer.Serialize(new { policy = _policy.Raw, ticket = _ticket });
            byte[] blob = Dpapi.Protect(Encoding.UTF8.GetBytes(json), StateEntropy);
            string path = StatePath();
            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, blob);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            // без записи доступ на этом запуске всё равно уже проверен
        }
    }

    static void PullPolicy()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, PresenceService.Root + "/seat-policy");
        req.Headers.TryAddWithoutValidation("X-Zwmenu-Key", PresenceService.Gate);
        using var res = Http.Send(req);
        if (!res.IsSuccessStatusCode)
            return;
        string raw = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        AcceptPolicy(raw);
    }

    static void PublishSoon()
    {
        string raw = _policy.Raw;
        if (raw.Length == 0)
            return;
        _ = Task.Run(() =>
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, PresenceService.Root + "/seat-policy");
                req.Headers.TryAddWithoutValidation("X-Zwmenu-Key", PresenceService.Gate);
                req.Content = new StringContent(raw, Encoding.UTF8, "text/plain");
                using var res = Http.Send(req);
            }
            catch
            {
                // второй ПК получит политику при следующей связи или из сети позже
            }

            try { EdgeShareService.Shared.PushSeatPolicy(raw); } catch { /* связи может не быть */ }
        });
    }

    static ECDsa? LoadOwnerKey()
    {
        try
        {
            string path = OwnerPath();
            if (!File.Exists(path))
                return null;
            byte[] blob = File.ReadAllBytes(path);
            byte[] pkcs = Dpapi.Unprotect(blob, Entropy);
            var key = ECDsa.Create();
            key.ImportPkcs8PrivateKey(pkcs, out _);
            CryptographicOperations.ZeroMemory(pkcs);
            if (!KeyMatches(key))
            {
                key.Dispose();
                return null;
            }

            return key;
        }
        catch
        {
            return null;
        }
    }

    static bool KeyMatches(ECDsa key)
    {
        try
        {
            byte[] pub = key.ExportSubjectPublicKeyInfo();
            return pub.Length == PubBlob.Length && CryptographicOperations.FixedTimeEquals(pub, PubBlob);
        }
        catch
        {
            return false;
        }
    }

    internal static void InstallOwnerKey(byte[] pkcs8)
    {
        using var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(pkcs8, out _);
        if (!KeyMatches(key))
            throw new InvalidOperationException("owner key");
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(OwnerPath(), Dpapi.Protect(pkcs8, Entropy));
    }

    static string StatePath() => Path.Combine(Folder, "seat.state");
    static string OwnerPath() => Path.Combine(Folder, "seat.owner");

    public static string Compact(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";
        var sb = new StringBuilder(raw.Length);
        foreach (char ch in raw.Trim())
        {
            if (char.IsWhiteSpace(ch) || ch is ':' or '.')
                continue;
            sb.Append(char.ToLowerInvariant(ch));
        }

        return sb.ToString();
    }

    static string Squeeze(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";
        var sb = new StringBuilder(raw.Length);
        foreach (char ch in raw)
        {
            if (!char.IsWhiteSpace(ch))
                sb.Append(ch);
        }

        return sb.ToString();
    }

    static bool LooksSeat(string seat) =>
        seat.Length == 32 && seat.All(Uri.IsHexDigit);

    static string B64(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    static byte[] UnB64(string text)
    {
        string b64 = text.Trim().Replace('-', '+').Replace('_', '/');
        switch (b64.Length % 4)
        {
            case 2: b64 += "=="; break;
            case 3: b64 += "="; break;
        }

        return Convert.FromBase64String(b64);
    }

    static string ReadMachineGuid()
    {
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            string? guid = key?.GetValue("MachineGuid") as string;
            if (!string.IsNullOrWhiteSpace(guid))
                return guid.Trim().ToLowerInvariant();
        }
        catch
        {
            // ниже ещё одна попытка
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            string? guid = key?.GetValue("MachineGuid") as string;
            return string.IsNullOrWhiteSpace(guid) ? "" : guid.Trim().ToLowerInvariant();
        }
        catch
        {
            return "";
        }
    }

    static string ReadSmbiosUuid()
    {
        string firmware = ReadFirmwareUuid();
        if (firmware.Length > 0)
            return firmware;
        try
        {
            return Task.Run(ReadWmiUuid).GetAwaiter().GetResult();
        }
        catch
        {
            return "";
        }
    }

    static string ReadFirmwareUuid()
    {
        try
        {
            uint need = GetSystemFirmwareTable(0x52534D42, 0, null, 0);
            if (need < 32 || need > 1024 * 1024)
                return "";
            var buf = new byte[need];
            uint got = GetSystemFirmwareTable(0x52534D42, 0, buf, need);
            if (got < 32 || got > buf.Length)
                return "";
            int i = 8;
            int end = (int)got;
            while (i + 4 <= end)
            {
                int type = buf[i];
                int len = buf[i + 1];
                if (len < 4 || i + len > end)
                    break;
                if (type == 1 && len >= 0x19)
                    return FormatUuid(buf.AsSpan(i + 8, 16));
                i += len;
                while (i + 1 < end && !(buf[i] == 0 && buf[i + 1] == 0))
                    i++;
                i += 2;
            }
        }
        catch
        {
            // без таблицы остаётся WMI
        }

        return "";
    }

    static string FormatUuid(ReadOnlySpan<byte> raw)
    {
        if (raw.Length != 16)
            return "";
        bool zero = true;
        bool ones = true;
        foreach (byte b in raw)
        {
            if (b != 0) zero = false;
            if (b != 0xFF) ones = false;
        }

        if (zero || ones)
            return "";
        return string.Create(36, raw.ToArray(), static (dst, u) =>
        {
            Hex(dst, 0, u[3]);
            Hex(dst, 2, u[2]);
            Hex(dst, 4, u[1]);
            Hex(dst, 6, u[0]);
            dst[8] = '-';
            Hex(dst, 9, u[5]);
            Hex(dst, 11, u[4]);
            dst[13] = '-';
            Hex(dst, 14, u[7]);
            Hex(dst, 16, u[6]);
            dst[18] = '-';
            Hex(dst, 19, u[8]);
            Hex(dst, 21, u[9]);
            dst[23] = '-';
            Hex(dst, 24, u[10]);
            Hex(dst, 26, u[11]);
            Hex(dst, 28, u[12]);
            Hex(dst, 30, u[13]);
            Hex(dst, 32, u[14]);
            Hex(dst, 34, u[15]);
        }).ToLowerInvariant();
    }

    static void Hex(Span<char> dst, int at, byte value)
    {
        const string map = "0123456789abcdef";
        dst[at] = map[value >> 4];
        dst[at + 1] = map[value & 15];
    }

    static string ReadWmiUuid()
    {
        try
        {
            using var search = new System.Management.ManagementObjectSearcher("SELECT UUID FROM Win32_ComputerSystemProduct");
            foreach (System.Management.ManagementObject item in search.Get())
            {
                string? uuid = item["UUID"]?.ToString();
                if (!string.IsNullOrWhiteSpace(uuid)
                    && !uuid.Equals("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF", StringComparison.OrdinalIgnoreCase)
                    && !uuid.Equals("00000000-0000-0000-0000-000000000000", StringComparison.OrdinalIgnoreCase))
                    return uuid.Trim().ToLowerInvariant();
            }
        }
        catch
        {
            // без SMBIOS ID не собирается
        }

        return "";
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint GetSystemFirmwareTable(uint firmwareTableProviderSignature, uint firmwareTableId, byte[]? firmwareTableBuffer, uint bufferSize);

    sealed class Policy
    {
        public int Epoch;
        public string Raw = "";
        public List<string> Allow = new();
        public List<string> Deny = new();
    }
}

static class Dpapi
{
    public static byte[] Protect(byte[] data, byte[] entropy) => Crypt(data, entropy, true);

    public static byte[] Unprotect(byte[] data, byte[] entropy) => Crypt(data, entropy, false);

    static byte[] Crypt(byte[] data, byte[] entropy, bool protect)
    {
        var din = new DATA_BLOB();
        var dent = new DATA_BLOB();
        var dout = new DATA_BLOB();
        try
        {
            din.cbData = data.Length;
            din.pbData = Marshal.AllocHGlobal(data.Length);
            Marshal.Copy(data, 0, din.pbData, data.Length);
            dent.cbData = entropy.Length;
            dent.pbData = Marshal.AllocHGlobal(entropy.Length);
            Marshal.Copy(entropy, 0, dent.pbData, entropy.Length);
            bool ok = protect
                ? CryptProtectData(ref din, null, ref dent, IntPtr.Zero, IntPtr.Zero, 0, ref dout)
                : CryptUnprotectData(ref din, IntPtr.Zero, ref dent, IntPtr.Zero, IntPtr.Zero, 0, ref dout);
            if (!ok)
                throw new InvalidOperationException("dpapi");
            var result = new byte[dout.cbData];
            Marshal.Copy(dout.pbData, result, 0, dout.cbData);
            return result;
        }
        finally
        {
            if (din.pbData != IntPtr.Zero)
                Marshal.FreeHGlobal(din.pbData);
            if (dent.pbData != IntPtr.Zero)
                Marshal.FreeHGlobal(dent.pbData);
            if (dout.pbData != IntPtr.Zero)
                LocalFree(dout.pbData);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string? szDataDescr, ref DATA_BLOB pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, ref DATA_BLOB pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr hMem);
}
