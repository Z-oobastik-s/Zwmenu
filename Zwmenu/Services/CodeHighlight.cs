using System.Windows;
using System.Xml;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;

namespace Zwmenu.Services;

/// <summary>Цветная подсветка в духе тёмной темы редактора кода.</summary>
public static class CodeHighlight
{
    static readonly Dictionary<string, IHighlightingDefinition> Cache = new(StringComparer.Ordinal);

    public static void DropCache() => Cache.Clear();

    public static IHighlightingDefinition? For(string lang)
    {
        if (lang is "" or "text" or "schem" or "litematic")
            return null;
        string key = lang + "#" + CodeLookStore.Stamp;
        if (Cache.TryGetValue(key, out var hit))
            return hit;
        string? xshd = Source(lang);
        if (xshd == null)
            return null;
        using var reader = XmlReader.Create(new StringReader(xshd));
        var def = HighlightingLoader.Load(reader, HighlightingManager.Instance);
        Tint(def, CodeLookStore.For(lang));
        Cache[key] = def;
        return def;
    }

    public static IReadOnlyList<string> Words(string lang) => lang switch
    {
        "json" => ["true", "false", "null"],
        "yaml" => ["true", "false", "null", "yes", "no", "on", "off"],
        "kotlin" => ["fun", "val", "var", "if", "else", "when", "for", "while", "return", "class", "object", "import", "package", "null", "true", "false", "in", "is", "as"],
        "java" => ["public", "private", "class", "void", "static", "if", "else", "for", "while", "return", "new", "null", "true", "false", "import", "package"],
        "cs" => ["public", "private", "class", "void", "static", "if", "else", "for", "foreach", "while", "return", "new", "null", "true", "false", "using", "namespace", "var"],
        "js" => ["function", "const", "let", "var", "if", "else", "for", "while", "return", "class", "import", "export", "null", "true", "false", "async", "await"],
        "py" => ["def", "class", "if", "elif", "else", "for", "while", "return", "import", "from", "True", "False", "None", "with", "as"],
        "bat" => ["echo", "set", "if", "else", "goto", "call", "exit", "for", "in", "do", "exist", "not", "start", "pause", "rem"],
        "ps" => ["function", "param", "if", "else", "foreach", "for", "while", "return", "true", "false", "null"],
        "sql" => ["select", "from", "where", "insert", "update", "delete", "join", "and", "or", "not", "null", "into", "values"],
        "lua" => ["function", "local", "if", "then", "else", "elseif", "end", "for", "while", "return", "nil", "true", "false"],
        "skript" => ["command", "trigger", "if", "else", "loop", "stop", "send", "player", "event"],
        _ => []
    };

