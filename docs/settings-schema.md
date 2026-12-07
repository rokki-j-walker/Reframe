# Схема настроек

Файл: `%APPDATA%\WallLift\settings.json`. Запись атомарная, backup — `settings.json.bak`, битый файл — `settings.json.corrupt-<timestamp>`.

| Ключ | Тип | По умолчанию | Описание |
|---|---|---|---|
| `schema_version` | int | 3 | Версия схемы (2 → 3: legacy-ключи в `settings.json.legacy.json`) |
| `last_folder` | string | "" | Последняя исходная папка |
| `source_mode` | string | folder | `folder` / `files` |
| `min_width` | int | 2560 | Минимальная ширина |
| `min_height` | int | 1080 | Минимальная высота |
| `jpeg_quality` | int | 100 | Качество JPG/WEBP (1–100) |
| `output_format` | string | jpg | `keep/jpg/png/webp/bmp/tiff` |
| `output_folder_name` | string | WallLift_result | Имя папки результата |
| `output_base_dir` | string | null | Явно выбранная базовая папка результата для конкретного запуска; читается при загрузке, но при **любом** сохранении удаляется из файла (`SaveSettings` → `root.Remove`), поэтому в `settings.json` не живёт |
| `process_mode` | string | threads | `normal/threads/ai` |
| `max_workers` | int | 4 | Потоки (1–64) |
| `keep_original_if_no_resize` | bool | true | Копировать без изменений |
| `overwrite_files` | bool | false | Перезаписывать |
| `advanced_monitoring` | bool | true | Расширенный мониторинг |
| `save_settings` | bool | true | Сохранять processing-настройки |
| `language` | string | en | Код языка |
| `appearance_mode` | string | System | `System/Light/Dark` |
| `size_preset_id` | string | wfhd | id пресета |
| `window_maximized` | bool | false | Состояние окна |
| `window_left`, `window_top` | double? | null | Позиция |
| `window_width`, `window_height` | double | 920/580 | Размер |
| `ai_model` | string | realesrgan-x4plus | Модель |
| `auto_style_analysis` | bool | false | CLIP-анализ |
| `ai_scale` | int | 4 | 2–4 |
| `ai_gpu_id` | int | 0 | Индекс Vulkan GPU |
| `ai_tile_size` | int | 128 | Тайл |
| `ai_thread_config` | string | 1:1:1 | load:proc:save |
| `ai_cooldown_seconds` | double | 0.5 | Пауза |
| `ai_exe_path` | string | "" | Real-ESRGAN exe |

Старые ключи Python (`theme_mode`, `theme_id`, `color_theme`, `size_preset`) при
миграции **schema 2 → 3** переносятся в `settings.json.legacy.json` и удаляются
из основного файла; повторно они не записываются. Неизвестные ключи при этом
сохраняются (merge-save).
