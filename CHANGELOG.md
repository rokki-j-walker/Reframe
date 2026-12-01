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
- Documentation: user/developer guides, settings schema, AI/accessibility/backup docs.

### Changed
- Settings are typed, bool-safe, merge-saved, atomic, with backup and schema version.
- Full en/ru localization with live bindings; all user-facing messages localized.
- MD3 palette and unified window chrome; DPI manifest; visible title-bar buttons.
- Main window min size 920×580; adaptive layout; fixed windows cannot be resized/maximized by Windows tools.
- AI processing can use multiple workers.
- Update checker reads version from assembly and streams downloads with progress.

### Fixed
- AI on integrated GPU: `vkAllocateMemory` crash; discrete GPU/tile fallback and native error-dialog suppression.
- Closing the main window now saves settings and window placement (`REG-01`).
- English technical strings in Russian Verify/Download/Update dialogs (`LOC-01`).
- Main window min size follows the monitor work area; content scrolls on small/hi-DPI screens (`VIS-13`).
- AI output pixel budget, fallback to standard resize instead of losing the file, persisted fallback parameters (`REL-11`).
- Zero-byte output placeholders after a crash; stale placeholders cleaned on start (`REL-12`).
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
