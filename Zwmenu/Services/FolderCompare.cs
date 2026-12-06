using System.IO.Compression;
using System.Text;

namespace Zwmenu.Services;

/// <summary>
/// Сравнение двух папок по содержимому. Одинаковый файл с разным временем не считается новее.
/// У jar сверяются файлы внутри, у текста можно показать другую строку.
/// </summary>
static class FolderCompare
{
    const long HashCap = 32L * 1024 * 1024;
    const int MaxFiles = 80_000;
    const int MaxDepth = 40;
    const int MaxZip = 4_000;
    const int MaxText = 1_000_000;

    public enum Kind
    {
        Same,
        TimeOnly,
        OnlyLeft,
        OnlyRight,
        NewerLeft,
        NewerRight,
        Unknown
    }

    public sealed class ZipItem
    {
        public string Name = "";
        public uint Crc;
        public long Size;
    }

    public sealed class FileRow
    {
        public string Rel = "";
        public long Size;
        public long Ticks;
        public ulong Hash;
        public bool Hashed;
        public bool Huge;
        public bool Unread;
        public ZipItem[]? Zip;
    }

    public sealed class Tree
    {
        public List<FileRow> Files = new();
        public string Error = "";
        public int Unread;
    }

    public sealed class Hit
    {
        public string Title = "";
        public Kind Kind;
        public FileRow? Left;
        public FileRow? Right;
        public string Entry = "";
        public bool Text;
        public string Note = "";
    }

    public static Tree Scan(string root, CancellationToken cancel, Action<string>? progress, Func<bool>? alive = null)
    {
        var tree = new Tree();
        string fullRoot;
        try { fullRoot = Path.GetFullPath(root); }
        catch
        {
            tree.Error = "Путь не читается";
            return tree;
        }

        if (!Directory.Exists(fullRoot))
        {
            tree.Error = "Папка не найдена";
            return tree;
        }

        var pending = new List<FileRow>();
        var stack = new Stack<(string Full, string Rel, int Depth)>();
        stack.Push((fullRoot, "", 0));
        int seen = 0;
        while (stack.Count > 0)
        {
            if (cancel.IsCancellationRequested || (alive != null && !alive()))
            {
                tree.Error = "Остановлено";
                return tree;
            }

            var (dir, rel, depth) = stack.Pop();
            if (depth > MaxDepth)
                continue;
            IEnumerable<string> children;
            try { children = Directory.EnumerateFileSystemEntries(dir); }
            catch
            {
                tree.Unread++;
                continue;
            }

            foreach (string child in children)
            {
                if (++seen > MaxFiles)
                {
                    tree.Error = "Слишком много файлов";
                    return tree;
                }

                string name = Path.GetFileName(child);
                if (name.Length == 0)
                    continue;
                string childRel = rel.Length == 0 ? name : rel + "/" + name;
                FileAttributes attr;
                try { attr = File.GetAttributes(child); }
                catch
                {
                    tree.Unread++;
                    tree.Files.Add(new FileRow { Rel = childRel.Replace('\\', '/'), Unread = true });
                    continue;
                }

                if ((attr & FileAttributes.ReparsePoint) != 0)
                    continue;
                if ((attr & FileAttributes.Directory) != 0)
                {
                    if (name.Equals(".git", StringComparison.OrdinalIgnoreCase))
                        continue;
                    stack.Push((child, childRel, depth + 1));
                    continue;
                }

                var row = new FileRow { Rel = childRel.Replace('\\', '/') };
                try
                {
                    var info = new FileInfo(child);
                    row.Size = info.Length;
                    row.Ticks = info.LastWriteTimeUtc.Ticks;
                }
                catch
                {
                    row.Unread = true;
                    tree.Unread++;
                    tree.Files.Add(row);
                    continue;
                }

                if (LooksLikeZip(name) && row.Size is > 22 and < 400L * 1024 * 1024)
                    row.Zip = ReadZip(child);
                if (row.Zip == null && row.Size > HashCap)
                    row.Huge = true;
                else if (row.Zip == null)
                    pending.Add(row);
                tree.Files.Add(row);
                if (seen % 250 == 0)
                    progress?.Invoke("Смотрю файлы: " + seen);
            }
        }

        int hashed = 0;
        try
        {
            Parallel.ForEach(pending, new ParallelOptions
            {
                MaxDegreeOfParallelism = 4,
                CancellationToken = cancel
            }, row =>
            {
                if (alive != null && !alive())
                    return;
                string path = ToFull(fullRoot, row.Rel);
                try
                {
                    row.Hash = HashFile(path);
                    row.Hashed = true;
                }
                catch
                {
                    row.Unread = true;
                }

                int n = Interlocked.Increment(ref hashed);
                if (n % 80 == 0)
                    progress?.Invoke("Считаю содержимое: " + n);
            });
        }
        catch (OperationCanceledException)
        {
            tree.Error = "Остановлено";
            return tree;
        }

        tree.Unread += pending.Count(row => row.Unread);
        progress?.Invoke("Файлов: " + tree.Files.Count);
        return tree;
    }

