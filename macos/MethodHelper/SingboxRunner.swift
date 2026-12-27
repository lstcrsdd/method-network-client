import Darwin
import Foundation
import os.log

/// Запуск/супервизор дочернего sing-box для приложения Method.
/// Своя рабочая папка `/Library/Application Support/Method`, чтобы не пересекаться
/// с Method VPN.
class SingboxRunner {
    static let shared = SingboxRunner()
    private let logger = OSLog(subsystem: "network.method.client.helper", category: "SingboxRunner")

    /// Пишется только из `queue`, а читается ещё и с потока XPC (сторож ядра в
    /// приложении спрашивает `isTunnelRunning` каждые шесть секунд). Голая
    /// `var` здесь — гонка на ссылке на объект, то есть не «неверный ответ», а
    /// падение root-демона вместе с управлением уже поднятым туннелем.
    ///
    /// Замок, а не `queue.sync`: очередь бывает занята до пятнадцати секунд
    /// (`sing-box check`), и ответ на безобидный вопрос «жив ли процесс» ждал
    /// бы всё это время, копя заблокированные потоки XPC.
    private var _process: Process?
    private let processLock = NSLock()
    private var process: Process? {
        get { processLock.lock(); defer { processLock.unlock() }; return _process }
        set { processLock.lock(); _process = newValue; processLock.unlock() }
    }
    private var lastConfig: String?
    private var lastExecutableURL: URL?
    private let workDirectory: URL
    private let queue = DispatchQueue(label: "network.method.client.helper.singbox")

    /// Сроки ожидания дочерних процессов. Все три случая уже наблюдались в
    /// природе как «приложение висит на Подключаемся…»: без них демон блокирует
    /// свою XPC-очередь навсегда, а клиенту нечего ждать — ответа не будет.
    private static let checkTimeout: TimeInterval = 15
    private static let terminateTimeout: TimeInterval = 5
    private static let killTimeout: TimeInterval = 3

    // Защита от бесконечного тайт-лупа автоперезапуска при неисправимой ошибке
    // конфигурации (тот же антипаттерн, что чинили на серверах: без лимита один
    // и тот же процесс мог бы падать и рестартовать сотни раз в секунду).
    private var restartTimestamps: [Date] = []
    private static let maxRestartsInWindow = 5
    private static let restartWindow: TimeInterval = 30

    /// Номер текущего запуска. Обработчик завершения помнит СВОЙ номер и
    /// трогает состояние, только если номер всё ещё актуален.
    ///
    /// Что закрывает. Обработчик завершения ставит свою работу в очередь
    /// (`queue.async`), то есть исполняется ПОЗЖЕ момента смерти процесса — а
    /// за это время `stopLocked` или новый `startLocked` уже могли пройти.
    /// Тогда старый обработчик, ничего не зная, обнулял `process` (уже чужой,
    /// живой — и ядро начинало числиться мёртвым) или поднимал sing-box заново
    /// от root уже ПОСЛЕ остановки: приложение показывает «Не подключено», а
    /// весь трафик машины по-прежнему идёт в туннель. Ровно тот случай, что в
    /// правилах проекта назван опаснее честной ошибки.
    private var runGeneration = 0

    var isRunning: Bool { process?.isRunning == true }

    init(workDirectory: URL = URL(fileURLWithPath: "/Library/Application Support/Method")) {
        self.workDirectory = workDirectory
        try? FileManager.default.createDirectory(
            at: workDirectory, withIntermediateDirectories: true,
            attributes: [.posixPermissions: 0o700]
        )
        removeLegacyConfig()
    }

    /// Прежние версии оставляли пароли профилей в config.json даже после
    /// остановки. Удаляем только собственный файл в закрытом каталоге,
    /// не переходим по ссылкам и не открываем содержимое.
    private func removeLegacyConfig() {
        let fd = open(workDirectory.path, O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC)
        guard fd >= 0 else { return }
        defer { close(fd) }
        var dir = stat(), file = stat()
        guard fstat(fd, &dir) == 0, dir.st_uid == geteuid(), dir.st_mode & 0o022 == 0,
              fstatat(fd, "config.json", &file, AT_SYMLINK_NOFOLLOW) == 0,
              file.st_mode & S_IFMT == S_IFREG, file.st_uid == geteuid() else { return }
        if unlinkat(fd, "config.json", 0) != 0 {
            os_log("Не удалось удалить прежнюю конфигурацию", log: logger, type: .error)
        }
    }

