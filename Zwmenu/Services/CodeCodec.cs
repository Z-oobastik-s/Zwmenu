using System.Text;

namespace Zwmenu.Services;

public sealed record CodeText(string Text, string EncodingName, bool Bom, string NewLine);

/// <summary>Чтение и запись текста с сохранением кодировки и переводов строк.</summary>
public static class CodeCodec
{
    public const int HugeChars = 8_000_000;

    public static CodeText Read(string path)
    {
        byte[] raw = File.ReadAllBytes(path);
        if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
            return Pack(Encoding.UTF8.GetString(raw, 3, raw.Length - 3), "UTF 8", true);
        if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
            return Pack(Encoding.Unicode.GetString(raw, 2, raw.Length - 2), "UTF 16", true);
        if (raw.Length >= 2 && raw[0] == 0xFE && raw[1] == 0xFF)
            return Pack(Encoding.BigEndianUnicode.GetString(raw, 2, raw.Length - 2), "UTF 16 BE", true);

        if (LooksUtf8(raw))
            return Pack(Encoding.UTF8.GetString(raw), "UTF 8", false);

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string ansi = Encoding.GetEncoding(1251).GetString(raw);
        return Pack(ansi, "Windows 1251", false);
    }

    public static void Write(string path, string text, string encodingName, bool bom)
    {
        Encoding enc = EncodingOf(encodingName, bom);
        byte[] body = enc.GetBytes(text ?? "");
        byte[] data = body;
        if (bom && encodingName.StartsWith("UTF 8", StringComparison.Ordinal))
        {
            data = new byte[body.Length + 3];
            data[0] = 0xEF;
            data[1] = 0xBB;
            data[2] = 0xBF;
            Buffer.BlockCopy(body, 0, data, 3, body.Length);
        }

        string dir = Path.GetDirectoryName(path) ?? ".";
        string tmp = Path.Combine(dir, Path.GetFileName(path) + ".zwtmp");
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, path, overwrite: true);
    }

    public static string ApplyNewLine(string text, string newLine)
    {
        string flat = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        return newLine == "\n" ? flat : flat.Replace("\n", newLine);
    }

    static CodeText Pack(string text, string encoding, bool bom)
    {
        string nl = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string flat = text.Replace("\r\n", "\n").Replace('\r', '\n');
        return new CodeText(flat, encoding, bom, nl);
    }

    static bool LooksUtf8(byte[] raw)
    {
        int i = 0;
        while (i < raw.Length)
        {
            byte b = raw[i];
            if (b <= 0x7F)
            {
                i++;
                continue;
            }

            int need = b switch
            {
                >= 0xC2 and <= 0xDF => 1,
                >= 0xE0 and <= 0xEF => 2,
                >= 0xF0 and <= 0xF4 => 3,
                _ => -1
            };
            if (need < 0 || i + need >= raw.Length)
                return false;
            for (int k = 1; k <= need; k++)
            {
                if ((raw[i + k] & 0xC0) != 0x80)
                    return false;
            }
            i += need + 1;
        }
        return true;
    }

    static Encoding EncodingOf(string name, bool bom)
    {
        if (name.StartsWith("UTF 16 BE", StringComparison.Ordinal))
            return new UnicodeEncoding(bigEndian: true, byteOrderMark: bom);
        if (name.StartsWith("UTF 16", StringComparison.Ordinal))
            return new UnicodeEncoding(bigEndian: false, byteOrderMark: bom);
        if (name.StartsWith("Windows", StringComparison.Ordinal))
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(1251);
        }
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    }

    public static void SelfCheck()
    {
        string dir = Path.Combine(Path.GetTempPath(), "zwmenu-codec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "a.json");
            Write(path, "{\n  \"ok\": true\n}", "UTF 8", bom: false);
            CodeText read = Read(path);
            if (!read.Text.Contains("ok", StringComparison.Ordinal) || read.EncodingName != "UTF 8")
                throw new InvalidOperationException("utf8");
            Write(path, "привет", "Windows 1251", bom: false);
            CodeText ansi = Read(path);
            if (ansi.Text != "привет")
                throw new InvalidOperationException("1251");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* временная папка */ }
        }
    }
}
