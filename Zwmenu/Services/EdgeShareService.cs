using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Zwmenu.Services;

public sealed record EdgePeer(string Name, string Host, int Port);

public sealed class EdgePairAsk
{
    public string Name { get; init; } = "";
    public string Code { get; init; } = "";
    internal TaskCompletionSource<bool> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>
/// Одна мышь на два своих ноутбука в одной сети.
/// Связь только после согласия на втором компьютере. Через интернет и через чужие сети само не ходит.
/// </summary>
public sealed class EdgeShareService : IDisposable
{
    public const int TcpPort = 47655;
    public const int UdpPort = 47656;

    private static readonly byte[] Magic = "ZWMEDGE1"u8.ToArray();
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private readonly EdgeCapture _capture = new();
    private readonly ConcurrentQueue<byte[]> _outgoing = new();
    private readonly ConcurrentQueue<byte[]> _bulk = new();
    private readonly ConcurrentQueue<byte[]> _control = new();
    private int _bulkQueued;
    // Младшие 32 бита dx, старшие dy. Один CAS без гонки двух полей.
    private long _movePacked;
    private readonly EdgeFiles _files;
    private readonly SemaphoreSlim _wake = new(0);
    private readonly object _gate = new();
    private readonly Dictionary<string, (EdgePeer Peer, long Seen)> _peers = new(StringComparer.OrdinalIgnoreCase);

    private EdgeSettings _settings = new();
    private CancellationTokenSource? _run;
    private TcpListener? _listener;
    private UdpClient? _udp;
    private Link? _link;
    private EdgePairAsk? _pending;
    private int _gen;
    private bool _running;
    private bool _busy;
    private int _session;
    private bool _disposed;
    private System.Windows.Threading.DispatcherTimer? _layoutTimer;
    private uint _layoutSent;
    private uint _layoutAgreed;
    private IntPtr _layoutHwnd;
    private long _layoutQuietUntil;
    private long _layoutHoldOwnUntil;
    private long _layoutMineUntil;
    private long _layoutApplyUntil;
    private IPAddress[]? _broadcasts;
    private long _broadcastsAt;

    public static EdgeShareService Shared { get; } = new();

