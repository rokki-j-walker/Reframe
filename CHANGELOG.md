# Changelog

All notable changes to WallLift are documented here.

> Теги `v<version>` ставятся **только при фактическом релизе** (создание
> тегов — по явной команде, см. `docs/release-checklist.md`). Релиз
> **`v0.1.6`** выпущен 2026-12-08 — всё, что вошло в него, лежит в секции
> `[0.1.6]`; изменения после него будут копиться в `[Unreleased]`.
> Опубликован он изначально как `v0.1.5a` и переименован в тот же день:
> буквенный хвост `a` оказался лишним, а его разбор всё равно пришлось
> починить (см. `UpdateCheckerTests`) — поэтому он упоминается ниже.

## [Unreleased]

### Без код-подписи: только SHA256 (решение 2026-12-12)

- У проекта **нет сертификатов подписи и не будет** — обновление
  принимается исключительно по совпадению SHA256 (цепочка: digest релиза →
  `SHA256SUMS.txt` → release notes, `UPD-04`).
- Из кода удалены: `AuthenticodeService`, пин `ExpectedPublisherThumbprint`
  и `IsTrustedPublisher` (SEC-02/03/05/13/14/17), проверка подписи в
  `UpdateWindow`; `UpdateChecker.ValidateInstaller` теперь сверяет только
  хэш. Удалены подписывающие шаги CI (`WALLLIFT_CERT_*`) и их тесты.
- Локализация: −6 ключей (`update.signed_by`, `update.revocation_*`,
  `update.reject.unsigned|publisher|thumbprint`); `docs/release-checklist.md`
  вместо трёх шагов про подпись содержит один — про обязательность
  `SHA256SUMS.txt` у релиза.

### Встроенный апскейлер (Этап 2: ONNX + DirectML)

- **Апскейл выполняется внутри приложения**: внешняя программа
  `realesrgan-ncnn-vulkan.exe`, её архивы, путь к exe, «потоки» `load:proc:save`
  и SEC-16-гейт запуска удалены. Движок — ONNX Runtime: сессия по модели на
  DirectML (устройство = `ai_gpu_id`, номер DXGI-адаптера), при недоступности —
  CPU.
- **Модели**: официальные веса Real-ESRGAN в ONNX (fp32, динамические H×W),
  по одному файлу `<модель>.onnx` в `%APPDATA%\Reframe\ai\models\onnx`;
  скачивание, проверка и ремонт по SHA256 — как у CLIP. Список моделей:
  `realesrgan-x4plus` (фото), `realesrgan-x4plus-anime` (аниме),
  `realesr-animevideov3` (лёгкая). `realesrnet-x4plus` **убран** — официальный
  архив моделей никогда не содержал его файлы (проверено запуском).
- **Тайлинг**: сетка по входу с отступом 10 px (ncnn `prepadding` /
  официальный `tile_pad`), в выход пишется только валидная область, на краях
  изображения — replicate-пад. Золотая сверка с ncnn-эталоном: **≈44 dB**
  (один тайл и мозаика); тест `UpscaleGoldenTests` включается переменной
  `WALLLIFT_UPSCALE_GOLDEN_DIR` (в CI без GPU не выполняется).
- **Масштабы 2/3**: ×4-рендер с даунскейлом. Осознанно лучше старого
  инструмента: у ncnn при `scale=2/3` с x4-моделями postproc резал
  `prepadding*scale` вместо `prepadding*4` — выход был сдвинут на 5 входных
  пикселей, а при тайлах терял половину полос (проверено по исходникам и
  экспериментально).
- **GPU-список** переведён с WMI на DXGI (`EnumAdapters1`): индекс в
  `ai_gpu_id` теперь ровно `device_id` DirectML (WARP пропускается), VRAM не
  обрезается на 4 ГБ. Настройки `ai_exe_path` и `ai_thread_config` больше не
  читаются и не сохраняются.
- **Панель ИИ**: убраны поле пути к exe и «потоки»; статус компонентов
  показывает наличие ONNX-моделей. Локализация: −27 мёртвых ключей
  (en/ru, паритет сохранён), `docs/ai-setup.md` и `docs/user-guide.md`
  переписаны.
- **Тесты**: удалены предметные области exe-эпохи (`AiLaunchGateTests`,
  `AiProcessRegressionTests`, custom-path verify), добавлены
  `RealEsrganUpscalerTests` (тайлинг) и `UpscaleGoldenTests` (золото против
  ncnn).

