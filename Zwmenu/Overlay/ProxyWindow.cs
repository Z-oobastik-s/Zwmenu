using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Zwmenu.Services;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace Zwmenu.Overlay;

/// <summary>Окно своего SOCKS5: проверка и включение на весь компьютер.</summary>
sealed class ProxyWindow : Window
{
    static ProxyWindow? _open;
    readonly TextBox _paste = TemplateTheme.Field();
    readonly TextBox _host = TemplateTheme.Field();
    readonly TextBox _port = TemplateTheme.Field();
    readonly TextBox _user = TemplateTheme.Field();
    readonly PasswordBox _password = new()
    {
        Background = TemplateTheme.Brush(TemplateTheme.ListBg),
        Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
        BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
        Padding = new Thickness(10, 7, 10, 7)
    };
    readonly TextBlock _status = new()
    {
        TextWrapping = TextWrapping.Wrap,
        Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
        Margin = new Thickness(0, 10, 0, 0)
    };
    readonly System.Windows.Threading.DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    bool _busy;

    ProxyWindow()
    {
        Title = "Прокси";
        Width = 520;
        Height = 620;
        MinWidth = 460;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        TemplateTheme.ApplyChrome(this);

        var root = new DockPanel();
        var bar = TemplateTheme.TitleBar("Прокси на весь компьютер", Drag);
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);

        var stack = new StackPanel { Margin = new Thickness(16) };
        stack.Children.Add(Hint("Когда прокси включён, через него идут браузер, игры и остальные программы. Локальная сеть и второй ноутбук остаются напрямую."));
        stack.Children.Add(Hint("Windows один раз спросит права администратора: без них нельзя завернуть весь трафик."));
        stack.Children.Add(Label("Строка от продавца"));
        _paste.ToolTip = "Можно вставить адрес:порт:логин:пароль";
        stack.Children.Add(_paste);
        var take = TemplateTheme.Pill("Разобрать строку", ApplyPaste);
        take.Margin = new Thickness(0, 8, 0, 4);
        take.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        stack.Children.Add(take);

        stack.Children.Add(Label("Адрес"));
        stack.Children.Add(_host);
        stack.Children.Add(Label("Порт"));
        stack.Children.Add(_port);
        stack.Children.Add(Label("Логин"));
        stack.Children.Add(_user);
        stack.Children.Add(Label("Пароль"));
        stack.Children.Add(_password);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(TemplateTheme.Pill("Проверить", () => _ = TestAsync()));
        var on = TemplateTheme.Pill("Включить", () => _ = EnableAsync(), accent: true);
        on.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(on);
        var off = TemplateTheme.Pill("Выключить", () => _ = DisableAsync(), danger: true);
        off.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(off);
        var close = TemplateTheme.Pill("Закрыть", Close);
        close.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(close);
        stack.Children.Add(buttons);
        stack.Children.Add(_status);

        root.Children.Add(TrayPaint.HiddenScroll(stack));
        Content = root;

        LoadFields();
        PaintStatus();
        _tick.Tick += (_, _) => PaintStatus();
        _tick.Start();
        Closed += (_, _) =>
        {
            _tick.Stop();
            SaveFields();
            _open = null;
        };
    }

    public static void ShowCurrent()
    {
        if (_open != null)
        {
            _open.Activate();
            return;
        }

        _open = new ProxyWindow();
        _open.Show();
    }

    void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            try { DragMove(); } catch { /* окно уже закрыто */ }
        }
    }

    void LoadFields()
    {
        var settings = ProxyStore.Current;
        _host.Text = settings.Host;
        _port.Text = settings.Port.ToString();
        _user.Text = settings.User;
        _password.Password = ProxyStore.Unprotect(settings.Secret);
    }

    void SaveFields()
    {
        var settings = ProxyStore.Current;
        settings.Host = _host.Text.Trim();
        if (!int.TryParse(_port.Text.Trim(), out int port))
            port = 1080;
        settings.Port = port;
        settings.User = _user.Text.Trim();
        settings.Secret = ProxyStore.Protect(_password.Password);
        ProxyStore.Save(settings);
    }

    void ApplyPaste()
    {
        if (!ProxySocks.TryParse(_paste.Text, out var endpoint))
        {
            _status.Text = "Не понял строку. Нужен вид адрес:порт:логин:пароль.";
            return;
        }

        _host.Text = endpoint.Host;
        _port.Text = endpoint.Port.ToString();
        _user.Text = endpoint.User;
        _password.Password = endpoint.Password;
        SaveFields();
        _status.Text = "Строка разобрана. Можно проверить прокси.";
    }

    async Task TestAsync()
    {
        if (_busy)
            return;
        SaveFields();
        _busy = true;
        _status.Text = "Проверяю прокси.";
        try
        {
            var probe = await ProxySocks.TestAsync(ProxyStore.ToEndpoint(ProxyStore.Current), CancellationToken.None);
            _status.Text = probe.Message;
        }
        finally
        {
            _busy = false;
        }
    }

    async Task EnableAsync()
    {
        if (_busy)
            return;
        SaveFields();
        _busy = true;
        _status.Text = "Включаю прокси на весь компьютер.";
        try
        {
            _status.Text = await ProxyHost.EnableAsync();
        }
        finally
        {
            _busy = false;
            PaintStatus();
        }
    }

    async Task DisableAsync()
    {
        if (_busy)
            return;
        _busy = true;
        _status.Text = "Выключаю прокси.";
        try
        {
            _status.Text = await ProxyHost.DisableAsync();
        }
        finally
        {
            _busy = false;
            PaintStatus();
        }
    }

    void PaintStatus()
    {
        if (_busy)
            return;
        if (ProxyHost.IsOn || ProxyHost.Dirty)
            _status.Text = ProxyHost.StatusText;
    }

    static TextBlock Label(string text) => new()
    {
        Text = text,
        Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
        Margin = new Thickness(0, 8, 0, 4),
        FontSize = 12
    };

    static TextBlock Hint(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
        FontSize = 12,
        Margin = new Thickness(0, 0, 0, 8)
    };
}
