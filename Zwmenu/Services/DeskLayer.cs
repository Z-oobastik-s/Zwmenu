using System.Runtime.InteropServices;
using System.Text;

namespace Zwmenu.Services;

/// <summary>
/// Панель звука, календарь и прочие всплывашки не считаются программой.
/// Под них полку и зверька не подкладываем, иначе они выскакивают на экран.
/// </summary>
static class DeskLayer
{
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
