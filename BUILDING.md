# Сборка из исходников

Клиент собирается из двух частей: движок выбора маршрута на Rust и
приложение на SwiftUI. Ядро **sing-box** в репозитории не хранится — его
скачивает `bootstrap.sh` с официального релиза SagerNet.

## Что нужно

* macOS 14+ на Apple Silicon
* Xcode 15+ (`sudo xcodebuild -license accept` — один раз)
* Rust (`rustup`), стабильная ветка
* XcodeGen — ставится скриптом ниже

## Шаги

```sh
cd macos
./Scripts/bootstrap.sh          # sing-box + XcodeGen + проверка лицензии
.tools/xcodegen/bin/xcodegen generate
open Method.xcodeproj
```

Движок собирается автоматически при сборке приложения: цель `Method`
вызывает `core/Scripts/build-macos.sh`, который собирает статическую
библиотеку и заголовок для Swift.

Для проверки подписок без запуска VPN выполните `./Scripts/test-subscriptions.sh`
из каталога `macos`. Тесты Swift и .NET используют один набор вымышленных
профилей из `tests/desktop-refresh-v1.json`. Поле `previousIndex` задаёт для каждой
новой строки индекс старого профиля, чей идентификатор должен сохраниться.
Значение `null` означает, что строка должна получить новый идентификатор.

Отдельно движок можно проверить так:

```sh
cd core && cargo test --workspace
```

## Релизная сборка

```sh
cd macos && ./Scripts/release.sh
```

Скрипт собирает **вне** синхронизируемых папок (iCloud навешивает
расширенные атрибуты уже после подписи, и проверка подписи падает),
проверяет подпись после архивации, считает sha256 и печатает готовую
команду публикации. Сам он ничего не публикует.

## Почему приложение подписано ad-hoc

У проекта нет платного аккаунта Apple, поэтому нет ни Developer ID, ни
нотаризации. Следствия описаны в заметках к релизу: установка идёт командой
в Терминале, а macOS может попросить подтвердить системную службу вручную.
Скрипт выпуска готов к нотаризации — она включается одной переменной, когда
аккаунт появится.

---

# Android

## Что нужно

- Android SDK с build-tools 37.0.0, 36.1.0 или 35.0.0 и платформой android-36.1
- JDK 17+ из Android Studio или через `JAVA_HOME`
- Rust с целями `aarch64-linux-android`, `armv7-linux-androideabi`,
  `x86_64-linux-android` и Android NDK
- Go, Python 3 и patch для сборки libbox. Проверено с Go 1.27.1 и NDK 28.2.13676358.

## Шаги

Из корня репозитория выполните команды ниже. Укажите `ANDROID_HOME`,
`ANDROID_NDK_HOME` и `JAVA_HOME`, если они отличаются от системных путей.
Для первой сборки нужен доступ к модулям Go. Бинарный AAR в Git не хранится.

```sh
# sing-box 1.13.13 с исправлением остановки gVisor
./android/build-libbox.sh

# общий слой под три архитектуры
cd core && ./Scripts/build-android.sh

# сам клиент
cd ../android && ./build-apk.sh
```

Скрипт libbox сверяет суммы модулей, копирует исходники во временный
каталог и применяет [исправление sing-tun](android/libbox/detach.patch).
При отключении обработчика gVisor вызов `Attach(nil)` должен дойти до
драйвера без обёртки. Иначе Android может удерживать интерфейс даже после
закрытия дескрипторов. Адаптер `method_monitor.go` согласует методы
`MyInterface` и `MyInterfaces` в зависимостях этой версии. Старый AAR
нужно пересобрать, иначе исправление не попадёт в APK.

Готовый пакет — `android/dist/Method-android-debug.apk`. По умолчанию в APK
попадает arm64-v8a. Для всех архитектур задайте `METHOD_GOMOBILE_TARGET=android` при сборке libbox, а при упаковке, например,
`METHOD_ANDROID_ABIS="arm64-v8a x86_64"`. Для каждой нужны и JNI, и libbox.
Сборка остановится, если какой-то библиотеки нет.

Из корня репозитория запустите проверки правил приложений и выбора маршрута.
Для тестов нужен JAR библиотеки org.json и JDK 17+ в PATH.

```sh
JSON_JAR=/path/to/json.jar ./android/tests/run.sh
```

## Релизная сборка

В каталоге `android` можно подготовить пакет для отдельной подписи командой
`METHOD_UNSIGNED=1 ./build-apk.sh`. Устанавливать его можно только после подписи.
Для собственной подписанной сборки используйте следующие команды.

```sh
./make-release-key.sh                     # один раз: свой ключ подписи
METHOD_RELEASE=1 ./build-apk.sh
```

По умолчанию пароль запрашивает apksigner в терминале. Для официального
выпуска на macOS доступна [подпись через Связку ключей](android/SIGNING.md).
С версии 1.1.0 используется новый сертификат. Установка поверх 1.0.0 невозможна.

Отладочный ключ генерируется на месте и годится только для отладки: сборка,
подписанная им, не встанет поверх выпущенной, и наоборот.

---

# Windows x64

Понадобятся .NET SDK 8, Rust с набором инструментов MSVC, Visual Studio
Build Tools с C++ и Inno Setup 6. В PowerShell из корня репозитория выполните
те же шаги, что и [проверка Windows в GitHub Actions](.github/workflows/windows.yml).

```powershell
cd windows
./Scripts/bootstrap.ps1
../core/Scripts/build-windows.ps1
dotnet test Method.Core.Tests -c Release
./Scripts/build-installer.ps1
```

Скрипт bootstrap сверяет контрольные суммы sing-box и Wintun.
Установщик появится в `windows/Installer/Output`. Подпись Authenticode в эту
сборку не входит.
