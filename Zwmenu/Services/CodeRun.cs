using System.Diagnostics;

namespace Zwmenu.Services;

/// <summary>Запуск скрипта из редактора. Консоль остаётся открытой, чтобы было видно вывод.</summary>
public static class CodeRun
{
    public static bool CanRun(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        return KindOf(path).Length > 0;
    }

    public static string KindOf(string path)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".bat" or ".cmd" => "bat",
            ".ps1" => "ps",
            ".py" => "py",
            ".js" => "js",
            ".vbs" or ".wsf" => "vbs",
            ".lua" => "lua",
            _ => ""
        };
    }

    /// <summary>Сохранять файл нужно снаружи. Здесь только запуск уже лежащего на диске.</summary>
    public static string? Start(string path, bool admin = false, bool stay = true)
    {
        if (!TryBuild(path, admin, stay, out ProcessStartInfo? info, out string error) || info == null)
            return error.Length > 0 ? error : "Скрипт запустить не удалось.";
        try
        {
            Process.Start(info)?.Dispose();
            return null;
        }
        catch (Exception ex)
        {
            return "Скрипт не запустился: " + ex.Message;
        }
    }

    public static bool TryBuild(string path, bool admin, bool stay, out ProcessStartInfo? info, out string error)
    {
        info = null;
        error = "";
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            error = "Файл не найден.";
            return false;
        }

        path = Path.GetFullPath(path);
        string kind = KindOf(path);
        if (kind.Length == 0)
        {
            error = "Этот файл можно править, а запускать из редактора пока не из чего.";
            return false;
        }

        string dir = Path.GetDirectoryName(path) ?? Environment.CurrentDirectory;
        string quoted = Quote(path);
        string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        string hold = stay ? "/k" : "/c";

        if (kind == "bat")
        {
            info = ConsoleInfo(cmd, "/d " + hold + " call " + quoted, dir, admin);
            return true;
        }

        if (kind == "ps")
        {
            string? shell = FindExe("pwsh.exe", "powershell.exe");
            if (shell == null)
            {
                error = "PowerShell на этом компьютере не найден.";
                return false;
            }
            string args = "-NoLogo -ExecutionPolicy Bypass -File " + quoted;
            if (stay)
                args = "-NoExit " + args;
            info = ConsoleInfo(shell, args, dir, admin);
            return true;
        }

        if (kind == "vbs")
        {
            string cscript = Path.Combine(Environment.SystemDirectory, "cscript.exe");
            info = ConsoleInfo(cmd, "/d " + hold + " call " + Quote(cscript) + " //nologo " + quoted, dir, admin);
            return true;
        }

        string? tool = kind switch
        {
            "py" => FindExe("py.exe", "python.exe", "python3.exe"),
            "js" => FindExe("node.exe"),
            "lua" => FindExe("lua.exe", "lua54.exe", "lua5.4.exe"),
            _ => null
        };
        if (tool == null)
        {
            error = kind switch
            {
                "py" => "Python на этом компьютере не найден.",
                "js" => "Node.js на этом компьютере не найден.",
                _ => "Интерпретатор Lua на этом компьютере не найден."
            };
            return false;
        }

        string launch = "call " + Quote(tool) + " " + quoted;
        if (kind == "py" && Path.GetFileName(tool).Equals("py.exe", StringComparison.OrdinalIgnoreCase))
            launch = "call " + Quote(tool) + " -3 " + quoted;
        info = ConsoleInfo(cmd, "/d " + hold + " " + launch, dir, admin);
        return true;
    }

    public static void SelfCheck()
    {
        if (!CanRun("a.bat") || !CanRun("a.CMD") || !CanRun("a.ps1") || !CanRun("a.py") || !CanRun("a.js"))
            throw new InvalidOperationException("скрипт");
        if (CanRun("a.txt") || CanRun("a.psm1") || CanRun("a.reg"))
            throw new InvalidOperationException("не скрипт");

        string dir = Path.Combine(Path.GetTempPath(), "zwmenu run " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string bat = Path.Combine(dir, "proba space.bat");
        string mark = Path.Combine(dir, "done.txt");
        try
        {
            File.WriteAllText(bat, "@echo off\r\necho ok>done.txt\r\n");
            if (!TryBuild(bat, false, false, out ProcessStartInfo? info, out string error) || info == null)
                throw new InvalidOperationException("сборка: " + error);
            if (!info.Arguments.Contains("/c", StringComparison.Ordinal) || !info.Arguments.Contains("proba space.bat", StringComparison.Ordinal))
                throw new InvalidOperationException("команда: " + info.Arguments);
            if (!string.Equals(info.WorkingDirectory, dir, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("папка");

            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            using var process = Process.Start(info) ?? throw new InvalidOperationException("запуск");
            if (!process.WaitForExit(8000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* проверка закончена */ }
                throw new InvalidOperationException("скрипт не завершился");
            }
            if (!File.Exists(mark))
                throw new InvalidOperationException("скрипт не записал метку");
            string text = File.ReadAllText(mark).Trim();
            if (!text.Equals("ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("метка: " + text);

            string? shell = FindExe("powershell.exe");
            if (shell != null)
            {
                string ps1 = Path.Combine(dir, "proba space.ps1");
                string psMark = Path.Combine(dir, "ps-done.txt");
                File.WriteAllText(ps1, "Set-Content -LiteralPath (Join-Path $PSScriptRoot 'ps-done.txt') -Value 'ps-ok'\r\n");
                if (!TryBuild(ps1, false, false, out ProcessStartInfo? psInfo, out string psError) || psInfo == null)
                    throw new InvalidOperationException("powershell: " + psError);
                psInfo.UseShellExecute = false;
                psInfo.CreateNoWindow = true;
                using var ps = Process.Start(psInfo) ?? throw new InvalidOperationException("powershell запуск");
                if (!ps.WaitForExit(10000))
                {
                    try { ps.Kill(entireProcessTree: true); } catch { /* проверка закончена */ }
                    throw new InvalidOperationException("powershell не завершился");
                }
                if (!File.Exists(psMark) || File.ReadAllText(psMark).Trim() != "ps-ok")
                    throw new InvalidOperationException("powershell метка");
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* проверка закончена */ }
        }
    }

    static ProcessStartInfo ConsoleInfo(string file, string args, string dir, bool admin)
    {
        var info = new ProcessStartInfo(file)
        {
            Arguments = args,
            WorkingDirectory = dir,
            UseShellExecute = true
        };
        if (admin)
            info.Verb = "runas";
        return info;
    }

    static string Quote(string path) => "\"" + path.Replace("\"", "") + "\"";

    static string? FindExe(params string[] names)
    {
        foreach (string name in names)
        {
            if (Path.IsPathRooted(name) && File.Exists(name))
                return name;
            string sys = Path.Combine(Environment.SystemDirectory, name);
            if (File.Exists(sys))
                return sys;
            string win = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), name);
            if (File.Exists(win))
                return win;
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
            return null;
        foreach (string folder in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string dir = folder.Trim().Trim('"');
            if (dir.Length == 0)
                continue;
            foreach (string name in names)
            {
                try
                {
                    string full = Path.Combine(dir, name);
                    if (File.Exists(full))
                        return full;
                }
                catch
                {
                    // Кривой кусок PATH пропускаем.
                }
            }
        }
        return null;
    }
}
