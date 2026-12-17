<img src="tv/app/public/assets/app-icon.svg" width="96" alt="">

# Lumo Streamer

Передаёт изображение с телевизора Samsung на Tizen в Lumo по UDP. Использует исходные кадры NV12 без масштабирования.

![Lumo Streamer](docs/home.png)

## Установка

1. Запустите [приёмник Lumo UDP](tv/lumo/README.md) на компьютере в той же сети, что и телевизор. Порт по умолчанию — `19400/UDP`.
2. Включите режим разработчика на телевизоре и установите файл `.wgt` из [GitHub Releases](https://github.com/leichnerm/lumo-streamer-tizen/releases) через [Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung).
3. Откройте Lumo Streamer, введите IP компьютера с Lumo и нажмите **Запустить**.

При следующем включении телевизора передача начнётся автоматически. **Назад** закрывает интерфейс, **Пауза** останавливает передачу.

На Samsung The Frame QE50LS03AAUXCE для 4K HDR лучше всего показал себя режим **Capture Screen** с разрешением **240×136**. [Настройки](docs/settings.png)

Используйте доверенную локальную сеть. Видеопоток не шифруется.

## Сборка

Нужны Node.js 22.16+ или 24, npm, Docker с поддержкой Linux amd64, Bash, Python 3, curl, shasum, rsync, zip и unzip.

```sh
npm run wgt
```

Готовый пакет появится в `tv/release/`. Для запуска тестов выполните `npm test` с установленными .NET SDK 8 и Rust.

## Выпуск версии

1. Создайте ветку `release/1.5.2` или `release/v1.5.2` для новой версии.
2. Укажите `1.5.2` в корневом `package.json`, выполните `npm run sync-version` и закоммитьте изменения вместе с обоими манифестами.
3. Влейте pull request в `main`. После тестов и сборки GitHub Actions создаст тег `v1.5.2` и опубликует WGT и `SHA256SUMS-tv.txt` в GitHub Releases.

[Лицензия MIT](LICENSE)
