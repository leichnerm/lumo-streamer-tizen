#!/usr/bin/env bash
# Builds the TV hybrid package (launcher web app + .NET service) published on GitHub Releases:
#
#   lumo-streamer-v<version>.wgt   both apps in one package, version from the root package.json
#   SHA256SUMS-tv.txt
#
# The package is signed with the Tizen SDK's default (emulator) certificate. A retail TV only
# accepts a package signed with a certificate that embeds its own DUID, so it does NOT install
# as is: Apps2Samsung re-signs it for the user's TV (or re-sign it with your own Samsung
# certificate).
#
# Used by CI (.github/workflows/tv-package.yml). To install from source, build tv/ui in
# VS Code instead (docs/INSTALL.md).
#
# Needs: .NET SDK 8 (the service uses Tizen.NET.Sdk from NuGet), the Tizen-Core
# CLI ($TIZEN_SDK/tools/tizen-core/tz, default ~/tizen-sdk) with the certificate generator,
# rsync, zip, unzip, python3, Node.js 24 with npm (builds the launcher from tv/app).
#
# Usage: tv/scripts/make_package.sh [output-dir]   (default: tv/release)
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
OUT="${1:-$ROOT/tv/release}"
mkdir -p "$OUT"
OUT="$(cd "$OUT" && pwd)"

SDK="${TIZEN_SDK:-$HOME/tizen-sdk}"
TZ="$SDK/tools/tizen-core/tz"   # Tizen-Core CLI, the packager the VS Code Tizen extension uses
[ -x "$TZ" ] || { echo "$TZ not found (set TIZEN_SDK)" >&2; exit 1; }
command -v zip >/dev/null || { echo "zip is required" >&2; exit 1; }

VERSION="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["version"])' "$ROOT/package.json")"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

# The manifests carry the project version (scripts/sync-versions.mjs, run by changesets).
node "$ROOT/scripts/sync-versions.mjs" --check

echo "== Service (.tpk), version $VERSION"
# The same project VS Code builds (tizen60 via Tizen.NET.Sdk), in a scratch copy
# so local bin/ and obj/ don't leak in.
rsync -a --exclude bin --exclude obj "$ROOT/tv/service/" "$WORK/service/"
dotnet build "$WORK/service/Service.csproj" -c Release -v:m -nologo
TPK="$(find "$WORK/service/bin/Release" -name '*.tpk' | head -n 1)"
[ -n "$TPK" ] || { echo "no .tpk built" >&2; exit 1; }
unzip -Z1 "$TPK" > "$WORK/tpk-files"
for f in tizen-manifest.xml bin/Service.dll res/ambilight.json res/libtzcapturec.so shared/res/Service.png; do
    grep -Fxq "$f" "$WORK/tpk-files" || { echo "$f is missing from the .tpk" >&2; exit 1; }
done

echo "== Launcher"
# tv/app (Preact) builds the web app into tv/ui, next to config.xml and icon.png.
( cd "$ROOT/tv/app" && npm ci --no-audit --no-fund && npm run build )
mkdir -p "$WORK/ui"
( cd "$ROOT/tv/ui" && cp -R config.xml icon.png index.html assets "$WORK/ui/" )

# Runs a CLI command; on failure prints the Tizen CLI logs.
run_cli() {
    if ! "$@"; then
        find "$SDK" "$SDK-data" "$HOME" -path '*tizen*' -name '*.log' 2>/dev/null | while read -r log; do
            echo "--- $log"; tail -n 60 "$log"
        done
        return 1
    fi
}

echo "== Hybrid package"
# The launcher as a plain zip is enough for a base package: tz pack re-signs it and adds the
# service .tpk as a reference package (hybrid), like the VS Code extension's build. Without -s
# it signs with the SDK's default certificate, which is all we need: every TV needs its own
# signature anyway, and Apps2Samsung replaces this one.
(cd "$WORK/ui" && zip -qr "$WORK/web.wgt" .)
WGT="$WORK/hybrid.wgt"
if [[ "${TIZEN_DOCKER:-0}" == 1 ]]; then
    docker run --rm --platform linux/amd64 \
        -v "$SDK:/sdk" -v "$WORK:/work" -w /work ubuntu:24.04 \
        /sdk/tools/tizen-core/tz pack -t wgt -k "/work/${TPK#"$WORK/"}" -b /work/web.wgt -o /work/hybrid.wgt
else
    run_cli "$TZ" pack -t wgt -k "$TPK" -b "$WORK/web.wgt" -o "$WGT"
fi
[ -f "$WGT" ] || { echo "tz pack produced no $WGT" >&2; exit 1; }

NAME="lumo-streamer-v$VERSION.wgt"
unzip -tq "$WGT"
unzip -Z1 "$WGT" > "$WORK/wgt-files"
for f in res/wgt/{config.xml,icon.png,index.html,assets/app.js,assets/app.css,assets/lumo.svg,assets/manrope-latin.woff2,assets/manrope-cyrillic.woff2,assets/Manrope-LICENSE.txt} shared/res/Service.png bin/Service.dll res/{ambilight.json,libtzcapturec.so} tizen-manifest.xml author-signature.xml signature1.xml; do
    grep -Fxq "$f" "$WORK/wgt-files" || { echo "$f is missing from the .wgt" >&2; exit 1; }
done
cp "$WGT" "$OUT/$NAME"
(cd "$OUT" && python3 -c 'import hashlib,sys; print(hashlib.sha256(open(sys.argv[1], "rb").read()).hexdigest(), sys.argv[1], sep="  ")' "$NAME" > SHA256SUMS-tv.txt)
echo "Built $OUT/$NAME"
