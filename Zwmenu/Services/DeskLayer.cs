using System.Runtime.InteropServices;
using System.Text;

namespace Zwmenu.Services;

/// <summary>
/// Панель звука, календарь и прочие всплывашки не считаются программой.
/// Под них полку и зверька не подкладываем, иначе они выскакивают на экран.
/// </summary>
static class DeskLayer
{
    /// <summary>Верхнее обычное окно: папка, браузер, программа. Стол и всплывашки не считаются.</summary>
    public static IntPtr CoveringApp()
    {
        uint our = (uint)Environment.ProcessId;
        IntPtr hwnd = GetTopWindow(IntPtr.Zero);
        for (int i = 0; hwnd != IntPtr.Zero && i < 80; i++)
        {
            if (RealApp(hwnd, our))
                return hwnd;
            hwnd = GetWindow(hwnd, 2);
        }

        return IntPtr.Zero;
    }

    static bool RealApp(IntPtr hwnd, uint our)
    {
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd))
            return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == our)
            return false;
        if (Cloaked(hwnd) || Popup(hwnd))
            return false;
        string cls = ClassOf(hwnd);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "NotifyIconOverflowWindow")
            return false;
        if (!GetWindowRect(hwnd, out Box box))
            return false;
        int w = box.Right - box.Left;
        int h = box.Bottom - box.Top;
        if (cls is "CabinetWClass" or "ExploreWClass")
            return w > 80 && h > 80;
        return w >= 200 && h >= 160;
    }

    static bool Cloaked(IntPtr hwnd)
    {
        int cloaked = 0;
        if (DwmGetWindowAttribute(hwnd, 14, out cloaked, 4) != 0)
            return false;
        return cloaked != 0;
    }

    public static bool Popup(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return false;

        int ex = GetWindowLong(hwnd, -20);
        const int noActivate = 0x08000000;
        const int topmost = 0x00000008;
        if ((ex & noActivate) != 0)
            return true;

        string cls = ClassOf(hwnd);
        if (cls is "#32768" or "XamlExplorerHostIslandWindow" or "Shell_Flyout"
            or "TopLevelWindowForOverflowXamlIsland" or "ControlCenterWindow")
            return true;

        if (!GetWindowRect(hwnd, out Box box))
            return false;
        int w = box.Right - box.Left;
        int h = box.Bottom - box.Top;
        if ((ex & topmost) != 0 && (w < 720 || h < 520))
            return true;
        if (cls == "Windows.UI.Core.CoreWindow" && (w < 900 || h < 640))
            return true;
        return false;
    }

    static string ClassOf(IntPtr hwnd)
    {
        var name = new StringBuilder(64);
        if (GetClassName(hwnd, name, name.Capacity) == 0)
            return "";
        return name.ToString();
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    static extern IntPtr GetTopWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hwnd, out Box box);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr hwnd, StringBuilder name, int count);

    struct Box
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
