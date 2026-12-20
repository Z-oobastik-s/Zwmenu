using System.Text.RegularExpressions;
using System.Xml;

namespace Zwmenu.Services;

/// <summary>Русские тексты ошибок разбора и файловых сбоев редактора.</summary>
public static class CodeSay
{
    public static string Yaml(string? message)
    {
        string msg = Flat(message);
        if (HasRu(msg))
            return Clip(msg);

        var dup = Regex.Match(msg, @"Duplicate key\s+(.+)$", RegexOptions.IgnoreCase);
        if (dup.Success)
            return "Ключ " + CleanName(dup.Groups[1].Value) + " записан дважды.";

        var anc = Regex.Match(msg, @"anchor '([^']+)' does not exists", RegexOptions.IgnoreCase);
        if (anc.Success)
            return "Ссылка на якорь " + CleanName(anc.Groups[1].Value) + " никуда не ведёт.";

        if (Has(msg, "incompatible YAML"))
            return "Версия YAML в шапке файла не подходит.";
        if (Has(msg, "disallowed"))
            return "В имени якоря или ссылки запрещённый символ.";
        if (Has(msg, "only an alias"))
            return "В файле одна ссылка без содержимого.";
        if (Has(msg, "tab character", "invalid tab", "found a tab"))
            return "В отступе таб. В YAML отступ только пробелами.";
        if (Has(msg, "multi-line double-quoted", "multiline double-quoted", "wrong indentation"))
            return "В строке в кавычках сбился отступ или кавычка не закрыта.";
        if (Has(msg, "unexpected end of stream", "found unexpected end"))
            return "Текст оборвался раньше конца конструкции. Часто не закрыта кавычка.";
        if (Has(msg, "unknown escape"))
            return "В кавычках неизвестная последовательность после косой черты.";
        if (Has(msg, "hexadecimal number"))
            return "После косой черты в кавычках нет шестнадцатеричного числа.";
        if (Has(msg, "flow sequence"))
            return "В списке в квадратных скобках нет запятой или закрывающей скобки.";
        if (Has(msg, "flow mapping"))
            return "В объекте в фигурных скобках нет запятой или закрывающей скобки.";
        if (Has(msg, "did not find expected key", "block mapping"))
            return "Здесь ждали ключ. Проверьте отступ и двоеточие.";
        if (Has(msg, "invalid mapping", "plain scalar"))
            return "После ключа нет двоеточия или значение записано криво.";
        if (Has(msg, "block collection", "indicator"))
            return "В списке ждали знак пункта в начале строки.";
        if (Has(msg, "document end"))
            return "Документ YAML оборвался раньше времени.";
        if (Has(msg, "did not find expected token", "parsing a node"))
            return "Здесь ждали значение YAML.";
        if (Has(msg, "document start"))
            return "С начала файла YAML не читается.";
        if (Has(msg, "unsupported type"))
            return "Разбор YAML остановился на этой конструкции.";
        if (Has(msg, "alias", "anchor"))
            return "Проблема с якорем или ссылкой.";
        if (Has(msg, "mapping value", "simple key", "could not find expected"))
            return "После ключа нет двоеточия. Нужно ключ: значение.";
        return "Синтаксис YAML сломан. Проверьте двоеточие, кавычки и отступы.";
    }

    public static string Json(string? message)
    {
        string msg = StripJsonTail(Flat(message));
        if (HasRu(msg))
            return Clip(msg);

        if (Has(msg, "Expected end of string"))
            return "Кавычка строки не закрыта.";
        if (Has(msg, "invalid start of a property name"))
            return "Имя поля должно быть в двойных кавычках.";
        if (Has(msg, "invalid after a property name"))
            return "После имени поля нужно двоеточие.";
        if (Has(msg, "invalid after a single JSON value", "Expected end of data"))
            return "После значения в файле лишний текст.";
        if (Has(msg, "invalid after a value"))
            return "После значения нужна запятая или закрывающая скобка.";
        if (Has(msg, "invalid end of a number", "Expected a delimiter"))
            return "Число склеено с другим символом.";
        if (Has(msg, "invalid JSON literal"))
            return LiteralJson(msg);
        if (Has(msg, "leading zero"))
            return "У числа лишний ноль в начале.";
        if (Has(msg, "hex digit"))
            return "После косой черты и u нужны четыре шестнадцатеричные цифры.";
        if (Has(msg, "invalid escapable", "should be correctly escaped", "invalid within a JSON string"))
            return "В строке запрещённый символ, его нужно экранировать.";
        if (Has(msg, "immediately after a decimal"))
            return "После точки в числе нужна цифра.";
        if (Has(msg, "invalid start of a value"))
            return "Здесь ждали значение: строку, число, true, false, null, список или объект.";
        if (Has(msg, "depth"))
            return "Слишком глубокая вложенность.";
        if (Has(msg, "duplicate"))
            return "Повторяется одно и то же имя поля.";
        if (Has(msg, "comma", "','"))
            return "Пропущена запятая или стоит лишняя запятая.";
        if (Has(msg, "quote"))
            return "Проблема с кавычками, строка не закрыта.";
        return "Синтаксис JSON сломан.";
    }

