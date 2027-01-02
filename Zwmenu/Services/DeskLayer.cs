using System.Runtime.InteropServices;
using System.Text;

namespace Zwmenu.Services;

/// <summary>
/// Полка и зверёк остаются под папкой, меню, уведомлением и нашим просмотром.
/// На пустом столе их можно поднять. Поверх чужого окна не поднимаем.
/// </summary>
static class DeskLayer
{
    const int GwlExstyle = -20;
    const int WsExTopmost = 0x00000008;
    const int WsExNoactivate = 0x08000000;
    const uint GwHwndNext = 2;
    const uint GwHwndPrev = 3;
    const uint GwOwner = 4;
    const uint Swp = 0x0001 | 0x0002 | 0x0010;

    static readonly IntPtr[] Owned = new IntPtr[16];
    [ThreadStatic] static StringBuilder? ClassBuf;

    /// <summary>Полка и зверёк. Их самих в расчёт не берём, иначе прячемся сами под себя.</summary>
    public static void Own(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return;
        for (int i = 0; i < Owned.Length; i++)
        {
            if (Owned[i] == hwnd)
                return;
            if (Owned[i] == IntPtr.Zero || !IsWindow(Owned[i]))
            {
                Owned[i] = hwnd;
                return;
            }
        }
    }

    /// <summary>
    /// Подложить окно под то, что человек сейчас видит.
    /// aboveDesktop: на пустом столе держать поверх обычных окон.
    /// </summary>
    public static void Restack(IntPtr hwnd, bool aboveDesktop)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || !GetWindowRect(hwnd, out Box mine))
            return;

        uint our = (uint)Environment.ProcessId;
        IntPtr under = IntPtr.Zero;
        bool quiet = false;
        bool truncated = false;
        IntPtr cursor = GetTopWindow(IntPtr.Zero);
        for (int i = 0; cursor != IntPtr.Zero && i < 120; i++)
        {
            IntPtr next = GetWindow(cursor, GwHwndNext);
            if (next != IntPtr.Zero && i == 119)
                truncated = true;
            Layer kind = Classify(cursor, our, out bool top);
            if (kind != Layer.Skip && GetWindowRect(cursor, out Box box) && Hit(mine, box))
            {
                if (top)
                    quiet = true;
                else
                    under = cursor;
            }

            cursor = next;
        }

        if (under != IntPtr.Zero)
        {
            if (!TopBand(hwnd) && GetWindow(hwnd, GwHwndPrev) == under)
                return;
            if (TopBand(hwnd))
                SetWindowPos(hwnd, new IntPtr(-2), 0, 0, 0, 0, Swp);
            SetWindowPos(hwnd, under, 0, 0, 0, 0, Swp);
            return;
        }

        if (quiet || truncated)
        {
            if (!TopBand(hwnd))
                return;
            SetWindowPos(hwnd, new IntPtr(-2), 0, 0, 0, 0, Swp);
            return;
        }

        if (aboveDesktop)
        {
            if (TopBand(hwnd))
                return;
            SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, Swp);
            return;
        }

        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, Swp);
    }

    enum Layer
    {
        Skip,
        Overlay,
        Cover
    }

    static Layer Classify(IntPtr hwnd, uint our, out bool top)
    {
        top = false;
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || Mine(hwnd) || Cloaked(hwnd))
            return Layer.Skip;
        string cls = ClassOf(hwnd);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "NotifyIconOverflowWindow")
            return Layer.Skip;
        top = (GetWindowLong(hwnd, GwlExstyle) & WsExTopmost) != 0;
        if (Popup(hwnd))
            return Layer.Overlay;
        if (!GetWindowRect(hwnd, out Box box))
            return Layer.Skip;
        int w = box.Right - box.Left;
        int h = box.Bottom - box.Top;
        if (cls is "CabinetWClass" or "ExploreWClass")
            return w > 80 && h > 80 ? Layer.Cover : Layer.Skip;
        if (w >= 200 && h >= 160)
            return Layer.Cover;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == our && w > 80 && h > 80)
            return Layer.Cover;
        return Layer.Skip;
    }

    static bool Mine(IntPtr hwnd)
    {
        for (int i = 0; i < Owned.Length; i++)
        {
            IntPtr slot = Owned[i];
            if (slot == IntPtr.Zero)
                continue;
            if (!IsWindow(slot))
            {
                Owned[i] = IntPtr.Zero;
                continue;
            }

            if (slot == hwnd)
                return true;
        }

        return false;
    }

    static bool TopBand(IntPtr hwnd) => (GetWindowLong(hwnd, GwlExstyle) & WsExTopmost) != 0;

    static bool Hit(Box a, Box b) =>
        a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    static bool Cloaked(IntPtr hwnd)
    {
        int cloaked = 0;
        if (DwmGetWindowAttribute(hwnd, 14, out cloaked, 4) != 0)
            return false;
        return cloaked != 0;
    }

    public static bool Popup(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || Mine(hwnd))
            return false;

        int ex = GetWindowLong(hwnd, GwlExstyle);
        if ((ex & WsExNoactivate) != 0)
            return true;

        string cls = ClassOf(hwnd);
        if (cls is "#32768" or "XamlExplorerHostIslandWindow" or "Shell_Flyout"
            or "TopLevelWindowForOverflowXamlIsland" or "ControlCenterWindow"
            or "DV2ControlHost" or "Xaml_WindowedPopupClass" or "ToastViewHost"
            or "Shell_LightDismissOverlay" or "ForegroundStaging" or "MultitaskingViewFrame")
            return true;

        if (!GetWindowRect(hwnd, out Box box))
            return false;
        int w = box.Right - box.Left;
        int h = box.Bottom - box.Top;
        if ((ex & WsExTopmost) != 0 && (w < 900 || h < 640))
            return true;
        if (cls == "Windows.UI.Core.CoreWindow" && (w < 900 || h < 640))
            return true;
        IntPtr owner = GetWindow(hwnd, GwOwner);
        if (owner != IntPtr.Zero && w < 520 && h < 420 && cls is not ("CabinetWClass" or "ExploreWClass"))
            return true;
        return false;
    }

    static string ClassOf(IntPtr hwnd)
    {
        var name = ClassBuf ??= new StringBuilder(64);
        name.Clear();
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
    static extern bool IsWindow(IntPtr hwnd);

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

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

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
