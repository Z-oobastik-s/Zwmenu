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
    const double BoxW = 160;
    const double BoxH = 146;
    const int PaceHot = 42;
    const int PaceSleep = 240;

    static DeskPetWindow? _live;

    readonly PetInk _ink = new();
    readonly PetPose _pose = new();
    readonly Spark[] _sparks = new Spark[6];
    readonly Tap[] _taps = new Tap[6];
    static readonly byte[] KeyState = new byte[256];
    static readonly char[] KeyBuf = new char[4];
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
    int _tapCount;
    int _reachSlot;
    char _lastCh;
    long _pokeMs;
    double _board;
    double _boardHold;
    double _reach;
    double _reachLag;
    double _missX;
    double _missY;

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
            _live.Arm(PaceHot);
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
            Arm(PaceHot);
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
        FitBoard();
        if (moved)
            Place();
        FillPose();
        int stamp = PoseStamp();
        if (_paceMs <= PaceHot || stamp != _stamp)
        {
            _stamp = stamp;
            _ink.InvalidateVisual();
        }

        Arm(PickPace());
    }

    int PickPace()
    {
        double speed = _vx * _vx + _vy * _vy;
        if (_board > 0.04 || _tapCount > 0 || _dragged || _down || _sparkCount > 0 || _blinkLeft > 0
            || _kick > 0.04 || _born < 0.98 || _squash > 0.05 || _stroke > 0.05 || _happy > 0.08
            || _startle > 0.05 || _yawn > 0.05 || _dizzy > 0.05 || _shake > 0.05
            || _curious > 0.08 || _greet > 0.05 || speed > 36 || _sleep < 0.86 || _kind == 2)
            return PaceHot;
        return PaceSleep;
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
            AddSpark(74 + Random.Shared.NextDouble() * 20, 36, 0);
        }

        AgeSparks(dt);
        StepBoard(dt);
        return moved;
    }

    public static void NoteKey(int vk, int scan)
    {
        var pet = _live;
        if (pet == null || !pet._want || !pet.IsVisible)
            return;
        char ch = PeekChar(vk, scan);
        if (ch == '\0')
            return;
        pet.HitKey(ch);
    }

    static char PeekChar(int vk, int scan)
    {
        if (vk is 0x10 or 0x11 or 0x12 or 0x14 or 0x5B or 0x5C or 0x5D or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5)
            return '\0';
        if (!GetKeyboardState(KeyState))
            return '\0';
        int n = ToUnicode((uint)vk, (uint)scan, KeyState, KeyBuf, KeyBuf.Length, 4);
        if (n <= 0)
            return '\0';
        char ch = KeyBuf[0];
        if (ch == '\r')
            return '⏎';
        if (ch == '\b')
            return '⌫';
        if (char.IsControl(ch))
            return '\0';
        return ch;
    }

    void HitKey(char ch)
    {
        long now = Environment.TickCount64;
        if (ch == _lastCh && now - _pokeMs < 150)
            return;
        _lastCh = ch;
        _pokeMs = now;
        _boardHold = 2.5;
        if (_board < 0.16)
            _board = 0.16;
        int slot = ch == ' ' ? 11 : (ch * 13) % 11;
        int at = -1;
        for (int i = 0; i < _tapCount; i++)
        {
            if (_taps[i].Slot == slot)
            {
                at = i;
                break;
            }
        }

        if (at < 0)
        {
            if (_tapCount < _taps.Length)
                at = _tapCount++;
            else
            {
                at = 0;
                for (int i = 1; i < _taps.Length; i++)
                {
                    if (_taps[i].Press < _taps[at].Press)
                        at = i;
                }
            }
        }

        _taps[at].Glyph = ch;
        _taps[at].Slot = slot;
        _taps[at].Press = 1;
        _taps[at].Y = 3.4;
        _taps[at].Vel = -176;
        _reachSlot = slot;
        _reachLag = 0.07;
        _missX = (slot & 1) == 0 ? -4.2 : 3.6;
        _missY = (slot % 3 - 1) * 2.6;
        _sleep = 0;
        _calm = 0;
        Arm(PaceHot);
    }

    void StepBoard(double dt)
    {
        if (_boardHold > 0)
            _boardHold -= dt;
        double want = _boardHold > 0 ? 1 : 0;
        Ease(ref _board, want, dt, want > 0 ? 12 : 2.6);
        if (_reachLag > 0)
            _reachLag -= dt;
        double reachWant = _boardHold > 0.12 && _reachLag <= 0 ? 1 : 0;
        Ease(ref _reach, reachWant, dt, 9);
        int keep = 0;
        for (int i = 0; i < _tapCount; i++)
        {
            var tap = _taps[i];
            tap.Vel += -tap.Y * 82 * dt;
            tap.Vel *= Math.Exp(-5.2 * dt);
            tap.Y += tap.Vel * dt;
            tap.Press -= dt * 0.38;
            if (tap.Press < 0)
                tap.Press = 0;
            if (tap.Press <= 0.02 && Math.Abs(tap.Y) < 0.3 && Math.Abs(tap.Vel) < 10)
                continue;
            _taps[keep++] = tap;
        }

        _tapCount = keep;
    }

    void FitBoard()
    {
        double w = _board > 0.08 ? BoxW + PetDraw.BoardW : BoxW;
        if (Math.Abs(Width - w) < 0.5)
            return;
        Width = w;
        _placedX = double.NaN;
        Clamp();
        Place();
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
        double rest = 1 - _sleep * 0.82;
        _pose.Wag = Math.Sin(_time * (3.4 + speed * 0.008)) * (0.78 + _happy * 0.28 + _pose.Move * 0.4 + _curious * 0.12) * rest;
        _pose.Board = _board;
        _pose.Reach = _reach;
        _pose.ReachSlot = _reachSlot;
        _pose.MissX = _missX;
        _pose.MissY = _missY;
        _pose.Taps = _taps;
        _pose.TapCount = _tapCount;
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
        if (_shake > 0.04 || _dizzy > 0.04 || _sleep > 0.4 || _kind == 2 || _startle > 0.05 || _board > 0.04)
            time = (int)(_time * 8);
        int taps = _tapCount;
        for (int i = 0; i < _tapCount; i++)
            taps = unchecked(taps * 19 + _taps[i].Glyph + Q(_taps[i].Y) + Q(_taps[i].Press));
        return HashCode.Combine(
            Q(_pose.Breath), Q(_pose.Blink), Q(_pose.LookX), Q(_pose.LookY),
            Q(_pose.Face), Q(_pose.Lift), Q(_pose.Kick),
            HashCode.Combine(
                Q(_pose.Wag), Q(_pose.Board), Q(_pose.Reach), Q(_pose.Happy),
                HashCode.Combine(Q(_pose.Sleep), Q(_pose.Curious), Q(_pose.Startle), Q(_pose.Yawn),
                    Q(_pose.Dizzy), Q(_pose.Shake), Q(_pose.Move),
                    HashCode.Combine(Q(_pose.Run), _kind, spark, time, taps))));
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
            AddSpark(52, 124, 1);
            AddSpark(112, 124, 1);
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
        double wPx = (_board > 0.08 ? BoxW + PetDraw.BoardW : BoxW) * _toPx;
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
        double dx = (lx - BoxW * 0.50) / 72;
        double dy = (ly - BoxH * 0.56) / 64;
        if (dx * dx + dy * dy > 1)
        {
            handled = true;
            return new IntPtr(-1);
        }

        return IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    static extern bool GetKeyboardState(byte[] lpKeyState);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int ToUnicode(uint wVirtKey, uint wScanCode, byte[] lpKeyState, char[] pwszBuff, int cchBuff, uint wFlags);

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

struct Tap
{
    public char Glyph;
    public int Slot;
    public double Press;
    public double Y;
    public double Vel;
}

struct GlyphMark
{
    public char C;
    public Geometry? G;
    public double W;
    public double H;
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
    public double Board;
    public double Reach;
    public double MissX;
    public double MissY;
    public int ReachSlot;
    public Tap[] Taps = Array.Empty<Tap>();
    public int TapCount;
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
        PetDraw.Paint(dc, Pose, ActualWidth > 1 ? ActualWidth : 160, ActualHeight > 1 ? ActualHeight : 146);
    }
}