    private EdgeShareService()
    {
        _files = new EdgeFiles(EnqueueBulk, RentBulk) { PasteIntoWindow = PasteIntoForeground };
        Zwmenu.Overlay.EdgeTransferHud.Cancel = () => _files.CancelActive();
        _capture.Sink = EnqueueCapture;
        _capture.MoveSink = AddPendingMove;
        Zwmenu.Overlay.EdgeCarryCue.HealCursor();
        _files.CarryVisual = label =>
        {
            if (string.IsNullOrEmpty(label))
                Enqueue(EdgeWire.CarryEnd());
            else
                Enqueue(EdgeWire.Carry(label));
        };
        _capture.OnArmSelection = () =>
        {
            // Крючок раньше, чем проводник выделит значок. Читаем чуть позже, уже после клика.
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null)
                return;
            _ = Task.Run(() =>
            {
                Thread.Sleep(70);
                try
                {
                    dispatcher.BeginInvoke(new Action(() =>
                    {
                        try { _files.RememberSelection(); }
                        catch { /* оболочка занята */ }
                    }));
                }
                catch { /* окно уже закрыто */ }
            });
        };
        _capture.OnEdgeCross = () =>
        {
            _files.BeginGesture();
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            dispatcher?.BeginInvoke(new Action(() =>
            {
                try { SendLayout(force: true); }
                catch { /* раскладка не обязательна */ }
                // Кнопка ещё зажата: только запоминаем файлы. Байты уйдут, когда её отпустят.
                try { _files.ArmCarry(); }
                catch { /* оболочка занята */ }
                try { _capture.ReleaseShellDrag(clearSelection: true, releaseButton: false); }
                catch { /* оболочка занята */ }
            }));
        };
        _capture.OnCarryRelease = () =>
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null)
                return;
            dispatcher.BeginInvoke(new Action(() =>
            {
                bool sent = false;
                try { sent = _files.CommitCarry(); }
                catch { /* оболочка занята */ }
                Zwmenu.Overlay.EdgeCarryCue.Hide();
                Enqueue(EdgeWire.CarryEnd());
                if (!sent)
                    Enqueue(EdgeWire.CarryCommit());
            }));
        };
        _capture.OnStoppedHosting = () => Zwmenu.Overlay.EdgeCarryCue.Hide();
        _capture.OnLocalGrab = ratio =>
        {
            try { _files.CancelCarry(); }
            catch { /* жест уже сброшен */ }
            Enqueue(EdgeWire.Back(ratio));
        };
        _capture.OnForceReturn = () =>
        {
            try { _files.CancelCarry(); }
            catch { /* жест уже сброшен */ }
            if (_capture.Captured)
                Enqueue(EdgeWire.Home());
            else
                Enqueue(EdgeWire.Back(_capture.CurrentYRatio()));
        };
        _capture.PeerAlive = PeerAliveNow;
        _capture.OnEdgeAsleep = TellAsleep;
        _capture.OnShotHotkey = () => EnqueueControl(EdgeWire.Shot());
        Load();
        _capture.PeerOnRight = _settings.PeerOnRight;
        _capture.AllowCross = _settings.MouseCross;
    }

    public event Action? Changed;

    /// <summary>Открыть рамку снимка на этом компьютере. Ставит лаунчер при старте.</summary>
    public Action? ShotAsk { get; set; }

    public bool Running => _running;
    public bool Linked => _link != null;
    public bool Transferring => _files.Live;

    public bool TrySend(byte[] body)
    {
        if (_link == null || body == null || body.Length == 0 || body.Length > 65_000)
            return false;
        Enqueue(body);
        return true;
    }

    public void PauseTransfers()
    {
        var app = System.Windows.Application.Current;
        if (app?.Dispatcher != null && !app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(PauseTransfers);
            return;
        }

        try { _files.CancelActive(); }
        catch { /* передача уже кончилась */ }
    }
    public bool PeerOnRight => _settings.PeerOnRight;
    public bool IsArmed => _settings.Armed;
    public bool MouseCross
    {
        get => _settings.MouseCross;
        set
        {
            _settings.MouseCross = value;
            _capture.AllowCross = value;
            Save();
            Raise();
        }
    }
    public string MachineName { get; } = Environment.MachineName;
    public string Status { get; private set; } = "Выключено";
    public string? OutgoingCode { get; private set; }
    public string? PeerName => _settings.PeerName;
    public EdgePairAsk? Pending => _pending;
    public IReadOnlyList<string> LocalAddresses { get; private set; } = Array.Empty<string>();

    public IReadOnlyList<EdgePeer> Peers
    {
        get
        {
            lock (_gate)
                return _peers.Values.Select(v => v.Peer).OrderBy(p => p.Name).ToList();
        }
    }

    public void PushSeatPolicy(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 60_000)
            return;
        byte[] text = Encoding.UTF8.GetBytes(raw);
        var body = new byte[1 + text.Length];
        body[0] = EdgeWire.SeatPolicyCode;
        Buffer.BlockCopy(text, 0, body, 1, text.Length);
        Enqueue(body);
    }

    public void PushSeatInfo(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 2400)
            return;
        byte[] text = Encoding.UTF8.GetBytes(raw);
        var body = new byte[1 + text.Length];
        body[0] = EdgeWire.SeatInfoCode;
        Buffer.BlockCopy(text, 0, body, 1, text.Length);
        Enqueue(body);
    }

    public void Start()
    {
        if (_disposed || _running)
            return;
        if (!SeatLock.Allowed())
            return;
        _session++;
        _settings.Armed = true;
        Save();
        _running = true;
        _run = new CancellationTokenSource();
        LocalAddresses = ReadAddresses();
        Status = "Ищем второй ноутбук в этой сети";
        var token = _run.Token;
        try
        {
            _listener = new TcpListener(IPAddress.Any, TcpPort);
            _listener.Start();
            _udp = new UdpClient(UdpPort) { EnableBroadcast = true };
        }
        catch (Exception ex)
        {
            try { _listener?.Stop(); } catch { /* не открылся */ }
            try { _udp?.Dispose(); } catch { /* не открылся */ }
            _listener = null;
            _udp = null;
            _running = false;
            Status = "Не удалось открыть сеть: " + ex.Message;
            Raise();
            return;
        }

        _ = Task.Run(() => AcceptLoop(token));
        _ = Task.Run(() => BeaconLoop(token));
        _ = Task.Run(() => DiscoverLoop(token));
        _ = Task.Run(() => MaintainLoop(token));
        SyncEdgeHook();
        Raise();
    }

    public void Toggle()
    {
        if (Running)
            Stop();
        else
            Start();
    }

    public void Stop() => ShutdownNetwork("Два экрана выключены");

    public void Forget()
    {
        _settings.Token = null;
        _settings.PeerName = null;
        _settings.PeerHost = null;
        _settings.Armed = true;
        Save();
        try { _link?.Client.Dispose(); } catch { /* уже закрыт */ }
        SyncEdgeHook();
        Status = "Второй ноутбук забыт. Ищем снова.";
        Raise();
    }

    public void SetPeerOnRight(bool onRight)
    {
        _settings.PeerOnRight = onRight;
        _capture.PeerOnRight = onRight;
        Save();
        Raise();
    }

    public void ConnectPeer(EdgePeer peer)
    {
        bool same = string.Equals(_settings.PeerName, peer.Name, StringComparison.OrdinalIgnoreCase);
        bool have = _settings.TokenBytes != null;
        if (!(same && have))
        {
            _settings.PeerName = peer.Name;
            _settings.PeerHost = peer.Host;
            _settings.PeerPort = peer.Port;
        }

        _ = Dial(peer.Host, peer.Port, pairing: !(same && have));
    }

    public void ConnectHost(string host)
    {
        host = (host ?? "").Trim();
        if (host.Length == 0)
            return;
        _ = Dial(host, TcpPort, pairing: _settings.TokenBytes == null);
    }

    public void Respond(bool allow)
    {
        var ask = _pending;
        _pending = null;
        ask?.Done.TrySetResult(allow);
        Raise();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        ShutdownNetwork(null);
        _capture.Dispose();
        _files.Dispose();
        _wake.Dispose();
    }

    private async Task Dial(string host, int port, bool pairing)
    {
        bool prove = !pairing && HaveToken() && !SameHost(host, _settings.PeerHost);
        bool opened = await DialOnce(host, port, pairing, prove).ConfigureAwait(false);
        if (opened || !_running || pairing || !HaveToken())
            return;
        if (!TryLiveAddress(out string liveHost, out int livePort))
            return;
        if (SameHost(liveHost, host) && livePort == port)
            return;
        await DialOnce(liveHost, livePort, pairing: false, prove: true).ConfigureAwait(false);
    }

    private async Task<bool> DialOnce(string host, int port, bool pairing, bool prove)
    {
        if (_link != null || _busy || !_running)
        {
            if (_running)
            {
                Status = "Уже есть соединение";
                Raise();
            }

            return false;
        }

        int session = _session;
        TcpClient? client = null;
        bool handed = false;
        try
        {
            _busy = true;
            OutgoingCode = null;
            Status = "Подключаемся к " + host;

            Raise();
            client = new TcpClient();
            TuneSocket(client);
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(wait.Token, _run?.Token ?? CancellationToken.None);
            await client.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
            if (session != _session || !_running)
            {
                client.Dispose();
                return false;
            }

            handed = true;
            return await RunClient(client, pairing, session, prove).ConfigureAwait(false);
        }
        catch (Exception)
        {
            try { client?.Dispose(); } catch { /* уже закрыт */ }
            ReleaseBusy(session);
            if (session != _session || !_running)
                return false;
            OutgoingCode = null;
            if (_link == null)
                Status = "Второй ноутбук не отвечает. Открой на нём Zwmenu и включи «Два экрана».";
            Raise();
            return false;
        }
        finally
        {
            if (!handed)
                ReleaseBusy(session);
        }
    }

    private void ReleaseBusy(int session)
    {
        if (session == _session && _link == null)
            _busy = false;
    }

    private async Task AcceptLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _listener != null)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch
            {
                return;
            }

            TuneSocket(client);
            int session = _session;
            _ = Task.Run(() => RunServer(client, session), token);
        }
    }

    private async Task RunServer(TcpClient client, int session)
    {
        try
        {
            if (_link != null || session != _session || !_running)
            {
                client.Dispose();
                return;
            }

            var stream = client.GetStream();
            if (!await ReadMagic(stream).ConfigureAwait(false))
            {
                client.Dispose();
                return;
            }

            await stream.WriteAsync(Magic).ConfigureAwait(false);
            var helloBody = await ReadFrame(stream, CancellationToken.None).ConfigureAwait(false);
            if (helloBody == null || !EdgeWire.TryHello(helloBody, out bool peerOnRight, out string name, out byte[] token, out string code))
            {
                client.Dispose();
                return;
            }

            bool known = _settings.TokenBytes is { Length: 16 } saved
                && token.Length == 16
                && saved.AsSpan().SequenceEqual(token);
            if (known)
            {
                RememberRemote(client, name);
                await WriteBody(stream, EdgeWire.Accept(_settings.TokenBytes!)).ConfigureAwait(false);
            }
            else if (TryProofChallenge(name, token, code, out byte[] proof))
            {
                await WriteBody(stream, EdgeWire.Accept(proof)).ConfigureAwait(false);
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var second = await ReadFrame(stream, wait.Token).ConfigureAwait(false);
                if (second == null
                    || !EdgeWire.TryHello(second, out _, out string name2, out byte[] token2, out _)
                    || _settings.TokenBytes is not { Length: 16 } saved2
                    || token2.Length != 16
                    || !saved2.AsSpan().SequenceEqual(token2))
                {
                    try { await WriteBody(stream, EdgeWire.Deny()).ConfigureAwait(false); }
                    catch { /* сокет уже закрыт */ }
                    client.Dispose();
                    return;
                }

                RememberRemote(client, name2);
                await WriteBody(stream, EdgeWire.Accept(saved2)).ConfigureAwait(false);
            }
            else if (CanAdopt(name))
            {
                byte[] fresh = token.Length == 16 ? token : RandomBytes(16);
                _settings.Token = Convert.ToBase64String(fresh);
                _settings.PeerName = name;
                if (string.IsNullOrEmpty(_settings.PeerHost))
                    _settings.PeerOnRight = !peerOnRight;
                RememberRemote(client, name);
                _capture.PeerOnRight = _settings.PeerOnRight;
                Save();
                await WriteBody(stream, EdgeWire.Accept(fresh)).ConfigureAwait(false);
            }
            else
            {
                await WriteBody(stream, EdgeWire.Deny()).ConfigureAwait(false);
                client.Dispose();
                return;
            }

            if (session != _session || !_running)
            {
                client.Dispose();
                return;
            }

            await Pump(client, stream, session).ConfigureAwait(false);
        }
        catch
        {
            try { client.Dispose(); } catch { /* уже закрыт */ }
        }
    }

    private async Task<bool> RunClient(TcpClient client, bool pairing, int session, bool prove)
    {
        if (session != _session || !_running)
        {
            client.Dispose();
            ReleaseBusy(session);
            return false;
        }

        var stream = client.GetStream();
        await stream.WriteAsync(Magic).ConfigureAwait(false);
        if (!await ReadMagic(stream).ConfigureAwait(false))
            throw new IOException("чужой ответ");

        var saved = _settings.TokenBytes;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        if (prove && saved is { Length: 16 })
        {
            byte[] nonce = RandomBytes(16);
            await WriteBody(stream, EdgeWire.Hello(_settings.PeerOnRight, MachineName, null, Convert.ToHexString(nonce))).ConfigureAwait(false);
            var challenge = await ReadFrame(stream, limit.Token).ConfigureAwait(false);
            byte[] expect = TokenProof(saved, nonce);
            if (challenge == null || challenge.Length != 17 || challenge[0] != EdgeWire.AcceptCode || !challenge.AsSpan(1).SequenceEqual(expect))
            {
                client.Dispose();
                OutgoingCode = null;
                ReleaseBusy(session);
                Status = "Второй ноутбук не подтвердил пару.";
                Raise();
                return false;
            }

            await WriteBody(stream, EdgeWire.Hello(_settings.PeerOnRight, MachineName, saved, "")).ConfigureAwait(false);
            var confirm = await ReadFrame(stream, limit.Token).ConfigureAwait(false);
            if (confirm == null || confirm.Length != 17 || confirm[0] != EdgeWire.AcceptCode || !confirm.AsSpan(1).SequenceEqual(saved))
            {
                client.Dispose();
                OutgoingCode = null;
                ReleaseBusy(session);
                Status = "Второй ноутбук не подтвердил пару.";
                Raise();
                return false;
            }

            RememberRemote(client, _settings.PeerName ?? "");
            OutgoingCode = null;
            Save();
            if (session != _session || !_running)
            {
                client.Dispose();
                ReleaseBusy(session);
                return false;
            }

            await Pump(client, stream, session).ConfigureAwait(false);
            return true;
        }

        byte[]? token = pairing ? null : saved;
        await WriteBody(stream, EdgeWire.Hello(_settings.PeerOnRight, MachineName, token, "")).ConfigureAwait(false);
        var reply = await ReadFrame(stream, limit.Token).ConfigureAwait(false);
        if (reply == null || reply.Length == 0 || reply[0] == EdgeWire.DenyCode)
        {
            client.Dispose();
            OutgoingCode = null;
            ReleaseBusy(session);
            Status = "Второй ноутбук отклонил связь";
            Raise();
            return false;
        }

        if (reply[0] != EdgeWire.AcceptCode || reply.Length != 17)
            throw new IOException("не тот ответ");

        var accepted = reply[1..];
        if (!pairing && saved is { Length: 16 } && !accepted.AsSpan().SequenceEqual(saved))
        {
            client.Dispose();
            OutgoingCode = null;
            ReleaseBusy(session);
            Status = "Второй ноутбук не подтвердил пару.";
            Raise();
            return false;
        }

        _settings.Token = Convert.ToBase64String(accepted);
        RememberRemote(client, _settings.PeerName ?? "");
        OutgoingCode = null;
        Save();
        if (session != _session || !_running)
        {
            client.Dispose();
            ReleaseBusy(session);
            return false;
        }

        await Pump(client, stream, session).ConfigureAwait(false);
        return true;
    }

    private async Task Pump(TcpClient client, NetworkStream stream, int session)
    {
        Link? link = null;
        lock (_gate)
        {
            if (_link != null || session != _session || !_running)
            {
                client.Dispose();
                return;
            }

            link = new Link(client, stream, ++_gen);
            _link = link;
            _busy = true;
        }

        try
        {
            while (_outgoing.TryDequeue(out _)) { }
            while (_bulk.TryDequeue(out _)) { }
            while (_control.TryDequeue(out _)) { }
            _bulkQueued = 0;
            Interlocked.Exchange(ref _movePacked, 0);
            OutgoingCode = null;
            Status = "Связано" + (string.IsNullOrEmpty(_settings.PeerName) ? "" : " с " + _settings.PeerName);
            Hear();
            Ui(() =>
            {
                _capture.PeerOnRight = _settings.PeerOnRight;
                try { _files.Start(); }
                catch (Exception ex) { Status = ex.Message; }
                StartLayoutWatch();
                SyncEdgeHook();
                if (SeatLock.CanManage)
                {
                    string policy = SeatLock.ExportPolicy();
                    if (policy.Length > 0)
                        PushSeatPolicy(policy);
                }

                try { SeatRoster.ReportSoon(); } catch { /* сведения уйдут при следующей связи */ }
            });
            Raise();

            var token = link.Stop.Token;
            var reading = ReadLoop(link, token);
            var writing = WriteLoop(link, token);
            var ping = PingLoop(link, token);
            await Task.WhenAny(reading, writing).ConfigureAwait(false);
            try { link.Stop.Cancel(); } catch { /* уже остановлен */ }
            try { client.Dispose(); } catch { /* уже закрыт */ }
            await Task.WhenAll(reading, writing, ping).ContinueWith(_ => { }).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (link != null && ReferenceEquals(_link, link))
                    _link = null;
            }

            if (session == _session)
            {
                _busy = false;
                try { _capture.EmergencyRelease(); } catch { /* курсор уже свободен */ }
                Ui(() =>
                {
                    StopLayoutWatch();
                    Zwmenu.Overlay.EdgeCarryCue.Hide();
                    _files.Stop();
                    try { _capture.ReleaseShellDrag(clearSelection: false, releaseButton: _capture.LeftHeld); }
                    catch { /* связь уже нет */ }
                });
                if (_running && _link == null)
                    Status = "Связь прервалась. Ищем второй ноутбук снова.";
                if (_running)
                    SyncEdgeHook();
                Raise();
            }
        }
    }

    private async Task ReadLoop(Link link, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var body = await ReadTraffic(link.Stream, token).ConfigureAwait(false);
                if (body == null || body.Length == 0)
                    return;
                link.LastRx = Environment.TickCount64;
                Hear();
                switch (body[0])
                {
                    case EdgeWire.MoveCode when body.Length == 5:
                        int dx = BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(1));
                        int dy = BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(3));
                        var socket = link.Client.Client;
                        while (PeekMove(socket))
                        {
                            await ReadExact(link.Stream, _rxPacket, token).ConfigureAwait(false);
                            dx += BinaryPrimitives.ReadInt16LittleEndian(_rxPacket.AsSpan(3));
                            dy += BinaryPrimitives.ReadInt16LittleEndian(_rxPacket.AsSpan(5));
                            link.LastRx = Environment.TickCount64;
                        }

                        _capture.ApplyMove(dx, dy);
                        if (_capture.ReturnAllowed && _capture.HitReturnEdge(dx))
                        {
                            int ratio = _capture.CurrentYRatio();
                            bool dragging = _capture.LeftHeld;
                            _capture.Hosting = false;
                            // Сначала вернуть курсор. Опрос проводника до Back держал бы
                            // интерфейс, и на первом ноутбуке мышь замирала.
                            Enqueue(EdgeWire.Back(ratio));
                            if (dragging)
                            {
                                _files.BeginGesture();
                                System.Windows.Application.Current?.Dispatcher.BeginInvoke(
                                    System.Windows.Threading.DispatcherPriority.Background,
                                    new Action(() =>
                                    {
                                        // Кнопка зажата из-за выделения, файлы не тащат: ничего не отправляем.
                                        if (!EdgeCapture.FileDragLive())
                                        {
                                            try { _files.CancelCarry(); }
                                            catch { /* жест уже сброшен */ }
                                            try { _capture.ReleaseShellDrag(clearSelection: false, releaseButton: true); }
                                            catch { /* оболочка занята */ }
                                            return;
                                        }

                                        try { _files.ArmCarry(); }
                                        catch { /* оболочка занята */ }
                                        try { _capture.ReleaseShellDrag(clearSelection: true, releaseButton: true); }
                                        catch { /* оболочка занята */ }
                                    }));
                            }
                        }
                        break;
                    case EdgeWire.ButtonCode when body.Length == 3:
                        _capture.ApplyButton(body[1], body[2] != 0);
                        if (body[1] == 1)
                        {
                            bool down = body[2] != 0;
                            _files.NoteLeft(down);
                            // Отпустили уже на краю возврата: клик догнал нас после того,
                            // как курсор ушёл. Файлы живут здесь, отправляем их отсюда.
                            if (!down && !_capture.Hosting)
                            {
                                Ui(() =>
                                {
                                    bool sent = false;
                                    try { sent = _files.CommitCarry(); }
                                    catch { /* оболочка занята */ }
                                    if (sent)
                                        Enqueue(EdgeWire.CarryEnd());
                                });
                            }
                        }
                        break;
                    case EdgeWire.WheelCode when body.Length == 3:
                        _capture.ApplyWheel(BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(1)));
                        break;
                    case EdgeWire.KeyCode when body.Length == 7:
                        _capture.ApplyKey(
                            BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3)),
                            BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(5)),
                            body[1] != 0,
                            body[2] != 0);
                        break;
                    case EdgeWire.EnterCode when body.Length == 3:
                        int enterRatio = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1));
                        Ui(() =>
                        {
                            // Вернулись, не отпустив кнопку: то, что держали отсюда, уже не отправляем.
                            try { _files.CancelCarry(); }
                            catch { /* жест уже сброшен */ }
                            _capture.PlaceOnEntry(enterRatio);
                        });
                        break;
                    case EdgeWire.BackCode when body.Length == 3:
                        int backRatio = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1));
                        Ui(() =>
                        {
                            try { _files.CancelCarry(); }
                            catch { /* жест уже сброшен */ }
                            _capture.ReturnHere(backRatio);
                        });
                        break;
                    case EdgeWire.HomeCode:
                        _capture.ForceUnhost();
                        Ui(() =>
                        {
                            try { _files.CancelCarry(); }
                            catch { /* жест уже сброшен */ }
                        });
                        break;
                    case EdgeWire.CarryCommitCode:
                        Ui(() =>
                        {
                            bool sent = false;
                            try { sent = _files.CommitCarry(); }
                            catch { /* оболочка занята */ }
                            if (sent)
                                Enqueue(EdgeWire.CarryEnd());
                        });
                        break;
                    case EdgeWire.CarryCode:
                        Ui(() =>
                        {
                            if (body.Length < 2 || body[1] == 0)
                            {
                                Zwmenu.Overlay.EdgeCarryCue.Hide();
                                return;
                            }

                            string label = Encoding.UTF8.GetString(body, 2, body.Length - 2);
                            // Подпись обратного переноса приехала сюда, а кнопку уже отпустили.
                            if (!_capture.Hosting && !_capture.LeftButtonDown)
                            {
                                Enqueue(EdgeWire.CarryCommit());
                                return;
                            }

                            Zwmenu.Overlay.EdgeCarryCue.Show(label);
                            if (!_capture.Hosting)
                                _capture.HoldForCarryRelease();
                        });
                        break;
                    case EdgeWire.WorkshopCode:
                        try { WorkshopHub.Handle(body); }
                        catch { /* чужой кадр не рвёт связь */ }
                        break;
                    case EdgeWire.PingCode:
                        EnqueueControl(EdgeWire.Pong());
                        break;
                    case EdgeWire.PongCode:
                        break;
                    case EdgeWire.ShotCode:
                        try { ShotAsk?.Invoke(); }
                        catch { /* снимок откроется со следующей клавиши */ }
                        break;
                    case EdgeWire.LayoutCode when body.Length == 5:
                        uint layout = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1));
                        Ui(() => ApplyRemoteLayout(layout));
                        break;
                    case EdgeWire.SeatPolicyCode when body.Length > 1:
                        try
                        {
                            string raw = Encoding.UTF8.GetString(body, 1, body.Length - 1);
                            SeatLock.AcceptPolicy(raw);
                        }
                        catch { /* чужая политика не рвёт связь */ }
                        break;
                    case EdgeWire.SeatInfoCode when body.Length > 1:
                        try
                        {
                            string raw = Encoding.UTF8.GetString(body, 1, body.Length - 1);
                            SeatRoster.Accept(raw);
                        }
                        catch { /* чужие сведения не рвут связь */ }
                        break;
                    default:
                        if (_files.IsFileFrame(body))
                            await _files.EnqueueDisk(body).ConfigureAwait(false);
                        else
                            _files.Handle(body);
                        break;
                }
            }
        }
        catch
        {
            /* обрыв: Pump закроет сокет */
        }
    }

    private async Task WriteLoop(Link link, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await _wake.WaitAsync(token).ConfigureAwait(false);
                while (true)
                {
                    bool wrote = false;
                    // Курсор и heartbeat раньше bulk: файл не душит мышь и ping.
                    if (await FlushPendingMoves(link.Stream, token).ConfigureAwait(false))
                        wrote = true;
                    if (await FlushControl(link.Stream, token).ConfigureAwait(false))
                        wrote = true;

                    while (_outgoing.TryDequeue(out var body))
                    {
                        wrote = true;
                        await WriteBody(link.Stream, body, token, recycle: false).ConfigureAwait(false);
                        if (await FlushPendingMoves(link.Stream, token).ConfigureAwait(false))
                            wrote = true;
                        if (await FlushControl(link.Stream, token).ConfigureAwait(false))
                            wrote = true;
                    }

                    if (_bulk.TryDequeue(out var chunk))
                    {
                        wrote = true;
                        if (Interlocked.Decrement(ref _bulkQueued) < 0)
                            Interlocked.Exchange(ref _bulkQueued, 0);
                        await WriteBody(link.Stream, chunk, token, recycle: chunk.Length == EdgeWire.FilePacketSize).ConfigureAwait(false);
                        if (await FlushPendingMoves(link.Stream, token).ConfigureAwait(false))
                            wrote = true;
                        if (await FlushControl(link.Stream, token).ConfigureAwait(false))
                            wrote = true;
                    }

                    if (!wrote)
                        break;
                }
            }
        }
        catch
        {
            /* обрыв */
        }
    }

    private async Task PingLoop(Link link, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                // На чужом экране чаще: WiFi после паузы не усыпляет сессию.
                bool session = _capture.Captured || _capture.Hosting;
                await Task.Delay(session ? 450 : 2000, token).ConfigureAwait(false);
                EnqueueControl(EdgeWire.Ping());
                if (Environment.TickCount64 - link.LastRx > 45_000)
                    link.Stop.Cancel();
            }
        }
        catch
        {
            /* останов */
        }
    }

    private async Task BeaconLoop(CancellationToken token)
    {
        var text = Encoding.UTF8.GetBytes("ZWM1|" + TcpPort + "|" + MachineName.Replace('|', ' '));
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (_udp != null)
                {
                    foreach (var address in CachedBroadcasts())
                        _udp.Send(text, text.Length, new IPEndPoint(address, UdpPort));
                }
            }
            catch
            {
                /* этот интерфейс не шлёт */
            }

            try { await Task.Delay(1000, token).ConfigureAwait(false); }
            catch { return; }
        }
    }

    private async Task DiscoverLoop(CancellationToken token)
    {
        if (_udp == null)
            return;
        while (!token.IsCancellationRequested)
        {
            UdpReceiveResult packet;
            try
            {
                packet = await _udp.ReceiveAsync(token).ConfigureAwait(false);
            }
            catch
            {
                return;
            }

            string text;
            try { text = Encoding.UTF8.GetString(packet.Buffer); }
            catch { continue; }
            var parts = text.Split('|');
            if (parts.Length != 3 || parts[0] != "ZWM1")
                continue;
            if (!int.TryParse(parts[1], out int port))
                continue;
            string name = parts[2].Trim();
            if (name.Length == 0 || string.Equals(name, MachineName, StringComparison.OrdinalIgnoreCase))
                continue;
            var peer = new EdgePeer(name, packet.RemoteEndPoint.Address.ToString(), port);
            lock (_gate)
                _peers[name] = (peer, Environment.TickCount64);
            Raise();
        }
    }

    private async Task MaintainLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try { await Task.Delay(2000, token).ConfigureAwait(false); }
            catch { return; }

            long now = Environment.TickCount64;
            bool dropped = false;
            lock (_gate)
            {
                foreach (var stale in _peers.Where(p => now - p.Value.Seen > 5000).Select(p => p.Key).ToList())
                {
                    _peers.Remove(stale);
                    dropped = true;
                }
            }

            if (dropped)
                Raise();
            if (_link != null || _busy)
                continue;
            if (!TryPickPeer(out string host, out int port, out string name, out bool haveToken))
                continue;
            if (!ShouldDial(name, host))
                continue;
            if (!haveToken)
            {
                if (!string.Equals(_settings.PeerName, name, StringComparison.OrdinalIgnoreCase) || _settings.PeerHost != host)
                {
                    _settings.PeerName = name;
                    _settings.PeerHost = host;
                    _settings.PeerPort = port;
                    Save();
                }

                _ = Dial(host, port, pairing: true);
                continue;
            }

            string savedHost = _settings.PeerHost ?? "";
            int savedPort = _settings.PeerPort == 0 ? TcpPort : _settings.PeerPort;
            if (string.IsNullOrWhiteSpace(savedHost))
                _ = Dial(host, port, pairing: false);
            else
                _ = Dial(savedHost, savedPort, pairing: false);
        }
    }

    private bool CanAdopt(string name) =>
        _settings.TokenBytes == null && !string.IsNullOrWhiteSpace(name);

    private bool HaveToken() => _settings.TokenBytes is { Length: 16 };

    private static bool SameHost(string? left, string? right) =>
        string.Equals(left ?? "", right ?? "", StringComparison.OrdinalIgnoreCase);

    private bool TryLiveAddress(out string host, out int port)
    {
        host = "";
        port = TcpPort;
        string? name = _settings.PeerName;
        if (string.IsNullOrWhiteSpace(name))
            return false;
        lock (_gate)
        {
            if (!_peers.TryGetValue(name, out var seen))
                return false;
            host = seen.Peer.Host;
            port = seen.Peer.Port;
        }

        return !string.IsNullOrWhiteSpace(host);
    }

    private bool TryProofChallenge(string name, byte[] token, string code, out byte[] proof)
    {
        proof = Array.Empty<byte>();
        var saved = _settings.TokenBytes;
        if (saved == null || token.Length != 0)
            return false;
        if (string.IsNullOrWhiteSpace(_settings.PeerName)
            || !string.Equals(name, _settings.PeerName, StringComparison.OrdinalIgnoreCase))
            return false;
        if (code.Length != 32)
            return false;
        try
        {
            byte[] nonce = Convert.FromHexString(code);
            if (nonce.Length != 16)
                return false;
            proof = TokenProof(saved, nonce);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static byte[] TokenProof(byte[] token, byte[] nonce)
    {
        byte[] data = new byte[4 + nonce.Length];
        "ZWM2"u8.CopyTo(data);
        nonce.CopyTo(data, 4);
        byte[] full = HMACSHA256.HashData(token, data);
        return full[..16];
    }

    private bool TryPickPeer(out string host, out int port, out string name, out bool haveToken)
    {
        host = "";
        port = TcpPort;
        name = "";
        haveToken = _settings.TokenBytes != null;
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(_settings.PeerName))
            {
                name = _settings.PeerName;
                host = _settings.PeerHost ?? "";
                port = _settings.PeerPort == 0 ? TcpPort : _settings.PeerPort;
                foreach (var seen in _peers)
                {
                    if (!string.Equals(seen.Key, name, StringComparison.OrdinalIgnoreCase))
                        continue;
                    host = seen.Value.Peer.Host;
                    port = seen.Value.Peer.Port;
                    break;
                }
            }
            else if (_peers.Count > 0)
            {
                var peer = _peers.Values.Select(v => v.Peer).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).First();
                name = peer.Name;
                host = peer.Host;
                port = peer.Port;
            }
        }

        return !string.IsNullOrWhiteSpace(host) && !string.IsNullOrWhiteSpace(name);
    }

    private bool ShouldDial(string peerName, string peerHost)
    {
        int order = string.Compare(MachineName, peerName ?? "", StringComparison.OrdinalIgnoreCase);
        if (order < 0)
            return true;
        if (order > 0)
            return false;
        string mine = LocalAddresses.FirstOrDefault() ?? "";
        return string.Compare(mine, peerHost ?? "", StringComparison.OrdinalIgnoreCase) < 0;
    }

    private void Enqueue(byte[] body) => Queue(_outgoing, body);

    private void EnqueueControl(byte[] body) => Queue(_control, body);

    private async Task<bool> FlushControl(NetworkStream stream, CancellationToken token)
    {
        bool wrote = false;
        while (_control.TryDequeue(out var body))
        {
            await WriteBody(stream, body, token, recycle: false).ConfigureAwait(false);
            wrote = true;
        }

        if (wrote)
            await stream.FlushAsync(token).ConfigureAwait(false);
        return wrote;
    }

    void EnqueueCapture(byte[] body)
    {
        if (body.Length == 5 && body[0] == EdgeWire.MoveCode)
        {
            int dx = BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(1));
            int dy = BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(3));
            AddPendingMove(dx, dy);
            return;
        }

        Enqueue(body);
    }

    void AddPendingMove(int dx, int dy)
    {
        if (dx == 0 && dy == 0)
            return;
        while (true)
        {
            long cur = Interlocked.Read(ref _movePacked);
            int curX = (int)(cur & 0xFFFFFFFF);
            int curY = (int)(cur >> 32);
            long nextX = (long)curX + dx;
            long nextY = (long)curY + dy;
            if (nextX is < short.MinValue or > short.MaxValue || nextY is < short.MinValue or > short.MaxValue)
            {
                try { _wake.Release(); } catch (SemaphoreFullException) { /* уже разбужен */ }
                Enqueue(EdgeWire.Move(dx, dy));
                return;
            }

            long next = (nextY << 32) | (uint)nextX;
            if (Interlocked.CompareExchange(ref _movePacked, next, cur) == cur)
            {
                try { _wake.Release(); } catch (SemaphoreFullException) { /* уже разбужен */ }
                return;
            }
        }
    }

    async Task<bool> FlushPendingMoves(NetworkStream stream, CancellationToken token)
    {
        bool wrote = false;
        while (true)
        {
            long packed = Interlocked.Exchange(ref _movePacked, 0);
            if (packed == 0)
                break;
            int dx = (int)(packed & 0xFFFFFFFF);
            int dy = (int)(packed >> 32);
            if (dx == 0 && dy == 0)
                break;
            await WriteMove(stream, dx, dy, token).ConfigureAwait(false);
            wrote = true;
        }

        return wrote;
    }

    private bool EnqueueBulk(byte[] body)
    {
        if (body.Length == 0 || body.Length > 65_000)
            return false;
        while (Volatile.Read(ref _bulkQueued) > 24)
        {
            if (_link == null)
                return false;
            Thread.Sleep(1);
        }

        if (_link == null)
            return false;
        Interlocked.Increment(ref _bulkQueued);
        Queue(_bulk, body);
        return true;
    }

    private void Queue(ConcurrentQueue<byte[]> queue, byte[] body)
    {
        queue.Enqueue(body);
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* писатель уже проснётся */ }
    }

    public void QuietClip(Action write) => _files.QuietClipboard(write);

    public void PushShot(System.Drawing.Bitmap bmp)
    {
        if (_link == null || bmp == null)
            return;
        byte[]? jpeg = ScreenCapture.ToJpeg(bmp, 82);
        if (jpeg == null || jpeg.Length == 0)
            return;
        _files.PushImage(jpeg);
    }

    private static void TuneSocket(TcpClient client)
    {
        client.NoDelay = true;
        try { client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true); }
        catch { /* живой TCP и так держит ping */ }
        try { client.SendBufferSize = 256 * 1024; }
        catch { /* размер по умолчанию */ }
        try { client.ReceiveBufferSize = 256 * 1024; }
        catch { /* размер по умолчанию */ }
    }

    private void PasteIntoForeground()
    {
        _capture.ApplyKey(0x11, 0, true, false);
        _capture.ApplyKey(0x56, 0, true, false);
        _capture.ApplyKey(0x56, 0, false, false);
        _capture.ApplyKey(0x11, 0, false, false);
    }

    private void StartLayoutWatch()
    {
        StopLayoutWatch();
        _layoutTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        _layoutTimer.Tick += (_, _) => SendLayout();
        _layoutTimer.Start();
        _layoutAgreed = EdgeLayout.Foreground();
        _layoutHwnd = EdgeLayout.ForegroundWindow();
        _layoutMineUntil = 0;
        _layoutApplyUntil = 0;
        bool lead = string.Compare(MachineName, _settings.PeerName ?? "", StringComparison.OrdinalIgnoreCase) <= 0;
        if (lead)
        {
            _layoutHoldOwnUntil = Environment.TickCount64 + 1500;
            SendLayout(force: true);
        }
        else
            _layoutQuietUntil = Environment.TickCount64 + 1500;
    }

    private void StopLayoutWatch()
    {
        if (_layoutTimer == null)
            return;
        _layoutTimer.Stop();
        _layoutTimer = null;
    }

    private void SendLayout(bool force = false)
    {
        if (_link == null)
            return;
        uint hkl = EdgeLayout.Foreground();
        IntPtr hwnd = EdgeLayout.ForegroundWindow();
        long now = Environment.TickCount64;
        bool hwndChanged = hwnd != IntPtr.Zero && hwnd != _layoutHwnd;
        if (hwnd != IntPtr.Zero)
            _layoutHwnd = hwnd;
        if (hkl == 0)
            return;

        if (!force && _layoutAgreed != 0 && !EdgeLayout.Same(hkl, _layoutAgreed))
        {
            if (hwndChanged || now < _layoutApplyUntil)
            {
                // Фокус ушёл в окно со старой раскладкой: это не выбор человека.
                _layoutApplyUntil = now + 800;
                if (EdgeLayout.Apply(_layoutAgreed))
                    hkl = EdgeLayout.Foreground();
                else
                    return;
            }
            else
            {
                // В том же окне раскладку сменили руками: это и есть нужный язык.
                _layoutAgreed = hkl;
                _layoutMineUntil = now + 2500;
            }
        }

        if (_layoutAgreed == 0)
            _layoutAgreed = hkl;
        if (!force && (now < _layoutQuietUntil || EdgeLayout.Same(hkl, _layoutSent)))
            return;
        _layoutSent = hkl;
        Enqueue(EdgeWire.Layout(hkl));
    }

    private void ApplyRemoteLayout(uint hkl)
    {
        long now = Environment.TickCount64;
        if (hkl == 0 || now < _layoutHoldOwnUntil)
            return;
        if (now < _layoutMineUntil && _layoutAgreed != 0 && !EdgeLayout.Same(_layoutAgreed, hkl))
            return;
        uint current = EdgeLayout.Foreground();
        if (EdgeLayout.Same(current, hkl))
        {
            _layoutSent = current;
            _layoutAgreed = current;
            return;
        }

        _layoutQuietUntil = now + 1000;
        _layoutApplyUntil = now + 1200;
        if (!EdgeLayout.Apply(hkl))
        {
            _layoutSent = current;
            _layoutQuietUntil = now + 1500;
            return;
        }

        uint applied = EdgeLayout.Foreground();
        _layoutSent = applied;
        _layoutAgreed = EdgeLayout.Same(applied, hkl) ? hkl : applied;
        _layoutHwnd = EdgeLayout.ForegroundWindow();
    }

    private void RememberRemote(TcpClient client, string name)
    {
        if (client.Client.RemoteEndPoint is IPEndPoint ep)
            _settings.PeerHost = ep.Address.ToString();
        if (!string.IsNullOrWhiteSpace(name))
            _settings.PeerName = name;
        _settings.PeerPort = TcpPort;
        Save();
    }

    private long _heard;
    private long _asleepTold;

    private void Hear() => Volatile.Write(ref _heard, Environment.TickCount64);

    /// <summary>Только для нового захода за край. Уже открытую сессию этим не рвём.</summary>
    private bool PeerAliveNow()
        => _link != null && Environment.TickCount64 - Volatile.Read(ref _heard) < 5000;

    private bool HasSavedPeer()
        => !string.IsNullOrWhiteSpace(_settings.PeerName) || !string.IsNullOrWhiteSpace(_settings.PeerHost);

    private void SyncEdgeHook()
    {
        bool watch = _running && (_link != null || HasSavedPeer());
        Ui(() =>
        {
            _capture.PeerOnRight = _settings.PeerOnRight;
            if (!watch)
            {
                _capture.Detach();
                return;
            }

            try { _capture.Attach(); }
            catch (Exception ex) { Status = ex.Message; }
        });
    }

    private void TellAsleep()
    {
        long now = Environment.TickCount64;
        if (now - _asleepTold < 4000)
            return;
        _asleepTold = now;
        DesktopIcons.Toast("Второй спит");
    }

    private void ShutdownNetwork(string? status)
    {
        _session++;
        try { _run?.Cancel(); } catch { /* уже остановлен */ }
        try { _listener?.Stop(); } catch { /* уже закрыт */ }
        try { _udp?.Dispose(); } catch { /* уже закрыт */ }
        try { _link?.Client.Dispose(); } catch { /* уже закрыт */ }
        _listener = null;
        _udp = null;
        _link = null;
        _running = false;
        _busy = false;
        _pending?.Done.TrySetResult(false);
        _pending = null;
        OutgoingCode = null;
        Ui(() =>
        {
            StopLayoutWatch();
            _files.Stop();
            _capture.Detach();
        });
        if (status != null)
            Status = status;
        Raise();
    }

    private void Load()
    {
        try
        {
            string path = SettingsPath();
            if (!File.Exists(path))
                return;
            _settings = JsonSerializer.Deserialize<EdgeSettings>(File.ReadAllText(path), Json) ?? new EdgeSettings();
        }
        catch
        {
            _settings = new EdgeSettings();
        }
    }

    private void Save()
    {
        lock (_gate)
        {
            try
            {
                string path = SettingsPath();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string json = JsonSerializer.Serialize(_settings, Json);
                string temp = path + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, path, overwrite: true);
            }
            catch
            {
                /* диск занят: в памяти настройка уже есть */
            }
        }
    }

    private static string SettingsPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zwmenu", "edge.json");

    private void Raise()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
            Changed?.Invoke();
        else
            dispatcher.BeginInvoke(() => Changed?.Invoke());
    }

    private static void Ui(Action action)
    {
        try
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
            {
                action();
                return;
            }

            if (dispatcher.HasShutdownStarted)
                return;
            dispatcher.Invoke(action);
        }
        catch
        {
            /* окно уже закрывается */
        }
    }

    private static async Task<bool> ReadMagic(NetworkStream stream)
    {
        var got = new byte[Magic.Length];
        await ReadExact(stream, got, CancellationToken.None).ConfigureAwait(false);
        return got.AsSpan().SequenceEqual(Magic);
    }

    private async Task<byte[]?> ReadTraffic(NetworkStream stream, CancellationToken token)
    {
        await ReadExact(stream, _frameHead, token).ConfigureAwait(false);
        int len = BinaryPrimitives.ReadUInt16LittleEndian(_frameHead);
        if (len < 1)
            return null;
        if (len == 5)
        {
            await ReadExact(stream, _moveBody, token).ConfigureAwait(false);
            byte code = _moveBody[0];
            if (code == EdgeWire.MoveCode || code == EdgeWire.LayoutCode)
                return _moveBody;
            var copy = new byte[5];
            _moveBody.AsSpan().CopyTo(copy);
            return copy;
        }

        var body = new byte[len];
        await ReadExact(stream, body, token).ConfigureAwait(false);
        return body;
    }

    private async Task WriteMove(NetworkStream stream, int dx, int dy, CancellationToken token)
    {
        _movePacket[0] = 5;
        _movePacket[1] = 0;
        _movePacket[2] = EdgeWire.MoveCode;
        short sx = (short)Math.Clamp(dx, short.MinValue, short.MaxValue);
        short sy = (short)Math.Clamp(dy, short.MinValue, short.MaxValue);
        BinaryPrimitives.WriteInt16LittleEndian(_movePacket.AsSpan(3), sx);
        BinaryPrimitives.WriteInt16LittleEndian(_movePacket.AsSpan(5), sy);
        await stream.WriteAsync(_movePacket.AsMemory(0, 7), token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    private static bool PeekMove(Socket socket)
    {
        if (socket.Available < 7)
            return false;
        Span<byte> peek = stackalloc byte[3];
        try
        {
            int n = socket.Receive(peek, SocketFlags.Peek);
            return n >= 3 && (peek[0] | (peek[1] << 8)) == 5 && peek[2] == EdgeWire.MoveCode;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<byte[]?> ReadFrame(NetworkStream stream, CancellationToken token)
    {
        var head = new byte[2];
        await ReadExact(stream, head, token).ConfigureAwait(false);
        int len = BinaryPrimitives.ReadUInt16LittleEndian(head);
        if (len < 1)
            return null;
        var body = new byte[len];
        await ReadExact(stream, body, token).ConfigureAwait(false);
        return body;
    }

    private static async Task ReadExact(NetworkStream stream, byte[] buffer, CancellationToken token)
    {
        int got = 0;
        while (got < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(got, buffer.Length - got), token).ConfigureAwait(false);
            if (n == 0)
                throw new EndOfStreamException();
            got += n;
        }
    }

    private readonly byte[] _frameHead = new byte[2];
    private readonly byte[] _moveBody = new byte[5];
    private readonly byte[] _movePacket = new byte[7];
    private readonly byte[] _rxPacket = new byte[7];
    private readonly ConcurrentQueue<byte[]> _chunkPool = new();
    private readonly ConcurrentQueue<byte[]> _framePool = new();

    private byte[] RentBulk(int size)
    {
        if (size == EdgeWire.FilePacketSize && _chunkPool.TryDequeue(out var got))
            return got;
        return new byte[size];
    }

    private Task WriteBody(NetworkStream stream, byte[] body, CancellationToken token = default) =>
        WriteBody(stream, body, token, recycle: false);

    private async Task WriteBody(NetworkStream stream, byte[] body, CancellationToken token, bool recycle)
    {
        int frameLen = 2 + body.Length;
        byte[] packet;
        if (recycle && _framePool.TryDequeue(out var rented))
            packet = rented;
        else
            packet = new byte[frameLen];
        BinaryPrimitives.WriteUInt16LittleEndian(packet, (ushort)body.Length);
        body.AsSpan().CopyTo(packet.AsSpan(2));
        await stream.WriteAsync(packet.AsMemory(0, frameLen), token).ConfigureAwait(false);
        if (!recycle)
            return;
        if (_chunkPool.Count < 32)
            _chunkPool.Enqueue(body);
        if (_framePool.Count < 32)
            _framePool.Enqueue(packet);
    }

    private IPAddress[] CachedBroadcasts()
    {
        long now = Environment.TickCount64;
        if (_broadcasts != null && now - _broadcastsAt < 8000)
            return _broadcasts;
        var list = new List<IPAddress>(8);
        foreach (var address in Broadcasts())
        {
            bool seen = false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Equals(address))
                {
                    seen = true;
                    break;
                }
            }

            if (!seen)
                list.Add(address);
        }

        _broadcasts = list.ToArray();
        _broadcastsAt = now;
        return _broadcasts;
    }

    private static IEnumerable<IPAddress> Broadcasts()
    {
        yield return IPAddress.Broadcast;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
                continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;
            foreach (var uni in nic.GetIPProperties().UnicastAddresses)
            {
                if (uni.Address.AddressFamily != AddressFamily.InterNetwork || uni.IPv4Mask == null)
                    continue;
                byte[] ip = uni.Address.GetAddressBytes();
                byte[] mask = uni.IPv4Mask.GetAddressBytes();
                if (ip.Length != 4 || mask.Length != 4)
                    continue;
                var broadcast = new byte[4];
                for (int i = 0; i < 4; i++)
                    broadcast[i] = (byte)(ip[i] | ~mask[i]);
                yield return new IPAddress(broadcast);
            }
        }
    }

    private static List<string> ReadAddresses()
    {
        var list = new List<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
                continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;
            foreach (var uni in nic.GetIPProperties().UnicastAddresses)
            {
                if (uni.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(uni.Address))
                    list.Add(uni.Address.ToString());
            }
        }

        return list;
    }

    private static byte[] RandomBytes(int n)
    {
        var data = new byte[n];
        System.Security.Cryptography.RandomNumberGenerator.Fill(data);
        return data;
    }

    private static string FormatCode(string code) =>
        code.Length == 6 ? code[..3] + " " + code[3..] : code;

    private sealed class Link
    {
        public Link(TcpClient client, NetworkStream stream, int gen)
        {
            Client = client;
            Stream = stream;
            Gen = gen;
            LastRx = Environment.TickCount64;
        }

        public TcpClient Client { get; }
        public NetworkStream Stream { get; }
        public int Gen { get; }
        public CancellationTokenSource Stop { get; } = new();
        public long LastRx;
    }

    private sealed class EdgeSettings
    {
        public bool Armed { get; set; }
        public string? Token { get; set; }
        public string? PeerName { get; set; }
        public string? PeerHost { get; set; }
        public int PeerPort { get; set; } = TcpPort;
        public bool PeerOnRight { get; set; } = true;
        public bool MouseCross { get; set; } = true;

        [JsonIgnore]
        public byte[]? TokenBytes
        {
            get
            {
                if (string.IsNullOrEmpty(Token))
                    return null;
                try
                {
                    var data = Convert.FromBase64String(Token);
                    return data.Length == 16 ? data : null;
                }
                catch
                {
                    return null;
                }
            }
        }
    }
}

