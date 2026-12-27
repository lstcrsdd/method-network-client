// Copyright (C) 2026  Kovalyov Georgiy
// This file is part of Method.
//
// Method is free software: you can redistribute it and/or modify it under the
// terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version. See LICENSE for details.

using System.Globalization;
using System.Text.Json;
using Method.Core.Models;

namespace Method.Core.Core;

/// <summary>
/// Собирает конфигурацию sing-box из <see cref="ServerProfile"/> для режима TUN.
///
/// Схема выверена против sing-box 1.13.x (<c>sing-box check</c>):
/// <list type="bullet">
///   <item><c>route.default_domain_resolver</c> обязателен (миграция 1.12);</item>
///   <item>новый формат DNS-серверов (<c>type</c>/<c>server</c>);</item>
///   <item>анализ трафика и перехват DNS — действия маршрута, а не поля inbound.</item>
/// </list>
///
/// Отличия от macOS ровно два, и оба выстраданы на живых машинах: стек TUN и
/// строгая маршрутизация. Оба описаны на месте.
/// </summary>
public static class SingBoxConfigBuilder
{
    /// <summary>
    /// Имя нашего адаптера туннеля. Вынесено наружу, чтобы проверка на чужой VPN
    /// не приняла за чужой наш собственный — поднятый, например, до открытия окна.
    /// </summary>
    public const string TunnelInterfaceName = "Method";

    public sealed record Options
    {
        /// <summary>Адрес Clash API (управление и статистика трафика).</summary>
        public string ClashController { get; init; } = "127.0.0.1:9090";

        /// <summary>
        /// Секрет Clash API. Умолчания намеренно нет: зашитый в открытый исходник
        /// секрет — это отсутствие секрета. Приложение выдаёт случайный на запуск.
        /// </summary>
        public required string ClashSecret { get; init; }

        /// <summary>
        /// Уровень журнала движка.
        ///
        /// <para>Не «info», хотя для разбора неполадок он и удобнее. На этом
        /// уровне движок пишет каждое соединение, каждый ответ DNS и путь к
        /// программе, которая соединение открыла, — то есть в журнале на диске
        /// оказывается подробная хроника: чем человек пользуется и куда ходит.
        /// Для клиента, который ставят ровно затем, чтобы этого не было видно,
        /// такой файл — своя же дыра, тем более что первым делом его прикладывают
        /// к жалобе «не работает».</para>
        ///
        /// <para>На «warn» остаётся то, ради чего журнал и нужен: отказы, разрывы
        /// и причины падения движка.</para>
        /// </summary>
        public string LogLevel { get; init; } = "warn";

        /// <summary>
        /// MTU. 1380, а не 1400: наружу пакет уходит внутри датаграммы QUIC вместе
        /// с заголовками Hysteria2/QUIC/UDP/IP, и при 1400 итог не пролезал в путь
        /// мобильного оператора — соединение флапало, а DNS не укладывался в
        /// таймаут. 1380 оставляет около 70 байт запаса.
        /// </summary>
        public int Mtu { get; init; } = 1380;

        /// <summary>
        /// Имя сетевого адаптера. Задаётся явно, потому что иначе Wintun называет
        /// адаптер по-своему, и найти его потом, чтобы убрать за собой, не по чему.
        /// </summary>
        public string InterfaceName { get; init; } = TunnelInterfaceName;

        /// <summary>
        /// Стек TUN. На Windows «gvisor», а не «system», как на macOS.
        /// Значение проверяется по списку: править настройки руками — штатный
        /// способ разобраться, а опечатка вроде «System» с большой буквы проходит
        /// насквозь и роняет движок сырым «unknown stack» уже в рантайме.
        /// </summary>
        public string TunStack { get; init; } = "gvisor";

        /// <summary>
        /// Строгая маршрутизация. На Windows выключена, и это не небрежность:
        /// её агрессивные правила WFP на части машин (антивирус, сторонний
        /// брандмауэр, нестандартный сетевой стек) блокировали весь трафик —
        /// «подключено, но ничего не грузится». Поведение машинно-зависимое, на
        /// машине разработчика конфликта нет, поэтому проверкой оно не ловится.
        /// Автоматические маршруты остаются: трафик идёт через туннель, просто
        /// без жёстких противоутечных фильтров.
        ///
        /// Утечку закрывает не эта настройка, а правило брандмауэра, которое
        /// ставится на время работы туннеля.
        /// </summary>
        public bool StrictRoute { get; init; }