    public static List<Hit> Diff(Tree left, Tree right)
    {
        var mapL = Index(left.Files);
        var mapR = Index(right.Files);
        var keys = new List<string>(mapL.Count + mapR.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in left.Files)
        {
            if (seen.Add(row.Rel))
                keys.Add(row.Rel);
        }

        foreach (var row in right.Files)
        {
            if (seen.Add(row.Rel))
                keys.Add(row.Rel);
        }

        keys.Sort(StringComparer.OrdinalIgnoreCase);
        var hits = new List<Hit>();
        foreach (string key in keys)
        {
            mapL.TryGetValue(key, out var a);
            mapR.TryGetValue(key, out var b);
            if (a == null && b == null)
                continue;
            if (a == null)
            {
                hits.Add(One(b!, Kind.OnlyRight));
                continue;
            }

            if (b == null)
            {
                hits.Add(One(a, Kind.OnlyLeft));
                continue;
            }

            if (a.Zip != null && b.Zip != null)
            {
                DiffZip(hits, a, b);
                continue;
            }

            var body = Body(a, b);
            hits.Add(Pair(a, b, "", body, IsTextName(a.Rel)));
        }

        return hits;
    }

    public static string Explain(string leftRoot, string? rightRoot, Hit hit, byte[]? rightBytes)
    {
        if (hit.Kind is Kind.OnlyLeft or Kind.OnlyRight)
            return hit.Kind == Kind.OnlyLeft
                ? "Этого файла нет во второй папке."
                : "Этого файла нет в первой папке.";
        if (!hit.Text)
            return hit.Note.Length > 0 ? hit.Note : "Содержимое разное.";
        string? leftText = hit.Left == null ? null : ReadText(leftRoot, hit.Left, hit.Entry);
        string? rightText = rightBytes != null
            ? TextOf(rightBytes)
            : hit.Right != null && rightRoot != null ? ReadText(rightRoot, hit.Right, hit.Entry) : null;
        if (leftText == null || rightText == null)
            return "Содержимое разное. Строки не показаны: файл не текстовый или слишком большой.";
        string[] a = Lines(leftText);
        string[] b = Lines(rightText);
        string diff = DiffLines(a, b);
        return diff.Length == 0 ? "Строки совпали." : diff;
    }

    public static string DiffLines(string[] left, string[] right)
    {
        int pre = 0;
        int max = Math.Min(left.Length, right.Length);
        while (pre < max && left[pre] == right[pre])
            pre++;
        int endL = left.Length;
        int endR = right.Length;
        while (endL > pre && endR > pre && left[endL - 1] == right[endR - 1])
        {
            endL--;
            endR--;
        }

        if (pre == endL && pre == endR)
            return "";
        int spanL = endL - pre;
        int spanR = endR - pre;
        if (spanL + spanR > 2_500)
            return "Отличий много. Первая разная строка: " + (pre + 1) + ".";

        var midL = left.AsSpan(pre, spanL).ToArray();
        var midR = right.AsSpan(pre, spanR).ToArray();
        var edits = Myers(midL, midR);
        var text = new StringBuilder();
        if (edits == null)
        {
            text.Append("Строка ").Append(pre + 1).AppendLine(".");
            if (spanL > 0)
                text.Append("здесь: ").AppendLine(TrimLine(midL[0]));
            if (spanR > 0)
                text.Append("там: ").AppendLine(TrimLine(midR[0]));
            return text.ToString().TrimEnd();
        }

        int shown = 0;
        int lineL = pre;
        int lineR = pre;
        int hunks = 0;
        foreach (var edit in edits)
        {
            if (edit.Op == '=')
            {
                lineL++;
                lineR++;
                continue;
            }

            if (hunks >= 12)
            {
                text.AppendLine("Дальше ещё есть отличия.");
                break;
            }

            hunks++;
            int no = edit.Op == '-' ? lineL + 1 : lineR + 1;
            if (shown == 0 || text.Length == 0)
                text.Append("Строка ").Append(no).AppendLine(".");
            text.Append(edit.Op == '-' ? "здесь: " : "там: ").AppendLine(TrimLine(edit.Text));
            shown++;
            if (edit.Op == '-')
                lineL++;
            else
                lineR++;
        }

        return text.ToString().TrimEnd();
    }

