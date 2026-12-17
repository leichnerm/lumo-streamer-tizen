# Lumo Streamer for Tizen

Start the [LUM1 receiver](lumo/README.md) on your local network. At first launch
enter its IP address or host name under **Сервер**, then choose **Запустить**.
The default UDP port is 19400. Open **Настройки** to change it.

The service starts capturing automatically with a saved target. Opening the
launcher leaves an active stream running. Use **Пауза** or **Продолжить**
to control capture. Back exits the launcher and leaves the service running.

In **Настройки**, use ↑ ↓ to select a row, ← → to change a value and OK
to edit an address or port. **Сохранить** applies changes. Back discards
unsaved settings. Saved server, port and capture preferences survive upgrades.

* New installations use Авто, a 240×136 request,
  XOR recovery, no FPS limit, a 300 ms idle poll and 700 ms until black.
  Existing saved choices take precedence. Video Plane may return 960×540
  regardless of the request.
* Capture Screen uses the ARM32 Tizen 6.0 interface described in
  [HyperTizen #2](https://github.com/lowryn/HyperTizen/pull/2) and
  [upstream #55](https://github.com/exzos28/tizen-os-ambilight/pull/55).
  On QE50LS03AAUXCE select Capture Screen at 240×136 to skip the startup
  comparison. Requests smaller than 240×136 cropped 4K video.
* Авто compares up to six sequential reads per capture method. Resume
  capture or apply settings to repeat the comparison.
* Capture requests range from 240×136 to 960×540. Each frame carries the
  actual dimensions returned by the TV. Row padding is removed and the
  NV12 samples are sent at full capture resolution.
* **Коррекция потерь** adds one XOR packet per frame. It defaults to on.
  Existing UDP settings keep their previous FEC choice. At 240×136 this
  sends 41 datagrams instead of 40. The receiver can reconstruct one
  missing data packet exactly if the parity packet arrives.
* FPS counts successful captures. The indicator reflects local sending.
  Confirm delivery in Lumo because UDP has no acknowledgement here.

## Build for Apps2Samsung

From the repository root, run `npm run wgt`. The output is
`tv/release/lumo-streamer-v<version>.wgt` with a SHA-256 checksum in the same folder.
[Install the WGT through Apps2Samsung](../docs/INSTALL.md#40-install-with-apps2samsung)
to sign it for your TV.

Use Node.js 22.16+ or 24, npm, Docker with Linux amd64 support, Bash, Python 3,
curl, shasum, rsync, zip and unzip. On macOS the script starts Docker Desktop
if needed. The first run downloads the Tizen tools and, if missing, .NET SDK 8
into `tv/.build-tools/`. Only the Tizen packager runs in Docker. The build uses
the current working tree, including uncommitted changes.

## Tests

Run from the root with .NET 8 and a current stable Rust toolchain.

```sh
dotnet build .github/tv-service-check/ServiceCheck.csproj
(cd .github/tv-service-check/Tests && dotnet run -c Release)
rustc --edition 2024 --test tv/lumo/verify.rs -o /tmp/lumo-verify
/tmp/lumo-verify
```
