using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Zwmenu.Services;

public readonly record struct CodeHit(int At, int Len);

/// <summary>Проверка текста: кавычки, скобки и разбор формата.</summary>
public static class CodeCheck
{
    public static IReadOnlyList<CodeIssue> Inspect(string text, string lang)
    {
        var issues = new List<CodeIssue>();
        text ??= "";
        if (lang is not ("md" or "text" or "html" or "csv"))
            ScanPairs(text, lang, issues);
        switch (lang)
        {
            case "json":
                ParseJson(text, issues);
                break;
            case "yaml":
                ParseYaml(text, issues);
                break;
            case "xml":
                ParseXml(text, issues);
                break;
            case "props":
                ParseProps(text, issues);
                break;
            case "toml":
                ParseToml(text, issues);
                break;
        }
        return issues
            .OrderBy(i => i.Line)
            .ThenBy(i => i.Column)
            .Take(80)
            .ToList();
    }

    public static string ReplaceMany(string text, IReadOnlyList<(string From, string To)> pairs, bool matchCase, out int hits)
    {
        hits = 0;
        string result = text ?? "";
        foreach (var pair in pairs)
        {
            if (string.IsNullOrEmpty(pair.From))
                continue;
            int count = 0;
            result = ReplaceAll(result, pair.From, pair.To ?? "", matchCase, wholeWord: false, regex: false, ref count);
            hits += count;
        }
        return result;
    }

    public static List<int> FindAll(string text, string needle, bool matchCase, bool wholeWord) =>
        FindHits(text, needle, matchCase, wholeWord, regex: false).Select(h => h.At).ToList();

    public static List<CodeHit> FindHits(string text, string needle, bool matchCase, bool wholeWord, bool regex)
    {
        var hits = new List<CodeHit>();
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(needle))
            return hits;
        if (regex)
        {
            var opt = RegexOptions.CultureInvariant | RegexOptions.Multiline;
            if (!matchCase)
                opt |= RegexOptions.IgnoreCase;
            string pattern = wholeWord ? @"\b(?:" + needle + @")\b" : needle;
            var rx = new Regex(pattern, opt, TimeSpan.FromMilliseconds(250));
            foreach (Match match in rx.Matches(text))
            {
                if (!match.Success || match.Length == 0)
                    continue;
                hits.Add(new CodeHit(match.Index, match.Length));
                if (hits.Count > 5000)
                    break;
            }
            return hits;
        }

