# Release checklist

1. Обновить версию в `WallLift.csproj` (источник истины). Литерал в
   `installer/WallLift.iss` — только резервный: и CI, и `scripts/build-installer.ps1`
   передают `/DMyAppVersion` из csproj (`BLD-17`, DOC-16).
2. Обновить `CHANGELOG.md` и `docs/*` при необходимости.
3. `dotnet build WallLift.csproj -c Release` — 0 warnings/errors.
4. `dotnet test WallLift.Tests\WallLift.Tests.csproj -c Release`.
5. EXIF/форматы/TIFF/AI покрывают тестовые классы `ExifOrientationTests`,
   `FormatAndScaleTests`, `ImageProcessorIntegrationTests` (отдельного
   harness-скрипта в репозитории нет — их выполняет и шаг 4). Точечно:

   ```powershell
   dotnet test WallLift.Tests\WallLift.Tests.csproj -c Release --filter "FullyQualifiedName~ExifOrientationTests|FullyQualifiedName~FormatAndScaleTests|FullyQualifiedName~ImageProcessorIntegrationTests"
   ```

6. `dotnet publish WallLift.csproj -c Release -p:PublishProfile=win-x64`.
7. Удалить `installer\Output` и собрать заново: `scripts\build-installer.ps1`
   (DOC-16). Артефакт старой даты с тем же номером версии неотличим от
   свежего, поэтому перед релизом пересборка обязательна.
8. Проверить установку/удаление/запуск на чистой машине.
9. **Подпись обязательна для релиза, но условна по исполнению.** CI-job
   `installer` подписывает установщик **только если заданы секреты**
   `WALLLIFT_CERT_BASE64` и `WALLLIFT_CERT_PASSWORD`; без них job пропускает
   подпись предупреждением, и установщик остаётся неподписанным. Приложение
   **отклоняет** обновление без SHA256 и без подписи WallLift (`SEC-02`),
   поэтому неподписанный установщик пригоден только для локальной установки.
   До `BLD-19`/`BLD-20` workflow был невалидным YAML и не запускался вовсе —
   сейчас его парсинг проверяется шагом `Validate workflow`
   (`npx --yes js-yaml .github/workflows/ci.yml`) и тестом `WorkflowSyntaxTests`.
10. Убедиться, что в GitHub release рядом с installer лежит `SHA256SUMS.txt`
    (или у ассета есть digest) — иначе клиент откажется обновляться.
11. Создать GitHub release, прикрепить installer и поставить тег `v<version>` —
    **только по явной команде пользователя**; тегов в репозитории сейчас нет
    (см. `CHANGELOG.md`).
12. Проверить обновление из предыдущей версии.
13. Обновить Obsidian-базу.

## Не делать без команды

- `git push`;
- создание тегов;
- публикация релизов;
- изменение настроек репозитория.
