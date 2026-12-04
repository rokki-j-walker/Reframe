# Changelog

All notable changes to WallLift are documented here.

## [0.3.0] - 2026-12-01

### Added
- Unit-тесты (`WallLift.Tests`), CI workflow, publish-профили, Inno Setup installer.
- Single-instance activation with command-line path forwarding.
- First-launch language selection.
- SHA256/Authenticode verification for downloaded updates.
- Pinned SHA256 manifest for every AI asset with fail-closed verification (`SEC-01`).
- Update installs require a pinned SHA256 and a signature from the expected publisher; unsigned/foreign installers are refused (`SEC-02`).
- CI job that builds the installer, signs it (when a certificate secret is configured), verifies the signature and publishes `SHA256SUMS.txt` (`BLD-11`).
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
- Sprint 10 (audit 2026-12-04, closed 2026-12-05, commits `3621d1f…5bbdb9b`):
  - AI/StyleAnalyzer timeout is now an error, not a user cancel: a hung upscaler falls back to a standard resize instead of silently losing the file (`AI-04`); a failed save never deletes a pre-existing destination file (`FUN-22`); the output path can never equal the source (`FUN-25`).
  - Target-size pixel budget: absurd `min_width` or "long" images fail with a localized `too_large` before any allocation (`FUN-23`); the input MaxPixels guard fails closed (`REL-19`).
  - Start is re-entrancy-proof — a double click / second Ctrl+Enter can no longer open two progress windows (`FUN-24`); a failed settings write at start shows the localized save warning (`REG-07`).
  - Single-instance: the pipe delivers *all* arguments (`REL-20`), the listener starts before the first-launch dialog with pending args applied after `Loaded` (`REL-28`, `FUN-28`), a failed activation is a warning plus an "already running" notice instead of a silent exit.
  - Settings: `save_settings=false` survives restarts (`REG-04`); a corrupt `settings.json` recovers from `.bak` and never clobbers it with corrupt content (`REG-05`); `schema_version` only moves forward (`REG-08`).
  - High contrast rolls back when the OS leaves HC and is handled in every appearance mode (`VIS-21`).
  - Corrupt AI archives are repaired by Download with separate counters (`SEC-09`); zip CRC is really validated (`SEC-11`); SHA256SUMS matches only the exact installer name (`SEC-12`).
  - Downloads: 120 s idle timeout on response bodies plus 3-attempt retry with backoff (`REL-21`, `REL-27`).
  - Error summaries stay one short line — cmd/stdout/stderr dumps moved to tooltip/report details (`LOC-06`); no raw English in FNF/DNFE summaries (`LOC-08`); a per-file style-analysis failure no longer disables analysis for the whole batch and is surfaced as a warning (`AI-06`).
  - Cancel interrupts long copies/encodes (`REL-22`); no `%TEMP%` orphan after a cancelled cooldown (`REL-23`); progress events are raised outside the stats lock (`PERF-09`).
  - EXIF orientation honoured by the WPF fallback decoder (`FUN-26`); TIFF keeps straight (unpremultiplied) alpha (`FUN-27`).
  - The compact progress window reaches the same end state when the processor throws (`VIS-22`); the warnings header no longer grows past the 2000-row cap (`VIS-23`); compact mode is keyboard-reachable (`VIS-24`); the pause hint shows text (`VIS-25`).
  - Release scripts fail on non-zero exit codes and refuse non-Release configurations (`BLD-15`, `BLD-16`); CI restore uses the win-x64 publish profile (`BLD-13`) and triggers on `master` (`BLD-14`); the installer version follows the csproj (`BLD-17`); dead `Themes\*.xaml` copy config removed (`BLD-18`).
  - `ImageProcessor` disposes its CTS/pause event with the progress window (`REL-25`); AI fallback parameters persist under a lock and respect "Save last settings" (`REL-26`, `REG-06`).
  - Localization: unified lock for `Load`/`T`/`IsKnownMessage` (`LOC-07`); 73 dead language keys removed (373 → 302, parity kept) and Russian plural forms wired into the selected-files counter (`LOC-10`).
  - Logs redact the profile path to `%USERPROFILE%`, rotate at 10 MB and signal write failures to a fallback file (`REL-31`).
  - Updates: the installer is re-hashed right before launch (`SEC-10`); `0x80092010` gets its own revocation policy and message (`SEC-13`); an optional signer thumbprint pin is ready for the CI certificate (`SEC-14`).
  - GPU selection keeps the system enumeration order for `-g` with documented Vulkan semantics and self-healing retries (`AI-05`); the WMI query is warmed in the background (`PERF-12`); Download deep-checks run off the UI thread (`PERF-10`); the second instance never blocks its dispatcher on the pipe (`PERF-11`).

## [0.2.0] - 2026-11-30

- C# WPF migration baseline; Material Design, SkiaSharp, localization, themes, settings, AI stubs, update check.

## Python versions

- v0.1.1–v0.1.6 — previous Python implementation (v0.1.6 removed from GitHub).
