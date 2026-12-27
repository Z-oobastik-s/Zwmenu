namespace Zwmenu.Services;

/// <summary>Какие файлы открывает редактор и на каком языке их читать.</summary>
public static class CodeFiles
{
    static readonly Dictionary<string, string> Lang = new(StringComparer.OrdinalIgnoreCase)
    {
        [".json"] = "json",
        [".jsonc"] = "json",
        [".json5"] = "json",
        [".mcmeta"] = "json",
        [".bbmodel"] = "json",
        [".yml"] = "yaml",
        [".yaml"] = "yaml",
        [".xml"] = "xml",
        [".svg"] = "xml",
        [".csproj"] = "xml",
        [".props"] = "xml",
        [".targets"] = "xml",
        [".config"] = "xml",
        [".plist"] = "xml",
        [".xaml"] = "xml",
        [".md"] = "md",
        [".markdown"] = "md",
        [".properties"] = "props",
        [".ini"] = "props",
        [".cfg"] = "props",
        [".conf"] = "props",
        [".env"] = "props",
        [".toml"] = "toml",
        [".bat"] = "bat",
        [".cmd"] = "bat",
        [".ps1"] = "ps",
        [".psm1"] = "ps",
        [".psd1"] = "ps",
        [".vbs"] = "text",
        [".wsf"] = "text",
        [".ahk"] = "text",
        [".reg"] = "text",
        [".sh"] = "text",
        [".iss"] = "text",
        [".nsi"] = "text",
        [".lua"] = "lua",
        [".kts"] = "kotlin",
        [".kt"] = "kotlin",
        [".gradle"] = "kotlin",
        [".java"] = "java",
        [".cs"] = "cs",
        [".js"] = "js",
        [".ts"] = "js",
        [".jsx"] = "js",
        [".tsx"] = "js",
        [".css"] = "css",
        [".scss"] = "css",
        [".less"] = "css",
        [".html"] = "html",
        [".htm"] = "html",
        [".py"] = "py",
        [".sql"] = "sql",
        [".sk"] = "skript",
        [".mcfunction"] = "mcfunction",
        [".lang"] = "props",
        [".txt"] = "text",
        [".log"] = "text",
        [".csv"] = "text",
        [".tsv"] = "text",
        [".gitignore"] = "text",
        [".editorconfig"] = "props",
        [".dockerignore"] = "text",
        [".sln"] = "text",
        [".http"] = "text",
        [".schem"] = "schem",
        [".schematic"] = "schem",
        [".litematic"] = "litematic"
    };

    static readonly HashSet<string> Bare = new(StringComparer.OrdinalIgnoreCase)
    {
        "Dockerfile", "Makefile", "LICENSE", "README", "gradlew"
    };

    public static IReadOnlyCollection<string> Extensions => Lang.Keys;

    public static bool IsSchematic(string path)
    {
        string lang = LanguageOf(path);
        return lang is "schem" or "litematic";
    }

    /// <summary>Известное расширение. Полка открывает только такие.</summary>
    public static bool CanOpen(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return false;
        return LanguageOf(path).Length > 0;
    }

    /// <summary>Редактор берёт известные типы и любой файл, который похож на текст.</summary>
    public static bool CanEdit(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return false;
        if (LanguageOf(path).Length > 0)
            return true;
        return LooksLikeText(path);
    }

    public static string LanguageOf(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        string name = Path.GetFileName(path);
        if (Bare.Contains(name))
            return "text";
        string ext = Path.GetExtension(path);
        if (ext.Length == 0 && name.StartsWith('.'))
            ext = name;
        return Lang.TryGetValue(ext, out string? lang) ? lang : "";
    }

    public static string Resolve(string path)
    {
        string lang = LanguageOf(path);
        if (lang.Length > 0)
            return lang;
        return File.Exists(path) && LooksLikeText(path) ? "text" : "";
    }

    public static bool LooksLikeText(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length == 0)
                return true;
            int take = (int)Math.Min(8192, stream.Length);
            byte[] buf = new byte[take];
            int got = stream.Read(buf, 0, take);
            if (got <= 0)
                return true;
            int odd = 0;
            for (int i = 0; i < got; i++)
            {
                byte b = buf[i];
                if (b == 0)
                    return false;
                if (b < 9 || (b > 13 && b < 32))
                    odd++;
            }
            return odd * 20 < got;
        }
        catch
        {
            return false;
        }
    }

    public static string CommentOf(string lang) => lang switch
    {
        "yaml" or "props" or "toml" or "py" or "ps" or "skript" or "mcfunction" => "# ",
        "bat" => "rem ",
        "sql" => "",
        "xml" or "html" or "md" => "",
        "json" => "// ",
        _ => "// "
    };

    public static string TitleOf(string lang) => lang switch
    {
        "json" => "JSON",
        "yaml" => "YAML",
        "xml" => "XML",
        "md" => "Markdown",
        "props" => "Параметры",
        "toml" => "TOML",
        "bat" => "Пакетный файл",
        "ps" => "PowerShell",
        "kotlin" => "Kotlin",
        "java" => "Java",
        "cs" => "C sharp",
        "js" => "JavaScript",
        "css" => "CSS",
        "html" => "HTML",
        "py" => "Python",
        "lua" => "Lua",
        "sql" => "SQL",
        "skript" => "Skript",
        "mcfunction" => "Команда Minecraft",
        "schem" => "Схема",
        "litematic" => "Litematica",
        _ => "Текст"
    };
}
