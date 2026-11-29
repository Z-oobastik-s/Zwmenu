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
    readonly Bubble[] _bubbles = new Bubble[6];
    static readonly byte[] KeyState = new byte[256];
    static readonly char[] KeyBuf = new char[4];
    readonly DispatcherTimer _tick;
    readonly DispatcherTimer _watch;
    readonly System.Diagnostics.Stopwatch _clock = new();
    int _sparkCount;
    int _paceMs;
    bool _want = true;
    bool _chase;
    bool _roam = true;
    bool _roamOn;
    double _roamX;
    double _roamY;
    double _roamWait = 8;
    double _step;
    double _gait;
    double _bliss;
    double _moodWait = 5;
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
    int _bubbleCount;
    int _hand = -1;
    int _handSlot;
    int _lastVk;
    long _pokeMs;
    double _board;
    double _boardHold;
    double _mouseHold;
    double _press;
    double _sink;
    double _lx;
    double _ly;
    double _rx;
    double _ry;
    double _mouseX;
    double _mouseY;
    double _goalX;
    double _goalY;
    double _nudgeX;
    double _nudgeY;
    double _sitX;
    double _sitY;
    bool _desk;

    DeskPetWindow()
    {
        Width = BoxW;
        Height = BoxH;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = false;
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

    public static void SetRoam(bool on)
    {
        var pet = _live;
        if (pet == null)
            return;
        pet._roam = on;
        if (!on)
        {
            pet._roamOn = false;
            pet._roamWait = 8;
        }
        else if (!pet._roamOn)
            pet._roamWait = 4;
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
        _roam = saved.Roam;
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
            return;
        }

        if (!play && !IsVisible)
        {
            Show();
            Arm(PaceHot);
        }

        SinkBehindFront();
    }

    // Чужое окно накрывает зверька, как полку. На столе он снова сверху.
    void SinkBehindFront()
    {
        if (!IsVisible || _down || Topmost || IsMouseOver)
            return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
            return;
        IntPtr front = GetForegroundWindow();
        if (front == IntPtr.Zero || front == hwnd)
            return;
        GetWindowThreadProcessId(front, out uint pid);
        if (pid == (uint)Environment.ProcessId || BarClass(front) || DeskLayer.Popup(front))
            return;
        if (DeskClass(front))
        {
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            return;
        }

        SetWindowPos(hwnd, front, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    static bool DeskClass(IntPtr hwnd)
    {
        string cls = ClassOf(hwnd);
        return cls is "Progman" or "WorkerW";
    }

    static bool BarClass(IntPtr hwnd)
    {
        string cls = ClassOf(hwnd);
        return cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "NotifyIconOverflowWindow";
    }

    static string ClassOf(IntPtr hwnd)
    {
        var name = new System.Text.StringBuilder(64);
        if (GetClassName(hwnd, name, name.Capacity) == 0)
            return "";
        return name.ToString();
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
        if (_board > 0.04 || Math.Abs(_sitX) > 0.5 || Math.Abs(_sitY) > 0.5 || _bubbleCount > 0 || _press > 0.02 || _mouseHold > 0 || _dragged || _down || _sparkCount > 0 || _blinkLeft > 0
            || _roamOn || _step > 0.06 || _bliss > 0.04 || _gait > 0.08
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
        double cx = _x + (BodyOx() + BoxW * 0.52) * _toPx;
        double cy = _y + hPx * 0.58;
        double dx = cursor.X - cx;
        double dy = cursor.Y - cy;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        double nx = dist > 1 ? dx / dist : 0;
        double ny = dist > 1 ? dy / dist : 1;
        bool cursorKnown = _cursorX != 0 || _cursorY != 0;
        double cdx = cursorKnown ? cursor.X - _cursorX : 0;
        double cdy = cursorKnown ? cursor.Y - _cursorY : 0;
        double cursorSpeed = dt > 0 ? Math.Sqrt(cdx * cdx + cdy * cdy) / dt : 0;
        _nudgeX = cdx;
        _nudgeY = cdy;
        _cursorX = cursor.X;
        _cursorY = cursor.Y;

        bool moved = false;
        bool steering = false;
        double dirX = nx;
        double dirY = ny;
        if (_dragged)
        {
            double nextX = cursor.X - _grabX;
            double nextY = cursor.Y - _grabY;
            moved = nextX != _x || nextY != _y;
            _x = nextX;
            _y = nextY;
            _vx = 0;
            _vy = 0;
            _roamOn = false;
            NoteSpin(cursor.X, cursor.Y, dt);
        }
        else
        {
            if (_chase && dist > 58)
            {
                steering = true;
                bool run = dist > 230;
                double want = Math.Min(run ? 370 : 142, (dist - 58) * (run ? 2.15 : 1.28));
                Ease(ref _vx, nx * want, dt, run ? 5.6 : 3.5);
                Ease(ref _vy, ny * want, dt, run ? 5.6 : 3.5);
            }
            else if (_roam && _roamOn && _board < 0.1 && _sleep < 0.42)
            {
                double rdx = _roamX - _x;
                double rdy = _roamY - _y;
                double rd = Math.Sqrt(rdx * rdx + rdy * rdy);
                if (rd > 36)
                {
                    steering = true;
                    dirX = rdx / rd;
                    dirY = rdy / rd;
                    bool run = rd > 560;
                    double want = Math.Min(run ? 240 : 112, (rd - 24) * (run ? 0.9 : 0.72));
                    Ease(ref _vx, dirX * want, dt, run ? 4.4 : 2.7);
                    Ease(ref _vy, dirY * want, dt, run ? 4.4 : 2.7);
                }
                else
                {
                    _roamOn = false;
                    _roamWait = 12 + Random.Shared.NextDouble() * 16;
                    _squash = 0.62;
                    _bliss = Math.Max(_bliss, 0.85);
                    _kick = Math.Max(_kick, 0.45);
                }
            }
            else if (_roam && !_chase && _board < 0.08 && _sleep < 0.35 && !_down)
            {
                _roamWait -= dt;
                if (_roamWait <= 0)
                    BeginRoam();
            }

            if (!steering)
            {
                double brake = _chase && dist < 110 ? 8 : 3.4;
                Ease(ref _vx, 0, dt, brake);
                Ease(ref _vy, 0, dt, brake);
            }

            if (Math.Abs(_vx) > 0.35 || Math.Abs(_vy) > 0.35)
            {
                _x += _vx * dt;
                _y += _vy * dt;
                moved = true;
            }
        }

        if (moved)
            Clamp();

        double speed = Math.Sqrt(_vx * _vx + _vy * _vy);
        double gaitWant = speed < 26 ? 0 : speed < 168 ? 0.36 : 1;
        Ease(ref _gait, gaitWant, dt, 3.2);
        Ease(ref _step, speed < 14 ? 0 : 1, dt, speed < 14 ? 4.5 : 6.5);
        if (speed > 12)
            _run += dt * (2.4 + _gait * 5.4 + speed * 0.011);

        double wantFace = _face >= 0 ? 1 : -1;
        if (Math.Abs(_vx) > 14)
            wantFace = _vx > 0 ? 1 : -1;
        else if (_roamOn && Math.Abs(_roamX - _x) > 48)
            wantFace = _roamX > _x ? 1 : -1;
        else if (Math.Abs(dx) > 70)
            wantFace = dx > 0 ? 1 : -1;
        Ease(ref _face, wantFace, dt, 14);

        double eyeX = _x + (BodyOx() + 80) * _toPx;
        double eyeY = _y + 74 * _toPx;
        double lookX = Gaze(cursor.X - eyeX, 96);
        double lookY = Gaze(cursor.Y - eyeY, 58);
        if (_glance > 0 && speed < 24 && !_dragged && !_over)
        {
            _glance -= dt;
            lookX = Math.Clamp(lookX + _glanceSide * 0.55, -1, 1);
        }
        else if (!_chase && !_dragged && !_over && !_roamOn && speed < 16 && _calm > 2)
        {
            _glanceWait -= dt;
            if (_glanceWait <= 0)
            {
                _glance = 0.42;
                _glanceSide = Random.Shared.Next(2) == 0 ? -1 : 1;
                _glanceWait = 4.5 + Random.Shared.NextDouble() * 5;
            }
        }

        Ease(ref _lookX, lookX * (_face >= 0 ? 1 : -1), dt, 18);
        Ease(ref _lookY, _dragged ? 0.2 : lookY, dt, 18);
        double lean = _dragged ? 0 : Math.Clamp(-_vx / 460, -0.34, 0.34);
        Ease(ref _tilt, lean, dt, 5);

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

        bool busy = _dragged || _chase || _roamOn || _board > 0.12 || speed > 48 || _sleep > 0.4;
        if (!busy && _yawn < 0.08 && _bliss < 0.08)
        {
            _moodWait -= dt;
            if (_moodWait <= 0)
            {
                int roll = Random.Shared.Next(6);
                if (roll <= 1)
                {
                    _yawn = 1;
                    _yawnCd = 8;
                }
                else if (roll <= 4)
                    _bliss = 1;
                else
                {
                    _bliss = 0.55;
                    _kick = Math.Max(_kick, 0.7);
                }

                _moodWait = 7 + Random.Shared.NextDouble() * 8;
                _calm = Math.Min(_calm, 6);
            }
        }
        else if (busy)
            _moodWait = Math.Max(_moodWait, 3.5);

        _bliss = Math.Max(0, _bliss - dt * 0.4);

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
        pet.HitKey(vk, ch);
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

    void HitKey(int vk, char ch)
    {
        long now = Environment.TickCount64;
        if (vk == _lastVk && now - _pokeMs < 180)
            return;
        _lastVk = vk;
        _pokeMs = now;
        _boardHold = 2.8;
        if (_board < 0.22)
            _board = 0.22;
        int slot = PetDraw.SlotOf(vk);
        double bx = PetDraw.PetX + 80;
        double by = 108;
        if (slot >= 0)
        {
            PetDraw.KeyCenter(slot, out bx, out by);
            _handSlot = slot;
            _hand = bx < PetDraw.PetX + 80 ? 0 : 1;
            _press = 1;
        }

        if (ch != ' ')
            SpawnBubble(ch, bx, by - 16);
        _sleep = 0;
        _calm = 0;
        Arm(PaceHot);
    }

    void SpawnBubble(char ch, double x, double y)
    {
        if (ch == '\0')
            return;
        if (_bubbleCount >= _bubbles.Length)
        {
            for (int i = 1; i < _bubbles.Length; i++)
                _bubbles[i - 1] = _bubbles[i];
            _bubbleCount = _bubbles.Length - 1;
        }

        _bubbles[_bubbleCount++] = new Bubble { G = ch, X = x, Y = y, Life = 1 };
    }

    // Клавиатура под зверьком. Клавиша берётся из кода, поэтому я слева, а ю справа.
    // Лапа садится на саму букву, тело неуклюже подаётся за ней. Буква всплывает и тает.
    void StepBoard(double dt)
    {
        double nx = Math.Clamp(_nudgeX, -42, 42);
        double ny = Math.Clamp(_nudgeY, -30, 30);
        _nudgeX = 0;
        _nudgeY = 0;
        double travel = Math.Sqrt(nx * nx + ny * ny);
        if (travel > 5 && _sleep < 0.62 && !_dragged)
            _mouseHold = 1.7;
        if (_boardHold > 0)
            _boardHold -= dt;
        if (_mouseHold > 0)
            _mouseHold -= dt;

        bool want = _boardHold > 0 || _mouseHold > 0;
        if (want && _board < 0.22)
            _board = 0.22;
        Ease(ref _board, want ? 1 : 0, dt, want ? 10 : 2.8);
        if (_press > 0)
            _press = Math.Max(0, _press - dt * 1.25);

        _goalX = Math.Clamp(_goalX + nx * 0.08, -16, 16);
        _goalY = Math.Clamp(_goalY + ny * 0.06, -11, 11);
        Ease(ref _goalX, 0, dt, 1.15);
        Ease(ref _goalY, 0, dt, 1.15);

        if (want && !_desk)
        {
            PetDraw.PawSpot(-1, false, -1, 0, 0, 0, 0, out _lx, out _ly);
            PetDraw.PawSpot(1, false, -1, 0, 0, 0, 0, out _rx, out _ry);
            _mouseX = 0;
            _mouseY = 0;
            _sitX = 0;
            _sitY = 0;
            _desk = true;
        }

        if (!want && _board < 0.04)
            _desk = false;

        bool leftType = want && _hand == 0 && _press > 0.04 && _handSlot >= 0;
        bool rightType = want && _hand == 1 && _press > 0.04 && _handSlot >= 0;
        double tsx = 0;
        double tsy = 0;
        if (leftType || rightType)
            PetDraw.Lunge(leftType ? -1 : 1, _handSlot, out tsx, out tsy);
        Ease(ref _sitX, tsx, dt, leftType || rightType ? 12 : 7);
        Ease(ref _sitY, tsy, dt, leftType || rightType ? 12 : 7);

        double slap = Math.Max(0, _press - 0.5) * 7;
        PetDraw.PawSpot(-1, leftType, _handSlot, _goalX, _goalY, _sitX, _sitY, out double ltx, out double lty);
        PetDraw.PawSpot(1, rightType, _handSlot, 0, 0, _sitX, _sitY, out double rtx, out double rty);
        if (leftType)
            PetDraw.Slap(-1, slap, ref ltx, ref lty);
        if (rightType)
            PetDraw.Slap(1, slap, ref rtx, ref rty);
        _sink = (leftType || rightType) ? Math.Min(1, _press * 1.6) * 3.4 : 0;

        double rate = leftType || rightType ? 16 : 8;
        Ease(ref _lx, ltx, dt, rate);
        Ease(ref _ly, lty, dt, rate);
        Ease(ref _rx, rtx, dt, rate);
        Ease(ref _ry, rty, dt, rate);

        Ease(ref _mouseX, _goalX * 0.55, dt, 8);
        Ease(ref _mouseY, _goalY * 0.4, dt, 8);

        int keep = 0;
        for (int i = 0; i < _bubbleCount; i++)
        {
            var bubble = _bubbles[i];
            bubble.Life -= dt / 0.86;
            bubble.Y -= 32 * dt;
            if (bubble.Life <= 0)
                continue;
            _bubbles[keep++] = bubble;
        }

        _bubbleCount = keep;
    }

    void FitBoard()
    {
        bool open = _board > 0.02;
        double w = open ? PetDraw.DeckW : BoxW;
        double h = open ? PetDraw.OpenH : BoxH;
        if (Math.Abs(Width - w) < 0.5 && Math.Abs(Height - h) < 0.5)
            return;
        double oldPet = Width > BoxW + 8 ? PetDraw.PetX : 0;
        double newPet = open ? PetDraw.PetX : 0;
        double shift = (oldPet - newPet) * _toPx;
        _x += shift;
        if (_down)
            _grabX -= shift;
        Width = w;
        Height = h;
        _placedX = double.NaN;
        Clamp();
        Place();
    }

    double BodyOx() => _board > 0.02 ? PetDraw.PetX : 0;

    static double Gaze(double delta, double reach)
    {
        double u = delta / reach;
        if (u > 1.35)
            u = 1.35;
        else if (u < -1.35)
            u = -1.35;
        double a = Math.Abs(u);
        double s = a > 1 ? 1 : a * (0.58 + 0.42 * a);
        return Math.CopySign(s, u);
    }

    void BeginRoam()
    {
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)_x, (int)_y));
        var area = screen.WorkingArea;
        double wPx = BoxW * _toPx;
        double hPx = BoxH * _toPx;
        double minX = area.Left + 16;
        double maxX = Math.Max(minX, area.Right - wPx - 16);
        double minY = area.Top + 16;
        double maxY = Math.Max(minY, area.Bottom - hPx - 24);
        for (int i = 0; i < 6; i++)
        {
            double x = minX + Random.Shared.NextDouble() * (maxX - minX);
            double y = minY + Random.Shared.NextDouble() * (maxY - minY);
            double ddx = x - _x;
            double ddy = y - _y;
            if (i == 5 || ddx * ddx + ddy * ddy > 200 * 200)
            {
                _roamX = x;
                _roamY = y;
                _roamOn = true;
                return;
            }
        }
    }

    void NoteSpin(double x, double y, double dt)
    {
        double ang = Math.Atan2(y - (_y + BoxH * _toPx * 0.5), x - (_x + (BodyOx() + BoxW * 0.5) * _toPx));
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
        if (Width > BoxW + 8)
            x += PetDraw.PetX;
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
                spark.X += (spark.X < (Width > BoxW + 8 ? PetDraw.PetX : 0) + 80 ? -1 : 1) * dt * 8;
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
        _pose.Happy = Math.Max(_happy, _bliss * 0.96);
        _pose.Step = _step;
        _pose.Gait = _gait;
        double rest = 1 - _sleep * 0.82;
        _pose.Wag = Math.Sin(_time * (3.4 + speed * 0.008)) * (0.78 + _happy * 0.28 + _pose.Move * 0.4 + _curious * 0.12) * rest;
        _pose.Board = _board;
        _pose.Lx = _lx;
        _pose.Ly = _ly;
        _pose.Rx = _rx;
        _pose.Ry = _ry;
        _pose.MouseX = _mouseX;
        _pose.MouseY = _mouseY;
        _pose.SitX = _sitX;
        _pose.SitY = _sitY;
        _pose.Hand = _hand;
        _pose.DownSlot = _handSlot;
        _pose.Press = _press;
        _pose.Sink = _sink;
        _pose.Bubbles = _bubbles;
        _pose.BubbleCount = _bubbleCount;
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
        spark = unchecked(spark + Q(_sitX) * 3 + Q(_sitY) * 5);
        int time = 0;
        if (_shake > 0.04 || _dizzy > 0.04 || _sleep > 0.4 || _kind == 2 || _startle > 0.05 || _board > 0.04)
            time = (int)(_time * 8);
        int bub = _bubbleCount;
        for (int i = 0; i < _bubbleCount; i++)
            bub = unchecked(bub * 23 + _bubbles[i].G + Q(_bubbles[i].Y) + Q(_bubbles[i].Life));
        return HashCode.Combine(
            Q(_pose.Breath), Q(_pose.Blink), Q(_pose.LookX), Q(_pose.LookY),
            Q(_pose.Face), Q(_pose.Lift), Q(_pose.Kick),
            HashCode.Combine(
                Q(_pose.Wag), Q(_pose.Board), Q(_lx), Q(_ly), Q(_rx), Q(_ry), Q(_mouseX),
                HashCode.Combine(
                    Q(_mouseY), Q(_sink), Q(_pose.Happy), Q(_pose.Sleep), Q(_pose.Curious), Q(_pose.Startle), Q(_pose.Yawn),
                    HashCode.Combine(Q(_pose.Dizzy), Q(_pose.Shake), Q(_pose.Move), Q(_pose.Run), _kind, spark, time, bub))));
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
            if (_chase)
                _roamOn = false;
            _kick = 1;
            _sleep = 0;
            _calm = 0;
            _yawn = 0;
            if (_chase)
            {
                var cursor = System.Windows.Forms.Cursor.Position;
                double hPx = BoxH * _toPx;
                double dx = cursor.X - (_x + (BodyOx() + BoxW * 0.52) * _toPx);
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
        bool open = _board > 0.02;
        double wPx = (open ? PetDraw.DeckW : BoxW) * _toPx;
        double hPx = (open ? PetDraw.OpenH : BoxH) * _toPx;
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
        double petLeft = Width > BoxW + 8 ? PetDraw.PetX : 0;
        double dx = (lx - (petLeft + BoxW * 0.50)) / 72;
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

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int count);

    const uint SwpNoMove = 0x0002;
    const uint SwpNoSize = 0x0001;
    const uint SwpNoActivate = 0x0010;
}

struct Spark
{
    public double X;
    public double Y;
    public double Age;
    public int Kind;
}

struct Bubble
{
    public char G;
    public double X;
    public double Y;
    public double Life;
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
    public double Step;
    public double Gait;
    public double Happy;
    public double Wag;
    public double Board;
    public double Lx;
    public double Ly;
    public double Rx;
    public double Ry;
    public double MouseX;
    public double MouseY;
    public double SitX;
    public double SitY;
    public int Hand;
    public int DownSlot;
    public double Press;
    public double Sink;
    public Bubble[] Bubbles = Array.Empty<Bubble>();
    public int BubbleCount;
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
    static readonly SolidColorBrush Deck = Solid(Color.FromRgb(0x34, 0x2C, 0x2A));
    static readonly SolidColorBrush Cap = Solid(Color.FromRgb(0xF7, 0xF2, 0xE8));
    static readonly SolidColorBrush CapSide = Solid(Color.FromRgb(0xD4, 0xCB, 0xBC));
    static readonly SolidColorBrush CapDown = Solid(Color.FromRgb(0xE3, 0xDB, 0xCC));
    static readonly SolidColorBrush MouseBody = Solid(Color.FromRgb(0xE6, 0xEA, 0xF2));
    static readonly SolidColorBrush MouseShade = Solid(Color.FromRgb(0x8E, 0x96, 0xA8));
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
        double petOx = w > 168 ? PetX : 0;
        double cx = petOx + 80;
        double cy = 146 * 0.56;
        double born = pose.Born < 0.02 ? 0.02 : pose.Born > 1.08 ? 1.08 : pose.Born;
        double squash = pose.Squash;
        double bounce = Math.Sin(pose.Run * 2);
        double hop = bounce * bounce * pose.Step * (4.5 + pose.Gait * 6);
        double plant = Math.Max(0, Math.Cos(pose.Run * 2)) * pose.Step;
        double sway = Math.Sin(pose.Run) * pose.Step * 2.6;
        double sx = born * (1 + pose.Move * 0.04 + squash * 0.14 + pose.Startle * 0.06 + plant * 0.045);
        double sy = born * (1 - pose.Move * 0.02 - squash * 0.16 + pose.Breath * 0.025 - pose.Startle * 0.04 + pose.Yawn * 0.035 - plant * 0.04);
        double rise = pose.Lift * 14 + pose.Kick * 12 + hop + pose.Curious * 3 + pose.Startle * 8;
        double wobble = Math.Sin(pose.Time * (pose.Shake > 0.05 ? 38 : 14)) * (pose.Shake * 0.22 + pose.Dizzy * 0.18);

        dc.PushOpacity(1 - pose.Lift * 0.65);
        dc.DrawEllipse(Shadow, null, new Point(cx + sway * 0.25 + pose.SitX, 146 * 0.90 + pose.SitY * 0.35), 26 * (1 - pose.Lift * 0.35) * (1 - hop * 0.012), 6.4 * (1 - hop * 0.028));
        dc.Pop();

        if (pose.Board > 0.02)
        {
            dc.PushOpacity(pose.Board > 1 ? 1 : pose.Board);
            DrawKeys(dc, pose);
            dc.Pop();
        }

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
        dc.PushTransform(Move(pose.SitX, pose.SitY));
        dc.PushTransform(Move(sway, -rise));
        dc.PushTransform(Spin((pose.Tilt + wobble) * 180 / Math.PI, cx, cy));
        dc.PushTransform(Zoom(sx * face, sy, cx, cy));

        if (coat.Wings)
            Wings(dc, cx, cy, pose, coat);

        Tail(dc, cx, cy, pose.Wag, pose.Time, coat);

        double perk = pose.Curious * 12 - pose.Startle * 14 - pose.Yawn * 18 - pose.LookY * 14 + pose.Happy * 6;
        var ear = coat.RoundEar ? EarSoftShape : EarShape;
        var earIn = coat.RoundEar ? EarSoftInnerShape : EarInnerShape;
        Ear(dc, cx - 20, cy - 16, -28 + perk + Math.Sin(pose.Time * 1.6) * 3, 1, coat, ear, earIn);
        Ear(dc, cx + 20, cy - 16, 26 - perk + Math.Sin(pose.Time * 1.4 + 1) * 3, -1, coat, ear, earIn);

        Stamp(dc, BodyShape, coat.Body, Line, cx, cy + 4);
        Stamp(dc, BellyShape, coat.Belly, null, cx + 1, cy + 12);

        double tuck = pose.Board > 1 ? 1 : pose.Board < 0 ? 0 : pose.Board;
        if (tuck < 0.98)
        {
            if (tuck > 0.02)
                dc.PushOpacity(1 - tuck);
            double arm = pose.Lift * 10 + pose.Happy * 6 + pose.Startle * 8 + pose.Curious * 2;
            double swing = Math.Sin(pose.Run) * (12 + pose.Gait * 8) * pose.Step;
            Limb(dc, cx - 32, cy + 8 - arm, -16 - swing - arm * 0.35, coat);
            Limb(dc, cx + 32, cy + 8 - arm, 16 + swing + arm * 0.35, coat);

            double stride = Math.Sin(pose.Run) * (5 + pose.Gait * 3.5) * pose.Step;
            double liftL = Math.Max(0, -Math.Cos(pose.Run)) * (4.2 + pose.Gait * 2.8) * pose.Step;
            double liftR = Math.Max(0, Math.Cos(pose.Run)) * (4.2 + pose.Gait * 2.8) * pose.Step;
            if (pose.Lift > 0.2)
            {
                double hang = pose.Lift * (6 + Math.Sin(pose.Time * 9) * 2.2);
                liftL = hang;
                liftR = hang * 0.8;
                stride = 0;
            }

            Paw(dc, cx - 16 + stride, cy + 32 - liftL, coat);
            Paw(dc, cx + 16 - stride, cy + 32 - liftR, coat);
            if (tuck > 0.02)
                dc.Pop();
        }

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
        double eyeScale = (1 + pose.Curious * 0.1 + pose.Startle * 0.22 + Math.Max(0, -pose.LookY) * 0.08) * (1 - pose.Dizzy * 0.12);
        double gx = pose.LookX * 1.7;
        double gy = pose.LookY * 4.2;
        Eye(dc, new Point(cx - 12 + gx, cy - 2 + gy), open, pose.LookX, pose.LookY, pose.Happy, eyeScale, pose.Dizzy, pose.Startle, pose.Time, pose.Curious, -1, coat);
        Eye(dc, new Point(cx + 13 + gx, cy - 3 + gy), open, pose.LookX, pose.LookY, pose.Happy, eyeScale * 0.94, pose.Dizzy, pose.Startle, pose.Time + 0.4, pose.Curious, 1, coat);

        if (pose.Happy > 0.15 || pose.Curious > 0.4)
        {
            dc.PushOpacity(Math.Max(pose.Happy, pose.Curious * 0.45));
            Stamp(dc, CheekShape, Blush, null, cx - 22, cy + 6 + gy * 0.35);
            Stamp(dc, CheekShape, Blush, null, cx + 22, cy + 6 + gy * 0.35, 0, 0, 0, -1);
            dc.Pop();
        }

        Stamp(dc, NoseShape, coat.Deep, Line, cx + 0.5 + gx * 0.35, cy + 6 + gy * 0.45);

        if (pose.Yawn > 0.18)
        {
            dc.PushOpacity(Math.Min(1, pose.Yawn));
            Stamp(dc, YawnShape, Mouth, Line, cx + 1, cy + 12);
            Stamp(dc, TongueShape, Tongue, null, cx + 1, cy + 15);
            dc.Pop();
        }
        else
        {
            double drop = pose.Startle * 2 + gy * 0.35 + pose.Happy * 1.4;
            var smile = coat.Fang > 1.4 || pose.Happy > 0.45 ? SmileWideShape : SmileShape;
            Stamp(dc, smile, null, Smile, cx + 1 + gx * 0.2, cy + 11 + drop, 0, 0, 0, 1, 1 + pose.Happy * 0.16);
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
        dc.Pop();

        if (pose.Board > 0.02)
        {
            dc.PushOpacity(pose.Board > 1 ? 1 : pose.Board);
            Paws(dc, pose, coat);
            dc.Pop();
        }

        for (int i = 0; i < sparkCount; i++)
        {
            if (sparks[i].Kind != 0)
                continue;
            Heart(dc, sparks[i].X, sparks[i].Y, 7, 1 - sparks[i].Age);
        }
    }

    public const double PetX = 48;
    public const double DeckW = 236;
    public const double OpenH = 190;
    const double Key = 12;
    const double Gap = 2.2;
    const double KeysX = 46;
    const double KeysY = 108;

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

    static double RowW => 12 * Key + 11 * Gap;

    public static int SlotOf(int vk)
    {
        if (vk == 0x20)
            return 45;
        if (vk is >= 0x30 and <= 0x39)
            return vk == 0x30 ? 9 : vk - 0x31;
        if (vk is >= 0x60 and <= 0x69)
            return vk == 0x60 ? 9 : vk - 0x61;
        if (vk == 0xBD)
            return 10;
        if (vk == 0xBB)
            return 11;
        if (vk is >= 0x41 and <= 0x5A)
        {
            int q = "QWERTYUIOP".IndexOf((char)vk);
            if (q >= 0)
                return 12 + q;
            int a = "ASDFGHJKL".IndexOf((char)vk);
            if (a >= 0)
                return 24 + a;
            int z = "ZXCVBNM".IndexOf((char)vk);
            if (z >= 0)
                return 35 + z;
        }

        if (vk == 0xDB)
            return 22;
        if (vk == 0xDD)
            return 23;
        if (vk == 0xBA)
            return 33;
        if (vk == 0xDE)
            return 34;
        if (vk == 0xBC)
            return 42;
        if (vk == 0xBE)
            return 43;
        if (vk == 0xBF)
            return 44;
        return -1;
    }

    public static void KeyCenter(int slot, out double x, out double y)
    {
        KeySpot(slot, out double kx, out double ky, out double kw, out double kh);
        x = kx + kw * 0.5;
        y = ky + kh * 0.62;
    }

    public static void MouseHome(out double x, out double y)
    {
        x = KeysX - 22;
        y = KeysY + (Key + Gap) * 2.05;
    }

    public static void Lunge(int side, int slot, out double sitX, out double sitY)
    {
        Anchor(side, 0, 0, out double ax, out double ay);
        KeyCenter(slot, out double kx, out double ky);
        ky -= 1;
        double dx = kx - ax;
        double dy = ky - ay;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        const double reach = 20;
        if (dist <= reach)
        {
            sitX = 0;
            sitY = 0;
            return;
        }

        double pull = (dist - reach) / dist;
        sitX = dx * pull;
        sitY = dy * pull;
        if (sitX > 46)
            sitX = 46;
        else if (sitX < -46)
            sitX = -46;
        if (sitY > 28)
            sitY = 28;
        else if (sitY < -8)
            sitY = -8;
    }

    public static void Slap(int side, double extra, ref double px, ref double py)
    {
        if (extra <= 0)
            return;
        Anchor(side, 0, 0, out double ax, out double ay);
        double dx = px - ax;
        double dy = py - ay;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < 1)
            return;
        px += dx / dist * extra;
        py += dy / dist * extra;
    }

    public static void PawSpot(int side, bool hit, int slot, double nudgeX, double nudgeY, double sitX, double sitY, out double px, out double py)
    {
        if (hit && slot >= 0)
        {
            KeyCenter(slot, out px, out py);
            py -= 1;
            return;
        }

        Anchor(side, sitX, sitY, out double ax, out double ay);
        double tx = ax + side * 7;
        double ty = ay + 15;
        if (side < 0)
        {
            tx += Math.Clamp(nudgeX, -10, 10) * 0.6;
            ty += Math.Clamp(nudgeY, -8, 8) * 0.35;
        }

        double dx = tx - ax;
        double dy = ty - ay;
        if (dy < 10)
            dy = 10;
        if (side < 0 && dx > -4)
            dx = -4;
        if (side > 0 && dx < 4)
            dx = 4;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        const double len = 16;
        if (dist > len)
        {
            dx *= len / dist;
            dy *= len / dist;
        }

        px = ax + dx;
        py = ay + dy;
    }

    static void Anchor(int side, double sitX, double sitY, out double x, out double y)
    {
        x = PetX + 80 + side * 18 + sitX;
        y = 146 * 0.56 + 30 + sitY;
    }

    static void DrawKeys(DrawingContext dc, PetPose pose)
    {
        double rowW = RowW;
        double caseX = KeysX - 36;
        double caseY = KeysY - 9;
        double caseW = rowW + 46;
        double caseH = 5 * (Key + Gap) + 8;
        dc.DrawEllipse(Shadow, null, new Point(caseX + caseW * 0.5, caseY + caseH - 2), caseW * 0.42, 6);
        dc.DrawRoundedRectangle(Deck, Line, new Rect(caseX, caseY, caseW, caseH), 12, 12);
        ToyMouse(dc, pose);
        for (int slot = 0; slot <= 45; slot++)
        {
            KeySpot(slot, out double x, out double y, out double kw, out double kh);
            double sink = slot == pose.DownSlot && pose.Press > 0.04 ? pose.Sink : 0;
            dc.DrawRoundedRectangle(CapSide, null, new Rect(x, y + 2.2, kw, kh), 3.6, 3.6);
            var fill = sink > 1.2 ? CapDown : Cap;
            dc.DrawRoundedRectangle(fill, null, new Rect(x, y + sink * 0.85, kw, kh - 1.3), 3.6, 3.6);
        }
    }

    static void Paws(DrawingContext dc, PetPose pose, Coat coat)
    {
        if (pose.Hand == 0)
        {
            SitPaw(dc, 1, pose.Rx, pose.Ry, pose.SitX, pose.SitY, coat);
            SitPaw(dc, -1, pose.Lx, pose.Ly, pose.SitX, pose.SitY, coat);
        }
        else
        {
            SitPaw(dc, -1, pose.Lx, pose.Ly, pose.SitX, pose.SitY, coat);
            SitPaw(dc, 1, pose.Rx, pose.Ry, pose.SitX, pose.SitY, coat);
        }

        var bubbles = pose.Bubbles;
        int count = pose.BubbleCount;
        for (int i = 0; i < count; i++)
        {
            var bubble = bubbles[i];
            var glyph = GlyphOf(bubble.G);
            if (glyph.G == null)
                continue;
            double fade = bubble.Life < 0.28 ? bubble.Life / 0.28 : 1;
            if (bubble.Life > 0.9)
                fade = (1 - bubble.Life) / 0.1;
            dc.PushOpacity(fade);
            double bw = glyph.W + 14;
            double bh = glyph.H + 8;
            dc.DrawRoundedRectangle(White, Line, new Rect(bubble.X - bw * 0.5, bubble.Y - bh * 0.5, bw, bh), 7, 7);
            dc.PushTransform(Move(bubble.X - glyph.W * 0.5, bubble.Y - glyph.H * 0.5));
            dc.DrawGeometry(Pupil, null, glyph.G);
            dc.Pop();
            dc.Pop();
        }
    }

    static void ToyMouse(DrawingContext dc, PetPose pose)
    {
        MouseHome(out double hx, out double hy);
        double mx = hx + pose.MouseX;
        double my = hy + pose.MouseY;
        dc.PushTransform(Move(mx, my));
        dc.PushTransform(Spin(pose.MouseX * 1.6, 0, 0));
        dc.DrawEllipse(MouseShade, null, new Point(1.4, 3), 9.2, 12.4);
        dc.DrawEllipse(MouseBody, Line, new Point(0, 0), 8.4, 11.4);
        dc.DrawLine(Line, new Point(0, -11.2), new Point(0, -1.2));
        dc.DrawRoundedRectangle(Deck, null, new Rect(-1.5, -7.4, 3, 5.2), 1.3, 1.3);
        dc.DrawEllipse(White, null, new Point(-2.2, -6.2), 0.7, 0.7);
        dc.Pop();
        dc.Pop();
    }

    static void SitPaw(DrawingContext dc, int side, double px, double py, double sitX, double sitY, Coat coat)
    {
        Anchor(side, sitX, sitY, out double ax, out double ay);
        double dx = px - ax;
        double dy = py - ay;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < 1)
            dist = 1;
        if (dist <= 26)
        {
            double scale = dist / 12.0;
            if (scale > 1.85)
                scale = 1.85;
            else if (scale < 0.85)
                scale = 0.85;
            double deg = Math.Atan2(dx, dy) * 180 / Math.PI;
            dc.PushTransform(Move(ax, ay));
            dc.PushTransform(Spin(deg, 0, 0));
            dc.PushTransform(Zoom(scale, scale, 0, 0));
            dc.DrawGeometry(coat.Mid, Line, ArmShape);
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }
        else
        {
            int n = (int)Math.Min(5, Math.Ceiling(dist / 11));
            if (n < 2)
                n = 2;
            for (int i = 0; i <= n; i++)
            {
                double t = i / (double)n;
                dc.DrawEllipse(coat.Mid, null, new Point(ax + dx * t, ay + dy * t), 6.4, 6);
            }
        }

        Paw(dc, px, py, coat);
    }

    static void KeySpot(int slot, out double x, out double y, out double w, out double h)
    {
        w = Key;
        h = Key * 0.92;
        if (slot >= 45)
        {
            w = Key * 5.6;
            x = KeysX + (RowW - w) * 0.5;
            y = KeysY + 4 * (Key + Gap);
            return;
        }

        int row;
        int col;
        int cols;
        if (slot < 12)
        {
            row = 0;
            col = slot;
            cols = 12;
        }
        else if (slot < 24)
        {
            row = 1;
            col = slot - 12;
            cols = 12;
        }
        else if (slot < 35)
        {
            row = 2;
            col = slot - 24;
            cols = 11;
        }
        else
        {
            row = 3;
            col = slot - 35;
            cols = 10;
        }

        double used = cols * Key + (cols - 1) * Gap;
        double indent = (RowW - used) * 0.5;
        x = KeysX + indent + col * (Key + Gap);
        y = KeysY + row * (Key + Gap);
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
                double ix = lookX * 2.15;
                double iy = lookY * 1.35;
                double roomX = 4.1;
                double roomY = Math.Max(0.45, 1.55 * open);
                double nx = ix / roomX;
                double ny = iy / roomY;
                double fit = nx * nx + ny * ny;
                if (fit > 1)
                {
                    double n = Math.Sqrt(fit);
                    ix /= n;
                    iy /= n;
                }

                dc.PushClip(EyeClip(8.0, Math.Max(0.85, 5.0 * open)));
                dc.DrawGeometry(White, Line, EyeShape);
                var irisAt = new Point(ix, iy);
                dc.DrawEllipse(coat.Deep, null, irisAt, 2.85, 2.85);
                double pupilScale = (1 - startle * 0.45) * (dizzy > 0.45 ? 0 : 1);
                if (pupilScale > 0.05)
                {
                    var pupilAt = new Point(irisAt.X + lookX * 0.35, irisAt.Y + lookY * 0.25);
                    dc.DrawEllipse(Pupil, null, pupilAt, 1.45 * pupilScale, 1.55 * pupilScale);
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

        double browY = -8.2 - curious * 1.6 + startle * 1.4 + lookY * 3.4;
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
    static int _iEye;
    static TranslateTransform[]? _move;
    static RotateTransform[]? _spin;
    static ScaleTransform[]? _zoom;
    static RectangleGeometry[]? _clips;
    static EllipseGeometry[]? _eyes;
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
        _eyes ??= New(4, () => new EllipseGeometry());
        _bank ^= 1;
        int at = _bank * Pool;
        _iMove = at;
        _iSpin = at;
        _iZoom = at;
        _iClip = _bank * 2;
        _iEye = _bank * 2;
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

    static EllipseGeometry EyeClip(double rx, double ry)
    {
        int end = (_bank + 1) * 2;
        var clip = _eyes != null && _iEye < end ? _eyes[_iEye++] : new EllipseGeometry();
        clip.Center = new Point(0, -0.15);
        clip.RadiusX = rx;
        clip.RadiusY = ry;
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
                13,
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
