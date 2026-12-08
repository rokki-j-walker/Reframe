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
   **отклоняет** обновление без SHA256 и без подписи Reframe (`SEC-02`),
   поэтому неподписанный установщик пригоден только для локальной установки.
   До `BLD-19`/`BLD-20` workflow был невалидным YAML и не запускался вовсе —
   сейчас его парсинг проверяется шагом `Validate workflow`
   (`npx --yes js-yaml .github/workflows/ci.yml`) и тестом `WorkflowSyntaxTests`.
10. **Субъект сертификата подписи обязан быть Reframe.** CI-job
    `installer` (шаг `Verify signature`) сверяет `SignerCertificate.Subject`
    с пином клиента и **падает**, если в subject нет точного `CN=Reframe`
    или `O=Reframe`. Сравнение такое же, как в
    `UpdateChecker.IsTrustedPublisher` (без подстрок: `CN=Reframe Project`
    не проходит). Это осознанно: любой CA может выпустить сертификат с
    именем Reframe, и без этой проверки релиз, подписанный чужим
    сертификатом, опубликовался бы — а дальше **все клиенты стали бы
    отклонять обновления**, и проблема обнаружилась бы только у пользователей.
11. **Вписать thumbprint после выпуска сертификата** (SEC-14/SEC-17): пин
    `UpdateChecker.ExpectedPublisherThumbprint`
    (`Services/UpdateChecker.cs`) объявлен, но по умолчанию пуст — пока в
    него не вписан SHA1 thumbprint, проверяется только subject, а пин
    сертификата не активен. Выпустить сертификат с `CN=Reframe` /
    `O=Reframe`, подписать установщик и вписать отпечаток:

    ```powershell
    (Get-AuthenticodeSignature (Get-ChildItem .\installer\Output\Reframe-*.exe | Select-Object -First 1).FullName).SignerCertificate.Thumbprint
    ```

12. Убедиться, что в GitHub release рядом с installer лежит `SHA256SUMS.txt`
    (или у ассета есть digest) — иначе клиент откажется обновляться.
13. Создать GitHub release, прикрепить installer и поставить тег `v<version>` —
    **только по явной команде пользователя**; тегов в репозитории сейчас нет
    (см. `CHANGELOG.md`).
14. Проверить обновление из предыдущей версии.
15. Обновить Obsidian-базу.

## Не делать без команды

- `git push`;
- создание тегов;
- публикация релизов;
- изменение настроек репозитория.
