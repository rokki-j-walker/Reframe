# Release checklist

1. Обновить версию в `WallLift.csproj` и `installer/WallLift.iss`.
2. Обновить `CHANGELOG.md` и `docs/*` при необходимости.
3. `dotnet build WallLift.csproj -c Release` — 0 warnings/errors.
4. `dotnet test WallLift.Tests\WallLift.Tests.csproj -c Release`.
5. Прогнать AI/форматы/EXIF вручную или harness.
6. `dotnet publish WallLift.csproj -c Release -p:PublishProfile=win-x64`.
7. `scripts\build-installer.ps1` — проверить `installer\Output`.
8. Проверить установку/удаление/запуск на чистой машине.
9. Code signing + SHA256; добавить SHA256 в release notes.
10. Создать GitHub release и прикрепить installer — **только по явной команде пользователя**.
11. Проверить обновление из предыдущей версии.
12. Обновить Obsidian-базу.

## Не делать без команды

- `git push`;
- создание тегов;
- публикация релизов;
- изменение настроек репозитория.
