// Copyright (C) 2026  Kovalyov Georgiy
// This file is part of Method.
//
// Method is free software: you can redistribute it and/or modify it under the
// terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version. See LICENSE for details.

using Method.Core;
using Method.Core.Tunnel;
using System.Runtime.Versioning;

namespace Method.App.Services;

/// <summary>
/// Динамический сеанс WFP блокирует выход мимо туннеля, не меняя профили
/// брандмауэра. Правила DNS и IPv6 действуют независимо от общей блокировки.
/// </summary>
[SupportedOSPlatform("windows")]
public static class KillSwitch
{
    private const string RulePrefix = "Method KillSwitch";
    private static readonly KillSwitchPolicy Policy = new(Path.Combine(AppPaths.ProgramDataDir, "killswitch.on"));

    private static readonly string[] RuleNames =
        ["Engine", "Tunnel", "Loopback", "LAN", "DHCP-out", "IPv6", "LAN-DNS-UDP", "LAN-DNS-TCP"];

    /// <summary>Причина последнего отказа — чтобы вызывающий мог назвать её человеку.</summary>
    public static string? LastError { get; private set; }

    private static WfpKillSwitch? _guard;
    public static bool Active => _guard?.BlocksDirect == true;
    public static bool LegacyRecoveryRequired => Policy.RecoveryRequired;
    public const string LegacyWarning =
        "Осталась отметка прежней версии Method. С администратором проверьте исходящую политику каждого профиля. " +
        "После остановки MethodTunnel команда Method.exe --firewall-reset уберёт только старые правила и отметку Method. " +
        "Она не восстанавливает политику профилей.";

    public static bool Enable(string enginePath, bool blockDirect, bool blockLanDns)
    {
        // Новый адаптер может получить другой LUID. Держим старые фильтры
        // до установки всех новых, в том числе при перезапуске движка.
        var next = new WfpKillSwitch();
        if (!next.Enable(enginePath, blockDirect, blockLanDns))
        {
            LastError = next.LastError;
            next.Dispose();
            return false;
        }
        Interlocked.Exchange(ref _guard, next)?.Dispose();
        LastError = null;
        return true;
    }

    /// <summary>
    /// Снимаем только наши фильтры. У версий до 1.0.10 осталась общая
    /// блокировка без снимка профилей. Сбрасывать её без администратора нельзя.
    /// </summary>
    public static bool Disable(bool force = false, bool migrate = false)
    {
        Interlocked.Exchange(ref _guard, null)?.Dispose();
        try
        {
            LastError = null;
            if (force || (migrate && !Policy.RecoveryRequired)) RemoveLegacyRules();
            if (!Policy.ClearLegacyMarker(force))
            {
                LastError = LegacyWarning;
                return false;
            }
            return true;
        }
        catch (Exception e)
        {
            LastError = e.Message;
            return false;
        }
    }

    /// <summary>До 1.0.10 сеанс оставлял постоянные правила. Удаляем их только при миграции.</summary>
    private static void RemoveLegacyRules()
    {
        dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true)!)!;
        var rules = policy.Rules;
        foreach (var name in RuleNames)
        {
            // INetFwRules.Remove возвращает S_OK и при отсутствии правила.
            rules.Remove($"{RulePrefix} {name}");
        }
    }
}