## [0.1.6] - 2026-12-08

Первая публикация C#/.NET 8-версии WallLift в этом репозитории: линия
`v0.1.x` здесь была Python-реализацией, а `0.3.0` (см. ниже) оставался
внутренней вехой, которую не пушини. Номер `0.1.6` продолжает линию
`v0.1.5`; версия изначально готовилась как `0.1.5a` (ядро `0.1.5` +
prerelease `a` — хвост `a` раньше не разбирался и версия читалась как
`0.1.0`, см. `UpdateCheckerTests`), но от буквенного суффикса решено
отказаться: `<Version>` = `<InformationalVersion>` = `0.1.6`.

### Переименование в Reframe (2026-12-08, решение по функционалу)

- **Продукт называется Reframe** (название выбрано от функции —
  «перекадрировать картинку под экран»): репозиторий `WallLift` →
  **`Reframe`** (GitHub даёт редирект), exe, заголовки окон, меню «Пуск»,
  установщик (`Reframe-0.1.6-setup-windows-x64.exe`), папка установки
  **`C:\Program Files\Reframe`**, мьютекс/pipe, `ApiUrl` апдейтера,
  папка результатов по умолчанию `Reframe_result`, контракт подписи
  `CN=Reframe`/`O=Reframe` (в т.ч. в CI и `docs/release-checklist.md`).
- **Сохранено намеренно:** профиль `%APPDATA%\WallLift` (общий каталог
  данных старой и новой версии — настройки и AI-файлы переносятся сами),
  лог-паттерн `walllift-*.log`, имена файлов `WallLift.csproj`/`.sln`/
  `.iss`, пространства имён `WallLift.*`, секреты CI `WALLLIFT_CERT_*`.
- **Иконка:** `Assets/walllift.ico` → **`Assets/reframe.ico`**
  (генерируется скриптом `scripts/make_icon.py`, 7 фреймов 16–256;
  PIL/Pillow, без внешних ассетов); подключена в csproj, 7 окнах и
  инсталляторе.
- **Инсталлятор переписан под обновление:** ставит в Program Files
  (admin, UAC) и **сначала удаляет предыдущее** — останавливает процесс
  `WallLift.exe`, находит все прошлые установки (HKLM/HKCU, любая
  разрядность, AppId `8D6D72C4…` и др. по DisplayName), удаляет файлы,
  ярлыки «Пуск»/рабочего стола и ключи удаления, и только потом копирует
  новое (`PrepareToInstall` в `installer/WallLift.iss`); `%APPDATA%`
  не трогает. Раньше разные AppId давали **две копии приложения**.
- **Гейты после переименования:** сборка Debug+Release 0/0, тесты
  **474/474**, lang 322/322, `js-yaml` 0, e2e `coldstart-args.ps1` —
  ALL CHECKS PASSED (уже на `Reframe.exe`), установщик собран.

### Sprint 11 (audit 2026-12-07, closed 2026-12-08; commits `dfd31fa`…`1c7d7f7`)

- Command-line arguments are applied on a cold start too, not only through
  the single-instance pipe: `WallLift.exe <path>` used to be silently
  ignored by the first instance; buffering appends instead of overwriting
  and parsing lives in `MainWindow.ResolveExternalArguments`
  (`FUN-29`, `ExternalArgumentTests`, `tests/coldstart-args.ps1`).
- The whole test run redirects `%APPDATA%` to a temp sandbox
  (`TestProfileSandbox`), so tests never write the real profile or its logs
  (`TST-08`, `ProfileIsolationTests`).
- The low-disk dialog renders one unit per value — no more
  «5120 MB MB» (`LOC-11`).
- Release notes are shown in full (no 1200-character cut, no 120 px
  `MaxHeight`), and the fixed-size Design/Update/FirstLaunch dialogs clamp
  themselves to the work area (`VIS-28`, `VIS-29`).
- The CI workflow parses again: a `//` line was not YAML, so GitHub rejected
  the whole file and **no job had ever run** — the CI/signing/SHA256SUMS
  claims in `[0.3.0]` stayed conditional until this fix; the publish step
  also keeps the win-x64 RID (`BLD-19`, `BLD-20`, `WorkflowSyntaxTests`,
  new `Validate workflow` step).
