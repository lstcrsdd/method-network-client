import Foundation

@main
struct SplitRoutingTests {
    typealias Object = [String: Any]

    static func main() throws {
        let server = ServerProfile(name: "one", protocol: .shadowsocks, host: "192.0.2.1", port: 443,
            parameters: .shadowsocks(.init(method: "aes-256-gcm", password: "example")))
        let backup = ServerProfile(name: "two", protocol: .trojan, host: "192.0.2.2", port: 443,
            parameters: .trojan(.init(password: "example", sni: "node.example.org")))
        let options = SingBoxConfigBuilder.Options(clashSecret: UUID().uuidString)
        var policy = LanePolicy.factory()
        policy.flows += [
            .init(match: .domainSuffix(["secure.example.org"]), lane: "web"),
            .init(match: .domainSuffix(["example.org"]), lane: "lan"),
            .init(match: .processName(["DemoDirect"]), lane: "lan"),
            .init(match: .port([8443]), lane: "web"),
        ]
        func single(_ policy: LanePolicy) throws -> Object {
            let json = try LaneConfigBuilder.singleServerJSON(profile: server, policy: policy, options: options)
            return try JSONSerialization.jsonObject(with: Data(json.utf8)) as! Object
        }

        // Одно и то же правило должно работать до и после отката на один узел.
        let plan = try LaneConfigBuilder.build(profiles: [server, backup], policy: policy, options: options)
        precondition(plan.lanes["L.lan"] == ["OUT_direct"])
        precondition(plan.lanes["L.web"]?.contains("OUT_direct") == false)
        let singleConfig = try single(policy)
        for (name, config, direct, vpn) in [("single", singleConfig, "direct", "proxy"),
                                            ("multi", plan.config, "L.lan", "L.web")] {
            let inbounds = config["inbounds"] as! [Object]
            precondition(inbounds.count == 1 && inbounds[0]["type"] as? String == "tun")
            let route = config["route"] as! Object
            precondition(route["final"] as? String == vpn)
            precondition((route["default_domain_resolver"] as? Object)?["server"] as? String == "remote")
            let rules = route["rules"] as! [Object]
            precondition(rules.count == 8)
            precondition(rules[0]["action"] as? String == "sniff")
            precondition(rules[1]["action"] as? String == "hijack-dns")
            precondition((rules[2]["ip_cidr"] as? [String])?.contains("192.0.2.1/32") == true)
            precondition(rules[2]["outbound"] as? String == (name == "single" ? "direct" : "OUT_direct"))
            precondition(rules[3]["ip_is_private"] as? Bool == true)
            precondition(rules[4]["domain_suffix"] as? [String] == ["secure.example.org"])
            precondition(rules[5]["domain_suffix"] as? [String] == ["example.org"])
            precondition(rules[6]["process_name"] as? [String] == ["DemoDirect"])
            precondition(rules[7]["port"] as? [Int] == [8443])
            precondition(rules.dropFirst(3).map { $0["outbound"] as! String } == [direct, vpn, direct, direct, vpn])
            let file = URL(fileURLWithPath: CommandLine.arguments[1]).appendingPathComponent(name + ".json")
            try JSONSerialization.data(withJSONObject: config).write(to: file)
        }

        // Снятие требования к числу транспортов касается только одиночного режима.
        do {
            _ = try LaneConfigBuilder.build(profiles: [server], policy: policy, options: options)
            preconditionFailure("Принята полоса с недостаточным числом транспортов")
        } catch LanePolicy.ValidationError.notEnoughAxes {}
        var invalid = policy
        invalid.defaultLane = "lan"
        do {
            _ = try single(invalid)
            preconditionFailure("Разрешён прямой выход по умолчанию")
        } catch LanePolicy.ValidationError.defaultLaneAllowsDirect {}
        invalid = policy
        invalid.flows[1].lane = "missing"
        do {
            _ = try single(invalid)
            preconditionFailure("Принято правило без полосы")
        } catch LanePolicy.ValidationError.unknownLane {}
        for matcher in [LanePolicy.Match.port([]), .port([443, 0]), .port([65536]),
                        .processName([" "]), .domainSuffix(["example.org", ""])] {
            invalid = policy
            invalid.flows[0].match = matcher
            do { _ = try single(invalid); preconditionFailure("Принято некорректное исключение") }
            catch LanePolicy.ValidationError.invalidMatcher {}
        }
        struct Case: Decodable {
            let tunnel, direct: String
            let keywords: [String]
            let expected: String?
        }
        let file = URL(fileURLWithPath: CommandLine.arguments[2])
        let cases = try JSONDecoder().decode([Case].self, from: Data(contentsOf: file))
        for (index, item) in cases.enumerated() {
            let custom = LanePolicy(lanes: [
                .init(id: item.tunnel, title: "VPN"),
                .init(id: item.direct, title: "Direct", allowsDirect: true, justification: "Local service"),
            ], flows: [.init(match: .domainKeyword(item.keywords), lane: item.direct)], defaultLane: item.tunnel)
            func multi() throws -> LaneConfigBuilder.Plan {
                try LaneConfigBuilder.build(profiles: [server, backup], policy: custom, options: options)
            }
            guard let expected = item.expected else {
                do { _ = try multi(); preconditionFailure("Пустое правило принято") }
                catch LanePolicy.ValidationError.invalidMatcher {}
                do { _ = try single(custom); preconditionFailure("Пустое правило принято") }
                catch LanePolicy.ValidationError.invalidMatcher {}
                continue
            }
            let plan = try multi()
            precondition(plan.defaultLaneTag == expected)
            let route = plan.config["route"] as! Object
            precondition(route["final"] as? String == expected)
            let dns = plan.config["dns"] as! Object
            precondition(dns["final"] as? String == "remote")
            let servers = dns["servers"] as! [Object]
            let remote = servers.first { $0["tag"] as? String == "remote" }
            precondition(remote?["detour"] as? String == expected)
            precondition(plan.lanes[expected]?.contains("OUT_direct") == false)
            precondition(plan.lanes[expected]?.contains("OUT_block") == true)
            let path = URL(fileURLWithPath: CommandLine.arguments[1]).appendingPathComponent("lane-\(index).json")
            try JSONSerialization.data(withJSONObject: plan.config).write(to: path)
        }
        print("Проверены исключения, приоритет правил и защищённый маршрут по умолчанию.")
    }
}
