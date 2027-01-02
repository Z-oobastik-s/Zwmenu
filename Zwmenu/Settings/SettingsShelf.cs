using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Zwmenu.Overlay;
using Zwmenu.Services;

namespace Zwmenu.Settings;

public partial class SettingsWindow
{
    private DispatcherTimer? _shelfTimer;

    private void FillShelf()
    {
        var prefs = ShelfFiles.CurrentLook();
        ShelfHideGameBox.IsChecked = prefs.HideInGame;
        ShelfAboveBox.IsChecked = prefs.Above;
        DrawShelfPreview();
    }

    private void OnShelfClick(object sender, RoutedEventArgs e)
    {
        if (_suspend)
            return;
        QueueShelf();
    }

    private void OnShelfReset(object sender, RoutedEventArgs e)
    {
        ShelfFiles.ResetLook();
        _suspend = true;
        FillShelf();
        _suspend = false;
        ShelfWindow.ApplyLook();
    }

    private void QueueShelf()
    {
        if (_shelfTimer == null)
        {
            _shelfTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _shelfTimer.Tick += CommitShelf;
        }

        _shelfTimer.Stop();
        _shelfTimer.Start();
    }

    private void CommitShelf(object? sender, EventArgs e)
    {
        _shelfTimer?.Stop();
        if (_suspend)
            return;
        ShelfFiles.EditLook(prefs =>
        {
            prefs.HideInGame = ShelfHideGameBox.IsChecked == true;
            prefs.Above = ShelfAboveBox.IsChecked == true;
        });
        ShelfWindow.ApplyLook();
    }

    private void DrawShelfPreview()
    {
        ShelfPreview.Children.Clear();
        var ring = FreezeBrush(Color.FromArgb(0xCC, 0xF0, 0xE0, 0xC8));
        var ink = FreezeBrush(Color.FromArgb(0xC8, 0x12, 0x0E, 0x0C));
        var fig = new PathFigure { StartPoint = new Point(28, 28), IsClosed = false };
        fig.Segments.Add(new QuadraticBezierSegment(new Point(36, 60), new Point(28, 92), true));
        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        geo.Freeze();
        var vine = new System.Windows.Shapes.Path
        {
            Data = geo,
            Stroke = ring,
            StrokeThickness = 1.6
        };
        ShelfPreview.Children.Add(vine);
        PlacePreviewOrb(18, 18, 20, ink, ring);
        PlacePreviewOrb(18, 78, 20, ink, ring);
        for (int i = 0; i < 5; i++)
        {
            double t = i / 4.0;
            double x = 62 + i * 32;
            double y = 132 + 10 * (1 - 4 * (t - 0.5) * (t - 0.5));
            PlacePreviewOrb(x, y, 22, ink, ring);
        }
    }

    private void PlacePreviewOrb(double x, double y, double size, System.Windows.Media.Brush ink, System.Windows.Media.Brush ring)
    {
        var orb = new Ellipse
        {
            Width = size,
            Height = size,
            Fill = ink,
            Stroke = ring,
            StrokeThickness = 1.2
        };
        Canvas.SetLeft(orb, x);
        Canvas.SetTop(orb, y);
        ShelfPreview.Children.Add(orb);
    }

    private static SolidColorBrush FreezeBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
