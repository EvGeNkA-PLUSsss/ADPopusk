# ADPopusk 2.0

**ADPopusk** — Windows-инструмент для обфускации и защиты собственных .NET-сборок от взлома, патчинга и анализа. Выбираешь `.exe` или `.dll` — получаешь защищённую сборку, обфусцированный runtime, подписанный манифест целостности и набор обманок.

Проект рассчитан на защиту собственного софта от пиратства и реверса. В нём нет обхода антивирусов, anti-VM, полиморфных сигнатур и destructive-ловушек.

![ADPopusk GUI](docs/screenshots/gui.png)

## Что нового в 2.0

- **RSA-манифест целостности**: target и runtime подписываются приватным ключом; runtime проверяет подпись, SHA-256 target, SHA-256 runtime и наличие манифеста.
- **Ключ строк привязан к целостности**: AES-ключ заворачивается через KEK, производный от SHA-256 target. Патч target ломает не только проверку, но и расшифровку строк.
- **Нечитаемые имена по умолчанию**: типы, методы, поля, namespace, entry point и generic-параметры получают имена из невидимых Unicode-символов.
- **Обманки**: decoy-классы `LicenseValidator`, `TrialGuard`, `ActivationService`, `IntegrityProbe`, фейковые методы/ключи/URL, decoy-проверка в module initializer и `Main`, фейковые ресурсы и watermark-копии.
- **Control-flow flattening**: методы без exception handlers и стековых переносов превращаются в switch-диспетчер с перемешанными state id.
- **Усиленный control-flow**: opaque-предикаты на входах и ветвлениях + мёртвые ветки с decoy-строками и арифметикой.
- **Мутация метаданных**: случайный padding в конце файла, случайные namespace, entry point, generic-параметры, decoy-контент.
- **Усиленный anti-debug**: `Debugger.IsAttached`, `IsDebuggerPresent`, `CheckRemoteDebuggerPresent`, `NtQueryInformationProcess` (DebugPort / DebugObjectHandle / DebugFlags), периодическая проверка в декодере строк.
- **Переименование в ADPopusk**: `ADPopusk.exe`, `ADPopusk.Cli.exe`, namespace `ADPopusk.*`, watermark `ADPopusk.BuildInfo.json`.

## Что умеет

| Защита | Что делает |
|---|---|
| Переименование | Типы, методы, поля, свойства, события, параметры, generic-параметры и внутренние namespace получают случайные имена. По умолчанию — public-символы и нечитаемые Unicode-имена; Safe-режим сохраняет public и обычные имена. |
| Шифрование строк | Все `ldstr` заменяются на AES-256-CBC-шифртекст и вызов декодера. Ключ уникален для сборки и завёрнут через хеш target. |
| Control-flow flattening | Методы с пустым стеком на границах блоков переводятся в switch-диспетчер; state id перемешиваются. |
| Opaque predicates | Перед ветвлениями/`ret` и на входах методов вставляются проверки с runtime-значением; мёртвые ветки содержат decoy-строки и арифметику. |
| Anti-tamper | Подписанный RSA манифест `*.adp` + проверка target/runtime/подписи/наличия манифеста. Ошибка → exit code `13`. |
| Привязка ключа | AES-ключ строк нельзя корректно развернуть при изменённом target. |
| Anti-debug | Несколько Win32/NT-проверок + периодическая проверка при расшифровке строк. |
| Чистка метаданных | PDB не копируется, удаляются debug-атрибуты, встроенные PDB-ресурсы, `DebuggableAttribute`. |
| Уникальность сборки | MVID, BuildId, случайные имена, AES-ключ, имя/namespace runtime, opaque-значение, decoy-контент, padding, теги. |
| Watermark | Ресурс `ADPopusk.BuildInfo.json` с BuildId, меткой покупателя и временем сборки. |
| Обманки | 4 decoy-типа, 19+ методов, 4 фейковых ресурса, decoy-проверка в `<Module>..cctor` и `Main`, фейковые watermark-данные. |
| Runtime-модуль | Отдельная сборка, переименованная и скрытая: нечитаемые имена, случайный namespace, случайное имя файла; подписана в манифесте. |
| .NET apphost | Выбран `.exe`-лаунчер → защищается `*.dll`, `.exe` остаётся рабочим, `deps.json` обновляется. |
| Подпись Authenticode | Опционально: PFX + пароль + timestamp. Для apphost подписываются и `.exe`, и управляемая сборка. |

