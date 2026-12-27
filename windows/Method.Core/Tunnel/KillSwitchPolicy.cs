// Copyright (C) 2026  Kovalyov Georgiy
// This file is part of Method.
//
// Method is free software: you can redistribute it and/or modify it under the
// terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version. See LICENSE for details.

namespace Method.Core.Tunnel;

/// <summary>
/// Совместимость с версией 1.0.9. Старая отметка содержит дату, но не
/// исходные настройки профилей. Штатный запуск не вправе их ослаблять.
/// Динамические фильтры новых версий отметки не создают.
/// </summary>
public sealed class KillSwitchPolicy(string markerPath)
{
    public bool RecoveryRequired => File.Exists(markerPath);

    public bool ClearLegacyMarker(bool confirmed)
    {
        if (!RecoveryRequired) return true;
        if (!confirmed) return false;
        File.Delete(markerPath);
        return true;
    }
}
