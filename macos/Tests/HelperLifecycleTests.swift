import Foundation

/// Дочерний процесс теста играет роль ядра. Не обращается к XPC, сети и TUN.
@main
struct HelperLifecycleTests {
    static let files = FileManager.default
    static let marker = "synthetic-secret-не-для-журнала"
    static let valid = "{\"secret\":\"\(marker)\",\"padding\":\"\(String(repeating: "A", count: 990_000))\"}"

    static func fakeCore(_ command: String) -> Never {
        guard CommandLine.arguments == [CommandLine.arguments[0], command, "-c", "stdin"],
              !files.fileExists(atPath: "config.json") else { exit(11) }
        if files.fileExists(atPath: "exit-early") { exit(12) }
        if files.fileExists(atPath: "stall") { sleep(15); exit(13) }
        let input = String(decoding: FileHandle.standardInput.readDataToEndOfFile(), as: UTF8.self)
        if input == "fail-check" || (input == "fail-run" && command == "run") {
            FileHandle.standardError.write(Data(String(repeating: marker, count: 4_000).utf8))
            exit(14)
        }
        guard input == valid || input == "fail-run" else { exit(15) }
        if command == "check" { exit(0) }
        if files.fileExists(atPath: "restart-once") {
            if !files.fileExists(atPath: "first-run") {
                try! Data().write(to: URL(fileURLWithPath: "first-run"))
                sleep(2)
                exit(16)
            }
            try! Data().write(to: URL(fileURLWithPath: "restarted"))
        }
        sleep(30)
        exit(0)
    }

    static func expectFailure(_ code: Int, _ action: () throws -> Void) {
        do {
            try action()
            fatalError("Ожидалась ошибка \(code)")
        } catch let error as NSError {
            precondition(error.domain == "SingboxRunner" && error.code == code)
            precondition(!error.localizedDescription.contains(marker))
        }
    }

    static func main() throws {
        let arg = CommandLine.arguments[1]
        if arg == "check" || arg == "run" { fakeCore(arg) }
        let executable = URL(fileURLWithPath: CommandLine.arguments[0])
        let root = URL(fileURLWithPath: arg, isDirectory: true)
        let dir = root.appendingPathComponent("helper", isDirectory: true)
        try files.createDirectory(at: dir, withIntermediateDirectories: false,
                                  attributes: [.posixPermissions: 0o700])
        let old = dir.appendingPathComponent("config.json")
        try marker.write(to: old, atomically: true, encoding: .utf8)
        let runner = SingboxRunner(workDirectory: dir)
        defer { runner.stop() }
        precondition(!files.fileExists(atPath: old.path))

        // Проверяем check и run у поставляемого ядра. Нет входящих портов,
        // DNS-запросов, TUN, правил PF и внешних адресов.
        let realEngine = URL(fileURLWithPath: CommandLine.arguments[2])
        let offline = #"{"outbounds":[{"type":"direct","tag":"direct"}]}"#
        try runner.start(config: offline, executableURL: realEngine)
        precondition(runner.isRunning && !files.fileExists(atPath: old.path))
        runner.stop()
        expectFailure(1) { try runner.reconnect() }

        try runner.start(config: valid, executableURL: executable)
        precondition(runner.isRunning && !files.fileExists(atPath: old.path))
        try runner.reconnect()
        precondition(runner.isRunning)
        runner.stop()
        expectFailure(1) { try runner.reconnect() }
        precondition(!runner.isRunning && !files.fileExists(atPath: old.path))

        for (input, code) in [("fail-check", 3), ("fail-run", 2)] {
            expectFailure(code) { try runner.start(config: input, executableURL: executable) }
            expectFailure(1) { try runner.reconnect() }
            precondition(!runner.isRunning && !files.fileExists(atPath: old.path))
        }
        for scenario in ["exit-early", "stall"] {
            let path = dir.appendingPathComponent(scenario)
            try Data().write(to: path)
            let start = DispatchTime.now()
            expectFailure(5) { try runner.start(config: valid, executableURL: executable) }
            precondition(!runner.isRunning && DispatchTime.now() < start + .seconds(8))
            try files.removeItem(at: path)
        }

        // При аварии работающего ядра конфигурация ещё нужна для восстановления.
        try Data().write(to: dir.appendingPathComponent("restart-once"))
        try runner.start(config: valid, executableURL: executable)
        let deadline = DispatchTime.now() + .seconds(8)
        while !files.fileExists(atPath: dir.appendingPathComponent("restarted").path) {
            precondition(DispatchTime.now() < deadline)
            usleep(50_000)
        }
        precondition(runner.isRunning && !files.fileExists(atPath: old.path))
        runner.stop()
        expectFailure(1) { try runner.reconnect() }

        // Не трогать ни симлинк, ни его цель при очистке прежнего конфига.
        let other = root.appendingPathComponent("other")
        try marker.write(to: other, atomically: true, encoding: .utf8)
        try files.createSymbolicLink(at: old, withDestinationURL: other)
        _ = SingboxRunner(workDirectory: dir)
        let destination = try files.destinationOfSymbolicLink(atPath: old.path)
        let contents = try String(contentsOf: other, encoding: .utf8)
        precondition(destination == other.path && contents == marker)

        let untrusted = root.appendingPathComponent("group-writable")
        try files.createDirectory(at: untrusted, withIntermediateDirectories: false)
        try files.setAttributes([.posixPermissions: 0o770], ofItemAtPath: untrusted.path)
        let unrelated = untrusted.appendingPathComponent("config.json")
        try marker.write(to: unrelated, atomically: true, encoding: .utf8)
        _ = SingboxRunner(workDirectory: untrusted)
        precondition(files.fileExists(atPath: unrelated.path))
        print("macOS helper lifecycle, private configuration and migration passed")
    }
}
