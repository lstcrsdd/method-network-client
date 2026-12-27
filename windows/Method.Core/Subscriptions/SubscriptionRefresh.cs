// Copyright (C) 2026  Kovalyov Georgiy
// This file is part of Method.
//
// Method is free software: you can redistribute it and/or modify it under the
// terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version. See LICENSE for details.

using Method.Core.Models;
using Method.Core.Storage;

namespace Method.Core.Subscriptions;

/// <summary>Сохраняет ссылки сценариев и выбор сервера при обновлении одной подписки.</summary>
public static class SubscriptionRefresh
{
    private static (string Host, int Port, VpnProtocol Protocol) Endpoint(ServerProfile profile) =>
        (profile.Host.ToLowerInvariant(), profile.Port, profile.Protocol);

    public static StoredProfile[] Replace(Guid id, IEnumerable<StoredProfile> stored,
        IReadOnlyList<ServerProfile> profiles)
    {
        var old = stored.Where(s => s.SubscriptionId == id).Select(s => s.Profile).ToArray();
        var result = profiles.ToArray();
        var used = new HashSet<Guid>();
        var matched = new bool[result.Length];

        // Сначала точное совпадение, затем допускаем переименование. Новый
        // пароль на том же адресе допустим, только если нет других аккаунтов.
        Match(p => (Endpoint(p), p.Parameters, p.Name));
        Match(p => (Endpoint(p), p.Parameters));
        Match(Endpoint, uniqueOnly: true);
        return result.Select(p => new StoredProfile { Profile = p, SubscriptionId = id }).ToArray();

        void Match<TKey>(Func<ServerProfile, TKey> key, bool uniqueOnly = false) where TKey : notnull
        {
            var available = old.GroupBy(key).ToDictionary(g => g.Key, g => new Queue<Guid>(g.Select(p => p.Id)));
            var counts = uniqueOnly ? profiles.GroupBy(key).ToDictionary(g => g.Key, g => g.Count()) : null;
            for (var i = 0; i < result.Length; i++)
            {
                if (matched[i]) continue;
                var k = key(result[i]);
                if (!available.TryGetValue(k, out var ids)) continue;
                if (uniqueOnly && (ids.Count != 1 || counts![k] != 1)) continue;
                while (ids.TryDequeue(out var previous))
                {
                    if (!used.Add(previous)) continue;
                    result[i] = result[i] with { Id = previous };
                    matched[i] = true;
                    break;
                }
            }
        }
    }
}