static class PetDraw
{
    static readonly System.Windows.Media.Pen Line = PenOf(Color.FromArgb(0xD0, 0x1A, 0x12, 0x24), 1.15);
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
    static readonly SolidColorBrush Mouth = Solid(Color.FromRgb(0x2C, 0x16, 0x22));
    static readonly SolidColorBrush Tongue = Solid(Color.FromRgb(0xE0, 0x78, 0x88));
    static readonly System.Windows.Media.Pen ShinePen = PenOf(Color.FromArgb(0xEE, 0xFF, 0xFF, 0xFF), 0.8);
    static readonly System.Windows.Media.Pen VeinPen = PenOf(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF), 0.65);
    static readonly StreamGeometry BodyShape = Shape(BodyOf);
    static readonly StreamGeometry BellyShape = Shape(BellyOf);
    static readonly StreamGeometry EarShape = Shape(EarOf);
    static readonly StreamGeometry EarInnerShape = Shape(EarInnerOf);
    static readonly StreamGeometry EarSoftShape = Shape(EarSoftOf);
    static readonly StreamGeometry EarSoftInnerShape = Shape(EarSoftInnerOf);
    static readonly StreamGeometry HornShape = Shape(HornOf);
    static readonly StreamGeometry TuftShape = Shape(TuftOf);
    static readonly StreamGeometry FangSmallShape = Shape(g => FangOf(g, 2.1, 7.2));
    static readonly StreamGeometry FangMidShape = Shape(g => FangOf(g, 2.5, 10.2));
    static readonly StreamGeometry FangBigShape = Shape(g => FangOf(g, 3.3, 15.4));
    static readonly StreamGeometry EyeShape = Shape(EyeOf);
    static readonly StreamGeometry LidShape = Shape(LidOf);
    static readonly StreamGeometry BrowShape = Shape(BrowOf);
    static readonly StreamGeometry HappyEyeShape = Shape(HappyEyeOf);
    static readonly StreamGeometry SmileShape = Shape(g => SmileOf(g, 7.4, 4.4));
    static readonly StreamGeometry SmileWideShape = Shape(g => SmileOf(g, 10.2, 3.6));
    static readonly StreamGeometry PocketShape = Shape(PocketOf);
    static readonly StreamGeometry YawnShape = Shape(YawnOf);
    static readonly StreamGeometry TongueShape = Shape(TongueOf);
    static readonly StreamGeometry PawShape = Shape(PawOf);
    static readonly StreamGeometry ArmShape = Shape(ArmOf);
    static readonly StreamGeometry TailBitShape = Shape(TailBitOf);
    static readonly SolidColorBrush Deck = Solid(Color.FromRgb(0x16, 0x13, 0x1C));
    static readonly SolidColorBrush Cap = Solid(Color.FromRgb(0x3A, 0x32, 0x48));
    static readonly Typeface KeyFace = new("Segoe UI");
    static readonly GlyphMark[] Glyphs = new GlyphMark[40];
    static int _glyphCount;
    static readonly StreamGeometry FeatherShape = Shape(g => FeatherOf(g, 27));
    static readonly StreamGeometry FeatherSmallShape = Shape(g => FeatherOf(g, 18));
    static readonly StreamGeometry VeinShape = Shape(VeinOf);
    static readonly StreamGeometry HeartShape = Shape(HeartOf);
    static readonly StreamGeometry CheekShape = Shape(CheekOf);
    static readonly StreamGeometry NoseShape = Shape(NoseOf);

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
        BeginFrame();
        double cx = w * 0.50;
        double cy = h * 0.56;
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
        dc.PushTransform(Move(0, -rise));
        dc.PushTransform(Spin((pose.Tilt + wobble) * 180 / Math.PI, cx, cy));
        dc.PushTransform(Zoom(sx * face, sy, cx, cy));

        if (coat.Wings)
            Wings(dc, cx, cy, pose, coat);

        Tail(dc, cx, cy, pose.Wag, pose.Time, coat);

        double perk = pose.Curious * 12 - pose.Startle * 14;
        var ear = coat.RoundEar ? EarSoftShape : EarShape;
        var earIn = coat.RoundEar ? EarSoftInnerShape : EarInnerShape;
        Ear(dc, cx - 20, cy - 16, -28 + perk + Math.Sin(pose.Time * 1.6) * 3, 1, coat, ear, earIn);
        Ear(dc, cx + 20, cy - 16, 26 - perk + Math.Sin(pose.Time * 1.4 + 1) * 3, -1, coat, ear, earIn);

        Stamp(dc, BodyShape, coat.Body, Line, cx, cy + 4);
        Stamp(dc, BellyShape, coat.Belly, null, cx + 1, cy + 12);

        double arm = pose.Lift * 10 + pose.Happy * 6 + pose.Startle * 8 + pose.Curious * 2;
        Limb(dc, cx - 32, cy + 6 - arm, -18 - arm * 0.6, coat);
        Limb(dc, cx + 32, cy + 6 - arm, 18 + arm * 0.6, coat);

        double step = Math.Sin(pose.Run);
        double hang = pose.Lift * (6 + Math.Sin(pose.Time * 9) * 2.2);
        double footL = pose.Lift > 0.2 ? hang : Math.Max(0, step) * pose.Move * 8;
        double footR = pose.Lift > 0.2 ? hang * 0.8 : Math.Max(0, -step) * pose.Move * 8;
        Paw(dc, cx - 15, cy + 32 - footL, coat);
        Paw(dc, cx + 15, cy + 32 - footR, coat);

        if (coat.Horns)
        {
            Stamp(dc, HornShape, coat.Belly, Line, cx - 9, cy - 24, -24);
            Stamp(dc, HornShape, coat.Belly, Line, cx + 10, cy - 25, 22, 0, 0, -1);
        }

        Stamp(dc, TuftShape, coat.Accent, Line, cx + 2, cy - 26, 8);

        double open = pose.Blink * (1 - pose.Sleep * 0.62) * (1 - pose.Happy * 0.15) * (1 - pose.Yawn * 0.82);
        if (open < 0.08)
            open = 0.08;
        else if (open > 1)
            open = 1;
        double eyeScale = (1 + pose.Curious * 0.1 + pose.Startle * 0.22) * (1 - pose.Dizzy * 0.12);
        Eye(dc, new Point(cx - 12, cy - 2), open, pose.LookX, pose.LookY, pose.Happy, eyeScale, pose.Dizzy, pose.Startle, pose.Time, pose.Curious, -1, coat);
        Eye(dc, new Point(cx + 13, cy - 3), open, pose.LookX, pose.LookY, pose.Happy, eyeScale * 0.94, pose.Dizzy, pose.Startle, pose.Time + 0.4, pose.Curious, 1, coat);

        if (pose.Happy > 0.15 || pose.Curious > 0.4)
        {
            dc.PushOpacity(Math.Max(pose.Happy, pose.Curious * 0.45));
            Stamp(dc, CheekShape, Blush, null, cx - 22, cy + 6);
            Stamp(dc, CheekShape, Blush, null, cx + 22, cy + 6, 0, 0, 0, -1);
            dc.Pop();
        }

        Stamp(dc, NoseShape, coat.Deep, Line, cx + 0.5, cy + 6);

        if (pose.Yawn > 0.18)
        {
            dc.PushOpacity(Math.Min(1, pose.Yawn));
            Stamp(dc, YawnShape, Mouth, Line, cx + 1, cy + 12);
            Stamp(dc, TongueShape, Tongue, null, cx + 1, cy + 15);
            dc.Pop();
        }
        else
        {
            double drop = pose.Startle * 2;
            Stamp(dc, coat.Fang > 1.4 ? SmileWideShape : SmileShape, null, Smile, cx + 1, cy + 11 + drop);
            Stamp(dc, PocketShape, Mouth, null, cx + 1, cy + 12 + drop, 0, 0, 0, 1, coat.Fang > 1.4 ? 1.18 : 1);
            Teeth(dc, cx, cy + 12 + drop, coat);
        }

        if (pose.Startle > 0.4)
        {
            dc.PushOpacity(pose.Startle);
            dc.DrawLine(Smile, new Point(cx + 24, cy - 40), new Point(cx + 24, cy - 48));
            dc.DrawLine(Smile, new Point(cx + 30, cy - 38), new Point(cx + 34, cy - 46));
            dc.Pop();
        }

        if (pose.Sleep > 0.45)
        {
            dc.PushOpacity(pose.Sleep * 0.85);
            double bob = Math.Sin(pose.Time * 1.4) * 3;
            Zed(dc, cx + 28, cy - 30 - bob, 7);
            Zed(dc, cx + 38, cy - 40 - bob, 5);
            dc.Pop();
        }

        dc.Pop();
        dc.Pop();
        dc.Pop();

        if (pose.Board > 0.02)
        {
            dc.PushOpacity(pose.Board > 1 ? 1 : pose.Board);
            Keys(dc, pose, coat);
            dc.Pop();
        }

        for (int i = 0; i < sparkCount; i++)
        {
            if (sparks[i].Kind != 0)
                continue;
            Heart(dc, sparks[i].X, sparks[i].Y, 7, 1 - sparks[i].Age);
        }
    }

    public const double BoardW = 136;

    static void Tail(DrawingContext dc, double cx, double cy, double wag, double time, Coat coat)
    {
        double swing = wag * 34 + Math.Sin(time * 5.1) * 8;
        double x = cx - 10;
        double y = cy + 8;
        double ang = 0;
        for (int i = 0; i < 3; i++)
        {
            ang = swing * (0.32 + i * 0.34) + Math.Sin(time * 5.4 - i * 0.62) * (4 + i * 5);
            var bit = i == 2 ? coat.Accent : coat.Mid;
            Stamp(dc, TailBitShape, bit, Line, x, y, ang);
            double rad = ang * Math.PI / 180.0;
            x += -12.4 * Math.Cos(rad);
            y += -12.4 * Math.Sin(rad);
        }

        dc.PushTransform(Move(x, y));
        dc.DrawEllipse(coat.Accent, Line, new Point(0, 0), 6.4, 5.1);
        dc.DrawEllipse(coat.Mid, null, new Point(-1.1, -0.8), 2.6, 2);
        dc.Pop();
    }

    static void Keys(DrawingContext dc, PetPose pose, Coat coat)
    {
        dc.DrawRoundedRectangle(Deck, Line, new Rect(164, 46, 128, 78), 12, 12);
        for (int slot = 0; slot < 12; slot++)
        {
            KeySpot(slot, out double x, out double y, out double w, out double h);
            Tap tap = default;
            bool hot = false;
            var taps = pose.Taps;
            int count = pose.TapCount;
            for (int i = 0; i < count; i++)
            {
                if (taps[i].Slot != slot)
                    continue;
                tap = taps[i];
                hot = true;
                break;
            }

            double lift = hot ? tap.Y : 0;
            double press = hot ? tap.Press : 0;
            double kh = h * (1 - press * 0.16);
            var fill = press > 0.28 ? Mint : Cap;
            dc.DrawRoundedRectangle(fill, null, new Rect(x, y + lift + (h - kh), w, kh), 4, 4);
            if (!hot || tap.Glyph == ' ' || tap.Glyph == '\0')
                continue;
            var glyph = GlyphOf(tap.Glyph);
            if (glyph.G == null)
                continue;
            double gx = x + w * 0.5 - glyph.W * 0.5;
            double gy = y + lift + (h - kh) * 0.5 - glyph.H * 0.5 + 1;
            dc.PushTransform(Move(gx, gy));
            dc.DrawGeometry(press > 0.28 ? Pupil : Cream, null, glyph.G);
            dc.Pop();
        }

        if (pose.Reach < 0.04)
            return;
        KeySpot(pose.ReachSlot, out double kx, out double ky, out double kw, out double khit);
        double tx = kx + kw * 0.5 + pose.MissX;
        double ty = ky + khit * 0.55 + pose.MissY;
        double sx = 112;
        double sy = 112;
        double px = sx + (tx - sx) * pose.Reach;
        double py = sy + (ty - sy) * pose.Reach - Math.Sin(pose.Reach * Math.PI) * 8;
        double wob = Math.Sin(pose.Time * 14) * 8 * (1.15 - pose.Reach);
        Stamp(dc, PawShape, coat.Foot, Line, px, py + wob * 0.15, wob, 0, 0, 1, 1.12);
    }

    static void KeySpot(int slot, out double x, out double y, out double w, out double h)
    {
        const double ox = 172;
        const double oy = 54;
        const double kw = 16;
        const double kh = 14;
        const double gap = 3.5;
        if (slot >= 11)
        {
            x = ox + 10;
            y = oy + 2 * (kh + gap);
            w = kw * 4 + gap * 3;
            h = kh;
            return;
        }

        int row = slot < 6 ? 0 : 1;
        int col = row == 0 ? slot : slot - 6;
        double indent = row == 0 ? 0 : 9;
        x = ox + indent + col * (kw + gap);
        y = oy + row * (kh + gap);
        w = kw;
        h = kh;
    }

    static void Wings(DrawingContext dc, double cx, double cy, PetPose pose, Coat coat)
    {
        double flap = Math.Sin(pose.Time * (2.4 + pose.Move * 7)) * (12 + pose.Move * 14 + pose.Happy * 6) * (1 - pose.Sleep * 0.85);
        WingSide(dc, cx - 10, cy - 2, -16 + flap, 1, coat);
        WingSide(dc, cx + 10, cy - 2, 16 - flap, -1, coat);
    }

    static void WingSide(DrawingContext dc, double x, double y, double deg, int flip, Coat coat)
    {
        dc.PushTransform(Move(x, y));
        dc.PushTransform(Spin(deg, 0, 0));
        if (flip < 0)
            dc.PushTransform(FlipX);
        FeatherAt(dc, FeatherSmallShape, coat.Inner, -22, 0.82);
        FeatherAt(dc, FeatherShape, coat.Accent, -2, 1);
        FeatherAt(dc, FeatherSmallShape, coat.Accent, 18, 0.9);
        dc.Pop();
        dc.Pop();
        if (flip < 0)
            dc.Pop();
    }

    static void FeatherAt(DrawingContext dc, StreamGeometry geo, System.Windows.Media.Brush fill, double deg, double scale)
    {
        dc.PushTransform(Spin(deg, 0, 0));
        if (Math.Abs(scale - 1) > 0.01)
            dc.PushTransform(Zoom(scale, scale, 0, 0));
        dc.DrawGeometry(fill, Line, geo);
        dc.DrawGeometry(null, VeinPen, VeinShape);
        if (Math.Abs(scale - 1) > 0.01)
            dc.Pop();
        dc.Pop();
    }

    static void Ear(DrawingContext dc, double x, double y, double deg, int flip, Coat coat, StreamGeometry outer, StreamGeometry inner)
    {
        Stamp(dc, outer, coat.Mid, Line, x, y, deg, 0, 0, flip, coat.Ear);
        Stamp(dc, inner, coat.Inner, null, x, y, deg, 0, 0, flip, coat.Ear);
    }

    static void Limb(DrawingContext dc, double x, double y, double deg, Coat coat)
    {
        Stamp(dc, ArmShape, coat.Mid, Line, x, y, deg);
    }

    static void Paw(DrawingContext dc, double x, double y, Coat coat)
    {
        Stamp(dc, PawShape, coat.Foot, Line, x, y);
        dc.PushTransform(Move(x, y));
        dc.DrawEllipse(coat.Belly, null, new Point(-2.3, 0.2), 1.25, 1);
        dc.DrawEllipse(coat.Belly, null, new Point(2.2, 0.5), 1.1, 0.9);
        dc.DrawEllipse(coat.Belly, null, new Point(0, 2.1), 1.35, 1);
        dc.Pop();
    }

    static void Teeth(DrawingContext dc, double cx, double cy, Coat coat)
    {
        if (coat.Fang > 1.4)
        {
            ToothAt(dc, FangSmallShape, cx - 2.4, cy + 1.2, 4.2, 6);
            ToothAt(dc, FangSmallShape, cx + 2.6, cy + 1.2, -6, 4.2);
            ToothAt(dc, FangBigShape, cx - 7.2, cy, 8, -8);
            ToothAt(dc, FangBigShape, cx + 7.4, cy, 8, 8);
            return;
        }

        var geo = coat.Fang < 0.9 ? FangSmallShape : FangMidShape;
        double shine = coat.Fang < 0.9 ? 4.2 : 6.2;
        ToothAt(dc, geo, cx - 5.2, cy, shine, -6);
        ToothAt(dc, geo, cx + 5.6, cy, shine, 6);
    }

    static void ToothAt(DrawingContext dc, StreamGeometry geo, double x, double y, double shine, double deg)
    {
        Stamp(dc, geo, Fang, Line, x, y, deg);
        dc.PushTransform(Move(x, y));
        dc.PushTransform(Spin(deg, 0, 0));
        dc.DrawLine(ShinePen, new Point(-0.35, 1.4), new Point(0.2, shine));
        dc.Pop();
        dc.Pop();
    }

    static void Zed(DrawingContext dc, double x, double y, double s)
    {
        dc.DrawLine(Smile, new Point(x, y), new Point(x + s, y));
        dc.DrawLine(Smile, new Point(x + s, y), new Point(x, y + s * 0.72));
        dc.DrawLine(Smile, new Point(x, y + s * 0.72), new Point(x + s, y + s * 0.72));
    }

    static void Eye(DrawingContext dc, Point at, double open, double lookX, double lookY, double happy, double scale, double dizzy, double startle, double time, double curious, int side, Coat coat)
    {
        double joy = (happy - 0.35) / 0.65;
        if (joy < 0)
            joy = 0;
        else if (joy > 1)
            joy = 1;
        if (dizzy > 0.45)
            joy = 0;

        dc.PushTransform(Move(at.X, at.Y));
        dc.PushTransform(Zoom(scale, scale, 0, 0));
        if (joy < 0.98)
        {
            dc.PushOpacity(1 - joy);
            if (open < 0.22)
            {
                dc.DrawGeometry(null, JoyEye, HappyEyeShape);
            }
            else
            {
                double half = 7.6 * open;
                dc.PushClip(Clip(new Rect(-12, -half, 24, half * 2)));
                dc.DrawGeometry(White, Line, EyeShape);
                var irisAt = new Point(lookX * 2.3, lookY * 1.4);
                dc.DrawEllipse(coat.Deep, null, irisAt, 3.2, 3.2);
                double pupilScale = (1 - startle * 0.45) * (dizzy > 0.45 ? 0 : 1);
                if (pupilScale > 0.05)
                {
                    var pupilAt = new Point(irisAt.X + lookX * 0.35, irisAt.Y + lookY * 0.25);
                    dc.DrawEllipse(Pupil, null, pupilAt, 1.7 * pupilScale, 1.9 * pupilScale);
                    dc.DrawEllipse(White, null, new Point(pupilAt.X - 0.7, pupilAt.Y - 0.85), 0.62, 0.62);
                    dc.DrawEllipse(White, null, new Point(pupilAt.X + 0.55, pupilAt.Y + 0.45), 0.32, 0.32);
                }

                if (dizzy > 0.35)
                {
                    double a = time * 9;
                    dc.DrawEllipse(coat.Accent, null, new Point(Math.Cos(a) * 2.2, Math.Sin(a) * 1.3), 1.15, 1.15);
                    dc.DrawEllipse(coat.Deep, null, new Point(Math.Cos(a + 2) * 2.2, Math.Sin(a + 2) * 1.3), 0.9, 0.9);
                }

                dc.Pop();
                dc.DrawGeometry(coat.Mid, null, LidShape);
            }

            dc.Pop();
        }

        if (joy > 0.02)
        {
            dc.PushOpacity(joy);
            dc.DrawGeometry(null, JoyEye, HappyEyeShape);
            dc.Pop();
        }

        double browY = -8.2 - curious * 1.6 + startle * 1.4;
        double browDeg = side * (startle * 16 - curious * 8);
        dc.Pop();
        dc.Pop();
        Stamp(dc, BrowShape, null, Smile, at.X, at.Y + browY * scale, browDeg, 0, 0, side);
    }

    static void Heart(DrawingContext dc, double x, double y, double s, double opacity)
    {
        if (opacity <= 0)
            return;
        dc.PushOpacity(opacity);
        Stamp(dc, HeartShape, HeartBrush, null, x, y + s * 0.15, 0, 0, 0, 1, s);
        dc.Pop();
    }

    const int Pool = 160;
    static int _bank = 1;
    static int _iMove;
    static int _iSpin;
    static int _iZoom;
    static int _iClip;
    static TranslateTransform[]? _move;
    static RotateTransform[]? _spin;
    static ScaleTransform[]? _zoom;
    static RectangleGeometry[]? _clips;
    static readonly ScaleTransform FlipX = FrozenFlip();

    static ScaleTransform FrozenFlip()
    {
        var flip = new ScaleTransform(-1, 1);
        flip.Freeze();
        return flip;
    }

    static void BeginFrame()
    {
        _move ??= New(Pool * 2, () => new TranslateTransform());
        _spin ??= New(Pool * 2, () => new RotateTransform());
        _zoom ??= New(Pool * 2, () => new ScaleTransform());
        _clips ??= New(4, () => new RectangleGeometry());
        _bank ^= 1;
        int at = _bank * Pool;
        _iMove = at;
        _iSpin = at;
        _iZoom = at;
        _iClip = _bank * 2;
    }

    static T[] New<T>(int count, Func<T> make)
    {
        var list = new T[count];
        for (int i = 0; i < count; i++)
            list[i] = make();
        return list;
    }

    static TranslateTransform Move(double x, double y)
    {
        int end = (_bank + 1) * Pool;
        var t = _move != null && _iMove < end ? _move[_iMove++] : new TranslateTransform();
        t.X = x;
        t.Y = y;
        return t;
    }

    static RotateTransform Spin(double deg, double ox, double oy)
    {
        int end = (_bank + 1) * Pool;
        var t = _spin != null && _iSpin < end ? _spin[_iSpin++] : new RotateTransform();
        t.Angle = deg;
        t.CenterX = ox;
        t.CenterY = oy;
        return t;
    }

    static ScaleTransform Zoom(double sx, double sy, double cx, double cy)
    {
        int end = (_bank + 1) * Pool;
        var t = _zoom != null && _iZoom < end ? _zoom[_iZoom++] : new ScaleTransform();
        t.ScaleX = sx;
        t.ScaleY = sy;
        t.CenterX = cx;
        t.CenterY = cy;
        return t;
    }

    static RectangleGeometry Clip(Rect rect)
    {
        int end = (_bank + 1) * 2;
        var clip = _clips != null && _iClip < end ? _clips[_iClip++] : new RectangleGeometry();
        clip.Rect = rect;
        return clip;
    }

    static void Stamp(DrawingContext dc, StreamGeometry geo, System.Windows.Media.Brush? fill, System.Windows.Media.Pen? pen, double x, double y, double deg = 0, double ox = 0, double oy = 0, int flip = 1, double scale = 1)
    {
        dc.PushTransform(Move(x, y));
        int n = 1;
        if (Math.Abs(deg) > 0.01)
        {
            dc.PushTransform(Spin(deg, ox, oy));
            n++;
        }

        if (flip < 0)
        {
            dc.PushTransform(FlipX);
            n++;
        }

        if (Math.Abs(scale - 1) > 0.001)
        {
            dc.PushTransform(Zoom(scale, scale, 0, 0));
            n++;
        }

        dc.DrawGeometry(fill, pen, geo);
        for (int i = 0; i < n; i++)
            dc.Pop();
    }

    static StreamGeometry Shape(Action<StreamGeometryContext> build)
    {
        var geo = new StreamGeometry();
        using (var g = geo.Open())
            build(g);
        geo.Freeze();
        return geo;
    }

    static void BodyOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(0, -28), true, true);
        g.BezierTo(new Point(16, -30), new Point(30, -16), new Point(33, 4), true, false);
        g.BezierTo(new Point(35, 18), new Point(24, 30), new Point(8, 31), true, false);
        g.BezierTo(new Point(-2, 33), new Point(-16, 30), new Point(-26, 20), true, false);
        g.BezierTo(new Point(-36, 10), new Point(-34, -8), new Point(-24, -22), true, false);
        g.BezierTo(new Point(-14, -30), new Point(-8, -27), new Point(0, -28), true, true);
    }

    static void BellyOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(0, -4), true, true);
        g.BezierTo(new Point(9, -6), new Point(15, 2), new Point(14, 12), true, false);
        g.BezierTo(new Point(12, 20), new Point(5, 23), new Point(0, 22), true, false);
        g.BezierTo(new Point(-7, 23), new Point(-14, 18), new Point(-14, 8), true, false);
        g.BezierTo(new Point(-15, 0), new Point(-8, -5), new Point(0, -4), true, true);
    }

    static void EarOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(-5.2, 2), true, true);
        g.BezierTo(new Point(-9, -8), new Point(-4.2, -20), new Point(0.2, -25), true, false);
        g.BezierTo(new Point(3.6, -19), new Point(7.2, -8), new Point(5, 2), true, false);
        g.BezierTo(new Point(2.2, 5), new Point(-2, 5), new Point(-5.2, 2), true, true);
    }

    static void EarInnerOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(-2.2, 0.6), true, true);
        g.BezierTo(new Point(-3.1, -7), new Point(-1.1, -15), new Point(0.3, -17.5), true, false);
        g.BezierTo(new Point(1.5, -13), new Point(2.6, -6), new Point(2, 0.8), true, false);
    }

    static void EarSoftOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(-6, 2), true, true);
        g.BezierTo(new Point(-8.5, -4), new Point(-5, -12), new Point(0, -14), true, false);
        g.BezierTo(new Point(5, -12), new Point(8.2, -4), new Point(6, 2.2), true, false);
        g.BezierTo(new Point(2.4, 6), new Point(-2.2, 6), new Point(-6, 2), true, true);
    }

    static void EarSoftInnerOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(-2.6, 1), true, true);
        g.BezierTo(new Point(-3.4, -3), new Point(-1.2, -7), new Point(0.2, -8.4), true, false);
        g.BezierTo(new Point(1.6, -6), new Point(2.8, -2), new Point(2.2, 1.2), true, false);
    }

    static void HornOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(-2.2, 2), true, true);
        g.BezierTo(new Point(-1.8, -6), new Point(-0.3, -13), new Point(0.8, -16), true, false);
        g.BezierTo(new Point(1.6, -8), new Point(2.5, -2), new Point(2.1, 2), true, false);
        g.QuadraticBezierTo(new Point(0, 0.4), new Point(-2.2, 2), true, true);
    }

    static void TuftOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(-1, 3), true, true);
        g.BezierTo(new Point(-3.2, -6), new Point(-1, -14), new Point(1.2, -18), true, false);
        g.BezierTo(new Point(0, -10), new Point(2, -3), new Point(1.4, 3), true, false);
        g.BeginFigure(new Point(2, 2), true, true);
        g.BezierTo(new Point(5, -5), new Point(7.2, -12), new Point(4.4, -16), true, false);
        g.BezierTo(new Point(6, -8), new Point(3, -1), new Point(2, 2), true, false);
    }

    static void FangOf(StreamGeometryContext g, double half, double tip)
    {
        g.BeginFigure(new Point(-half, 0), true, true);
        g.BezierTo(new Point(-half - 0.4, tip * 0.34), new Point(-half * 0.45, tip * 0.72), new Point(0, tip), true, false);
        g.BezierTo(new Point(half * 0.45, tip * 0.72), new Point(half + 0.4, tip * 0.34), new Point(half, 0), true, false);
        g.QuadraticBezierTo(new Point(0, -half * 0.45), new Point(-half, 0), true, true);
    }

    static void EyeOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(-8.2, 0.5), true, true);
        g.BezierTo(new Point(-6.4, -5.4), new Point(5.2, -6), new Point(8.4, -0.2), true, false);
        g.BezierTo(new Point(6, 4.6), new Point(-5.6, 5), new Point(-8.2, 0.5), true, true);
    }

    static void LidOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(-8.4, 0.15), true, true);
        g.BezierTo(new Point(-5, -5.6), new Point(5, -6.1), new Point(8.6, -0.15), true, false);
        g.BezierTo(new Point(4.2, -2.3), new Point(-4.4, -2.1), new Point(-8.4, 0.15), true, true);
    }

    static void BrowOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(-6.2, 0.4), false, false);
        g.BezierTo(new Point(-2, -2.2), new Point(2.2, -2.5), new Point(6.6, -0.2), true, false);
    }

    static void HappyEyeOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(-7, 1.2), false, false);
        g.QuadraticBezierTo(new Point(0, -5.2), new Point(7.2, 1.1), true, false);
    }

    static void SmileOf(StreamGeometryContext g, double width, double depth)
    {
        g.BeginFigure(new Point(-width, 0), false, false);
        g.QuadraticBezierTo(new Point(0, depth), new Point(width, -0.3), true, false);
    }

    static void PocketOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(-6.2, 0), true, true);
        g.BezierTo(new Point(-6.4, 3.2), new Point(-2.2, 5), new Point(0, 5.2), true, false);
        g.BezierTo(new Point(2.4, 5), new Point(6.4, 3.2), new Point(6.2, 0), true, false);
        g.QuadraticBezierTo(new Point(0, 1.1), new Point(-6.2, 0), true, true);
    }

    static void YawnOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(-4.4, 0), true, true);
        g.BezierTo(new Point(-5, 3.6), new Point(-2.2, 7.4), new Point(0, 7.8), true, false);
        g.BezierTo(new Point(2.4, 7.4), new Point(5.1, 3.6), new Point(4.6, 0), true, false);
        g.QuadraticBezierTo(new Point(0, 1.3), new Point(-4.4, 0), true, true);
    }

    static void TongueOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(-2.2, 0), true, true);
        g.BezierTo(new Point(-2.4, 2.2), new Point(-1, 3.4), new Point(0, 3.2), true, false);
        g.BezierTo(new Point(1.2, 3.4), new Point(2.5, 2.2), new Point(2.3, 0), true, false);
    }

    static void PawOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(-8, 1), true, true);
        g.BezierTo(new Point(-9, -3), new Point(-4, -5), new Point(0, -3.6), true, false);
        g.BezierTo(new Point(5, -5.2), new Point(9.2, -2), new Point(8, 2), true, false);
        g.BezierTo(new Point(5, 5.2), new Point(-5, 5), new Point(-8, 1), true, true);
    }

    static void ArmOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(-3.2, -2), true, true);
        g.BezierTo(new Point(-6.2, 2), new Point(-5.4, 8), new Point(-1.6, 11), true, false);
        g.BezierTo(new Point(1.4, 12), new Point(5.2, 7), new Point(4, 1), true, false);
        g.BezierTo(new Point(3, -2.4), new Point(0, -3.2), new Point(-3.2, -2), true, true);
    }

    static void TailBitOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(0, -2.4), true, true);
        g.BezierTo(new Point(-5, -5.2), new Point(-11, -3.4), new Point(-13.2, 0.6), true, false);
        g.BezierTo(new Point(-10, 4.4), new Point(-4.2, 3.6), new Point(0, 2.2), true, false);
        g.QuadraticBezierTo(new Point(1.1, 0), new Point(0, -2.4), true, true);
    }

    static GlyphMark GlyphOf(char ch)
    {
        for (int i = 0; i < _glyphCount; i++)
        {
            if (Glyphs[i].C == ch)
                return Glyphs[i];
        }

        try
        {
            var text = new FormattedText(
                ch.ToString(),
                System.Globalization.CultureInfo.CurrentUICulture,
                System.Windows.FlowDirection.LeftToRight,
                KeyFace,
                11,
                Cream,
                1);
            var geo = text.BuildGeometry(new Point(0, 0));
            geo.Freeze();
            var mark = new GlyphMark { C = ch, G = geo, W = text.Width, H = text.Height };
            if (_glyphCount < Glyphs.Length)
                Glyphs[_glyphCount++] = mark;
            else
            {
                Array.Copy(Glyphs, 1, Glyphs, 0, Glyphs.Length - 1);
                Glyphs[^1] = mark;
            }

            return mark;
        }
        catch
        {
            return default;
        }
    }

    static void FeatherOf(StreamGeometryContext g, double len)
    {
        g.BeginFigure(new Point(0, 0.4), true, true);
        g.BezierTo(new Point(-len * 0.35, -4.2), new Point(-len * 0.72, -5.2), new Point(-len, -0.3), true, false);
        g.BezierTo(new Point(-len * 0.7, 2.6), new Point(-len * 0.32, 3.4), new Point(0, 1.3), true, false);
    }

    static void VeinOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(-2, 0.5), false, false);
        g.BezierTo(new Point(-10, -1.2), new Point(-18, -1.4), new Point(-24, -0.2), true, false);
    }

    static void HeartOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(0, 0.32), true, true);
        g.BezierTo(new Point(-0.55, -0.05), new Point(-0.42, -0.48), new Point(0, -0.22), true, false);
        g.BezierTo(new Point(0.42, -0.48), new Point(0.55, -0.05), new Point(0, 0.32), true, true);
    }

    static void CheekOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(-3.2, 0), true, true);
        g.BezierTo(new Point(-5, -2.2), new Point(-1.4, -3), new Point(1, -1), true, false);
        g.BezierTo(new Point(2.6, 1), new Point(0.6, 2.8), new Point(-1.6, 2.2), true, false);
        g.BezierTo(new Point(-3.4, 1.6), new Point(-4, 0.6), new Point(-3.2, 0), true, true);
    }

    static void NoseOf(StreamGeometryContext g)
    {
        g.BeginFigure(new Point(0, 2.3), true, true);
        g.BezierTo(new Point(-2.5, 2.1), new Point(-2.7, 0.1), new Point(-1.3, -0.8), true, false);
        g.QuadraticBezierTo(new Point(0, -1.8), new Point(1.3, -0.8), true, false);
        g.BezierTo(new Point(2.7, 0.1), new Point(2.5, 2.1), new Point(0, 2.3), true, true);
    }

    static Coat Tooth() => new()
    {
        Body = Plush,
        Belly = Cream,
        Inner = Mint,
        Accent = Mint,
        Deep = MintDeep,
        Mid = Solid(Color.FromRgb(0x9A, 0x7E, 0xB4)),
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
        Mid = Solid(Color.FromRgb(0xE8, 0xA0, 0x80)),
        Foot = Solid(Color.FromRgb(0x6A, 0x40, 0x34)),
        Rx = 36,
        Ry = 30,
        Fang = 1.9,
        Ear = 0.92,
        RoundEar = true
    };

    static Coat Winged() => new()
    {
        Body = PlushOf(0xE8, 0xF4, 0xFF, 0x8E, 0xB4, 0xDC, 0x4E, 0x6E, 0x98),
        Belly = Solid(Color.FromRgb(0xF4, 0xF8, 0xFF)),
        Inner = Solid(Color.FromRgb(0xB6, 0xE8, 0xDC)),
        Accent = Mint,
        Deep = Solid(Color.FromRgb(0x3E, 0x7A, 0x6C)),
        Mid = Solid(Color.FromRgb(0x9E, 0xC0, 0xE4)),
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
        public System.Windows.Media.Brush Mid = null!;
        public System.Windows.Media.Brush Foot = null!;
        public double Rx = 34;
        public double Ry = 28;
        public double Fang = 1;
        public double Ear = 1;
        public bool Horns;
        public bool Wings;
        public bool RoundEar;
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
