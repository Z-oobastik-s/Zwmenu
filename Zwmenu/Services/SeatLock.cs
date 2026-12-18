using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace Zwmenu.Services;

/// <summary>
/// Запуск только на разрешённых компьютерах.
/// ID берётся из MachineGuid Windows, не из файла, который можно скопировать.
/// Билет подписывается ключом владельца. Подделать билет без ключа нельзя.
/// </summary>
static class SeatLock
{
    const string PubB64 = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE/qu3DChrKmsrpuJNMEDRZ+YGkaBtUvyVV+1SDVyvmp9asxKvvuh/rO40jN0mG4MRPz+4cq72MT1uAY2rZKTumQ==";
    const string OwnerSeat = "6bb9a08e31c5f625cc544f62b75895cc";
    static readonly byte[] Entropy = "zwmenu.seat.owner.v1"u8.ToArray();
    static readonly byte[] TicketPrefix = "zwmenu.ticket.v1|"u8.ToArray();

    static string? _seat;
    static int _tries;
    static long _lockUntil;

    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zwmenu");

    public static string Seat()
    {
        if (_seat != null)
            return _seat;
        string guid = ReadMachineGuid();
        if (guid.Length == 0)
        {
            _seat = "";
            return _seat;
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes("zwmenu.seat.v1|" + guid));
        _seat = Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant();
        return _seat;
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

    public static bool Allowed()
    {
        string seat = Seat();
        if (seat.Length != 32)
            return false;
        if (string.Equals(seat, OwnerSeat, StringComparison.Ordinal))
            return true;
        if (File.Exists(DenyPath()) && Denied(seat))
            return false;
        if (RosterHas(seat))
            return true;
        return TicketOk(seat, ReadTicket());
    }

    public static bool TryActivate(string raw, out string error)
    {
        error = "";
        long now = Environment.TickCount64;
        if (now < _lockUntil)
        {
            error = "Слишком много попыток. Подожди минуту.";
            return false;
        }

        string seat = Seat();
        string ticket = (raw ?? "").Trim();
        if (!TicketOk(seat, ticket))
        {
            _tries++;
            if (_tries >= 8)
            {
                _lockUntil = now + 60_000;
                _tries = 0;
            }

            error = "Ключ не подходит к этому компьютеру.";
            return false;
        }

        if (Denied(seat))
        {
            error = "Этот компьютер снят с доступа.";
            return false;
        }

        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(TicketPath(), ticket);
            _tries = 0;
            return true;
        }
        catch
        {
            error = "Не удалось сохранить ключ.";
            return false;
        }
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

        if (Denied(seat))
            Undeny(seat);

        using var key = LoadOwnerKey();
        if (key == null)
        {
            error = "Ключ владельца не открылся.";
            return null;
        }

        string ticket = SignTicket(key, seat);
        Remember(seat);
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
        if (!LooksSeat(seat))
        {
            error = "ID должен быть из 32 знаков.";
            return false;
        }

        if (string.Equals(seat, OwnerSeat, StringComparison.Ordinal))
        {
            error = "Компьютер владельца снять нельзя.";
            return false;
        }

        try
        {
            var deny = ReadList(DenyPath());
            if (!deny.Contains(seat))
                deny.Add(seat);
            WriteSignedList(DenyPath(), deny);
            var allow = ReadList(RosterPath());
            allow.RemoveAll(x => string.Equals(x, seat, StringComparison.Ordinal));
            WriteSignedList(RosterPath(), allow);
            return true;
        }
        catch
        {
            error = "Не удалось записать список.";
            return false;
        }
    }

    public static IReadOnlyList<string> KnownSeats()
    {
        var list = ReadList(RosterPath());
        if (!list.Contains(OwnerSeat))
            list.Insert(0, OwnerSeat);
        return list;
    }

