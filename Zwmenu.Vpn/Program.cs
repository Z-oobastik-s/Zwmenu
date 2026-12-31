using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Zwmenu.Vpn;

static class Program
{
    const string AdapterName = "Zwmenu";
    const string TunIp = "198.18.0.1";
    static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zwmenu");
    static readonly string StatusPath = Path.Combine(Dir, "vpn-status.json");
    static readonly string StopPath = Path.Combine(Dir, "vpn-stop.flag");
    static readonly string DirtyPath = Path.Combine(Dir, "vpn-dirty.flag");
    static readonly string BackupPath = Path.Combine(Dir, "vpn-backup.json");
    static readonly string SettingsPath = Path.Combine(Dir, "proxy.json");
    static readonly List<string> Added = [];
    static Process? _tun;
    static UdpClient? _dns;
    static Settings _live = new();
    static string _livePassword = "";

    [STAThread]
    static int Main(string[] args)
    {
        Directory.CreateDirectory(Dir);
        WriteStatus("wait", "Поднимаю туннель.");
        bool off = args.Any(a => string.Equals(a, "--off", StringComparison.OrdinalIgnoreCase)
            || string.Equals(a, "--repair", StringComparison.OrdinalIgnoreCase));
        if (off)
        {
            Cleanup();
            WriteStatus("off", "Прокси выключен. Компьютер снова ходит напрямую.");
            return 0;
        }

        int watch = 0;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--watch", StringComparison.OrdinalIgnoreCase))
                int.TryParse(args[i + 1], out watch);
        }

