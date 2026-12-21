namespace Zwmenu.Services;

/// <summary>Короткие объяснения ключей сервера Minecraft и соседних конфигов.</summary>
public static class CodeExplain
{
    public static string Explain(string? path, string text, int line, string? selected)
    {
        string file = Path.GetFileName(path ?? "");
        string key = PickKey(text, line, selected);
        if (key.Length == 0)
            return "Поставьте курсор на имя параметра или выделите его.";

        string? say = Lookup(file, key);
        string note = NearbyComment(text, line);
        if (say == null)
        {
            if (note.Length > 0)
                return "Своего объяснения для «" + key + "» пока нет.\nВ файле рядом написано: " + note;
            return "Своего объяснения для «" + key + "» пока нет. Это имя параметра в файле " + (file.Length == 0 ? "конфига" : file) + ".";
        }

        if (note.Length > 0 && !say.Contains(note, StringComparison.OrdinalIgnoreCase))
            return say + "\nВ файле рядом написано: " + note;
        return say;
    }

    public static string PickKey(string text, int line, string? selected)
    {
        string pick = (selected ?? "").Trim().Trim('"', '\'');
        if (IsKeyToken(pick))
            return Leaf(pick);

        string[] lines = Split(text);
        if (line < 1 || line > lines.Length)
            return "";
        string raw = lines[line - 1];
        string trim = raw.Trim();
        if (trim.Length == 0 || trim.StartsWith('#') || trim.StartsWith('!') || trim.StartsWith(';'))
            return "";

        int colon = IndexOfSep(trim);
        if (colon <= 0)
            return IsKeyToken(trim) ? Leaf(trim) : "";
        string key = trim[..colon].Trim().Trim('"', '\'');
        return IsKeyToken(key) ? key : "";
    }

    public static void SelfCheck()
    {
        string end = Explain("bukkit.yml", "settings:\n  allow-end: false\n", 2, "allow-end");
        if (!end.Contains("world_the_end", StringComparison.Ordinal) || !end.Contains("Края", StringComparison.Ordinal))
            throw new InvalidOperationException("объяснение края");
        string motd = Explain("server.properties", "motd=Hi\n", 1, null);
        if (!motd.Contains("списке серверов", StringComparison.Ordinal))
            throw new InvalidOperationException("объяснение motd");
        string white = Explain("spigot.yml", "messages:\n  whitelist: You are not whitelisted\n", 2, null);
        if (!white.Contains("белом списке", StringComparison.Ordinal))
            throw new InvalidOperationException("объяснение whitelist");
        if (PickKey("settings:\n  allow-end: false\n", 2, null) != "allow-end")
            throw new InvalidOperationException("ключ строки");
    }

    static string? Lookup(string file, string key)
    {
        string leaf = Leaf(key);
        if (file.Equals("server.properties", StringComparison.OrdinalIgnoreCase) && Props.TryGetValue(leaf, out var prop))
            return prop;
        if (file.Equals("bukkit.yml", StringComparison.OrdinalIgnoreCase) && Bukkit.TryGetValue(leaf, out var bukkit))
            return bukkit;
        if (file.Equals("spigot.yml", StringComparison.OrdinalIgnoreCase) && Spigot.TryGetValue(leaf, out var spigot))
            return spigot;
        if (file.Contains("paper", StringComparison.OrdinalIgnoreCase) && Paper.TryGetValue(leaf, out var paper))
            return paper;
        if (Bukkit.TryGetValue(leaf, out bukkit))
            return bukkit;
        if (Spigot.TryGetValue(leaf, out spigot))
            return spigot;
        if (Props.TryGetValue(leaf, out prop))
            return prop;
        if (Paper.TryGetValue(leaf, out paper))
            return paper;
        return null;
    }

