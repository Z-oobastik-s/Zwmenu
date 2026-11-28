using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Zwmenu.Services;

namespace Zwmenu.Overlay;

/// <summary>
/// Зубастик на рабочем столе. Форма считается заново, но не на каждый кадр монитора:
/// в покое редкий тик, чаще только когда он бежит, пугается или его гладят.
/// </summary>
public sealed class DeskPetWindow : Window
{
    const double BoxW = 132;
    const double BoxH = 120;
    const int PaceHot = 32;
    const int PaceCalm = 80;
    const int PaceDoze = 160;
    const int PaceSleep = 240;

    static DeskPetWindow? _live;

    readonly PetInk _ink = new();
    readonly PetPose _pose = new();
    readonly Spark[] _sparks = new Spark[6];
    readonly DispatcherTimer _tick;
    readonly DispatcherTimer _watch;
    readonly System.Diagnostics.Stopwatch _clock = new();
    int _sparkCount;
    int _paceMs;
    bool _want = true;
    bool _chase;
    bool _down;
    bool _dragged;
    bool _over;
    bool _wasFar = true;
    bool _wasStroke;
    bool _doubleBlink;
    double _x;
    double _y;
    double _placedX = double.NaN;
    double _placedY = double.NaN;
    double _toPx = 1;
    double _toDip = 1;
    double _grabX;
    double _grabY;
    double _vx;
    double _vy;
    double _face = 1;
    double _lookX;
    double _lookY;
    double _tilt;
    double _lift;
    double _squash;
    double _happy;
    double _sleep;
    double _curious;
    double _startle;
    double _startleCd = 1;
    double _yawn;
    double _yawnCd = 8;
    double _dizzy;
    double _shake;
    double _greet;
    double _born;
    double _bornVel;
    double _kick;
    double _run;
    double _stroke;
    double _heart = 0.2;
    double _time;
    double _last;
    double _blink = 1;
    double _blinkLeft;
    double _untilBlink = 1.6;
    double _calm;
    double _fidgetCd = 12;
    double _glance;
    double _glanceWait = 3;
    double _glanceSide = 1;
    double _cursorX;
    double _cursorY;
    double _dragAng;
    double _spinAccum;
    double _spinWindow = 0.7;
    bool _hasDragAng;
    bool _placed;
    int _kind;
    int _stamp = int.MinValue;

    DeskPetWindow()
    {
        Width = BoxW;
        Height = BoxH;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        UseLayoutRounding = true;
        Cursor = System.Windows.Input.Cursors.Hand;
        Content = _ink;
        _tick = new DispatcherTimer(DispatcherPriority.Background);
        _tick.Tick += (_, _) => OnTick();
        _watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _watch.Tick += (_, _) => WatchGame();
        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
        MouseLeave += (_, _) => _over = false;
        DpiChanged += (_, _) => CacheDpi();
        SourceInitialized += (_, _) => Boot();
        Closed += (_, _) =>
        {
            _tick.Stop();
            _watch.Stop();
            if (ReferenceEquals(_live, this))
                _live = null;
        };
    }

    public static void Restore()
    {
        if (!DeskPetStore.Current.Enabled)
            return;
        var app = Application.Current;
        if (app == null)
            return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(Restore);
            return;
        }

        if (_live != null)
        {
            if (!_live.IsVisible)
                _live.Show();
            _live.Arm(PaceCalm);
            return;
        }

