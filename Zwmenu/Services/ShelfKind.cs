namespace Zwmenu.Services;

/// <summary>Тип файла для круглых полок. Папки живут отдельно, слева.</summary>
static class ShelfKind
{
    public static readonly string[] TypeOrder =
    [
        "image", "gif", "video", "music", "yaml", "text", "app", "zip", "file"
    ];

    public static string Of(ShelfEntry entry)
    {
        if (entry.Ghost)
            return "ghost";
        if (!entry.Ghost && entry.Launch.Length > 0 && Directory.Exists(entry.Launch))
            return "folder";
        return OfName(entry.Name, entry.Photo);
    }

    public static string OfName(string name, bool photo = false)
    {
        string ext = Path.GetExtension(name);
        if (ext.Equals(".gif", StringComparison.OrdinalIgnoreCase))
            return "gif";
        if (photo || Is(ext, ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".tif", ".tiff", ".jfif", ".ico"))
            return "image";
        if (Is(ext, ".mp3", ".wav", ".flac", ".ogg", ".m4a", ".aac", ".wma"))
            return "music";
        if (Is(ext, ".mp4", ".mkv", ".avi", ".mov", ".webm", ".wmv"))
            return "video";
        if (Is(ext, ".yml", ".yaml", ".toml"))
            return "yaml";
        if (Is(ext, ".txt", ".md", ".log", ".json", ".xml", ".csv", ".ini", ".cfg", ".properties", ".rtf", ".pdf", ".doc", ".docx"))
            return "text";
        if (Is(ext, ".exe", ".bat", ".cmd", ".lnk", ".msi", ".ps1", ".com", ".jar", ".apk"))
            return "app";
        if (Is(ext, ".zip", ".rar", ".7z", ".tar", ".gz"))
            return "zip";
        return "file";
    }

    public static string Title(string kind) => kind switch
    {
        "image" => "Картинки",
        "gif" => "Гифки",
        "video" => "Видео",
        "music" => "Музыка",
        "yaml" => "YAML",
        "text" => "Текст",
        "app" => "Программы",
        "zip" => "Архивы",
        "folder" => "Папки",
        "ghost" => "Значки",
        _ => "Файлы"
    };

    public static string Glyph(string kind) => kind switch
    {
        "image" => "\uEB9F",
        "gif" => "GIF",
        "video" => "\uE768",
        "music" => "\uE8D6",
        "yaml" => "YAML",
        "text" => "T",
        "app" => "\uE943",
        "zip" => "\uE8F1",
        "folder" => "\uE8B7",
        _ => "\uE8A5"
    };

    public static void SelfCheck()
    {
        if (OfName("a.png") != "image" || OfName("loop.gif") != "gif")
            throw new InvalidOperationException("картинка и гиф разъехались");
        if (OfName("song.mp3") != "music" || OfName("clip.mp4") != "video")
            throw new InvalidOperationException("музыка или видео");
        if (OfName("server.yml") != "yaml" || OfName("note.txt") != "text")
            throw new InvalidOperationException("yaml или текст");
        if (OfName("Cursor.lnk") != "app" || OfName("pack.zip") != "zip")
            throw new InvalidOperationException("программа или архив");
        string dir = Path.Combine(Path.GetTempPath(), "zwmenu kind " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var folder = new ShelfEntry(dir, Path.GetFileName(dir), 1, false, dir, "", false);
            if (Of(folder) != "folder")
                throw new InvalidOperationException("папка не узнана");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* проверка закончена */ }
        }
    }

    static bool Is(string ext, params string[] known)
    {
        foreach (string item in known)
        {
            if (ext.Equals(item, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
