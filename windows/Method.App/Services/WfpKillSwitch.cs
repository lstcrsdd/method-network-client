// Copyright (C) 2026  Kovalyov Georgiy
// This file is part of Method.
//
// Method is free software: you can redistribute it and/or modify it under the
// terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version. See LICENSE for details.

using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Method.Core.Tunnel;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.NetworkManagement.Ndis;
using Windows.Win32.NetworkManagement.WindowsFilteringPlatform;

namespace Method.App.Services;

/// <summary>
/// Блокировка утечки на платформе фильтрации Windows.
///
/// <para><b>Почему не правилами брандмауэра.</b> Прежняя блокировка переключала
/// политику всей машины: «запретить исходящее по умолчанию» на всех профилях.
/// У этого две беды, обе видели вживую. Первая — общий выключатель: два клиента
/// с такой блокировкой не уживаются, второй ломает первого, и оба уверены, что
/// правы. Вторая — блокировка переживала падение процесса и оставляла машину
/// без сети до ручной уборки.</para>
///
/// <para><b>Что даёт платформа фильтрации.</b> Свой подслой с собственными
/// фильтрами: политику машины не трогаем, чужие правила не переписываем.
/// А главное — сеанс объявлен динамическим, и система снимает все объекты
/// сеанса сама, как только дескриптор закрыт или процесс исчез. Блокировка
/// физически не может пережить того, кто её поставил.</para>
///
/// <para><b>Что разрешено.</b> Сам движок — он держит туннель к серверу через
/// физический адаптер. Адаптер туннеля — через него идут приложения. Петля,
/// локальная подсеть и получение адреса. Всё остальное закрыто, пока блокировка
/// включена: упал движок — прямой путь остаётся закрыт, и мимо туннеля не
/// уходит ни трафик, ни имена.</para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WfpKillSwitch : IDisposable
{
    /// <summary>
    /// При переподключении старый сеанс действует, пока не готов новый.
    /// Их объекты должны принадлежать разным динамическим сеансам.
    /// </summary>
    private readonly Guid _providerKey = Guid.NewGuid();
    private readonly Guid _subLayerKey = Guid.NewGuid();

    /// <summary>
    /// Вес подслоя. Берём высокий, но не предельный: предельный отбирает
    /// последнее слово у средств защиты, которым его отдавать не наше дело.
    /// </summary>
    private const ushort SubLayerWeight = 0x8000;

    /// <summary>Вес запрещающего фильтра — самый низкий: его перебивают разрешения.</summary>
    private const ulong BlockWeight = 1;

    /// <summary>Вес разрешающих фильтров. Выше запрета, ниже потолка.</summary>
    private const ulong AllowWeight = 10;

    /// <summary>
    /// Действия фильтра. Оба «завершающие»: подошло — решение принято, дальше
    /// по цепочке не идём. Незавершающее разрешение означало бы «не возражаю»,
    /// и последнее слово осталось бы за чужим фильтром.
    /// </summary>
    private const uint ActionBlock = 0x00000001 | 0x00001000;
    private const uint ActionPermit = 0x00000002 | 0x00001000;

    /// <summary>
    /// Дескриптор подсистемы. Обёрнут, потому что генератор границы ждёт
    /// именно защищённый дескриптор: он гарантирует, что закрытие произойдёт
    /// ровно один раз, даже если снятие блокировки и уборка сойдутся вместе.
    /// </summary>
    private sealed class EngineHandle(IntPtr handle) : SafeHandle(handle, ownsHandle: true)
    {
        public override bool IsInvalid => handle == IntPtr.Zero;

        // SafeHandle уже помечен закрытым, повторный DangerousAddRef невозможен.
        protected override bool ReleaseHandle() => PInvoke.FwpmEngineClose0(new HANDLE(handle)) == 0;
    }

    private EngineHandle? _engine;
    private bool _disposed;

    public string? LastError { get; private set; }

    public bool BlocksDirect { get; private set; }

    /// <summary>
    /// Включить блокировку. Возвращает <c>false</c> и заполняет
    /// <see cref="LastError"/>, если не вышло, — молчаливый отказ здесь означал
    /// бы «защита есть», когда её нет.
    /// </summary>
    public bool Enable(string enginePath, bool blockDirect, bool blockLanDns, bool requireTunnel = true)
    {
        Disable();

        try
        {
            ulong luid = 0;
            if (requireTunnel && !TryFindLuid(out luid))
            {
                LastError = "не найден однозначно определяемый активный адаптер Method";
                return false;
            }
            if (!Open("Method: блокировка утечки")) return false;
            if (!AddProvider()) return false;
            if (!AddSubLayer()) return false;

            // Адрес IPv6 туннелю не назначается. Без запрета глобального
            // IPv6 трафик ушёл бы на физический адаптер даже при работающем VPN.
            if (!BlockAddress(IPAddress.Parse("2000::"), 3, dnsOnly: false)) return false;
            if (blockLanDns && !BlockLanDns()) return false;
            if (blockDirect)
            {
                if (!AllowEngine(enginePath)) return false;
                if (requireTunnel && !AllowInterface(luid)) return false;
                if (!AllowLoopback()) return false;
                if (!AllowPrivateNetworks()) return false;
                if (!AllowDhcp()) return false;
                if (!BlockEverythingElse()) return false;
                BlocksDirect = true;
            }

            LastError = null;
            return true;
        }
        catch (Exception e)
        {
            Disable();
            LastError = $"блокировка не поставлена (код 0x{e.HResult:X8})";
            return false;
        }
    }

    /// <summary>Сохраняем область прежних правил DNS: частные IPv4 и подключённые локальные подсети.</summary>
    private bool BlockLanDns()
    {
        if (!BlockAddress(IPAddress.Parse("10.0.0.0"), 8, dnsOnly: true) ||
            !BlockAddress(IPAddress.Parse("172.16.0.0"), 12, dnsOnly: true) ||
            !BlockAddress(IPAddress.Parse("192.168.0.0"), 16, dnsOnly: true)) return false;

        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            foreach (var ip in adapter.GetIPProperties().UnicastAddresses)
            {
                if (ip.PrefixLength == 0 || IPAddress.IsLoopback(ip.Address)) continue;
                // Внутренний адрес DNS самого туннеля не относится к локальной сети.
                if (TunLifecycle.IsTunnelAdapter(adapter.Name, adapter.Description, ip.Address, ip.PrefixLength)) continue;
                if (!BlockAddress(ip.Address, ip.PrefixLength, dnsOnly: true)) return false;
            }
        }

        return true;
    }

    private unsafe bool BlockAddress(IPAddress address, int prefix, bool dnsOnly)
    {
        var conditions = stackalloc FWPM_FILTER_CONDITION0[3];
        conditions[0] = new FWPM_FILTER_CONDITION0
        {
            fieldKey = PInvoke.FWPM_CONDITION_IP_REMOTE_ADDRESS,
            matchType = FWP_MATCH_TYPE.FWP_MATCH_EQUAL,
        };

        // Обе структуры должны жить до последнего синхронного FwpmFilterAdd0.
        var v4 = new FWP_V4_ADDR_AND_MASK();
        var v6 = new FWP_V6_ADDR_AND_MASK();
        var ipv4 = address.AddressFamily == AddressFamily.InterNetwork;
        var bytes = address.GetAddressBytes();
        if (ipv4)
        {
            v4.mask = uint.MaxValue << (32 - prefix);
            v4.addr = BinaryPrimitives.ReadUInt32BigEndian(bytes) & v4.mask;
            conditions[0].conditionValue.type = FWP_DATA_TYPE.FWP_V4_ADDR_MASK;
            conditions[0].conditionValue.Anonymous.v4AddrMask = &v4;
        }
        else
        {
            v6.prefixLength = (byte)prefix;
            for (var i = 0; i * 8 < prefix; i++)
                v6.addr[i] = (byte)(bytes[i] & (0xFF << Math.Max(0, 8 * (i + 1) - prefix)));
            conditions[0].conditionValue.type = FWP_DATA_TYPE.FWP_V6_ADDR_MASK;
            conditions[0].conditionValue.Anonymous.v6AddrMask = &v6;
        }

        // Прямые запреты должны иметь приоритет даже перед разрешением локальной сети.
        const ulong guardWeight = AllowWeight + 1;
        if (!dnsOnly)
            return AddFilter("Внешний IPv6", false, guardWeight, conditions, 1, ipv4, !ipv4);

        conditions[1] = new FWPM_FILTER_CONDITION0
        {
            fieldKey = PInvoke.FWPM_CONDITION_IP_PROTOCOL,
            matchType = FWP_MATCH_TYPE.FWP_MATCH_EQUAL,
            conditionValue = new FWP_CONDITION_VALUE0 { type = FWP_DATA_TYPE.FWP_UINT8 },
        };
        conditions[2] = new FWPM_FILTER_CONDITION0
        {
            fieldKey = PInvoke.FWPM_CONDITION_IP_REMOTE_PORT,
            matchType = FWP_MATCH_TYPE.FWP_MATCH_EQUAL,
            conditionValue = new FWP_CONDITION_VALUE0
            {
                type = FWP_DATA_TYPE.FWP_UINT16,
                Anonymous = { uint16 = 53 },
            },
        };

        foreach (byte protocol in new byte[] { 6, 17 })
        {
            conditions[1].conditionValue.Anonymous.uint8 = protocol;
            if (!AddFilter("DNS в локальную сеть", false, guardWeight, conditions, 3, ipv4, !ipv4)) return false;
        }
        return true;
    }

    /// <summary>
    /// Снять блокировку. Достаточно закрыть сеанс: объекты динамического сеанса
    /// система убирает сама, перечислять и удалять их по одному не нужно.
    /// </summary>
    public void Disable()
    {
        if (_engine is null) return;

        // Закрытие идёт через защищённый дескриптор: он сам зовёт закрытие
        // подсистемы ровно один раз, сколько бы раз ни позвали нас.
        BlocksDirect = false;
        _engine.Dispose();
        _engine = null;
    }

    public void Dispose()
    {
        if (_disposed) return;

        _disposed = true;
        Disable();
    }

    // ── Объекты сеанса ──

    /// <summary>
    /// Открыть динамический сеанс. Динамический — ключевое слово: система
    /// снимает все его объекты сама, когда дескриптор закрыт или процесс исчез.
    /// Именно этим новая блокировка отличается от прежней, которая переживала
    /// падение и оставляла машину без сети.
    /// </summary>
    private unsafe bool Open(string title)
    {
        fixed (char* name = title)
        {
            var session = new FWPM_SESSION0
            {
                flags = PInvoke.FWPM_SESSION_FLAG_DYNAMIC,
                displayData = new FWPM_DISPLAY_DATA0 { name = name },
            };
            HANDLE opened;
            var code = PInvoke.FwpmEngineOpen0(null, 10 /* RPC_C_AUTHN_WINNT */, null, &session, &opened);
            if (code != 0) return Fail("не удалось открыть подсистему фильтрации", code);
            _engine = new EngineHandle(opened);
            return true;
        }
    }

    private unsafe bool AddProvider()
    {
        fixed (char* name = "Method")
        fixed (char* note = "Клиент Method")
        {
            var provider = new FWPM_PROVIDER0
            {
                providerKey = _providerKey,
                displayData = new FWPM_DISPLAY_DATA0 { name = name, description = note },
            };

            var code = PInvoke.FwpmProviderAdd0(_engine!, in provider, default);

            return code == 0 || Fail("не удалось объявить провайдера", code);
        }
    }

    private unsafe bool AddSubLayer()
    {
        fixed (char* name = "Method: блокировка утечки")
        {
            var layer = new FWPM_SUBLAYER0
            {
                subLayerKey = _subLayerKey,
                displayData = new FWPM_DISPLAY_DATA0 { name = name },
                weight = SubLayerWeight,
            };

            var code = PInvoke.FwpmSubLayerAdd0(_engine!, in layer, default);

            return code == 0 || Fail("не удалось объявить подслой", code);
        }
    }

    // ── Фильтры ──

    /// <summary>
    /// Движку — можно. Он единственный, кому нужен прямой выход наружу: через
    /// физический адаптер он держит соединение с сервером, и без этого правила
    /// блокировка закрыла бы сам туннель.
    /// </summary>
    private unsafe bool AllowEngine(string enginePath)
    {
        FWP_BYTE_BLOB* appId = null;

        fixed (char* path = enginePath)
        {
            var code = PInvoke.FwpmGetAppIdFromFileName0(path, &appId);
            if (code != 0) return Fail("движок не опознан", code);
        }

        try
        {
            var condition = new FWPM_FILTER_CONDITION0
            {
                fieldKey = PInvoke.FWPM_CONDITION_ALE_APP_ID,
                matchType = FWP_MATCH_TYPE.FWP_MATCH_EQUAL,
                conditionValue = new FWP_CONDITION_VALUE0
                {
                    type = FWP_DATA_TYPE.FWP_BYTE_BLOB_TYPE,
                    Anonymous = { byteBlob = appId },
                },
            };

            return AddFilter("Движок", permit: true, AllowWeight, &condition, 1);
        }
        finally
        {
            if (appId != null) PInvoke.FwpmFreeMemory0((void**)&appId);
        }
    }

    /// <summary>
    /// Адаптеру туннеля — можно: через него идёт трафик приложений. Ищем по
    /// идентификатору интерфейса, а не по имени: имя человек волен поменять, а
    /// фильтр обязан пережить переименование.
    /// </summary>
    private unsafe bool AllowInterface(ulong value)
    {
        var condition = new FWPM_FILTER_CONDITION0
        {
            fieldKey = PInvoke.FWPM_CONDITION_IP_LOCAL_INTERFACE,
            matchType = FWP_MATCH_TYPE.FWP_MATCH_EQUAL,
            conditionValue = new FWP_CONDITION_VALUE0
            {
                type = FWP_DATA_TYPE.FWP_UINT64,
                Anonymous = { uint64 = &value },
            },
        };

        return AddFilter("Туннель", permit: true, AllowWeight, &condition, 1);
    }

    /// <summary>Петля: без неё встанет всё, что общается само с собой на машине.</summary>
    private unsafe bool AllowLoopback()
    {
        var condition = new FWPM_FILTER_CONDITION0
        {
            fieldKey = PInvoke.FWPM_CONDITION_FLAGS,
            matchType = FWP_MATCH_TYPE.FWP_MATCH_FLAGS_ALL_SET,
            conditionValue = new FWP_CONDITION_VALUE0
            {
                type = FWP_DATA_TYPE.FWP_UINT32,
                Anonymous = { uint32 = PInvoke.FWP_CONDITION_FLAG_IS_LOOPBACK },
            },
        };

        return AddFilter("Петля", permit: true, AllowWeight, &condition, 1);
    }

    /// <summary>
    /// Локальная сеть: принтеры, хранилища, шлюз.
    /// </summary>
    private unsafe bool AllowPrivateNetworks()
    {
        (uint Addr, uint Mask)[] ranges =
        [
            (0x0A000000, 0xFF000000),   // 10/8
            (0xAC100000, 0xFFF00000),   // 172.16/12
            (0xC0A80000, 0xFFFF0000),   // 192.168/16
            (0xA9FE0000, 0xFFFF0000),   // 169.254/16 — адрес без DHCP
        ];

        foreach (var (addr, mask) in ranges)
        {
            var v4 = new FWP_V4_ADDR_AND_MASK { addr = addr, mask = mask };

            var condition = new FWPM_FILTER_CONDITION0
            {
                fieldKey = PInvoke.FWPM_CONDITION_IP_REMOTE_ADDRESS,
                matchType = FWP_MATCH_TYPE.FWP_MATCH_EQUAL,
                conditionValue = new FWP_CONDITION_VALUE0
                {
                    type = FWP_DATA_TYPE.FWP_V4_ADDR_MASK,
                    Anonymous = { v4AddrMask = &v4 },
                },
            };

            if (!AddFilter("Локальная сеть", permit: true, AllowWeight, &condition, 1, ipv6: false)) return false;
        }

        return true;
    }

    /// <summary>
    /// Получение адреса. Без него машина, включённая с уже поднятой блокировкой,
    /// не получит адрес по DHCP и останется без сети вообще — включая туннель.
    /// </summary>
    private unsafe bool AllowDhcp()
    {
        var protocol = (byte)17;    // UDP
        var port = (ushort)67;      // сервер DHCP

        var conditions = stackalloc FWPM_FILTER_CONDITION0[2];

        conditions[0] = new FWPM_FILTER_CONDITION0
        {
            fieldKey = PInvoke.FWPM_CONDITION_IP_PROTOCOL,
            matchType = FWP_MATCH_TYPE.FWP_MATCH_EQUAL,
            conditionValue = new FWP_CONDITION_VALUE0
            {
                type = FWP_DATA_TYPE.FWP_UINT8,
                Anonymous = { uint8 = protocol },
            },
        };

        conditions[1] = new FWPM_FILTER_CONDITION0
        {
            fieldKey = PInvoke.FWPM_CONDITION_IP_REMOTE_PORT,
            matchType = FWP_MATCH_TYPE.FWP_MATCH_EQUAL,
            conditionValue = new FWP_CONDITION_VALUE0
            {
                type = FWP_DATA_TYPE.FWP_UINT16,
                Anonymous = { uint16 = port },
            },
        };

        return AddFilter("Получение адреса", permit: true, AllowWeight, conditions, 2, ipv6: false);
    }

    /// <summary>Всё остальное — закрыто. Условий нет: фильтр ловит любое соединение.</summary>
    private unsafe bool BlockEverythingElse() =>
        AddFilter("Прочее закрыто", permit: false, BlockWeight, null, 0);

    /// <summary>
    /// Один фильтр в оба слоя — для IPv4 и для IPv6. Забыть про шестую версию
    /// значит оставить открытой дыру ровно там, где её никто не проверяет.
    /// </summary>
    private unsafe bool AddFilter(
        string name, bool permit, ulong weight, FWPM_FILTER_CONDITION0* conditions, uint count,
        bool ipv4 = true, bool ipv6 = true)
    {
        var layers = new List<Guid>(2);
        if (ipv4) layers.Add(PInvoke.FWPM_LAYER_ALE_AUTH_CONNECT_V4);
        if (ipv6) layers.Add(PInvoke.FWPM_LAYER_ALE_AUTH_CONNECT_V6);

        foreach (var layer in layers)
        {
            var weightValue = weight;
            var providerKey = _providerKey;

            fixed (char* title = $"Method: {name}")
            {
                var filter = new FWPM_FILTER0
                {
                    displayData = new FWPM_DISPLAY_DATA0 { name = title },
                    providerKey = &providerKey,
                    layerKey = layer,
                    subLayerKey = _subLayerKey,
                    weight = new FWP_VALUE0
                    {
                        type = FWP_DATA_TYPE.FWP_UINT64,
                        Anonymous = { uint64 = &weightValue },
                    },
                    numFilterConditions = count,
                    filterCondition = conditions,
                    Anonymous = default,
                    action = new FWPM_ACTION0 { type = (FWP_ACTION_TYPE)(permit ? ActionPermit : ActionBlock) },
                };

                var code = PInvoke.FwpmFilterAdd0(_engine!, in filter, default, null);
                if (code != 0) return Fail($"фильтр «{name}» не добавлен", code);
            }
        }

        return true;
    }

    /// <summary>Одного имени недостаточно. Допускаем только один активный Wintun с адресом Method.</summary>
    private static unsafe bool TryFindLuid(out ulong luid)
    {
        luid = 0;
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                !adapter.Supports(NetworkInterfaceComponent.IPv4)) continue;
            var properties = adapter.GetIPProperties();
            if (!properties.UnicastAddresses.Any(ip => TunLifecycle.IsTunnelAdapter(
                adapter.Name, adapter.Description, ip.Address, ip.PrefixLength))) continue;

            if (luid != 0 || properties.GetIPv4Properties()?.Index is not { } index) return false;
            NET_LUID_LH value;
            if (PInvoke.ConvertInterfaceIndexToLuid((uint)index, &value) != 0) return false;
            luid = value.Value;
        }

        return luid != 0;
    }

    private bool Fail(string what, uint code)
    {
        LastError = $"{what} (код 0x{code:X8})";
        Disable();
        return false;
    }
}