        _live = new DeskPetWindow();
        _live.Left = -4000;
        _live.Top = -4000;
        _live.Show();
    }

    public static void SetEnabled(bool on)
    {
        if (on)
            Restore();
        else
            ClosePet();
    }

    public static void SetKind(string id)
    {
        var pet = _live;
        if (pet == null)
            return;
        pet._kind = PetDraw.KindOf(id);
        pet._stamp = int.MinValue;
        pet._kick = Math.Max(pet._kick, 0.7);
        pet.Arm(PaceHot);
    }

    public static void ClosePet()
    {
        var pet = _live;
        _live = null;
        if (pet == null)
            return;
        try { pet.Close(); } catch { /* уже закрыто */ }
    }

    void Boot()
    {
        ApplyToolStyle();
        var hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(HitHook);
        CacheDpi();
        var saved = DeskPetStore.Current;
        _chase = saved.Chase;
        _kind = PetDraw.KindOf(saved.Kind);
        if (!double.IsNaN(saved.X) && !double.IsNaN(saved.Y))
        {
            _x = saved.X;
            _y = saved.Y;
        }
        else
            DropAtHome();
        Clamp();
        Place();
        _placed = true;
        var cursor = System.Windows.Forms.Cursor.Position;
        _cursorX = cursor.X;
        _cursorY = cursor.Y;
        _clock.Start();
        _last = _clock.Elapsed.TotalSeconds;
        Arm(PaceHot);
        _watch.Start();
    }

    void Arm(int ms)
    {
        if (_paceMs == ms && _tick.IsEnabled)
            return;
        _paceMs = ms;
        _tick.Stop();
        _tick.Interval = TimeSpan.FromMilliseconds(ms);
        _tick.Start();
    }

    void WatchGame()
    {
        if (!_want || !_placed)
            return;
        bool play = GameFocus.IsPlaying();
        if (play && IsVisible)
        {
            _tick.Stop();
            _paceMs = 0;
            Hide();
        }
        else if (!play && !IsVisible)
        {
            Show();
            Arm(PaceCalm);
        }
    }

    void OnTick()
    {
        if (!_placed || !IsVisible)
            return;
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _last, 0, 0.08);
        _last = now;
        if (dt <= 0)
            return;
        bool moved = Step(dt);
        if (moved)
            Place();
        FillPose();
        int stamp = PoseStamp();
        if (stamp != _stamp)
        {
            _stamp = stamp;
            _ink.InvalidateVisual();
        }

        Arm(PickPace());
    }

    int PickPace()
    {
        double speed = _vx * _vx + _vy * _vy;
        if (_dragged || _down || _sparkCount > 0 || _blinkLeft > 0 || _kick > 0.04
            || _born < 0.98 || _squash > 0.05 || _stroke > 0.05 || _happy > 0.08
            || _startle > 0.05 || _yawn > 0.05 || _dizzy > 0.05 || _shake > 0.05
            || _curious > 0.08 || _greet > 0.05 || speed > 36)
            return PaceHot;
        if (_sleep > 0.86 && _sparkCount == 0 && _kind != 2)
            return PaceSleep;
        if (_sleep < 0.75 || _calm < 8)
            return PaceCalm;
        return PaceDoze;
    }

    bool Step(double dt)
    {
        _time += dt;
        var cursor = System.Windows.Forms.Cursor.Position;
        double wPx = BoxW * _toPx;
        double hPx = BoxH * _toPx;
        double cx = _x + wPx * 0.52;
        double cy = _y + hPx * 0.58;
        double dx = cursor.X - cx;
        double dy = cursor.Y - cy;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        double nx = dist > 1 ? dx / dist : 0;
        double ny = dist > 1 ? dy / dist : 1;
        double cdx = cursor.X - _cursorX;
        double cdy = cursor.Y - _cursorY;
        double cursorSpeed = dt > 0 ? Math.Sqrt(cdx * cdx + cdy * cdy) / dt : 0;
        _cursorX = cursor.X;
        _cursorY = cursor.Y;

        bool moved = false;
        if (_dragged)
        {
            double nextX = cursor.X - _grabX;
            double nextY = cursor.Y - _grabY;
            moved = nextX != _x || nextY != _y;
            _x = nextX;
            _y = nextY;
            _vx = 0;
            _vy = 0;
            NoteSpin(cursor.X, cursor.Y, dt);
        }
        else if (_chase)
        {
            const double stop = 90;
            if (dist > stop)
            {
                double want = Math.Min(320, (dist - stop) * 3.1);
                Ease(ref _vx, nx * want, dt, 7);
                Ease(ref _vy, ny * want, dt, 7);
            }
            else
            {
                Ease(ref _vx, 0, dt, 9);
                Ease(ref _vy, 0, dt, 9);
            }

            if (Math.Abs(_vx) > 0.4 || Math.Abs(_vy) > 0.4)
            {
                _x += _vx * dt;
                _y += _vy * dt;
                moved = true;
            }
        }
        else if (Math.Abs(_vx) > 0.4 || Math.Abs(_vy) > 0.4)
        {
            Ease(ref _vx, 0, dt, 8);
            Ease(ref _vy, 0, dt, 8);
            _x += _vx * dt;
            _y += _vy * dt;
            moved = true;
        }

        if (moved)
            Clamp();

        double speed = Math.Sqrt(_vx * _vx + _vy * _vy);
        if (speed > 20)
            _run += dt * (6.2 + speed * 0.02);

        double wantFace = _face >= 0 ? 1 : -1;
        if (Math.Abs(_vx) > 40)
            wantFace = _vx > 0 ? 1 : -1;
        else if (Math.Abs(dx) > 80)
            wantFace = dx > 0 ? 1 : -1;
        Ease(ref _face, wantFace, dt, 14);

        double lookX = Math.Clamp(dx / 160, -1, 1);
        double lookY = Math.Clamp(dy / 160, -1, 1);
        if (_glance > 0 && speed < 24 && !_dragged && !_over)
        {
            _glance -= dt;
            lookX = Math.Clamp(lookX + _glanceSide * 0.9, -1, 1);
        }
        else if (!_chase && !_dragged && !_over && speed < 16 && _calm > 2)
        {
            _glanceWait -= dt;
            if (_glanceWait <= 0)
            {
                _glance = 0.45;
                _glanceSide = Random.Shared.Next(2) == 0 ? -1 : 1;
                _glanceWait = 4.5 + Random.Shared.NextDouble() * 5;
            }
        }

        Ease(ref _lookX, lookX * (_face >= 0 ? 1 : -1), dt, 11);
        Ease(ref _lookY, _dragged ? 0.35 : lookY, dt, 11);
        Ease(ref _tilt, Math.Clamp(-_vx / 900, -0.16, 0.16), dt, 6);

        bool stroking = _over && !_down && _stroke > 0.2;
        _stroke = Math.Max(0, _stroke - dt * 1.1);
        if (_wasStroke && !stroking && _happy > 0.45)
            _shake = 1;
        _wasStroke = stroking;
        if (_greet > 0)
            _greet = Math.Max(0, _greet - dt * 0.8);
        double happyTarget = stroking ? 1 : _greet > 0 ? 0.65 : 0;
        Ease(ref _happy, happyTarget, dt, stroking ? 6 : 2.2);
        Ease(ref _lift, _dragged ? 1 : 0, dt, 10);
        Ease(ref _squash, 0, dt, 7);
        _shake = Math.Max(0, _shake - dt * 2.4);
        _startle = Math.Max(0, _startle - dt * 1.5);
        _startleCd = Math.Max(0, _startleCd - dt);
        _yawn = Math.Max(0, _yawn - dt * 0.62);
        _yawnCd = Math.Max(0, _yawnCd - dt);
        _dizzy = Math.Max(0, _dizzy - dt * 0.55);
        _fidgetCd = Math.Max(0, _fidgetCd - dt);

        if (dist > 620)
            _wasFar = true;
        else if (_wasFar && dist < 190 && !_dragged && _startle < 0.2)
        {
            _wasFar = false;
            _kick = Math.Max(_kick, 0.85);
            _greet = 1;
            _calm = 0;
        }

        if (!_dragged && cursorSpeed > 1100 && dist < 160 && _startleCd <= 0)
        {
            _startle = 1;
            _kick = Math.Max(_kick, 0.75);
            _startleCd = 4.2;
            _yawn = 0;
            _sleep = 0;
            _calm = 0;
        }

        double curiousTarget = !_over && !_dragged && !_chase && _startle < 0.25 && _sleep < 0.35
            && dist > 36 && dist < 230
            ? 1 : 0;
        Ease(ref _curious, curiousTarget, dt, 5);

        if (_dragged || _over || stroking || _chase || cursorSpeed > 140)
            _calm = 0;
        else
            _calm += dt;

        if (_calm > 10 && _yawn <= 0 && _yawnCd <= 0 && _sleep < 0.45 && _startle < 0.1)
        {
            _yawn = 1;
            _yawnCd = 13 + Random.Shared.NextDouble() * 9;
        }

        if (_calm > 16 && _fidgetCd <= 0 && _yawn < 0.15 && _sleep < 0.5)
        {
            _kick = 1;
            _shake = 0.55;
            _fidgetCd = 18 + Random.Shared.NextDouble() * 14;
        }

        Ease(ref _sleep, _calm > 26 && dist > 480 ? 1 : 0, dt, 1.1);

        _kick = Math.Max(0, _kick - dt * 2.1);
        if (_born < 1 || Math.Abs(_bornVel) > 0.02)
        {
            _bornVel += (1 - _born) * 46 * dt;
            _bornVel *= Math.Exp(-7.5 * dt);
            _born += _bornVel * dt;
            if (_born > 1.08)
                _born = 1.08;
            if (_born > 0.98 && Math.Abs(_bornVel) < 0.05)
            {
                _born = 1;
                _bornVel = 0;
            }
        }

        StepBlink(dt);
        _heart -= dt;
        if (stroking && _happy > 0.55 && _heart <= 0)
        {
            _heart = 0.5;
            AddSpark(62 + Random.Shared.NextDouble() * 22, 34, 0);
        }

        AgeSparks(dt);
        return moved;
    }

    void NoteSpin(double x, double y, double dt)
    {
        double ang = Math.Atan2(y - (_y + BoxH * _toPx * 0.5), x - (_x + BoxW * _toPx * 0.5));
        if (_hasDragAng)
        {
            double delta = ang - _dragAng;
            if (delta > Math.PI)
                delta -= Math.PI * 2;
            else if (delta < -Math.PI)
                delta += Math.PI * 2;
            _spinAccum += delta;
        }

        _dragAng = ang;
        _hasDragAng = true;
        _spinWindow -= dt;
        if (_spinWindow <= 0)
        {
            _spinAccum = 0;
            _spinWindow = 0.75;
        }

        if (Math.Abs(_spinAccum) > 4.6)
        {
            _dizzy = 1.35;
            _spinAccum = 0;
            _spinWindow = 0.75;
        }
    }

    void StepBlink(double dt)
    {
        if (_dragged || _startle > 0.35)
        {
            _blink = 1;
            return;
        }

        if (_blinkLeft > 0)
        {
            _blinkLeft -= dt;
            double u = 1 - Math.Clamp(_blinkLeft / 0.12, 0, 1);
            double close = u < 0.5 ? u * 2 : (1 - u) * 2;
            _blink = 1 - close;
            if (_blinkLeft <= 0 && _doubleBlink)
            {
                _doubleBlink = false;
                _untilBlink = 0.16;
            }

            return;
        }

        _blink = 1;
        _untilBlink -= dt;
        if (_untilBlink <= 0 && _yawn < 0.2)
        {
            _blinkLeft = 0.12;
            _doubleBlink = Random.Shared.NextDouble() < 0.28;
            _untilBlink = 2.8 + Random.Shared.NextDouble() * 4.2;
        }
    }

    void AddSpark(double x, double y, int kind)
    {
        if (_sparkCount >= _sparks.Length)
            return;
        _sparks[_sparkCount++] = new Spark { X = x, Y = y, Kind = kind };
    }

    void AgeSparks(double dt)
    {
        int keep = 0;
        for (int i = 0; i < _sparkCount; i++)
        {
            var spark = _sparks[i];
            spark.Age += dt / (spark.Kind == 0 ? 0.9 : 0.4);
            if (spark.Kind == 0)
                spark.Y -= dt * 16;
            else
                spark.X += (spark.X < 66 ? -1 : 1) * dt * 8;
            if (spark.Age < 1)
                _sparks[keep++] = spark;
        }

        _sparkCount = keep;
    }

    void FillPose()
    {
        double speed = Math.Sqrt(_vx * _vx + _vy * _vy);
        _pose.Face = _face;
        _pose.Breath = Math.Sin(_time * (2.1 - _sleep * 0.9));
        _pose.Blink = _blink;
        _pose.LookX = _lookX;
        _pose.LookY = _lookY;
        _pose.Tilt = _tilt;
        _pose.Lift = _lift;
        _pose.Kick = Math.Sin(Math.Clamp(_kick, 0, 1) * Math.PI);
        _pose.Squash = _squash;
        _pose.Run = _run;
        _pose.Move = Math.Clamp(speed / 260, 0, 1);
        _pose.Happy = _happy;
        _pose.Wag = Math.Sin(_time * (2.6 + speed * 0.015)) * (0.16 + _happy * 0.5 + _pose.Move * 0.35 + _curious * 0.2);
        _pose.Sleep = _sleep;
        _pose.Curious = _curious;
        _pose.Startle = _startle;
        _pose.Yawn = _yawn;
        _pose.Dizzy = _dizzy;
        _pose.Shake = _shake;
        _pose.Born = _born < 0.02 ? 0.02 : _born;
        _pose.Time = _time;
        _pose.Kind = _kind;
        _pose.Sparks = _sparks;
        _pose.SparkCount = _sparkCount;
        _ink.Pose = _pose;
    }

    int PoseStamp()
    {
        static int Q(double v) => (int)Math.Round(v * 8);
        int spark = _sparkCount;
        for (int i = 0; i < _sparkCount; i++)
            spark = unchecked(spark * 17 + Q(_sparks[i].Age) + Q(_sparks[i].Y));
        int time = 0;
        if (_shake > 0.04 || _dizzy > 0.04 || _sleep > 0.4 || _kind == 2 || _startle > 0.05)
            time = (int)(_time * 6);
        return HashCode.Combine(
            Q(_pose.Breath), Q(_pose.Blink), Q(_pose.LookX), Q(_pose.LookY),
            Q(_pose.Face), Q(_pose.Lift), Q(_pose.Kick),
            HashCode.Combine(
                Q(_pose.Wag), Q(_pose.Happy), Q(_pose.Sleep), Q(_pose.Curious),
                Q(_pose.Startle), Q(_pose.Yawn), Q(_pose.Dizzy),
                HashCode.Combine(Q(_pose.Shake), Q(_pose.Move), Q(_pose.Run), _kind, spark, time)));
    }

    void OnDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var cursor = System.Windows.Forms.Cursor.Position;
        _down = true;
        _dragged = false;
        _grabX = cursor.X - _x;
        _grabY = cursor.Y - _y;
        _sleep = 0;
        _calm = 0;
        _hasDragAng = false;
        _spinAccum = 0;
        CaptureMouse();
        Arm(PaceHot);
        e.Handled = true;
    }

    void OnMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _over = true;
        if (!_down)
        {
            _stroke = 1;
            _calm = 0;
            Arm(PaceHot);
            return;
        }

        var cursor = System.Windows.Forms.Cursor.Position;
        double dx = cursor.X - (_x + _grabX);
        double dy = cursor.Y - (_y + _grabY);
        if (dx * dx + dy * dy > 25)
            _dragged = true;
        if (_dragged)
            _stroke = 0;
    }

    void OnUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (!_down)
            return;
        _down = false;
        _hasDragAng = false;
        ReleaseMouseCapture();
        if (_dragged)
        {
            _dragged = false;
            _squash = 1;
            _kick = 0;
            AddSpark(42, 104, 1);
            AddSpark(90, 104, 1);
            Remember();
        }
        else
        {
            _chase = !_chase;
            _kick = 1;
            _sleep = 0;
            _calm = 0;
            _yawn = 0;
            if (_chase)
            {
                var cursor = System.Windows.Forms.Cursor.Position;
                double wPx = BoxW * _toPx;
                double hPx = BoxH * _toPx;
                double dx = cursor.X - (_x + wPx * 0.52);
                double dy = cursor.Y - (_y + hPx * 0.58);
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist > 1)
                {
                    _vx = dx / dist * 160;
                    _vy = dy / dist * 120;
                }
            }

            Remember();
        }

        Arm(PaceHot);
        e.Handled = true;
    }

    void Remember()
    {
        var saved = DeskPetStore.Current;
        saved.Chase = _chase;
        saved.X = _x;
        saved.Y = _y;
        DeskPetStore.Save(saved);
    }

    void DropAtHome()
    {
        var area = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea
                   ?? System.Windows.Forms.Screen.AllScreens[0].WorkingArea;
        _x = area.Left + 36;
        _y = area.Bottom - BoxH * _toPx - 28;
    }

    void Clamp()
    {
        double wPx = BoxW * _toPx;
        double hPx = BoxH * _toPx;
        var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
        _x = Math.Clamp(_x, vs.Left, Math.Max(vs.Left, vs.Right - wPx));
        _y = Math.Clamp(_y, vs.Top, Math.Max(vs.Top, vs.Bottom - hPx));
    }

    void Place()
    {
        if (_x == _placedX && _y == _placedY)
            return;
        _placedX = _x;
        _placedY = _y;
        Left = _x * _toDip;
        Top = _y * _toDip;
    }

    void CacheDpi()
    {
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget == null)
        {
            _toPx = 1;
            _toDip = 1;
            return;
        }

        _toPx = src.CompositionTarget.TransformToDevice.M11;
        if (_toPx < 0.1)
            _toPx = 1;
        _toDip = 1 / _toPx;
    }

    static void Ease(ref double value, double target, double dt, double rate) =>
        value += (target - value) * (1 - Math.Exp(-rate * dt));

    void ApplyToolStyle()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        const int GwlExstyle = -20;
        const int WsExToolwindow = 0x00000080;
        const int WsExNoactivate = 0x08000000;
        int style = GetWindowLong(hwnd, GwlExstyle);
        SetWindowLong(hwnd, GwlExstyle, style | WsExToolwindow | WsExNoactivate);
    }

    IntPtr HitHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != 0x84 || _down)
            return IntPtr.Zero;
        int packed = lParam.ToInt32();
        int sx = (short)(packed & 0xFFFF);
        int sy = (short)((packed >> 16) & 0xFFFF);
        double lx = sx * _toDip - Left;
        double ly = sy * _toDip - Top;
        double dx = (lx - 68) / 52;
        double dy = (ly - 70) / 48;
        if (dx * dx + dy * dy > 1)
        {
            handled = true;
            return new IntPtr(-1);
        }

        return IntPtr.Zero;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}