    public static string Xml(string? message)
    {
        string msg = StripXmlTail(Flat(message));
        if (HasRu(msg))
            return Clip(msg);

        var mismatch = Regex.Match(msg, @"The '([^']+)' start tag .* end tag of '([^']+)'", RegexOptions.IgnoreCase);
        if (mismatch.Success)
            return "Тег " + CleanName(mismatch.Groups[1].Value) + " не совпадает с закрытием " + CleanName(mismatch.Groups[2].Value) + ".";

        if (Has(msg, "multiple root"))
            return "Должен быть один корневой тег.";
        if (Has(msg, "Root element is missing"))
            return "Нет корневого тега.";
        if (Has(msg, "Data at the root level"))
            return "Перед корневым тегом или после него лишний текст.";
        if (Has(msg, "undeclared entity"))
        {
            var ent = Regex.Match(msg, @"entity '([^']+)'", RegexOptions.IgnoreCase);
            return ent.Success
                ? "Неизвестная сущность " + CleanName(ent.Groups[1].Value) + "."
                : "Неизвестная сущность в тексте.";
        }
        if (Has(msg, "Name cannot begin"))
            return "Имя тега начинается с недопустимого символа.";
        if (Has(msg, "expected token is '='", "expected token is \"=\""))
            return "У атрибута нет знака равно.";
        if (Has(msg, "unexpected token"))
            return "Неожиданный символ в разметке.";
        if (Has(msg, "invalid attribute character"))
            return "В значении атрибута запрещённый символ.";
        if (Has(msg, "end tag", "matching"))
            return "Не совпадают открывающий и закрывающий теги.";
        if (Has(msg, "not closed", "unclosed", "is not closed"))
            return "Тег не закрыт.";
        if (Has(msg, "invalid character"))
            return "Недопустимый символ в имени тега или тексте.";
        return "Синтаксис XML сломан.";
    }

    public static string Pattern(string? message)
    {
        string msg = Flat(message);
        if (HasRu(msg))
            return Clip(msg);
        if (Has(msg, "timed out", "Timeout"))
            return "Поиск по выражению шёл слишком долго. Упростите шаблон.";
        if (Has(msg, "Unterminated []", "unterminated []"))
            return "Набор символов в квадратных скобках не закрыт.";
        if (Has(msg, "Not enough )"))
            return "Не хватает закрывающей круглой скобки.";
        if (Has(msg, "Too many )"))
            return "Лишняя закрывающая круглая скобка.";
        if (Has(msg, "Quantifier") && Has(msg, "following nothing"))
            return "Квантификатор стоит без символа перед ним.";
        if (Has(msg, "Unrecognized grouping", "Unknown grouping"))
            return "Неизвестная конструкция в скобках.";
        if (Has(msg, "Illegal \\ at end", "at end of pattern"))
            return "Выражение обрывается на косой черте.";
        if (Has(msg, "range in reverse"))
            return "Диапазон в квадратных скобках записан наоборот.";
        if (Has(msg, "Invalid group name"))
            return "Имя группы в выражении записано неверно.";
        if (Has(msg, "Incomplete \\p"))
            return "Неполная запись символа после косой черты и p.";
        if (Has(msg, "Unterminated (?#"))
            return "Комментарий в выражении не закрыт.";
        if (Has(msg, "Unterminated", "unterminated"))
            return "Выражение не закрыто.";
        if (Has(msg, "Invalid pattern", "parsing"))
            return "Выражение поиска записано неверно.";
        return "Выражение поиска записано неверно.";
    }