- An unreadable `settings.json` is never used as an empty merge base: the
  save recovers from `.bak`, or is skipped with an ERROR log while the file
  stays byte-identical (`REG-09`, `SettingsReadFailureTests`).
- The installer is re-validated a second time **after** the confirmation
  dialog, immediately before launch — the previous check ran before the
  modal dialog and left a TOCTOU window (`SEC-15`, `UpdateLaunchValidationTests`).
- `docs/backup-restore.md` rewritten to match what `LoadObject` actually
  does (`.corrupt-*` only for JSON errors, `.bak` recovery, a reset needs
  both files) (`DOC-12`, `BackupRestoreDocTests`).
- Sprint 11 P3 batch: sizes render through the language packs (`LOC-12`);
  `LanguageChanged` now reaches the AI settings panel (`LOC-13`, `DEAD-02`);
  accessible names for all five progress bars (`A11Y-01`); initial focus
  lands in the content and shortcut hints are announced (`A11Y-02`); Start
  is disabled while the inline AI panel is busy (`REG-11`); progress items
  expose the full path as a tooltip (`VIS-30`); the crash path reports
  `processing.failed` instead of a bogus error count (`VIS-31`); adaptive
  height is not raised back above the work area (`VIS-32`); dead `x:Name`
  declarations removed with a test (`DEAD-01`). Tests:
  `AccessibilityAndProgressTests`, `LocalizationHardeningTests`; lang packs
  302 → 311 keys with parity.
- Documentation (DOC-13…DOC-16): README launch instructions now work
  verbatim on a clean clone (`WallLift.lnk` is gitignored, `dotnet build`
  comes first, `win-arm64` profile mentioned); the release checklist and
  developer guide reference only files/tests that exist (`ExifOrientationTests`,
  `FormatAndScaleTests`, `ImageProcessorIntegrationTests` instead of the
  non-existent harness); this changelog gained `[Unreleased]` with sprint 10
  under its real dates plus `REG-03`/`REL-30`; `output_base_dir`, the
  `processing-warnings-*.txt` report and the «already running» notice are
  documented; `scripts/build-installer.ps1` passes `/DMyAppVersion` from the
  csproj instead of the literal in `installer/WallLift.iss`.

### Sprint 10 (audit 2026-12-04, closed 2026-12-05; commits from `3621d1f`)

