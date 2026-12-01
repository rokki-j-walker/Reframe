# Release checklist

1. Обновить версию в `WallLift.csproj` и `installer/WallLift.iss`.
2. Обновить `CHANGELOG.md` и `docs/*` при необходимости.
3. `dotnet build WallLift.csproj -c Release` — 0 warnings/errors.
4. `dotnet test WallLift.Tests\WallLift.Tests.csproj -c Release`.
5. Прогнать AI/форматы/EXIF вручную или harness.
6. `dotnet publish WallLift.csproj -c Release -p:PublishProfile=win-x64`.
7. `scripts\build-installer.ps1` — проверить `installer\Output`.
8. Проверить установку/удаление/запуск на чистой машине.
9. **Подпись обязательна.** CI-job `installer` подписывает установщик (секреты
   `WALLLIFT_CERT_BASE64`, `WALLLIFT_CERT_PASSWORD`) и выпускает `SHA256SUMS.txt`.
   Приложение **отклоняет** обновление без SHA256 и без подписи WallLift (`SEC-02`),
   поэтому неподписанный установщик пригоден только для локальной установки.
10. Убедиться, что в GitHub release рядом с installer лежит `SHA256SUMS.txt`
    (или у ассета есть digest) — иначе клиент откажется обновляться.
11. Создать GitHub release и прикрепить installer — **только по явной команде пользователя**.
12. Проверить обновление из предыдущей версии.
13. Обновить Obsidian-базу.

## Не делать без команды

- `git push`;
- создание тегов;
- публикация релизов;
- изменение настроек репозитория.
