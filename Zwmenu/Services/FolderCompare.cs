using System.IO.Compression;
using System.Text;

namespace Zwmenu.Services;

/// <summary>
/// Сравнение и синхронизация двух папок.
/// Одинаковое содержимое с разным временем не трогаем.
/// Нет файла: копируем с той стороны, где он есть.
/// Разное содержимое: синхронизация берёт версию «Здесь» (этот компьютер),
/// если размер или дата явно тянут в другую сторону, берём ту.
/// Непрочитанное в синк не идёт и показывается отдельно.
/// У jar смотрим записи внутри. В списке корень это одна строка. Сборка, gradle и git не входят.
/// </summary>
static class FolderCompare
{
    const long HashCap = 32L * 1024 * 1024;
    const int MaxFiles = 80_000;
    const int MaxDepth = 40;
    const int MaxZip = 4_000;
    const int MaxText = 1_000_000;
    const int FileListCap = 8;

    // Служебные папки не сравниваем: сборка, кэш и git.
    static readonly HashSet<string> SkipDir = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".gradle", ".github", ".idea", ".vs", ".vscode", ".kotlin",
        "node_modules", "build", "bin", "obj", "out", "target", "dist"
    };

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

    public sealed class Bundle
    {
        public string Path = "";
        public string Rel = "";
        public bool Folder;
        public Kind Kind;
        public int Files;
        public string Meta = "";
        public string Note = "";
        public string Label = "";
        public Hit? File;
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
                name = NormName(name);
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
                    if (SkipDir.Contains(name))
                        continue;
                    stack.Push((child, childRel, depth + 1));
                    continue;
                }

                if (JunkFile(name))
                    continue;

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

    public static bool Noise(Hit hit)
    {
        string path = Place(hit);
        return path.Length == 0 || JunkPath(path);
    }

    public static List<Bundle> Fold(List<Hit> hits, bool showSame)
    {
        var into = new List<Bundle>();
        FoldInto(hits, "", showSame, into);
        into.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
        return into;
    }

    static void FoldInto(List<Hit> hits, string prefix, bool showSame, List<Bundle> into)
    {
        var groups = new Dictionary<string, List<Hit>>(StringComparer.OrdinalIgnoreCase);
        var files = new List<Hit>();
        foreach (var hit in hits)
        {
            string path = Place(hit);
            if (path.Length == 0 || JunkPath(path))
                continue;
            string rest;
            if (prefix.Length == 0)
                rest = path;
            else if (path.Equals(prefix, StringComparison.OrdinalIgnoreCase))
                rest = "";
            else if (path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
                rest = path[(prefix.Length + 1)..];
            else
                continue;

            if (rest.Length == 0)
            {
                files.Add(hit);
                continue;
            }

            int slash = rest.IndexOf('/');
            if (slash < 0)
            {
                files.Add(hit);
                continue;
            }

            string seg = rest[..slash];
            if (!groups.TryGetValue(seg, out var list))
            {
                list = new List<Hit>();
                groups[seg] = list;
            }

            list.Add(hit);
        }

        EmitFiles(files, prefix, showSame, groups.Count > 0, into);
        foreach (var pair in groups)
        {
            string dir = prefix.Length == 0 ? pair.Key : prefix + "/" + pair.Key;
            var kind = Uniform(pair.Value);
            if (prefix.Length == 0)
            {
                if (kind == null)
                    into.Add(MixedFrom(dir, pair.Value));
                else if (!(Quiet(kind.Value) && !showSame))
                    into.Add(DirBundle(dir, kind.Value, pair.Value, true));
                continue;
            }

            if (kind == null)
            {
                FoldInto(pair.Value, dir, showSame, into);
                continue;
            }

            if (Quiet(kind.Value) && !showSame)
                continue;
            into.Add(DirBundle(dir, kind.Value, pair.Value, true));
        }
    }

    static Bundle MixedFrom(string dir, List<Hit> hits)
    {
        int onlyL = 0, onlyR = 0, takeL = 0, takeR = 0, skip = 0;
        foreach (var hit in hits)
        {
            switch (hit.Kind)
            {
                case Kind.OnlyLeft: onlyL++; break;
                case Kind.OnlyRight: onlyR++; break;
                case Kind.NewerLeft: takeL++; break;
                case Kind.NewerRight: takeR++; break;
                case Kind.Same:
                case Kind.TimeOnly:
                    break;
                default:
                    skip++;
                    break;
            }
        }

        return MixedBundle(dir, onlyL, onlyR, takeL, takeR, skip, beside: false);
    }

    static void EmitFiles(List<Hit> files, string prefix, bool showSame, bool beside, List<Bundle> into)
    {
        if (files.Count == 0)
            return;
        int here = 0, there = 0, other = 0;
        bool newerL = false, newerR = false;
        foreach (var hit in files)
        {
            switch (hit.Kind)
            {
                case Kind.Same:
                case Kind.TimeOnly:
                    break;
                case Kind.OnlyLeft:
                    here++;
                    break;
                case Kind.NewerLeft:
                    here++;
                    newerL = true;
                    break;
                case Kind.OnlyRight:
                    there++;
                    break;
                case Kind.NewerRight:
                    there++;
                    newerR = true;
                    break;
                default:
                    other++;
                    break;
            }
        }

        int live = here + there + other;
        if (live == 0)
        {
            if (!showSame || beside)
                return;
            if (files.Count > FileListCap)
            {
                var quietKind = files.Any(hit => hit.Kind == Kind.TimeOnly) ? Kind.TimeOnly : Kind.Same;
                into.Add(DirBundle(prefix, quietKind, files, true));
                return;
            }
        }

        var map = new Dictionary<string, List<Hit>>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var hit in files)
        {
            string name = Tail(hit, prefix);
            if (!map.TryGetValue(name, out var list))
            {
                list = new List<Hit>();
                map[name] = list;
                order.Add(name);
            }

            list.Add(hit);
        }

        var rows = new List<Bundle>();
        foreach (var name in order)
        {
            var list = map[name];
            string path = prefix.Length == 0 ? name : prefix + "/" + name;
            if (list.Count == 1)
            {
                var hit = list[0];
                if (Quiet(hit.Kind) && !showSame)
                    continue;
                rows.Add(new Bundle
                {
                    Path = hit.Title,
                    Rel = path,
                    Folder = false,
                    Kind = hit.Kind,
                    Files = 1,
                    Note = hit.Note,
                    File = hit
                });
                continue;
            }

            var kind = Uniform(list);
            if (kind == null)
            {
                if (list.Count > FileListCap)
                {
                    int left = 0, right = 0, rest = 0;
                    foreach (var hit in list)
                    {
                        if (hit.Kind is Kind.OnlyLeft or Kind.NewerLeft)
                            left++;
                        else if (hit.Kind is Kind.OnlyRight or Kind.NewerRight)
                            right++;
                        else if (!Quiet(hit.Kind))
                            rest++;
                    }

                    int oL = 0, oR = 0, tL = 0, tR = 0, sk = 0;
                    foreach (var hit in list)
                    {
                        switch (hit.Kind)
                        {
                            case Kind.OnlyLeft: oL++; break;
                            case Kind.OnlyRight: oR++; break;
                            case Kind.NewerLeft: tL++; break;
                            case Kind.NewerRight: tR++; break;
                            case Kind.Same:
                            case Kind.TimeOnly:
                                break;
                            default:
                                sk++;
                                break;
                        }
                    }

                    rows.Add(MixedBundle(path, oL, oR, tL, tR, sk, beside: false, fileLike: true));
                    continue;
                }

                foreach (var hit in list)
                {
                    if (Quiet(hit.Kind) && !showSame)
                        continue;
                    rows.Add(new Bundle
                    {
                        Path = hit.Title,
                        Rel = path,
                        Folder = false,
                        Kind = hit.Kind,
                        Files = 1,
                        Note = hit.Note,
                        File = hit
                    });
                }

                continue;
            }

            if (Quiet(kind.Value) && !showSame)
                continue;
            int count = Tally(list, !Quiet(kind.Value));
            if (count == 0)
                count = list.Count;
            var lone = LoneText(list);
            rows.Add(new Bundle
            {
                Path = path,
                Rel = path,
                Folder = false,
                Kind = kind.Value,
                Files = count,
                Meta = count + " " + Word(count, "запись", "записи", "записей"),
                Note = ZipNote(kind.Value, count),
                File = lone
            });
        }

        int noisy = 0;
        foreach (var row in rows)
        {
            if (!Quiet(row.Kind))
                noisy++;
        }

        if (noisy > FileListCap)
        {
            if (other == 0 && here > 0 && there == 0)
                into.Add(DirBundle(prefix, newerL ? Kind.NewerLeft : Kind.OnlyLeft, files, !beside));
            else if (other == 0 && there > 0 && here == 0)
                into.Add(DirBundle(prefix, newerR ? Kind.NewerRight : Kind.OnlyRight, files, !beside));
            else
            {
                int onlyL = 0, onlyR = 0, takeL = 0, takeR = 0, skip = 0;
                foreach (var hit in files)
                {
                    switch (hit.Kind)
                    {
                        case Kind.OnlyLeft: onlyL++; break;
                        case Kind.OnlyRight: onlyR++; break;
                        case Kind.NewerLeft: takeL++; break;
                        case Kind.NewerRight: takeR++; break;
                        case Kind.Same:
                        case Kind.TimeOnly:
                            break;
                        default:
                            skip++;
                            break;
                    }
                }

                into.Add(MixedBundle(prefix, onlyL, onlyR, takeL, takeR, skip, beside));
            }

            return;
        }

        into.AddRange(rows);
    }

    static Bundle DirBundle(string rel, Kind kind, List<Hit> hits, bool whole)
    {
        bool interesting = !Quiet(kind);
        int count = Tally(hits, interesting);
        if (count == 0)
            count = hits.Count;
        Hit? lone = whole ? LoneText(hits) : null;
        string note = whole ? FolderNote(kind, count) : FilesHereNote(kind, count);
        if (lone != null)
            note += " Строка отличается в " + lone.Title + ".";
        string shown = rel.Length == 0 ? "файлы в корне" : whole ? rel : rel + " · файлы";
        return new Bundle
        {
            Path = shown,
            Rel = rel,
            Folder = true,
            Kind = kind,
            Files = count,
            Meta = count + " " + Word(count, "файл", "файла", "файлов"),
            Note = note,
            File = lone
        };
    }

    /// <summary>
    /// Смешанная папка: часть только здесь, часть только там, часть разная, часть не прочиталась.
    /// Kind выбираем так, чтобы синк знал направление, если оно одно.
    /// </summary>
    static Bundle MixedBundle(string rel, int onlyL, int onlyR, int takeL, int takeR, int skip, bool beside, bool fileLike = false)
    {
        int here = onlyL + takeL;
        int there = onlyR + takeR;
        var parts = new List<string>();
        if (onlyL > 0)
            parts.Add("только здесь " + onlyL);
        if (onlyR > 0)
            parts.Add("только там " + onlyR);
        if (takeL > 0)
            parts.Add("возьму отсюда " + takeL);
        if (takeR > 0)
            parts.Add("возьму оттуда " + takeR);
        if (skip > 0)
            parts.Add("не прочиталось " + skip);
        string meta = parts.Count == 0 ? "отличается" : string.Join(", ", parts);

        Kind kind;
        string mark;
        string note;
        if (here > 0 && there == 0 && skip == 0)
        {
            kind = takeL > 0 ? Kind.NewerLeft : Kind.OnlyLeft;
            mark = onlyL > 0 && takeL == 0 ? "нет на втором" : "возьму отсюда";
            note = "Папка на обоих. Синхронизация возьмёт файлы отсюда. " + meta + ".";
        }
        else if (there > 0 && here == 0 && skip == 0)
        {
            kind = takeR > 0 ? Kind.NewerRight : Kind.OnlyRight;
            mark = onlyR > 0 && takeR == 0 ? "нет здесь" : "возьму оттуда";
            note = "Папка на обоих. Синхронизация возьмёт файлы оттуда. " + meta + ".";
        }
        else if (skip > 0 && here == 0 && there == 0)
        {
            kind = Kind.Unknown;
            mark = "не прочиталось";
            note = "Папка на обоих. " + meta + ". Эти файлы синк не трогает.";
        }
        else
        {
            kind = Kind.Unknown;
            mark = "разъехалось";
            note = "Папка на обоих. Часть файлов тянет сюда, часть туда. "
                + meta + ". Синхронизация обновит каждый файл по своей стороне.";
        }

        if (fileLike)
            note += " Это один файл с несколькими записями внутри.";
        else if (beside)
            note += " Это файлы прямо в папке, соседние папки показаны отдельно.";

        string shown = rel.Length == 0 ? "файлы в корне" : beside ? rel + " · файлы" : rel;
        return new Bundle
        {
            Path = shown,
            Rel = rel,
            Folder = !fileLike,
            Kind = kind,
            Files = here + there + skip,
            Meta = meta,
            Note = note,
            Label = mark
        };
    }

    static Kind? Uniform(List<Hit> hits)
    {
        bool left = false, right = false, newerL = false, newerR = false, unknown = false, time = false, matched = false;
        int live = 0;
        foreach (var hit in hits)
        {
            switch (hit.Kind)
            {
                case Kind.Same:
                    matched = true;
                    break;
                case Kind.TimeOnly:
                    time = true;
                    matched = true;
                    break;
                case Kind.OnlyLeft:
                    left = true;
                    live++;
                    break;
                case Kind.NewerLeft:
                    left = true;
                    newerL = true;
                    live++;
                    break;
                case Kind.OnlyRight:
                    right = true;
                    live++;
                    break;
                case Kind.NewerRight:
                    right = true;
                    newerR = true;
                    live++;
                    break;
                default:
                    unknown = true;
                    live++;
                    break;
            }
        }

        if (live == 0)
            return time ? Kind.TimeOnly : Kind.Same;
        // Одинаковые файлы рядом не ломают направление синка.
        // Только «частично нет файла» без разного содержимого сворачиваем в Mixed.
        if (matched && left && !right && !unknown && !newerL)
            return null;
        if (matched && right && !left && !unknown && !newerR)
            return null;
        if (unknown || (left && right))
            return null;
        if (right)
            return newerR ? Kind.NewerRight : Kind.OnlyRight;
        if (left)
            return newerL ? Kind.NewerLeft : Kind.OnlyLeft;
        return null;
    }

    static Hit? LoneText(List<Hit> hits)
    {
        Hit? found = null;
        foreach (var hit in hits)
        {
            if (Quiet(hit.Kind) || !hit.Text)
                continue;
            if (found != null)
                return null;
            found = hit;
        }

        return found;
    }

    static int Tally(List<Hit> hits, bool interestingOnly)
    {
        int n = 0;
        foreach (var hit in hits)
        {
            if (interestingOnly && Quiet(hit.Kind))
                continue;
            n++;
        }

        return n;
    }

    static bool Quiet(Kind kind) => kind is Kind.Same or Kind.TimeOnly;

    static string Place(Hit hit)
    {
        string title = hit.Title.Replace('\\', '/');
        int cut = title.IndexOf('→');
        if (cut >= 0)
            title = title[..cut].Trim();
        return title;
    }

    static string Tail(Hit hit, string prefix)
    {
        string path = Place(hit);
        if (prefix.Length == 0)
            return path;
        if (path.Length > prefix.Length && path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
            return path[(prefix.Length + 1)..];
        return path;
    }

    static bool JunkPath(string path)
    {
        int start = 0;
        while (start < path.Length)
        {
            int slash = path.IndexOf('/', start);
            int end = slash < 0 ? path.Length : slash;
            if (end > start && SkipDir.Contains(path[start..end]))
                return true;
            if (slash < 0)
                break;
            start = slash + 1;
        }

        return false;
    }

    static bool JunkFile(string name) =>
        name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
        || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
        || name.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase);

    static string NormName(string name)
    {
        if (string.IsNullOrEmpty(name))
            return "";
        try { return name.Normalize(NormalizationForm.FormC).Trim(); }
        catch { return name.Trim(); }
    }

    static string FolderNote(Kind kind, int count)
    {
        string n = count + " " + Word(count, "файл", "файла", "файлов");
        return kind switch
        {
            Kind.OnlyRight => "Этой папки нет здесь. Синхронизация скопирует её сюда. Внутри " + n + ".",
            Kind.OnlyLeft => "Этой папки нет там. Синхронизация скопирует её туда. Внутри " + n + ".",
            Kind.NewerRight => "Синхронизация возьмёт файлы оттуда. Затронет " + n + ".",
            Kind.NewerLeft => "Синхронизация возьмёт файлы отсюда. Затронет " + n + ".",
            Kind.TimeOnly => "Содержимое одно, отличается только время.",
            Kind.Same => "Папка совпадает.",
            _ => "Внутри разное с обеих сторон. Открой строку, чтобы увидеть файлы."
        };
    }

    static string FilesHereNote(Kind kind, int count)
    {
        string n = count + " " + Word(count, "файл", "файла", "файлов");
        string side = kind switch
        {
            Kind.OnlyRight => "Этих файлов нет здесь. Синхронизация скопирует их сюда.",
            Kind.OnlyLeft => "Этих файлов нет там. Синхронизация скопирует их туда.",
            Kind.NewerRight => "Синхронизация возьмёт эти файлы оттуда.",
            Kind.NewerLeft => "Синхронизация возьмёт эти файлы отсюда.",
            Kind.TimeOnly => "У этих файлов отличается только время.",
            Kind.Same => "Эти файлы совпадают.",
            _ => "Эти файлы отличаются."
        };
        return side + " Их " + n + ". Соседние папки показаны отдельно.";
    }

    static string ZipNote(Kind kind, int count)
    {
        string n = count + " " + Word(count, "запись", "записи", "записей");
        return kind switch
        {
            Kind.NewerRight => "Синхронизация возьмёт архив оттуда. Внутри " + n + ".",
            Kind.NewerLeft => "Синхронизация возьмёт архив отсюда. Внутри " + n + ".",
            Kind.OnlyRight => "Этого файла нет здесь. Внутри " + n + ".",
            Kind.OnlyLeft => "Этого файла нет там. Внутри " + n + ".",
            Kind.TimeOnly => "Содержимое одно, отличается только время.",
            Kind.Same => "Файл совпадает.",
            _ => "Внутри архива разное. Синхронизация возьмёт архив целиком с выбранной стороны."
        };
    }

    static string Word(int n, string one, string few, string many)
    {
        int n10 = n % 10;
        int n100 = n % 100;
        if (n10 == 1 && n100 != 11)
            return one;
        if (n10 is >= 2 and <= 4 && (n100 < 12 || n100 > 14))
            return few;
        return many;
    }

    public sealed class Move
    {
        public string Rel = "";
        public bool FromLeft;
        public bool Hold;
    }

    /// <summary>
    /// Какие файлы переписать. Непрочитанные пропускаем. Разное содержимое уже размечено Prefer.
    /// Hold только если один и тот же путь тянет сразу в обе стороны.
    /// </summary>
    public static List<Move> Plan(List<Hit> hits, string folder)
    {
        var map = new Dictionary<string, PlanAcc>(StringComparer.OrdinalIgnoreCase);
        foreach (var hit in hits)
        {
            if (Noise(hit))
                continue;
            if (hit.Kind is Kind.Same or Kind.TimeOnly or Kind.Unknown)
                continue;
            string rel = Place(hit);
            if (rel.Length == 0)
                continue;
            if (folder.Length > 0
                && !rel.Equals(folder, StringComparison.OrdinalIgnoreCase)
                && !rel.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!map.TryGetValue(rel, out var acc))
            {
                acc = new PlanAcc();
                map[rel] = acc;
            }

            acc.Take(hit);
        }

        var list = new List<Move>();
        foreach (var pair in map)
        {
            var move = pair.Value.Build(pair.Key);
            if (move != null)
                list.Add(move);
        }

        list.Sort((a, b) => string.Compare(a.Rel, b.Rel, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    /// <summary>Файлы под корневой папкой для панели деталей.</summary>
    public static List<Hit> Under(IReadOnlyList<Hit> hits, string folder, int limit = 40)
    {
        if (folder.Length == 0)
            return new List<Hit>();
        var list = new List<Hit>();
        foreach (var hit in hits)
        {
            if (Noise(hit) || Quiet(hit.Kind))
                continue;
            string rel = Place(hit);
            if (!rel.Equals(folder, StringComparison.OrdinalIgnoreCase)
                && !rel.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
                continue;
            list.Add(hit);
            if (list.Count >= limit)
                break;
        }

        return list;
    }

    sealed class PlanAcc
    {
        bool _left;
        bool _right;

        public void Take(Hit hit)
        {
            switch (hit.Kind)
            {
                case Kind.OnlyLeft:
                case Kind.NewerLeft:
                    _left = true;
                    break;
                case Kind.OnlyRight:
                case Kind.NewerRight:
                    _right = true;
                    break;
            }
        }

        public Move? Build(string rel)
        {
            if (_left && !_right)
                return new Move { Rel = rel, FromLeft = true };
            if (_right && !_left)
                return new Move { Rel = rel, FromLeft = false };
            if (_left && _right)
                return new Move { Rel = rel, Hold = true };
            return null;
        }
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
            Directory.CreateDirectory(Path.Combine(root, ".gradle", "8.13"));
            File.WriteAllText(Path.Combine(root, ".gradle", "8.13", "cache.bin"), "no");
            Directory.CreateDirectory(Path.Combine(root, ".github", "workflows"));
            File.WriteAllText(Path.Combine(root, ".github", "workflows", "build.yml"), "no");
            Directory.CreateDirectory(Path.Combine(root, "build"));
            File.WriteAllText(Path.Combine(root, "build", "out.jar"), "no");
            File.WriteAllText(Path.Combine(root, "Thumbs.db"), "no");
            var left = Scan(root, CancellationToken.None, null);
            var right = Scan(other, CancellationToken.None, null);
            if (left.Error.Length > 0 || right.Error.Length > 0 || left.Files.Count != 3)
                throw new InvalidOperationException("обход");
            foreach (var file in left.Files)
            {
                if (file.Rel.Contains(".gradle", StringComparison.OrdinalIgnoreCase)
                    || file.Rel.Contains(".github", StringComparison.OrdinalIgnoreCase)
                    || file.Rel.StartsWith("build/", StringComparison.OrdinalIgnoreCase)
                    || file.Rel.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("мусор");
            }
            var back = Unpack(Pack(left));
            if (back.Files.Count != left.Files.Count)
                throw new InvalidOperationException("пакет");
            var hits = Diff(left, right);
            if (!hits.Any(hit => hit.Title.Contains("A.java")
                && hit.Kind is Kind.NewerLeft or Kind.NewerRight
                && hit.Note.Contains("Синхронизация возьмёт", StringComparison.Ordinal)))
                throw new InvalidOperationException("java");
            if (!hits.Any(hit => hit.Title.Contains("same.txt") && hit.Kind == Kind.TimeOnly))
                throw new InvalidOperationException("время");
            if (!hits.Any(hit => hit.Title.Contains("plugin.yml") && hit.Text))
                throw new InvalidOperationException("jar");
            var java = hits.First(hit => hit.Title.Contains("A.java"));
            string explained = Explain(root, other, java, null);
            if (!explained.Contains('1') || !explained.Contains('2'))
                throw new InvalidOperationException("пояснение");
            var allPlan = Plan(hits, "");
            if (!allPlan.Any(move => move.Rel.Contains("A.java", StringComparison.OrdinalIgnoreCase) && !move.Hold))
                throw new InvalidOperationException("java в плане");
            if (!allPlan.Any(move => move.Rel.EndsWith("p.jar", StringComparison.OrdinalIgnoreCase) && !move.Hold))
                throw new InvalidOperationException("jar в плане");
            CheckPartialOnly();
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* временная папка */ }
            try { Directory.Delete(other, true); } catch { /* временная папка */ }
        }

        CheckFold();
    }

    static void CheckPartialOnly()
    {
        var hits = new List<Hit>
        {
            new() { Title = "Ztnt/a.txt", Kind = Kind.Same },
            new() { Title = "Ztnt/b.txt", Kind = Kind.OnlyLeft },
            new() { Title = "Ztnt/c.txt", Kind = Kind.OnlyLeft }
        };
        var folded = Fold(hits, false);
        Need(folded.Count == 1 && folded[0].Folder && folded[0].Path == "Ztnt" && folded[0].Label == "нет на втором" && folded[0].Note.Contains("только здесь"), "частично");
    }

    static void CheckFold()
    {
        if (!Noise(new Hit { Title = "BentoBox/.gradle/8/a.lock" }))
            throw new InvalidOperationException("шум");
        if (Noise(new Hit { Title = "BentoBox/src/A.java" }))
            throw new InvalidOperationException("не шум");
        if (!Noise(new Hit { Title = "BentoBox/build/libs/a.jar" }))
            throw new InvalidOperationException("сборка");

        var plugin = new List<Hit>
        {
            new() { Title = "BentoBox/Addons/AOneBlock/.gradle/a.lock", Kind = Kind.OnlyRight, Note = "мусор" },
            new() { Title = "BentoBox/.github/workflows/build.yml", Kind = Kind.OnlyRight, Note = "мусор" },
            new() { Title = "BentoBox/src/A.java", Kind = Kind.NewerRight, Text = true, Note = "строка" },
            new() { Title = "BentoBox/src/B.java", Kind = Kind.OnlyRight, Note = "нет" },
            new() { Title = "Other/a.txt", Kind = Kind.NewerLeft, Note = "лево" },
            new() { Title = "loose.jar", Kind = Kind.NewerLeft, Note = "файл" },
            new() { Title = "Mix/left/a.txt", Kind = Kind.NewerLeft, Note = "a" },
            new() { Title = "Mix/right/b.txt", Kind = Kind.NewerRight, Note = "b" }
        };
        var folded = Fold(plugin, false);
        Need(folded.Count == 4, "свертка");
        Need(folded.Any(b => b.Path == "BentoBox" && b.Folder && b.Kind == Kind.NewerRight && b.Files == 2 && b.File != null && b.File.Title.Contains("A.java")), "бенто");
        Need(folded.Any(b => b.Path == "Other" && b.Folder && b.Kind == Kind.NewerLeft), "другая");
        Need(folded.Any(b => b.Path == "loose.jar" && !b.Folder && b.File != null), "файл");
        Need(folded.Any(b => b.Path == "Mix" && b.Folder && b.Label == "разъехалось"), "микс");
        Need(folded.All(b => !b.Path.Contains('/') && !b.Path.Contains(".gradle", StringComparison.OrdinalIgnoreCase) && !b.Path.Contains(".github", StringComparison.OrdinalIgnoreCase)), "без мусора");
        Need(folded.All(b => !b.Note.Contains("Проще скопировать", StringComparison.Ordinal)), "без «проще скопировать»");

        var split = new List<Hit>
        {
            new() { Title = "P/a.txt", Kind = Kind.NewerLeft, Text = true, Note = "a" },
            new() { Title = "P/b.txt", Kind = Kind.NewerRight, Text = true, Note = "b" }
        };
        var two = Fold(split, false);
        Need(two.Count == 1 && two[0].Folder && two[0].Path == "P" && two[0].Label == "разъехалось", "два файла");
        Need(two[0].Note.Contains("Синхронизация обновит", StringComparison.Ordinal), "микс поясняет синк");

        var content = new List<Hit>
        {
            new() { Title = "World/a.dat", Kind = Kind.Same },
            new() { Title = "World/b.dat", Kind = Kind.NewerLeft, Note = "разное" },
            new() { Title = "World/c.dat", Kind = Kind.NewerLeft, Note = "разное" }
        };
        var world = Fold(content, false);
        Need(world.Count == 1 && world[0].Path == "World" && world[0].Kind == Kind.NewerLeft, "разное + одинаковые = возьму отсюда");
        Need(world[0].Note.Contains("отсюда", StringComparison.Ordinal), "world пояснение");

        var shop = new List<Hit>
        {
            new() { Title = "Zshop/build.gradle.kts", Kind = Kind.OnlyRight, Note = "сборка" },
            new() { Title = "Zshop/src/main/java/A.java", Kind = Kind.NewerLeft, Note = "код" },
            new() { Title = "Zshop/src/main/resources/menus/elite_shop.yml", Kind = Kind.NewerLeft, Note = "меню" },
            new() { Title = "Zshop/src/main/resources/menus/permissions_shop.yml", Kind = Kind.OnlyRight, Note = "права" },
            new() { Title = "Zseks/z.txt", Kind = Kind.OnlyRight, Note = "текст" },
            new() { Title = "Zseks/Zseks.jar → a.yml", Kind = Kind.NewerLeft, Note = "яр" }
        };
        var plugins = Fold(shop, false);
        Need(plugins.Count == 2 && plugins.All(b => b.Folder && b.Path is "Zshop" or "Zseks"), "плагины");

        var many = new List<Hit>();
        for (int i = 0; i < 9; i++)
            many.Add(new Hit { Title = "Big/f" + i + ".txt", Kind = i % 2 == 0 ? Kind.NewerLeft : Kind.NewerRight, Note = "n" });
        var big = Fold(many, false);
        Need(big.Count == 1 && big[0].Folder && big[0].Path == "Big" && big[0].Label == "разъехалось", "куча");

        var same = new List<Hit>
        {
            new() { Title = "Ok/a.txt", Kind = Kind.Same },
            new() { Title = "Ok/b.txt", Kind = Kind.TimeOnly }
        };
        Need(Fold(same, false).Count == 0, "тишина");
        var shown = Fold(same, true);
        Need(shown.Count == 1 && shown[0].Folder && shown[0].Path == "Ok", "одинаковые папки");

        var zip = new List<Hit>
        {
            new() { Title = "plug.jar → a.yml", Kind = Kind.NewerRight, Text = true, Note = "1" },
            new() { Title = "plug.jar → b.class", Kind = Kind.NewerRight, Note = "2" }
        };
        var one = Fold(zip, false);
        Need(one.Count == 1 && one[0].Path == "plug.jar" && !one[0].Folder && one[0].File != null, "jar");

        long now = DateTime.UtcNow.Ticks;
        var planHits = new List<Hit>
        {
            new() { Title = "Zshop/a.txt", Kind = Kind.NewerLeft, Left = new FileRow { Rel = "Zshop/a.txt", Ticks = now } },
            new() { Title = "Zshop/b.txt", Kind = Kind.OnlyRight, Right = new FileRow { Rel = "Zshop/b.txt", Ticks = now } },
            new() { Title = "Zseks/a.txt", Kind = Kind.NewerRight, Right = new FileRow { Rel = "Zseks/a.txt", Ticks = now } },
            new() { Title = "Zshop/.gradle/x", Kind = Kind.OnlyRight, Note = "мусор" }
        };
        var plan = Plan(planHits, "Zshop");
        Need(plan.Count == 2, "план");
        Need(plan.Any(move => move.Rel == "Zshop/a.txt" && move.FromLeft && !move.Hold), "отсюда");
        Need(plan.Any(move => move.Rel == "Zshop/b.txt" && !move.FromLeft && !move.Hold), "оттуда");

        var holdHits = new List<Hit>
        {
            new() { Title = "one.txt", Kind = Kind.NewerLeft },
            new() { Title = "one.txt", Kind = Kind.NewerRight }
        };
        var held = Plan(holdHits, "");
        Need(held.Count == 1 && held[0].Hold, "конфликт направлений = Hold");

        var skipHits = new List<Hit>
        {
            new() { Title = "skip.bin", Kind = Kind.Unknown, Note = "не прочитался" },
            new() { Title = "ok.txt", Kind = Kind.NewerLeft }
        };
        var skipPlan = Plan(skipHits, "");
        Need(skipPlan.Count == 1 && skipPlan[0].Rel == "ok.txt" && !skipPlan[0].Hold, "непрочитанное не блокирует план");

        Need(Under(content, "World", 10).Count == 2, "Under");
    }

    static void Need(bool ok, string name)
    {
        if (!ok)
            throw new InvalidOperationException(name);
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
            // Архив копируется целиком: направление одно на все записи.
            hit.Kind = Prefer(left, right);
            string side = hit.Kind == Kind.NewerLeft ? "отсюда" : "оттуда";
            if (a == null)
                hit.Note = "Внутри архива этой записи нет здесь. Синхронизация возьмёт архив " + side + ".";
            else if (b == null)
                hit.Note = "Внутри архива этой записи нет там. Синхронизация возьмёт архив " + side + ".";
            else
                hit.Note = "Внутри архива разное. Синхронизация возьмёт архив " + side + ".";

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
            hit.Note = "Файл не прочитался. Синхронизация его не трогает.";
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

        // Разное или крупный без хеша: для синка выбираем сторону правилом Prefer.
        hit.Kind = Prefer(left, right);
        hit.Text = text && body == BodyState.Different;
        if (body == BodyState.Unknown)
        {
            hit.Note = hit.Kind == Kind.NewerLeft
                ? "Крупный файл, содержимое целиком не сверял. Синхронизация возьмёт версию здесь."
                : "Крупный файл, содержимое целиком не сверял. Синхронизация возьмёт версию там.";
            return hit;
        }

        hit.Note = hit.Kind == Kind.NewerLeft
            ? "Содержимое разное. Синхронизация возьмёт версию здесь."
            : "Содержимое разное. Синхронизация возьмёт версию там.";
        return hit;
    }

    /// <summary>
    /// Куда писать при синке, если содержимое разное.
    /// Больший файл важнее. Потом дата. Если всё ровно, берём «Здесь».
    /// </summary>
    static Kind Prefer(FileRow left, FileRow right)
    {
        if (left.Size != right.Size)
            return left.Size > right.Size ? Kind.NewerLeft : Kind.NewerRight;
        var byTime = Newer(left.Ticks, right.Ticks);
        return byTime == Kind.Unknown ? Kind.NewerLeft : byTime;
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
        const ulong P2 = 0xC2B2AE3D27D4EB4FUL;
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
