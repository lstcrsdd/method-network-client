#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
build="$(mktemp -d)"
trap 'rm -f "$build/test" "$build/single.json" "$build/multi.json"; rmdir "$build"' EXIT
swiftc Shared/Models/ServerProfile.swift \
    Shared/Core/{LanePolicy,LaneConfigBuilder,SingBoxConfigBuilder}.swift \
    Tests/SplitRoutingTests.swift -o "$build/test"
"$build/test" "$build"
for config in single multi; do
    Resources/sing-box check -c "$build/$config.json"
done