struct Spark
{
    public double X;
    public double Y;
    public double Age;
    public int Kind;
}

sealed class PetPose
{
    public double Face = 1;
    public double Breath;
    public double Blink = 1;
    public double LookX;
    public double LookY;
    public double Tilt;
    public double Lift;
    public double Kick;
    public double Squash;
    public double Run;
    public double Move;
    public double Happy;
    public double Wag;
    public double Sleep;
    public double Curious;
    public double Startle;
    public double Yawn;
    public double Dizzy;
    public double Shake;
    public double Born = 1;
    public double Time;
    public int Kind;
    public Spark[] Sparks = Array.Empty<Spark>();
    public int SparkCount;
}

sealed class PetInk : FrameworkElement
{
    public PetPose Pose { get; set; } = new();

    protected override void OnRender(DrawingContext dc)
    {
        PetDraw.Paint(dc, Pose, ActualWidth > 1 ? ActualWidth : 132, ActualHeight > 1 ? ActualHeight : 120);
    }
}

static class PetDraw
{
    static readonly System.Windows.Media.Pen Line = PenOf(Color.FromArgb(0xCC, 0x1A, 0x12, 0x24), 1.55);
    static readonly System.Windows.Media.Pen Smile = PenOf(Color.FromArgb(0xF0, 0x2A, 0x1C, 0x34), 1.7);
    static readonly System.Windows.Media.Pen JoyEye = PenOf(Color.FromArgb(0xF2, 0x2A, 0x1C, 0x34), 2.05);
    static readonly SolidColorBrush Cream = Solid(Color.FromRgb(0xF4, 0xE2, 0xCC));
    static readonly SolidColorBrush Fang = Solid(Color.FromRgb(0xFF, 0xF8, 0xF2));
    static readonly SolidColorBrush Mint = Solid(Color.FromRgb(0x7E, 0xE0, 0xC8));
    static readonly SolidColorBrush MintDeep = Solid(Color.FromRgb(0x3E, 0x8E, 0x80));
    static readonly SolidColorBrush Blush = Solid(Color.FromArgb(0x88, 0xE8, 0x90, 0xA8));
    static readonly SolidColorBrush Foot = Solid(Color.FromRgb(0x2C, 0x22, 0x3E));
    static readonly SolidColorBrush White = Solid(Color.FromRgb(0xF8, 0xF5, 0xF0));
    static readonly SolidColorBrush Pupil = Solid(Color.FromRgb(0x16, 0x10, 0x1E));
    static readonly SolidColorBrush HeartBrush = Solid(Color.FromRgb(0xF0, 0x86, 0xA8));
    static readonly RadialGradientBrush Plush = MakePlush();
    static readonly RadialGradientBrush Shadow = MakeShadow();
    static readonly Coat[] Looks = { Tooth(), Fangy(), Winged() };

