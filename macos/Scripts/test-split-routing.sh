#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
build="$(mktemp -d)"
trap 'rm -f "$build/test" "$build/single.json" "$build/multi.json" "$build"/lane-*.json; rmdir "$build"' EXIT
swiftc Shared/Models/ServerProfile.swift \
    Shared/Core/{LanePolicy,LaneConfigBuilder,SingBoxConfigBuilder}.swift \
    Tests/SplitRoutingTests.swift -o "$build/test"
"$build/test" "$build" ../tests/lane-privacy-v1.json
for config in "$build"/*.json; do
    Resources/sing-box check -c "$config"
done
