using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class Program
{
    const string PipeName = "Zwmenu.CodeEdit";

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            AllowSetForegroundWindow(-1);
            string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (string.IsNullOrEmpty(dir))
                return 1;
            string host = Path.Combine(dir, "Zwmenu.exe");
            string path = FindPath(args);
            bool empty = path == null && (args == null || args.Length == 0 || HasFlag(args, "--editor"));
            if (path == null && !empty)
                return 1;

            if (path != null)
            {
                if (HandOff(path))
                    return 0;
                return StartHost(host, dir, "--edit \"" + path + "\"");
            }

            if (HandOff(""))
                return 0;
            return StartHost(host, dir, "--editor");
        }
        catch
        {
            return 1;
        }
    }

    static bool HandOff(string path)
    {
        if (TrySend(path))
            return true;
        if (!HostRunning())
            return false;
        for (int i = 0; i < 80; i++)
        {
            Thread.Sleep(150);
            if (TrySend(path))
                return true;
            if (!HostRunning())
                return false;
        }
        return false;
    }

    static int StartHost(string host, string dir, string arguments)
    {
        if (!File.Exists(host))
            return 1;
        ProcessStartInfo info = new ProcessStartInfo();
        info.FileName = host;
        info.Arguments = arguments;
        info.WorkingDirectory = dir;
        info.UseShellExecute = false;
        Process.Start(info);
        return 0;
    }

    static string FindPath(string[] args)
    {
        if (args == null || args.Length == 0)
            return null;
        for (int i = 0; i < args.Length; i++)
        {
            if (!string.Equals(args[i], "--edit", StringComparison.OrdinalIgnoreCase))
                continue;
            if (i + 1 >= args.Length)
                return null;
            string joined = string.Join(" ", args, i + 1, args.Length - i - 1).Trim().Trim('"');
            return joined.Length == 0 ? null : joined;
        }

        string all = string.Join(" ", args).Trim().Trim('"');
        if (File.Exists(all) || Directory.Exists(all))
            return Path.GetFullPath(all);

        for (int i = 0; i < args.Length; i++)
        {
            string one = (args[i] ?? "").Trim().Trim('"');
            if (one.Length == 0 || one.StartsWith("-"))
                continue;
            if (File.Exists(one) || Directory.Exists(one))
                return Path.GetFullPath(one);
            return one;
        }
        return null;
    }

    static bool HasFlag(string[] args, string flag)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    static bool HostRunning()
    {
        Process[] list = Process.GetProcessesByName("Zwmenu");
        bool found = list.Length > 0;
        for (int i = 0; i < list.Length; i++)
            list[i].Dispose();
        return found;
    }

    static bool TrySend(string path)
    {
        NamedPipeClientStream pipe = null;
        try
        {
            pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.None);
            pipe.Connect(400);
            byte[] data = Encoding.UTF8.GetBytes(path ?? "");
            byte[] len = BitConverter.GetBytes(data.Length);
            pipe.Write(len, 0, 4);
            pipe.Write(data, 0, data.Length);
            pipe.Flush();
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (pipe != null)
                pipe.Dispose();
        }
    }

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int dwProcessId);
}
