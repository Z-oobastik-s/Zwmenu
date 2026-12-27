using System.IO;
using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace Zwmenu.Overlay;

/// <summary>Рисует знаки, которые обычный шрифт редактора на части компьютеров оставляет пустыми.</summary>
sealed class CodeGlyphFallback : VisualLineElementGenerator
{
    readonly GlyphTypeface? _cascadia;
    readonly List<GlyphTypeface> _faces = [];

    public CodeGlyphFallback(FontFamily primary)
    {
        _cascadia = LoadCascadia(primary);
        AddFile(FontPath("NotoSansSymbols2-Regular.ttf"));
        AddFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zwmenu", "Fonts", "NotoSansSymbols2-Regular.ttf"));
        AddPack("pack://application:,,,/fonts/notosanssymbols2-regular.ttf");
        string fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        AddFile(Path.Combine(fonts, "seguisym.ttf"));
        AddFile(Path.Combine(fonts, "segoeui.ttf"));
        AddFile(Path.Combine(fonts, "seguiemj.ttf"));
        AddFile(Path.Combine(fonts, "arial.ttf"));
        if (_cascadia != null)
            _faces.Add(_cascadia);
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
            if (NeedsDraw(cp))
                return offset;
            offset += len;
        }

        return -1;
    }

    public override VisualLineElement ConstructElement(int offset)
    {
        var doc = CurrentContext.Document;
        int cp = Read(doc, offset, out int len);
        GlyphTypeface face = Pick(cp) ?? _faces[0];
        ushort glyph = face.CharacterToGlyphMap[cp];
        double em = CurrentContext.GlobalTextRunProperties.FontRenderingEmSize;
        double line = CurrentContext.TextView.DefaultLineHeight;
        Brush brush = CurrentContext.GlobalTextRunProperties.ForegroundBrush ?? Brushes.White;
        var mark = new GlyphMark(face, glyph, em, line, brush);
        return new InlineObjectElement(len, mark);
    }

    bool NeedsDraw(int cp)
    {
        if (cp <= 0x7F)
            return false;
        if (cp >= 0x0400 && cp <= 0x04FF && HasGlyph(_cascadia, cp))
            return false;
        return Pick(cp) != null;
    }

    GlyphTypeface? Pick(int cp)
    {
        foreach (var face in _faces)
        {
            if (HasGlyph(face, cp))
                return face;
        }

        return null;
    }

    static bool HasGlyph(GlyphTypeface? face, int cp)
    {
        if (face == null)
            return false;
        return face.CharacterToGlyphMap.TryGetValue(cp, out ushort glyph) && glyph != 0;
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

    static GlyphTypeface? LoadCascadia(FontFamily primary)
    {
        try
        {
            var face = new Typeface(primary, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            if (face.TryGetGlyphTypeface(out var glyphs))
            {
                string names = string.Join(" ", glyphs.FamilyNames.Values);
                if (names.IndexOf("Cascadia", StringComparison.OrdinalIgnoreCase) >= 0)
                    return glyphs;
            }
        }
        catch
        {
        }

        return TryFile(FontPath("CascadiaMono-Regular.ttf"));
    }

    void AddFile(string path)
    {
        var face = TryFile(path);
        if (face != null)
            _faces.Add(face);
    }

    void AddPack(string uri)
    {
        try
        {
            _faces.Add(new GlyphTypeface(new Uri(uri)));
        }
        catch
        {
        }
    }

    static GlyphTypeface? TryFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            return new GlyphTypeface(new Uri(path, UriKind.Absolute));
        }
        catch
        {
            return null;
        }
    }

    static string FontPath(string file) => Path.Combine(AppContext.BaseDirectory, "Fonts", file);

    sealed class GlyphMark : FrameworkElement
    {
        readonly GlyphTypeface _face;
        readonly ushort _glyph;
        readonly double _em;
        readonly double _line;
        readonly Brush _brush;
        readonly double _width;

        public GlyphMark(GlyphTypeface face, ushort glyph, double em, double line, Brush brush)
        {
            _face = face;
            _glyph = glyph;
            _em = em;
            _line = line > 1 ? line : em * 1.4;
            _brush = brush;
            double advance = 0.7;
            if (face.AdvanceWidths.ContainsKey(glyph))
                advance = face.AdvanceWidths[glyph];
            else if (face.AdvanceWidths.ContainsKey(_glyph))
                advance = face.AdvanceWidths[_glyph];
            _width = Math.Max(em * 0.55, advance * em + 1);
            Width = _width;
            Height = _line;
            SnapsToDevicePixels = true;
        }

        protected override System.Windows.Size MeasureOverride(System.Windows.Size availableSize) => new(_width, _line);

        protected override void OnRender(DrawingContext drawingContext)
        {
            double advance = _width;
            double baseline = Math.Min(_line - 1, _face.Baseline * _em);
            float dip = 1f;
            try
            {
                dip = (float)VisualTreeHelper.GetDpi(this).PixelsPerDip;
            }
            catch
            {
            }

            var run = new GlyphRun(
                _face,
                0,
                false,
                _em,
                dip,
                [_glyph],
                new Point(0, baseline),
                [advance],
                [new Point(0, 0)],
                null,
                null,
                null,
                null,
                null);
            drawingContext.DrawGlyphRun(_brush, run);
        }
    }
}