        try
        {
            return RunOn(watch);
        }
        catch (Exception ex)
        {
            try { Cleanup(); } catch { /* сеть всё равно надо вернуть */ }
            WriteStatus("error", "Не удалось включить прокси: " + Short(ex));
            return 1;
        }
    }

    static int RunOn(int watch)
    {
        if (File.Exists(DirtyPath))
            Cleanup();

        try { File.Delete(StopPath); } catch { /* старый стоп не должен сразу гасить новый запуск */ }

        var settings = LoadSettings();
        if (settings.Host.Length == 0)
            throw new InvalidOperationException("нет адреса прокси");

        string password = Unprotect(settings.Secret);
        _live = settings;
        _livePassword = password;
        IPAddress proxyIp = ResolveV4(settings.Host);
        var uplink = FindUplink() ?? throw new InvalidOperationException("не найден обычный выход в сеть");

        File.WriteAllText(DirtyPath, "1");
        WriteStatus("wait", "Поднимаю туннель.");

        string engine = FindEngine();
        string url = BuildUrl(settings.Host, settings.Port, settings.User, password);
        var start = new ProcessStartInfo
        {
            FileName = engine,
            WorkingDirectory = Path.GetDirectoryName(engine) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("--device");
        start.ArgumentList.Add("tun://" + AdapterName);
        start.ArgumentList.Add("--proxy");
        start.ArgumentList.Add(url);
        start.ArgumentList.Add("--interface");
        start.ArgumentList.Add(uplink.Name);
        start.ArgumentList.Add("--tcp-auto-tuning");
        start.ArgumentList.Add("--loglevel");
        start.ArgumentList.Add("warn");
        start.ArgumentList.Add("--udp-timeout");
        start.ArgumentList.Add("2m");
        start.ArgumentList.Add("--mtu");
        start.ArgumentList.Add("1400");

        _tun = Process.Start(start) ?? throw new InvalidOperationException("не запустился tun2socks");
        string logPath = Path.Combine(Dir, "vpn-tun.log");
        try { File.WriteAllText(logPath, ""); } catch { /* журнал необязателен */ }
        _tun.OutputDataReceived += (_, e) => AppendLog(logPath, e.Data);
        _tun.ErrorDataReceived += (_, e) => AppendLog(logPath, e.Data);
        _tun.BeginOutputReadLine();
        _tun.BeginErrorReadLine();

        NetworkInterface tun = WaitAdapter() ?? throw new InvalidOperationException("адаптер туннеля не появился");
        string tunName = tun.Name;
        Run("netsh", "interface ipv4 set address name=\"" + tunName + "\" source=static addr=" + TunIp + " mask=255.255.255.252");
        Run("netsh", "interface ipv4 set interface \"" + tunName + "\" metric=1");
        WaitTunAddress();
        bool dnsRelay = StartDns();
        Run("netsh", "interface ipv4 set dnsservers name=\"" + tunName + "\" static address=" + (dnsRelay ? TunIp : "1.1.1.1") + " register=none validate=no");
        DisableNetbios(tunName);
        HoldIpv6(uplink.Name);

        if (!IPAddress.IsLoopback(proxyIp) && !IsPrivate(proxyIp))
            AddRoute(proxyIp.ToString(), "255.255.255.255", uplink.Gateway, uplink.Index);
        AddRoute("10.0.0.0", "255.0.0.0", uplink.Gateway, uplink.Index);
        AddRoute("172.16.0.0", "255.240.0.0", uplink.Gateway, uplink.Index);
        AddRoute("192.168.0.0", "255.255.0.0", uplink.Gateway, uplink.Index);
        AddRoute("169.254.0.0", "255.255.0.0", uplink.Gateway, uplink.Index);
        AddRoute("224.0.0.0", "240.0.0.0", uplink.Gateway, uplink.Index);

        tun = WaitAdapter() ?? tun;
        int tunIndex = tun.GetIPProperties().GetIPv4Properties().Index;
        AddRoute("0.0.0.0", "128.0.0.0", TunIp, tunIndex);
        AddRoute("128.0.0.0", "128.0.0.0", TunIp, tunIndex);
        TryIpv6(tun.Name);
        SaveBackup();

        WriteStatus("on", "Прокси включён на весь компьютер.");

        while (true)
        {
            if (File.Exists(StopPath))
                break;
            if (_tun.HasExited)
            {
                Cleanup();
                WriteStatus("error", "Туннель остановился. Сеть вернул напрямую.");
                return 1;
            }

            if (watch > 0 && !ParentAlive(watch))
                break;
            Thread.Sleep(400);
        }

        Cleanup();
        WriteStatus("off", "Прокси выключен. Компьютер снова ходит напрямую.");
        return 0;
    }

    static void Cleanup()
    {
        StopDns();
        try
        {
            foreach (var proc in Process.GetProcessesByName("tun2socks"))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* уже закрыт */ }
            }
        }
        catch { /* список процессов недоступен */ }

        try
        {
            if (_tun is { HasExited: false })
                _tun.Kill(entireProcessTree: true);
        }
        catch { /* процесс уже закрыт */ }

        LoadBackup();
        foreach (string line in Added.ToArray())
        {
            if (line.Contains("::", StringComparison.Ordinal))
                Run("netsh", "interface ipv6 delete route " + line + " \"" + AdapterName + "\"");
            else
                Run("route", "DELETE " + line);
        }

        try { File.Delete(BackupPath); } catch { /* файла могло не быть */ }
        try { File.Delete(DirtyPath); } catch { /* файла могло не быть */ }
        try { File.Delete(StopPath); } catch { /* файла могло не быть */ }
        ReleaseIpv6();
        RepairLoopback();
        Added.Clear();
    }

    static void RepairLoopback()
    {
        try
        {
            using var tcp = new TcpClient();
            var wait = tcp.BeginConnect(IPAddress.Loopback, 9, null, null);
            if (wait.AsyncWaitHandle.WaitOne(800))
            {
                try { tcp.EndConnect(wait); } catch { /* отказ порта значит петля жива */ }
                return;
            }
        }
        catch
        {
            // петля не ответила, ниже вернём адрес
        }

        Run("netsh", "interface ipv4 delete address 1 127.0.0.1");
        Run("netsh", "interface ipv4 add address 1 127.0.0.1 255.0.0.0");
    }

    static void AddRoute(string dest, string mask, string gateway, int ifIndex)
    {
        string key = dest + " MASK " + mask;
        int code = Run("route", "ADD " + dest + " MASK " + mask + " " + gateway + " METRIC 1 IF " + ifIndex);
        AppendLog(Path.Combine(Dir, "vpn-tun.log"), "route add " + dest + " code " + code);
        if (code == 0 && !Added.Contains(key))
            Added.Add(key);
    }

    static void TryIpv6(string tunName)
    {
        try
        {
            if (Run("netsh", "interface ipv6 add route ::/1 \"" + tunName + "\" metric=1") == 0)
                Added.Add("::/1");
            if (Run("netsh", "interface ipv6 add route 8000::/1 \"" + tunName + "\" metric=1") == 0)
                Added.Add("8000::/1");
        }
        catch
        {
            // Если IPv6 на адаптере нет, оставляем только IPv4.
        }
    }

    static void SaveBackup()
    {
        File.WriteAllText(BackupPath, JsonSerializer.Serialize(Added));
    }

    static void LoadBackup()
    {
        try
        {
            if (!File.Exists(BackupPath))
                return;
            var list = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(BackupPath));
            if (list == null)
                return;
            foreach (string item in list)
            {
                if (!Added.Contains(item))
                    Added.Add(item);
            }
        }
        catch
        {
            // без копии удалим то, что помним
        }
    }

    static NetworkInterface? WaitAdapter()
    {
        for (int i = 0; i < 40; i++)
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.Name.Equals(AdapterName, StringComparison.OrdinalIgnoreCase)
                    || nic.Description.Contains("Wintun", StringComparison.OrdinalIgnoreCase)
                    || nic.Name.Contains("Zwmenu", StringComparison.OrdinalIgnoreCase))
                    return nic;
            }

            if (_tun is { HasExited: true })
                return null;
            Thread.Sleep(250);
        }

        return null;
    }

    static Uplink? FindUplink()
    {
        uint dest = BitConverter.ToUInt32(IPAddress.Parse("1.1.1.1").GetAddressBytes(), 0);
        if (GetBestInterface(dest, out uint index) != 0)
            index = 0;

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
                continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;
            var ipv4 = nic.GetIPProperties().GetIPv4Properties();
            if (ipv4 == null)
                continue;
            if (index != 0 && ipv4.Index != index)
                continue;
            var gate = nic.GetIPProperties().GatewayAddresses
                .Select(g => g.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
            if (gate == null)
                continue;
            return new Uplink(nic.Name, gate.ToString(), ipv4.Index);
        }

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            var ipv4 = nic.GetIPProperties().GetIPv4Properties();
            var gate = nic.GetIPProperties().GatewayAddresses
                .Select(g => g.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (ipv4 == null || gate == null)
                continue;
            return new Uplink(nic.Name, gate.ToString(), ipv4.Index);
        }

        return null;
    }

    static readonly string Ipv6Path = Path.Combine(Dir, "vpn-ipv6.txt");

    static void HoldIpv6(string uplinkName)
    {
        try
        {
            File.WriteAllText(Ipv6Path, uplinkName);
            Run("powershell", "-NoProfile -Command \"Disable-NetAdapterBinding -Name '" + uplinkName.Replace("'", "''") + "' -ComponentID ms_tcpip6 -ErrorAction SilentlyContinue\"");
        }
        catch
        {
            // Без отключения IPv6 часть программ может обойти туннель.
        }
    }

    static void ReleaseIpv6()
    {
        try
        {
            if (!File.Exists(Ipv6Path))
                return;
            string name = File.ReadAllText(Ipv6Path).Trim();
            if (name.Length > 0)
                Run("powershell", "-NoProfile -Command \"Enable-NetAdapterBinding -Name '" + name.Replace("'", "''") + "' -ComponentID ms_tcpip6 -ErrorAction SilentlyContinue\"");
            File.Delete(Ipv6Path);
        }
        catch
        {
            // Следующий запуск попробует вернуть IPv6.
        }
    }

    static void DisableNetbios(string tunName)
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!nic.Name.Equals(tunName, StringComparison.OrdinalIgnoreCase))
                    continue;
                string id = nic.Id;
                Run("powershell", "-NoProfile -Command \"Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Services\\NetBT\\Parameters\\Interfaces\\Tcpip_" + id + "' -Name NetbiosOptions -Value 2\"");
            }
        }
        catch
        {
            // NetBIOS на туннеле только шумит, без него тоже можно жить.
        }
    }

    static bool IsPrivate(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
            return true;
        byte[] b = address.GetAddressBytes();
        if (b.Length != 4)
            return true;
        if (b[0] == 10 || b[0] == 127 || b[0] == 0)
            return true;
        if (b[0] == 192 && b[1] == 168)
            return true;
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            return true;
        if (b[0] == 169 && b[1] == 254)
            return true;
        return b[0] >= 224;
    }

    static IPAddress ResolveV4(string host)
    {
        if (IPAddress.TryParse(host, out var parsed) && parsed.AddressFamily == AddressFamily.InterNetwork)
            return parsed;
        return Dns.GetHostAddresses(host).First(a => a.AddressFamily == AddressFamily.InterNetwork);
    }

    static string BuildUrl(string host, int port, string user, string password)
    {
        string name = host.Contains(':') && !host.StartsWith('[') ? "[" + host + "]" : host;
        if (string.IsNullOrEmpty(user))
            return "socks5://" + name + ":" + port;
        return "socks5://" + Uri.EscapeDataString(user) + ":" + Uri.EscapeDataString(password) + "@" + name + ":" + port;
    }

    static string FindEngine()
    {
        string[] roots =
        [
            Path.Combine(AppContext.BaseDirectory, "Vpn"),
            AppContext.BaseDirectory
        ];
        foreach (string root in roots)
        {
            string path = Path.Combine(root, "tun2socks.exe");
            if (File.Exists(path) && File.Exists(Path.Combine(root, "wintun.dll")))
                return path;
        }

        throw new FileNotFoundException("нет tun2socks.exe или wintun.dll");
    }

    static Settings LoadSettings()
    {
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath), new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? new Settings();
        settings.Host = (settings.Host ?? "").Trim();
        settings.User ??= "";
        settings.Secret ??= "";
        if (settings.Port <= 0)
            settings.Port = 1080;
        return settings;
    }

    static string Unprotect(string secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
            return "";
        byte[] data = ProtectedData.Unprotect(Convert.FromBase64String(secret), null, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(data);
    }

    static bool ParentAlive(int pid)
    {
        try
        {
            var proc = Process.GetProcessById(pid);
            return !proc.HasExited;
        }
        catch
        {
            return false;
        }
    }

    static int Run(string file, string args)
    {
        var start = new ProcessStartInfo
        {
            FileName = file,
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var proc = Process.Start(start) ?? throw new InvalidOperationException(file);
        int wait = file.Equals("powershell", StringComparison.OrdinalIgnoreCase) ? 30000 : 8000;
        if (!proc.WaitForExit(wait))
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* команда могла уже закончиться */ }
            return 1;
        }

        return proc.ExitCode;
    }

    static void WaitTunAddress()
    {
        var want = IPAddress.Parse(TunIp);
        for (int i = 0; i < 40; i++)
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!nic.Name.Equals(AdapterName, StringComparison.OrdinalIgnoreCase)
                    && !nic.Name.Contains("Zwmenu", StringComparison.OrdinalIgnoreCase)
                    && !nic.Description.Contains("Wintun", StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (var addr in nic.GetIPProperties().UnicastAddresses)
                {
                    if (want.Equals(addr.Address))
                        return;
                }
            }

            Thread.Sleep(150);
        }
    }

    static bool StartDns()
    {
        Exception? last = null;
        for (int i = 0; i < 20; i++)
        {
            try
            {
                StopDns();
                _dns = new UdpClient(new IPEndPoint(IPAddress.Parse(TunIp), 53));
                var thread = new Thread(DnsLoop) { IsBackground = true, Name = "ZwmenuDns" };
                thread.Start();
                return true;
            }
            catch (Exception ex)
            {
                last = ex;
                StopDns();
                Thread.Sleep(150);
            }
        }

        if (last != null)
            AppendLog(Path.Combine(Dir, "vpn-tun.log"), "dns relay off: " + Short(last));
        return false;
    }

    static void StopDns()
    {
        try { _dns?.Close(); } catch { /* сокет уже закрыт */ }
        _dns = null;
    }

    static void DnsLoop()
    {
        UdpClient? sock = _dns;
        if (sock == null)
            return;
        while (ReferenceEquals(_dns, sock))
        {
            try
            {
                IPEndPoint remote = new(IPAddress.Any, 0);
                byte[] query = sock.Receive(ref remote);
                byte[]? answer = EmptyAaaa(query) ?? ForwardDns(query);
                if (answer != null && answer.Length > 0)
                    sock.Send(answer, answer.Length, remote);
            }
            catch
            {
                if (!ReferenceEquals(_dns, sock))
                    return;
            }
        }
    }

    static byte[]? EmptyAaaa(byte[] query)
    {
        if (query.Length < 16)
            return null;
        int i = 12;
        while (i < query.Length)
        {
            int len = query[i];
            if (len == 0)
            {
                i++;
                break;
            }

            if ((len & 0xC0) != 0 || i + 1 + len > query.Length)
                return null;
            i += 1 + len;
        }

        if (i + 4 > query.Length)
            return null;
        int type = (query[i] << 8) | query[i + 1];
        if (type != 28)
            return null;
        byte[] answer = (byte[])query.Clone();
        answer[2] = (byte)(answer[2] | 0x80);
        answer[3] = (byte)((answer[3] | 0x80) & 0xF0);
        answer[6] = 0;
        answer[7] = 0;
        answer[8] = 0;
        answer[9] = 0;
        answer[10] = 0;
        answer[11] = 0;
        return answer;
    }

    static byte[]? ForwardDns(byte[] query)
    {
        try
        {
            using var tcp = new TcpClient();
            tcp.ReceiveTimeout = 4000;
            tcp.SendTimeout = 4000;
            tcp.Connect(_live.Host, _live.Port);
            using NetworkStream stream = tcp.GetStream();
            SocksHello(stream, _live.User, _livePassword);
            SocksConnect(stream, IPAddress.Parse("1.1.1.1"), 53);
            stream.WriteByte((byte)(query.Length >> 8));
            stream.WriteByte((byte)(query.Length & 255));
            stream.Write(query, 0, query.Length);
            int hi = stream.ReadByte();
            int lo = stream.ReadByte();
            if (hi < 0 || lo < 0)
                return null;
            int size = (hi << 8) | lo;
            if (size <= 0 || size > 4096)
                return null;
            byte[] answer = new byte[size];
            int read = 0;
            while (read < size)
            {
                int n = stream.Read(answer, read, size - read);
                if (n == 0)
                    return null;
                read += n;
            }

            return answer;
        }
        catch
        {
            return null;
        }
    }

    static void SocksHello(NetworkStream stream, string user, string password)
    {
        bool auth = user.Length > 0;
        stream.Write(auth ? [5, 2, 0, 2] : [5, 1, 0]);
        byte[] greet = ReadExact(stream, 2);
        if (greet[0] != 5)
            throw new IOException("не SOCKS5");
        if (greet[1] == 2)
        {
            byte[] name = Encoding.UTF8.GetBytes(user);
            byte[] pass = Encoding.UTF8.GetBytes(password);
            var packet = new byte[3 + name.Length + pass.Length];
            packet[0] = 1;
            packet[1] = (byte)name.Length;
            Buffer.BlockCopy(name, 0, packet, 2, name.Length);
            packet[2 + name.Length] = (byte)pass.Length;
            Buffer.BlockCopy(pass, 0, packet, 3 + name.Length, pass.Length);
            stream.Write(packet);
            if (ReadExact(stream, 2)[1] != 0)
                throw new IOException("логин не принят");
        }
        else if (greet[1] != 0)
        {
            throw new IOException("вход не принят");
        }
    }

    static void SocksConnect(NetworkStream stream, IPAddress dest, int port)
    {
        byte[] ip = dest.GetAddressBytes();
        var req = new byte[6 + ip.Length];
        req[0] = 5;
        req[1] = 1;
        req[3] = 1;
        Buffer.BlockCopy(ip, 0, req, 4, ip.Length);
        req[4 + ip.Length] = (byte)(port >> 8);
        req[5 + ip.Length] = (byte)(port & 255);
        stream.Write(req);
        byte[] head = ReadExact(stream, 4);
        if (head[1] != 0)
            throw new IOException("прокси отказал");
        int extra = head[3] switch
        {
            1 => 6,
            4 => 18,
            3 => ReadExact(stream, 1)[0] + 2,
            _ => throw new IOException("странный ответ")
        };
        if (head[3] != 3)
            ReadExact(stream, extra);
        else
            ReadExact(stream, extra - 1);
    }

    static byte[] ReadExact(NetworkStream stream, int count)
    {
        byte[] buffer = new byte[count];
        int read = 0;
        while (read < count)
        {
            int n = stream.Read(buffer, read, count - read);
            if (n == 0)
                throw new IOException("прокси закрыл соединение");
            read += n;
        }

        return buffer;
    }

    static void WriteStatus(string state, string message)
    {
        var payload = new Status { state = state, message = message, pid = Environment.ProcessId };
        File.WriteAllText(StatusPath, JsonSerializer.Serialize(payload));
    }

    static void AppendLog(string path, string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;
        try { File.AppendAllText(path, line + Environment.NewLine); } catch { /* журнал необязателен */ }
    }

    static string Short(Exception ex)
    {
        string text = ex.Message;
        return text.Length > 180 ? text[..180] : text;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    static extern int GetBestInterface(uint dwDestAddr, out uint pdwBestIfIndex);

    sealed class Settings
    {
        public string Host { get; set; } = "";
        public int Port { get; set; } = 1080;
        public string User { get; set; } = "";
        public string Secret { get; set; } = "";
    }

    sealed class Status
    {
        public string state { get; set; } = "";
        public string message { get; set; } = "";
        public int pid { get; set; }
    }

    sealed record Uplink(string Name, string Gateway, int Index);
}
