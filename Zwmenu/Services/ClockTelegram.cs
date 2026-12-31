using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace Zwmenu.Services;

/// <summary>Пишет в телеграм через уже открытое окно. Если клиента нет, звонок всё равно живёт.</summary>
static class ClockTelegram
{
    const int SwRestore = 9;
    const byte VkControl = 0x11;
    const byte VkReturn = 0x0D;
    const byte VkEscape = 0x1B;
    const byte VkK = 0x4B;
    const byte VkV = 0x56;
    const uint KeyeventfKeyup = 0x0002;

    public static bool TrySend(string chatQuery, string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var chat = string.IsNullOrWhiteSpace(chatQuery) ? "Избранное" : chatQuery.Trim();
        var hwnd = FindTelegramWindow();
        if (hwnd == IntPtr.Zero)
        {
            TryLaunchTelegram();
            Thread.Sleep(1500);
            hwnd = FindTelegramWindow();
        }

        if (hwnd == IntPtr.Zero)
            return false;

        ShowWindow(hwnd, SwRestore);
        SetForegroundWindow(hwnd);
        Thread.Sleep(450);
        Tap(VkEscape);
        Thread.Sleep(120);
        Tap(VkEscape);
        Thread.Sleep(200);
        Chord(VkControl, VkK);
        Thread.Sleep(350);
        PasteText(chat);
        Thread.Sleep(500);
        Tap(VkReturn);
        Thread.Sleep(800);
        PasteText(message);
        Thread.Sleep(250);
        Tap(VkReturn);
        Thread.Sleep(200);
        return true;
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
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd))
                return true;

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

            var title = new StringBuilder(512);
            _ = GetWindowText(hwnd, title, title.Capacity);
            if (string.IsNullOrWhiteSpace(title.ToString()))
                return true;

            found = hwnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    static void PasteText(string text)
    {
        var thread = new Thread(() =>
        {
            try { System.Windows.Clipboard.SetText(text); }
            catch { /* буфер занят */ }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(1000);
        Thread.Sleep(80);
        Chord(VkControl, VkV);
    }

    static void Chord(byte modifier, byte key)
    {
        keybd_event(modifier, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, KeyeventfKeyup, UIntPtr.Zero);
        keybd_event(modifier, 0, KeyeventfKeyup, UIntPtr.Zero);
    }

    static void Tap(byte key)
    {
        keybd_event(key, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, KeyeventfKeyup, UIntPtr.Zero);
    }

    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
}
