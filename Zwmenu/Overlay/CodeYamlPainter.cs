using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using Zwmenu.Services;

namespace Zwmenu.Overlay;

/// <summary>Красит YAML по ролям: комментарий, ключ, знак, значение.</summary>
sealed class CodeYamlPainter : DocumentColorizingTransformer
{
    public string Lang { get; set; } = "";
    int _stamp = -1;
    CodeLook? _look;
    readonly Dictionary<string, Brush> _brushes = new(StringComparer.OrdinalIgnoreCase);

    protected override void ColorizeLine(DocumentLine line)
    {
        if (!string.Equals(Lang, "yaml", StringComparison.OrdinalIgnoreCase))
            return;
        var doc = CurrentContext.Document;
        string text = doc.GetText(line);
        var look = Look();
        foreach (var part in CodeYamlPaint.Parts(text))
        {
            if (part.Len <= 0)
                continue;
            var paint = look.Role(part.Role);
            var brush = Brush(part.Role, paint, look.BackAngle);
            int start = line.Offset + part.At;
            int end = start + part.Len;
            ChangeLinePart(start, end, element =>
            {
                element.TextRunProperties.SetForegroundBrush(brush);
                var face = element.TextRunProperties.Typeface;
                element.TextRunProperties.SetTypeface(new Typeface(
                    face.FontFamily,
                    paint.Italic ? FontStyles.Italic : FontStyles.Normal,
                    paint.Bold ? FontWeights.Bold : FontWeights.Normal,
                    face.Stretch));
            });
        }
    }

    CodeLook Look()
    {
        if (_look != null && _stamp == CodeLookStore.Stamp)
            return _look;
        _stamp = CodeLookStore.Stamp;
        _look = CodeLookStore.For("yaml");
        _brushes.Clear();
        return _look;
    }

    Brush Brush(string role, CodePaint paint, double angle)
    {
        if (_brushes.TryGetValue(role, out var hit))
            return hit;
        var brush = CodeLookStore.BrushOf(paint, angle);
        _brushes[role] = brush;
        return brush;
    }
}
