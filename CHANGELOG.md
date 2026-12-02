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

## [0.2.0] - 2026-11-30

- C# WPF migration baseline; Material Design, SkiaSharp, localization, themes, settings, AI stubs, update check.

## Python versions

- v0.1.1–v0.1.6 — previous Python implementation (v0.1.6 removed from GitHub).