    public static int KindOf(string? id)
    {
        if (string.Equals(id, "fang", StringComparison.Ordinal))
            return 1;
        if (string.Equals(id, "wing", StringComparison.Ordinal))
            return 2;
        return 0;
    }

    public static string KindId(int kind) => kind == 1 ? "fang" : kind == 2 ? "wing" : "tooth";

    public static void Paint(DrawingContext dc, PetPose pose, double w, double h)
    {
        double cx = w * 0.515;
        double cy = h * 0.60;
        double born = pose.Born < 0.02 ? 0.02 : pose.Born > 1.08 ? 1.08 : pose.Born;
        double squash = pose.Squash;
        double sx = born * (1 + pose.Move * 0.07 + squash * 0.14 + pose.Startle * 0.06);
        double sy = born * (1 - pose.Move * 0.05 - squash * 0.16 + pose.Breath * 0.025 - pose.Startle * 0.04 + pose.Yawn * 0.03);
        double rise = pose.Lift * 14 + pose.Kick * 12 + Math.Abs(Math.Sin(pose.Run)) * pose.Move * 7 + pose.Curious * 3 + pose.Startle * 8;
        double wobble = Math.Sin(pose.Time * (pose.Shake > 0.05 ? 38 : 14)) * (pose.Shake * 0.22 + pose.Dizzy * 0.18);

        dc.PushOpacity(1 - pose.Lift * 0.65);
        dc.DrawEllipse(Shadow, null, new Point(cx, h * 0.90), 26 * (1 - pose.Lift * 0.35), 7);
        dc.Pop();

        var sparks = pose.Sparks;
        int sparkCount = pose.SparkCount;
        for (int i = 0; i < sparkCount; i++)
        {
            if (sparks[i].Kind != 1)
                continue;
            double a = 1 - sparks[i].Age;
            dc.PushOpacity(a * 0.45);
            dc.DrawEllipse(Cream, null, new Point(sparks[i].X, sparks[i].Y), 4 + sparks[i].Age * 6, 2.2);
            dc.Pop();
        }

        double face = pose.Face;
        if (face > 1.15)
            face = 1.15;
        else if (face < -1.15)
            face = -1.15;

        var coat = Looks[pose.Kind < 0 || pose.Kind > 2 ? 0 : pose.Kind];
        dc.PushTransform(new TranslateTransform(0, -rise));
        dc.PushTransform(new RotateTransform((pose.Tilt + wobble) * 180 / Math.PI, cx, cy));
        dc.PushTransform(new ScaleTransform(sx * face, sy, cx, cy));

        if (coat.Wings)
            Wings(dc, cx, cy, pose, coat);

        Tail(dc, cx, cy, pose.Wag, coat);

        double perk = pose.Curious * 0.22 - pose.Startle * 0.28;
        Ear(dc, new Point(cx - 16, cy - 28), -0.5 + perk + Math.Sin(pose.Time * 1.6) * 0.05, 1, coat);
        Ear(dc, new Point(cx + 16, cy - 30), 0.45 - perk + Math.Sin(pose.Time * 1.4 + 1) * 0.05, -1, coat);

        dc.DrawEllipse(coat.Body, Line, new Point(cx, cy + 2), coat.Rx, coat.Ry);
        dc.DrawEllipse(coat.Belly, null, new Point(cx + 1, cy + 10), coat.Rx * 0.47, coat.Ry * 0.46);

        double arm = pose.Lift * 9 + pose.Happy * 5 + pose.Startle * 7 + pose.Curious * 2;
        dc.DrawEllipse(coat.Body, Line, new Point(cx - 30, cy + 8 - arm), 8, 5.5);
        dc.DrawEllipse(coat.Body, Line, new Point(cx + 29, cy + 9 - arm), 8, 5.5);

        double step = Math.Sin(pose.Run);
        double hang = pose.Lift * (5 + Math.Sin(pose.Time * 9) * 2.5);
        double footL = pose.Lift > 0.2 ? hang : Math.Max(0, step) * pose.Move * 8;
        double footR = pose.Lift > 0.2 ? hang * 0.8 : Math.Max(0, -step) * pose.Move * 8;
        dc.DrawEllipse(coat.Foot, null, new Point(cx - 14, cy + 28 - footL), 8, 4.5);
        dc.DrawEllipse(coat.Foot, null, new Point(cx + 14, cy + 28 - footR), 8, 4.5);

        if (coat.Horns)
        {
            Horn(dc, new Point(cx - 8, cy - 30), -0.35, coat);
            Horn(dc, new Point(cx + 9, cy - 32), 0.4, coat);
        }

        Tuft(dc, cx, cy, coat);

        double open = pose.Blink * (1 - pose.Sleep * 0.62) * (1 - pose.Happy * 0.15) * (1 - pose.Yawn * 0.82);
        if (open < 0.08)
            open = 0.08;
        else if (open > 1)
            open = 1;
        double eyeScale = (1 + pose.Curious * 0.12 + pose.Startle * 0.28) * (1 - pose.Dizzy * 0.15);
        Eye(dc, new Point(cx - 10, cy - 6), open, pose.LookX, pose.LookY, pose.Happy, eyeScale, pose.Dizzy, pose.Startle, pose.Time, coat);
        Eye(dc, new Point(cx + 12, cy - 7), open, pose.LookX, pose.LookY, pose.Happy, eyeScale * 0.92, pose.Dizzy, pose.Startle, pose.Time + 0.4, coat);

        if (pose.Happy > 0.15 || pose.Curious > 0.4)
        {
            dc.PushOpacity(Math.Max(pose.Happy, pose.Curious * 0.45));
            dc.DrawEllipse(Blush, null, new Point(cx - 20, cy + 2), 5, 3);
            dc.DrawEllipse(Blush, null, new Point(cx + 20, cy + 3), 5, 3);
            dc.Pop();
        }

        dc.DrawEllipse(coat.Deep, null, new Point(cx + 1, cy + 2), 2.1, 1.5);

        if (pose.Yawn > 0.18)
        {
            dc.PushOpacity(Math.Min(1, pose.Yawn));
            dc.DrawEllipse(White, Smile, new Point(cx + 1, cy + 11), 4.2, 2.4 + pose.Yawn * 5);
            dc.Pop();
        }
        else
        {
            double smile = 5.5 + pose.Happy * 4.5 - pose.Startle * 3;
            double width = coat.Fang > 1.4 ? 11 : 9;
            StrokeArc(dc, Smile, cx + 1, cy + 7 + pose.Startle * 2, width, smile, false);
            double tooth = coat.Fang;
            FangAt(dc, new Point(cx - 5, cy + 8), (3.2 + pose.Happy * 2.4) * tooth);
            FangAt(dc, new Point(cx + 6, cy + 8), (2.8 + pose.Happy * 2.2) * tooth);
        }

        if (pose.Startle > 0.4)
        {
            dc.PushOpacity(pose.Startle);
            dc.DrawLine(Smile, new Point(cx + 20, cy - 42), new Point(cx + 20, cy - 50));
            dc.DrawLine(Smile, new Point(cx + 26, cy - 40), new Point(cx + 30, cy - 48));
            dc.Pop();
        }

        if (pose.Sleep > 0.45)
        {
            dc.PushOpacity(pose.Sleep * 0.8);
            double bob = Math.Sin(pose.Time * 1.4) * 3;
            dc.DrawEllipse(coat.Accent, null, new Point(cx + 24, cy - 24 - bob), 3.2, 3.2);
            dc.DrawEllipse(coat.Accent, null, new Point(cx + 30, cy - 32 - bob), 2.1, 2.1);
            dc.Pop();
        }

        dc.Pop();
        dc.Pop();
        dc.Pop();

        for (int i = 0; i < sparkCount; i++)
        {
            if (sparks[i].Kind != 0)
                continue;
            Heart(dc, sparks[i].X, sparks[i].Y, 7, 1 - sparks[i].Age);
        }
    }

