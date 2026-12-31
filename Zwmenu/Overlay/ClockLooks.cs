using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Zwmenu.Services;
using Path = System.Windows.Shapes.Path;
using Size = System.Windows.Size;

namespace Zwmenu.Overlay;

/// <summary>Пять силуэтов часов. Меняется форма, а не только цвет рамки.</summary>
static class ClockLooks
{
    public const int Plate = 0;
    public const int Cut = 1;
    public const int Capsule = 2;
    public const int Orbit = 3;
    public const int Shard = 4;

    public static readonly string[] Names = ["Плита", "Срез", "Капсула", "Орбита", "Скол"];

    public static int Clamp(int style) => Math.Clamp(style, Plate, Shard);

    public static UIElement Wrap(int style, UIElement content, double factor, byte alpha)
    {
        style = Clamp(style);
        return style switch
        {
            Cut => ShapeFace(content, factor, alpha, ShapeKind.Cut),
            Capsule => CapsuleFace(content, factor, alpha),
            Orbit => OrbitFace(content, factor, alpha),
            Shard => ShapeFace(content, factor, alpha, ShapeKind.Shard),
            _ => PlateFace(content, factor, alpha)
        };
    }

    enum ShapeKind { Cut, Shard }

    static UIElement PlateFace(UIElement content, double factor, byte alpha)
    {
        return new Border
        {
            Background = Fill(alpha),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Math.Max(4, 14 * factor)),
            Padding = Pad(factor, 14, 7, 14, 9),
            Child = content,
            SnapsToDevicePixels = true
        };
    }

    static UIElement CapsuleFace(UIElement content, double factor, byte alpha)
    {
        return new Border
        {
            Background = Fill(alpha),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.AccentText),
            BorderThickness = new Thickness(Math.Max(1, 1.4 * factor)),
            CornerRadius = new CornerRadius(Math.Max(10, 40 * factor)),
            Padding = Pad(factor, 20, 8, 20, 10),
            Child = content,
            SnapsToDevicePixels = true
        };
    }

    static UIElement OrbitFace(UIElement content, double factor, byte alpha)
    {
        var box = new Border
        {
            Padding = new Thickness(Math.Max(6, 22 * factor), Math.Max(6, 18 * factor), Math.Max(6, 22 * factor), Math.Max(6, 18 * factor)),
            Child = content,
            Background = Brushes.Transparent,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var ring = new Ellipse
        {
            Fill = Fill(alpha),
            Stroke = TemplateTheme.Brush(TemplateTheme.AccentText),
            StrokeThickness = Math.Max(1.1, 2.2 * factor)
        };
        var inner = new Ellipse
        {
            Margin = new Thickness(Math.Max(3, 8 * factor)),
            Stroke = TemplateTheme.Brush(Color.FromArgb(0x66, TemplateTheme.AccentText.R, TemplateTheme.AccentText.G, TemplateTheme.AccentText.B)),
            StrokeThickness = 1,
            Fill = Brushes.Transparent
        };
        var host = new Grid();
        host.Children.Add(ring);
        host.Children.Add(inner);
        host.Children.Add(box);
        void Fit()
        {
            box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double side = Math.Max(box.DesiredSize.Width, box.DesiredSize.Height) + Math.Max(4, 12 * factor);
            side = Math.Max(side, Math.Max(36, 72 * factor));
            if (Math.Abs(host.Width - side) < 0.5 && Math.Abs(host.Height - side) < 0.5)
                return;
            host.Width = side;
            host.Height = side;
        }
        host.Loaded += (_, _) => Fit();
        box.SizeChanged += (_, _) => Fit();
        Fit();
        return host;
    }

    static UIElement ShapeFace(UIElement content, double factor, byte alpha, ShapeKind kind)
    {
        double cut = Math.Max(4, (kind == ShapeKind.Shard ? 20 : 16) * factor);
        var path = new Path
        {
            Fill = Fill(alpha),
            Stroke = TemplateTheme.Brush(TemplateTheme.AccentText),
            StrokeThickness = Math.Max(1.1, 1.8 * factor),
            Stretch = Stretch.None,
            SnapsToDevicePixels = true
        };
        Path? shadow = null;
        var box = new Border
        {
            Padding = Pad(factor, kind == ShapeKind.Shard ? 24 : 16, 12, kind == ShapeKind.Shard ? 24 : 16, 12),
            Child = content,
            Background = Brushes.Transparent
        };
        var host = new Grid();
        if (kind == ShapeKind.Shard)
        {
            shadow = new Path
            {
                Fill = TemplateTheme.Brush(Color.FromArgb((byte)Math.Max(36, alpha / 3), TemplateTheme.Accent.R, TemplateTheme.Accent.G, TemplateTheme.Accent.B)),
                Stretch = Stretch.None,
                Margin = new Thickness(Math.Max(2, 5 * factor), Math.Max(2, 5 * factor), 0, 0)
            };
            host.Children.Add(shadow);
        }
        host.Children.Add(path);
        host.Children.Add(box);
        void Fit()
        {
            box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double w = Math.Max(box.DesiredSize.Width, Math.Max(28, 56 * factor));
            double h = Math.Max(box.DesiredSize.Height, Math.Max(20, 40 * factor));
            double extra = kind == ShapeKind.Shard ? Math.Max(2, 6 * factor) : 0;
            double hostW = w + extra;
            double hostH = h + extra;
            if (Math.Abs(host.Width - hostW) < 0.5 && Math.Abs(host.Height - hostH) < 0.5)
            {
                path.Data = kind == ShapeKind.Shard ? ShardGeom(w, h, cut) : CutGeom(w, h, cut);
                if (shadow != null)
                    shadow.Data = ShardGeom(w, h, cut);
                return;
            }
            host.Width = hostW;
            host.Height = hostH;
            path.Data = kind == ShapeKind.Shard ? ShardGeom(w, h, cut) : CutGeom(w, h, cut);
            if (shadow != null)
                shadow.Data = ShardGeom(w, h, cut);
        }
        host.Loaded += (_, _) => Fit();
        box.SizeChanged += (_, _) => Fit();
        Fit();
        return host;
    }

    static Geometry CutGeom(double w, double h, double cut)
    {
        cut = Math.Min(cut, Math.Min(w, h) / 3);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(cut, 0), true, true);
            ctx.LineTo(new Point(w - cut, 0), true, false);
            ctx.LineTo(new Point(w, cut), true, false);
            ctx.LineTo(new Point(w, h - cut), true, false);
            ctx.LineTo(new Point(w - cut, h), true, false);
            ctx.LineTo(new Point(cut, h), true, false);
            ctx.LineTo(new Point(0, h - cut), true, false);
            ctx.LineTo(new Point(0, cut), true, false);
        }
        geo.Freeze();
        return geo;
    }

    static Geometry ShardGeom(double w, double h, double skew)
    {
        skew = Math.Min(skew, w / 3);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(skew, 0), true, true);
            ctx.LineTo(new Point(w, 0), true, false);
            ctx.LineTo(new Point(w - skew, h), true, false);
            ctx.LineTo(new Point(0, h), true, false);
        }
        geo.Freeze();
        return geo;
    }

    static Thickness Pad(double factor, double l, double t, double r, double b) =>
        new(Math.Max(3, l * factor), Math.Max(2, t * factor), Math.Max(3, r * factor), Math.Max(2, b * factor));

    static SolidColorBrush Fill(byte alpha)
    {
        var fill = TemplateTheme.BgPanel;
        return TemplateTheme.Brush(Color.FromArgb(alpha, fill.R, fill.G, fill.B));
    }
}
