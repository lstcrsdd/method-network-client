import Foundation

@main
struct SubscriptionRefreshTests {
    struct Fixture: Decodable {
        let before, after: [String]
        let previousIndex: [Int?]
    }

    static func main() throws {
        try redirectTests()
        let file = URL(fileURLWithPath: CommandLine.arguments[1])
        let fixture = try JSONDecoder().decode(Fixture.self, from: Data(contentsOf: file))
        let old = try fixture.before.map(ShareLinkParser.parse)
        let new = try fixture.after.map(ShareLinkParser.parse)
        let id = UUID()
        let manual = StoredProfile(profile: try ShareLinkParser.parse(fixture.before[1]), subscriptionID: nil)
        let other = StoredProfile(profile: try ShareLinkParser.parse(fixture.before[1]), subscriptionID: UUID())
        let stored = [manual] + old.map { StoredProfile(profile: $0, subscriptionID: id) } + [other]
        func refresh(_ selected: UUID, _ profiles: [ServerProfile]) -> ([StoredProfile], UUID?) {
            SubscriptionRefresh.replace(in: stored, subscriptionID: id, profiles: profiles, selectedID: selected)
        }
        let (updated, selected) = refresh(old[1].id, new)
        precondition(selected == old[1].id && updated.first == manual && updated.last == other)
        precondition(Set(updated.map(\.id)).count == updated.count)
        precondition(updated.count == new.count + 2 && fixture.previousIndex.count == new.count)
        for (i, index) in fixture.previousIndex.enumerated() {
            var expected = new[i]
            if let index { expected.id = old[index].id }
            precondition(updated[i + 1] == StoredProfile(profile: expected, subscriptionID: id))
        }
        precondition(refresh(manual.id, new).1 == manual.id)
        precondition(refresh(other.id, new).1 == other.id)
        precondition(refresh(old[3].id, new).1 == new[0].id)
        precondition(refresh(old[1].id, []).1 == manual.id)
        let invalid = #"{"type":"hysteria2","server":"bad.example","server_port":65536,"password":"test"}"#
        let valid = #"{"type":"hysteria2","server":"ok.example","server_port":443,"password":"test"}"#
        let grpc = """
            {"type":"vless","tag":"Test","server":"grpc.example","server_port":443,
             "uuid":"11111111-2222-3333-4444-555555555555","flow":"xtls-rprx-vision",
             "tls":{"server_name":"www.example.org","reality":{"public_key":"PUBKEY","short_id":"ab"}},
             "transport":{"type":"grpc","service_name":"svc"}}
            """
        func parse(_ body: String) throws -> (profiles: [ServerProfile], skippedCount: Int) {
            try SubscriptionService.parseBody(Data(#"{"outbounds":[\#(body)]}"#.utf8))
        }
        let mixed = try parse([invalid, valid, grpc].joined(separator: ","))
        precondition(mixed.skippedCount == 1 && mixed.profiles.map(\.host) == ["ok.example", "grpc.example"])
        do {
            _ = try parse(invalid)
            preconditionFailure("Accepted an invalid subscription")
        } catch SubscriptionService.FetchError.empty {}
        let outbound = SingBoxConfigBuilder.outboundJSON(for: mixed.profiles[1])
        let transport = outbound["transport"] as? [String: String]
        precondition(transport == ["type": "grpc", "service_name": "svc"] && outbound["flow"] == nil)
        print("Desktop refresh v1 — Swift OK")
    }

    static func redirectTests() throws {
        typealias Download = SubscriptionService.Download
        func start(_ url: String) throws -> Download {
            try Download(URL(string: url)!, hwid: "TEST-ID")
        }
        func expectRejected(_ action: () throws -> Void) throws {
            do { try action(); preconditionFailure("Accepted an unsafe subscription URL") }
            catch SubscriptionService.FetchError.invalidAddress {}
        }
        func check(_ source: Download, device: Bool) {
            let request = source.request(userAgent: "Test") {
                precondition(device, "Accessed device identity without permission")
                return ["X-HWID": "TEST-ID", "X-Device-Name": "Test"]
            }
            precondition(request.value(forHTTPHeaderField: "User-Agent") == "Test")
            for name in ["X-HWID", "X-Device-Name"] {
                precondition((request.value(forHTTPHeaderField: name) != nil) == device)
            }
        }
        var source = try start("https://panel.example/sub")
        try source.follow("/update")
        try source.follow("https://PANEL.example:443/file")
        check(source, device: true)
        try source.follow("https://panel.example:8443/cdn")
        check(source, device: false)
        try source.follow("https://panel.example/sub")
        check(source, device: false)
        try source.follow("//files.example/test")
        check(source, device: false)
        try expectRejected { try source.follow("/six") }
        var local = try start("http://localhost/test")
        check(local, device: false)
        try local.follow("https://panel.example/test")
        check(local, device: false)
        try expectRejected { try local.follow("http://panel.example/test") }
        try expectRejected { try local.follow("https://user@panel.example/") }
        try expectRejected { try local.follow("file:///tmp/test") }
        try expectRejected { try local.follow(nil) }
        try expectRejected { _ = try start("http://localhost/%7Bhwid%7D") }
        var template = try start("https://panel.example/sub/%7Bhwid%7D")
        precondition(template.url.path == "/sub/TEST-ID")
        try expectRejected { try template.follow("https://cdn.example/sub/TEST-ID") }
        print("Subscription redirects — Swift OK")
    }
}