## Быстрый старт

Готовые сборки: **GitHub Releases** (Windows x64, self-contained, .NET ставить не нужно):

- `ADPopusk.exe` — GUI;
- `ADPopusk.Cli.exe` — консольный интерфейс.

> Крупные бинарники не хранятся в git (лимит GitHub — 100 МБ на файл); они прикреплены к релизу. Локально после сборки они лежат в `dist/win-x64/`.

GUI:

1. Запусти `ADPopusk.exe`.
2. Выбери `.exe` или перетащи его в окно.
3. Проверь отчёт и настройки. По умолчанию включён максимальный набор: public-переименование, нечитаемые имена, строки, flattening, anti-tamper, anti-debug, decoys, padding, чистка метаданных, watermark.
4. Укажи папку результата и, при желании, метку покупателя.
5. Нажми «Защитить сборку».
6. Запускай защищённое приложение **вместе с манифестом `*.adp` и runtime** из папки результата.
7. Для проблемных приложений (reflection, плагины, нестандартные сериализаторы) включи «Безопасный режим»: public-имена и обычные идентификаторы сохранятся.

> Первый запуск self-contained single-file сборки может занять несколько секунд: .NET распаковывает содержимое во временный каталог.

## CLI

```powershell
# Анализ
ADPopusk.Cli.exe analyze .\MyApp.exe

# Защита (по умолчанию — максимальный профиль)
ADPopusk.Cli.exe protect .\MyApp.exe -o .\Protected --customer "ACME"

# Безопасный режим для reflection/плагинов
ADPopusk.Cli.exe protect .\MyApp.exe -o .\Protected --safe

# Без обманок и padding
ADPopusk.Cli.exe protect .\MyApp.exe -o .\Protected --no-decoys --no-padding

# Свой каталог для приватного ключа целостности
ADPopusk.Cli.exe protect .\MyApp.exe -o .\Protected --key-dir D:\keys\adpopusk

# Подпись Authenticode
ADPopusk.Cli.exe protect .\MyApp.exe -o .\Protected `
  --pfx .\codesign.pfx --pfx-password "secret" `
  --timestamp http://timestamp.digicert.com

# JSON-отчёт (AES-ключ в JSON не попадает)
ADPopusk.Cli.exe protect .\MyApp.exe -o .\Protected --json
```

Опции `protect`:

| Опция | Назначение |
|---|---|
| `-o, --output <dir>` | Папка результата |
| `--customer <name>` | Метка покупателя для watermark |
| `--safe` | Не переименовывать public-символы и использовать обычные имена |
| `--aggressive` | Совместимость: public и нечитаемые имена включены (это поведение по умолчанию) |
| `--no-decoys` | Не добавлять decoy-классы/ресурсы/проверки |
| `--no-padding` | Не добавлять random padding |
| `--no-rename` | Отключить переименование |
| `--no-strings` | Отключить шифрование строк |
| `--no-cf` | Отключить flattening и opaque predicates |
| `--no-tamper` | Отключить RSA-манифест и привязку ключа |
| `--no-antidebug` | Отключить anti-debug |
| `--no-strip` | Не удалять отладочные метаданные |
| `--no-watermark` | Не добавлять watermark-ресурс |
| `--no-copy` | Не копировать файлы приложения в папку результата |
| `--no-runtime-obfuscation` | Не переименовывать runtime-модуль |
| `--pfx <file>` | PFX-сертификат |
| `--pfx-password <password>` | Пароль PFX |
| `--timestamp <url>` | Сервер timestamp |
| `--key-dir <dir>` | Каталог приватного ключа целостности (по умолчанию `%LOCALAPPDATA%\ADPopusk\keys`) |
| `--seed <int>` | Seed генератора имён/мутаций |
| `--json` | Вывод в JSON |

