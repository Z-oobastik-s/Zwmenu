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

    /// <summary>Строка ещё может стать настройкой: пока курсор на ней, не красим красным.</summary>
    public static bool IsOpenSetting(CodeIssue issue) =>
        issue.Message == "Нужна строка ключ=значение"
        || issue.Message == "В TOML нужна строка ключ = значение"
        || issue.Message.Contains("нет двоеточия", StringComparison.Ordinal);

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
            issues.Add(new CodeIssue(line, col, 1, "JSON: " + CodeSay.Json(ex.Message), true));
        }
    }

    static void ParseYaml(string text, List<CodeIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        ScanYamlObvious(text, issues);
        try
        {
            var yaml = new YamlStream();
            yaml.Load(new StringReader(text));
        }
        catch (YamlException ex)
        {
            int line = Math.Max(1, (int)ex.Start.Line);
            int col = Math.Max(1, (int)ex.Start.Column);
            string say = CodeSay.Yaml(ex.Message);
            bool sameLine = issues.Any(i => i.Error && i.Line == line);
            bool sameTab = say.Contains("таб", StringComparison.Ordinal) && issues.Any(i => i.Message.Contains("таб", StringComparison.Ordinal));
            if (!sameLine && !sameTab)
                issues.Add(new CodeIssue(line, col, 1, "YAML: " + say, true));
        }
        catch (Exception ex)
        {
            if (!issues.Any(i => i.Error))
                issues.Add(new CodeIssue(1, 1, 1, "YAML: " + CodeSay.From(ex), true));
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
            issues.Add(new CodeIssue(Math.Max(1, ex.LineNumber), Math.Max(1, ex.LinePosition), 1, "XML: " + CodeSay.Xml(ex.Message), true));
        }
    }

    static void ParseProps(string text, List<CodeIssue> issues)
    {
        string[] lines = Split(text);
        bool carried = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];
            string line = raw.Trim();
            bool continued = carried;
            carried = Continues(raw);
            if (continued)
                continue;
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('!') || line.StartsWith(';') || line.StartsWith('['))
                continue;
            if (line.Contains('=') || line.Contains(':'))
                continue;
            if (!LooksLikeSetting(line))
                continue;
            issues.Add(new CodeIssue(i + 1, 1, Math.Max(1, raw.Length), "Нужна строка ключ=значение", true));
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
            if (line.Contains('='))
                continue;
            if (!LooksLikeSetting(line))
                continue;
            issues.Add(new CodeIssue(i + 1, 1, Math.Max(1, lines[i].Length), "В TOML нужна строка ключ = значение", true));
        }
    }

    static bool LooksLikeSetting(string line)
    {
        if (line.Length == 0)
            return false;
        char first = line[0];
        return first is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '.' or '$';
    }

    static bool Continues(string raw)
    {
        string line = raw.TrimEnd();
        int n = 0;
        for (int i = line.Length - 1; i >= 0 && line[i] == '\\'; i--)
            n++;
        return (n % 2) == 1;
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

    static void ScanYamlObvious(string text, List<CodeIssue> issues)
    {
        string[] lines = Split(text);
        bool inBlock = false;
        int blockIndent = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];
            string trim = raw.Trim();
            int indent = 0;
            while (indent < raw.Length && raw[indent] == ' ')
                indent++;

            if (inBlock)
            {
                if (trim.Length == 0 || trim.StartsWith('#'))
                    continue;
                if (indent > blockIndent)
                    continue;
                inBlock = false;
            }

            if (trim.Length == 0 || trim.StartsWith('#'))
                continue;

            if (indent < raw.Length && raw[indent] == '\t')
            {
                issues.Add(new CodeIssue(i + 1, indent + 1, 1, "В отступе таб. В YAML отступ только пробелами.", true));
                continue;
            }

            if (StartsYamlBlock(trim))
            {
                inBlock = true;
                blockIndent = indent;
                continue;
            }

            if (MissingColon(trim))
                issues.Add(new CodeIssue(i + 1, 1, Math.Max(1, raw.Length), "После ключа нет двоеточия. Нужно ключ: значение.", true));
        }
    }

    static bool StartsYamlBlock(string trim)
    {
        string value = trim;
        int colon = trim.IndexOf(':');
        if (colon >= 0)
            value = trim[(colon + 1)..].Trim();
        return Regex.IsMatch(value, @"^[|>][+-]?\d*\s*(#.*)?$");
    }

    static bool MissingColon(string trim)
    {
        if (trim.StartsWith("- ") || trim == "-" || trim.StartsWith("---") || trim.StartsWith("..."))
            return false;
        if (trim.Contains(':'))
            return false;
        if (trim.StartsWith('{') || trim.StartsWith('[') || trim.StartsWith('|') || trim.StartsWith('>'))
            return false;
        return Regex.IsMatch(trim, @"^([A-Za-z_][\w]*)\s+(\S.+)$");
    }

    static string[] Split(string text) =>
        (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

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

        var demo = Inspect("name: ZwmenuDemo\nenabled: true\nmessage: \"Строка без закрытия\nitems:\n  - apple\n  - banana\n", "yaml");
        if (demo.Count == 0)
            throw new InvalidOperationException("yaml демо");
        foreach (var issue in demo)
        {
            if (CodeSay.LooksEnglish(issue.Message) || issue.Message.Contains("While", StringComparison.Ordinal) || issue.Message.Contains("scanning", StringComparison.Ordinal))
                throw new InvalidOperationException("yaml английский");
        }
        if (!demo.Any(i => i.Message.Contains("Кавычка", StringComparison.Ordinal) || i.Message.Contains("YAML", StringComparison.Ordinal)))
            throw new InvalidOperationException("yaml текст");

        var jsonBad = Inspect("{ \"a\": \"нет }", "json");
        if (jsonBad.Any(i => CodeSay.LooksEnglish(i.Message)))
            throw new InvalidOperationException("json английский");
        var xmlBad = Inspect("<a><b></a>", "xml");
        if (xmlBad.Count == 0 || xmlBad.Any(i => CodeSay.LooksEnglish(i.Message)))
            throw new InvalidOperationException("xml английский");
        if (!xmlBad.Any(i => i.Message.Contains("не совпадает", StringComparison.Ordinal)))
            throw new InvalidOperationException("xml тег");

        string yamlSay = CodeSay.Yaml("While scanning a multi-line double-quoted scalar, found wrong indentation.");
        if (CodeSay.LooksEnglish(yamlSay) || !CodeSay.HasRu(yamlSay))
            throw new InvalidOperationException("перевод yaml");
        string jsonSay = CodeSay.Json("Expected end of string, but instead reached end of data. LineNumber: 0 | BytePositionInLine: 16.");
        if (CodeSay.LooksEnglish(jsonSay) || !jsonSay.Contains("Кавычка", StringComparison.Ordinal))
            throw new InvalidOperationException("перевод json");
        try { _ = new Regex("["); }
        catch (Exception ex)
        {
            string rxSay = CodeSay.Pattern(ex.Message);
            if (CodeSay.LooksEnglish(rxSay) || !CodeSay.HasRu(rxSay))
                throw new InvalidOperationException("перевод выражения");
        }
        var tab = Inspect("a: 1\n\tb: 2\n", "yaml");
        if (!tab.Any(i => i.Message.Contains("таб", StringComparison.Ordinal)))
            throw new InvalidOperationException("yaml таб");

        var hello = Inspect("привет привет привет\n", "props");
        if (hello.Any(i => i.Error))
            throw new InvalidOperationException("параметры слово");
        var miss = Inspect("enable true\n", "props");
        if (!miss.Any(i => i.Message.Contains("ключ", StringComparison.Ordinal)))
            throw new InvalidOperationException("параметры ключ");
        var propsOk = Inspect("enable=true\n", "props");
        if (propsOk.Any(i => i.Error))
            throw new InvalidOperationException("параметры ок");
        var carried = Inspect("name=hello \\\nworld\n", "props");
        if (carried.Any(i => i.Error))
            throw new InvalidOperationException("параметры перенос");
        var tomlWord = Inspect("привет\n", "toml");
        if (tomlWord.Any(i => i.Error))
            throw new InvalidOperationException("toml слово");
    }
}