    public static void SelfCheck()
    {
        if (!LooksSeat(OwnerSeat) || Compact("6bb9 a08e 31c5 f625 cc54 4f62 b758 95cc") != OwnerSeat)
            throw new InvalidOperationException("seat id");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string ticket = SignTicket(key, OwnerSeat);
        if (!VerifyTicket(key, OwnerSeat, ticket))
            throw new InvalidOperationException("ticket");
        if (VerifyTicket(key, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", ticket))
            throw new InvalidOperationException("чужой seat");
        if (TicketOk(OwnerSeat, ticket))
            throw new InvalidOperationException("чужая подпись");
        string pub = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        if (pub == PubB64)
            throw new InvalidOperationException("тестовый ключ совпал с боевым");
    }

    static bool TicketOk(string seat, string? ticket)
    {
        if (string.IsNullOrWhiteSpace(ticket) || !LooksSeat(seat))
            return false;
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PubB64), out _);
            return VerifyTicket(key, seat, ticket.Trim());
        }
        catch
        {
            return false;
        }
    }

    static string SignTicket(ECDsa key, string seat)
    {
        byte[] data = Payload(seat);
        byte[] sig = key.SignData(data, HashAlgorithmName.SHA256);
        return "ZW1" + seat + Convert.ToBase64String(sig).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    static bool VerifyTicket(ECDsa key, string seat, string ticket)
    {
        if (ticket.Length < 40 || !ticket.StartsWith("ZW1", StringComparison.Ordinal))
            return false;
        string got = ticket[3..35];
        if (!string.Equals(got, seat, StringComparison.Ordinal))
            return false;
        string b64 = ticket[35..].Replace('-', '+').Replace('_', '/');
        switch (b64.Length % 4)
        {
            case 2: b64 += "=="; break;
            case 3: b64 += "="; break;
        }

        try
        {
            byte[] sig = Convert.FromBase64String(b64);
            return key.VerifyData(Payload(seat), sig, HashAlgorithmName.SHA256);
        }
        catch
        {
            return false;
        }
    }

    static byte[] Payload(string seat)
    {
        byte[] id = Encoding.UTF8.GetBytes(seat);
        var data = new byte[TicketPrefix.Length + id.Length];
        Buffer.BlockCopy(TicketPrefix, 0, data, 0, TicketPrefix.Length);
        Buffer.BlockCopy(id, 0, data, TicketPrefix.Length, id.Length);
        return data;
    }

    static bool RosterHas(string seat)
    {
        var list = ReadList(RosterPath());
        return list.Exists(x => string.Equals(x, seat, StringComparison.Ordinal));
    }

    static bool Denied(string seat)
    {
        var list = ReadList(DenyPath());
        return list.Exists(x => string.Equals(x, seat, StringComparison.Ordinal));
    }

    static void Remember(string seat)
    {
        var list = ReadList(RosterPath());
        if (!list.Contains(seat))
            list.Add(seat);
        WriteSignedList(RosterPath(), list);
    }

    static void Undeny(string seat)
    {
        var deny = ReadList(DenyPath());
        deny.RemoveAll(x => string.Equals(x, seat, StringComparison.Ordinal));
        WriteSignedList(DenyPath(), deny);
    }

    static List<string> ReadList(string path)
    {
        var list = new List<string>();
        try
        {
            if (!File.Exists(path))
                return list;
            string[] lines = File.ReadAllLines(path);
            if (lines.Length < 2)
                return list;
            string body = lines[0];
            string sig = lines[1];
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PubB64), out _);
            if (!VerifyBlob(key, body, sig))
                return list;
            foreach (string part in body.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string seat = Compact(part);
                if (LooksSeat(seat) && !list.Contains(seat))
                    list.Add(seat);
            }
        }
        catch
        {
            return new List<string>();
        }

        return list;
    }

    static bool VerifyBlob(ECDsa key, string body, string sig)
    {
        try
        {
            string b64 = sig.Replace('-', '+').Replace('_', '/');
            switch (b64.Length % 4)
            {
                case 2: b64 += "=="; break;
                case 3: b64 += "="; break;
            }

            return key.VerifyData(Encoding.UTF8.GetBytes("zwmenu.list.v1|" + body), Convert.FromBase64String(b64), HashAlgorithmName.SHA256);
        }
        catch
        {
            return false;
        }
    }

    static void WriteSignedList(string path, List<string> seats)
    {
        using var key = LoadOwnerKey() ?? throw new InvalidOperationException("нет ключа");
        string body = string.Join(",", seats);
        byte[] sig = key.SignData(Encoding.UTF8.GetBytes("zwmenu.list.v1|" + body), HashAlgorithmName.SHA256);
        string line = Convert.ToBase64String(sig).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Directory.CreateDirectory(Folder);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, body + "\n" + line);
        File.Move(tmp, path, overwrite: true);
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
            return key;
        }
        catch
        {
            return null;
        }
    }

    public static void InstallOwnerKey(byte[] pkcs8)
    {
        Directory.CreateDirectory(Folder);
        byte[] blob = Dpapi.Protect(pkcs8, Entropy);
        File.WriteAllBytes(OwnerPath(), blob);
    }

    static string? ReadTicket()
    {
        try
        {
            string path = TicketPath();
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    static string TicketPath() => Path.Combine(Folder, "seat.ticket");
    static string OwnerPath() => Path.Combine(Folder, "seat.owner");
    static string RosterPath() => Path.Combine(Folder, "seat.allow");
    static string DenyPath() => Path.Combine(Folder, "seat.deny");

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

    static bool LooksSeat(string seat) =>
        seat.Length == 32 && seat.All(Uri.IsHexDigit);

    static string ReadMachineGuid()
    {
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            string? guid = key?.GetValue("MachineGuid") as string;
            return string.IsNullOrWhiteSpace(guid) ? "" : guid.Trim().ToLowerInvariant();
        }
        catch
        {
            return "";
        }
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
            din.pbData = System.Runtime.InteropServices.Marshal.AllocHGlobal(data.Length);
            System.Runtime.InteropServices.Marshal.Copy(data, 0, din.pbData, data.Length);
            dent.cbData = entropy.Length;
            dent.pbData = System.Runtime.InteropServices.Marshal.AllocHGlobal(entropy.Length);
            System.Runtime.InteropServices.Marshal.Copy(entropy, 0, dent.pbData, entropy.Length);
            bool ok = protect
                ? CryptProtectData(ref din, null, ref dent, IntPtr.Zero, IntPtr.Zero, 0, ref dout)
                : CryptUnprotectData(ref din, IntPtr.Zero, ref dent, IntPtr.Zero, IntPtr.Zero, 0, ref dout);
            if (!ok)
                throw new InvalidOperationException("dpapi");
            var result = new byte[dout.cbData];
            System.Runtime.InteropServices.Marshal.Copy(dout.pbData, result, 0, dout.cbData);
            return result;
        }
        finally
        {
            if (din.pbData != IntPtr.Zero)
                System.Runtime.InteropServices.Marshal.FreeHGlobal(din.pbData);
            if (dent.pbData != IntPtr.Zero)
                System.Runtime.InteropServices.Marshal.FreeHGlobal(dent.pbData);
            if (dout.pbData != IntPtr.Zero)
                System.Runtime.InteropServices.Marshal.FreeHGlobal(dout.pbData);
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [System.Runtime.InteropServices.DllImport("crypt32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string? szDataDescr, ref DATA_BLOB pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DATA_BLOB pDataOut);

    [System.Runtime.InteropServices.DllImport("crypt32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, ref DATA_BLOB pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DATA_BLOB pDataOut);
}
