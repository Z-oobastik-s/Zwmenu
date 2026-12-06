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

    const int Part = 40_000;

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

        return WithTimeout(wait, cancel, TimeSpan.FromSeconds(90));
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
}
