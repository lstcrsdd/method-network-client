#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
build="$(mktemp -d)"
trap 'rm -rf "$build"' EXIT
swiftc MethodHelper/SingboxRunner.swift Tests/HelperLifecycleTests.swift -o "$build/test"
"$build/test" "$build" "$PWD/Resources/sing-box"
