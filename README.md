<img src="tv/app/public/assets/app-icon.svg" width="96" alt="">

# Lumo Streamer

Передаёт изображение с телевизора Samsung на Tizen в Lumo по UDP. Использует исходные кадры NV12 без масштабирования.

![Lumo Streamer](docs/home.png)

## Установка

1. Запустите [приёмник Lumo UDP](tv/lumo/README.md) на компьютере в той же сети, что и телевизор. Порт по умолчанию — `19400/UDP`.
2. Включите режим разработчика на телевизоре и установите файл `.wgt` через [Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung).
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

[Лицензия MIT](LICENSE)
