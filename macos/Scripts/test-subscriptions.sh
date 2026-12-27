#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
build="$(mktemp -d)"
trap 'rm -f "$build/test"; rmdir "$build"' EXIT
swiftc Shared/Models/{ServerProfile,ShareLinkParser}.swift \
    Shared/Core/{JSONDepthGuard,SingBoxConfigBuilder}.swift \
    Method/{DeviceIdentity,SubscriptionService,SubscriptionModels,SubscriptionRefresh}.swift \
    Tests/SubscriptionRefreshTests.swift -o "$build/test"
"$build/test" ../tests/desktop-refresh-v1.json