    public static byte[] Pack(Tree tree)
    {
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        writer.Write(tree.Error ?? "");
        writer.Write(tree.Unread);
        writer.Write(tree.Files.Count);
        foreach (var row in tree.Files)
        {
            byte flags = 0;
            if (row.Hashed) flags |= 2;
            if (row.Huge) flags |= 4;
            if (row.Zip != null) flags |= 8;
            if (row.Unread) flags |= 16;
            writer.Write(flags);
            writer.Write(row.Rel ?? "");
            writer.Write(row.Size);
            writer.Write(row.Ticks);
            if (row.Hashed)
                writer.Write(row.Hash);
            if (row.Zip != null)
            {
                writer.Write(row.Zip.Length);
                foreach (var item in row.Zip)
                {
                    writer.Write(item.Name ?? "");
                    writer.Write(item.Crc);
                    writer.Write(item.Size);
                }
            }
        }

        writer.Flush();
        return ms.ToArray();
    }

    public static Tree Unpack(byte[] data)
    {
        using var ms = new MemoryStream(data, writable: false);
        using var reader = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);
        var tree = new Tree
        {
            Error = reader.ReadString(),
            Unread = reader.ReadInt32()
        };
        int count = reader.ReadInt32();
        if (count < 0 || count > MaxFiles)
            throw new InvalidDataException("count");
        tree.Files = new List<FileRow>(count);
        for (int i = 0; i < count; i++)
        {
            byte flags = reader.ReadByte();
            var row = new FileRow
            {
                Rel = reader.ReadString(),
                Size = reader.ReadInt64(),
                Ticks = reader.ReadInt64(),
                Hashed = (flags & 2) != 0,
                Huge = (flags & 4) != 0,
                Unread = (flags & 16) != 0
            };
            if (row.Hashed)
                row.Hash = reader.ReadUInt64();
            if ((flags & 8) != 0)
            {
                int n = reader.ReadInt32();
                if (n < 0 || n > MaxZip)
                    throw new InvalidDataException("zip");
                row.Zip = new ZipItem[n];
                for (int z = 0; z < n; z++)
                {
                    row.Zip[z] = new ZipItem
                    {
                        Name = reader.ReadString(),
                        Crc = reader.ReadUInt32(),
                        Size = reader.ReadInt64()
                    };
                }
            }

            tree.Files.Add(row);
        }

