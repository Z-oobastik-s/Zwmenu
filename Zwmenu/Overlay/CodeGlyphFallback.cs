using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace Zwmenu.Overlay;

/// <summary>Если в шрифте редактора нет знака, рисует его запасным шрифтом.</summary>
sealed class CodeGlyphFallback : DocumentColorizingTransformer
{
    static readonly string[] Faces =
    [
        "Segoe UI Symbol",
        "Segoe UI Emoji",
        "Segoe UI",
        "Arial"
    ];

    readonly GlyphTypeface? _primary;
    readonly List<(Typeface Face, GlyphTypeface Glyphs)> _fallback = [];

    public CodeGlyphFallback(FontFamily primary)
    {
        var face = new Typeface(primary, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        if (face.TryGetGlyphTypeface(out var glyphs))
            _primary = glyphs;

        foreach (string name in Faces)
        {
            var next = new Typeface(name);
            if (next.TryGetGlyphTypeface(out var glyphsNext))
                _fallback.Add((next, glyphsNext));
        }
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        if (line.Length == 0 || CurrentContext.Document == null)
            return;

        string text = CurrentContext.Document.GetText(line.Offset, line.Length);
        int i = 0;
        while (i < text.Length)
        {
            int cp = Read(text, i, out int len);
            if (NeedsFallback(cp))
            {
                Typeface? face = FaceFor(cp);
                if (face != null)
                {
                    int start = line.Offset + i;
                    ChangeLinePart(start, start + len, element => element.TextRunProperties.SetTypeface(face));
                }
            }

            i += len;
        }
    }

    bool NeedsFallback(int cp)
    {
        if (cp <= 0x7F)
            return false;
        if (_primary == null)
            return true;
        return !_primary.CharacterToGlyphMap.ContainsKey(cp);
    }

    Typeface? FaceFor(int cp)
    {
        foreach (var item in _fallback)
        {
            if (item.Glyphs.CharacterToGlyphMap.ContainsKey(cp))
                return item.Face;
        }

        return _fallback.Count > 0 ? _fallback[^1].Face : null;
    }

    static int Read(string text, int i, out int len)
    {
        if (char.IsSurrogatePair(text, i))
        {
            len = 2;
            return char.ConvertToUtf32(text, i);
        }

        len = 1;
        return text[i];
    }
}
