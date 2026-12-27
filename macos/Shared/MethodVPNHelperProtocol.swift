import Foundation

/// Ревизия XPC-контракта. Поднимать при ЛЮБОМ изменении набора методов
/// `MethodVPNHelperProtocol` или их сигнатур.
///
/// Зачем: NSXPC молча отбрасывает сообщение с неизвестным селектором — reply-блок
/// не вызывается никогда, и приложение просто зависает до таймаута, не понимая
/// причины. Такое уже случалось: в системе оставался демон из старой сборки,
/// не знавший `setKillSwitch`, и подключение падало по таймауту 35 секунд.
/// Рукопожатие по ревизии ловит это сразу и говорит, что делать.
public let methodVPNHelperProtocolRevision = 3

/// Префикс строки версии, по которому приложение вычитывает ревизию из `getVersion`.
public let methodVPNHelperRevisionPrefix = "proto="

struct MethodHelperStatus {
    let revision: Int?
    let protected: Bool

    init(_ version: String) {
        let fields = version.split(separator: " ")
        revision = fields.first { $0.hasPrefix(methodVPNHelperRevisionPrefix) }
            .flatMap { Int($0.dropFirst(methodVPNHelperRevisionPrefix.count)) }
        protected = fields.contains("pf=1")
    }

    var supportsProtectedPause: Bool { (revision ?? 0) >= 3 }
}

@objc(MethodVPNHelperProtocol)
public protocol MethodVPNHelperProtocol {
    func getVersion(withReply reply: @escaping (String) -> Void)
    func startTunnel(config: String, withReply reply: @escaping (Bool, String?) -> Void)
    func setKillSwitch(
        enabled: Bool,
        interface: String,
        allowedServerHosts: [String],
        withReply reply: @escaping (Bool, String?) -> Void
    )
    func stopTunnel(withReply reply: @escaping (Bool, String?) -> Void)
    func pauseTunnel(withReply reply: @escaping (Bool, String?) -> Void)
    func reconnectTunnel(withReply reply: @escaping (Bool, String?) -> Void)
    func isTunnelRunning(withReply reply: @escaping (Bool) -> Void)
}

/// Старый helper знает stopTunnel, но снимает при нём и PF. Для внутренней
/// остановки такое поведение недопустимо. Проверяем ревизию на том же XPC.
enum TunnelStop {
    case release, keepProtection

    func send(to service: MethodVPNHelperProtocol, reply: @escaping (Bool, String?) -> Void) {
        switch self {
        case .release:
            service.stopTunnel(withReply: reply)
        case .keepProtection:
            service.getVersion { version in
                guard MethodHelperStatus(version).supportsProtectedPause else {
                    reply(false, "Перезапустите демон Method для обновления защиты сети.")
                    return
                }
                service.pauseTunnel(withReply: reply)
            }
        }
    }
}

/// Команды идут через независимые XPC-соединения. Следующую отправляем только
/// после ответа на предыдущую, иначе отмена может обогнать установку правил.
@MainActor
final class TunnelTransitions {
    private var busy = false
    private var waiters: [CheckedContinuation<Void, Never>] = []
    private(set) var hasProtection = false
    private(set) var wasConnected = false

    func didApplyProtection(_ enabled: Bool) { hasProtection = enabled }
    func didConnect() { wasConnected = true }
    func didStop() { hasProtection = false; wasConnected = false }

    enum Reason { case retry, exhausted, disconnect }

    func action(_ reason: Reason) -> TunnelStop {
        switch reason {
        case .disconnect: return .release
        case .retry: return hasProtection ? .keepProtection : .release
        case .exhausted: return hasProtection && wasConnected ? .keepProtection : .release
        }
    }

    func perform<T>(_ action: () async -> T) async -> T {
        if busy {
            await withCheckedContinuation { waiters.append($0) }
        } else {
            busy = true
        }
        defer {
            if waiters.isEmpty { busy = false }
            else { waiters.removeFirst().resume() }
        }
        return await action()
    }
}
