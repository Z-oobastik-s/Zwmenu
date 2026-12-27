using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Zwmenu.Thumbs;

namespace Zwmenu.Services;

/// <summary>
/// Открытие текстовых файлов, скриптов и схем из проводника.
/// Программа появляется в «Открыть с помощью» и в пункте «Открыть через Zwmenu».
/// Двойной щелчок по bat как и раньше запускает файл, связь по умолчанию не забираем.
/// </summary>
public static class CodeOpen
{
    const string PipeName = "Zwmenu.CodeEdit";
    const string ProgId = "Zwmenu.Code";
    static CancellationTokenSource? _cts;

    public static bool TakeRequest(string[] args)
    {
        bool empty = WantsEmpty(args);
        if (!empty && !TryArg(args, out _))
            return false;
        string path = "";
        if (!empty)
            TryArg(args, out path);
        if (!SeatLock.Allowed())
        {
            Environment.Exit(0);
            return true;
        }
        WindowFront.AllowOthers();
        if (!HandOff(path))
            return false;
        Environment.Exit(0);
        return true;
    }

    public static void StartListen()
    {
        if (_cts != null)
            return;
        _cts = new CancellationTokenSource();
        _ = Listen(_cts.Token);
    }

    public static void StartServer()
    {
        Install();
        StartListen();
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
        if (TryArg(args, out string path))
        {
            Zwmenu.Overlay.CodeEditorWindow.ShowPath(path);
            return;
        }
        if (WantsEmpty(args))
            Zwmenu.Overlay.CodeEditorWindow.ShowEmpty();
    }

