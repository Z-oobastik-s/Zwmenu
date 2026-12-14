using System.Text;

namespace Zwmenu.Services;

/// <summary>
/// Список папок и снимок файлов со второго компьютера.
/// Старая сборка эти кадры пропускает, поэтому там тоже нужно обновление.
/// </summary>
static class FolderPeer
{
    public const byte ListAsk = 15;
    public const byte ListReply = 16;
    public const byte SnapAsk = 17;
    public const byte SnapPart = 18;
    public const byte SnapEnd = 19;
    public const byte BlobAsk = 20;
    public const byte BlobPart = 21;
    public const byte BlobEnd = 22;
    public const byte PushAsk = 23;
    public const byte PushReady = 24;
    public const byte PushPart = 25;
    public const byte PushDone = 26;
    public const byte PullAsk = 27;
    public const byte PullPart = 28;

    const int Part = 40_000;
    const long MaxCopy = 512L * 1024 * 1024;

    static readonly object Gate = new();
    static int _next;
    static int _serve;
    static int _listToken;
    static TaskCompletionSource<string?>? _listWait;
    static int _snapToken;
    static MemoryStream? _snapBuf;
    static TaskCompletionSource<FolderCompare.Tree?>? _snapWait;
    static int _blobToken;
    static MemoryStream? _blobBuf;
    static TaskCompletionSource<byte[]?>? _blobWait;
    static int _ioToken;
    static TaskCompletionSource<int>? _ioWait;
    static TaskCompletionSource<PullSlice?>? _pullWait;
    static int _pullToken;
    static int _inToken;
    static FileStream? _in;
    static string _inTemp = "";
    static string _inFinal = "";
    static long _inLeft;
    static long _inTicks;