        return tree;
    }

    public static string ToFull(string root, string rel)
    {
        string full = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
        string baseDir = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase) && !full.Equals(baseDir.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("path");
        return full;
    }

    public static void SelfCheck()
    {
        ulong empty = Hash(ReadOnlySpan<byte>.Empty);
        if (empty != 0xEF46DB3751D8E999UL)
            throw new InvalidOperationException("пустой хеш");
        byte[] hello = "hello"u8.ToArray();
        if (Hash(hello) != HashFileBytes(hello))
            throw new InvalidOperationException("хеш файла");
        var chunked = new Xx();
        chunked.Update(hello.AsSpan(0, 2));
        chunked.Update(hello.AsSpan(2));
        if (chunked.Finish() != Hash(hello))
            throw new InvalidOperationException("хеш кусками");
        var wide = new byte[100];
        for (int i = 0; i < wide.Length; i++)
            wide[i] = (byte)(i * 3 + 1);
        var parts = new Xx();
        parts.Update(wide.AsSpan(0, 30));
        parts.Update(wide.AsSpan(30, 40));
        parts.Update(wide.AsSpan(70));
        if (parts.Finish() != Hash(wide))
            throw new InvalidOperationException("хеш длинный");

        string changed = DiffLines(new[] { "a", "b", "c" }, new[] { "a", "x", "c" });
        if (!changed.Contains('b') || !changed.Contains('x') || !changed.Contains("здесь") || !changed.Contains("там"))
            throw new InvalidOperationException("строка");
        if (DiffLines(new[] { "a", "c" }, new[] { "a", "b", "c" }).Contains('b') == false)
            throw new InvalidOperationException("вставка");
        if (DiffLines(new[] { "a" }, new[] { "a" }).Length != 0)
            throw new InvalidOperationException("одинаковые строки");

        string root = Path.Combine(Path.GetTempPath(), "zwmenu-cmp-" + Guid.NewGuid().ToString("N"));
        string other = root + "b";
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "src"));
            Directory.CreateDirectory(Path.Combine(other, "src"));
            File.WriteAllText(Path.Combine(root, "src", "A.java"), "class A {\n  int v = 1;\n}\n");
            File.WriteAllText(Path.Combine(other, "src", "A.java"), "class A {\n  int v = 2;\n}\n");
            var now = DateTime.UtcNow;
            File.SetLastWriteTimeUtc(Path.Combine(root, "src", "A.java"), now);
            File.SetLastWriteTimeUtc(Path.Combine(other, "src", "A.java"), now.AddHours(-4));
            File.WriteAllText(Path.Combine(root, "same.txt"), "one");
            File.WriteAllText(Path.Combine(other, "same.txt"), "one");
            File.SetLastWriteTimeUtc(Path.Combine(root, "same.txt"), now);
            File.SetLastWriteTimeUtc(Path.Combine(other, "same.txt"), now.AddHours(-5));
            WriteZip(Path.Combine(root, "p.jar"), "plugin.yml", "version: 1\n");
            WriteZip(Path.Combine(other, "p.jar"), "plugin.yml", "version: 2\n");
            var left = Scan(root, CancellationToken.None, null);
            var right = Scan(other, CancellationToken.None, null);
            if (left.Error.Length > 0 || right.Error.Length > 0 || left.Files.Count != 3)
                throw new InvalidOperationException("обход");
            var back = Unpack(Pack(left));
            if (back.Files.Count != left.Files.Count)
                throw new InvalidOperationException("пакет");
            var hits = Diff(left, right);
            if (!hits.Any(hit => hit.Title.Contains("A.java") && hit.Kind == Kind.NewerLeft))
                throw new InvalidOperationException("java");
            if (!hits.Any(hit => hit.Title.Contains("same.txt") && hit.Kind == Kind.TimeOnly))
                throw new InvalidOperationException("время");
            if (!hits.Any(hit => hit.Title.Contains("plugin.yml") && hit.Text))
                throw new InvalidOperationException("jar");
            var java = hits.First(hit => hit.Title.Contains("A.java"));
            string explained = Explain(root, other, java, null);
            if (!explained.Contains('1') || !explained.Contains('2'))
                throw new InvalidOperationException("пояснение");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* временная папка */ }
            try { Directory.Delete(other, true); } catch { /* временная папка */ }
        }
    }

    static void WriteZip(string path, string name, string text)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = zip.CreateEntry(name);
        using var stream = entry.Open();
        var bytes = Encoding.UTF8.GetBytes(text);
        stream.Write(bytes);
    }

    static Dictionary<string, FileRow> Index(List<FileRow> files)
    {
        var map = new Dictionary<string, FileRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in files)
            map[row.Rel] = row;
        return map;
    }

    static Hit One(FileRow row, Kind kind) => new()
    {
        Title = row.Rel,
        Kind = kind,
        Left = kind == Kind.OnlyLeft ? row : null,
        Right = kind == Kind.OnlyRight ? row : null,
        Text = false,
        Note = kind == Kind.OnlyLeft ? "Только в первой папке." : "Только во второй папке."
    };

    static void DiffZip(List<Hit> hits, FileRow left, FileRow right)
    {
        var mapL = ZipMap(left.Zip!);
        var mapR = ZipMap(right.Zip!);
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in left.Zip!)
        {
            if (seen.Add(item.Name))
                names.Add(item.Name);
        }

        foreach (var item in right.Zip!)
        {
            if (seen.Add(item.Name))
                names.Add(item.Name);
        }

        names.Sort(StringComparer.OrdinalIgnoreCase);
        bool any = false;
        foreach (string name in names)
        {
            mapL.TryGetValue(name, out var a);
            mapR.TryGetValue(name, out var b);
            if (a != null && b != null && a.Crc == b.Crc && a.Size == b.Size)
                continue;
            any = true;
            var hit = new Hit
            {
                Title = left.Rel + " → " + name,
                Left = left,
                Right = right,
                Entry = name,
                Text = IsTextName(name)
            };
            if (a == null)
                hit.Kind = Kind.OnlyRight;
            else if (b == null)
                hit.Kind = Kind.OnlyLeft;
            else
                hit.Kind = Newer(left.Ticks, right.Ticks);
            hit.Note = "Внутри архива.";
            hits.Add(hit);
        }

        if (!any)
        {
            hits.Add(new Hit
            {
                Title = left.Rel,
                Left = left,
                Right = right,
                Kind = TimeApart(left.Ticks, right.Ticks) ? Kind.TimeOnly : Kind.Same,
                Note = "Внутри архива всё совпало."
            });
        }
    }

    static Dictionary<string, ZipItem> ZipMap(ZipItem[] items)
    {
        var map = new Dictionary<string, ZipItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
            map[item.Name] = item;
        return map;
    }

    enum BodyState
    {
        Same,
        Different,
        Unknown
    }

    static Hit Pair(FileRow left, FileRow right, string entry, BodyState body, bool text)
    {
        var hit = new Hit
        {
            Title = entry.Length == 0 ? left.Rel : left.Rel + " → " + entry,
            Left = left,
            Right = right,
            Entry = entry,
            Text = text && body == BodyState.Different
        };
        if (left.Unread || right.Unread)
        {
            hit.Kind = Kind.Unknown;
            hit.Text = false;
            hit.Note = "Файл не прочитался.";
            return hit;
        }

        if (body == BodyState.Unknown)
        {
            hit.Kind = Kind.Unknown;
            hit.Text = false;
            hit.Note = "Крупный файл: размер совпал, содержимое не читал.";
            if (TimeApart(left.Ticks, right.Ticks))
                hit.Note = Newer(left.Ticks, right.Ticks) == Kind.NewerLeft
                    ? "Крупный файл. Время новее в первой папке, содержимое не читал."
                    : "Крупный файл. Время новее во второй папке, содержимое не читал.";
            return hit;
        }

        if (body == BodyState.Same)
        {
            hit.Kind = TimeApart(left.Ticks, right.Ticks) ? Kind.TimeOnly : Kind.Same;
            hit.Text = false;
            hit.Note = hit.Kind == Kind.TimeOnly
                ? "Содержимое одно и то же, отличается только время."
                : "Совпадает.";
            return hit;
        }

        hit.Kind = Newer(left.Ticks, right.Ticks);
        hit.Note = hit.Kind switch
        {
            Kind.NewerLeft => "Содержимое новее в первой папке.",
            Kind.NewerRight => "Содержимое новее во второй папке.",
            _ => "Содержимое разное, время почти одно."
        };
        return hit;
    }

    static BodyState Body(FileRow left, FileRow right)
    {
        if (left.Unread || right.Unread)
            return BodyState.Unknown;
        if (left.Size != right.Size)
            return BodyState.Different;
        if (left.Hashed && right.Hashed)
            return left.Hash == right.Hash ? BodyState.Same : BodyState.Different;
        if (left.Huge || right.Huge)
            return BodyState.Unknown;
        return BodyState.Unknown;
    }

    static Kind Newer(long leftTicks, long rightTicks)
    {
        long delta = leftTicks - rightTicks;
        long slack = TimeSpan.FromSeconds(2).Ticks;
        if (delta > slack)
            return Kind.NewerLeft;
        if (-delta > slack)
            return Kind.NewerRight;
        return Kind.Unknown;
    }

    static bool TimeApart(long leftTicks, long rightTicks) =>
        Math.Abs(leftTicks - rightTicks) > TimeSpan.FromSeconds(2).Ticks;

    static bool LooksLikeZip(string name)
    {
        string ext = Path.GetExtension(name);
        return ext.Equals(".jar", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".zip", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsTextName(string name)
    {
        string ext = Path.GetExtension(name);
        return ext.Equals(".java", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".kt", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".kts", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".cs", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".js", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ts", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".json", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".yml", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".yaml", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".txt", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".md", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".xml", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".properties", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".gradle", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".sk", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".mcfunction", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".lang", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".cfg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ini", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".toml", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".html", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".css", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".lua", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".py", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".mcmeta", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".csv", StringComparison.OrdinalIgnoreCase);
    }

    static ZipItem[]? ReadZip(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length < 22)
                return null;
            Span<byte> sig = stackalloc byte[2];
            if (stream.Read(sig) < 2 || sig[0] != 0x50 || sig[1] != 0x4B)
                return null;
            stream.Position = 0;
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            if (zip.Entries.Count > MaxZip)
                return null;
            var list = new List<ZipItem>(zip.Entries.Count);
            foreach (var entry in zip.Entries)
            {
                string name = entry.FullName.Replace('\\', '/');
                if (name.EndsWith('/'))
                    continue;
                list.Add(new ZipItem { Name = name, Crc = entry.Crc32, Size = entry.Length });
            }

            return list.ToArray();
        }
        catch
        {
            return null;
        }
    }

    static string? ReadText(string root, FileRow row, string entry)
    {
        try
        {
            string full = ToFull(root, row.Rel);
            byte[]? data = entry.Length == 0 ? ReadSmall(full) : ReadEntry(full, entry);
            return data == null ? null : TextOf(data);
        }
        catch
        {
            return null;
        }
    }

    public static byte[]? ReadLocal(string root, FileRow row, string entry)
    {
        string full = ToFull(root, row.Rel);
        return entry.Length == 0 ? ReadSmall(full) : ReadEntry(full, entry);
    }

    static byte[]? ReadSmall(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > MaxText)
            return null;
        return File.ReadAllBytes(path);
    }

    public static byte[]? ReadEntry(string path, string name)
    {
        if (name.Contains("..", StringComparison.Ordinal))
            return null;
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry(name);
        if (entry == null || entry.Length < 0 || entry.Length > MaxText)
            return null;
        using var stream = entry.Open();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    static string? TextOf(byte[] data)
    {
        int scan = Math.Min(data.Length, 8_000);
        for (int i = 0; i < scan; i++)
        {
            if (data[i] == 0)
                return null;
        }

        return Encoding.UTF8.GetString(data);
    }

    static string[] Lines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    static string TrimLine(string line) =>
        line.Length <= 180 ? line : line[..180];

    readonly struct Edit
    {
        public Edit(char op, string text)
        {
            Op = op;
            Text = text;
        }

        public char Op { get; }
        public string Text { get; }
    }

    static List<Edit>? Myers(string[] left, string[] right)
    {
        int n = left.Length;
        int m = right.Length;
        int max = n + m;
        if (max > 2_500)
            return null;
        int width = 2 * max + 1;
        int offset = max;
        var trace = new List<int[]>(max + 1);
        var v = new int[width];
        v[offset + 1] = 0;
        for (int d = 0; d <= max && d <= 900; d++)
        {
            for (int k = -d; k <= d; k += 2)
            {
                int x;
                if (k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1]))
                    x = v[offset + k + 1];
                else
                    x = v[offset + k - 1] + 1;
                int y = x - k;
                while (x < n && y < m && left[x] == right[y])
                {
                    x++;
                    y++;
                }

                v[offset + k] = x;
                if (x >= n && y >= m)
                {
                    trace.Add((int[])v.Clone());
                    return Walk(trace, left, right, offset);
                }
            }

            trace.Add((int[])v.Clone());
        }

        return null;
    }

    static List<Edit> Walk(List<int[]> trace, string[] left, string[] right, int offset)
    {
        var result = new List<Edit>();
        int x = left.Length;
        int y = right.Length;
        for (int d = trace.Count - 1; d >= 0; d--)
        {
            var v = trace[d];
            int k = x - y;
            int prevK;
            if (k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1]))
                prevK = k + 1;
            else
                prevK = k - 1;
            int prevX = d == 0 ? 0 : v[offset + prevK];
            int prevY = prevX - prevK;
            while (x > prevX && y > prevY)
            {
                result.Add(new Edit('=', left[x - 1]));
                x--;
                y--;
            }

            if (d == 0)
                break;
            if (x == prevX)
            {
                result.Add(new Edit('+', right[y - 1]));
                y--;
            }
            else
            {
                result.Add(new Edit('-', left[x - 1]));
                x--;
            }
        }

        result.Reverse();
        return result;
    }

    static ulong HashFile(string path)
    {
        var hash = new Xx();
        var buffer = new byte[64 * 1024];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            hash.Update(buffer.AsSpan(0, read));
        return hash.Finish();
    }

    static ulong HashFileBytes(byte[] data)
    {
        var hash = new Xx();
        hash.Update(data);
        return hash.Finish();
    }

    static ulong Hash(ReadOnlySpan<byte> data)
    {
        var hash = new Xx();
        hash.Update(data);
        return hash.Finish();
    }

    struct Xx
    {
        const ulong P1 = 0x9E3779B185EBCA87UL;
        const ulong P2 = 0xC2B2AE3D27D3B717UL;
        const ulong P3 = 0x165667B19E3779F9UL;
        const ulong P4 = 0x85EBCA77C2B2AE63UL;
        const ulong P5 = 0x27D4EB2F165667C5UL;

        ulong _a;
        ulong _b;
        ulong _c;
        ulong _d;
        bool _lanes;
        long _total;
        readonly byte[] _hold;
        int _holdN;

        public Xx()
        {
            _a = unchecked(P1 + P2);
            _b = P2;
            _c = 0;
            _d = unchecked(0UL - P1);
            _hold = new byte[32];
        }

        public void Update(ReadOnlySpan<byte> data)
        {
            _total += data.Length;
            if (_holdN > 0)
            {
                int take = Math.Min(32 - _holdN, data.Length);
                data.Slice(0, take).CopyTo(_hold.AsSpan(_holdN));
                _holdN += take;
                data = data.Slice(take);
                if (_holdN == 32)
                {
                    Consume(_hold);
                    _holdN = 0;
                }
            }

            while (data.Length >= 32)
            {
                Consume(data.Slice(0, 32));
                data = data.Slice(32);
            }

            if (data.Length > 0)
            {
                data.CopyTo(_hold.AsSpan(_holdN));
                _holdN += data.Length;
            }
        }

        public ulong Finish()
        {
            ulong h;
            if (_lanes)
            {
                h = Rotl(_a, 1) + Rotl(_b, 7) + Rotl(_c, 12) + Rotl(_d, 18);
                h = Merge(h, _a);
                h = Merge(h, _b);
                h = Merge(h, _c);
                h = Merge(h, _d);
            }
            else
                h = P5;

            h += (ulong)_total;
            int i = 0;
            while (i + 8 <= _holdN)
            {
                h ^= Round(0, Read64(_hold.AsSpan(i)));
                h = Rotl(h, 27) * P1 + P4;
                i += 8;
            }

            if (i + 4 <= _holdN)
            {
                h ^= Read32(_hold.AsSpan(i)) * P1;
                h = Rotl(h, 23) * P2 + P3;
                i += 4;
            }

            while (i < _holdN)
            {
                h ^= _hold[i] * P5;
                h = Rotl(h, 11) * P1;
                i++;
            }

            h ^= h >> 33;
            h *= P2;
            h ^= h >> 29;
            h *= P3;
            h ^= h >> 32;
            return h;
        }

        void Consume(ReadOnlySpan<byte> block)
        {
            _lanes = true;
            _a = Round(_a, Read64(block));
            _b = Round(_b, Read64(block.Slice(8)));
            _c = Round(_c, Read64(block.Slice(16)));
            _d = Round(_d, Read64(block.Slice(24)));
        }

        static ulong Round(ulong acc, ulong input)
        {
            acc += input * P2;
            acc = Rotl(acc, 31);
            acc *= P1;
            return acc;
        }

        static ulong Merge(ulong acc, ulong val)
        {
            acc ^= Round(0, val);
            return acc * P1 + P4;
        }

        static ulong Rotl(ulong value, int bits) => (value << bits) | (value >> (64 - bits));

        static ulong Read64(ReadOnlySpan<byte> data) =>
            System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(data);

        static ulong Read32(ReadOnlySpan<byte> data) =>
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data);
    }
}
