import Foundation

/// Проверяет последовательность команд без доступа к системному PF.
private final class FakePF {
    enum Failure: Error { case rejected }
    let anchor = "com.apple/method-test"
    var failure: [String]?
    var calls: [[String]] = []
    var rules: String?
    var references = 0

    var load: [String] { ["-a", anchor, "-f", "-"] }
    var clear: [String] { ["-a", anchor, "-F", "rules"] }
    var release: [String] { ["-X", "1729"] }

    func run(_ args: [String], _ input: String?) throws -> String {
        calls.append(args)
        if args == failure { throw Failure.rejected }
        switch args {
        case ["-E"]:
            references += 1
            precondition(references == 1)
            return "pf enabled\nToken : 1729"
        case load:
            guard let input else { fatalError("Нет правил") }
            precondition(!input.contains("lo0"))
            precondition(input.contains("proto { tcp, udp } all user root keep state"))
            rules = input
        case clear: rules = nil
        case release: references -= 1
        default: fatalError("Неожиданная команда PF \(args)")
        }
        return ""
    }
}

private final class FakeHelper: NSObject, MethodVPNHelperProtocol {
    var version = "1.0.4 (Method Helper) proto=3 pf=1"
    var calls: [String] = []
    func getVersion(withReply reply: @escaping (String) -> Void) {
        calls.append("getVersion")
        reply(version)
    }
    func pauseTunnel(withReply reply: @escaping (Bool, String?) -> Void) {
        calls.append("pause")
        reply(true, nil)
    }
    func stopTunnel(withReply reply: @escaping (Bool, String?) -> Void) {
        calls.append("stop")
        reply(true, nil)
    }
    func startTunnel(config: String, withReply reply: @escaping (Bool, String?) -> Void) { fatalError() }
    func reconnectTunnel(withReply reply: @escaping (Bool, String?) -> Void) { fatalError() }
    func isTunnelRunning(withReply reply: @escaping (Bool) -> Void) { fatalError() }
    func setKillSwitch(enabled: Bool, interface: String, allowedServerHosts: [String],
                       withReply reply: @escaping (Bool, String?) -> Void) { fatalError() }
}

@main
struct PacketFilterTests {
    static func rejected(_ block: () throws -> Void) {
        do { try block(); fatalError("Ожидался отказ") } catch {}
    }

    static func testRules(_ root: URL) throws {
        let pf = FakePF()
        let marker = root.appendingPathComponent("pf-enable-token")
        let protection = PacketFilterKillSwitch(anchor: pf.anchor, stateDirectory: root, backend: pf.run)
        func apply(_ iface: String, _ address: String) throws {
            try protection.setEnabled(true, interface: iface, allowedServerHosts: [address])
        }

        try protection.disable()
        precondition(pf.calls.isEmpty)
        pf.failure = pf.load
        rejected { try apply("en0", "192.0.2.1") }
        precondition(pf.calls == [["-E"], pf.load, pf.release])
        precondition(pf.references == 0 && !protection.hasActiveRules)
        precondition(!FileManager.default.fileExists(atPath: marker.path))
        pf.calls = []
        pf.failure = nil
        try apply("en0", "192.0.2.1")
        let original = pf.rules
        precondition(original?.contains("on en0 inet from any to 192.0.2.1 no state") == true)
        rejected { try apply("lo0", "192.0.2.1") }
        rejected { try apply("en0\n", "192.0.2.1") }
        rejected { try apply("en0", "192.0.2.1\0x") }
        rejected { try apply("en0", "host.invalid") }
        precondition(pf.calls == [["-E"], pf.load])
        pf.failure = pf.load
        rejected { try apply("en1", "2001:db8::1") }
        precondition(pf.rules == original && protection.hasActiveRules)
        pf.failure = nil
        try apply("en1", "2001:db8::1")
        precondition(pf.rules?.contains("on en1 inet6 from any to 2001:db8::1 no state") == true)
        precondition(pf.rules?.contains("on en0") == false)
        precondition(pf.calls == [["-E"], pf.load, pf.load, pf.load])
        precondition(pf.references == 1)
        pf.failure = pf.clear
        rejected { try protection.disable() }
        precondition(pf.references == 1 && protection.hasActiveRules)
        pf.failure = pf.release
        rejected { try protection.disable() }
        precondition(pf.references == 1 && !protection.hasActiveRules)
        precondition(FileManager.default.fileExists(atPath: marker.path))
        pf.failure = nil
        let recovered = PacketFilterKillSwitch(anchor: pf.anchor, stateDirectory: root, backend: pf.run)
        recovered.recoverAfterUnexpectedExit()
        precondition(!FileManager.default.fileExists(atPath: marker.path))
        precondition(pf.references == 0 && pf.rules == nil)
    }

    @MainActor
    static func testLifecycle() async {
        let session = TunnelTransitions()
        let helper = FakeHelper()
        precondition(session.action(.retry) == .release)
        session.didApplyProtection(true)
        precondition(session.action(.retry) == .keepProtection)
        precondition(session.action(.exhausted) == .release)
        session.didConnect()
        precondition(session.action(.exhausted) == .keepProtection)
        precondition(MethodHelperStatus(helper.version).protected)
        session.action(.retry).send(to: helper) { ok, _ in precondition(ok) }
        precondition(helper.calls == ["getVersion", "pause"])
        for version in ["1.0.3 (Method Helper) proto=2", "unknown"] {
            helper.calls = []
            helper.version = version
            session.action(.exhausted).send(to: helper) { ok, _ in precondition(!ok) }
            precondition(helper.calls == ["getVersion"])
            session.action(.disconnect).send(to: helper) { ok, _ in precondition(ok) }
            precondition(helper.calls == ["getVersion", "stop"])
        }

        // Отмена ждёт уже отправленной команды и снимает защиту последней.
        var events: [String] = []
        var resume: CheckedContinuation<Void, Never>?
        let first = Task { @MainActor in
            await session.perform {
                events.append("apply")
                await withCheckedContinuation { resume = $0 }
                events.append("applied")
            }
        }
        while resume == nil { await Task.yield() }
        first.cancel()
        let second = Task { @MainActor in
            await session.perform {
                session.didStop()
                events.append("stop")
            }
        }
        await Task.yield()
        precondition(events == ["apply"])
        resume?.resume()
        await first.value
        await second.value
        precondition(events == ["apply", "applied", "stop"])
        precondition(!session.wasConnected && !session.hasProtection)
    }

    static func main() async throws {
        try testRules(URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true))
        await testLifecycle()
        print("macOS PF and protected failover — fake backend and XPC OK")
    }
}
