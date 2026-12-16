# HyperHDR for Tizen

The service reads the video plane and downsizes NV12 to 64 × 36 RGB using a box filter.
Every request uses 320 × 180, including startup and retries. The launcher shows both the request and the last valid frame dimensions. Buffers still accommodate 960 × 540 if firmware ignores the requested size. The launcher retains the latest sample of capture time, conversion time and missed requests when playback stops.
The target interval is 33 ms including capture and conversion. The launcher reports
successful captures per second, excluding fallback black frames. The sender keeps
only the latest frame when the network is slow.

Use ↑ and ↓ to select the host, FlatBuffers port (19400 by default) and priority
(50–250). Press OK to edit, then select **Сохранить и подключить**. Back closes
the launcher. The service keeps streaming in the background. The TV can hide
protected video and system menus from capture. After 700 ms without video the
service sends black frames. Old saved HyperHDR settings are read on startup.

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