    static void Tail(DrawingContext dc, double cx, double cy, double wag, Coat coat)
    {
        double x0 = cx - 24;
        double y0 = cy + 6;
        double x1 = cx - 48;
        double y1 = cy - 8 + wag * 22;
        double x2 = cx - 40;
        double y2 = cy + 18 + wag * 8;
        for (int i = 1; i <= 4; i++)
        {
            double t = i / 4.0;
            double u = 1 - t;
            double x = u * u * x0 + 2 * u * t * x1 + t * t * x2;
            double y = u * u * y0 + 2 * u * t * y1 + t * t * y2;
            bool tip = i == 4;
            double r = tip ? 5.4 : 4.7 - i * 0.3;
            dc.DrawEllipse(tip ? coat.Accent : coat.Deep, tip ? Line : null, new Point(x, y), r, r * 0.86);
        }
    }

    static void Wings(DrawingContext dc, double cx, double cy, PetPose pose, Coat coat)
    {
        double flap = Math.Sin(pose.Time * (2.4 + pose.Move * 7)) * (14 + pose.Move * 16 + pose.Happy * 8) * (1 - pose.Sleep * 0.85);
        Wing(dc, new Point(cx - 30, cy - 2), -32 + flap, coat);
        Wing(dc, new Point(cx + 30, cy - 1), 32 - flap, coat);
    }

