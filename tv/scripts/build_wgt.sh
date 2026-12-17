#!/usr/bin/env bash
# Build the Apps2Samsung hybrid package without a local Tizen installation.
set -euo pipefail
TV="$(cd "$(dirname "$0")/.." && pwd)"
CACHE="$TV/.build-tools"
mkdir -p "$CACHE"

if ! docker info >/dev/null 2>&1; then
    if [[ "$(uname)" == Darwin ]]; then
        open -a Docker
        for ((i=0; i<60; i++)); do
            if docker info >/dev/null 2>&1; then break; fi
            sleep 2
        done
    fi
    docker info >/dev/null || { echo "Start Docker and retry." >&2; exit 1; }
fi

if ! dotnet --list-sdks 2>/dev/null | grep '^8\.' >/dev/null; then
    if [[ ! -x "$CACHE/dotnet/dotnet" ]]; then
        curl -fsSL --retry 3 https://dot.net/v1/dotnet-install.sh -o "$CACHE/dotnet-install.sh"
        bash "$CACHE/dotnet-install.sh" --channel 8.0 --install-dir "$CACHE/dotnet"
    fi
    export PATH="$CACHE/dotnet:$PATH"
fi

export TIZEN_DOCKER=1 TIZEN_SDK="$CACHE/data"
# Use the same verified Ubuntu packages as the release workflow.
while read -r file sha; do
    archive="$CACHE/$file"
    if [[ ! -f "$archive" ]]; then
        curl -fsSL --retry 3 "https://download.tizen.org/sdk/tizenstudio/official/binary/$file" -o "$archive.part"
        mv "$archive.part" "$archive"
    fi
    (cd "$CACHE" && echo "$sha  $file" | shasum -a 256 -c -)
    unzip -qo "$archive" 'data/*' -d "$CACHE"
done <<'PACKAGES'
tizen-core_10.0.18_ubuntu-64.zip 08b60e8f630fe0c3aafa5be9251a75d9ce173f2521375ddb803f9a3cb57f62ec
web-privilege-checker_0.0.2_ubuntu-64.zip 5dce06d92b3f046303f3baabd1e8a4bb6cfb7724e051da5d83205fd6d88f7ccc
certificate-generator_0.1.4_ubuntu-64.zip 446aa52f249205f4ad573173b02c9c38aa5de0316028b77dd189e44fd5f75964
PACKAGES
printf 'TIZEN_SDK_INSTALLED_PATH=/sdk\nTIZEN_SDK_DATA_PATH=/tmp\n' > "$TIZEN_SDK/sdk.info"
chmod +x "$TIZEN_SDK"/tools/tizen-core/{tz,tgn,ninja,web-privilege-checker}
exec bash "$TV/scripts/make_package.sh" "$@"
