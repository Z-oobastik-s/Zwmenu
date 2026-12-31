using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Zwmenu.Services;

/// <summary>Разбор строки продавца и проверка SOCKS5 без туннеля.</summary>
static class ProxySocks
{
    public sealed class Endpoint
    {
        public string Host { get; set; } = "";
        public int Port { get; set; } = 1080;
        public string User { get; set; } = "";
        public string Password { get; set; } = "";
    }

    public sealed class Probe
    {
        public bool Ok { get; init; }
        public bool Udp { get; init; }
        public string Message { get; init; } = "";
        public string? ExitIp { get; init; }
    }

    public static bool TryParse(string text, out Endpoint endpoint)
    {
        endpoint = new Endpoint();
        string raw = (text ?? "").Trim();
        if (raw.Length == 0)
            return false;

        if (raw.StartsWith("socks5://", StringComparison.OrdinalIgnoreCase)
            || raw.StartsWith("socks://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host))
                return false;
            endpoint.Host = uri.Host;
            endpoint.Port = uri.IsDefaultPort ? 1080 : uri.Port;
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                string[] pair = uri.UserInfo.Split(':', 2);
                endpoint.User = Uri.UnescapeDataString(pair[0]);
                if (pair.Length > 1)
                    endpoint.Password = Uri.UnescapeDataString(pair[1]);
            }
            return endpoint.Port is > 0 and < 65536;
        }

        string[] parts = raw.Split(':');
        if (parts.Length >= 2 && int.TryParse(parts[1], out int port) && port is > 0 and < 65536)
        {
            endpoint.Host = parts[0].Trim();
            endpoint.Port = port;
            if (parts.Length >= 3)
                endpoint.User = parts[2];
            if (parts.Length >= 4)
                endpoint.Password = string.Join(":", parts.Skip(3));
            return endpoint.Host.Length > 0;
        }

        return false;
    }

    public static string ProxyUrl(Endpoint endpoint)
    {
        string host = endpoint.Host.Contains(':') && !endpoint.Host.StartsWith('[')
            ? "[" + endpoint.Host + "]"
            : endpoint.Host;
        if (endpoint.User.Length == 0)
            return "socks5://" + host + ":" + endpoint.Port;
        return "socks5://"
            + Uri.EscapeDataString(endpoint.User) + ":"
            + Uri.EscapeDataString(endpoint.Password) + "@"
            + host + ":" + endpoint.Port;
    }

    public static bool IsPrivate(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
            return true;
        if (address.AddressFamily != AddressFamily.InterNetwork)
            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal;
        byte[] b = address.GetAddressBytes();
        if (b[0] == 10 || b[0] == 127 || b[0] == 0)
            return true;
        if (b[0] == 192 && b[1] == 168)
            return true;
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            return true;
        if (b[0] == 169 && b[1] == 254)
            return true;
        if (b[0] >= 224)
            return true;
        return false;
    }

    public static async Task<Probe> TestAsync(Endpoint endpoint, CancellationToken cancel)
    {
        try
        {
            using var tcp = new TcpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            await tcp.ConnectAsync(endpoint.Host, endpoint.Port, timeout.Token).ConfigureAwait(false);
            using NetworkStream stream = tcp.GetStream();
            await HandshakeAsync(stream, endpoint, timeout.Token).ConfigureAwait(false);
            await ConnectAsync(stream, IPAddress.Parse("1.1.1.1"), 443, timeout.Token).ConfigureAwait(false);

            string? ip = await TryExitIpAsync(endpoint, timeout.Token).ConfigureAwait(false);
            bool udp = await TryUdpAsync(endpoint, timeout.Token).ConfigureAwait(false);
            string note = udp
                ? "Прокси отвечает. UDP тоже есть, игры смогут идти через него."
                : "Прокси отвечает по TCP. UDP этот сервер не дал, часть игр может не пойти.";
            if (!string.IsNullOrWhiteSpace(ip))
                note += " Внешний адрес сейчас " + ip + ".";
            return new Probe { Ok = true, Udp = udp, Message = note, ExitIp = ip };
        }
        catch (Exception ex)
        {
            return new Probe { Ok = false, Message = "Прокси не ответил: " + Short(ex) };
        }
    }

