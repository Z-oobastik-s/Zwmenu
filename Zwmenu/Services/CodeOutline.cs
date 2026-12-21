using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Zwmenu.Services;

public sealed record OutlineItem(string Title, int Line, int Depth);

/// <summary>Оглавление файла: ключи, заголовки, теги и функции.</summary>
public static class CodeOutline
{
    public static IReadOnlyList<OutlineItem> Build(string text, string lang)
    {
        text ??= "";
        try
        {
            return lang switch
            {
                "json" => Json(text),
                "yaml" => Yaml(text),
                "xml" or "html" => Xml(text),
                "md" => Md(text),
                "props" or "toml" => Props(text),
                "text" => Sections(text),
                _ => Code(text)
            };
        }
        catch
        {
            return Array.Empty<OutlineItem>();
        }
    }

    static List<OutlineItem> Json(string text)
    {
        var items = new List<OutlineItem>();
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });
        Walk(doc.RootElement, 0, items, LineMap(text));
        return items.Take(400).ToList();
    }

    static void Walk(JsonElement el, int depth, List<OutlineItem> items, Dictionary<string, int> lines)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in el.EnumerateObject())
            {
                int line = lines.TryGetValue(prop.Name, out int n) ? n : 1;
                items.Add(new OutlineItem(prop.Name, line, depth));
                Walk(prop.Value, depth + 1, items, lines);
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            int i = 0;
            foreach (var child in el.EnumerateArray())
            {
                if (child.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    Walk(child, depth + 1, items, lines);
                i++;
                if (i > 40)
                    break;
            }
        }
    }

    static Dictionary<string, int> LineMap(string text)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var match = Regex.Match(lines[i], "\"([^\"]+)\"\\s*:");
            if (match.Success && !map.ContainsKey(match.Groups[1].Value))
                map[match.Groups[1].Value] = i + 1;
        }
        return map;
    }

    static List<OutlineItem> Yaml(string text)
    {
        var items = new List<OutlineItem>();
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var match = Regex.Match(lines[i], @"^(\s*)([\w.\-]+)\s*:");
            if (!match.Success)
                continue;
            int depth = match.Groups[1].Value.Replace("\t", "  ").Length / 2;
            items.Add(new OutlineItem(match.Groups[2].Value, i + 1, depth));
        }
        return items;
    }

    static List<OutlineItem> Xml(string text)
    {
        var items = new List<OutlineItem>();
        try
        {
            var xml = XDocument.Parse(text, LoadOptions.SetLineInfo);
            WalkXml(xml.Root, 0, items);
        }
        catch
        {
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var match = Regex.Match(lines[i], @"<([A-Za-z_][\w:.\-]*)");
                if (match.Success)
                    items.Add(new OutlineItem(match.Groups[1].Value, i + 1, 0));
            }
        }
        return items.Take(400).ToList();
    }

    static void WalkXml(XElement? el, int depth, List<OutlineItem> items)
    {
        if (el == null)
            return;
        int line = (el as System.Xml.IXmlLineInfo)?.LineNumber ?? 1;
        items.Add(new OutlineItem(el.Name.LocalName, Math.Max(1, line), depth));
        foreach (var child in el.Elements())
            WalkXml(child, depth + 1, items);
    }

    static List<OutlineItem> Md(string text)
    {
        var items = new List<OutlineItem>();
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var match = Regex.Match(lines[i], @"^(#{1,6})\s+(.+)$");
            if (match.Success)
                items.Add(new OutlineItem(match.Groups[2].Value.Trim(), i + 1, match.Groups[1].Value.Length - 1));
        }
        return items;
    }

    static List<OutlineItem> Props(string text)
    {
        var items = new List<OutlineItem>();
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';') || line.StartsWith('!'))
                continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                items.Add(new OutlineItem(line, i + 1, 0));
                continue;
            }
            int cut = line.IndexOfAny(['=', ':']);
            if (cut > 0)
                items.Add(new OutlineItem(line[..cut].Trim(), i + 1, 1));
        }
        return items;
    }

    static List<OutlineItem> Code(string text)
    {
        var items = Sections(text);
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        var rx = new Regex(@"\b(class|fun|function|def|void|public|private|async)\b");
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith("//") || line.StartsWith('#'))
                continue;
            if (rx.IsMatch(line))
                items.Add(new OutlineItem(line.Length > 80 ? line[..80] : line, i + 1, 0));
        }
        return items.Take(300).ToList();
    }

    static List<OutlineItem> Sections(string text)
    {
        var items = new List<OutlineItem>();
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length < 3)
                continue;
            var boxed = Regex.Match(line, @"^={2,}\s*(.+?)\s*={2,}$");
            if (boxed.Success)
            {
                items.Add(new OutlineItem(boxed.Groups[1].Value.Trim(), i + 1, 0));
                continue;
            }
            var dashed = Regex.Match(line, @"^-{2,}\s*(.+?)\s*-{2,}$");
            if (dashed.Success)
            {
                items.Add(new OutlineItem(dashed.Groups[1].Value.Trim(), i + 1, 0));
                continue;
            }
            if (line.StartsWith('[') && line.EndsWith(']') && line.Length > 2)
                items.Add(new OutlineItem(line, i + 1, 0));
        }
        return items.Take(300).ToList();
    }

    public static void SelfCheck()
    {
        var json = Build("{\n  \"plugin\": {\n    \"name\": \"A\"\n  }\n}", "json");
        if (!json.Any(i => i.Title == "plugin") || !json.Any(i => i.Title == "name"))
            throw new InvalidOperationException("json");
        var md = Build("# Раз\n## Два\n", "md");
        if (md.Count != 2 || md[1].Depth != 1)
            throw new InvalidOperationException("md");
        var yaml = Build("root:\n  child: 1\n", "yaml");
        if (!yaml.Any(i => i.Title == "child" && i.Depth == 1))
            throw new InvalidOperationException("yaml");
        var log = Build("=== BentoBox ===\nOK\n=== Menu ===\n", "text");
        if (log.Count != 2 || log[0].Title != "BentoBox" || log[1].Line != 3)
            throw new InvalidOperationException("text");
    }
}
