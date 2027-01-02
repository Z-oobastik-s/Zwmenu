using System.Runtime.InteropServices;
using System.Text;

namespace Zwmenu.Services;

/// <summary>
/// Разбор пути пункта колеса до запуска. Ярлык читаем сами и не отдаём оболочке
/// поиск пропавшей цели: такой поиск вешает диск и поток окна.
/// </summary>
internal static class LaunchTarget
{
    public const int ProbeMs = 1200;

    public readonly record struct Check(
        bool Missing,
        bool TimedOut,
        string StartPath,
        string Arguments,
        string? WorkingDirectory,
        string? BrokenPath);

    public static Check Inspect(string target, string? extraArguments)
    {
        target = (target ?? "").Trim().Trim('"');
        extraArguments = string.IsNullOrWhiteSpace(extraArguments) ? "" : extraArguments.Trim();
        if (target.Length == 0)
            return new Check(true, false, "", extraArguments, null, null);

        if (Models.MenuAction.IsWebAddress(target)
            || Models.MenuAction.IsProtocolTarget(target)
            || Models.MenuAction.IsShellAppTarget(target))
            return new Check(false, false, target, extraArguments, null, null);

        if (!TryProbe(target, ProbeMs, out bool present))
            return new Check(false, true, target, extraArguments, null, target);

        string ext = Path.GetExtension(target);
        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            return InspectShortcut(target, extraArguments, present);
        if (ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
            return InspectUrl(target, extraArguments, present);

        if (LooksLocal(target) && !present)
            return new Check(true, false, target, extraArguments, null, target);

        return new Check(false, false, target, extraArguments, null, null);
    }

    public static bool IsGone(string? value)
    {
        string target = (value ?? "").Trim().Trim('"');
        if (target.Length == 0)
            return true;
        var check = Inspect(target, null);
        return check.Missing || check.TimedOut;
    }

    public static bool TryProbe(string path, int timeoutMs, out bool present)
    {
        present = false;
        bool file = false;
        bool dir = false;
        bool finished = false;
        var thread = new Thread(() =>
        {
            try
            {
                file = File.Exists(path);
                if (!file)
                    dir = Directory.Exists(path);
            }
            catch
            {
                file = false;
                dir = false;
            }
            finally
            {
                finished = true;
            }
        })
        {
            IsBackground = true,
            Name = "zwmenu disk"
        };
        thread.Start();
        if (!thread.Join(timeoutMs) || !finished)
            return false;
        present = file || dir;
        return true;
    }

    public static void SelfCheck()
    {
        string dir = Path.Combine(Path.GetTempPath(), "zwmenu-launch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string missingExe = Path.Combine(dir, "GoneApp.exe");
            var gone = Inspect(missingExe, null);
            if (!gone.Missing || gone.TimedOut)
                throw new InvalidOperationException("пропавший exe не пойман");

            string live = Path.Combine(Environment.SystemDirectory, "notepad.exe");
            if (!File.Exists(live))
                live = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            var ok = Inspect(live, null);
            if (ok.Missing || ok.TimedOut || !string.Equals(ok.StartPath, live, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("живой exe принят как пропавший");

            string brokenLnk = Path.Combine(dir, "GoneApp.lnk");
            WriteShortcut(brokenLnk, missingExe);
            var broken = Inspect(brokenLnk, null);
            if (!broken.Missing)
                throw new InvalidOperationException("ярлык на пропавшую программу пропущен");

            string liveLnk = Path.Combine(dir, "LiveApp.lnk");
            WriteShortcut(liveLnk, live);
            var liveLink = Inspect(liveLnk, null);
            if (liveLink.Missing || liveLink.TimedOut)
                throw new InvalidOperationException("живой ярлык принят как пропавший");
            if (!string.Equals(liveLink.StartPath, live, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("ярлык не раскрыт в цель: " + liveLink.StartPath);

            string brokenUrl = Path.Combine(dir, "Gone.url");
            File.WriteAllText(brokenUrl, "[InternetShortcut]\r\nURL=" + missingExe + "\r\n");
            var urlGone = Inspect(brokenUrl, null);
            if (!urlGone.Missing)
                throw new InvalidOperationException("ссылка на пропавший файл пропущена");

            string steamUrl = Path.Combine(dir, "Game.url");
            File.WriteAllText(steamUrl, "[InternetShortcut]\r\nURL=steam://rungameid/1\r\n");
            var steam = Inspect(steamUrl, null);
            if (steam.Missing || steam.TimedOut)
                throw new InvalidOperationException("протокол steam принят как пропавший файл");
            if (!steam.StartPath.StartsWith("steam://", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("протокол из url не раскрыт");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* проверка закончена */ }
        }
    }

    static Check InspectShortcut(string lnk, string extraArguments, bool present)
    {
        if (!present)
            return new Check(true, false, lnk, extraArguments, null, lnk);

        if (!TryReadShortcut(lnk, ProbeMs, out var info, out bool timedOut))
        {
            if (timedOut)
                return new Check(false, true, lnk, extraArguments, null, lnk);
            return new Check(true, false, lnk, extraArguments, null, lnk);
        }

        string args = extraArguments.Length > 0 ? extraArguments : info.Arguments;
        string? work = null;
        if (!string.IsNullOrWhiteSpace(info.WorkingDirectory))
        {
            if (TryProbe(info.WorkingDirectory, ProbeMs, out bool workOk) && workOk)
                work = info.WorkingDirectory;
        }

        string target = (info.Target ?? "").Trim().Trim('"');
        if (target.Length == 0)
        {
            // Цель пустая: запускать ярлык через оболочку нельзя, она снова ищет файл.
            return new Check(true, false, lnk, args, work, lnk);
        }

        if (MenuActionLooksRemote(target))
            return new Check(false, false, target, args, work, null);

        if (!LooksLocal(target) && target.IndexOfAny(['\\', '/', ':']) < 0)
            return new Check(false, false, target, args, work, null);

        if (!TryProbe(target, ProbeMs, out bool targetPresent))
            return new Check(false, true, target, args, work, lnk);
        if (!targetPresent)
            return new Check(true, false, target, args, work, lnk);

        return new Check(false, false, target, args, work, null);
    }

    static Check InspectUrl(string urlFile, string extraArguments, bool present)
    {
        if (!present)
            return new Check(true, false, urlFile, extraArguments, null, urlFile);

        string? url = ReadUrl(urlFile);
        if (string.IsNullOrWhiteSpace(url))
            return new Check(true, false, urlFile, extraArguments, null, urlFile);

        url = url.Trim();
        if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            try { url = new Uri(url).LocalPath; }
            catch { return new Check(true, false, urlFile, extraArguments, null, urlFile); }
        }

        if (MenuActionLooksRemote(url) || url.Contains("://", StringComparison.Ordinal))
            return new Check(false, false, url, extraArguments, null, null);

        if (LooksLocal(url))
        {
            if (!TryProbe(url, ProbeMs, out bool targetPresent))
                return new Check(false, true, url, extraArguments, null, urlFile);
            if (!targetPresent)
                return new Check(true, false, url, extraArguments, null, urlFile);
        }

        return new Check(false, false, url, extraArguments, null, null);
    }

    static bool MenuActionLooksRemote(string value) =>
        Models.MenuAction.IsWebAddress(value)
        || Models.MenuAction.IsProtocolTarget(value)
        || Models.MenuAction.IsShellAppTarget(value);

    static bool LooksLocal(string target) =>
        target.Contains('\\') || target.Contains('/') || (target.Length >= 2 && target[1] == ':');

    static string? ReadUrl(string path)
    {
        try
        {
            foreach (string raw in File.ReadLines(path))
            {
                string line = raw.Trim();
                if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                    return line[4..].Trim();
            }
        }
        catch
        {
            return null;
        }
        return null;
    }

    readonly record struct ShortcutInfo(string Target, string Arguments, string WorkingDirectory);

    static bool TryReadShortcut(string lnk, int timeoutMs, out ShortcutInfo info, out bool timedOut)
    {
        info = default;
        timedOut = false;
        ShortcutInfo captured = default;
        bool ok = false;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                captured = ReadShortcutSta(lnk);
                ok = true;
            }
            catch (Exception ex)
            {
                error = ex;
            }
        })
        {
            IsBackground = true,
            Name = "zwmenu lnk"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(timeoutMs))
        {
            timedOut = true;
            return false;
        }

        if (!ok || error != null)
            return false;
        info = captured;
        return true;
    }

    static ShortcutInfo ReadShortcutSta(string lnk)
    {
        var link = (IShellLinkW)new CShellLink();
        ((IPersistFile)link).Load(lnk, 0);
        var file = new StringBuilder(1024);
        link.GetPath(file, file.Capacity, IntPtr.Zero, 0);
        string target = Environment.ExpandEnvironmentVariables(file.ToString().Trim());
        if (target.Length == 0)
        {
            // Без поиска по диску: только уже записанный путь.
            const uint noSearch = 0x0001 | 0x0008 | 0x0010 | 0x0020;
            try { link.Resolve(IntPtr.Zero, noSearch); } catch { /* цель так и не прочиталась */ }
            file.Clear();
            link.GetPath(file, file.Capacity, IntPtr.Zero, 0);
            target = Environment.ExpandEnvironmentVariables(file.ToString().Trim());
        }
        if (target.Length > 0 && !Path.IsPathRooted(target))
        {
            string? parent = Path.GetDirectoryName(lnk);
            if (!string.IsNullOrEmpty(parent))
                target = Path.GetFullPath(Path.Combine(parent, target));
        }

        var args = new StringBuilder(1024);
        link.GetArguments(args, args.Capacity);
        var work = new StringBuilder(1024);
        link.GetWorkingDirectory(work, work.Capacity);
        string workDir = Environment.ExpandEnvironmentVariables(work.ToString().Trim());
        return new ShortcutInfo(target, args.ToString().Trim(), workDir);
    }

    static void WriteShortcut(string lnk, string target)
    {
        var thread = new Thread(() =>
        {
            var link = (IShellLinkW)new CShellLink();
            link.SetPath(target);
            ((IPersistFile)link).Save(lnk, true);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(4000) || !File.Exists(lnk))
            throw new InvalidOperationException("не удалось записать ярлык для проверки");
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    class CShellLink
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}