        /// <summary>
        /// Правила человека: что вести мимо туннеля, а что в него.
        ///
        /// <para>Порядок сохраняется — движок применяет первое подошедшее. Они
        /// встают после служебных правил, но до правила о частных адресах:
        /// иначе локальную сеть нельзя было бы завернуть в туннель, даже если
        /// это ровно то, что человеку нужно. Единственное, что пользовательским
        /// правилом не перебить, — адрес самой ноды: пакеты к ней обязаны идти
        /// мимо туннеля, который они же и поднимают.</para>
        /// </summary>
        public IReadOnlyList<RouteRule> Rules { get; init; } = [];

        /// <summary>
        /// Узлы полос: те, на которые ссылаются правила с
        /// <see cref="RouteAim.Node"/>.
        ///
        /// <para>Движок поднимает их вместе с основным, одним процессом: каждый
        /// узел — свой исходящий, а правило уводит соединение на нужный. Поэтому
        /// «Telegram через Финляндию, торренты мимо, остальное через Литву»
        /// работает без переподключения и без второго туннеля.</para>
        ///
        /// <para>Список собирает вызывающий, и в нём должны быть ровно те узлы,
        /// что названы правилами: лишний узел — это лишнее соединение, которое
        /// движок будет держать впустую.</para>
        /// </summary>
        public IReadOnlyList<ServerProfile> LaneNodes { get; init; } = [];

        /// <summary>
        /// Доверить выбор узла клиенту: весь трафик, не описанный правилами,
        /// идёт через тот узел, что отвечает быстрее прочих, и переезжает на
        /// другой, когда обстановка меняется.
        ///
        /// <para>Автоматика — фон, а не замена сценариям. Правила стоят выше неё
        /// и перекрывают её точечно: «Tor только через Hysteria2» выполняется
        /// буквально, а всё остальное продолжает разбираться само.</para>
        /// </summary>
        public bool Autopilot { get; init; }

        /// <summary>
        /// Узлы, среди которых выбирает автоматика. Обычно это всё, что есть у
        /// человека; пустой список означает, что выбирать не из чего — тогда
        /// автоматика не собирается вовсе, и работает обычный узел.
        /// </summary>
        public IReadOnlyList<ServerProfile> AutoNodes { get; init; } = [];

        /// <summary>
        /// Выбор ведёт ядро, а не движок.
        ///
        /// <para>Группа автоматики тогда собирается переключателем: движок сам
        /// ничего не решает и держит тот узел, на который его поставили. Решает
        /// ядро — по своим замерам, полосам и порогам, общим для всех платформ.</para>
        ///
        /// <para>Разница не косметическая. Переключатель меняется на ходу, через
        /// интерфейс управления: конфигурация остаётся прежней, движок не
        /// перезапускается, адаптер не пересоздаётся, открытые соединения живут.
        /// Собственный выбор движка (urltest) такой ручки не имеет — там смена
        /// решения означала бы пересборку конфигурации и новый туннель, то есть
        /// обрыв всего ради переезда одной полосы.</para>
        ///
        /// <para>Без библиотеки ядра остаётся прежний путь: движок выбирает сам.
        /// Клиент обязан работать и так — ядро ускоряет и объясняет выбор, но не
        /// является условием того, что туннель поднимется.</para>
        /// </summary>
        public bool CoreDriven { get; init; }
    }

    private static readonly string[] AllowedTunStacks = ["gvisor", "system", "mixed"];

    // MARK: Теги

    public const string ProxyTag = "proxy";
    private const string DirectTag = "direct";

    /// <summary>
    /// Группа, выбирающая узел сама. Движок держит её как обычный исходящий и
    /// сам переспрашивает узлы по кругу: правилу достаточно указать на неё.
    /// </summary>
    public const string AutoTag = "auto";

