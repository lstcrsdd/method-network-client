import CryptoKit
import Foundation
import Security

/// Формат MTHD1 из первого выпуска. Старый ключ Keychain нужен только
/// для чтения ранее сохранённых записей при переносе профилей.
enum SecretStore {

    private static let service = "network.method.client"
    private static let account = "store-key-v1"


    private static func key() throws -> SymmetricKey {
        var uuid = uuid_t(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)
        var wait = timespec(tv_sec: 5, tv_nsec: 0)
        guard gethostuuid(&uuid, &wait) == 0 else {
            throw StoreError.machineIdentityUnavailable
        }
        let material = withUnsafeBytes(of: uuid) { Data($0) }
        return HKDF<SHA256>.deriveKey(
            inputKeyMaterial: SymmetricKey(data: material),
            salt: try salt(),
            info: Data("network.method.client store v2".utf8),
            outputByteCount: 32
        )
    }

    private static let saltLock = NSLock()

    private static func salt() throws -> Data {
        saltLock.lock()
        defer { saltLock.unlock() }
        let url = directory().appendingPathComponent("store-salt.bin")
        if FileManager.default.fileExists(atPath: url.path) {
            let existing = try Data(contentsOf: url)
            guard existing.count == 32 else { throw StoreError.sealFailed }
            return existing
        }
        var bytes = [UInt8](repeating: 0, count: 32)
        guard SecRandomCopyBytes(kSecRandomDefault, bytes.count, &bytes) == errSecSuccess else {
            throw StoreError.sealFailed
        }
        let fresh = Data(bytes)
        try fresh.write(to: url, options: .atomic)
        try? FileManager.default.setAttributes([.posixPermissions: 0o600],
                                               ofItemAtPath: url.path)
        return fresh
    }

    private static func directory() -> URL {
        let base = FileManager.default
            .urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("Method", isDirectory: true)
        try? FileManager.default.createDirectory(at: base, withIntermediateDirectories: true,
                                                 attributes: [.posixPermissions: 0o700])
        return base
    }

    private static func legacyKey() -> SymmetricKey? {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
            kSecReturnData as String: true,
            kSecMatchLimit as String: kSecMatchLimitOne,
        ]
        var item: CFTypeRef?
        guard SecItemCopyMatching(query as CFDictionary, &item) == errSecSuccess,
              let data = item as? Data else { return nil }
        return SymmetricKey(data: data)
    }

    public private(set) static var lastOpenUsedLegacyKey = false

    static func clashSecret() -> String {
        let url = directory().appendingPathComponent("clash-secret.dat")
        if let sealed = try? Data(contentsOf: url),
           let raw = try? open(sealed),
           let text = String(data: raw, encoding: .utf8), !text.isEmpty {
            return text
        }
        if let data = try? readRaw(account: "clash-api-secret-v1"),
           let text = String(data: data, encoding: .utf8), !text.isEmpty {
            if let sealed = try? seal(Data(text.utf8)) {
                try? sealed.write(to: url, options: .atomic)
                try? FileManager.default.setAttributes([.posixPermissions: 0o600],
                                                       ofItemAtPath: url.path)
            }
            return text
        }
        let secret = SymmetricKey(size: .bits256).withUnsafeBytes { Data($0).base64EncodedString() }
        if let sealed = try? seal(Data(secret.utf8)) {
            try? sealed.write(to: url, options: .atomic)
            try? FileManager.default.setAttributes([.posixPermissions: 0o600],
                                                   ofItemAtPath: url.path)
        }
        return secret
    }

    private static func readRaw(account: String) throws -> Data? {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
            kSecReturnData as String: true,
            kSecMatchLimit as String: kSecMatchLimitOne,
        ]
        var item: CFTypeRef?
        let status = SecItemCopyMatching(query as CFDictionary, &item)
        if status == errSecItemNotFound { return nil }
        guard status == errSecSuccess else { throw StoreError.keychain(status) }
        return item as? Data
    }


    private static let magic = Data("MTHD1".utf8)

    static func seal(_ plaintext: Data) throws -> Data {
        let box = try AES.GCM.seal(plaintext, using: key())
        guard let combined = box.combined else { throw StoreError.sealFailed }
        return magic + combined
    }

    static func open(_ data: Data) throws -> Data {
        guard isSealed(data) else { throw StoreError.notSealed }
        let box = try AES.GCM.SealedBox(combined: data.dropFirst(magic.count))
        do {
            let plain = try AES.GCM.open(box, using: key())
            lastOpenUsedLegacyKey = false
            return plain
        } catch {
            guard let legacy = legacyKey() else { throw error }
            let plain = try AES.GCM.open(box, using: legacy)
            lastOpenUsedLegacyKey = true
            return plain
        }
    }

    static func isSealed(_ data: Data) -> Bool {
        data.count > magic.count && data.prefix(magic.count) == magic
    }

    enum StoreError: Error, LocalizedError {
        case keychain(OSStatus)
        case sealFailed
        case notSealed
        case machineIdentityUnavailable

        var errorDescription: String? {
            switch self {
            case .keychain(let status):
                return "Связка ключей недоступна (код \(status))"
            case .sealFailed:
                return "Не удалось зашифровать данные"
            case .notSealed:
                return "Файл не зашифрован"
            case .machineIdentityUnavailable:
                return "Не удалось определить идентификатор машины"
            }
        }
    }
}
