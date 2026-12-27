#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
build="$(mktemp -d)"
trap 'rm -rf "$build"' EXIT
swiftc Shared/Core/PacketFilterKillSwitch.swift Shared/MethodVPNHelperProtocol.swift \
    Tests/PacketFilterTests.swift -o "$build/tests"
"$build/tests" "$build"