## Поддерживаемые приложения

- .NET Framework 4.7.2+ (проверено на 4.8).
- .NET 6 / 8 / 9 (проверено на 9.0): framework-dependent и self-contained, опубликованные **папкой**.
- C#, VB.NET, F# — любая IL-сборка, которую читает Mono.Cecil.
- Console, WinForms, WPF (для WPF действует консервативный режим: WPF-типы и их поля не переименовываются).
- `.exe`-apphost .NET или управляемая `.dll` напрямую.

Не поддерживается:

- single-file публикация защищаемого приложения (`.exe` без управляемой `.dll` рядом);
- NativeAOT и нативные C++/Go/Rust exe;
- смешанные C++/CLI сборки (`ILOnly = false`);
- trimmed-сборки (не тестировались).

## Как это работает

1. **Анализ.** Проверяется PE и управляемость. Для `.NET apphost` (`App.exe` + `App.dll` + runtimeconfig/deps) защищается `App.dll`.
2. **Копирование.** Файлы приложения копируются в папку результата, кроме исходной защищаемой сборки, PDB и самой папки результата.
3. **Генерация.** BuildId, AES-256-ключ, RSA-ключ целостности, случайное имя runtime `<App>.Core.<hex>`, seed, opaque-значение, MVID.
4. **Переименование.** Случайные/нечитаемые имена, internal namespace, entry point, generic-параметры. Исключения:
   - строковые литералы (reflection/`nameof`) и сегменты namespace из литералов;
   - сериализуемые типы, `[DataContract]`, JSON-атрибуты и публичные члены JSON-моделей;
   - WPF-типы и их члены;
   - виртуальные/интерфейсные методы, P/Invoke, конструкторы, `InternalsVisibleTo`;
   - цепочки GenericInstanceMethod, custom attribute constructors и сигнатуры.
5. **Runtime.** Служебная сборка переименовывается (включая нечитаемые имена и скрытый namespace), получает уникальное имя. Target ссылается на неё по новым именам.
6. **Шифрование строк.** AES-256-CBC, случайный IV, ключ из build-time ключа.
7. **Flattening.** Подходящие методы переводятся в switch-диспетчер со случайными state id.
8. **Opaque predicates.** Вставка проверок и мёртвых decoy-веток.
9. **Чистка метаданных.**
10. **Decoys.** Типы, методы, ресурсы, фейковые watermark-данные, decoy-check.
11. **Runtime injection.** В `<Module>..cctor` и `Main` добавляются вызовы `Guard.Initialize(publicKeyModulus, publicKeyExponent, antiDebug)` и decoy-проверка. Публичный ключ передаётся из target, поэтому его подмена меняет хеш target.
12. **Watermark.** `ADPopusk.BuildInfo.json`.
13. **Запись, padding, подпись.** Сборка пишется, в конец добавляется случайный padding, затем — Authenticode (если задан).
14. **Целостность.** Считается SHA-256 target после подписи; AES-ключ строк заворачивается через KEK от SHA-256 target; патчится runtime; считается SHA-256 runtime; создаётся и подписывается RSA манифест `target.adp`.
15. **deps.json.** Runtime регистрируется в `*.deps.json`.

## Манифест целостности и ключи

При включённом anti-tamper рядом с защищаемой сборкой создаётся файл `<target>.adp`:

```
ADPOPUSK-MANIFEST-1
<buildId>
<targetFileName>
<targetSha256>
<runtimeFileName>
<runtimeSha256>
<signatureBase64>
```

- Подпись: RSA-2048 PKCS#1 v1.5 + SHA-256 по строкам 1–6.
- Публичный ключ (modulus/exponent) передаётся из target в runtime; приватный ключ хранится в `%LOCALAPPDATA%\ADPopusk\keys\integrity-private.pem` (или в `--key-dir`).
- **Приватный ключ — неотчуждаемая часть продавца.** Не включай его в дистрибутив защищённого приложения; храни отдельно и делай бэкап.
- Runtime проверяет: подпись манифеста, SHA-256 target, SHA-256 runtime, имена файлов, наличие манифеста.
- AES-ключ строк завёрнут AES-CBC с KEK = SHA-256(`ADPOPUSK-KEYWRAP-V1:` + SHA-256 target). При изменении target ключ не разворачивается.
- При изменении target/runtime/манифеста или удалении манифеста приложение завершается с кодом `13`.
- При `--no-tamper` манифест не создаётся, ключ строк лежит в runtime напрямую.

