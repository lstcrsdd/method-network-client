// Copyright (C) 2026  Kovalyov Georgiy
// This file is part of Method.
//
// Method is free software: you can redistribute it and/or modify it under the
// terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version. See LICENSE for details.

namespace Method.Core.Tunnel;

/// <summary>
/// Отметка о том, что общую политику брандмауэра менял Method.
/// Должна пережить падение службы, повторный запуск и неудачную попытку отката.
/// </summary>
public sealed class KillSwitchPolicy(string markerPath)
{
    public bool Enable(Func<bool> block)
    {
        var alreadyOwned = File.Exists(markerPath);
        if (!alreadyOwned)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(markerPath)!);
            // Сбой записи не должен ни разрешить блокировку, ни оставить ложную
            // отметку, по которой следующий запуск снимет чужую политику.
            var temp = $"{markerPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(temp, DateTimeOffset.UtcNow.ToString("O"));
                File.Move(temp, markerPath);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        if (block()) return true;
        if (!alreadyOwned) File.Delete(markerPath);
        return false;
    }

    public bool Disable(bool force, Func<bool> restore)
    {
        var owned = File.Exists(markerPath);
        if (!force && !owned) return true;
        if (!restore()) return false;
        if (owned) File.Delete(markerPath);
        return true;
    }
}
