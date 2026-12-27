#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
: "${JSON_JAR:?Set JSON_JAR to an org.json jar}"
src=app/src/main/java/network/method/client
out="$(mktemp -d)"
trap 'rm -rf "$out"' EXIT
javac -encoding UTF-8 -cp "$JSON_JAR" -d "$out" "$src"/{AppRouting,TunnelAccess,ApiSecret,PhysicalNetworkChoice,PreferredRoutes,Store,Subscriptions}.java tests/stubs/*.java tests/*Test.java
for test in StoreTest SubscriptionsTest AppRoutingTest TunnelAccessTest PreferredRoutesTest PhysicalNetworkChoiceTest; do
    java -cp "$out:$JSON_JAR" "network.method.client.$test"
done