    public static async Task HandshakeAsync(NetworkStream stream, Endpoint endpoint, CancellationToken cancel)
    {
        bool auth = endpoint.User.Length > 0;
        byte[] hello = auth ? [5, 2, 0, 2] : [5, 1, 0];
        await stream.WriteAsync(hello, cancel).ConfigureAwait(false);
        byte[] greet = await ReadExactAsync(stream, 2, cancel).ConfigureAwait(false);
        if (greet[0] != 5)
            throw new IOException("Это не SOCKS5.");
        if (greet[1] == 2)
        {
            byte[] user = Encoding.UTF8.GetBytes(endpoint.User);
            byte[] pass = Encoding.UTF8.GetBytes(endpoint.Password);
            if (user.Length is 0 or > 255 || pass.Length > 255)
                throw new IOException("Логин или пароль слишком длинные.");
            var packet = new byte[3 + user.Length + pass.Length];
            packet[0] = 1;
            packet[1] = (byte)user.Length;
            Buffer.BlockCopy(user, 0, packet, 2, user.Length);
            packet[2 + user.Length] = (byte)pass.Length;
            Buffer.BlockCopy(pass, 0, packet, 3 + user.Length, pass.Length);
            await stream.WriteAsync(packet, cancel).ConfigureAwait(false);
            byte[] reply = await ReadExactAsync(stream, 2, cancel).ConfigureAwait(false);
            if (reply[1] != 0)
                throw new IOException("Логин или пароль не подошли.");
        }
        else if (greet[1] != 0)
        {
            throw new IOException("Сервер не принял способ входа.");
        }
    }

    public static async Task ConnectAsync(NetworkStream stream, IPAddress dest, int port, CancellationToken cancel)
    {
        byte[] ip = dest.GetAddressBytes();
        var req = new byte[6 + ip.Length];
        req[0] = 5;
        req[1] = 1;
        req[2] = 0;
        req[3] = dest.AddressFamily == AddressFamily.InterNetwork ? (byte)1 : (byte)4;
        Buffer.BlockCopy(ip, 0, req, 4, ip.Length);
        req[4 + ip.Length] = (byte)(port >> 8);
        req[5 + ip.Length] = (byte)(port & 255);
        await stream.WriteAsync(req, cancel).ConfigureAwait(false);
        byte[] head = await ReadExactAsync(stream, 4, cancel).ConfigureAwait(false);
        if (head[1] != 0)
            throw new IOException("Прокси отказал в соединении.");
        int extra = head[3] switch
        {
            1 => 6,
            4 => 18,
            3 => (await ReadExactAsync(stream, 1, cancel).ConfigureAwait(false))[0] + 2,
            _ => throw new IOException("Странный ответ прокси.")
        };
        if (head[3] != 3)
            await ReadExactAsync(stream, extra, cancel).ConfigureAwait(false);
        else
            await ReadExactAsync(stream, extra - 1, cancel).ConfigureAwait(false);
    }

