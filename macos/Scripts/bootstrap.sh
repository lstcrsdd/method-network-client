#!/usr/bin/env bash
# Bootstrap окружения для сборки Method VPN (macOS).
# Идемпотентно: можно запускать повторно.
set -euo pipefail

SB_VERSION="1.13.13"
XCODEGEN_VERSION="2.45.4"
ARCH="arm64"   # Apple Silicon
# При обновлении сверить digest архива из GitHub Releases и хеш файла внутри.
SB_ARCHIVE_SHA="4ac414d4ede9ec21bc79d8ccf40b4679429203b9e06ad96d2d8d34c0fe940558"
SB_BINARY_SHA="b6056a1fa50e3abbe4d1c6bb85687396c6faf5c3d42f347e760191a5b218751d"
XG_ARCHIVE_SHA="090ec29491aad50aec10631bf6e62253fed733c50f3aab0f5ffc86bc170bdbef"
XG_BINARY_SHA="6aa2b4da95304b343bea12890c59f9655aa428c08b351d57d592cfab4e88a9f1"

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
RES="$ROOT/Resources"
TOOLS="$ROOT/.tools"
mkdir -p "$RES" "$TOOLS"

say() { printf "\033[1;36m==>\033[0m %s\n" "$*"; }
warn() { printf "\033[1;33m!!\033[0m %s\n" "$*"; }

verify_sha256() {
  local digest
  digest="$(shasum -a 256 "$1")" || return 1
  if [ "${digest%% *}" != "$2" ]; then
    warn "Контрольная сумма SHA-256 не совпадает. Файл $1 не будет запущен." >&2
    return 1
  fi
}

# 1) Лицензия Xcode -----------------------------------------------------------
if ! /usr/bin/xcrun clang --version >/dev/null 2>&1; then
  warn "Лицензия Xcode не принята. Выполни один раз:"
  warn "    sudo xcodebuild -license accept"
  exit 1
fi
say "Xcode toolchain OK ($(xcodebuild -version | head -1))"

# 2) sing-box (ядро, darwin-${ARCH}) -----------------------------------------
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
if [ -x "$RES/sing-box" ] && verify_sha256 "$RES/sing-box" "$SB_BINARY_SHA"; then
  say "sing-box $SB_VERSION уже на месте"
else
  say "Скачиваю sing-box $SB_VERSION ($ARCH)…"
  url="https://github.com/SagerNet/sing-box/releases/download/v${SB_VERSION}/sing-box-${SB_VERSION}-darwin-${ARCH}.tar.gz"
  curl -fsSL --retry 3 --proto '=https' -o "$tmp/sb.tgz" "$url"
  verify_sha256 "$tmp/sb.tgz" "$SB_ARCHIVE_SHA"
  tar -xOf "$tmp/sb.tgz" "sing-box-${SB_VERSION}-darwin-${ARCH}/sing-box" > "$tmp/sing-box"
  verify_sha256 "$tmp/sing-box" "$SB_BINARY_SHA"
  install -m 755 "$tmp/sing-box" "$RES/sing-box"
  say "sing-box $SB_VERSION проверен"
fi

# 3) XcodeGen -----------------------------------------------------------------
presets="$TOOLS/xcodegen/share/xcodegen/SettingPresets"
if [ -x "$TOOLS/xcodegen/bin/xcodegen" ] &&
   [ -s "$presets/base.yml" ] && [ -s "$presets/Platforms/macOS.yml" ] &&
   [ -s "$presets/Configs/debug.yml" ] && [ -s "$presets/Configs/release.yml" ] &&
   verify_sha256 "$TOOLS/xcodegen/bin/xcodegen" "$XG_BINARY_SHA"; then
  say "XcodeGen уже на месте"
else
  say "Скачиваю XcodeGen ${XCODEGEN_VERSION}…"
  url="https://github.com/yonaskolb/XcodeGen/releases/download/${XCODEGEN_VERSION}/xcodegen.zip"
  curl -fsSL --retry 3 --proto '=https' -o "$tmp/xg.zip" "$url"
  verify_sha256 "$tmp/xg.zip" "$XG_ARCHIVE_SHA"
  unzip -q "$tmp/xg.zip" -d "$tmp"
  verify_sha256 "$tmp/xcodegen/bin/xcodegen" "$XG_BINARY_SHA"
  rm -rf "$TOOLS/xcodegen"
  mv "$tmp/xcodegen" "$TOOLS/xcodegen"
  chmod +x "$TOOLS/xcodegen/bin/xcodegen"
  say "XcodeGen $XCODEGEN_VERSION проверен"
fi

say "Готово. Дальше:"
echo "    $TOOLS/xcodegen/bin/xcodegen generate    # сгенерировать .xcodeproj"
echo "    open Method.xcodeproj"
