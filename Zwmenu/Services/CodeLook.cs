using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;

namespace Zwmenu.Services;

/// <summary>Один цвет или градиент для роли в редакторе.</summary>
sealed class CodePaint
{
    public string Color { get; set; } = "#ECEFF3";
    public string Color2 { get; set; } = "";
    public bool Bold { get; set; }
    public bool Italic { get; set; }

    public CodePaint Clone() => new()
    {
        Color = Color,
        Color2 = Color2,
        Bold = Bold,
        Italic = Italic
    };
}

/// <summary>Вид редактора: шрифт, фон, перенос и цвета ролей.</summary>
sealed class CodeLook
{
    public string Font { get; set; } = "Cascadia Mono";
    public double Size { get; set; } = 14;
    public bool Wrap { get; set; }
    public string Back { get; set; } = "#0C0E12";
    public string Back2 { get; set; } = "";
    public double BackAngle { get; set; } = 90;
    public string Text { get; set; } = "#ECEFF3";
    public bool GameInk { get; set; } = true;
    public Dictionary<string, CodePaint> Roles { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public CodeLook Clone()
    {
        var copy = new CodeLook
        {
            Font = Font,
            Size = Size,
            Wrap = Wrap,
            Back = Back,
            Back2 = Back2,
            BackAngle = BackAngle,
            Text = Text,
            GameInk = GameInk
        };
        foreach (var pair in Roles)
            copy.Roles[pair.Key] = pair.Value.Clone();
        return copy;
    }

    public CodePaint Role(string name)
    {
        if (Roles.TryGetValue(name, out var paint))
            return paint;
        paint = new CodePaint();
        Roles[name] = paint;
        return paint;
    }
}

/// <summary>Общий вид и отдельные правки для языка файла.</summary>
sealed class CodeLookBook
{
    public CodeLook Common { get; set; } = CodeLookStore.Night();
    public Dictionary<string, CodeLook> ByLang { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Хранит вид редактора и собирает кисти для подсветки.</summary>
static class CodeLookStore
{
    public static readonly string[] RoleIds =
    [
        "Comment", "Key", "Value", "String", "Number", "Keyword", "Tag", "Heading", "Punct"
    ];

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    static CodeLookBook? _book;
    static int _stamp;
    static readonly Dictionary<string, CodeLook> LookCache = new(StringComparer.OrdinalIgnoreCase);

    public static string FilePath => Path.Combine(MenuStore.DirectoryPath, "editor-look.json");
    public static int Stamp => _stamp;

    public static CodeLookBook Book
    {
        get
        {
            _book ??= Load();
            return _book;
        }
    }

    public static CodeLook For(string? lang)
    {
        string key = (lang ?? "") + "#" + _stamp;
        if (LookCache.TryGetValue(key, out var hit))
            return hit;
        var book = Book;
        var look = book.Common.Clone();
        if (!string.IsNullOrWhiteSpace(lang) && book.ByLang.TryGetValue(lang, out var extra))
            Merge(look, extra);
        Normalize(look);
        LookCache[key] = look;
        return look;
    }

    public static void Touch()
    {
        _stamp++;
        LookCache.Clear();
        CodeHighlight.DropCache();
    }

    public static void Reload()
    {
        _book = Load();
        Touch();
    }

    public static void Save(CodeLookBook book)
    {
        Normalize(book.Common);
        foreach (var pair in book.ByLang)
            Normalize(pair.Value);
        Directory.CreateDirectory(MenuStore.DirectoryPath);
        string json = JsonSerializer.Serialize(book, Json);
        string temp = FilePath + ".tmp";
        File.WriteAllText(temp, json);
        File.Copy(temp, FilePath, overwrite: true);
        File.Delete(temp);
        _book = book;
        Touch();
    }

    public static CodeLook Night()
    {
        var look = new CodeLook();
        look.Roles["Comment"] = Paint("#7A828C", italic: true);
        look.Roles["Key"] = Paint("#7EC8E3");
        look.Roles["Value"] = Paint("#E6C07B");
        look.Roles["String"] = Paint("#D7A07A");
        look.Roles["Number"] = Paint("#B5CEA8");
        look.Roles["Keyword"] = Paint("#C586C0", bold: true);
        look.Roles["Tag"] = Paint("#569CD6");
        look.Roles["Heading"] = Paint("#6EE0C4", bold: true);
        look.Roles["Punct"] = Paint("#8A929C");
        return look;
    }

    public static CodeLook Paper()
    {
        var look = Night();
        look.Back = "#F4F1EA";
        look.Text = "#2A2E33";
        look.Roles["Comment"] = Paint("#8A847A", italic: true);
        look.Roles["Key"] = Paint("#0B6E8A");
        look.Roles["Value"] = Paint("#8A4B08");
        look.Roles["String"] = Paint("#0F6B3C");
        look.Roles["Number"] = Paint("#1D4E89");
        look.Roles["Keyword"] = Paint("#8A2A6B", bold: true);
        look.Roles["Tag"] = Paint("#1D4E89");
        look.Roles["Heading"] = Paint("#0B6E8A", bold: true);
        look.Roles["Punct"] = Paint("#6A6560");
        return look;
    }

    public static CodeLook Contrast()
    {
        var look = Night();
        look.Back = "#000000";
        look.Text = "#FFFFFF";
        look.Roles["Comment"] = Paint("#9AA0A6", italic: true);
        look.Roles["Key"] = Paint("#00E5FF");
        look.Roles["Value"] = Paint("#FFE082");
        look.Roles["String"] = Paint("#FFAB40");
        look.Roles["Number"] = Paint("#69F0AE");
        look.Roles["Keyword"] = Paint("#EA80FC", bold: true);
        look.Roles["Tag"] = Paint("#40C4FF");
        look.Roles["Heading"] = Paint("#FFFFFF", bold: true);
        look.Roles["Punct"] = Paint("#B0BEC5");
        return look;
    }

    public static string[] RolesFor(string? lang) => (lang ?? "") switch
    {
        "yaml" => ["Comment", "Key", "Value", "String", "Number", "Keyword", "Punct"],
        "json" => ["Comment", "Key", "String", "Number", "Keyword", "Punct"],
        "xml" or "html" => ["Comment", "Tag", "Key", "String"],
        "md" => ["Heading", "Key", "String", "Comment", "Keyword"],
        "css" => ["Comment", "Key", "Value", "String", "Number", "Tag", "Keyword", "Punct"],
        "props" or "toml" => ["Comment", "Key", "Value", "String", "Number", "Keyword", "Punct"],
        _ => RoleIds
    };

    public static bool UsesGameInk(string? lang) => (lang ?? "") is
        "" or "text" or "yaml" or "json" or "skript" or "mcfunction" or "props" or "toml";

    public static string RoleTitle(string id) => id switch
    {
        "Comment" => "Комментарий",
        "Key" => "Ключ",
        "Value" => "Значение",
        "String" => "Строка",
        "Number" => "Число",
        "Keyword" => "Слово языка",
        "Tag" => "Тег",
        "Heading" => "Заголовок",
        "Punct" => "Знак",
        _ => id
    };

    public static string RoleHint(string id) => id switch
    {
        "Comment" => "Серые строки с решёткой. Число внутри комментария тоже остаётся комментарием.",
        "Key" => "Имя до двоеточия, например click-cooldown-ms.",
        "Value" => "Текст после двоеточия без кавычек, например menu.",
        "String" => "Текст в кавычках. Цвет самой игры сюда не входит.",
        "Number" => "Числа в коде, например 200. В комментарии число не красится отдельно.",
        "Keyword" => "Слова языка: true, false, null и похожие.",
        "Tag" => "Теги XML и HTML.",
        "Heading" => "Заголовки Markdown.",
        "Punct" => "Двоеточие, знак списка и похожие знаки.",
        _ => "Цвет этой части кода."
    };

    public static bool HasGradient(CodeLook look)
    {
        if (!string.IsNullOrWhiteSpace(look.Back2))
            return true;
        foreach (var paint in look.Roles.Values)
        {
            if (!string.IsNullOrWhiteSpace(paint.Color2))
                return true;
        }
        return false;
    }

    public static bool TryColor(string? text, out Color color)
    {
        color = Colors.White;
        string raw = (text ?? "").Trim();
        if (raw.StartsWith('#'))
            raw = raw[1..];
        if (raw.Length != 6)
            return false;
        if (!byte.TryParse(raw[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r))
            return false;
        if (!byte.TryParse(raw[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g))
            return false;
        if (!byte.TryParse(raw[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
            return false;
        color = Color.FromRgb(r, g, b);
        return true;
    }

    public static string Hex(Color color) =>
        "#" + color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2");

    public static Brush BrushOf(CodePaint paint, double angle = 0)
    {
        if (!TryColor(paint.Color, out var a))
            a = Colors.White;
        if (TryColor(paint.Color2, out var b) && !string.IsNullOrWhiteSpace(paint.Color2))
        {
            var brush = new LinearGradientBrush(a, b, angle);
            brush.Freeze();
            return brush;
        }

        var solid = new SolidColorBrush(a);
        solid.Freeze();
        return solid;
    }

    public static Brush BackBrush(CodeLook look)
    {
        if (!TryColor(look.Back, out var a))
            a = Color.FromRgb(0x0C, 0x0E, 0x12);
        if (TryColor(look.Back2, out var b) && !string.IsNullOrWhiteSpace(look.Back2))
        {
            var brush = new LinearGradientBrush(a, b, look.BackAngle);
            brush.Freeze();
            return brush;
        }

        var solid = new SolidColorBrush(a);
        solid.Freeze();
        return solid;
    }

    public static Brush TextBrush(CodeLook look)
    {
        if (!TryColor(look.Text, out var color))
            color = Color.FromRgb(0xEC, 0xEF, 0xF3);
        var solid = new SolidColorBrush(color);
        solid.Freeze();
        return solid;
    }

    public static void SelfCheck()
    {
        if (!TryColor("#7EC8E3", out var key) || key.R != 0x7E)
            throw new InvalidOperationException("look color");
        var yaml = Night();
        if (yaml.Wrap)
            throw new InvalidOperationException("look wrap");
        if (yaml.Role("Comment").Color.Equals(yaml.Role("Key").Color, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("look yaml roles");
        if (yaml.Role("Key").Color.Equals(yaml.Role("Value").Color, StringComparison.OrdinalIgnoreCase)
            || yaml.Role("Value").Color.Equals(yaml.Role("Number").Color, StringComparison.OrdinalIgnoreCase)
            || yaml.Role("Comment").Color.Equals(yaml.Role("Number").Color, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("look yaml palette");
        var keyLine = CodeYamlPaint.Parts("  click-cooldown-ms: 200");
        if (keyLine.Count < 3 || keyLine[0].Role != "Key" || keyLine[1].Role != "Punct" || keyLine[2].Role != "Number")
            throw new InvalidOperationException("look yaml paint");
        if (CodeYamlPaint.Parts("flag: true")[^1].Role != "Keyword" || CodeYamlPaint.Parts("name: \"hi\"")[^1].Role != "String")
            throw new InvalidOperationException("look yaml value");
        if (CodeYamlPaint.Parts("menu-no-permission: \"<gradient:#ff5555:#ffaa00>Нет</gradient>\"")[^1].Role != "String")
            throw new InvalidOperationException("look yaml quoted");
        if (CodeYamlPaint.CommentNumberIsComment("# пауза 200 мс") == false)
            throw new InvalidOperationException("look yaml comment number");
        if (CodeYamlPaint.CommentNumberIsComment("# Звук, если не хватает монет (SOUND:volume:pitch)") == false)
            throw new InvalidOperationException("look yaml comment tail");
        if (RolesFor("yaml").Contains("Tag") || !RolesFor("yaml").Contains("Key"))
            throw new InvalidOperationException("look yaml roles ui");
        if (!UsesGameInk("yaml") || UsesGameInk("cs"))
            throw new InvalidOperationException("look game ink");
    }

    static CodeLookBook Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var book = JsonSerializer.Deserialize<CodeLookBook>(File.ReadAllText(FilePath), Json);
                if (book?.Common != null)
                {
                    Normalize(book.Common);
                    book.ByLang ??= new Dictionary<string, CodeLook>(StringComparer.OrdinalIgnoreCase);
                    return book;
                }
            }
        }
        catch
        {
            // Битый файл: вернём ночной вид.
        }

        return new CodeLookBook { Common = Night() };
    }

    static void Merge(CodeLook into, CodeLook extra)
    {
        if (!string.IsNullOrWhiteSpace(extra.Font))
            into.Font = extra.Font;
        if (extra.Size >= 10)
            into.Size = extra.Size;
        into.Wrap = extra.Wrap;
        into.GameInk = extra.GameInk;
        if (!string.IsNullOrWhiteSpace(extra.Back))
            into.Back = extra.Back;
        into.Back2 = extra.Back2 ?? "";
        into.BackAngle = extra.BackAngle;
        if (!string.IsNullOrWhiteSpace(extra.Text))
            into.Text = extra.Text;
        if (extra.Roles == null)
            return;
        foreach (var pair in extra.Roles)
            into.Roles[pair.Key] = pair.Value.Clone();
    }

    static void Normalize(CodeLook look)
    {
        look.Font = string.IsNullOrWhiteSpace(look.Font) ? "Cascadia Mono" : look.Font.Trim();
        look.Size = Math.Clamp(look.Size <= 0 ? 14 : look.Size, 10, 36);
        look.Back = CleanHex(look.Back, "#0C0E12");
        look.Back2 = string.IsNullOrWhiteSpace(look.Back2) ? "" : CleanHex(look.Back2, "");
        look.Text = CleanHex(look.Text, "#ECEFF3");
        look.BackAngle = Math.Clamp(look.BackAngle, 0, 360);
        look.Roles ??= new Dictionary<string, CodePaint>(StringComparer.OrdinalIgnoreCase);
        var night = Night();
        foreach (string id in RoleIds)
        {
            if (!look.Roles.TryGetValue(id, out var paint) || paint == null)
                look.Roles[id] = night.Role(id).Clone();
            else
            {
                paint.Color = CleanHex(paint.Color, night.Role(id).Color);
                paint.Color2 = string.IsNullOrWhiteSpace(paint.Color2) ? "" : CleanHex(paint.Color2, "");
            }
        }
    }

    static string CleanHex(string? text, string fallback) =>
        TryColor(text, out var color) ? Hex(color) : fallback;

    static CodePaint Paint(string color, bool bold = false, bool italic = false) => new()
    {
        Color = color,
        Bold = bold,
        Italic = italic
    };
}

/// <summary>Разбор строки YAML: комментарий, ключ, значение, число.</summary>
static class CodeYamlPaint
{
    public static List<string> Roles(string text)
    {
        var found = new List<string>();
        foreach (string line in (text ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            foreach (var part in Parts(line))
            {
                if (!found.Contains(part.Role))
                    found.Add(part.Role);
            }
        }

        return found;
    }

    public static bool CommentNumberIsComment(string line)
    {
        var parts = Parts(line);
        return parts.Count == 1 && parts[0].Role == "Comment";
    }

    public static List<(int At, int Len, string Role)> Parts(string line)
    {
        var parts = new List<(int At, int Len, string Role)>();
        if (string.IsNullOrEmpty(line))
            return parts;
        int comment = CommentAt(line);
        int workEnd = comment >= 0 ? comment : line.Length;
        int i = 0;
        while (i < workEnd && char.IsWhiteSpace(line[i]))
            i++;
        if (i < workEnd && line[i] == '-')
        {
            parts.Add((i, 1, "Punct"));
            i++;
            while (i < workEnd && char.IsWhiteSpace(line[i]))
                i++;
        }

        int colon = ColonAt(line, i, workEnd);
        if (colon > i)
        {
            int keyEnd = colon;
            while (keyEnd > i && char.IsWhiteSpace(line[keyEnd - 1]))
                keyEnd--;
            if (keyEnd > i)
                parts.Add((i, keyEnd - i, "Key"));
            parts.Add((colon, 1, "Punct"));
            int v = colon + 1;
            while (v < workEnd && char.IsWhiteSpace(line[v]))
                v++;
            if (v < workEnd)
                parts.Add((v, workEnd - v, ValueRole(line[v..workEnd].Trim())));
        }
        else if (i < workEnd)
        {
            parts.Add((i, workEnd - i, ValueRole(line[i..workEnd].Trim())));
        }

        if (comment >= 0)
            parts.Add((comment, line.Length - comment, "Comment"));
        return parts;
    }

    static string ValueRole(string value)
    {
        if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
            return "String";
        if (value is "true" or "false" or "null" or "yes" or "no" or "on" or "off"
            or "True" or "False" or "Null" or "YES" or "NO")
            return "Keyword";
        if (IsNumber(value))
            return "Number";
        return "Value";
    }

    static bool IsNumber(string value)
    {
        if (value.Length == 0)
            return false;
        int i = value[0] == '-' ? 1 : 0;
        if (i >= value.Length)
            return false;
        bool dot = false;
        for (; i < value.Length; i++)
        {
            if (value[i] == '.' && !dot)
            {
                dot = true;
                continue;
            }

            if (!char.IsDigit(value[i]))
                return false;
        }

        return true;
    }

    static int CommentAt(string line)
    {
        bool dq = false, sq = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (!sq && c == '"' && (i == 0 || line[i - 1] != '\\'))
                dq = !dq;
            else if (!dq && c == '\'')
                sq = !sq;
            else if (!dq && !sq && c == '#' && (i == 0 || char.IsWhiteSpace(line[i - 1])))
                return i;
        }

        return -1;
    }

    static int ColonAt(string line, int start, int end)
    {
        bool dq = false, sq = false;
        for (int i = start; i < end; i++)
        {
            char c = line[i];
            if (!sq && c == '"' && (i == 0 || line[i - 1] != '\\'))
                dq = !dq;
            else if (!dq && c == '\'')
                sq = !sq;
            else if (!dq && !sq && c == ':')
                return i;
        }

        return -1;
    }
}