    /// Запускает sing-box и коротко ждёт, чтобы поймать мгновенный сбой (битый
    /// конфиг, недоступный TUN и т.п.) ДО ответа вызывающему — иначе клиент увидит
    /// «подключено»/«подключение», хотя процесс уже умер.
    func start(config: String, executableURL: URL) throws {
        try queue.sync { try replaceLocked(config: config, executableURL: executableURL) }
    }

    private func replaceLocked(config: String, executableURL: URL) throws {
        stopLocked()
        guard !isRunning else {
            throw NSError(domain: "SingboxRunner", code: 6, userInfo: [
                NSLocalizedDescriptionKey: "Не удалось остановить предыдущее ядро sing-box",
            ])
        }
        try startLocked(config: config, executableURL: executableURL)
        try assertSurvivedStartup()
        // Повторный запуск разрешён только после успешного старта и до stop.
        lastConfig = config
        lastExecutableURL = executableURL
    }

    /// Ждёт короткое время и проверяет, что процесс не умер сразу.
    private func assertSurvivedStartup() throws {
        Thread.sleep(forTimeInterval: 0.8)
        guard let task = process, !task.isRunning else { return }
        let code = task.terminationStatus
        process = nil
        os_log("sing-box exited immediately, code=%d", log: logger, type: .error, code)
        throw NSError(domain: "SingboxRunner", code: 2, userInfo: [
            NSLocalizedDescriptionKey: "sing-box завершился сразу после запуска (код \(code))",
        ])
    }

    func stop() { queue.sync { stopLocked() } }

    func reconnect() throws {
        try queue.sync {
            guard let config = lastConfig, let exe = lastExecutableURL else {
                throw NSError(domain: "SingboxRunner", code: 1, userInfo: [
                    NSLocalizedDescriptionKey: "Нет сохранённого конфига для переподключения",
                ])
            }
            try replaceLocked(config: config, executableURL: exe)
        }
    }

    private func startLocked(config: String, executableURL: URL) throws {
        runGeneration &+= 1
        let generation = runGeneration
        try checkConfig(config: config, executableURL: executableURL)

        let task = Process()
        let startedAt = Date()
        task.terminationHandler = { [weak self] proc in
            guard let self else { return }
            os_log("sing-box terminated: %d", log: self.logger, type: proc.terminationStatus == 0 ? .default : .error,
                   proc.terminationStatus)
            self.queue.async {
                // Чужое поколение: туннель уже остановлен или перезапущен, а
                // этот обработчик — эхо прошлого процесса. Ни трогать `process`
                // (там уже новый), ни тем более перезапускать нельзя.
                guard generation == self.runGeneration else { return }
                self.process = nil
                guard proc.terminationStatus != 0,
                      Date().timeIntervalSince(startedAt) > 1.5,
                      let config = self.lastConfig, let exe = self.lastExecutableURL else { return }
                guard self.shouldAutoRestart() else {
                    os_log("Слишком много падений подряд — автоперезапуск остановлен",
                           log: self.logger, type: .error)
                    return
                }
                os_log("Auto-restarting sing-box…", log: self.logger, type: .default)
                try? self.startLocked(config: config, executableURL: exe)
            }
        }

        try launch(task, command: "run", config: config, executableURL: executableURL)
        process = task
        os_log("sing-box started PID=%d", log: logger, type: .default, task.processIdentifier)
    }

