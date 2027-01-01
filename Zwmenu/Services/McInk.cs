using System.Globalization;
using System.Text;

namespace Zwmenu.Services;

public readonly record struct McInkRun(int At, int Len, byte R, byte G, byte B);

public readonly record struct McInkPiece(string Text, byte R, byte G, byte B, bool Painted);

/// <summary>Цвета Minecraft: параграф, амперсанд, hex и MiniMessage.</summary>
public static class McInk
{
    static readonly Dictionary<string, (byte R, byte G, byte B)> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["black"] = (0x00, 0x00, 0x00),
        ["dark_blue"] = (0x00, 0x00, 0xAA),
        ["dark_green"] = (0x00, 0xAA, 0x00),
        ["dark_aqua"] = (0x00, 0xAA, 0xAA),
        ["dark_red"] = (0xAA, 0x00, 0x00),
        ["dark_purple"] = (0xAA, 0x00, 0xAA),
        ["gold"] = (0xFF, 0xAA, 0x00),
        ["gray"] = (0xAA, 0xAA, 0xAA),
        ["grey"] = (0xAA, 0xAA, 0xAA),
        ["dark_gray"] = (0x55, 0x55, 0x55),
        ["dark_grey"] = (0x55, 0x55, 0x55),
        ["blue"] = (0x55, 0x55, 0xFF),
        ["green"] = (0x55, 0xFF, 0x55),
        ["aqua"] = (0x55, 0xFF, 0xFF),
        ["red"] = (0xFF, 0x55, 0x55),
        ["light_purple"] = (0xFF, 0x55, 0xFF),
        ["yellow"] = (0xFF, 0xFF, 0x55),
        ["white"] = (0xFF, 0xFF, 0xFF)
    };

    static readonly Dictionary<char, (byte R, byte G, byte B)> Legacy = new()
    {
        ['0'] = (0x00, 0x00, 0x00),
        ['1'] = (0x00, 0x00, 0xAA),
        ['2'] = (0x00, 0xAA, 0x00),
        ['3'] = (0x00, 0xAA, 0xAA),
        ['4'] = (0xAA, 0x00, 0x00),
        ['5'] = (0xAA, 0x00, 0xAA),
        ['6'] = (0xFF, 0xAA, 0x00),
        ['7'] = (0xAA, 0xAA, 0xAA),
        ['8'] = (0x55, 0x55, 0x55),
        ['9'] = (0x55, 0x55, 0xFF),
        ['a'] = (0x55, 0xFF, 0x55),
        ['b'] = (0x55, 0xFF, 0xFF),
        ['c'] = (0xFF, 0x55, 0x55),
        ['d'] = (0xFF, 0x55, 0xFF),
        ['e'] = (0xFF, 0xFF, 0x55),
        ['f'] = (0xFF, 0xFF, 0xFF)
    };

    public static bool LooksPainted(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        return text.Contains('§')
            || text.Contains("&#", StringComparison.Ordinal)
            || text.Contains("<gradient", StringComparison.OrdinalIgnoreCase)
            || text.Contains("<#", StringComparison.Ordinal)
            || text.Contains("<color", StringComparison.OrdinalIgnoreCase)
            || text.Contains("<rainbow", StringComparison.OrdinalIgnoreCase)
            || HasAmpCode(text)
            || HasNamedTag(text);
    }

    public static IReadOnlyList<McInkRun> Paint(string text)
    {
        text ??= "";
        var runs = new List<McInkRun>();
        int i = 0;
        while (i < text.Length)
        {
            int start = i;
            while (i < text.Length && text[i] != '\n' && text[i] != '\r')
                i++;
            string line = text[start..i];
            if (LooksPainted(line))
            {
                var pieces = new List<McInkPiece>();
                var local = new List<McInkRun>();
                Walk(line, pieces, local);
                foreach (var run in local)
                    runs.Add(new McInkRun(run.At + start, run.Len, run.R, run.G, run.B));
            }

            if (i < text.Length && text[i] == '\r')
                i++;
            if (i < text.Length && text[i] == '\n')
                i++;
        }

        return runs;
    }

    public static IReadOnlyList<McInkPiece> Preview(string text)
    {
        var pieces = new List<McInkPiece>();
        Walk(text ?? "", pieces, null);
        return pieces;
    }

    /// <summary>Оставляет только цветные сообщения, без ключей YAML и лишних строк.</summary>
    public static string VisibleMessages(string? sample)
    {
        string text = sample ?? "";
        var found = new List<string>();
        TakeQuoted(text, '"', found);
        TakeQuoted(text, '\'', found);
        if (found.Count > 0)
            return string.Join("\n", found);

        foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            int colon = line.IndexOf(':');
            string value = colon >= 0 ? line[(colon + 1)..].Trim() : line;
            if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
                value = value[1..^1];
            if (LooksPainted(value))
                found.Add(value);
        }

        if (found.Count > 0)
            return string.Join("\n", found);
        return LooksPainted(text) ? text : "";
    }

    public static IReadOnlyList<McInkPiece> PreviewMessages(string? sample)
    {
        string messages = VisibleMessages(sample);
        if (messages.Length == 0)
            return [];
        var pieces = new List<McInkPiece>();
        string[] lines = messages.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0)
                pieces.Add(new McInkPiece("\n", 0, 0, 0, false));
            foreach (var piece in Preview(lines[i]))
                pieces.Add(piece);
        }
        return Coalesce(pieces);
    }

    static List<McInkPiece> Coalesce(List<McInkPiece> pieces)
    {
        var packed = new List<McInkPiece>();
        foreach (var piece in pieces)
        {
            if (packed.Count > 0)
            {
                var last = packed[^1];
                if (last.Painted == piece.Painted && last.R == piece.R && last.G == piece.G && last.B == piece.B && piece.Text != "\n" && last.Text != "\n")
                {
                    packed[^1] = last with { Text = last.Text + piece.Text };
                    continue;
                }
            }
            packed.Add(piece);
        }
        return packed;
    }

    static void TakeQuoted(string text, char quote, List<string> found)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != quote)
                continue;
            int start = i + 1;
            int end = start;
            while (end < text.Length && text[end] != quote)
            {
                if (text[end] == '\\' && end + 1 < text.Length)
                    end++;
                end++;
            }
            if (end >= text.Length)
                break;
            string inner = text[start..end];
            if (LooksPainted(inner))
                found.Add(inner);
            i = end;
        }
    }

    public static void SelfCheck()
    {
        var hex = Paint("&#e19382Текст");
        if (hex.Count == 0 || hex[0].R != 0xE1 || hex[0].G != 0x93 || hex[0].B != 0x82)
            throw new InvalidOperationException("цвет hex");
        var amp = Preview("&cКрасный&r обычный");
        if (amp.Count < 2 || amp[0].Text != "Красный" || !amp[0].Painted || amp[1].Painted)
            throw new InvalidOperationException("цвет амперсанд");
        var grad = Preview("<gradient:#e19382:#e6db76>Текст</gradient>");
        if (grad.Count == 0 || string.Concat(grad.Select(p => p.Text)) != "Текст")
            throw new InvalidOperationException("градиент текст");
        if (grad[0].R == grad[^1].R && grad[0].G == grad[^1].G && grad.Count > 1)
            throw new InvalidOperationException("градиент цвет");
        var multi = Preview("<gradient:#e19382:#e6db76:#20ccf2:#f3982d>Hi</gradient>");
        if (string.Concat(multi.Select(p => p.Text)) != "Hi" || multi.Any(p => !p.Painted))
            throw new InvalidOperationException("градиент несколько");
        var section = Paint("§x§6§f§5§f§5§9Привет");
        if (section.Count == 0 || section[0].R != 0x6F || section[0].G != 0x5F || section[0].B != 0x59)
            throw new InvalidOperationException("цвет параграф");
        if (!LooksPainted("motd=§aHi") || LooksPainted("обычный текст"))
            throw new InvalidOperationException("цвет признак");
        string only = VisibleMessages("open-success: \"<#ff5555>Меню открыто</#ff5555>\"\n# ключ не нужен\nplain: menu\n");
        if (only != "<#ff5555>Меню открыто</#ff5555>")
            throw new InvalidOperationException("цвет только сообщение");
        var shown = PreviewMessages("not-enough-money: \"<#ff5555>Мало</#ff5555>\"\n");
        if (shown.Count == 0 || string.Concat(shown.Select(p => p.Text)) != "Мало")
            throw new InvalidOperationException("цвет превью без ключа");
        var later = Paint("plain: menu\nmsg: \"<#ff5555>Нет</#ff5555>\"\n");
        if (later.Count == 0 || later[0].At < 12 || later[0].R != 0xFF)
            throw new InvalidOperationException("цвет строка ниже");
        var motd = Paint("motd=§x§e§1§9§3§8§2Привет &#e6db76мир <gradient:#e19382:#e6db76:#20ccf2:#f3982d>Сервер</gradient>");
        if (motd.Count < 3)
            throw new InvalidOperationException("цвет motd");
        if (!motd.Any(r => r.R == 0xE1 && r.G == 0x93 && r.B == 0x82))
            throw new InvalidOperationException("цвет motd hex");
    }

    static void Walk(string text, List<McInkPiece> pieces, List<McInkRun>? runs)
    {
        var stack = new Stack<PaintState>();
        var state = PaintState.Plain();
        var buf = new StringBuilder();
        int bufAt = 0;
        int i = 0;
        while (i < text.Length)
        {
            if (TryLegacy(text, i, out int used, out PaintState next, out bool reset, out bool keep))
            {
                Flush(text, buf, bufAt, state, pieces, runs);
                if (state.Gradient)
                    PaintGradient(pieces, runs, state);
                if (reset)
                {
                    stack.Clear();
                    state = PaintState.Plain();
                }
                else if (!keep)
                    state = next;
                i += used;
                continue;
            }

            if (text[i] == '<' && TryTag(text, i, out used, out string tag))
            {
                Flush(text, buf, bufAt, state, pieces, runs);
                bool closingGrad = tag.StartsWith('/') && state.Gradient;
                var finished = state;
                ApplyTag(tag, stack, ref state);
                if (closingGrad)
                    PaintGradient(pieces, runs, finished);
                i += used;
                continue;
            }

            if (buf.Length == 0)
                bufAt = i;
            buf.Append(text[i]);
            i++;
        }
        Flush(text, buf, bufAt, state, pieces, runs);
        if (state.Gradient && state.Grad.Count > 0)
            PaintGradient(pieces, runs, state);
    }

    static void Flush(string text, StringBuilder buf, int at, PaintState state, List<McInkPiece> pieces, List<McInkRun>? runs)
    {
        if (buf.Length == 0)
            return;
        string chunk = buf.ToString();
        buf.Clear();
        if (state.Gradient)
        {
            state.Grad.Add((at, chunk));
            return;
        }
        pieces.Add(new McInkPiece(chunk, state.R, state.G, state.B, state.Painted));
        if (runs != null && state.Painted)
            AddRuns(text, at, chunk, state.R, state.G, state.B, runs);
    }

    static void PaintGradient(List<McInkPiece> pieces, List<McInkRun>? runs, PaintState state)
    {
        var chars = new List<(int At, char Ch)>();
        foreach (var part in state.Grad)
        {
            for (int i = 0; i < part.Text.Length; i++)
                chars.Add((part.At + i, part.Text[i]));
        }
        state.Grad.Clear();
        if (chars.Count == 0 || state.Stops.Count == 0)
            return;
        for (int i = 0; i < chars.Count; i++)
        {
            var color = Mix(state.Stops, chars.Count == 1 ? 0 : (double)i / (chars.Count - 1));
            pieces.Add(new McInkPiece(chars[i].Ch.ToString(), color.R, color.G, color.B, true));
            runs?.Add(new McInkRun(chars[i].At, 1, color.R, color.G, color.B));
        }
    }

    static void AddRuns(string text, int at, string chunk, byte r, byte g, byte b, List<McInkRun> runs)
    {
        int i = 0;
        while (i < chunk.Length)
        {
            int start = i;
            while (i < chunk.Length && chunk[i] == text[at + i])
                i++;
            runs.Add(new McInkRun(at + start, i - start, r, g, b));
        }
    }

    static bool TryLegacy(string text, int i, out int used, out PaintState next, out bool reset, out bool keep)
    {
        used = 0;
        next = PaintState.Plain();
        reset = false;
        keep = false;
        char mark = text[i];
        if (mark is not ('§' or '&'))
            return false;

        if (i + 13 < text.Length && (text[i + 1] is 'x' or 'X') && HexPair(text, i, mark, out var hex))
        {
            used = 14;
            next = PaintState.Solid(hex.R, hex.G, hex.B);
            return true;
        }

        if (mark == '&' && i + 7 < text.Length && text[i + 1] == '#' && TryHex(text, i + 2, out hex))
        {
            used = 8;
            next = PaintState.Solid(hex.R, hex.G, hex.B);
            return true;
        }

        if (i + 1 >= text.Length)
            return false;
        char code = char.ToLowerInvariant(text[i + 1]);
        if (code == 'r')
        {
            used = 2;
            reset = true;
            return true;
        }
        if (code is 'k' or 'l' or 'm' or 'n' or 'o')
        {
            used = 2;
            keep = true;
            return true;
        }
        if (!Legacy.TryGetValue(code, out var rgb))
            return false;
        used = 2;
        next = PaintState.Solid(rgb.R, rgb.G, rgb.B);
        return true;
    }

    static bool HexPair(string text, int i, char mark, out (byte R, byte G, byte B) hex)
    {
        hex = default;
        Span<char> raw = stackalloc char[6];
        for (int n = 0; n < 6; n++)
        {
            int at = i + 2 + n * 2;
            if (at + 1 >= text.Length || text[at] != mark || !Uri.IsHexDigit(text[at + 1]))
                return false;
            raw[n] = text[at + 1];
        }
        return TryHex(new string(raw), 0, out hex);
    }

    static bool TryTag(string text, int i, out int used, out string tag)
    {
        used = 0;
        tag = "";
        int end = text.IndexOf('>', i + 1);
        if (end < 0 || end - i > 80)
            return false;
        string inner = text[(i + 1)..end];
        if (inner.Length == 0 || inner.Contains('<') || inner.Contains(' '))
            return false;
        if (!LooksTag(inner))
            return false;
        used = end - i + 1;
        tag = inner;
        return true;
    }

    static bool LooksTag(string inner)
    {
        string body = inner[0] == '/' ? inner[1..] : inner;
        if (body.Length == 0)
            return false;
        if (body[0] == '#')
            return body.Length == 7 && body.Skip(1).All(Uri.IsHexDigit);
        foreach (char c in body)
        {
            if (char.IsLetterOrDigit(c) || c is '_' or ':' or '#' or '-' or '!')
                continue;
            return false;
        }
        return true;
    }

    static void ApplyTag(string tag, Stack<PaintState> stack, ref PaintState state)
    {
        bool close = tag[0] == '/';
        string body = close ? tag[1..] : tag;
        if (close)
        {
            state = stack.Count > 0 ? stack.Pop() : PaintState.Plain();
            return;
        }

        if (body is "reset" or "r")
        {
            stack.Clear();
            state = PaintState.Plain();
            return;
        }

        if (body.StartsWith("gradient:", StringComparison.OrdinalIgnoreCase) || body.StartsWith("gradient", StringComparison.OrdinalIgnoreCase))
        {
            var stops = ReadStops(body);
            if (stops.Count == 0)
                return;
            stack.Push(state);
            state = PaintState.MakeGrad(stops);
            return;
        }

        if (body.StartsWith("rainbow", StringComparison.OrdinalIgnoreCase))
        {
            stack.Push(state);
            state = PaintState.MakeGrad(
            [
                (0xFF, 0x55, 0x55),
                (0xFF, 0xFF, 0x55),
                (0x55, 0xFF, 0x55),
                (0x55, 0xFF, 0xFF),
                (0x55, 0x55, 0xFF),
                (0xFF, 0x55, 0xFF)
            ]);
            return;
        }

        if (TryColorBody(body, out var rgb))
        {
            stack.Push(state);
            state = PaintState.Solid(rgb.R, rgb.G, rgb.B);
        }
    }

    static List<(byte R, byte G, byte B)> ReadStops(string body)
    {
        var stops = new List<(byte R, byte G, byte B)>();
        int colon = body.IndexOf(':');
        if (colon < 0)
            return stops;
        foreach (string part in body[(colon + 1)..].Split(':'))
        {
            if (TryColorBody(part, out var rgb))
                stops.Add(rgb);
        }
        return stops;
    }

    static bool TryColorBody(string body, out (byte R, byte G, byte B) rgb)
    {
        rgb = default;
        if (body.StartsWith("color:", StringComparison.OrdinalIgnoreCase))
            body = body[6..];
        if (body.StartsWith("colour:", StringComparison.OrdinalIgnoreCase))
            body = body[7..];
        if (body.StartsWith('#') && body.Length == 7 && TryHex(body, 1, out rgb))
            return true;
        if (body.Length == 6 && TryHex(body, 0, out rgb))
            return true;
        return Named.TryGetValue(body, out rgb);
    }

    static bool TryHex(string text, int at, out (byte R, byte G, byte B) rgb)
    {
        rgb = default;
        if (at + 6 > text.Length)
            return false;
        if (!byte.TryParse(text.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r))
            return false;
        if (!byte.TryParse(text.AsSpan(at + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g))
            return false;
        if (!byte.TryParse(text.AsSpan(at + 4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
            return false;
        rgb = (r, g, b);
        return true;
    }

    static (byte R, byte G, byte B) Mix(List<(byte R, byte G, byte B)> stops, double t)
    {
        if (stops.Count == 1)
            return stops[0];
        t = Math.Clamp(t, 0, 1);
        double scaled = t * (stops.Count - 1);
        int i = Math.Min(stops.Count - 2, (int)Math.Floor(scaled));
        double local = scaled - i;
        var a = stops[i];
        var b = stops[i + 1];
        return (
            (byte)Math.Round(a.R + (b.R - a.R) * local),
            (byte)Math.Round(a.G + (b.G - a.G) * local),
            (byte)Math.Round(a.B + (b.B - a.B) * local));
    }

    static bool HasAmpCode(string text)
    {
        for (int i = 0; i < text.Length - 1; i++)
        {
            if (text[i] != '&')
                continue;
            char c = char.ToLowerInvariant(text[i + 1]);
            if (Legacy.ContainsKey(c) || c is 'r' or 'k' or 'l' or 'm' or 'n' or 'o' or 'x' or '#')
                return true;
        }
        return false;
    }

    static bool HasNamedTag(string text)
    {
        foreach (string name in Named.Keys)
        {
            if (text.Contains("<" + name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    sealed class PaintState
    {
        public byte R;
        public byte G;
        public byte B;
        public bool Painted;
        public bool Gradient;
        public List<(byte R, byte G, byte B)> Stops = [];
        public List<(int At, string Text)> Grad = [];

        public static PaintState Plain() => new();

        public static PaintState Keep() => new() { Painted = false };

        public static PaintState Solid(byte r, byte g, byte b) => new()
        {
            R = r,
            G = g,
            B = b,
            Painted = true
        };

        public static PaintState MakeGrad(List<(byte R, byte G, byte B)> stops) => new()
        {
            Painted = true,
            Gradient = true,
            Stops = stops
        };
    }
}
