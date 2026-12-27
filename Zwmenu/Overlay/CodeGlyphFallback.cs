using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace Zwmenu.Overlay;

/// <summary>Если в шрифте редактора нет знака, рисует его запасным шрифтом.</summary>
sealed class CodeGlyphFallback : VisualLineElementGenerator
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

        TryAddFileFace();

        foreach (string name in Faces)
        {
            var next = new Typeface(name);
            if (next.TryGetGlyphTypeface(out var glyphsNext))
                _fallback.Add((next, glyphsNext));
        }
    }

    void TryAddFileFace()
    {
        foreach (string folder in new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Fonts"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zwmenu", "Fonts")
        })
        {
            string path = Path.Combine(folder, "NotoSansSymbols2-Regular.ttf");
            if (!File.Exists(path))
                continue;
            try
            {
                var glyphs = new GlyphTypeface(new Uri(path, UriKind.Absolute));
                var face = new Typeface(new FontFamily(new Uri(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, UriKind.Absolute), "./#Noto Sans Symbols 2"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                _fallback.Add((face, glyphs));
                return;
            }
            catch
            {
            }
        }

        try
        {
            var glyphs = new GlyphTypeface(new Uri("pack://application:,,,/fonts/notosanssymbols2-regular.ttf"));
            var face = new Typeface(new FontFamily(new Uri("pack://application:,,,/"), "./fonts/#Noto Sans Symbols 2"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            _fallback.Add((face, glyphs));
        }
        catch
        {
        }
    }

    public override int GetFirstInterestedOffset(int startOffset)
    {
        var doc = CurrentContext.Document;
        if (doc == null)
            return -1;

        int end = CurrentContext.VisualLine.LastDocumentLine.EndOffset;
        int offset = startOffset;
        while (offset < end)
        {
            int cp = Read(doc, offset, out int len);
            if (NeedsFallback(cp) && FaceFor(cp) != null)
                return offset;
            offset += len;
        }

        return -1;
    }

    public override VisualLineElement ConstructElement(int offset)
    {
        var doc = CurrentContext.Document;
        int cp = Read(doc, offset, out int len);
        Typeface face = FaceFor(cp) ?? _fallback[0].Face;
        int end = offset + len;
        int limit = CurrentContext.VisualLine.LastDocumentLine.EndOffset;
        while (end < limit)
        {
            int next = Read(doc, end, out int nextLen);
            Typeface? nextFace = FaceFor(next);
            if (!NeedsFallback(next) || nextFace == null || nextFace.FontFamily.Source != face.FontFamily.Source)
                break;
            end += nextLen;
        }

        return new FaceText(CurrentContext.VisualLine, end - offset, face);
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

        return null;
    }

    static int Read(TextDocument doc, int offset, out int len)
    {
        char c = doc.GetCharAt(offset);
        if (char.IsHighSurrogate(c) && offset + 1 < doc.TextLength)
        {
            char low = doc.GetCharAt(offset + 1);
            if (char.IsLowSurrogate(low))
            {
                len = 2;
                return char.ConvertToUtf32(c, low);
            }
        }

        len = 1;
        return c;
    }

    sealed class FaceText : VisualLineText
    {
        readonly Typeface _face;

        public FaceText(VisualLine parent, int length, Typeface face)
            : base(parent, length)
        {
            _face = face;
        }

        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
        {
            TextRunProperties.SetTypeface(_face);
            return base.CreateTextRun(startVisualColumn, context);
        }
    }
}