## Выходные файлы

```
Protected/
  SampleApp.exe                 # apphost
  SampleApp.dll                 # защищённая управляемая сборка
  SampleApp.dll.adp             # RSA-манифест целостности
  SampleApp.Core.<hex>.dll      # обфусцированный runtime
  SampleApp.deps.json           # обновлён
  SampleApp.runtimeconfig.json
  ...
```

Для .NET Framework защищается сам `.exe`, `deps.json` не нужен, манифест лежит рядом (`App.exe.adp`).

**Нельзя распространять только `.exe` или только `.dll`:** нужны target, runtime, манифест и deps.json. Копируй папку результата целиком.

## Как проверялось

Автотесты (`dotnet test`, 23 теста, Release):

- анализ apphost и управляемой DLL, отказ для нативного exe;
- полный self-test SampleApp: reflection, generics, generic method, LINQ, method groups, async, try/catch/finally, properties/events, static ctor, interface, JSON, custom attributes, nested types, auxiliary namespace;
- безопасный режим сохраняет public и reflection-имена; агрессивный/нечитаемые имена переименовывают public-типы, и приложение работает;
- namespace, entry point и generic-параметры действительно переименовываются;
- строки не находятся в protected assembly в plaintext (UTF-8/UTF-16);
- RSA-манифест: успешный запуск, изменение target, изменение runtime, изменение подписи манифеста, удаление манифеста → exit `13`;
- `--no-tamper`: изменение watermark не мешает запуску; манифеста нет;
- anti-debug: запуск под нативным отладчиком → exit `13`; с отключённым anti-debug приложение работает под отладчиком;
- decoy-типы/ресурсы присутствуют, padding добавлен, stats заполнены; при отключении decoys/padding артефактов нет;
- flattening/opaque predicates: stats > 0, приложение работает;
- WinForms, WPF, .NET Framework 4.8;
- запуск без runtime-функций (только переименование);
- уникальность двух сборок (BuildId, runtime name, SHA-256, ключ);
- обновление `deps.json`;
- отказ при совпадении папки результата и папки исходника.

Дополнительно вручную проверены:

- self-contained folder publish — защита и запуск;
- GUI end-to-end через UI Automation: выбор файла, защита, результат, запуск защищённого приложения;
- публикация GUI/CLI как self-contained single-file с self-extract и запуск;
- декомпиляция ILSpy: нечитаемые имена, шифрованные строки, decoy-классы, switch-диспетчер;
- подпись Authenticode самоподписанным PFX;
- `ADPOPUSK_TRACE=1` и `ADPOPUSK_SILENT=1`.

## Ограничения и честная модель угроз

- **Абсолютной защиты нет.** Цель — сильно поднять стоимость реверса, сравнения билдов и патчинга.
- **Упаковка (loader) в 2.0 не включена.** Полноценный managed packer для .NET 6–9/WPF требует отдельного загрузчика, адаптации anti-tamper (пустой `Assembly.Location`), ресурсов/BAML и deps — это отдельный рискованный этап. Вместо него усилены обфускация, flattening, decoys, нечитаемые имена и подписанная целостность. Если упаковка нужна — это следующий этап (loader/in-memory или интеграция с VMProtect/Themida для нативных частей).
- **Лицензии/HWID-активация в 2.0 не входят.** Это отдельный модуль; сейчас упор на защиту кода и целостность.
- **Нечитаемые имена** могут ломать reflection, плагины, нестандартную сериализацию, внешние инструменты и отладку. Для таких приложений используй `--safe` / «Безопасный режим».
- **Публичное переименование по умолчанию** может сломать внешние потребители библиотеки. Для библиотек с публичным API используй Safe-режим.
- **Decoys и flattening** — обфускация, а не криптографическая защита: они увеличивают шум и стоимость анализа, но не делают код нечитаемым на 100%.
- **RSA-манифест** защищает от изменения target/runtime/манифеста без приватного ключа. Атакующий, который патчит сам код runtime (снимает проверки), всё ещё может обойти защиту; этому противостоят обфускация runtime и множество проверок.
- **WPF**: WPF-типы и их поля не переименовываются, чтобы не сломать XAML/BAML.
- **Strong-name**: после модификации подпись невалидна; для GAC/partial trust нужна переподпись.
- **Публичный ключ и манифест** не являются секретами; приватный ключ — секрет.
- **Single-file/NativeAOT/trimmed/mixed-mode/native** не поддерживаются.
- **Антивирусы**: сильная обфускация может повышать ложные срабатывания. Подписывай итоговый билд и проверяй на своей инфраструктуре.