    /// <summary>Резолвер внутри туннеля — всё, что ядро разрешает само.</summary>
    private const string RemoteDnsTag = "remote";

    /// <summary>Резолвер мимо туннеля — только адрес самой ноды.</summary>
    private const string BootstrapDnsTag = "bootstrap";

    // MARK: Сборка

    /// <summary>Конфигурация в виде дерева словарей.</summary>
    public static Dictionary<string, object?> Build(ServerProfile profile, Options options)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ClashSecret);

        if (!AllowedTunStacks.Contains(options.TunStack, StringComparer.Ordinal))
            throw new ArgumentException(
                $"Неизвестный стек TUN «{options.TunStack}». Допустимы: {string.Join(", ", AllowedTunStacks)}.",
                nameof(options));

        // Адрес самой ноды разрешается отдельным резолвером, мимо туннеля. Иначе
        // получается замыкание: чтобы поднять туннель, надо узнать адрес ноды
        // (у Trojan это домен, а не IP), а чтобы узнать адрес — нужен уже
        // поднятый туннель.
        var proxy = Outbound(profile);
        proxy["domain_resolver"] = new Dictionary<string, object?> { ["server"] = BootstrapDnsTag };

        // Узлы полос и автоматики идут рядом с основным, каждый под своим тегом.
        // Адрес у них разрешается тем же резолвером мимо туннеля и по той же
        // причине.
        var outbounds = new List<object> { proxy };

        foreach (var node in ExtraNodes(profile, options))
        {
            var lane = Outbound(node);
            lane["tag"] = LaneTag(node.Id);
            lane["domain_resolver"] = new Dictionary<string, object?> { ["server"] = BootstrapDnsTag };

            outbounds.Add(lane);
        }

        // Группа автоматического выбора. Она нужна только когда человек доверил
        // выбор клиенту: пустая группа гоняла бы проверки по кругу впустую.
        if (AutoGroup(profile, options) is { } auto) outbounds.Add(auto);

        outbounds.Add(new Dictionary<string, object?> { ["type"] = "direct", ["tag"] = DirectTag });

        return new Dictionary<string, object?>
        {
            ["log"] = new Dictionary<string, object?> { ["level"] = options.LogLevel, ["timestamp"] = true },
            ["dns"] = Dns(profile),
            ["inbounds"] = new object[] { TunInbound(options) },
            ["outbounds"] = outbounds.ToArray(),
            ["route"] = Route(profile, options),
            ["experimental"] = new Dictionary<string, object?>
            {
                ["clash_api"] = new Dictionary<string, object?>
                {
                    ["external_controller"] = options.ClashController,
                    ["secret"] = options.ClashSecret,
                },
            },
        };
    }

    /// <summary>Готовый JSON для <c>sing-box run -c</c>.</summary>
    public static string BuildJson(ServerProfile profile, Options options) =>
        JsonSerializer.Serialize(Build(profile, options), ConfigJsonOptions);

    /// <summary>Проверка доступности через API движка без входа для транзитного трафика.</summary>
    public static string BuildProbeJson(ServerProfile profile, int listenPort, string secret, string? bindInterface = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        ArgumentOutOfRangeException.ThrowIfLessThan(listenPort, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(listenPort, 65535);

        var proxy = Outbound(profile);
        if (!string.IsNullOrEmpty(bindInterface)) proxy["bind_interface"] = bindInterface;

        var config = new
        {
            log = new { level = "error", timestamp = true },
            outbounds = new[] { proxy },
            route = new { final = ProxyTag },
            experimental = new
            {
                clash_api = new { external_controller = $"127.0.0.1:{listenPort}", secret },
            },
        };

        return JsonSerializer.Serialize(config, ConfigJsonOptions);
    }

    private static readonly JsonSerializerOptions ConfigJsonOptions = new()
    {
        WriteIndented = true,
        // Косые черты в путях WebSocket и в именах gRPC-сервисов должны остаться
        // косыми чертами: конфигурацию читают глазами, когда что-то не встало.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // MARK: Секции

    private static Dictionary<string, object?> Dns(ServerProfile profile) => new()
    {
        ["servers"] = new object[]
        {
            // Обычный DNS внутрь туннеля, а не DNS-over-TLS. DoT держит долгоживущий
            // сеанс TCP, и внутри QUIC он залипал: соединение к 1.1.1.1:853 висело
            // десятками секунд и валилось в «context deadline exceeded», из-за чего
            // вставал резолв и весь клиент выглядел нерабочим при живом туннеле.
            // Приватность не страдает — запрос идёт внутри шифрованного канала.
            new Dictionary<string, object?>
            {
                ["tag"] = RemoteDnsTag, ["type"] = RemoteDnsTransport(profile), ["server"] = "1.1.1.1",
                ["detour"] = ProxyTag,
            },
            // Единственный резолвер, ходящий мимо туннеля, и нужен он ровно для
            // одного: узнать адрес самой ноды до того, как туннель встал. Ссылается
            // на него только domain_resolver у proxy-outbound — ни final, ни какое
            // бы то ни было правило сюда не ведут, поэтому имена, которые открывает
            // человек, сюда попасть не могут.
            //
            // detour здесь ставить нельзя: ядро отвечает FATAL «detour to an empty
            // direct outbound makes no sense» — проверено на 1.13.13. Отсутствие
            // detour и означает «напрямую».
            new Dictionary<string, object?>
            {
                ["tag"] = BootstrapDnsTag, ["type"] = "udp", ["server"] = "77.88.8.8",
            },
        },
        ["final"] = RemoteDnsTag,
        // Серверы бывают без IPv6, а TUN ловит и его: prefer_ipv4 давал чёрную
        // дыру на записях AAAA.
        ["strategy"] = "ipv4_only",
    };

    /// <summary>
    /// Транспорт DNS внутри туннеля: UDP, а через узлы с транспортом gRPC — TCP.
    ///
    /// <para>UDP через gRPC не проходит: каждый запрос падает с «read/write on
    /// closed pipe» — замерено на живых узлах VLESS Reality, по TCP через те же узлы
    /// ответ приходит. Сбой тихий и дорогой: DNS туннеля молчит, Windows идёт к
    /// резолверу провайдера мимо туннеля, и тот отвечает «имени нет» на всё, что
    /// заблокировано. На живой машине так «не существовал» YouTube при исправном
    /// туннеле, а Google открывался, отчего поломка выглядела выборочной.</para>
    ///
    /// <para>Через остальные транспорты UDP оставлен: на нём DNS работал всегда, и
    /// одно постоянное соединение TCP на весь резолв — лишняя точка залипания.</para>
    /// </summary>
    internal static string RemoteDnsTransport(ServerProfile profile) =>
        !string.IsNullOrEmpty(profile.Parameters.VlessReality?.GrpcServiceName)
        || !string.IsNullOrEmpty(profile.Parameters.Trojan?.GrpcServiceName)
            ? "tcp"
            : "udp";

    private static Dictionary<string, object?> TunInbound(Options options) => new()
    {
        ["type"] = "tun",
        ["tag"] = "tun-in",
        ["interface_name"] = options.InterfaceName,
        // Только IPv4, и это тоже разбор живого отказа: с IPv6-адресом движок падал
        // на старте с «configure tun interface: set ipv6 address: Element not found»
        // и оставлял после себя полусозданный адаптер Wintun. Следующая попытка
        // подключения об этот обломок подвисала на десятки секунд и заканчивалась
        // таймаутом — со стороны «клиент сломался сам по себе».
        //
        // 198.18.0.0/15 — диапазон RFC 2544, отведённый под тестирование
        // оборудования; реальные сети им не пользуются. Раньше здесь было
        // 172.18.0.1/30, и это ломало клиент в корпоративных сетях: офисный
        // маршрутизатор раздавал маршрут на весь 172.16/12, наш адрес оказывался
        // внутри чужого маршрута, и туннель не вставал. Снаружи всё выглядело
        // как «сервер не отвечает».
        ["address"] = new object[] { "198.18.2.1/30" },
        ["mtu"] = options.Mtu,
        ["auto_route"] = true,
        ["strict_route"] = options.StrictRoute,
        ["stack"] = options.TunStack,
    };

    private static Dictionary<string, object?> Route(ServerProfile profile, Options options) => new()
    {
        // Всё, что ядро разрешает само, уходит внутрь туннеля. Замыкания не
        // возникает: адрес самой ноды разрешает domain_resolver у proxy-outbound,
        // а не этот резолвер.
        //
        // Следствие, о котором надо знать: соединение, отправленное правилом в
        // direct по доменному имени (сегодня такое правило ровно одно — адрес
        // самой ноды), резолвится через туннель. Выбор в пользу отказа-закрытия:
        // при мёртвом туннеле имя не разрешится вовсе, зато мимо туннеля не уйдёт
        // ничего.
        ["default_domain_resolver"] = new Dictionary<string, object?> { ["server"] = RemoteDnsTag },
        ["rules"] = Rules(profile, options),

        // Последнее слово. Обычно основной узел, а при доверенном выборе —
        // группа автоматики. Правила стоят выше и перекрывают её точечно:
        // «этот трафик только таким узлом» выполняется буквально, всё
        // остальное продолжает разбираться само.
        ["final"] = AutoUsable(profile, options) ? AutoTag : ProxyTag,
        ["auto_detect_interface"] = true,
    };

    /// <summary>
    /// Правила маршрутизации по порядку применения: служебные, адрес ноды,
    /// правила человека, частные адреса.
    /// </summary>
    private static object[] Rules(ServerProfile profile, Options options)
    {
        var rules = new List<object>
        {
            new Dictionary<string, object?> { ["action"] = "sniff" },
            new Dictionary<string, object?> { ["protocol"] = "dns", ["action"] = "hijack-dns" },
            ServerDirectRule(profile.Host),
        };

        // Адрес каждого узла полосы — тоже мимо туннеля, и по той же причине,
        // что и основной: пакеты к нему не должны идти в туннель, который они
        // же и поднимают. Повторные адреса пропускаем: одно правило на адрес.
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { profile.Host };

        foreach (var node in ExtraNodes(profile, options))
            if (known.Add(node.Host))
                rules.Add(ServerDirectRule(node.Host));

        var lanes = ExtraNodes(profile, options).Select(n => n.Id).ToHashSet();

        foreach (var rule in options.Rules)
        {
            if (!rule.Enabled || string.IsNullOrWhiteSpace(rule.Value)) continue;

            rules.Add(UserRule(rule, lanes));
        }

        rules.Add(new Dictionary<string, object?> { ["ip_is_private"] = true, ["outbound"] = DirectTag });

        return rules.ToArray();
    }

    /// <summary>
    /// Правило человека. Домен берём вместе с поддоменами: написав «example.com»,
    /// имеют в виду и «www.example.com» — обратное пришлось бы объяснять.
    /// </summary>
    private static Dictionary<string, object?> UserRule(RouteRule rule, IReadOnlySet<Guid> lanes)
    {
        var outbound = rule.Aim switch
        {
            // Обход туннеля разрешает лишь явное, понятное клиенту правило.
            // В файле более новой версии могут быть незнакомые значения enum.
            RouteAim.Direct when Enum.IsDefined(rule.Match) => DirectTag,

            // Узел полосы — только если он и правда поднят. Ссылка на удалённый
            // узел не должна тихо выкидывать трафик мимо туннеля: правило
            // писали, чтобы он шёл через VPN, и при пропаже узла оно работает
            // как обычное «через туннель».
            RouteAim.Node when rule.Node is { } id && lanes.Contains(id) => LaneTag(id),
            _ => ProxyTag,
        };

        // В sing-box 1.13 точное сравнение process_name и process_path учитывает
        // регистр. В Windows имя часто отличается от введённого только регистром.
        // Сопоставляем весь путь или последнее имя целиком, без шаблонов от пользователя.
        var (key, value) = rule.Match switch
        {
            RouteMatch.Cidr => ("ip_cidr", rule.Value),
            RouteMatch.Process => ("process_path_regex", @"(?i)(^|[\\/])" + Literal(rule.Value) + "$"),
            RouteMatch.ProcessPath => ("process_path_regex", "(?i)^" + Literal(rule.Value.Replace('/', '\\')) + "$"),
            _ => ("domain_suffix", rule.Value),
        };

        return new Dictionary<string, object?> { [key] = new[] { value }, ["outbound"] = outbound };

        // Экранируем только метасимволы, которые понимает regexp в Go.
        static string Literal(string text)
        {
            var result = new System.Text.StringBuilder(text.Length);
            foreach (var c in text)
            {
                if (@"\.+*?()|[]{}^$".Contains(c)) result.Append('\\');
                result.Append(c);
            }
            return result.ToString();
        }
    }

    /// <summary>
    /// Все узлы, которые поднимаются рядом с основным: названные правилами
    /// полосы и, если выбор доверен клиенту, те, среди которых он выбирает.
    ///
    /// <para>Без повторов и без основного: он уже стоит исходящим «proxy», и
    /// второй раз занял бы соединение впустую.</para>
    /// </summary>
    private static IEnumerable<ServerProfile> ExtraNodes(ServerProfile main, Options options)
    {
        var nodes = options.Autopilot
            ? options.LaneNodes.Concat(options.AutoNodes)
            : options.LaneNodes;

        return nodes.Where(node => node.Id != main.Id).DistinctBy(node => node.Id);
    }

    /// <summary>
    /// Есть ли кому выбирать. Одинокий узел — это проверки по кругу ради
    /// решения, которое предрешено; а «final» на несобранную группу движок
    /// вовсе не принимает и падает с «outbound not found».
    /// </summary>
    private static bool AutoUsable(ServerProfile main, Options options) =>
        options.Autopilot && ExtraNodes(main, options).Any();

    /// <summary>
    /// Из чего состоит группа автоматики: тег исходящего и узел за ним.
    ///
    /// <para>Открыто наружу нарочно. Тот, кто будет группу переключать и мерить
    /// её маршруты, обязан знать ровно тот же состав, что попал в конфигурацию;
    /// собери он его сам по тому же правилу — правило существовало бы в двух
    /// местах и разошлось бы при первой же правке. Расхождение вышло бы немым:
    /// замеры легли бы на маршруты, которых в группе нет.</para>
    ///
    /// <para>Пусто, когда группы нет вовсе.</para>
    /// </summary>
    public static IReadOnlyList<(string Tag, ServerProfile Node)> AutoMembers(ServerProfile main, Options options)
    {
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(options);

        if (!AutoUsable(main, options)) return [];

        var members = new List<(string, ServerProfile)> { (ProxyTag, main) };
        members.AddRange(ExtraNodes(main, options).Select(node => (LaneTag(node.Id), node)));

        return members;
    }

    /// <summary>
    /// Группа автоматического выбора: движок сам переспрашивает узлы и держит
    /// тот, что отвечает быстрее. Пусто, когда выбор клиенту не доверен.
    /// </summary>
    private static Dictionary<string, object?>? AutoGroup(ServerProfile main, Options options)
    {
        if (!AutoUsable(main, options)) return null;

        var members = AutoMembers(main, options).Select(m => m.Tag).ToList();

        // Ядро ведёт выбор — группа становится переключателем, за который оно и
        // дёргает через интерфейс управления, без пересборки конфигурации.
        if (options.CoreDriven)
        {
            return new Dictionary<string, object?>
            {
                ["type"] = "selector",
                ["tag"] = AutoTag,
                ["outbounds"] = members.ToArray(),

                // Пока ядро не набрало замеров, стоит основной узел — тот, что
                // человек выбрал руками. Начинать с чужого узла нельзя: первые
                // минуты после запуска ядро ещё не уверено ни в чём, и «умный»
                // выбор в это время был бы просто случайным.
                ["default"] = ProxyTag,

                // Открытые соединения при переключении не рвём: полоса переезжает
                // ради нового трафика, а не ради того, чтобы уронить идущую
                // загрузку. Если прежний маршрут и правда умер, его соединения
                // отвалятся сами — обрывать заодно живые смысла нет.
                ["interrupt_exist_connections"] = false,
            };
        }

        return new Dictionary<string, object?>
        {
            ["type"] = "urltest",
            ["tag"] = AutoTag,
            ["outbounds"] = members.ToArray(),

            // Проверяем страницей без содержимого: она отвечает быстро и
            // одинаково по всему миру, то есть меряет путь, а не чужой сервер.
            ["url"] = "https://www.gstatic.com/generate_204",
            ["interval"] = "3m",

            // Запас, ниже которого узлы считаются равными. Без него клиент
            // прыгал бы между двумя одинаково быстрыми на каждой проверке,
            // обрывая соединения на ровном месте.
            ["tolerance"] = 60,
        };
    }

    /// <summary>
    /// Тег исходящего для полосы. Берём начало опознавателя: имя узла сюда не
    /// годится — оно приходит из подписки, меняется вместе с ней и вообще может
    /// содержать что угодно, вплоть до эмодзи.
    /// </summary>
    public static string LaneTag(Guid id) => "lane-" + id.ToString("N")[..8];

    /// <summary>
    /// Сама нода — мимо туннеля. Без этого правила пакеты к ней уходили бы в
    /// туннель, который они же и поднимают.
    /// </summary>
    private static Dictionary<string, object?> ServerDirectRule(string host)
    {
        if (host.Contains(':'))
            return new Dictionary<string, object?> { ["ip_cidr"] = new[] { host + "/128" }, ["outbound"] = DirectTag };

        if (IsIPv4Address(host))
            return new Dictionary<string, object?> { ["ip_cidr"] = new[] { host + "/32" }, ["outbound"] = DirectTag };

        return new Dictionary<string, object?> { ["domain"] = new[] { host }, ["outbound"] = DirectTag };
    }

    private static bool IsIPv4Address(string host)
    {
        var parts = host.Split('.');
        if (parts.Length != 4) return false;

        foreach (var part in parts)
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var octet)) return false;
            if (octet is < 0 or > 255) return false;
        }

        return true;
    }

    // MARK: Outbound по протоколу

    /// <summary>Outbound одного маршрута. Открыт, потому что он же нужен схеме с полосами.</summary>
    public static Dictionary<string, object?> Outbound(ServerProfile profile) => profile.Parameters.Kind switch
    {
        VpnProtocol.Hysteria2 => Hysteria2Outbound(profile, profile.Parameters.Hysteria2!),
        VpnProtocol.VlessReality => VlessOutbound(profile, profile.Parameters.VlessReality!),
        VpnProtocol.Trojan => TrojanOutbound(profile, profile.Parameters.Trojan!),
        VpnProtocol.Shadowsocks => ShadowsocksOutbound(profile, profile.Parameters.Shadowsocks!),
        _ => throw new ArgumentOutOfRangeException(nameof(profile), profile.Parameters.Kind, "Неизвестный протокол"),
    };

    private static Dictionary<string, object?> Hysteria2Outbound(ServerProfile profile, Hysteria2Parameters p)
    {
        var outbound = new Dictionary<string, object?>
        {
            ["type"] = "hysteria2",
            ["tag"] = ProxyTag,
            ["server"] = profile.Host,
            ["server_port"] = profile.Port,
            ["password"] = p.Password,
            ["tls"] = new Dictionary<string, object?>
            {
                ["enabled"] = true,
                ["server_name"] = string.IsNullOrEmpty(p.Sni) ? profile.Host : p.Sni,
                ["insecure"] = p.AllowInsecure,
                ["alpn"] = p.Alpn,
            },
        };

        if (p.UpMbps is { } up) outbound["up_mbps"] = up;
        if (p.DownMbps is { } down) outbound["down_mbps"] = down;
        if (!string.IsNullOrEmpty(p.ObfsPassword))
            outbound["obfs"] = new Dictionary<string, object?> { ["type"] = "salamander", ["password"] = p.ObfsPassword };

        // Прыжки по портам намеренно не включаются, хотя поля для них в модели
        // есть. Замер по четыре запроса на каждый из шести инстансов: с прыжками
        // проходило 0–2 из 4, на фиксированном порту — 4 из 4 везде. За NAT смена
        // порта раз в тридцать секунд плодит записи трансляции быстрее, чем
        // маршрутизатор успевает их удерживать, и часть сессий отваливается.
        return outbound;
    }

    private static Dictionary<string, object?> VlessOutbound(ServerProfile profile, VlessRealityParameters p)
    {
        var outbound = new Dictionary<string, object?>
        {
            ["type"] = "vless",
            ["tag"] = ProxyTag,
            ["server"] = profile.Host,
            ["server_port"] = profile.Port,
            ["uuid"] = p.Uuid,
            ["packet_encoding"] = "xudp",
            ["tls"] = new Dictionary<string, object?>
            {
                ["enabled"] = true,
                ["server_name"] = p.Sni,
                ["utls"] = new Dictionary<string, object?> { ["enabled"] = true, ["fingerprint"] = p.Fingerprint },
                ["reality"] = new Dictionary<string, object?>
                {
                    ["enabled"] = true,
                    ["public_key"] = p.PublicKey,
                    ["short_id"] = p.ShortId,
                },
            },
        };

        if (!string.IsNullOrEmpty(p.GrpcServiceName))
        {
            // gRPC несовместим с flow: Vision работает только поверх голого TCP, и
            // вместе они дают отказ аутентификации на стороне сервера — соединение
            // принимается, но данные не идут.
            outbound["transport"] = new Dictionary<string, object?>
            {
                ["type"] = "grpc",
                ["service_name"] = p.GrpcServiceName,
            };
        }
        else if (!string.IsNullOrEmpty(p.Flow))
        {
            outbound["flow"] = p.Flow;
        }

        return outbound;
    }

    /// <summary>
    /// Trojan поверх настоящего TLS. В отличие от Reality тут ничего не
    /// подделывается: сервер предъявляет подлинный сертификат, поэтому
    /// server_name обязан совпадать с именем в нём. Клиента без верного пароля
    /// сервер отправляет на запасной сайт — снаружи это неотличимо от HTTPS.
    /// </summary>
    private static Dictionary<string, object?> TrojanOutbound(ServerProfile profile, TrojanParameters p)
    {
        var tls = new Dictionary<string, object?>
        {
            ["enabled"] = true,
            ["server_name"] = string.IsNullOrEmpty(p.Sni) ? profile.Host : p.Sni,
            ["insecure"] = p.AllowInsecure,
        };

        if (!string.IsNullOrEmpty(p.Fingerprint))
            tls["utls"] = new Dictionary<string, object?> { ["enabled"] = true, ["fingerprint"] = p.Fingerprint };

        var outbound = new Dictionary<string, object?>
        {
            ["type"] = "trojan",
            ["tag"] = ProxyTag,
            ["server"] = profile.Host,
            ["server_port"] = profile.Port,
            ["password"] = p.Password,
            ["tls"] = tls,
        };

        if (!string.IsNullOrEmpty(p.GrpcServiceName))
        {
            outbound["transport"] = new Dictionary<string, object?>
            {
                ["type"] = "grpc",
                ["service_name"] = p.GrpcServiceName,
            };
        }
        else if (!string.IsNullOrEmpty(p.WsPath))
        {
            var ws = new Dictionary<string, object?> { ["type"] = "ws", ["path"] = p.WsPath };
            if (!string.IsNullOrEmpty(p.WsHost))
                ws["headers"] = new Dictionary<string, object?> { ["Host"] = p.WsHost };
            outbound["transport"] = ws;
        }

        return outbound;
    }

    /// <summary>
    /// Shadowsocks. Ни TLS, ни рукопожатия — просто шифрованный поток, и потому
    /// форма трафика непохожа ни на Reality, ни на QUIC: полезен как ещё один
    /// независимый путь, когда остальные распознают.
    ///
    /// Имя шифра передаётся ядру как есть: список поддерживаемых у sing-box свой,
    /// и подменять его догадками нельзя.
    /// </summary>
    private static Dictionary<string, object?> ShadowsocksOutbound(ServerProfile profile, ShadowsocksParameters p) => new()
    {
        ["type"] = "shadowsocks",
        ["tag"] = ProxyTag,
        ["server"] = profile.Host,
        ["server_port"] = profile.Port,
        ["method"] = p.Method,
        ["password"] = p.Password,
    };
}