    static void Wing(DrawingContext dc, Point at, double deg, Coat coat)
    {
        dc.PushTransform(new RotateTransform(deg, at.X, at.Y));
        dc.DrawEllipse(coat.Accent, Line, at, 16, 7.2);
        dc.DrawEllipse(coat.Inner, null, new Point(at.X, at.Y + 1), 8, 3.1);
        dc.Pop();
    }

    static void Tuft(DrawingContext dc, double cx, double cy, Coat coat)
    {
        dc.PushTransform(new RotateTransform(16, cx + 3, cy - 36));
        dc.DrawEllipse(coat.Accent, Line, new Point(cx + 3, cy - 36), coat.Fang > 1.4 ? 5.2 : 4.2, coat.Fang > 1.4 ? 6.4 : 8.2);
        dc.Pop();
    }

    static void Ear(DrawingContext dc, Point at, double angle, int side, Coat coat)
    {
        dc.PushTransform(new RotateTransform(angle * 180 / Math.PI, at.X, at.Y + 8));
        dc.DrawEllipse(coat.Body, Line, at, 7 * coat.Ear, 11 * coat.Ear);
        dc.DrawEllipse(coat.Inner, null, new Point(at.X + side * 1.2, at.Y + 1), 3.4 * coat.Ear, 6 * coat.Ear);
        dc.Pop();
    }