## Сборка из исходников

Требования: Windows, .NET 9 SDK, Windows PowerShell 5.1+ (или PowerShell 7). Для сборки из исходников нужен доступ к NuGet (Mono.Cecil, xUnit).

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1
```

Скрипт:

1. собирает `ADPopusk.Runtime` и обновляет встроенный ресурс в `ADPopusk.Core/Resources/`;
2. собирает решение в Release;
3. запускает тесты;
4. публикует self-contained single-file GUI и CLI в `dist/win-x64/`.

Без публикации / без тестов:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1 -SkipPublish
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1 -SkipTests
```

Только тесты:

```powershell
dotnet test tests/ADPopusk.Tests/ADPopusk.Tests.csproj -c Release
```

> `ADPopusk.Runtime/Guard.cs` компилируется в отдельную DLL и встраивается в `ADPopusk.Core` как ресурс. После изменения runtime обязательно запусти `scripts/build-runtime.ps1` (или полный `scripts/build.ps1`).

## Структура репозитория

```
src/
  ADPopusk.Runtime/   runtime (Guard, StringCipher), netstandard2.0
  ADPopusk.Core/      анализ, переименование, строки, flattening, decoys, integrity, подпись
  ADPopusk.Cli/       консольный интерфейс
  ADPopusk.Gui/       WPF-интерфейс
tests/
  ADPopusk.Tests/     xUnit-тесты
samples/
  SampleApp/          консольный stress-test
  SampleWinForms/     WinForms self-test
  SampleWpf/          WPF self-test
  SampleNetFramework/ .NET Framework 4.8 self-test
tools/
  DebugProbe/         нативный debugger-лаунчер для проверки anti-debug
scripts/
  build-runtime.ps1   пересборка runtime и обновление ресурса
  build.ps1           полная сборка + тесты + публикация
docs/screenshots/
dist/win-x64/         опубликованные GUI/CLI
```

## Диагностика

- **Защищённое приложение не стартует, `FileNotFoundException` на `<App>.Core.<hex>`** — runtime не попал в `deps.json` или файл не лежит рядом. Копируй папку результата целиком, не только `.dll`.
- **`Integrity manifest is missing/invalid` / exit code 13** — отсутствует или повреждён `*.adp`, изменён target/runtime, либо манифест подписан другим ключом. Не редактируй файлы после защиты; при пересборке манифест создаётся заново.
- **Приложение сломалось после защиты** — включи Safe-режим (`--safe` / галочка «Безопасный режим»), проверь reflection по строкам, которых нет в коде. Публикуй .NET-приложение папкой, а не single-file.
- **`BadImageFormatException` / «не является управляемой сборкой»** — native exe, single-file или смешанная C++/CLI сборка.
- **Anti-debug срабатывает при отладке** — ожидаемо; отключи anti-debug для отладочной сборки.
- **Нужно понять причину отказа guard** — запусти с `ADPOPUSK_TRACE=1`; `ADPOPUSK_SILENT=1` отключает message box.
- **`signtool.exe` не найден** — установи Windows SDK или убери PFX.

## Правовое использование

Инструмент предназначен для защиты приложений, права на которые принадлежат тебе или заказчику. Не используй его для сокрытия malware, обхода антивирусов или нарушения лицензий третьих лиц.