        var cmp = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int at = 0;
        while (at <= text.Length - needle.Length)
        {
            int found = text.IndexOf(needle, at, cmp);
            if (found < 0)
                break;
            if (!wholeWord || IsWhole(text, found, needle.Length))
                hits.Add(new CodeHit(found, needle.Length));
            at = found + Math.Max(1, needle.Length);
            if (hits.Count > 5000)
                break;
        }
        return hits;
    }

    public static string ReplaceHits(string text, string from, string to, bool matchCase, bool wholeWord, bool regex, out int hits)
    {
        hits = 0;
        var found = FindHits(text, from, matchCase, wholeWord, regex);
        if (found.Count == 0)
            return text ?? "";
        if (regex)
        {
            var opt = RegexOptions.CultureInvariant | RegexOptions.Multiline;
            if (!matchCase)
                opt |= RegexOptions.IgnoreCase;
            string pattern = wholeWord ? @"\b(?:" + from + @")\b" : from;
            var rx = new Regex(pattern, opt, TimeSpan.FromMilliseconds(250));
            string next = rx.Replace(text ?? "", to ?? "");
            hits = found.Count;
            return next;
        }

        var sb = new StringBuilder();
        int at = 0;
        foreach (var hit in found)
        {
            sb.Append(text, at, hit.At - at);
            sb.Append(to);
            at = hit.At + hit.Len;
            hits++;
        }
        sb.Append(text, at, text.Length - at);
        return sb.ToString();
    }

    public static string PrettyYaml(string text)
    {
        var yaml = new YamlStream();
        yaml.Load(new StringReader(text ?? ""));
        using var writer = new StringWriter();
        yaml.Save(writer, assignAnchors: false);
        return writer.ToString().Replace("\r\n", "\n").TrimEnd() + "\n";
    }

    static string ReplaceAll(string text, string from, string to, bool matchCase, bool wholeWord, bool regex, ref int count)
    {
        string next = ReplaceHits(text, from, to, matchCase, wholeWord, regex, out count);
        return next;
    }

    static bool IsWhole(string text, int at, int len)
    {
        if (at > 0 && IsWord(text[at - 1]))
            return false;
        int end = at + len;
        return end >= text.Length || !IsWord(text[end]);
    }

    static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    static void ParseJson(string text, List<CodeIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
        }
        catch (JsonException ex)
        {
            int line = (int)(ex.LineNumber ?? 0) + 1;
            int col = (int)(ex.BytePositionInLine ?? 0) + 1;
            issues.Add(new CodeIssue(line, col, 1, "JSON: " + Clean(ex.Message), true));
        }
    }

    static void ParseYaml(string text, List<CodeIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        try
        {
            var yaml = new YamlStream();
            yaml.Load(new StringReader(text));
        }
        catch (YamlException ex)
        {
            issues.Add(new CodeIssue(Math.Max(1, (int)ex.Start.Line), Math.Max(1, (int)ex.Start.Column), 1, "YAML: " + Clean(ex.Message), true));
        }
        catch (Exception ex)
        {
            issues.Add(new CodeIssue(1, 1, 1, "YAML: " + Clean(ex.Message), true));
        }
    }

    static void ParseXml(string text, List<CodeIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        try
        {
            XDocument.Parse(text, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            issues.Add(new CodeIssue(Math.Max(1, ex.LineNumber), Math.Max(1, ex.LinePosition), 1, "XML: " + Clean(ex.Message), true));
        }
    }

    static void ParseProps(string text, List<CodeIssue> issues)
    {
        string[] lines = Split(text);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('!') || line.StartsWith(';') || line.StartsWith('['))
                continue;
            if (!line.Contains('=') && !line.Contains(':'))
                issues.Add(new CodeIssue(i + 1, 1, Math.Max(1, lines[i].Length), "Нужна строка ключ=значение", true));
        }
    }

    static void ParseToml(string text, List<CodeIssue> issues)
    {
        string[] lines = Split(text);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
                continue;
            if (!line.Contains('='))
                issues.Add(new CodeIssue(i + 1, 1, Math.Max(1, lines[i].Length), "В TOML нужна строка ключ = значение", true));
        }
    }

    static void ScanPairs(string text, string lang, List<CodeIssue> issues)
    {
        bool hashComment = lang is "yaml" or "props" or "toml" or "py" or "ps" or "skript" or "mcfunction";
        bool slashComment = lang is "json" or "kotlin" or "java" or "cs" or "js" or "css" or "lua";
        bool bat = lang == "bat";
        bool sql = lang == "sql";
        var stack = new Stack<(char Open, int Line, int Col)>();
        int line = 1;
        int col = 1;
        bool inStr = false;
        char quote = '\0';
        int strLine = 1;
        int strCol = 1;
        bool escape = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\n')
            {
                if (inStr && lang is "json" or "props" or "bat" or "toml")
                {
                    issues.Add(new CodeIssue(strLine, strCol, 1, "Кавычка не закрыта", true));
                    inStr = false;
                }
                line++;
                col = 1;
                continue;
            }

            if (!inStr && hashComment && c == '#')
            {
                while (i + 1 < text.Length && text[i + 1] != '\n')
                    i++;
                continue;
            }

            if (!inStr && sql && c == '-' && i + 1 < text.Length && text[i + 1] == '-')
            {
                while (i + 1 < text.Length && text[i + 1] != '\n')
                    i++;
                continue;
            }

            if (!inStr && bat && c == ':' && col == 1 && i + 1 < text.Length && text[i + 1] == ':')
            {
                while (i + 1 < text.Length && text[i + 1] != '\n')
                    i++;
                continue;
            }

            if (!inStr && slashComment && c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i + 1 < text.Length && text[i + 1] != '\n')
                    i++;
                continue;
            }

            if (!inStr && slashComment && c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                int close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    issues.Add(new CodeIssue(line, col, 2, "Комментарий не закрыт", true));
                    return;
                }
                i = close + 1;
                continue;
            }

            if (inStr)
            {
                if (escape)
                {
                    escape = false;
                }
                else if (c == '\\' && lang is not ("bat" or "yaml" or "props" or "toml"))
                {
                    escape = true;
                }
                else if (c == quote)
                {
                    inStr = false;
                }
                col++;
                continue;
            }

            if (StartsQuote(text, i, lang))
            {
                inStr = true;
                quote = c;
                strLine = line;
                strCol = col;
                col++;
                continue;
            }

            if (c is '(' or '[' or '{')
                stack.Push((c, line, col));
            else if (c is ')' or ']' or '}')
            {
                char want = c == ')' ? '(' : c == ']' ? '[' : '{';
                if (stack.Count == 0 || stack.Peek().Open != want)
                    issues.Add(new CodeIssue(line, col, 1, "Лишняя закрывающая скобка", true));
                else
                    stack.Pop();
            }

            col++;
        }

        if (inStr)
            issues.Add(new CodeIssue(strLine, strCol, 1, "Кавычка не закрыта", true));
        while (stack.Count > 0)
        {
            var open = stack.Pop();
            issues.Add(new CodeIssue(open.Line, open.Col, 1, "Скобка не закрыта", true));
        }
    }

    static bool StartsQuote(string text, int i, string lang)
    {
        char c = text[i];
        if (c == '"')
            return lang is not ("sql");
        if (c != '\'')
            return false;
        if (lang is "json" or "bat" or "xml" or "html" or "css")
            return false;
        if (lang is "yaml" or "props" or "toml")
            return ScalarStart(text, i);
        return lang is "kotlin" or "java" or "cs" or "js" or "py" or "lua" or "ps" or "skript" or "sql";
    }

    static bool ScalarStart(string text, int i)
    {
        int j = i - 1;
        while (j >= 0 && text[j] is ' ' or '\t')
            j--;
        if (j < 0)
            return true;
        return text[j] is '\n' or ':' or '-' or '[' or ',' or '{' or '?';
    }

    static string[] Split(string text) =>
        (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    static string Clean(string message)
    {
        string text = (message ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length <= 160 ? text : text[..160];
    }

    public static void SelfCheck()
    {
        var bad = Inspect("{ \"a\": \"нет }", "json");
        if (!bad.Any(i => i.Message.Contains("Кавычка", StringComparison.Ordinal) || i.Message.Contains("JSON", StringComparison.Ordinal)))
            throw new InvalidOperationException("кавычка");
        var ok = Inspect("{\n  \"a\": 1\n}", "json");
        if (ok.Any(i => i.Error))
            throw new InvalidOperationException("json ок");
        var md = Inspect("It's fine, don't flag this.", "md");
        if (md.Any(i => i.Error))
            throw new InvalidOperationException("markdown");
        var yaml = Inspect("name: don't\n", "yaml");
        if (yaml.Any(i => i.Message.Contains("Кавычка", StringComparison.Ordinal)))
            throw new InvalidOperationException("yaml апостроф");
        string replaced = ReplaceMany("один два один", [("один", "три"), ("два", "четыре")], true, out int hits);
        if (replaced != "три четыре три" || hits != 3)
            throw new InvalidOperationException("замена");
        if (FindAll("Дом дом", "дом", matchCase: false, wholeWord: true).Count != 2)
            throw new InvalidOperationException("поиск");
        var rx = FindHits("aa 12 bb 34", @"\d+", matchCase: true, wholeWord: false, regex: true);
        if (rx.Count != 2)
            throw new InvalidOperationException("выражение");
    }
}
