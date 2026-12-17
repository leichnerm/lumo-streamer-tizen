# HyperHDR for Tizen

Use the top button to switch between **Сервер** and **Захват**. Select a row
with ↑ ↓ and change its value with ← →. **Применить и сохранить** saves both
pages and restarts capture unless paused. The reset button restores the original
capture defaults in the form. Apply to confirm. Back closes the capture page,
then exits the launcher. Streaming continues in the background.

* New installations and the reset button use Авто, a 240×136 request,
  240×135 RGB output, no FPS limit, a 300 ms idle poll and 700 ms until black.
  Existing saved choices take precedence. Video Plane may return 960×540
  regardless of the request.
* Capture Screen uses the ARM32 Tizen 6.0 interface described in
  [HyperTizen #2](https://github.com/lowryn/HyperTizen/pull/2) and
  [upstream #55](https://github.com/exzos28/tizen-os-ambilight/pull/55).
  On QE50LS03AAUXCE select Capture Screen at 240×136 to skip the startup
  comparison. A 240×135 output uses the optimized NV12 conversion path. Smaller requests cropped 4K video. Saved settings below the
  minimum migrate to 240×136 without changing the server or capture method.
  This private interface can fail or crash on incompatible firmware.
* Авто compares up to six sequential reads per method, including conversion time,
  and selects the faster valid source. Repeat by applying again or resuming.
  Compare on the same video. Menu capture may differ from playback.
* Request sizes are 240×136, 320×180, 480×270 and 960×540. HyperHDR output is independently selectable from 16×9 to 240×135 RGB.
  Без лимита removes the sleep between successful frames and can increase CPU load.
  The panel retains the last measurement while video is unavailable. FPS counts
  successful captures, excluding black fallback frames. DRM can block capture.

## Lumo UDP (experimental, 1.4.21)

Select **Захват → Передача**. HyperHDR TCP remains the default. Lumo UDP
and Lumo UDP + FEC always send native NV12 to the configured port (19400 by
default). The stored TCP output format and priority are preserved. UDP
counters report local sends only. See [the Rust receiver and packet format](lumo/README.md).

## Original NV12 output (experimental, 1.4.19)

On **Захват**, select **Вывод TCP** and move right from 240×135
to **Оригинал (NV12)**. Choose **Применить и сохранить**. Existing profiles
remain on RGB until you select NV12. Selecting any RGB size switches back.

The service sends the actual capture dimensions. For a 240×136 capture,
the two planes contain 32,640 bytes of Y and 16,320 bytes of interleaved UV.
The service removes row padding without scaling or RGB conversion. Video
Plane can return 960×540 even for a small request. Check the received size
on the status panel if traffic increases.

The receiver must support [NV12Image](https://github.com/awawa-dev/HyperHDR/blob/v22.0.0.0/include/flatbuffers/parser/hyperhdr_request.fbs).
HyperHDR handles the color conversion. Check its LUT and NV12 scaling
settings if colors or preview size differ. Use RGB if the server only
accepts RawImage.

## Build for Apps2Samsung

From the repository root, run `npm run wgt`. The output is
`tv/release/ambilight-tv-v<version>.wgt` with a SHA-256 checksum in the same folder.
[Install the WGT through Apps2Samsung](../docs/INSTALL.md#40-install-with-apps2samsung)
to sign it for your TV.

Use Node.js 22.16+ or 24, npm, Docker with Linux amd64 support, Bash, Python 3,
curl, shasum, rsync, zip and unzip. On macOS the script starts Docker Desktop
if needed. The first run downloads the Tizen tools and, if missing, .NET SDK 8
into `tv/.build-tools/`. Only the Tizen packager runs in Docker. The build uses
the current working tree, including uncommitted changes.

## Tests

Run from the root with .NET 8 installed. Set BENCH=1 for the reference and optimized
960 × 540 conversion times, in that order, over 500 frames.

```sh
dotnet build .github/tv-service-check/ServiceCheck.csproj
cd .github/tv-service-check/Tests
BENCH=1 DOTNET_TieredCompilation=0 dotnet run -c Release
```