    public static void Install()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
                return;
            string? dir = Path.GetDirectoryName(exe);
            string editor = string.IsNullOrEmpty(dir) ? "" : Path.Combine(dir, "ZwmenuEditor.exe");
            bool hasEditor = editor.Length > 0 && File.Exists(editor);
            string command = hasEditor ? "\"" + editor + "\" \"%1\"" : Command(exe);
            string icon = hasEditor ? editor + ",0" : exe + ",0";
            bool changed = false;
            using (var prog = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ProgId))
            {
                changed |= Set(prog, "", "Редактор Zwmenu");
                changed |= Set(prog, "DefaultIcon", icon);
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

            if (hasEditor)
            {
                using var editorApp = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Applications\ZwmenuEditor.exe");
                changed |= Set(editorApp, "FriendlyAppName", "Редактор Zwmenu");
                using var editorTypes = editorApp?.CreateSubKey("SupportedTypes");
                foreach (string ext in CodeFiles.Extensions)
                    changed |= Set(editorTypes, ext, "");
                using var editorOpen = editorApp?.CreateSubKey(@"shell\open\command");
                changed |= Set(editorOpen, "", "\"" + editor + "\" \"%1\"");
            }

            foreach (string ext in CodeFiles.Extensions)
            {
                using var openWith = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ext + @"\OpenWithProgids");
                changed |= Set(openWith, ProgId, "");
                using var listed = Registry.CurrentUser.CreateSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\" + ext + @"\OpenWithProgids");
                changed |= Set(listed, ProgId, "");
            }

            changed |= PutVerb(@"*", command, icon);
            changed |= PutVerb(@"Directory", DirCommand(hasEditor, editor, exe), icon);
            changed |= PutVerb(@"Directory\Background", BgCommand(hasEditor, editor, exe), icon);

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
        string sample = WriteTemp(".txt", "ok");
        if (!TryArg(new[] { sample }, out string loose) || !string.Equals(loose, Path.GetFullPath(sample), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("путь");
        if (!WantsEmpty(new[] { "--editor" }))
            throw new InvalidOperationException("пустой");
        if (!CodeFiles.CanOpen(WriteTemp(".yml", "ok: true")))
            throw new InvalidOperationException("yml");
        if (CodeFiles.LanguageOf("plugin.yml") != "yaml" || CodeFiles.LanguageOf("a.litematic") != "litematic")
            throw new InvalidOperationException("язык");
        string bat = WriteTemp(".bat", "@echo off");
        if (!TryArg(new[] { bat }, out string batPath) || !string.Equals(batPath, Path.GetFullPath(bat), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("bat");
        if (!CodeFiles.CanEdit(bat))
            throw new InvalidOperationException("правка bat");
        string dir = Path.Combine(Path.GetTempPath(), "zwmenu code dir");
        Directory.CreateDirectory(dir);
        if (!TryArg(new[] { dir }, out string folder) || !string.Equals(folder, Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("папка");
    }

    static string Command(string exe) => "\"" + exe + "\" --edit \"%1\"";

    static string DirCommand(bool hasEditor, string editor, string exe) =>
        hasEditor ? "\"" + editor + "\" \"%1\"" : "\"" + exe + "\" --edit \"%1\"";

    static string BgCommand(bool hasEditor, string editor, string exe) =>
        hasEditor ? "\"" + editor + "\" \"%V\"" : "\"" + exe + "\" --edit \"%V\"";

    static bool PutVerb(string classPath, string command, string icon)
    {
        bool changed = false;
        using var verb = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + classPath + @"\shell\Zwmenu.Open");
        changed |= Set(verb, "", "Открыть через Zwmenu");
        changed |= Set(verb, "MUIVerb", "Открыть через Zwmenu");
        changed |= Set(verb, "Icon", icon);
        changed |= Set(verb, "Position", "Top");
        using var cmd = verb?.CreateSubKey("command");
        changed |= Set(cmd, "", command);
        return changed;
    }

    static string WriteTemp(string ext, string text)
    {
        string path = Path.Combine(Path.GetTempPath(), "zwmenu-code" + ext);
        File.WriteAllText(path, text);
        return path;
    }

    public static bool Wants(string[] args) => WantsEmpty(args) || TryArg(args, out _);

    public static bool WantsEmpty(string[] args)
    {
        if (TryArg(args, out _))
            return false;
        foreach (string arg in args)
        {
            if (string.Equals(arg, "--editor", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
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
            return path.Length > 0;
        }

        var loose = args.Where(a => a.Length > 0 && !a.StartsWith('-')).Select(a => a.Trim().Trim('"')).ToList();
        if (loose.Count == 0)
            return false;
        string joined = string.Join(" ", loose);
        if (AcceptLoose(joined))
        {
            path = Path.GetFullPath(joined);
            return true;
        }
        foreach (string one in loose)
        {
            if (!AcceptLoose(one))
                continue;
            path = Path.GetFullPath(one);
            return true;
        }
        return false;
    }

    static bool AcceptLoose(string candidate)
    {
        if (candidate.Length == 0)
            return false;
        if (Directory.Exists(candidate))
            return true;
        if (!File.Exists(candidate))
            return false;
        if (PhotoCodec.IsImagePath(candidate) || VideoOpen.IsVideoPath(candidate) || MusicOpen.IsMusicPath(candidate))
            return false;
        return true;
    }

    static bool HandOff(string path)
    {
        if (TrySend(path))
            return true;
        if (!OtherHostRunning())
            return false;
        for (int i = 0; i < 80; i++)
        {
            Thread.Sleep(150);
            if (TrySend(path))
                return true;
            if (!OtherHostRunning())
                return false;
        }
        return false;
    }

    static bool OtherHostRunning()
    {
        int self = Environment.ProcessId;
        foreach (var proc in Process.GetProcessesByName("Zwmenu"))
        {
            try
            {
                if (proc.Id != self)
                    return true;
            }
            finally
            {
                proc.Dispose();
            }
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
                if (path.Length == 0)
                    Zwmenu.Overlay.CodeEditorWindow.ShowEmpty();
                else
                    Zwmenu.Overlay.CodeEditorWindow.ShowPath(path);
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
