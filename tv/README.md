# HyperHDR for Tizen · LS03A experiments

Use the top button to switch between **Сервер** and **Захват**. Select a row
with ↑ ↓ and change its value with ← →. **Применить и сохранить** saves both
pages and restarts capture unless paused. The reset button restores the 1.4.5
capture defaults in the form. Apply to confirm. Back closes the capture page,
then exits the launcher. Streaming continues in the background.

* Video Plane is the default (320×180 request, 30 FPS, 300 ms idle poll,
  700 ms until black). The TV may return 960×540 regardless of the request.
* Capture Screen uses the experimental ARM32 Tizen 6.0 interface described in
  [HyperTizen #2](https://github.com/lowryn/HyperTizen/pull/2) and
  [upstream #55](https://github.com/exzos28/tizen-os-ambilight/pull/55).
  On QE50LS03AAUXCE start at 240×136. This gave 10–12 FPS with the full
  picture. Below this size the TV may crop 4K video. Version 1.4.7 tests
  exact NV12 byte counts for smaller requests while keeping full allocations.
  Compare 224×126, 192×108 and 160×90 on the same scene. Check all four
  corners in HyperHDR since a successful call can still return a crop.
  This private interface can fail or crash on incompatible firmware.
* Авто compares up to six sequential reads per method, including conversion time,
  and selects the faster valid source. Repeat by applying again or resuming.
  Compare on the same video. Menu capture may differ from playback.
* Request sizes range from 64×36 to 960×540. HyperHDR always receives 64×36 RGB.
  Без лимита removes the sleep between successful frames and can increase CPU load.
  The panel retains the last measurement while video is unavailable. FPS counts
  successful captures, excluding black fallback frames. DRM can block capture.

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
