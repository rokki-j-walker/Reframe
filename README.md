# Reframe (C# / WPF)

Reframe - приложение для подготовки обоев и пакетной обработки изображений: изменение размера с сохранением пропорций, копирование оригиналов, многопоточная обработка, AI-апскейл Real-ESRGAN (встроенный, ONNX/DirectML), локализация en/ru, темы Light/Dark.

## Требования

- Windows 10/11 (x64; для ARM64-устройств есть publish-профиль `win-arm64`);
- .NET 8 SDK для сборки;
- для AI-режима — ONNX-модели Real-ESRGAN и (опционально) CLIP: скачиваются из встроенных настроек ИИ; сам апскейлер и анализатор стиля встроены в приложение.

## Сборка

```powershell
dotnet build WallLift.csproj
```

## Запуск

На чистом клоне сначала выполните сборку — без неё исполняемого файла ещё нет:

```powershell
dotnet build WallLift.csproj
.\bin\Debug\net8.0-windows\Reframe.exe
```

`Reframe.lnk` в репозитории **не хранится**: `*.lnk` входит в `.gitignore`,
поэтому после клона ярлыка здесь нет и команда с ним падает с «Cannot find
path». Запускайте `.exe` (можно создать собственный ярлык на этот `.exe` — он
останется локальным и в индекс не попадёт).

`dotnet run` запускает консольный хост `dotnet`, поэтому при таком запуске может появляться окно консоли. Для обычного запуска используйте `.exe` или свой ярлык.

## Тесты

```powershell
dotnet test WallLift.Tests\WallLift.Tests.csproj
```

## Публикация и установщик

```powershell
dotnet publish WallLift.csproj -c Release -p:PublishProfile=win-x64
# для ARM64-устройств:
dotnet publish WallLift.csproj -c Release -p:PublishProfile=win-arm64
.\scripts\build-installer.ps1
```

Профайлы publish: `win-x64` и `win-arm64` — self-contained (.NET внутри),
`win-x64-no-dotnet` — framework-dependent (без .NET). Собираются **два**
x64-установщика (версия берётся из `WallLift.csproj` и передаётся в Inno
Setup как `/DMyAppVersion`):

- `installer\Output\Reframe-<version>-setup-windows-x64.exe` —
  self-contained, **именно его скачивает автообновлятор** (единственный
  ассет с суффиксом `setup-windows-x64.exe`);
- `installer\Output\Reframe-<version>-without-dotnet-setup-x64.exe` —
  лёгкий (~21 МБ) для машин, где .NET 8 Desktop Runtime уже установлен.

## Структура

- `MainWindow.xaml/.cs` — главное окно и встроенная панель ИИ;
- `ProgressWindow.xaml/.cs` — прогресс и компактный режим;
- `AiSettingsWindow.xaml/.cs` — диалог ИИ для маленького окна;
- `Views/` — `AiSettingsPanel`, `MessageDialogWindow`, `AppDialog`;
- `Controls/` — `AppComboBox`;
- `Services/` — обработка, настройки, локализация, обновления, AI-ассеты, встроенный апскейлер (ONNX), темы, GPU, single instance;
- `Models/` — модели;
- `Styles/`, `Themes/` — стили и палитры;
- `lang/` — `en.json`, `ru.json`;
- `WallLift.Tests/` — unit-тесты;
- `installer/`, `scripts/`, `docs/` — установщик, сборка, документация.

## Важно

- Репозиторий и релизы на GitHub не обновляются автоматически. Push/релиз — только по явной команде.
- Настройки: `%APPDATA%\Reframe\settings.json`, логи: `%APPDATA%\Reframe\logs`.
