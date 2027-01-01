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

    protected override void ColorizeLine(DocumentLine line)
    {
        if (!string.Equals(Lang, "yaml", StringComparison.OrdinalIgnoreCase))
            return;
        var doc = CurrentContext.Document;
        string text = doc.GetText(line);
        var look = CodeLookStore.For("yaml");
        foreach (var part in CodeYamlPaint.Parts(text))
        {
            if (part.Len <= 0)
                continue;
            var paint = look.Role(part.Role);
            var brush = CodeLookStore.BrushOf(paint, look.BackAngle);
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
}