    /// Передаём данные через stdin для check и run. Вывод ядра может содержать
    /// части подписки, поэтому не отправляем его в os_log и ответы XPC.
    private func launch(_ task: Process, command: String, config: String, executableURL: URL) throws {
        let pipe = Pipe()
        let writer = pipe.fileHandleForWriting
        defer { try? writer.close() }
        task.executableURL = executableURL
        task.arguments = [command, "-c", "stdin"]
        task.currentDirectoryURL = workDirectory
        task.standardInput = pipe
        task.standardOutput = FileHandle.nullDevice
        task.standardError = FileHandle.nullDevice

        // Досрочный выход ядра не должен убивать демон по SIGPIPE. Если оно
        // перестало читать, большая подписка не должна навечно блокировать stop.
        let fd = writer.fileDescriptor
        let deliveryError = NSError(domain: "SingboxRunner", code: 5, userInfo: [
            NSLocalizedDescriptionKey: "Не удалось передать конфигурацию sing-box",
        ])
        guard fcntl(fd, F_SETNOSIGPIPE, 1) == 0,
              fcntl(fd, F_SETFL, O_NONBLOCK) == 0 else { throw deliveryError }
        try task.run()
        let deadline = DispatchTime.now() + .seconds(3)
        let delivered = Data(config.utf8).withUnsafeBytes { bytes -> Bool in
            guard let base = bytes.baseAddress else { return false }
            var writable = pollfd(fd: fd, events: Int16(POLLOUT), revents: 0)
            var offset = 0
            while offset < bytes.count {
                guard DispatchTime.now() < deadline else { return false }
                let n = write(fd, base.advanced(by: offset), bytes.count - offset)
                if n > 0 { offset += n; continue }
                if n < 0 && errno == EINTR { continue }
                guard n < 0 && errno == EAGAIN else { return false }
                if poll(&writable, 1, 100) < 0 && errno != EINTR { return false }
            }
            return true
        }
        guard delivered else {
            hardKill(task)
            throw deliveryError
        }
    }

    private func checkConfig(config: String, executableURL: URL) throws {
        let task = Process()
        // Передача конфига укладывается в общий срок проверки.
        let deadline = DispatchTime.now() + Self.checkTimeout
        try launch(task, command: "check", config: config, executableURL: executableURL)
        let finished = waitForExit(task, deadline: deadline)
        if !finished { hardKill(task) }
        guard finished else {
            throw NSError(domain: "SingboxRunner", code: 4, userInfo: [
                NSLocalizedDescriptionKey:
                    "sing-box не ответил на проверку конфигурации за \(Int(Self.checkTimeout)) с — ядро остановлено.",
            ])
        }
        guard task.terminationStatus == 0 else {
            throw NSError(domain: "SingboxRunner", code: 3, userInfo: [
                NSLocalizedDescriptionKey: "sing-box отклонил конфигурацию (код \(task.terminationStatus))",
            ])
        }
    }

    private func stopLocked() {
        // Смена поколения обесценивает обработчики завершения всех прошлых
        // процессов: остановка означает остановку, а не «перезапустить, если
        // успеет проснуться очередь».
        runGeneration &+= 1
        restartTimestamps.removeAll()
        lastConfig = nil
        lastExecutableURL = nil
        guard let task = process, task.isRunning else { process = nil; return }
        os_log("Stopping sing-box…", log: logger, type: .default)
        task.terminationHandler = nil
        task.terminate()
        // Раньше здесь стоял `waitUntilExit()` без срока. Если ядро зависает на
        // разборке utun (а это ровно тот случай, ради которого его и
        // останавливают), демон не возвращается из stopTunnel никогда, и у
        // человека намертво залипает кнопка «Отключить».
        if !waitForExit(task, deadline: .now() + Self.terminateTimeout) {
            os_log("sing-box не завершился по SIGTERM — SIGKILL", log: logger, type: .error)
            hardKill(task)
        }
        if !task.isRunning { process = nil }
    }

    /// Ждёт завершения не дольше срока. `true` — процесс завершился сам.
    private func waitForExit(_ task: Process, deadline: DispatchTime) -> Bool {
        while task.isRunning && DispatchTime.now() < deadline {
            usleep(50_000)
        }
        return !task.isRunning
    }

    private func hardKill(_ task: Process) {
        guard task.isRunning else { return }
        kill(task.processIdentifier, SIGKILL)
        _ = waitForExit(task, deadline: .now() + Self.killTimeout)
    }

    /// true — можно перезапускать; false — превышен лимит попыток за окно времени.
    private func shouldAutoRestart() -> Bool {
        let now = Date()
        restartTimestamps.append(now)
        restartTimestamps.removeAll { now.timeIntervalSince($0) > Self.restartWindow }
        return restartTimestamps.count <= Self.maxRestartsInWindow
    }
}