    public static void Handle(byte[] body)
    {
        if (body.Length < 6)
            return;
        byte verb = body[1];
        int token = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(2));
        var rest = body.AsSpan(6);
        switch (verb)
        {
            case ListAsk:
                ServeList(token, Encoding.UTF8.GetString(rest));
                break;
            case ListReply:
                FinishList(token, rest);
                break;
            case SnapAsk:
                ServeSnap(token, Encoding.UTF8.GetString(rest));
                break;
            case SnapPart:
                TakeSnap(token, rest);
                break;
            case SnapEnd:
                FinishSnap(token, rest);
                break;
            case BlobAsk:
                ServeBlob(token, Encoding.UTF8.GetString(rest));
                break;
            case BlobPart:
                TakeBlob(token, rest);
                break;
            case BlobEnd:
                FinishBlob(token, rest);
                break;
            case PushAsk:
                ServePushAsk(token, rest);
                break;
            case PushReady:
                SignalIo(token, rest);
                break;
            case PushPart:
                ServePushPart(token, rest);
                break;
            case PushDone:
                ServePushDone(token);
                break;
            case PullAsk:
                ServePull(token, rest);
                break;
            case PullPart:
                TakePull(token, rest);
                break;
        }
    }

    public static Task<string?> ListAsync(string path, CancellationToken cancel) =>
        WaitList(path, cancel);

    public static Task<FolderCompare.Tree?> SnapAsync(string path, CancellationToken cancel)
    {
        if (!EdgeShareService.Shared.Linked)
            return Task.FromResult<FolderCompare.Tree?>(null);
        int token = Interlocked.Increment(ref _next);
        var wait = new TaskCompletionSource<FolderCompare.Tree?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (Gate)
        {
            _snapWait?.TrySetResult(null);
            _snapToken = token;
            _snapBuf = new MemoryStream();
            _snapWait = wait;
        }

        if (!Send(SnapAsk, token, Encoding.UTF8.GetBytes(path ?? "")))
        {
            wait.TrySetResult(null);
            return Task.FromResult<FolderCompare.Tree?>(null);
        }

        return WithTimeout(wait, cancel, TimeSpan.FromSeconds(180));
    }

    public static Task<byte[]?> BlobAsync(string root, string rel, string entry, CancellationToken cancel)
    {
        if (!EdgeShareService.Shared.Linked)
            return Task.FromResult<byte[]?>(null);
        int token = Interlocked.Increment(ref _next);
        var wait = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (Gate)
        {
            _blobWait?.TrySetResult(null);
            _blobToken = token;
            _blobBuf = new MemoryStream();
            _blobWait = wait;
        }

        string key = root + "\n" + rel + "\n" + entry;
        if (!Send(BlobAsk, token, Encoding.UTF8.GetBytes(key)))
        {
            wait.TrySetResult(null);
            return Task.FromResult<byte[]?>(null);
        }

        return WithTimeout(wait, cancel, TimeSpan.FromSeconds(20));
    }

    static Task<string?> WaitList(string path, CancellationToken cancel)
    {
        if (!EdgeShareService.Shared.Linked)
            return Task.FromResult<string?>(null);
        int token = Interlocked.Increment(ref _next);
        var wait = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (Gate)
        {
            _listWait?.TrySetResult(null);
            _listToken = token;
            _listWait = wait;
        }

        if (!Send(ListAsk, token, Encoding.UTF8.GetBytes(path ?? "")))
        {
            wait.TrySetResult(null);
            return Task.FromResult<string?>(null);
        }

        return WithTimeout(wait, cancel, TimeSpan.FromSeconds(12));
    }

    static async Task<T?> WithTimeout<T>(TaskCompletionSource<T?> wait, CancellationToken cancel, TimeSpan time) where T : class
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            linked.CancelAfter(time);
            return await wait.Task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    static void ServeList(int token, string path)
    {
        Task.Run(() =>
        {
            byte status = 0;
            string text;
            try
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    text = string.Join('\n', DriveInfo.GetDrives().Where(drive => drive.IsReady).Select(drive => drive.Name));
                }
                else
                {
                    string full = Path.GetFullPath(path);
                    if (!Directory.Exists(full))
                    {
                        status = 1;
                        text = "Папка не найдена";
                    }
                    else
                    {
                        text = string.Join('\n', Directory.EnumerateDirectories(full)
                            .Select(Path.GetFileName)
                            .Where(name => !string.IsNullOrEmpty(name))
                            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                            .Take(400)!);
                    }
                }
            }
            catch
            {
                status = 1;
                text = "Папка не открылась";
            }

            var raw = Encoding.UTF8.GetBytes(text);
            if (raw.Length > 30_000)
                raw = raw.AsSpan(0, 30_000).ToArray();
            var rest = new byte[1 + raw.Length];
            rest[0] = status;
            raw.CopyTo(rest, 1);
            Send(ListReply, token, rest);
        });
    }

    static void FinishList(int token, ReadOnlySpan<byte> rest)
    {
        if (rest.Length < 1)
            return;
        byte status = rest[0];
        string text = Encoding.UTF8.GetString(rest.Slice(1));
        TaskCompletionSource<string?>? wait;
        lock (Gate)
        {
            if (token != _listToken)
                return;
            wait = _listWait;
            _listWait = null;
        }

        wait?.TrySetResult(status == 0 ? text : null);
    }

    static void ServeSnap(int token, string path)
    {
        int job = Interlocked.Increment(ref _serve);
        Task.Run(() =>
        {
            FolderCompare.Tree tree;
            try
            {
                if (string.IsNullOrWhiteSpace(path))
                    tree = new FolderCompare.Tree { Error = "Путь пустой" };
                else
                    tree = FolderCompare.Scan(path, CancellationToken.None, null, () => Volatile.Read(ref _serve) == job);
            }
            catch
            {
                tree = new FolderCompare.Tree { Error = "Папка не открылась" };
            }

            if (Volatile.Read(ref _serve) != job)
                return;
            if (tree.Error.Length > 0)
            {
                SendEnd(token, 1, tree.Error);
                return;
            }

            byte[] pack;
            try { pack = FolderCompare.Pack(tree); }
            catch
            {
                SendEnd(token, 1, "Ответ не собрался");
                return;
            }

            if (pack.Length > 12_000_000)
            {
                SendEnd(token, 1, "Папка слишком большая");
                return;
            }

            for (int i = 0; i < pack.Length; i += Part)
            {
                if (Volatile.Read(ref _serve) != job)
                    return;
                int n = Math.Min(Part, pack.Length - i);
                var slice = new byte[n];
                pack.AsSpan(i, n).CopyTo(slice);
                if (!Send(SnapPart, token, slice))
                    return;
            }

            SendEnd(token, 0, "");
        });
    }

    static void TakeSnap(int token, ReadOnlySpan<byte> rest)
    {
        lock (Gate)
        {
            if (token != _snapToken || _snapBuf == null)
                return;
            _snapBuf.Write(rest);
        }
    }

    static void FinishSnap(int token, ReadOnlySpan<byte> rest)
    {
        byte status = rest.Length > 0 ? rest[0] : (byte)1;
        string message = rest.Length > 1 ? Encoding.UTF8.GetString(rest.Slice(1)) : "";
        TaskCompletionSource<FolderCompare.Tree?>? wait;
        byte[] buf;
        lock (Gate)
        {
            if (token != _snapToken)
                return;
            buf = _snapBuf?.ToArray() ?? Array.Empty<byte>();
            wait = _snapWait;
            _snapWait = null;
            _snapBuf = null;
        }

        FolderCompare.Tree? tree;
        if (status == 0 && buf.Length > 0)
        {
            try { tree = FolderCompare.Unpack(buf); }
            catch { tree = new FolderCompare.Tree { Error = "Ответ битый" }; }
        }
        else
            tree = new FolderCompare.Tree { Error = message.Length > 0 ? message : "Второй компьютер не открыл папку" };

        wait?.TrySetResult(tree);
    }

    static void ServeBlob(int token, string key)
    {
        Task.Run(() =>
        {
            string[] parts = key.Split('\n');
            if (parts.Length < 2)
            {
                Send(BlobEnd, token, new byte[] { 1 });
                return;
            }

            string root = parts[0];
            string rel = parts[1];
            string entry = parts.Length > 2 ? parts[2] : "";
            byte[]? data = null;
            try
            {
                if (entry.Length > 0)
                {
                    string full = FolderCompare.ToFull(root, rel);
                    data = FolderCompare.ReadEntry(full, entry);
                }
                else
                {
                    string full = FolderCompare.ToFull(root, rel);
                    var info = new FileInfo(full);
                    if (info.Exists && info.Length <= 1_000_000)
                        data = File.ReadAllBytes(full);
                }
            }
            catch
            {
                data = null;
            }

            if (data == null)
            {
                Send(BlobEnd, token, new byte[] { 1 });
                return;
            }

            for (int i = 0; i < data.Length; i += Part)
            {
                int n = Math.Min(Part, data.Length - i);
                var slice = new byte[n];
                data.AsSpan(i, n).CopyTo(slice);
                if (!Send(BlobPart, token, slice))
                    return;
            }

            Send(BlobEnd, token, new byte[] { 0 });
        });
    }

    static void TakeBlob(int token, ReadOnlySpan<byte> rest)
    {
        lock (Gate)
        {
            if (token != _blobToken || _blobBuf == null)
                return;
            _blobBuf.Write(rest);
        }
    }

    static void FinishBlob(int token, ReadOnlySpan<byte> rest)
    {
        byte status = rest.Length > 0 ? rest[0] : (byte)1;
        TaskCompletionSource<byte[]?>? wait;
        byte[] buf;
        lock (Gate)
        {
            if (token != _blobToken)
                return;
            buf = _blobBuf?.ToArray() ?? Array.Empty<byte>();
            wait = _blobWait;
            _blobWait = null;
            _blobBuf = null;
        }

        wait?.TrySetResult(status == 0 ? buf : null);
    }

    static void SendEnd(int token, byte status, string message)
    {
        var msg = Encoding.UTF8.GetBytes(message ?? "");
        if (msg.Length > 400)
            msg = msg.AsSpan(0, 400).ToArray();
        var rest = new byte[1 + msg.Length];
        rest[0] = status;
        msg.CopyTo(rest, 1);
        Send(SnapEnd, token, rest);
    }

    static bool Send(byte verb, int token, byte[] rest)
    {
        var body = new byte[4 + rest.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(body, token);
        rest.CopyTo(body, 4);
        return WorkshopHub.Send(verb, body);
    }

    public sealed class PullSlice
    {
        public int Status;
        public byte[] Bytes = Array.Empty<byte>();
        public long Ticks;
        public string Message = "";
    }

    /// <summary>Записать локальный файл в папку на втором компьютере.</summary>
    public static async Task<string?> PushAsync(string remoteRoot, string rel, string localFile, CancellationToken cancel)
    {
        if (!EdgeShareService.Shared.Linked)
            return "нет связи";
        FileInfo info;
        try { info = new FileInfo(localFile); }
        catch { return "файла нет"; }
        if (!info.Exists)
            return "файла нет";
        if (info.Length > MaxCopy)
            return "слишком большой";

        int token = BeginIo();
        var path = Encoding.UTF8.GetBytes(remoteRoot + "\n" + rel);
        var head = new byte[16 + path.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(head, info.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(head.AsSpan(8), info.LastWriteTimeUtc.Ticks);
        path.CopyTo(head, 16);
        var wait = Fresh(token);
        if (!Send(PushAsk, token, head))
            return "не отправилось";
        if (await WaitCode(wait, cancel) != 0)
            return "там не приняли";

        var buf = new byte[Part];
        using var stream = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        int read;
        while ((read = stream.Read(buf, 0, buf.Length)) > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var slice = new byte[read];
            Buffer.BlockCopy(buf, 0, slice, 0, read);
            wait = Fresh(token);
            if (!Send(PushPart, token, slice))
                return "обрыв";
            if (await WaitCode(wait, cancel) != 0)
                return "там не записалось";
        }

        wait = Fresh(token);
        if (!Send(PushDone, token, Array.Empty<byte>()))
            return "обрыв";
        return await WaitCode(wait, cancel) == 0 ? null : "там не заменилось";
    }

    /// <summary>Забрать файл со второго компьютера и положить его здесь.</summary>
    public static async Task<string?> PullAsync(string remoteRoot, string rel, string localFile, CancellationToken cancel)
    {
        if (!EdgeShareService.Shared.Linked)
            return "нет связи";
        string temp = localFile + ".zwpart";
        long ticks = 0;
        try
        {
            string? dir = Path.GetDirectoryName(localFile);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                long offset = 0;
                while (true)
                {
                    cancel.ThrowIfCancellationRequested();
                    var slice = await AskSlice(remoteRoot, rel, offset, Part, cancel);
                    if (slice == null)
                        return "не ответил";
                    if (slice.Status == 1)
                        return slice.Message.Length > 0 ? slice.Message : "не прочиталось";
                    if (slice.Status == 2)
                    {
                        ticks = slice.Ticks;
                        break;
                    }

                    stream.Write(slice.Bytes);
                    offset += slice.Bytes.Length;
                    if (offset > MaxCopy)
                        return "слишком большой";
                }
            }

            File.Move(temp, localFile, true);
            if (ticks > 0)
                File.SetLastWriteTimeUtc(localFile, new DateTime(ticks, DateTimeKind.Utc));
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return "не записалось";
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch { /* временный файл */ }
        }
    }

    static async Task<PullSlice?> AskSlice(string remoteRoot, string rel, long offset, int length, CancellationToken cancel)
    {
        int token = BeginPull();
        var path = Encoding.UTF8.GetBytes(remoteRoot + "\n" + rel);
        var head = new byte[12 + path.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(head, offset);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(8), length);
        path.CopyTo(head, 12);
        TaskCompletionSource<PullSlice?> wait;
        lock (Gate)
            wait = _pullWait!;
        if (!Send(PullAsk, token, head))
            return null;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            linked.CancelAfter(TimeSpan.FromSeconds(20));
            return await wait.Task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return null;
        }
    }

    static int BeginIo()
    {
        int token = Interlocked.Increment(ref _next);
        lock (Gate)
        {
            _ioWait?.TrySetResult(1);
            _ioToken = token;
            _ioWait = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        return token;
    }

    static TaskCompletionSource<int> Fresh(int token)
    {
        var wait = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (Gate)
        {
            if (_ioToken != token)
            {
                wait.TrySetResult(1);
                return wait;
            }

            _ioWait = wait;
        }

        return wait;
    }

    static async Task<int> WaitCode(TaskCompletionSource<int> wait, CancellationToken cancel)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            linked.CancelAfter(TimeSpan.FromSeconds(20));
            return await wait.Task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return 1;
        }
    }

    static int BeginPull()
    {
        int token = Interlocked.Increment(ref _next);
        lock (Gate)
        {
            _pullWait?.TrySetResult(null);
            _pullToken = token;
            _pullWait = new TaskCompletionSource<PullSlice?>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        return token;
    }

    static void SignalIo(int token, ReadOnlySpan<byte> rest)
    {
        int status = rest.Length > 0 ? rest[0] : 1;
        TaskCompletionSource<int>? wait;
        lock (Gate)
        {
            if (token != _ioToken)
                return;
            wait = _ioWait;
        }

        wait?.TrySetResult(status);
    }

    static void ServePushAsk(int token, ReadOnlySpan<byte> rest)
    {
        CloseIn(delete: true);
        _inToken = token;
        if (rest.Length < 16)
        {
            ReplyPush(token, 1);
            return;
        }

        long size = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(rest);
        long ticks = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(rest.Slice(8));
        string text = Encoding.UTF8.GetString(rest.Slice(16));
        int cut = text.IndexOf('\n');
        if (cut <= 0 || size < 0 || size > MaxCopy)
        {
            ReplyPush(token, 1);
            return;
        }

        try
        {
            string full = FolderCompare.ToFull(text[..cut], text[(cut + 1)..]);
            string? dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string temp = full + ".zwpart";
            _inFinal = full;
            _inTemp = temp;
            _inLeft = size;
            _inTicks = ticks;
            _in = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None);
            ReplyPush(token, 0);
        }
        catch
        {
            CloseIn(delete: true);
            ReplyPush(token, 1);
        }
    }

    static void ServePushPart(int token, ReadOnlySpan<byte> rest)
    {
        try
        {
            if (token != _inToken || _in == null || rest.Length > _inLeft)
            {
                CloseIn(delete: true);
                ReplyPush(token, 1);
                return;
            }

            _in.Write(rest);
            _inLeft -= rest.Length;
            ReplyPush(token, 0);
        }
        catch
        {
            CloseIn(delete: true);
            ReplyPush(token, 1);
        }
    }

    static void ServePushDone(int token)
    {
        try
        {
            if (token != _inToken || _in == null || _inLeft != 0)
            {
                CloseIn(delete: true);
                ReplyPush(token, 1);
                return;
            }

            _in.Dispose();
            _in = null;
            File.Move(_inTemp, _inFinal, true);
            if (_inTicks > 0)
                File.SetLastWriteTimeUtc(_inFinal, new DateTime(_inTicks, DateTimeKind.Utc));
            _inTemp = "";
            ReplyPush(token, 0);
        }
        catch
        {
            CloseIn(delete: true);
            ReplyPush(token, 1);
        }
    }

    static void ReplyPush(int token, byte status) => Send(PushReady, token, new[] { status });

    static void CloseIn(bool delete)
    {
        try { _in?.Dispose(); } catch { /* поток */ }
        _in = null;
        if (delete && _inTemp.Length > 0)
        {
            try { if (File.Exists(_inTemp)) File.Delete(_inTemp); } catch { /* временный файл */ }
        }

        _inTemp = "";
        _inLeft = 0;
    }

    static void ServePull(int token, ReadOnlySpan<byte> rest)
    {
        if (rest.Length < 12)
        {
            Send(PullPart, token, new[] { (byte)1 });
            return;
        }

        long offset = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(rest);
        int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(rest.Slice(8));
        if (length < 1 || length > Part)
            length = Part;
        string text = Encoding.UTF8.GetString(rest.Slice(12));
        int cut = text.IndexOf('\n');
        if (cut <= 0 || offset < 0)
        {
            Send(PullPart, token, new[] { (byte)1 });
            return;
        }

        try
        {
            string full = FolderCompare.ToFull(text[..cut], text[(cut + 1)..]);
            if (!File.Exists(full))
            {
                var miss = Encoding.UTF8.GetBytes("файла нет");
                var pack = new byte[1 + miss.Length];
                pack[0] = 1;
                miss.CopyTo(pack, 1);
                Send(PullPart, token, pack);
                return;
            }

            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long ticks = File.GetLastWriteTimeUtc(full).Ticks;
            if (offset >= stream.Length)
            {
                var end = new byte[9];
                end[0] = 2;
                System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(end.AsSpan(1), ticks);
                Send(PullPart, token, end);
                return;
            }

            stream.Seek(offset, SeekOrigin.Begin);
            var data = new byte[length];
            int n = stream.Read(data, 0, data.Length);
            if (n <= 0)
            {
                var end = new byte[9];
                end[0] = 2;
                System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(end.AsSpan(1), ticks);
                Send(PullPart, token, end);
                return;
            }

            var body = new byte[1 + n];
            body[0] = 0;
            data.AsSpan(0, n).CopyTo(body.AsSpan(1));
            Send(PullPart, token, body);
        }
        catch
        {
            Send(PullPart, token, new[] { (byte)1 });
        }
    }

    static void TakePull(int token, ReadOnlySpan<byte> rest)
    {
        TaskCompletionSource<PullSlice?>? wait;
        lock (Gate)
        {
            if (token != _pullToken)
                return;
            wait = _pullWait;
            _pullWait = null;
        }

        if (wait == null || rest.Length < 1)
        {
            wait?.TrySetResult(null);
            return;
        }

        var slice = new PullSlice { Status = rest[0] };
        if (slice.Status == 0)
            slice.Bytes = rest.Slice(1).ToArray();
        else if (slice.Status == 2 && rest.Length >= 9)
            slice.Ticks = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(rest.Slice(1));
        else if (slice.Status == 1 && rest.Length > 1)
            slice.Message = Encoding.UTF8.GetString(rest.Slice(1));
        wait.TrySetResult(slice);
        _ = token;
    }
}
