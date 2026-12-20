using System.IO.Compression;
using System.Text;

namespace Zwmenu.Services;

/// <summary>Краткий разбор .schem и .litematic без правки двоичных данных.</summary>
public static class SchematicInfo
{
    public static string Describe(string path)
    {
        try
        {
            byte[] raw = File.ReadAllBytes(path);
            if (raw.Length < 4)
                return "Файл слишком короткий.";
            byte[] data = raw[0] == 0x1F && raw[1] == 0x8B ? Gunzip(raw) : raw;
            var root = Nbt.Read(data);
            string lang = CodeFiles.LanguageOf(path);
            var sb = new StringBuilder();
            sb.AppendLine(Path.GetFileName(path));
            sb.AppendLine(CodeFiles.TitleOf(lang));
            sb.AppendLine("Размер файла: " + raw.Length + " байт");
            if (lang == "litematic")
                WriteLite(root, sb);
            else
                WriteSchem(root, sb);
            sb.AppendLine();
            sb.AppendLine("Это двоичный файл Minecraft. Редактор показывает состав и не портит блоки.");
            return sb.ToString().TrimEnd();
        }
        catch (Exception ex)
        {
            return "Не удалось прочитать схему.\n" + CodeSay.From(ex);
        }
    }

    static void WriteSchem(Nbt.Tag root, StringBuilder sb)
    {
        Nbt.Tag body = root.Child("Schematic") ?? root;
        int w = body.Int("Width");
        int h = body.Int("Height");
        int l = body.Int("Length");
        sb.AppendLine("Версия: " + body.Int("Version"));
        sb.AppendLine("Версия данных: " + body.Int("DataVersion"));
        sb.AppendLine("Размер: " + w + " x " + h + " x " + l);
        var palette = body.Child("Palette");
        int blocks = palette?.Children.Count ?? 0;
        sb.AppendLine("Блоков в палитре: " + blocks);
        if (palette != null)
        {
            foreach (var item in palette.Children.Take(24))
                sb.AppendLine("  " + item.Name);
            if (palette.Children.Count > 24)
                sb.AppendLine("  и ещё " + (palette.Children.Count - 24));
        }
        var meta = body.Child("Metadata");
        string? name = meta?.Text("Name");
        if (!string.IsNullOrWhiteSpace(name))
            sb.AppendLine("Имя: " + name);
    }

    static void WriteLite(Nbt.Tag root, StringBuilder sb)
    {
        sb.AppendLine("Версия: " + root.Int("Version"));
        sb.AppendLine("Версия Minecraft: " + root.Int("MinecraftDataVersion"));
        var meta = root.Child("Metadata");
        if (meta != null)
        {
            string? name = meta.Text("Name");
            string? author = meta.Text("Author");
            if (!string.IsNullOrWhiteSpace(name))
                sb.AppendLine("Имя: " + name);
            if (!string.IsNullOrWhiteSpace(author))
                sb.AppendLine("Автор: " + author);
            sb.AppendLine("Областей: " + meta.Int("RegionCount"));
            sb.AppendLine("Блоков: " + meta.Int("TotalBlocks"));
            sb.AppendLine("Объём: " + meta.Int("TotalVolume"));
        }
        var regions = root.Child("Regions");
        if (regions == null)
            return;
        foreach (var region in regions.Children.Take(16))
        {
            var size = region.Child("Size");
            int x = size?.Int("x") ?? 0;
            int y = size?.Int("y") ?? 0;
            int z = size?.Int("z") ?? 0;
            int pal = region.Child("BlockStatePalette")?.Items.Count ?? 0;
            sb.AppendLine(region.Name + ": " + Math.Abs(x) + " x " + Math.Abs(y) + " x " + Math.Abs(z) + ", палитра " + pal);
        }
    }

    static byte[] Gunzip(byte[] raw)
    {
        using var input = new MemoryStream(raw);
        using var gz = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        gz.CopyTo(output);
        return output.ToArray();
    }