    static void Horn(DrawingContext dc, Point at, double angle, Coat coat)
    {
        dc.PushTransform(new RotateTransform(angle * 180 / Math.PI, at.X, at.Y + 6));
        dc.DrawEllipse(coat.Belly, Line, at, 4.2, 7);
        dc.Pop();
    }

    static void Eye(DrawingContext dc, Point at, double open, double lookX, double lookY, double happy, double scale, double dizzy, double startle, double time, Coat coat)
    {
        double joy = (happy - 0.35) / 0.65;
        if (joy < 0)
            joy = 0;
        else if (joy > 1)
            joy = 1;
        if (dizzy > 0.45)
            joy = 0;
        double rx = 8.2 * scale;
        double ry = (7.6 * open + 0.8) * scale;
        if (joy < 0.98)
        {
            dc.PushOpacity(1 - joy);
            dc.DrawEllipse(White, Line, at, rx, ry < 1.2 ? 1.2 : ry);
            double pupilScale = (1 - startle * 0.4) * (dizzy > 0.45 ? 0 : 1);
            if (pupilScale > 0.05)
            {
                var pupilAt = new Point(at.X + lookX * 3.1, at.Y + lookY * 2.6 * open);
                dc.DrawEllipse(Pupil, null, pupilAt, 3.5 * scale * pupilScale, 3.8 * scale * (open < 0.35 ? 0.35 : open));
                dc.DrawEllipse(White, null, new Point(pupilAt.X - 1.5, pupilAt.Y - 1.7), 1.45, 1.45);
            }

            if (dizzy > 0.35)
            {
                double orbit = 2.4;
                double a = time * 9;
                dc.DrawEllipse(coat.Deep, null, new Point(at.X + Math.Cos(a) * orbit, at.Y + Math.Sin(a) * orbit * 0.6), 1.5, 1.5);
                dc.DrawEllipse(coat.Accent, null, new Point(at.X + Math.Cos(a + 2) * orbit, at.Y + Math.Sin(a + 2) * orbit * 0.6), 1.2, 1.2);
            }

            dc.Pop();
        }

        if (joy > 0.02)
        {
            dc.PushOpacity(joy);
            StrokeArc(dc, JoyEye, at.X, at.Y + 1, rx, 7 * scale, true);
            dc.Pop();
        }
    }

