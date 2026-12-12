# Руководство разработчика

## Стек

- .NET 8 WPF;
- MaterialDesignThemes 5.4.0;
- SkiaSharp 4.154.0;
- WPF/WIC для TIFF/BMP;
- System.Management (GPU names);
- xUnit для тестов.

## Сборка и запуск

```powershell
dotnet build WallLift.csproj
dotnet test WallLift.Tests\WallLift.Tests.csproj
.\bin\Debug\net8.0-windows\Reframe.exe
```

Не используйте `dotnet run` для обычного запуска: появляется консольный хост `dotnet`.

Зависимости пинятся lock-файлом `packages.lock.json` (для `WallLift.csproj`
и для `WallLift.Tests/WallLift.Tests.csproj`, включается свойством
`RestorePackagesWithLockFile=true`): локальный `dotnet restore` при
изменении зависимостей обновляет файл — закоммитьте его вместе с csproj.
В CI restore проверяется в locked-режиме (`dotnet restore --locked-mode`),
поэтому расхождение падает, а не молча обновляется. Сборка Release
обрабатывает предупреждения как ошибки (`TreatWarningsAsErrors` только для
Release-конфигурации) — новый warning валит CI, в Debug остаётся
предупреждением.

## Структура

- `MainWindow` — настройки, адаптивная компоновка, встроенная панель ИИ.
- `ProgressWindow` — прогресс, списки, пауза/отмена, компактный режим.
- `AiSettingsWindow` — обёртка `AiSettingsPanel` для маленького окна.
- `UpdateWindow` — загрузка и проверка SHA256, запуск установщика.
- `DesignWindow` — тема.
- `Views/AiSettingsPanel` — общая панель ИИ.
- `Views/MessageDialogWindow` + `AppDialog` — единые диалоги.
- `Services/ImageProcessor` — обработка; `SettingsStorage` — JSON; `LocalizationService` — локализация; `ThemeManager` — темы; `UpdateChecker` — обновления; `AiAssetsService` — ассеты; `WindowChromeHelper` — chrome/DPI/флаги.
- `Controls/AppComboBox` — ComboBox, открывающийся по клику на всю область.

## Потоки

- Обычная обработка: `Parallel.ForEachAsync` с `MaxDegreeOfParallelism = max_workers`.
- AI: то же, если `max_workers > 1`; иначе последовательно.
- Пауза — `ManualResetEventSlim`; отмена — `CancellationToken`; AI-процесс убивается деревом.

## Настройки

`SettingsStorage.LoadSettings()` → `AppSettings`; `SaveSettings(settings, saveProcessing)` делает merge в существующий JSON, атомарную запись и backup. Неизвестные ключи сохраняются.

## Локализация

`LocalizationService.Load(code)` + `LocExtension` (`{loc:Loc key}`) в XAML. Ключи en/ru должны совпадать; тест `LocalizationTests` проверяет parity и плейсхолдеры.

## Темы

`ThemeManager.Apply(mode)` выбирает Light/Dark/System, применяет `PaletteHelper` и палитру `Themes/*.xaml`. Тема применяется в `App.OnStartup` до окна.

## Обновления

`UpdateChecker` читает GitHub latest, сравнивает версии (SemVer-подобно: core — численно, prerelease — dot-идентификаторы; **числовой хвост** `beta10` > `beta2` — осознанное отклонение от SemVer §11, см. UPD-03), скачивает потоком. `UpdateWindow` проверяет SHA256 (обязателен: digest релиза → `SHA256SUMS.txt` → release notes); код-подпись не используется — хэш есть единственная проверка целостности.

## Тесты

- Unit: `WallLift.Tests` (`dotnet test WallLift.Tests\WallLift.Tests.csproj`).
- EXIF/форматы/масштаб/TIFF/AI — конкретные тестовые классы (отдельного
  «harness»-скрипта в репозитории нет): `ExifOrientationTests`,
  `FormatAndScaleTests`, `ImageProcessorIntegrationTests`. Точечно:

  ```powershell
  dotnet test WallLift.Tests\WallLift.Tests.csproj --filter "FullyQualifiedName~ExifOrientationTests|FullyQualifiedName~FormatAndScaleTests|FullyQualifiedName~ImageProcessorIntegrationTests"
  ```

- UI smoke: `tests/ui-smoke.ps1`; UI matrix (en/ru × Light/Dark): `tests/ui-matrix.ps1`; cold start с аргументами командной строки: `tests/coldstart-args.ps1`.

## Релиз

См. `docs/release-checklist.md`. Push/релиз — только по явной команде пользователя.
