#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
if [[ -x tv/.build-tools/dotnet/dotnet ]]; then
    export PATH="$PWD/tv/.build-tools/dotnet:$PATH"
fi
node scripts/sync-versions.mjs --check
dotnet build tests/tv-service-check/ServiceCheck.csproj
(cd tests/tv-service-check/Tests && dotnet run -c Release)
# The encoder tests produce the packets consumed by the Rust receiver tests.
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
rustc --edition 2024 --test tv/lumo/verify.rs -o "$tmp/verify"
"$tmp/verify"
