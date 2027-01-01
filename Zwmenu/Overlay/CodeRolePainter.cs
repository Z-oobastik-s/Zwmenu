using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;
using Zwmenu.Services;

namespace Zwmenu.Overlay;

/// <summary>Накладывает цвета и градиенты ролей поверх обычной подсветки.</summary>
sealed class CodeRolePainter : DocumentColorizingTransformer
{
    public string Lang { get; set; } = "";
    public IHighlightingDefinition? Def { get; set; }

    protected override void ColorizeLine(DocumentLine line)
    {
        if (Def == null || string.IsNullOrWhiteSpace(Lang))
            return;
        if (string.Equals(Lang, "yaml", StringComparison.OrdinalIgnoreCase))
            return;
        var look = CodeLookStore.For(Lang);
        var doc = CurrentContext.Document;
        using var hi = new DocumentHighlighter(doc, Def);
        var result = hi.HighlightLine(line.LineNumber);
        foreach (var section in result.Sections)
        {
            string? name = section.Color?.Name;
            if (name == null || !look.Roles.ContainsKey(name))
                continue;
            var paint = look.Role(name);
            var brush = CodeLookStore.BrushOf(paint, look.BackAngle);
            ChangeLinePart(section.Offset, section.Offset + section.Length, element =>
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
