using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zwmenu.Services;

/// <summary>Правки текста: строки, регистр, кодировки и сжатие.</summary>
public static class CodeEditOps
{
    public static string SortLines(string text, bool desc)
    {
        var lines = Split(text);
        Array.Sort(lines, StringComparer.CurrentCultureIgnoreCase);
        if (desc)
            Array.Reverse(lines);
        return Join(lines, text);
    }

    public static string UniqueLines(string text)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var keep = new List<string>();
        foreach (string line in Split(text))
        {
            if (seen.Add(line))
                keep.Add(line);
        }
        return Join(keep.ToArray(), text);
    }

    public static string ReverseLines(string text)
    {
        var lines = Split(text);
        Array.Reverse(lines);
        return Join(lines, text);
    }

    public static string TrimRight(string text) =>
        Join(Split(text).Select(l => l.TrimEnd()).ToArray(), text);

    public static string TrimLines(string text) =>
        Join(Split(text).Select(l => l.Trim()).ToArray(), text);

    public static string DropEmpty(string text) =>
        Join(Split(text).Where(l => l.Trim().Length > 0).ToArray(), text);

    public static string JoinLines(string text) =>
        string.Join(" ", Split(text).Select(l => l.Trim()).Where(l => l.Length > 0));

    public static string Upper(string text) => text.ToUpper(CultureInfo.CurrentCulture);

    public static string Lower(string text) => text.ToLower(CultureInfo.CurrentCulture);

    public static string Title(string text) =>
        CultureInfo.CurrentCulture.TextInfo.ToTitleCase(text.ToLower(CultureInfo.CurrentCulture));

    public static string TabsToSpaces(string text, int size) =>
        text.Replace("\t", new string(' ', Math.Max(1, size)));

    public static string SpacesToTabs(string text, int size)
    {
        size = Math.Max(1, size);
        var lines = Split(text);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            int n = 0;
            while (n < line.Length && line[n] == ' ')
                n++;
            int tabs = n / size;
            int rest = n % size;
            lines[i] = new string('\t', tabs) + new string(' ', rest) + line[n..];
        }
        return Join(lines, text);
    }

    public static string MinifyJson(string text)
    {
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });
        return JsonSerializer.Serialize(doc.RootElement);
    }

    public static string ToBase64(string text) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(text ?? ""));

    public static string FromBase64(string text)
    {
        string clean = Regex.Replace(text ?? "", @"\s+", "");
        return Encoding.UTF8.GetString(Convert.FromBase64String(clean));
    }

    public static string UrlEncode(string text) => Uri.EscapeDataString(text ?? "");

    public static string UrlDecode(string text) => Uri.UnescapeDataString(text ?? "");

    public static string HtmlEncode(string text) => WebUtility.HtmlEncode(text ?? "");

    public static string HtmlDecode(string text) => WebUtility.HtmlDecode(text ?? "");

    public static string Indent(string text, string pad)
    {
        var lines = Split(text);
        for (int i = 0; i < lines.Length; i++)
            lines[i] = pad + lines[i];
        return Join(lines, text);
    }

    public static string Unindent(string text, int size)
    {
        size = Math.Max(1, size);
        var lines = Split(text);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.StartsWith('\t'))
                lines[i] = line[1..];
            else
            {
                int n = 0;
                while (n < line.Length && n < size && line[n] == ' ')
                    n++;
                lines[i] = line[n..];
            }
        }
        return Join(lines, text);
    }

    public static (int Lines, int Words, int Chars) Stats(string text)
    {
        text ??= "";
        int lines = text.Length == 0 ? 1 : Split(text).Length;
        int words = Regex.Matches(text, @"[\p{L}\p{N}_]+").Count;
        return (lines, words, text.Length);
    }

    public static List<(string Path, int Line, string Text)> FindInFolder(string dir, string needle, bool matchCase, int limit = 200)
    {
        var hits = new List<(string Path, int Line, string Text)>();
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir) || string.IsNullOrEmpty(needle))
            return hits;
        var cmp = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        foreach (string path in Directory.EnumerateFiles(dir))
        {
            if (!CodeFiles.CanEdit(path) || CodeFiles.IsSchematic(path))
                continue;
            string[] lines;
            try { lines = Split(CodeCodec.Read(path).Text); }
            catch { continue; }
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains(needle, cmp))
                {
                    hits.Add((path, i + 1, lines[i].Trim()));
                    if (hits.Count >= limit)
                        return hits;
                }
            }
        }
        return hits;
    }

    static string[] Split(string text) =>
        (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    static string Join(string[] lines, string original)
    {
        string nl = (original ?? "").Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return string.Join(nl, lines);
    }

    public static void SelfCheck()
    {
        if (SortLines("б\nа", false) != "а\nб")
            throw new InvalidOperationException("сортировка");
        if (UniqueLines("а\nа\nб") != "а\nб")
            throw new InvalidOperationException("уникальные");
        if (DropEmpty("а\n\nб") != "а\nб")
            throw new InvalidOperationException("пустые");
        if (FromBase64(ToBase64("привет")) != "привет")
            throw new InvalidOperationException("base64");
        if (MinifyJson("{\n  \"a\": 1\n}") != "{\"a\":1}")
            throw new InvalidOperationException("json");
        if (Stats("один два").Words != 2)
            throw new InvalidOperationException("слова");
    }
}