    static async Task<string?> TryExitIpAsync(Endpoint endpoint, CancellationToken cancel)
    {
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(endpoint.Host, endpoint.Port, cancel).ConfigureAwait(false);
            using NetworkStream stream = tcp.GetStream();
            await HandshakeAsync(stream, endpoint, cancel).ConfigureAwait(false);
            IPAddress[] addresses = await Dns.GetHostAddressesAsync("api.ipify.org", cancel).ConfigureAwait(false);
            IPAddress dest = addresses.First(a => a.AddressFamily == AddressFamily.InterNetwork);
            await ConnectAsync(stream, dest, 80, cancel).ConfigureAwait(false);
            byte[] request = Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: api.ipify.org\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(request, cancel).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
            string body = await reader.ReadToEndAsync(cancel).ConfigureAwait(false);
            int split = body.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            string text = (split >= 0 ? body[(split + 4)..] : body).Trim();
            return IPAddress.TryParse(text, out _) ? text : null;
        }
        catch
        {
            return null;
        }
    }

    static async Task<bool> TryUdpAsync(Endpoint endpoint, CancellationToken cancel)
    {
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(endpoint.Host, endpoint.Port, cancel).ConfigureAwait(false);
            using NetworkStream stream = tcp.GetStream();
            await HandshakeAsync(stream, endpoint, cancel).ConfigureAwait(false);
            byte[] req = [5, 3, 0, 1, 0, 0, 0, 0, 0, 0];
            await stream.WriteAsync(req, cancel).ConfigureAwait(false);
            byte[] head = await ReadExactAsync(stream, 4, cancel).ConfigureAwait(false);
            if (head[1] != 0)
                return false;
            IPAddress relayIp;
            int relayPort;
            if (head[3] == 1)
            {
                byte[] rest = await ReadExactAsync(stream, 6, cancel).ConfigureAwait(false);
                relayIp = new IPAddress(rest.AsSpan(0, 4));
                relayPort = (rest[4] << 8) | rest[5];
            }
            else if (head[3] == 4)
            {
                byte[] rest = await ReadExactAsync(stream, 18, cancel).ConfigureAwait(false);
                relayIp = new IPAddress(rest.AsSpan(0, 16));
                relayPort = (rest[16] << 8) | rest[17];
            }
            else
            {
                return false;
            }

            if (relayIp.Equals(IPAddress.Any) || relayIp.Equals(IPAddress.IPv6Any))
                relayIp = (await Dns.GetHostAddressesAsync(endpoint.Host, cancel).ConfigureAwait(false))
                    .First(a => a.AddressFamily == AddressFamily.InterNetwork);

            using var udp = new UdpClient(0);
            udp.Client.ReceiveTimeout = 4000;
            byte[] dns = BuildDnsQuery();
            byte[] packet = new byte[10 + dns.Length];
            packet[3] = 1;
            packet[4] = 1;
            packet[5] = 1;
            packet[6] = 1;
            packet[7] = 1;
            packet[8] = 0;
            packet[9] = 53;
            Buffer.BlockCopy(dns, 0, packet, 10, dns.Length);
            await udp.SendAsync(packet, packet.Length, new IPEndPoint(relayIp, relayPort)).ConfigureAwait(false);
            var receive = udp.ReceiveAsync(cancel).AsTask();
            Task done = await Task.WhenAny(receive, Task.Delay(4000, cancel)).ConfigureAwait(false);
            return done == receive && receive.Result.Buffer.Length > 10;
        }
        catch
        {
            return false;
        }
    }

    static byte[] BuildDnsQuery()
    {
        // Короткий запрос A для example.com, чтобы проверить UDP ASSOCIATE.
        return
        [
            0x12, 0x34, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x07, (byte)'e', (byte)'x', (byte)'a', (byte)'m', (byte)'p', (byte)'l', (byte)'e',
            0x03, (byte)'c', (byte)'o', (byte)'m', 0x00,
            0x00, 0x01, 0x00, 0x01
        ];
    }

    static async Task<byte[]> ReadExactAsync(NetworkStream stream, int count, CancellationToken cancel)
    {
        var buffer = new byte[count];
        int read = 0;
        while (read < count)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read, count - read), cancel).ConfigureAwait(false);
            if (n == 0)
                throw new IOException("Прокси закрыл соединение.");
            read += n;
        }
        return buffer;
    }

    static string Short(Exception ex)
    {
        string text = ex.InnerException?.Message ?? ex.Message;
        return text.Length > 180 ? text[..180] : text;
    }

    public static void SelfCheck()
    {
        if (!TryParse("203.0.113.8:1080:ivan:secret", out var parsed)
            || parsed.Host != "203.0.113.8"
            || parsed.Port != 1080
            || parsed.User != "ivan"
            || parsed.Password != "secret")
            throw new InvalidOperationException("proxy parse host");

        if (!TryParse("socks5://ivan:p%40ss@203.0.113.8:9050", out var uri)
            || uri.Password != "p@ss"
            || uri.Port != 9050)
            throw new InvalidOperationException("proxy parse uri");

        if (!IsPrivate(IPAddress.Parse("192.168.1.8")) || IsPrivate(IPAddress.Parse("1.1.1.1")))
            throw new InvalidOperationException("proxy lan");

        string url = ProxyUrl(parsed);
        if (!url.Contains("ivan", StringComparison.Ordinal) || !url.StartsWith("socks5://", StringComparison.Ordinal))
            throw new InvalidOperationException("proxy url");
    }
}