    public static string File(Exception ex)
    {
        if (ex is FileNotFoundException or DirectoryNotFoundException)
            return "Файл не найден.";
        if (ex is UnauthorizedAccessException)
            return "Нет доступа к файлу.";
        if (ex is IOException io)
        {
            string msg = Flat(io.Message);
            if (Has(msg, "being used by another process", "used by another", "cannot access the file"))
                return "Файл занят другой программой.";
            if (HasRu(msg))
                return Clip(msg);
            return "Файл не прочитался или не записался.";
        }
        return From(ex);
    }

    public static string From(Exception ex)
    {
        if (ex is YamlDotNet.Core.YamlException yaml)
            return Yaml(yaml.Message);
        if (ex is System.Text.Json.JsonException json)
            return Json(json.Message);
        if (ex is XmlException xml)
            return Xml(xml.Message);
        if (ex is RegexParseException or RegexMatchTimeoutException)
            return Pattern(ex.Message);
        if (ex is ArgumentException && Has(Flat(ex.Message), "pattern", "quantifier", "grouping", "Regular expression"))
            return Pattern(ex.Message);
        if (ex is IOException or UnauthorizedAccessException)
            return File(ex);
        string msg = Flat(ex.Message);
        if (HasRu(msg))
            return Clip(msg);
        if (LooksParser(msg))
            return Guess(msg);
        return "Не получилось. Проверьте файл и текст.";
    }

    public static bool HasRu(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        foreach (char c in text)
        {
            if (c is >= 'А' and <= 'я' or 'Ё' or 'ё')
                return true;
        }
        return false;
    }

    public static bool LooksEnglish(string? text)
    {
        string msg = Flat(text);
        if (msg.Length == 0 || HasRu(msg))
            return false;
        return LooksParser(msg) || Regex.IsMatch(msg, @"\b(While|Expected|Invalid|found|scanning|parsing|LineNumber|unexpected|Duplicate|anchor)\b", RegexOptions.IgnoreCase);
    }

    static string Guess(string msg)
    {
        if (Has(msg, "YAML", "scalar", "mapping", "anchor", "alias", "document end"))
            return Yaml(msg);
        if (Has(msg, "JSON", "property name", "JSON literal"))
            return Json(msg);
        if (Has(msg, "XML", "start tag", "root element", "end tag"))
            return Xml(msg);
        if (Has(msg, "pattern", "quantifier", "grouping"))
            return Pattern(msg);
        return "Разбор остановился на ошибке в тексте.";
    }

    static bool LooksParser(string msg) =>
        Has(msg, "While scanning", "While parsing", "Expected ", "Invalid ", "LineNumber", "unexpected token", "Duplicate key", "did not find expected");

    static string LiteralJson(string msg)
    {
        if (Has(msg, "'true'"))
            return "Нужно значение true.";
        if (Has(msg, "'false'"))
            return "Нужно значение false.";
        if (Has(msg, "'null'"))
            return "Нужно значение null.";
        return "Сломано слово true, false или null.";
    }

    static string StripJsonTail(string msg)
    {
        int at = msg.IndexOf(" LineNumber:", StringComparison.OrdinalIgnoreCase);
        return at > 0 ? msg[..at].Trim() : msg;
    }

    static string StripXmlTail(string msg)
    {
        var tail = Regex.Match(msg, @"^(.*?)\s+Line\s+\d+,\s*position\s+\d+\.?\s*$", RegexOptions.IgnoreCase);
        return tail.Success ? tail.Groups[1].Value.Trim() : msg;
    }

    static string CleanName(string name)
    {
        string text = Flat(name).Trim('\'', '"', ' ');
        if (text.Length == 0)
            return "без имени";
        return text.Length <= 40 ? text : text[..40];
    }

    static string Flat(string? message) =>
        (message ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();

    static string Clip(string text) => text.Length <= 180 ? text : text[..180];

    static bool Has(string hay, params string[] needles)
    {
        foreach (string n in needles)
        {
            if (hay.Contains(n, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
