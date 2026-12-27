#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")" && pwd)"
SDK="${ANDROID_HOME:-$HOME/Library/Android/sdk}"
JBR="${JAVA_HOME:-/Applications/Android Studio.app/Contents/jbr/Contents/Home}"
JAVA="$JBR/bin/java"
JAVAC="$JBR/bin/javac"
KEYTOOL="$JBR/bin/keytool"
export JAVA_HOME="$JBR"
export PATH="$JAVA_HOME/bin:$PATH"

PLATFORM="$SDK/platforms/android-36.1/android.jar"
BT=""
for candidate in "$SDK/build-tools/37.0.0" "$SDK/build-tools/36.1.0" "$SDK/build-tools/35.0.0"; do
  if [ -x "$candidate/aapt2" ]; then BT="$candidate"; break; fi
done
[ -n "$BT" ] || { echo "Android build-tools не найдены" >&2; exit 1; }
[ -f "$PLATFORM" ] || { echo "android.jar не найден: $PLATFORM" >&2; exit 1; }

# Версия в одном месте. Раньше она была вписана в середину вызова aapt2, и
# поднять её перед релизом означало вспомнить, где именно она зарыта.
#
# versionCode — целое, которое Android сравнивает при обновлении: меньше
# установленного, и обновление не поставится. versionName видит человек.
VERSION_CODE="${METHOD_VERSION_CODE:-16}"
VERSION_NAME="${METHOD_VERSION_NAME:-1.1.3}"

BUILD="$(mktemp -d "${TMPDIR:-/tmp}/method-android.XXXXXXXX")"
trap 'rm -rf "$BUILD"' EXIT
APP="$ROOT/app/src/main"
OUT="$ROOT/dist"
mkdir -p "$BUILD/compiled" "$BUILD/gen" "$BUILD/classes" "$BUILD/dex" "$OUT"

AAR="$ROOT/app/libs/libbox.aar"
AAR_DIR="$BUILD/libbox-aar"
LIBBOX_JAR=""
if [ -f "$AAR" ]; then
  mkdir -p "$AAR_DIR"
  unzip -q "$AAR" -d "$AAR_DIR"
  LIBBOX_JAR="$AAR_DIR/classes.jar"
  [ -s "$LIBBOX_JAR" ] || { echo "В AAR нет classes.jar" >&2; exit 1; }
else
  echo "Нужен $AAR (см. BUILDING.md)" >&2
  exit 1
fi

echo "1/6 aapt2 compile"
"$BT/aapt2" compile --dir "$APP/res" -o "$BUILD/compiled/res.zip"

echo "2/6 aapt2 link"
"$BT/aapt2" link \
  -I "$PLATFORM" \
  --manifest "$APP/AndroidManifest.xml" \
  --min-sdk-version 26 \
  --target-sdk-version 36 \
  --version-code "$VERSION_CODE" \
  --version-name "$VERSION_NAME" \
  -R "$BUILD/compiled/res.zip" \
  -A "$APP/assets" \
  --auto-add-overlay \
  --java "$BUILD/gen" \
  -o "$BUILD/unsigned.apk"

echo "3/6 javac"
find "$APP/java" "$BUILD/gen" -name '*.java' | sed 's/^/"/;s/$/"/' > "$BUILD/sources.txt"
JAVAC_CP="$PLATFORM"
if [ -f "$LIBBOX_JAR" ]; then JAVAC_CP="$JAVAC_CP:$LIBBOX_JAR"; fi
"$JAVAC" -encoding UTF-8 -source 17 -target 17 -classpath "$JAVAC_CP" -d "$BUILD/classes" @"$BUILD/sources.txt"

echo "4/6 d8"
find "$BUILD/classes" -name '*.class' > "$BUILD/classes.txt"
"$BT/d8" --min-api 26 --output "$BUILD/dex" @"$BUILD/classes.txt"
(cd "$BUILD/dex" && zip -q -r "$BUILD/unsigned.apk" classes.dex)

if [ -f "$LIBBOX_JAR" ]; then
  echo "4.5/6 dex libbox"
  mkdir -p "$BUILD/libbox-dex"
  "$BT/d8" --min-api 26 --classpath "$PLATFORM" --output "$BUILD/libbox-dex" "$LIBBOX_JAR"
  cp "$BUILD/libbox-dex/classes.dex" "$BUILD/classes2.dex"
fi
(cd "$BUILD" && zip -q "$BUILD/unsigned.apk" classes2.dex)