    static string? Source(string lang) => lang switch
    {
        "json" => Wrap("Json", """
            <Keywords color="Keyword"><Word>true</Word><Word>false</Word><Word>null</Word></Keywords>
            <Rule color="Key">"[^"\\]*(?:\\.[^"\\]*)*"(?=\s*:)</Rule>
            <Rule color="String">"[^"\\]*(?:\\.[^"\\]*)*"</Rule>
            <Rule color="Number">\-?\b\d+(\.\d+)?([eE][+\-]?\d+)?\b</Rule>
            <Span color="Comment"><Begin>//</Begin></Span>
            """),
        "yaml" => Wrap("Yaml", """
            <Keywords color="Keyword"><Word>true</Word><Word>false</Word><Word>null</Word><Word>yes</Word><Word>no</Word><Word>on</Word><Word>off</Word></Keywords>
            <Rule color="Key">^\s*(?:-\s*)?[\w.\-/]+(?=\s*:)</Rule>
            <Span color="String"><Begin>"</Begin><End>"</End></Span>
            <Span color="String"><Begin>'</Begin><End>'</End></Span>
            <Rule color="Number">(?&lt;=:)\s*\-?\d+(\.\d+)?\b</Rule>
            <Rule color="Value">(?&lt;=:)\s*[^\#\s\"'][^\#\n]*</Rule>
            <Rule color="Comment">\#.*</Rule>
            """),
        "xml" or "html" => Wrap("Xml", """
            <Span color="Comment" multiline="true"><Begin>&lt;!--</Begin><End>--&gt;</End></Span>
            <Span color="String"><Begin>"</Begin><End>"</End></Span>
            <Span color="String"><Begin>'</Begin><End>'</End></Span>
            <Rule color="Tag">&lt;/?[\w:\-]+</Rule>
            <Rule color="Key">\b[\w:\-]+(?==)</Rule>
            """),
        "md" => Wrap("Md", """
            <Rule color="Heading">^\#{1,6}\s.*$</Rule>
            <Rule color="Key">\*\*[^*]+\*\*</Rule>
            <Rule color="String">`[^`]+`</Rule>
            <Rule color="Comment">^\s*[\-\*\+]\s</Rule>
            <Span color="Keyword" multiline="true"><Begin>```</Begin><End>```</End></Span>
            """),
        "props" or "toml" => Wrap("Props", """
            <Rule color="Comment">\#.*</Rule>
            <Rule color="Comment">;.*</Rule>
            <Rule color="Comment">!.*</Rule>
            <Rule color="Key">^\s*[^\#;!\s=\[][^:=\n]*?(?=\s*[:=])</Rule>
            <Rule color="Tag">^\s*\[[^\]]+\]</Rule>
            <Span color="String"><Begin>"</Begin><End>"</End></Span>
            """),
        "bat" => Wrap("Bat", """
            <Keywords color="Keyword"><Word>echo</Word><Word>set</Word><Word>if</Word><Word>else</Word><Word>goto</Word><Word>call</Word><Word>exit</Word><Word>for</Word><Word>do</Word><Word>exist</Word><Word>not</Word><Word>start</Word><Word>pause</Word><Word>rem</Word><Word>cd</Word><Word>cls</Word></Keywords>
            <Span color="Comment"><Begin>rem</Begin></Span>
            <Span color="Comment"><Begin>::</Begin></Span>
            <Span color="String"><Begin>"</Begin><End>"</End></Span>
            <Rule color="Key">%[^%\n]+%|![^!\n]+!</Rule>
            """),
        "ps" => Wrap("Ps", """
            <Keywords color="Keyword"><Word>function</Word><Word>param</Word><Word>if</Word><Word>else</Word><Word>foreach</Word><Word>for</Word><Word>while</Word><Word>return</Word><Word>true</Word><Word>false</Word><Word>null</Word></Keywords>
            <Rule color="Comment">\#.*</Rule>
            <Span color="String"><Begin>"</Begin><End>"</End></Span>
            <Span color="String"><Begin>'</Begin><End>'</End></Span>
            <Rule color="Key">\$[\w:]+</Rule>
            """),
        "kotlin" or "java" or "cs" or "js" => Wrap("Code", Keywords(lang) + """
            <Span color="Comment"><Begin>//</Begin></Span>
            <Span color="Comment" multiline="true"><Begin>/\*</Begin><End>\*/</End></Span>
            <Span color="String"><Begin>"</Begin><End>"</End><RuleSet><Span begin="\\" end="."/></RuleSet></Span>
            <Span color="String"><Begin>'</Begin><End>'</End></Span>
            <Rule color="Number">\b\d+(\.\d+)?\b</Rule>
            """),
        "py" or "lua" or "skript" => Wrap("Script", Keywords(lang) + """
            <Rule color="Comment">\#.*</Rule>
            <Span color="String"><Begin>"</Begin><End>"</End></Span>
            <Span color="String"><Begin>'</Begin><End>'</End></Span>
            <Rule color="Number">\b\d+(\.\d+)?\b</Rule>
            """),
        "css" => Wrap("Css", """
            <Span color="Comment" multiline="true"><Begin>/\*</Begin><End>\*/</End></Span>
            <Rule color="Key">[\w\-]+(?=\s*:)</Rule>
            <Rule color="Tag">[.\#]?[A-Za-z_][\w\-]*</Rule>
            <Rule color="Number">\#?[0-9A-Fa-f]{3,8}\b|\b\d+(\.\d+)?(px|em|%)?</Rule>
            """),
        "sql" => Wrap("Sql", Keywords("sql") + """
            <Span color="Comment"><Begin>\-\-</Begin></Span>
            <Span color="String"><Begin>'</Begin><End>'</End></Span>
            <Rule color="Number">\b\d+(\.\d+)?\b</Rule>
            """),
        "mcfunction" => Wrap("Mc", """
            <Rule color="Comment">\#.*</Rule>
            <Rule color="Keyword">^[\w:]+</Rule>
            <Rule color="Key">@[pares]</Rule>
            <Rule color="Number">\b-?\d+(\.\d+)?\b</Rule>
            """),
        _ => null
    };

    static string Keywords(string lang)
    {
        var words = Words(lang);
        if (words.Count == 0)
            return "";
        return "<Keywords color=\"Keyword\">" + string.Concat(words.Select(w => "<Word>" + w + "</Word>")) + "</Keywords>";
    }

