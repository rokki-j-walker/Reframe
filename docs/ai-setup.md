# AI setup / troubleshooting

## Real-ESRGAN

1. Откройте «Настройки ИИ» → «Скачать недостающие файлы».
2. Приложение скачает runtime `realesrgan-ncnn-vulkan` и модели в `%APPDATA%\WallLift\ai\tools\realesrgan-ncnn-vulkan`.
3. Проверьте кнопкой «Проверить файлы ИИ».

Вручную: положите `realesrgan-ncnn-vulkan.exe` и папку `models` рядом и укажите путь к exe.

## CLIP / style analyzer

- CLIP: `%APPDATA%\WallLift\ai\models\clip-vit-base-patch32`.
- Style analyzer: `%APPDATA%\WallLift\ai\tools\walllift-style-analyzer` + `VERSION`.
- Без них авто-выбор модели использует fallback по имени файла.

## Ошибки

- **Не найден exe** — проверьте путь и папку `models`.
- **Vulkan/GPU error** — попробуйте другую GPU, tile 64/128, threads 1:1:1.
- **Out of memory** — уменьшите tile size или размер изображения.
- **Долго** — AI обрабатывает последовательно при `max_workers=1`; увеличьте потоки, если позволяет GPU.
- **Подпись/хеш обновления** — хеш проверяется, если указан в release notes; Authenticode — через WinVerifyTrust.
