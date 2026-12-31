using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace Zwmenu.Services;

/// <summary>
/// Пишет в телеграм через уже открытое окно. Буфер возвращает как был.
/// Успех только если окно телеграма реально оказалось впереди.
/// </summary>
static class ClockTelegram
{
    const int SwRestore = 9;
    const int SwShow = 5;
    const byte VkMenu = 0x12;
    const byte VkControl = 0x11;
    const byte VkReturn = 0x0D;
    const byte VkEscape = 0x1B;
    const byte VkK = 0x4B;
    const byte VkV = 0x56;
    const uint KeyeventfKeyup = 0x0002;
    const uint InputKeyboard = 1;
    const uint MapvkVkToVsc = 0;

    public static bool TrySend(string chatQuery, string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var chat = string.IsNullOrWhiteSpace(chatQuery) ? "Избранное" : chatQuery.Trim();
        var hwnd = FindTelegramWindow();
        if (hwnd == IntPtr.Zero)
        {
            TryLaunchTelegram();
            for (int i = 0; i < 20 && hwnd == IntPtr.Zero; i++)
            {
                Thread.Sleep(400);
                hwnd = FindTelegramWindow();
            }
        }

        if (hwnd == IntPtr.Zero)
            return false;

        var backup = ReadClipboard();
        try
        {
            if (!BringFront(hwnd))
                return false;

            Tap(VkEscape);
            Thread.Sleep(90);
            Tap(VkEscape);
            Thread.Sleep(160);
            Chord(VkControl, VkK);
            Thread.Sleep(320);
            if (!PasteText(chat))
                return false;
            Thread.Sleep(520);
            Tap(VkReturn);
            Thread.Sleep(780);
            if (!IsTelegramForeground() && !BringFront(hwnd))
                return false;
            if (!PasteText(message))
                return false;
            Thread.Sleep(240);
            Tap(VkReturn);
            Thread.Sleep(220);
            return IsTelegramForeground();
        }
        finally
        {
            RestoreClipboard(backup);
        }
    }

    static bool BringFront(IntPtr hwnd)
    {
        ShowWindow(hwnd, SwShow);
        ShowWindow(hwnd, SwRestore);
        var fore = GetForegroundWindow();
        uint foreThread = GetWindowThreadProcessId(fore, out _);
        uint thisThread = GetCurrentThreadId();
        bool attached = false;
        if (foreThread != 0 && foreThread != thisThread)
            attached = AttachThreadInput(thisThread, foreThread, true);

        Tap(VkMenu);
        SetForegroundWindow(hwnd);
        BringWindowToTop(hwnd);
        if (attached)
            AttachThreadInput(thisThread, foreThread, false);

        for (int i = 0; i < 8; i++)
        {
            if (GetForegroundWindow() == hwnd)
                return true;
            Thread.Sleep(80);
            SetForegroundWindow(hwnd);
        }

        return IsTelegramForeground();
    }

    static bool IsTelegramForeground()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
            return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            var name = process.ProcessName;
            return name.Equals("Telegram", StringComparison.OrdinalIgnoreCase)
                || name.Equals("TelegramDesktop", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    static void TryLaunchTelegram()
    {
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] candidates =
            [
                Path.Combine(local, "Telegram Desktop", "Telegram.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Telegram Desktop", "Telegram.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Telegram Desktop", "Telegram.exe")
            ];
            foreach (var path in candidates)
            {
                if (!File.Exists(path))
                    continue;
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                return;
            }

            Process.Start(new ProcessStartInfo("tg://") { UseShellExecute = true });
        }
        catch
        {
            // Клиент необязателен.
        }
    }

    static IntPtr FindTelegramWindow()
    {
        IntPtr found = IntPtr.Zero;
        int best = 0;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0)
                return true;

            try
            {
                using var process = Process.GetProcessById((int)pid);
                var name = process.ProcessName;
                if (!name.Equals("Telegram", StringComparison.OrdinalIgnoreCase) &&
                    !name.Equals("TelegramDesktop", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch
            {
                return true;
            }

            var cls = new StringBuilder(256);
            _ = GetClassName(hwnd, cls, cls.Capacity);
            var className = cls.ToString();
            if (className.Contains("WindowShadow", StringComparison.OrdinalIgnoreCase) ||
                className.Contains("TrayIcon", StringComparison.OrdinalIgnoreCase) ||
                className.Contains("Observer", StringComparison.OrdinalIgnoreCase) ||
                className.Contains("IME", StringComparison.OrdinalIgnoreCase) ||
                className.Contains("Hook", StringComparison.OrdinalIgnoreCase))
                return true;

            bool qtMain = className.Contains("QWindowIcon", StringComparison.OrdinalIgnoreCase);
            if (!qtMain && !IsWindowVisible(hwnd) && !IsIconic(hwnd))
                return true;

            var title = new StringBuilder(512);
            _ = GetWindowText(hwnd, title, title.Capacity);
            if (string.IsNullOrWhiteSpace(title.ToString()) && !qtMain)
                return true;

            if (!GetWindowRect(hwnd, out var rect))
                return true;
            int width = Math.Max(0, rect.Right - rect.Left);
            int height = Math.Max(0, rect.Bottom - rect.Top);
            if (width < 240 || height < 180)
                return true;
            int area = width * height;
            if (qtMain)
                area += 10_000_000;
            if (area >= best)
            {
                best = area;
                found = hwnd;
            }

            return true;
        }, IntPtr.Zero);
        return found;
    }

    static bool PasteText(string text)
    {
        if (!WriteClipboard(text))
            return false;
        Thread.Sleep(60);
        Chord(VkControl, VkV);
        return true;
    }

    static ClipboardSnap ReadClipboard()
    {
        var snap = new ClipboardSnap();
        var thread = new Thread(() =>
        {
            try
            {
                snap.HadText = System.Windows.Clipboard.ContainsText();
                if (snap.HadText)
                    snap.Text = System.Windows.Clipboard.GetText();
            }
            catch
            {
                snap.HadText = false;
                snap.Text = null;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(1000);
        return snap;
    }

    static bool WriteClipboard(string text)
    {
        bool ok = false;
        var thread = new Thread(() =>
        {
            try
            {
                System.Windows.Clipboard.SetText(text);
                ok = true;
            }
            catch
            {
                ok = false;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(1000);
        return ok;
    }

    static void RestoreClipboard(ClipboardSnap snap)
    {
        if (snap.HadText && snap.Text != null)
        {
            WriteClipboard(snap.Text);
            return;
        }

        var thread = new Thread(() =>
        {
            try { System.Windows.Clipboard.Clear(); }
            catch { /* буфер мог быть занят */ }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(1000);
    }

    sealed class ClipboardSnap
    {
        public bool HadText;
        public string? Text;
    }

    static void Chord(byte modifier, byte key)
    {
        SendKey(modifier, false);
        SendKey(key, false);
        SendKey(key, true);
        SendKey(modifier, true);
    }

    static void Tap(byte key)
    {
        SendKey(key, false);
        SendKey(key, true);
    }

    static void SendKey(byte vk, bool up)
    {
        var input = new Input
        {
            type = InputKeyboard,
            U = new InputUnion
            {
                ki = new KeybdInput
                {
                    wVk = vk,
                    wScan = (ushort)MapVirtualKey(vk, MapvkVkToVsc),
                    dwFlags = up ? KeyeventfKeyup : 0
                }
            }
        };
        _ = SendInput(1, [input], Marshal.SizeOf<Input>());
    }

    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct KeybdInput
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion
    {
        [FieldOffset(0)] public KeybdInput ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Input
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    static extern uint SendInput(uint nInputs, Input[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();
}
