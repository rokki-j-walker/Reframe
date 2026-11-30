# Backup / restore настроек

## Где лежит

`%APPDATA%\WallLift\settings.json`

Backup: `%APPDATA%\WallLift\settings.json.bak`.

## Сделать backup

Закройте WallLift и скопируйте `settings.json` в надёжное место.

## Восстановить

Закройте WallLift, замените `settings.json` копией, запустите приложение.

## Битый файл

При ошибке чтения WallLift создаёт `settings.json.corrupt-<timestamp>` и запускается с настройками по умолчанию. Верните нужные ключи вручную из backup.

## Сброс

Удалите `settings.json` — при следующем запуске появится выбор языка и настройки по умолчанию. AI-ассеты в `%APPDATA%\WallLift\ai` останутся.