echo "4.6/6 embed native libs"
ABIS="${METHOD_ANDROID_ABIS:-arm64-v8a}"
for abi in $ABIS; do
  case "$abi" in
    arm64-v8a|armeabi-v7a|x86_64) ;;
    *) echo "Неизвестный ABI: $abi" >&2; exit 1 ;;
  esac
  RUST_SO="$ROOT/../core/build/android/$abi/libmethod_android.so"
  BOX_SO="$AAR_DIR/jni/$abi/libbox.so"
  [ -s "$RUST_SO" ] && [ -s "$BOX_SO" ] || {
    echo "Для $abi необходимы libbox.so и libmethod_android.so" >&2
    exit 1
  }
  mkdir -p "$BUILD/native/lib/$abi"
  cp "$RUST_SO" "$BOX_SO" "$BUILD/native/lib/$abi/"
done
(cd "$BUILD/native" && find lib -type f -name '*.so' -print | zip -q "$BUILD/unsigned.apk" -@)

echo "5/6 zipalign"
"$BT/zipalign" -P 16 -f 4 "$BUILD/unsigned.apk" "$BUILD/aligned.apk"

echo "6/6 sign"
if [ "${METHOD_UNSIGNED:-0}" = "1" ]; then
  cp "$BUILD/aligned.apk" "$OUT/Method-android-$VERSION_NAME-unsigned.apk"
  echo "Готово к подписи: $OUT/Method-android-$VERSION_NAME-unsigned.apk"
  exit 0
fi
if [ "${METHOD_RELEASE:-0}" = "1" ]; then
  # РЕЛИЗ. Подписываем ключом человека, лежащим вне репозитория.
  #
  # Пароль не берётся из переменных окружения и не передаётся аргументом:
  # аргументы видны в списке процессов любому пользователю машины, а
  # переменные наследуются дочерними процессами и попадают в дампы. apksigner
  # получает пароль из терминала или через stdin из Связки ключей.
  KEYSTORE="${METHOD_KEYSTORE:-$HOME/.method-keys/method-release-v2.p12}"
  ALIAS="${METHOD_KEY_ALIAS:-method}"
  if [ ! -f "$KEYSTORE" ]; then
    echo "Релизного ключа нет: $KEYSTORE" >&2
    echo "Создайте его: ./make-release-key.sh" >&2
    exit 1
  fi

  APK="$OUT/Method-android-$VERSION_NAME.apk"
  if [ "${METHOD_USE_KEYCHAIN:-0}" = "1" ]; then
    # Пароль передаётся по каналу прямо из Связки ключей в apksigner.
    /usr/bin/security find-generic-password -s "network.method.client.android.release.v2" -a "$ALIAS" -w |
      "$BT/apksigner" sign --ks "$KEYSTORE" --ks-key-alias "$ALIAS" --ks-pass stdin --v4-signing-enabled false \
        --out "$BUILD/signed.apk" "$BUILD/aligned.apk"
    fingerprint="$("$BT/apksigner" verify --print-certs "$BUILD/signed.apk" | awk '/certificate SHA-256 digest:/ {print $NF}' | sort -u)"
    [ "$fingerprint" = "2cb01bd16fc43f97ff64ebd18aa45c34544f9f7bdd82ba86c39331b56237d490" ] || {
      echo "Не совпадает сертификат Method 1.1.0" >&2
      exit 1
    }
    mv "$BUILD/signed.apk" "$APK"
  else
    "$BT/apksigner" sign --ks "$KEYSTORE" --ks-key-alias "$ALIAS" --out "$APK" "$BUILD/aligned.apk"
  fi
  "$BT/apksigner" verify --print-certs "$APK" | grep -iE "SHA-256 digest|verif" | sed 's/^/  /'

  echo
  echo "  Сверьте отпечаток с тем, что выдал make-release-key.sh."
  echo "  Не совпал — значит подписано ДРУГИМ ключом, и такая сборка не"
  echo "  установится поверх уже выпущенной."
else
  # ОТЛАДКА. Ключ одноразовый, генерируется на месте и в репозиторий не
  # попадает (закрыт .gitignore). Пароль общеизвестен намеренно: этим ключом
  # ничего выпускать нельзя, и притворяться, будто он что-то защищает, вредно.
  KEYSTORE="$ROOT/debug.keystore"
  if [ ! -f "$KEYSTORE" ]; then
    "$KEYTOOL" -genkeypair -v -keystore "$KEYSTORE" -storepass android -alias androiddebugkey -keypass android \
      -keyalg RSA -keysize 2048 -validity 10000 -dname "CN=Method Debug, OU=Method, O=Method, L=Moscow, S=Moscow, C=RU" >/dev/null
  fi
  APK="$OUT/Method-android-debug.apk"
  "$BT/apksigner" sign --ks "$KEYSTORE" --ks-pass pass:android --key-pass pass:android --out "$APK" "$BUILD/aligned.apk"
  "$BT/apksigner" verify "$APK"
fi
ls -lh "$APK"