- AI/StyleAnalyzer timeout is now an error, not a user cancel: a hung upscaler falls back to a standard resize instead of silently losing the file (`AI-04`); a failed save never deletes a pre-existing destination file (`FUN-22`); the output path can never equal the source (`FUN-25`).
- Target-size pixel budget: absurd `min_width` or "long" images fail with a localized `too_large` before any allocation (`FUN-23`); the input MaxPixels guard fails closed (`REL-19`).
- Start is re-entrancy-proof — a double click / second Ctrl+Enter can no longer open two progress windows (`FUN-24`); a failed settings write at start shows the localized save warning (`REG-07`).
- Single-instance: the pipe delivers *all* arguments (`REL-20`), the listener starts before the first-launch dialog with pending args applied after `Loaded` (`REL-28`, `FUN-28`), a failed activation is a warning plus an "already running" notice instead of a silent exit.
- A crash before the main window exists finishes the process with `Shutdown(1)` instead of leaving an invisible window-less process behind (`REL-30`).
- Settings: `save_settings=false` survives restarts (`REG-04`); a corrupt `settings.json` recovers from `.bak` and never clobbers it with corrupt content (`REG-05`); `schema_version` only moves forward (`REG-08`).
- High contrast rolls back when the OS leaves HC and is handled in every appearance mode (`VIS-21`).
- Corrupt AI archives are repaired by Download with separate counters (`SEC-09`); zip CRC is really validated (`SEC-11`); SHA256SUMS matches only the exact installer name (`SEC-12`).
- Downloads: 120 s idle timeout on response bodies plus 3-attempt retry with backoff (`REL-21`, `REL-27`).
- Error summaries stay one short line — cmd/stdout/stderr dumps moved to tooltip/report details (`LOC-06`); no raw English in FNF/DNFE summaries (`LOC-08`); a per-file style-analysis failure no longer disables analysis for the whole batch and is surfaced as a warning (`AI-06`).
- Cancel interrupts long copies/encodes (`REL-22`); no `%TEMP%` orphan after a cancelled cooldown (`REL-23`); progress events are raised outside the stats lock (`PERF-09`).
- EXIF orientation honoured by the WPF fallback decoder (`FUN-26`); TIFF keeps straight (unpremultiplied) alpha (`FUN-27`).
- The compact progress window reaches the same end state when the processor throws (`VIS-22`); the warnings header no longer grows past the 2000-row cap (`VIS-23`); compact mode is keyboard-reachable (`VIS-24`); the pause hint shows text (`VIS-25`).
- Release scripts fail on non-zero exit codes and refuse non-Release configurations (`BLD-15`, `BLD-16`); CI restore uses the win-x64 publish profile (`BLD-13`) and triggers on `master` (`BLD-14`); the installer version follows the csproj (`BLD-17` — CI only until DOC-16 wired the same `/DMyAppVersion` into `scripts/build-installer.ps1`); dead `Themes\*.xaml` copy config removed (`BLD-18`).
- `ImageProcessor` disposes its CTS/pause event with the progress window (`REL-25`); AI fallback parameters persist under a lock and respect "Save last settings" (`REL-26`, `REG-06`).
- Localization: unified lock for `Load`/`T`/`IsKnownMessage` (`LOC-07`); 73 dead language keys removed (373 → 302, parity kept) and Russian plural forms wired into the selected-files counter (`LOC-10`).
- Logs redact the profile path to `%USERPROFILE%`, rotate at 10 MB and signal write failures to a fallback file (`REL-31`).
- Updates: the installer is re-hashed after download and before the confirmation dialog (`SEC-10`) — the launch-side re-check was still missing here and was added later as `SEC-15` (см. спринт 11); `0x80092010` gets its own revocation policy and message (`SEC-13`); an optional signer thumbprint pin is ready for the CI certificate (`SEC-14`).
- GPU selection keeps the system enumeration order for `-g` with documented Vulkan semantics and self-healing retries (`AI-05`); the WMI query is warmed in the background (`PERF-12`); Download deep-checks run off the UI thread (`PERF-10`); the second instance never blocks its dispatcher on the pipe (`PERF-11`).

## [0.3.0] - 2026-12-01

### Added
- Unit-тесты (`WallLift.Tests`), CI workflow, publish-профили (`win-x64`, `win-arm64`), Inno Setup installer.
- Single-instance activation with command-line path forwarding.
- First-launch language selection.
- SHA256/Authenticode verification for downloaded updates.
- Pinned SHA256 manifest for every AI asset with fail-closed verification (`SEC-01`).
- Update installs require a pinned SHA256 and a signature from the expected publisher; unsigned/foreign installers are refused (`SEC-02`).
- CI job that builds the installer, verifies the signature and publishes `SHA256SUMS.txt` (`BLD-11`). **Условно:** подпись выполняется только при настроенных секретах `WALLLIFT_CERT_BASE64`/`WALLLIFT_CERT_PASSWORD` (без них установщик остаётся неподписанным), а workflow, как закоммиченный, был невалидным YAML (`//`, `BLD-19`) и не запускался вовсе до исправления в спринте 11 — см. `[Unreleased]` (`BLD-19`/`BLD-20`).
- Compact progress mode (half width, pause, expand, open result/close); fixed-size and 10 px lower in compact mode.
- Custom app-styled dialogs; fixed-size native flags.
- AI settings embedded in the main window when there is enough room.
- GPU names, units and tooltips in AI settings.
- EXIF orientation, real TIFF/BMP encoders, atomic output, collision protection.
- AI asset download/verify (Real-ESRGAN, CLIP, style analyzer).
- Preflight validates the actually selected AI model and scale (`AI-01`); AI-panel status follows the selection.
- Windows fit any monitor: `WindowPlacement.FitToWorkArea` for AI Settings/Progress, scrollable dialog bodies (`VIS-16`), window-DPI work-area conversion and re-clamp on monitor change (`VIS-17`).
- Background, cancellable deep Verify with progress and cancel (`PERF-06`).
- Installer shutdown flow: `AppMutex`/`CloseApplications` in Inno Setup and app exit after the installer starts (`UPD-01`); CI pins Inno Setup 6.7.1 (`BLD-12`).
- Automated P0 UI matrix `tests/ui-matrix.ps1`: first-launch/Main/Design/AI/Update/Progress across en/ru x Light/Dark with automatic work-area, control and accessible-name checks plus baseline screenshot comparison (`BLD-06`); extended to assert the requested monitor and DPI scale (`-ExpectedScale`, fail on the primary screen), warning dialogs in both languages and an error-list run (`TST-03`).
- Authenticode chain revocation (`WTD_REVOKE_WHOLECHAIN`); unreachable CRL is an explicit warning, a revoked certificate is refused (`SEC-05`).
- Repair flow: Download deep-checks and replaces corrupt size-valid CLIP/exe/model assets and reports how many were fixed (`SEC-06`, `SEC-07`); the style analyzer is only inspected inside the style-analysis scope, so an upscale-only download never deletes it and a style-only repair no longer triggers the runtime re-download (`SEC-08`).
- Documentation: user/developer guides, settings schema, AI/accessibility/backup docs.

