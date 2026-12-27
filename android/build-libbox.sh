#!/usr/bin/env bash
# Build the Android runtime with a working gVisor detach. Keep the Go module cache intact.
set -euo pipefail
root="$(cd "$(dirname "$0")" && pwd)"
tmp="$(mktemp -d "${TMPDIR:-/tmp}/method-libbox.XXXXXXXX")"
trap 'rm -rf "$tmp"' EXIT
export ANDROID_HOME="${ANDROID_HOME:-$HOME/Library/Android/sdk}"
export JAVA_HOME="${JAVA_HOME:-/Applications/Android Studio.app/Contents/jbr/Contents/Home}"
export GOBIN="$tmp/bin"
export PATH="$GOBIN:$JAVA_HOME/bin:$PATH"
export GOWORK=off
mkdir -p "$GOBIN" "$root/app/libs"
cd "$tmp"
go install github.com/sagernet/gomobile/cmd/{gomobile,gobind}@v0.1.12

copy_module() {
  local path
  path="$(go mod download -json "$1" | python3 -c '
import json, sys
m = json.load(sys.stdin)
if m.get("Sum") != sys.argv[1]:
    sys.exit("Unexpected module checksum")
print(m["Dir"])
' "$2")"
  mkdir -p "$3"
  cp -R "$path/." "$3/"
  chmod -R u+w "$3"
}
copy_module github.com/sagernet/sing-box@v1.13.13 'h1:pkaR7I3E4a3dx/Cln1ReOQRLzrPe33IOTxnM7ogHwLk=' box
copy_module github.com/sagernet/sing-tun@v0.8.10-0.20260603023501-3b51857024d0 'h1:7vzu+cNhb6SPFlctP036zCsVHQEIJvLhNsY/PNpoH9o=' box/sing-tun
cd box
cp "$root/libbox/method_monitor.go" experimental/libbox/
patch -d sing-tun -p1 < "$root/libbox/detach.patch"
go mod edit -replace github.com/sagernet/sing-tun=./sing-tun
gomobile bind -o libbox.aar -target "${METHOD_GOMOBILE_TARGET:-android/arm64}" \
  -androidapi 26 -javapkg=io.nekohasekai -libname=box -trimpath -buildvcs=false \
  -ldflags '-X github.com/sagernet/sing-box/constant.Version=1.13.13 -X internal/godebug.defaultGODEBUG=multipathtcp=0 -s -w -buildid= -checklinkname=0' \
  -tags 'with_gvisor,with_quic,with_wireguard,with_utls,with_clash_api,badlinkname,tfogo_checklinkname0' \
  ./experimental/libbox
cp libbox.aar "$root/app/libs/libbox.aar"
