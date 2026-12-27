import Foundation

@main
struct SubscriptionRefreshTests {
    struct Fixture: Decodable {
        let before, after: [String]
        let previousIndex: [Int?]
    }

    static func main() throws {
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
}