    static string NearbyComment(string text, int line)
    {
        string[] lines = Split(text);
        var bits = new List<string>();
        for (int i = line - 2; i >= 0 && bits.Count < 3; i--)
        {
            string trim = lines[i].Trim();
            if (trim.Length == 0)
                break;
            if (!(trim.StartsWith('#') || trim.StartsWith('!') || trim.StartsWith(';')))
                break;
            string body = trim.TrimStart('#', '!', ';', ' ');
            if (body.Length > 0)
                bits.Insert(0, body);
        }
        return string.Join(" ", bits);
    }

    static int IndexOfSep(string trim)
    {
        int eq = trim.IndexOf('=');
        int colon = trim.IndexOf(':');
        if (eq < 0)
            return colon;
        if (colon < 0)
            return eq;
        return Math.Min(eq, colon);
    }

    static bool IsKeyToken(string text) =>
        text.Length > 0 && text.Length < 80 && text.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ':');

    static string Leaf(string key)
    {
        int dot = key.LastIndexOf('.');
        return dot >= 0 && dot < key.Length - 1 ? key[(dot + 1)..] : key;
    }

    static string[] Split(string text) =>
        (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    static readonly Dictionary<string, string> Props = new(StringComparer.OrdinalIgnoreCase)
    {
        ["motd"] = "Текст в списке серверов. Сюда можно ставить цвета Minecraft, например §a или hex.",
        ["max-players"] = "Сколько игроков сервер пускает одновременно.",
        ["online-mode"] = "Если включено, сервер проверяет лицензию Minecraft. На пиратских клиентах вход тогда не проходит.",
        ["white-list"] = "Если включено, зайти могут только игроки из белого списка.",
        ["enforce-whitelist"] = "Если включено, сервер сразу выгоняет тех, кого убрали из белого списка.",
        ["difficulty"] = "Сложность мира: peaceful, easy, normal или hard.",
        ["gamemode"] = "Режим новых игроков: survival, creative, adventure или spectator.",
        ["force-gamemode"] = "Если включено, при входе игроку всегда ставят режим из gamemode.",
        ["pvp"] = "Разрешает игрокам бить друг друга.",
        ["hardcore"] = "Хардкор: после смерти игрок становится наблюдателем.",
        ["spawn-protection"] = "Радиус защиты точки появления в блоках. Ноль снимает защиту.",
        ["view-distance"] = "Сколько чанков сервер показывает игроку вокруг.",
        ["simulation-distance"] = "Сколько чанков вокруг игрока сервер продолжает считать: мобы, рост, редстоун.",
        ["level-name"] = "Имя папки основного мира. Обычно world.",
        ["level-seed"] = "Сид генерации мира. Пустое значение даёт случайный мир.",
        ["level-type"] = "Тип мира, например minecraft:normal или minecraft:flat.",
        ["generator-settings"] = "Дополнительные настройки генератора, чаще всего для плоского мира.",
        ["generate-structures"] = "Разрешает деревни, крепости и другие готовые постройки.",
        ["allow-nether"] = "Разрешает Нижний мир. Если выключить, портал в ад не сработает.",
        ["server-port"] = "Порт, на котором сервер ждёт игроков. Обычно 25565.",
        ["server-ip"] = "Адрес, который слушает сервер. Пустое значение слушает все адреса машины.",
        ["enable-query"] = "Открывает ответ на запросы списка и онлайна.",
        ["query.port"] = "Порт для запросов query.",
        ["enable-rcon"] = "Включает удалённую консоль RCON.",
        ["rcon.port"] = "Порт RCON.",
        ["rcon.password"] = "Пароль RCON. Его нельзя оставлять пустым, если RCON включён.",
        ["enable-command-block"] = "Разрешает командные блоки.",
        ["spawn-animals"] = "Разрешает появление мирных животных.",
        ["spawn-monsters"] = "Разрешает появление враждебных мобов.",
        ["spawn-npcs"] = "Разрешает жителей в деревнях.",
        ["allow-flight"] = "Разрешает полёт, если его даёт мод или плагин. Без этого сервер может кикнуть за полёт.",
        ["max-world-size"] = "Предельный радиус мира в блоках.",
        ["max-tick-time"] = "Если тик длится дольше этого времени в миллисекундах, сторож может остановить сервер. Минус один отключает сторожа.",
        ["network-compression-threshold"] = "С какого размера пакета сервер начинает сжатие. Минус один выключает сжатие.",
        ["prevent-proxy-connections"] = "Пытается отсечь вход через некоторые прокси и VPN.",
        ["require-resource-pack"] = "Если включено, игрок должен принять набор ресурсов сервера.",
        ["resource-pack"] = "Ссылка на набор ресурсов сервера.",
        ["resource-pack-sha1"] = "Контрольная сумма набора ресурсов, чтобы клиент проверил файл.",
        ["resource-pack-prompt"] = "Текст просьбы принять набор ресурсов.",
        ["enforce-secure-profile"] = "Требует подписанный профиль чата. На старых клиентах вход может не пройти.",
        ["hide-online-players"] = "Прячет список игроков в ответе сервера.",
        ["log-ips"] = "Пишет адреса игроков в журнал.",
        ["pause-when-empty-seconds"] = "Через сколько секунд пустой сервер ставит мир на паузу. Минус один не ставит паузу.",
        ["sync-chunk-writes"] = "Пишет чанки на диск сразу. Надёжнее, но может давать задержки.",
        ["entity-broadcast-range-percentage"] = "Насколько далеко сервер рассылает сущности, в процентах от обычной дальности.",
        ["initial-disabled-packs"] = "Наборы данных, которые сервер не включает при старте.",
        ["initial-enabled-packs"] = "Наборы данных, которые сервер включает при старте.",
        ["management-server-enabled"] = "Включает отдельный сервер управления.",
        ["management-server-host"] = "Адрес сервера управления.",
        ["management-server-port"] = "Порт сервера управления.",
        ["management-server-secret"] = "Секрет для входа на сервер управления.",
        ["management-server-tls-enabled"] = "Включает шифрование сервера управления.",
        ["management-server-tls-keystore"] = "Файл ключей для шифрования сервера управления.",
        ["management-server-tls-keystore-password"] = "Пароль к файлу ключей сервера управления.",
        ["management-server-allowed-origins"] = "Каким источникам разрешено обращаться к серверу управления.",
        ["region-file-compression"] = "Как сжимать файлы регионов мира, например deflate.",
        ["text-filtering-config"] = "Настройка фильтра текста чата.",
        ["text-filtering-version"] = "Версия правил фильтра текста.",
        ["bug-report-link"] = "Ссылка, куда клиент может отправить отчёт об ошибке.",
        ["accepts-transfers"] = "Разрешает перевод игрока на этот сервер с другого.",
        ["rate-limit"] = "Ограничение частоты пакетов от одного клиента. Ноль снимает ограничение."
    };

    static readonly Dictionary<string, string> Bukkit = new(StringComparer.OrdinalIgnoreCase)
    {
        ["allow-end"] = "Включает мир Края. Если выключить, сервер не создаёт папку world_the_end и портал в Край не работает.",
        ["warn-on-overload"] = "Пишет в консоль предупреждение, если сервер не успевает за тиками.",
        ["permissions-file"] = "Файл прав Bukkit. Обычно permissions.yml.",
        ["update-folder"] = "Папка, откуда при следующем запуске подхватываются обновления плагинов.",
        ["plugin-profiling"] = "Собирает время работы плагинов. Нужно только для поиска тормозов.",
        ["connection-throttle"] = "Пауза в миллисекундах между входами с одного адреса. Минус один снимает паузу.",
        ["query-plugins"] = "Разрешает запросу сервера показывать список плагинов.",
        ["deprecated-verbose"] = "Пишет подробности, когда плагин зовёт устаревший метод.",
        ["shutdown-message"] = "Текст, который видят игроки при остановке сервера.",
        ["minimum-api"] = "Самая старая версия API плагина, которую сервер ещё готов загрузить.",
        ["use-map-color-cache"] = "Кэширует цвета карт, чтобы карты открывались быстрее.",
        ["monsters"] = "Предел враждебных мобов на игрока или на мир, смотря по секции spawn-limits.",
        ["animals"] = "Предел мирных животных.",
        ["water-animals"] = "Предел водных животных.",
        ["water-ambient"] = "Предел мелкой водной живности вроде рыбы окружения.",
        ["water-underground-creature"] = "Предел подземной водной живности.",
        ["axolotls"] = "Предел аксолотлей.",
        ["ambient"] = "Предел фоновых существ, например летучих мышей.",
        ["period-in-ticks"] = "Как часто, в тиках, сервер выгружает неиспользуемые чанки.",
        ["ticks-per"] = "Сколько тиков ждать между появлениями животных или мобов в этой группе.",
        ["autosave"] = "Как часто мир сам сохраняется на диск, в тиках."
    };

    static readonly Dictionary<string, string> Spigot = new(StringComparer.OrdinalIgnoreCase)
    {
        ["whitelist"] = "Сообщение игроку, которого нет в белом списке.",
        ["unknown-command"] = "Сообщение, если такой команды нет.",
        ["server-full"] = "Сообщение, когда сервер уже заполнен.",
        ["outdated-client"] = "Сообщение игроку со старой версией клиента.",
        ["outdated-server"] = "Сообщение игроку с более новой версией, чем сервер.",
        ["restart"] = "Сообщение при перезапуске через скрипт restart.",
        ["netty-threads"] = "Сколько потоков Netty обслуживают сеть. Обычно 4.",
        ["timeout-time"] = "Сколько секунд ждать ответа клиента, прежде чем оборвать связь.",
        ["restart-on-crash"] = "Пытается перезапустить сервер после падения.",
        ["restart-script"] = "Скрипт, которым сервер перезапускает сам себя.",
        ["bungeecord"] = "Включает режим за прокси BungeeCord. Включайте только если сервер стоит за таким прокси.",
        ["late-bind"] = "Откладывает привязку игрока к миру. Нужно некоторым схемам входа.",
        ["sample-count"] = "Сколько имён игроков показывать в списке серверов.",
        ["player-shuffle"] = "Как часто сервер перемешивает порядок игроков в рассылке, чтобы нагрузка шла ровнее. Ноль выключает.",
        ["user-cache-size"] = "Сколько профилей игроков сервер держит в памяти.",
        ["save-user-cache-on-stop-only"] = "Пишет кэш игроков на диск только при остановке.",
        ["moved-wrongly-threshold"] = "Насколько игрок может сместиться за тик, прежде чем сервер сочтёт движение странным.",
        ["moved-too-quickly-multiplier"] = "Во сколько раз можно превысить обычную скорость, прежде чем сервер вернёт игрока назад.",
        ["log-villager-deaths"] = "Пишет в журнал смерть жителей.",
        ["log-named-deaths"] = "Пишет в журнал смерть именных существ.",
        ["enable-spam-exclusions"] = "Не считает некоторые команды спамом.",
        ["nerf-spawner-mobs"] = "У мобов из спавнера пропадает ИИ, они только стоят.",
        ["mob-spawn-range"] = "Радиус появления мобов вокруг игрока, в чанках.",
        ["item-despawn-rate"] = "Через сколько тиков предмет на земле исчезает. Обычно 6000.",
        ["merge-radius"] = "Радиус, в котором одинаковые предметы и опыт сливаются в одну кучу.",
        ["hunger"] = "Множители голода: walk, sprint, combat и другие действия.",
        ["walk"] = "Насколько голод тратится от ходьбы.",
        ["sprint"] = "Насколько голод тратится от бега.",
        ["combat"] = "Насколько голод тратится от удара.",
        ["regen"] = "Насколько голод тратится от восстановления здоровья.",
        ["view-distance"] = "Дальность прорисовки этого мира, если задана отдельно от server.properties.",
        ["simulation-distance"] = "Дальность симуляции этого мира.",
        ["verbose"] = "Пишет в консоль больше служебных сообщений этого мира.",
        ["growth"] = "Скорость роста: cactus, cane, melon и другие культуры.",
        ["entity-activation-range"] = "С какого расстояния сервер начинает fully считать животных, мобов и прочих.",
        ["tick-inactive-villagers"] = "Считает жителей даже далеко от игроков. Тяжелее для сервера.",
        ["wake-up-inactive"] = "Через сколько тиков сервер ненадолго будит далёких существ.",
        ["villager-tick-farming"] = "Разрешает жителям заниматься грядками.",
        ["max-tnt-per-tick"] = "Сколько блоков динамита сервер обрабатывает за один тик.",
        ["hopper-amount"] = "Сколько предметов воронка переносит за раз.",
        ["dragon-death-sound-radius"] = "На каком расстоянии слышен звук смерти дракона.",
        ["seed-village"] = "Отдельный сид деревень.",
        ["seed-desert"] = "Отдельный сид пустынных колодцев.",
        ["seed-igloo"] = "Отдельный сид иглу.",
        ["seed-jungle"] = "Отдельный сид храмов джунглей.",
        ["seed-swamp"] = "Отдельный сид хижин ведьм.",
        ["seed-monument"] = "Отдельный сид подводных крепостей.",
        ["seed-shipwreck"] = "Отдельный сид кораблей.",
        ["seed-ocean"] = "Отдельный сид океанских руин.",
        ["seed-outpost"] = "Отдельный сид аванпостов.",
        ["seed-endcity"] = "Отдельный сид городов Края.",
        ["seed-slime"] = "Отдельный сид слаймовых чанков.",
        ["below-zero-generation-in-existing-chunks"] = "Догенерирует глубину ниже нуля в уже созданных чанках. Может заметно нагрузить сервер.",
        ["disable-saving"] = "Запрещает миру сохраняться. После перезапуска изменения пропадут.",
        ["thunder-chance"] = "Шанс грозы.",
        ["hanging-tick-frequency"] = "Как часто проверяются картины и рамки.",
        ["zombie-aggressive-towards-villager"] = "Зомби сами нападают на жителей.",
        ["enable-zombie-pigmen-portal-spawns"] = "Разрешает свинозомби появляться из порталов.",
        ["wither-spawn-sound-radius"] = "На каком расстоянии слышно появление иссушителя.",
        ["end-portal-sound-radius"] = "На каком расстоянии слышно открытие портала Края."
    };

    static readonly Dictionary<string, string> Paper = new(StringComparer.OrdinalIgnoreCase)
    {
        ["max-joins-per-tick"] = "Сколько игроков сервер пускает за один тик.",
        ["track-plugin-scoreboards"] = "Следит за таблицами счёта плагинов.",
        ["use-display-name-in-quit-message"] = "В сообщении о выходе показывает отображаемое имя, а не обычный ник.",
        ["fix-items-on-hopper-grab"] = "Чинит предметы, которые воронка забирает слишком рано.",
        ["armor-stands-tick"] = "Считает стойки для брони каждый тик.",
        ["prevent-moving-into-unloaded-chunks"] = "Не даёт игроку шагнуть в ещё не загруженный чанк.",
        ["delay-chunk-unloads-by"] = "На сколько держит пустой чанк перед выгрузкой.",
        ["max-auto-save-chunks-per-tick"] = "Сколько чанков автосохранение пишет за тик.",
        ["optimize-explosions"] = "Упрощает расчёт взрывов ценой небольшой точности.",
        ["treasure-maps"] = "Разрешает карты сокровищ вести к месту.",
        ["incoming-packet-threshold"] = "Порог защиты от слишком частых входящих пакетов."
    };
}