### Changed
- Settings are typed, bool-safe, merge-saved, atomic, with backup and schema version.
- Schema 2 → 3: Python-era keys (`theme_mode`, `theme_id`, `color_theme`, `size_preset`) are archived once into `settings.json.legacy.json` and never rewritten; unknown keys are preserved by merge-save (`REG-03`, committed 2026-12-01).
- Full en/ru localization with live bindings; all user-facing messages localized.
- Error summaries are localized (`ErrorLocalizer.Summary`); `LocalizedMessageException` marks WallLift's own texts, raw detail stays in tooltip/log/details (`LOC-02`…`LOC-04`). `Describe` shows the marker's concrete reason too, so a failed start reports the real cause instead of a generic message (`LOC-05`).
- Custom AI builds are never compared against the pinned default hashes; only the selected model is required (`AI-03`).
- Prerelease comparison follows SemVer §11 except for the numeric-tail rule: `beta10` > `beta2` (human-friendly counter order — deliberate, documented deviation, `UPD-02`/`UPD-03`).
- Free-space preflight estimates the output (×scale² for AI) and probes the `%TEMP%` drive separately (`REL-17`); an overflowing requirement saturates instead of wrapping negative and passing the check (`REL-18`).
- Progress lists scroll every 25th/5th insert instead of on every item (`PERF-08`); warnings use their own list and a neutral report name (`VIS-18`, `VIS-20`).
- MD3 palette and unified window chrome; DPI manifest; visible title-bar buttons.
- Main window min size 920×580; adaptive layout; fixed windows cannot be resized/maximized by Windows tools.
- AI processing can use multiple workers.
- Update checker reads version from assembly and streams downloads with progress.

### Fixed
- AI on integrated GPU: `vkAllocateMemory` crash; discrete GPU/tile fallback and native error-dialog suppression.
- AI fallback used a released source after a failed output decode (`REL-16`); the input is re-read instead.
- Closing the main window now saves settings and window placement (`REG-01`).
- Missing accessible names: the "open settings folder" button and several title-bar/dialog buttons now expose AutomationId/accessible names (`BLD-06`, REL-07 class).
- English technical strings in Russian Verify/Download/Update dialogs (`LOC-01`).
- Main window min size follows the monitor work area; content scrolls on small/hi-DPI screens (`VIS-13`).
- AI output pixel budget, fallback to standard resize instead of losing the file, persisted fallback parameters (`REL-11`).
- Zero-byte output placeholders after a crash; stale placeholders cleaned on start (`REL-12`).
- Unreadable AI output header is rejected instead of being decoded blindly (`REL-13`); the main window is shown again when the progress window fails to open (`REL-14`).
- Single-instance listener no longer blocks on a client that never sends data (`REL-15`).
- Bool settings always false; lost theme/window state/unknown keys.
- Dark theme contrast and black-on-dark tooltips.
- Language selection only changing `Title`.
- Clipped text/comboboxes; Quality showing “10” instead of “100”.
- Window off-screen on secondary DPI; maximized window covering taskbar.
- AI process deadlock/cancel; EXIF/TIFF output; partial files.
- Progress lists/current file/errors; close/cancel behavior.
- Console window when launching the GUI app (use `.exe`/shortcut; `dotnet run` remains a console host).

## [0.2.0] - 2026-11-30

- C# WPF migration baseline; Material Design, SkiaSharp, localization, themes, settings, AI stubs, update check.

## Python versions

- v0.1.1–v0.1.6 — previous Python implementation (v0.1.6 removed from GitHub).
