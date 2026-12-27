import Foundation

/// Один адрес может обслуживать несколько разных профилей. Сопоставляем их
/// только внутри одной подписки и переносим только локальный идентификатор.
enum SubscriptionRefresh {
    /// Порт используется как UInt16, хост передаётся аргументом ping.
    static func isUsable(_ profile: ServerProfile) -> Bool {
        let host = profile.host
        return !host.isEmpty && !host.hasPrefix("-")
            && host.rangeOfCharacter(from: .whitespacesAndNewlines) == nil
            && (1...65535).contains(profile.port)
    }

    private struct Endpoint: Hashable {
        let host: String
        let port: Int
        let transport: VPNProtocol

        init(_ profile: ServerProfile) {
            host = profile.host.lowercased()
            port = profile.port
            transport = profile.protocol
        }
    }

    static func replace(in stored: [StoredProfile], subscriptionID: UUID,
                        profiles: [ServerProfile], selectedID: UUID?)
        -> (profiles: [StoredProfile], selectedID: UUID?) {
        let old = stored.filter { $0.subscriptionID == subscriptionID }.map(\.profile)
        let previous = Dictionary(grouping: old, by: Endpoint.init)
        var result = profiles
        // На один адрес могло прийти несколько аккаунтов. Сначала сохраняем
        // точные совпадения, затем разрешаем смену имени. Смену параметров
        // допускаем только для единственного профиля по обе стороны.
        for (endpoint, indices) in Dictionary(grouping: profiles.indices, by: { Endpoint(profiles[$0]) }) {
            guard var available = previous[endpoint] else { continue }
            if available.count == 1, indices.count == 1, let i = indices.first {
                result[i].id = available[0].id
                continue
            }
            var unmatched = indices
            for matchName in [true, false] {
                unmatched.removeAll { i in
                    guard let index = available.firstIndex(where: {
                        $0.parameters == profiles[i].parameters && (!matchName || $0.name == profiles[i].name)
                    }) else { return false }
                    result[i].id = available.remove(at: index).id
                    return true
                }
            }
        }
        let added = result.map { StoredProfile(profile: $0, subscriptionID: subscriptionID) }
        let position = stored.firstIndex { $0.subscriptionID == subscriptionID } ?? stored.count
        var all = stored.filter { $0.subscriptionID != subscriptionID }
        all.insert(contentsOf: added, at: position)
        let selection = all.first { $0.id == selectedID }?.id
            ?? (old.contains { $0.id == selectedID } ? added.first?.id : nil)
            ?? all.first?.id
        return (all, selection)
    }
}