    static void FangAt(DrawingContext dc, Point at, double h)
    {
        if (h < 1.6)
            h = 1.6;
        dc.DrawEllipse(Fang, Line, new Point(at.X, at.Y + h * 0.42), h > 7 ? 2.8 : 2.15, h * 0.5);
    }

    static void Heart(DrawingContext dc, double x, double y, double s, double opacity)
    {
        if (opacity <= 0)
            return;
        dc.PushOpacity(opacity);
        dc.DrawEllipse(HeartBrush, null, new Point(x - s * 0.32, y), s * 0.38, s * 0.38);
        dc.DrawEllipse(HeartBrush, null, new Point(x + s * 0.32, y), s * 0.38, s * 0.38);
        dc.DrawEllipse(HeartBrush, null, new Point(x, y + s * 0.36), s * 0.46, s * 0.42);
        dc.Pop();
    }

    static void StrokeArc(DrawingContext dc, System.Windows.Media.Pen pen, double x, double y, double width, double depth, bool up)
    {
        if (depth < 0.6)
            depth = 0.6;
        double sign = up ? -1 : 1;
        double prevX = x - width;
        double prevY = y;
        const int steps = 6;
        for (int i = 1; i <= steps; i++)
        {
            double u = i / (double)steps * 2 - 1;
            double px = x + u * width;
            double py = y + sign * depth * (1 - u * u);
            dc.DrawLine(pen, new Point(prevX, prevY), new Point(px, py));
            prevX = px;
            prevY = py;
        }
    }

    static Coat Tooth() => new()
    {
        Body = Plush,
        Belly = Cream,
        Inner = Mint,
        Accent = Mint,
        Deep = MintDeep,
        Foot = Foot,
        Rx = 34,
        Ry = 28,
        Fang = 1,
        Ear = 1,
        Horns = true
    };

    static Coat Fangy() => new()
    {
        Body = PlushOf(0xF8, 0xD0, 0xB8, 0xE0, 0x90, 0x70, 0xA8, 0x5A, 0x48),
        Belly = Solid(Color.FromRgb(0xFF, 0xF3, 0xEA)),
        Inner = Solid(Color.FromRgb(0xF6, 0xC2, 0xB0)),
        Accent = Solid(Color.FromRgb(0xF0, 0x90, 0x80)),
        Deep = Solid(Color.FromRgb(0xC4, 0x5C, 0x4C)),
        Foot = Solid(Color.FromRgb(0x6A, 0x40, 0x34)),
        Rx = 36,
        Ry = 30,
        Fang = 1.9,
        Ear = 0.82
    };

    static Coat Winged() => new()
    {
        Body = PlushOf(0xE8, 0xF4, 0xFF, 0x8E, 0xB4, 0xDC, 0x4E, 0x6E, 0x98),
        Belly = Solid(Color.FromRgb(0xF4, 0xF8, 0xFF)),
        Inner = Solid(Color.FromRgb(0xB6, 0xE8, 0xDC)),
        Accent = Mint,
        Deep = Solid(Color.FromRgb(0x3E, 0x7A, 0x6C)),
        Foot = Solid(Color.FromRgb(0x3A, 0x4E, 0x68)),
        Rx = 33,
        Ry = 27,
        Fang = 0.75,
        Ear = 1.05,
        Wings = true
    };

    sealed class Coat
    {
        public System.Windows.Media.Brush Body = null!;
        public System.Windows.Media.Brush Belly = null!;
        public System.Windows.Media.Brush Inner = null!;
        public System.Windows.Media.Brush Accent = null!;
        public System.Windows.Media.Brush Deep = null!;
        public System.Windows.Media.Brush Foot = null!;
        public double Rx = 34;
        public double Ry = 28;
        public double Fang = 1;
        public double Ear = 1;
        public bool Horns;
        public bool Wings;
    }

    static RadialGradientBrush MakePlush()
        => PlushOf(0xE4, 0xD4, 0xF4, 0x8A, 0x6E, 0xA8, 0x4A, 0x36, 0x62);

    static RadialGradientBrush PlushOf(byte r1, byte g1, byte b1, byte r2, byte g2, byte b2, byte r3, byte g3, byte b3)
    {
        var brush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.32, 0.28),
            Center = new Point(0.42, 0.38),
            RadiusX = 0.75,
            RadiusY = 0.8
        };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(r1, g1, b1), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(r2, g2, b2), 0.42));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(r3, g3, b3), 1));
        brush.Freeze();
        return brush;
    }

    static RadialGradientBrush MakeShadow()
    {
        var brush = new RadialGradientBrush(Color.FromArgb(0x55, 0x10, 0x0C, 0x16), Color.FromArgb(0x00, 0x10, 0x0C, 0x16));
        brush.Freeze();
        return brush;
    }

    static SolidColorBrush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    static System.Windows.Media.Pen PenOf(Color color, double thickness)
    {
        var pen = new System.Windows.Media.Pen(Solid(color), thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return pen;
    }
}