static class EdgeWire
{
    public const byte MoveCode = 1;
    public const byte ButtonCode = 2;
    public const byte WheelCode = 3;
    public const byte KeyCode = 4;
    public const byte EnterCode = 5;
    public const byte BackCode = 6;
    public const byte PingCode = 7;
    public const byte PongCode = 8;
    public const byte LayoutCode = 13;
    public const byte FileListCode = 14;
    public const int FileChunkSize = 48 * 1024;
    public const int FilePacketSize = 17 + FileChunkSize;
    public const byte FileChunkCode = 15;
    public const byte FileEndCode = 16;
    public const byte ClipOpenCode = 17;
    public const byte ClipChunkCode = 18;
    public const byte ClipEndCode = 19;
    public const byte HomeCode = 20;
    public const byte CarryCode = 21;
    public const byte CarryCommitCode = 22;
    public const byte WorkshopCode = 23;
    public const byte ShotCode = 24;
    public const byte SeatPolicyCode = 25;
    public const byte SeatInfoCode = 26;
    public const byte DenyCode = 12;
    public const byte AcceptCode = 11;

    public static byte[] Move(int dx, int dy)
    {
        var body = new byte[5];
        body[0] = MoveCode;
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(1), (short)Math.Clamp(dx, short.MinValue, short.MaxValue));
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(3), (short)Math.Clamp(dy, short.MinValue, short.MaxValue));
        return body;
    }

    public static byte[] Button(byte id, bool down) => new byte[] { ButtonCode, id, down ? (byte)1 : (byte)0 };

    public static byte[] Wheel(short delta)
    {
        var body = new byte[3];
        body[0] = WheelCode;
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(1), delta);
        return body;
    }

    public static byte[] Key(int vk, int scan, bool down, bool extended)
    {
        var body = new byte[7];
        body[0] = KeyCode;
        body[1] = down ? (byte)1 : (byte)0;
        body[2] = extended ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(3), (ushort)vk);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(5), (ushort)scan);
        return body;
    }

    public static byte[] Enter(int yRatio)
    {
        var body = new byte[3];
        body[0] = EnterCode;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), (ushort)Math.Clamp(yRatio, 0, 10000));
        return body;
    }

    public static byte[] Back(int yRatio)
    {
        var body = new byte[3];
        body[0] = BackCode;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), (ushort)Math.Clamp(yRatio, 0, 10000));
        return body;
    }

    public static byte[] Layout(uint hkl)
    {
        var body = new byte[5];
        body[0] = LayoutCode;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1), hkl);
        return body;
    }

    public static byte[] Home() => new byte[] { HomeCode };

    public static byte[] Carry(string label)
    {
        string text = string.IsNullOrWhiteSpace(label) ? "Файл" : label.Trim();
        if (text.Length > 80)
            text = text[..80];
        byte[] raw = Encoding.UTF8.GetBytes(text);
        var body = new byte[2 + raw.Length];
        body[0] = CarryCode;
        body[1] = 1;
        raw.CopyTo(body.AsSpan(2));
        return body;
    }

    public static byte[] CarryEnd() => new byte[] { CarryCode, 0 };

    public static byte[] CarryCommit() => new byte[] { CarryCommitCode };
    public static byte[] Ping() => new byte[] { PingCode };
    public static byte[] Pong() => new byte[] { PongCode };
    public static byte[] Shot() => new byte[] { ShotCode };
    public static byte[] Deny() => new byte[] { DenyCode };

    public static byte[] Accept(byte[] token)
    {
        var body = new byte[17];
        body[0] = AcceptCode;
        token.AsSpan(0, 16).CopyTo(body.AsSpan(1));
        return body;
    }

    public static byte[] Hello(bool peerOnRight, string name, byte[]? token, string code)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(10);
        ms.WriteByte(peerOnRight ? (byte)1 : (byte)0);
        Put(ms, Encoding.UTF8.GetBytes(name));
        Put(ms, token ?? Array.Empty<byte>());
        Put(ms, Encoding.ASCII.GetBytes(code));
        return ms.ToArray();
    }

    public static bool TryHello(byte[] body, out bool peerOnRight, out string name, out byte[] token, out string code)
    {
        peerOnRight = true;
        name = "";
        token = Array.Empty<byte>();
        code = "";
        if (body.Length < 2 || body[0] != 10)
            return false;
        peerOnRight = body[1] != 0;
        int i = 2;
        if (!Take(body, ref i, out var nameBytes))
            return false;
        if (!Take(body, ref i, out token))
            return false;
        if (!Take(body, ref i, out var codeBytes))
            return false;
        name = Encoding.UTF8.GetString(nameBytes);
        code = Encoding.ASCII.GetString(codeBytes);
        return name.Length > 0;
    }

    private static void Put(MemoryStream ms, byte[] data)
    {
        int n = Math.Min(data.Length, 255);
        ms.WriteByte((byte)n);
        ms.Write(data, 0, n);
    }

    private static bool Take(byte[] body, ref int i, out byte[] data)
    {
        data = Array.Empty<byte>();
        if (i >= body.Length)
            return false;
        int n = body[i++];
        if (i + n > body.Length)
            return false;
        data = body[i..(i + n)];
        i += n;
        return true;
    }
}
