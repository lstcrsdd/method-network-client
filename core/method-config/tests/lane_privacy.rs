use method_config::{
    lanes::{build, BLOCK, DIRECT},
    parse,
    policy::{Flow, Lane, LanePolicy, Match, ValidationError},
    singbox::Options,
};
use serde::Deserialize;

#[test]
fn malformed_direct_exceptions_are_rejected() {
    let profiles = [parse("trojan://demo@192.0.2.1:443?sni=node.example").unwrap()];
    let mut policy = LanePolicy::factory_with_min_axes(1);
    for matcher in [
        Match::Port(vec![]),
        Match::Port(vec![443, 0]),
        Match::ProcessName(vec![" ".into()]),
        Match::DomainSuffix(vec!["example.org".into(), "".into()]),
    ] {
        policy.flows[0].matcher = matcher;
        assert!(matches!(
            build(&profiles, Some(&policy), &Options::new("test")),
            Err(ValidationError::InvalidMatcher)
        ));
    }
}

#[derive(Deserialize)]
struct Case {
    tunnel: String,
    direct: String,
    keywords: Vec<String>,
    expected: Option<String>,
}

#[test]
fn dns_and_default_route_share_a_protected_lane() {
    let cases: Vec<Case> =
        serde_json::from_str(include_str!("../../../tests/lane-privacy-v1.json")).unwrap();
    let profiles = [parse("trojan://demo@192.0.2.1:443?sni=node.example").unwrap()];
    for case in cases {
        let tunnel = Lane::new(&case.tunnel, "VPN");
        let mut direct = Lane::new(&case.direct, "Direct");
        direct.allows_direct = true;
        direct.justification = Some("Local service".into());
        let policy = LanePolicy {
            lanes: vec![tunnel, direct],
            flows: vec![Flow {
                matcher: Match::DomainKeyword(case.keywords),
                lane: case.direct,
                note: None,
            }],
            default_lane: case.tunnel,
        };
        let result = build(&profiles, Some(&policy), &Options::new("test"));
        let Some(expected) = case.expected else {
            assert!(matches!(result, Err(ValidationError::InvalidMatcher)));
            continue;
        };
        let plan = result.unwrap();
        assert_eq!(plan.default_lane_tag, expected);
        assert_eq!(plan.config["route"]["final"], expected);
        let dns = &plan.config["dns"];
        assert_eq!(dns["final"], "remote");
        let remote = dns["servers"]
            .as_array()
            .unwrap()
            .iter()
            .find(|s| s["tag"] == dns["final"])
            .unwrap();
        assert_eq!(remote["detour"], expected);
        assert!(plan.lanes[&expected].iter().any(|m| m == BLOCK));
        assert!(plan.lanes[&expected].iter().all(|m| m != DIRECT));
    }
}
