// Copyright (C) 2026  Kovalyov Georgiy
// This file is part of Method.
//
// Method is free software: you can redistribute it and/or modify it under the
// terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version. See LICENSE for details.

using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Method.Core;

namespace Method.App.Services;

/// <summary>
/// Явные права на каталог, из которого SYSTEM исполняет код.
///
/// <para><b>Зачем.</b> Каталог, созданный обычным способом, наследует права от
/// корня тома, а там обычным пользователям выдана запись — и это верно не только
/// для несистемного диска. В нашем каталоге лежит движок, который запускает
/// привилегированная часть от SYSTEM. Значит любой непривилегированный процесс мог
/// бы подменить этот файл и получить выполнение своего кода от SYSTEM после
/// ближайшего входа в систему — без запроса прав и без единого следа.</para>
///
/// <para><b>Как.</b> Наследование снимается, а список прав задаётся целиком заново.
/// Именно целиком: точечная выдача прав нужным учётным записям оставила бы на месте
/// запись, которую когда-то выдали руками, — и та пережила бы «успешную» настройку.
/// Права задаются по идентификаторам, а не по именам: на локализованной Windows
/// группа называется иначе, и правило с английским именем молча не применилось бы.</para>
/// </summary>
[SupportedOSPlatform("windows")]
public static class SecureDirectory
{
    private static readonly SecurityIdentifier Administrators =
        new(WellKnownSidType.BuiltinAdministratorsSid, null);

    private static readonly SecurityIdentifier LocalSystem =
        new(WellKnownSidType.LocalSystemSid, null);

    private static readonly SecurityIdentifier Users =
        new(WellKnownSidType.BuiltinUsersSid, null);

    private const InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    /// <summary>
    /// Урезать права каталога и проверить, что получилось. Проверка обязательна:
    /// коды возврата тут ничего не доказывают, а «настроенный» каталог с чужой
    /// записью в списке — это дыра, о которой никто не узнает.
    /// </summary>
    /// <returns>Пусто, если всё вышло; иначе описание того, что не так.</returns>
    public static string? Harden(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return "каталога нет";

            var info = new DirectoryInfo(path);
            var security = new DirectorySecurity();

            // Снимаем наследование и не переносим унаследованные записи: именно
            // оттуда приходит запись для всех подряд.
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

            security.AddAccessRule(new FileSystemAccessRule(
                Administrators, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                LocalSystem, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
            // Чтение обычным пользователям оставлено намеренно: без него человек не
            // прочитает журнал, чтобы приложить его к обращению. Записи здесь нет.
            security.AddAccessRule(new FileSystemAccessRule(
                Users, FileSystemRights.ReadAndExecute, Inherit, PropagationFlags.None, AccessControlType.Allow));

            info.SetAccessControl(security);

            return Verify(path, [Administrators, LocalSystem, Users]);
        }
        catch (Exception e)
        {
            return $"{e.GetType().Name}: {e.Message}";
        }
    }

    /// <summary>
    /// Старые версии сохраняли конфигурацию в служебном каталоге. Удаляем
    /// только их файл с закрытыми правами после успешного Harden, без перехода
    /// по ссылкам и без поиска конфигураций в других каталогах.
    /// </summary>
    public static string? RemoveLegacyConfig()
    {
        try
        {
            var dir = new DirectoryInfo(AppPaths.ProgramDataDir);
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return "служебный каталог — ссылка";
            var file = new FileInfo(AppPaths.LegacyConfigFile);
            if (!file.Exists) return null;
            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return "конфигурация — ссылка";

            var acl = file.GetAccessControl();
            if (!TrustedOwner(dir.GetAccessControl()) || !TrustedOwner(acl) || !acl.AreAccessRulesProtected)
                return "не подтверждены владелец или права старой конфигурации";
            var extra = FindExtra(acl.GetAccessRules(true, true, typeof(SecurityIdentifier)), [Administrators, LocalSystem]);
            if (extra is not null) return extra;
            file.Delete();
            return null;
        }
        catch (Exception e)
        {
            return $"{e.GetType().Name}: {e.Message}";
        }
    }

    private static string? Verify(string path, SecurityIdentifier[] allowed)
    {
        var rules = new DirectoryInfo(path)
            .GetAccessControl()
            .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));

        return FindExtra(rules, allowed);
    }

    private static bool TrustedOwner(FileSystemSecurity acl) =>
        acl.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier sid
        && (sid.Equals(LocalSystem) || sid.Equals(Administrators));

    private static string? FindExtra(AuthorizationRuleCollection rules, SecurityIdentifier[] allowed)
    {
        var extra = new List<string>();

        foreach (FileSystemAccessRule rule in rules)
        {
            if (rule.AccessControlType != AccessControlType.Allow) continue;
            if (rule.IdentityReference is not SecurityIdentifier sid) continue;
            if (allowed.Contains(sid)) continue;

            extra.Add(sid.Value);
        }

        return extra.Count == 0 ? null : $"остались лишние учётные записи: {string.Join(", ", extra)}";
    }
}