    public static void SelfCheck()
    {
        byte[] nbt = Nbt.SampleSchem();
        using var packed = new MemoryStream();
        using (var gz = new GZipStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
            gz.Write(nbt, 0, nbt.Length);
        string path = Path.Combine(Path.GetTempPath(), "zwmenu-schem-" + Guid.NewGuid().ToString("N") + ".schem");
        File.WriteAllBytes(path, packed.ToArray());
        try
        {
            string text = Describe(path);
            if (!text.Contains("3 x 2 x 4", StringComparison.Ordinal) || !text.Contains("minecraft:stone", StringComparison.Ordinal))
                throw new InvalidOperationException("схема: " + text);
        }
        finally
        {
            try { File.Delete(path); } catch { /* временный файл */ }
        }
    }

    static class Nbt
    {
        public sealed class Tag
        {
            public string Name = "";
            public int Number;
            public string Value = "";
            public List<Tag> Children = new();
            public List<Tag> Items = new();

            public Tag? Child(string name) =>
                Children.FirstOrDefault(c => c.Name.Equals(name, StringComparison.Ordinal));

            public int Int(string name) => Child(name)?.Number ?? 0;

            public string? Text(string name) => Child(name)?.Value;
        }

        public static Tag Read(byte[] data)
        {
            int at = 0;
            byte type = data[at++];
            if (type != 10)
                throw new InvalidDataException("ожидался составной корень");
            string name = ReadName(data, ref at);
            Tag root = ReadCompound(data, ref at);
            root.Name = name;
            return root;
        }

        public static byte[] SampleSchem()
        {
            using var ms = new MemoryStream();
            ms.WriteByte(10);
            WriteName(ms, "Schematic");
            WriteShort(ms, 2, "Width", 3);
            WriteShort(ms, 2, "Height", 2);
            WriteShort(ms, 2, "Length", 4);
            ms.WriteByte(7);
            WriteName(ms, "BlockData");
            WriteRawInt(ms, 24);
            ms.Write(new byte[24], 0, 24);
            ms.WriteByte(10);
            WriteName(ms, "Palette");
            WriteInt(ms, "minecraft:stone", 0);
            ms.WriteByte(0);
            ms.WriteByte(0);
            return ms.ToArray();
        }

        static void Skip(byte[] data, ref int at, int n)
        {
            if (n < 0 || at + n > data.Length)
                throw new InvalidDataException("файл схемы обрезан");
            at += n;
        }

        static void WriteRawInt(Stream s, int value)
        {
            s.WriteByte((byte)(value >> 24));
            s.WriteByte((byte)(value >> 16));
            s.WriteByte((byte)(value >> 8));
            s.WriteByte((byte)value);
        }

        static Tag ReadCompound(byte[] data, ref int at)
        {
            var tag = new Tag();
            while (at < data.Length)
            {
                byte type = data[at++];
                if (type == 0)
                    break;
                string name = ReadName(data, ref at);
                Tag child = ReadPayload(data, ref at, type);
                child.Name = name;
                tag.Children.Add(child);
            }
            return tag;
        }

        static Tag ReadPayload(byte[] data, ref int at, byte type)
        {
            var tag = new Tag();
            switch (type)
            {
                case 1:
                    tag.Number = unchecked((sbyte)data[at++]);
                    break;
                case 2:
                    tag.Number = ReadI16(data, ref at);
                    break;
                case 3:
                    tag.Number = ReadI32(data, ref at);
                    break;
                case 4:
                    at += 8;
                    break;
                case 5:
                    at += 4;
                    break;
                case 6:
                    at += 8;
                    break;
                case 7:
                    Skip(data, ref at, ReadI32(data, ref at));
                    break;
                case 8:
                    tag.Value = ReadName(data, ref at);
                    break;
                case 9:
                    byte inner = data[at++];
                    int count = ReadI32(data, ref at);
                    if (count < 0)
                        throw new InvalidDataException("список повреждён");
                    for (int i = 0; i < count; i++)
                        tag.Items.Add(ReadPayload(data, ref at, inner));
                    break;
                case 10:
                    return ReadCompound(data, ref at);
                case 11:
                    Skip(data, ref at, ReadI32(data, ref at) * 4);
                    break;
                case 12:
                    Skip(data, ref at, ReadI32(data, ref at) * 8);
                    break;
                default:
                    throw new InvalidDataException("неизвестный тег " + type);
            }
            return tag;
        }

        static string ReadName(byte[] data, ref int at)
        {
            int len = (data[at] << 8) | data[at + 1];
            at += 2;
            string text = Encoding.UTF8.GetString(data, at, len);
            at += len;
            return text;
        }

        static short ReadI16(byte[] data, ref int at)
        {
            short v = (short)((data[at] << 8) | data[at + 1]);
            at += 2;
            return v;
        }

        static int ReadI32(byte[] data, ref int at)
        {
            int v = (data[at] << 24) | (data[at + 1] << 16) | (data[at + 2] << 8) | data[at + 3];
            at += 4;
            return v;
        }

        static void WriteName(Stream s, string name)
        {
            byte[] raw = Encoding.UTF8.GetBytes(name);
            s.WriteByte((byte)(raw.Length >> 8));
            s.WriteByte((byte)raw.Length);
            s.Write(raw, 0, raw.Length);
        }

        static void WriteShort(Stream s, byte type, string name, short value)
        {
            s.WriteByte(type);
            WriteName(s, name);
            s.WriteByte((byte)(value >> 8));
            s.WriteByte((byte)value);
        }

        static void WriteInt(Stream s, string name, int value)
        {
            s.WriteByte(3);
            WriteName(s, name);
            s.WriteByte((byte)(value >> 24));
            s.WriteByte((byte)(value >> 16));
            s.WriteByte((byte)(value >> 8));
            s.WriteByte((byte)value);
        }
    }
}
