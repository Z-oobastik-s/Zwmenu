using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Zwmenu.Services;

/// <summary>
/// Открытие текстовых файлов и схем из проводника.
/// Программа появляется в «Открыть с помощью», чужие связи по умолчанию не забирает.
/// </summary>
public static class CodeOpen
{
    const string PipeName = "Zwmenu.CodeEdit";
    const string ProgId = "Zwmenu.Code";
    static CancellationTokenSource? _cts;

    public static bool TakeRequest(string[] args)
    {
        if (!TryArg(args, out string path))
            return false;
        if (!SeatLock.Allowed())
        {
            Environment.Exit(0);
            return true;
        }
        WindowFront.AllowOthers();
        if (!TrySend(path))
            return false;
        Environment.Exit(0);
        return true;
    }

    public static void StartServer()
    {
        Install();
        _cts = new CancellationTokenSource();
        _ = Listen(_cts.Token);
    }

    public static void StopServer()
    {
        try { _cts?.Cancel(); }
        catch { /* уже остановлен */ }
    }

    public static void OpenFromArgs(string[] args)
    {
        if (!SeatLock.Allowed())
            return;
        if (!TryArg(args, out string path))
            return;
        Zwmenu.Overlay.CodeEditorWindow.ShowFile(path);
    }

    public static void Install()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
                return;
            string command = Command(exe);
            bool changed = false;
            using (var prog = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ProgId))
            {
                changed |= Set(prog, "", "Редактор Zwmenu");
                changed |= Set(prog, "DefaultIcon", exe + ",0");
                using var open = prog?.CreateSubKey(@"shell\open\command");
                changed |= Set(open, "", command);
            }

            using (var app = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Applications\Zwmenu.exe"))
            {
                changed |= Set(app, "FriendlyAppName", "Zwmenu");
                using var types = app?.CreateSubKey("SupportedTypes");
                foreach (string ext in CodeFiles.Extensions)
                    changed |= Set(types, ext, "");
            }

            foreach (string ext in CodeFiles.Extensions)
            {
                using var openWith = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ext + @"\OpenWithProgids");
                changed |= Set(openWith, ProgId, "");
                using var listed = Registry.CurrentUser.CreateSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\" + ext + @"\OpenWithProgids");
                changed |= Set(listed, ProgId, "");
            }

            if (changed)
                SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch
        {
            // Список откроется при следующем запуске.
        }
    }

    public static void OfferDefault(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;
        var info = new OpenAsInfo { File = path, Class = "", Flags = 1 | 2 | 4 };
        SHOpenWithDialog(IntPtr.Zero, ref info);
    }

    public static void SelfCheck()
    {
        if (!Command("C:\\Zwmenu\\Zwmenu.exe").Contains("--edit", StringComparison.Ordinal))
            throw new InvalidOperationException("команда");
        if (!CodeFiles.CanOpen(WriteTemp(".yml", "ok: true")))
            throw new InvalidOperationException("yml");
        if (CodeFiles.LanguageOf("plugin.yml") != "yaml" || CodeFiles.LanguageOf("a.litematic") != "litematic")
            throw new InvalidOperationException("язык");
    }

    static string Command(string exe) => "\"" + exe + "\" --edit \"%1\"";

    static string WriteTemp(string ext, string text)
    {
        string path = Path.Combine(Path.GetTempPath(), "zwmenu-code" + ext);
        File.WriteAllText(path, text);
        return path;
    }

    public static bool TryArg(string[] args, out string path)
    {
        path = "";
        for (int i = 0; i < args.Length; i++)
        {
            if (!string.Equals(args[i], "--edit", StringComparison.OrdinalIgnoreCase))
                continue;
            if (i + 1 >= args.Length)
                return false;
            path = string.Join(" ", args.Skip(i + 1)).Trim().Trim('"');
            return path.Length > 0 && File.Exists(path);
        }
        return false;
    }

    static async Task Listen(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                if (!pipe.IsConnected)
                    continue;
                string path = ReadPacket(pipe);
                if (File.Exists(path))
                    Zwmenu.Overlay.CodeEditorWindow.ShowFile(path);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Следующий щелчок попробует ещё раз.
            }
            finally
            {
                try { pipe?.Dispose(); } catch { /* труба уже закрыта */ }
            }
        }
    }

    static bool TrySend(string path)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.None);
            pipe.Connect(700);
            WritePacket(pipe, path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    static void WritePacket(Stream stream, string text)
    {
        byte[] data = Encoding.UTF8.GetBytes(text ?? "");
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(len, data.Length);
        stream.Write(len);
        stream.Write(data);
        stream.Flush();
    }

    static string ReadPacket(Stream stream)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        ReadExact(stream, lenBuf);
        int n = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (n < 0 || n > 32_000)
            throw new InvalidDataException();
        byte[] data = new byte[n];
        ReadExact(stream, data);
        return Encoding.UTF8.GetString(data);
    }

    static void ReadExact(Stream stream, Span<byte> buf)
    {
        int got = 0;
        while (got < buf.Length)
        {
            int n = stream.Read(buf[got..]);
            if (n == 0)
                throw new EndOfStreamException();
            got += n;
        }
    }

    static bool Set(RegistryKey? key, string name, string value)
    {
        if (key == null)
            return false;
        object? current = key.GetValue(name);
        if (current is string text && text == value)
            return false;
        key.SetValue(name, value);
        return true;
    }

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHOpenWithDialog(IntPtr owner, ref OpenAsInfo info);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct OpenAsInfo
    {
        public string File;
        public string Class;
        public int Flags;
    }
}