    static string Wrap(string name, string body) =>
        "<SyntaxDefinition name=\"" + name + "\" xmlns=\"http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008\">" +
        "<Color name=\"Comment\" foreground=\"#7A828C\" fontStyle=\"italic\"/>" +
        "<Color name=\"String\" foreground=\"#D7A07A\"/>" +
        "<Color name=\"Keyword\" foreground=\"#C586C0\" fontWeight=\"bold\"/>" +
        "<Color name=\"Number\" foreground=\"#B5CEA8\"/>" +
        "<Color name=\"Key\" foreground=\"#7EC8E3\"/>" +
        "<Color name=\"Value\" foreground=\"#E6C07B\"/>" +
        "<Color name=\"Tag\" foreground=\"#569CD6\"/>" +
        "<Color name=\"Heading\" foreground=\"#6EE0C4\" fontWeight=\"bold\"/>" +
        "<Color name=\"Punct\" foreground=\"#8A929C\"/>" +
        "<RuleSet>" + body + "</RuleSet></SyntaxDefinition>";

    static void Tint(IHighlightingDefinition def, CodeLook look)
    {
        foreach (var color in def.NamedHighlightingColors)
        {
            if (color.Name == null || !look.Roles.ContainsKey(color.Name))
                continue;
            var paint = look.Role(color.Name);
            if (!CodeLookStore.TryColor(paint.Color, out var rgb))
                continue;
            color.Foreground = new SimpleHighlightingBrush(rgb);
            color.FontWeight = paint.Bold ? FontWeights.Bold : FontWeights.Normal;
            color.FontStyle = paint.Italic ? FontStyles.Italic : FontStyles.Normal;
        }
    }

    public static void SelfCheck()
    {
        foreach (string lang in new[] { "json", "yaml", "xml", "md", "props", "toml", "bat", "ps", "kotlin", "java", "cs", "js", "py", "lua", "css", "sql", "mcfunction", "skript" })
        {
            if (For(lang) == null)
                throw new InvalidOperationException("подсветка " + lang);
        }
        if (For("text") != null)
            throw new InvalidOperationException("текст");
        Paint("yaml", "# заметка\nname: Zwmenu\n");
        Paint("md", "# Заголовок\nтекст\n");
        Paint("props", "# c\nserver-port=25565\n");
        Paint("json", "{\n  \"ok\": true\n}\n");
        Paint("py", "# hi\nprint(1)\n");
        Paint("mcfunction", "# hi\nsay ok\n");
        Paint("css", "/* a */\n.box { color: #fff; }\n");
        CodeLookStore.SelfCheck();
        YamlColors();
    }

    static void YamlColors()
    {
        var def = For("yaml") ?? throw new InvalidOperationException("нет подсветки yaml");
        var doc = new TextDocument("# пауза 200\nclick-cooldown-ms: 200\n");
        using var hi = new DocumentHighlighter(doc, def);
        var comment = hi.HighlightLine(1);
        var key = hi.HighlightLine(2);
        if (comment.Sections.Count == 0 || key.Sections.Count == 0)
            throw new InvalidOperationException("yaml пустая подсветка");
        HighlightingColor? keyColor = null;
        HighlightingColor? numberColor = null;
        foreach (var section in key.Sections)
        {
            string piece = doc.GetText(section.Offset, section.Length);
            if (piece.Contains("click", StringComparison.Ordinal))
                keyColor = section.Color;
            if (piece.Contains("200", StringComparison.Ordinal))
                numberColor = section.Color;
        }

        if (comment.Sections[0].Color.Name != "Comment")
            throw new InvalidOperationException("yaml цвет роли");
        if (keyColor?.Name != "Key" || numberColor?.Name != "Number")
            throw new InvalidOperationException("yaml цвета слились");
        if (comment.Sections.Any(s => doc.GetText(s.Offset, s.Length).Contains("200", StringComparison.Ordinal) && s.Color.Name == "Number"))
            throw new InvalidOperationException("yaml число в комментарии");
        var night = CodeLookStore.Night();
        if (night.Role("Comment").Color == night.Role("Key").Color || night.Role("Key").Color == night.Role("Number").Color)
            throw new InvalidOperationException("yaml палитра ночи");
    }

    static void Paint(string lang, string text)
    {
        var def = For(lang) ?? throw new InvalidOperationException("нет подсветки " + lang);
        var doc = new TextDocument(text);
        var hi = new DocumentHighlighter(doc, def);
        for (int i = 1; i <= doc.LineCount; i++)
            hi.HighlightLine(i);
        hi.Dispose();
    }
}
