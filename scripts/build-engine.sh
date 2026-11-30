#!/usr/bin/env sh
set -eu
repo=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
output=${1:-"$repo/windows/BlitzKvm.App/bin/Debug/net10.0-windows"}
mkdir -p "$output"
output=$(CDPATH= cd -- "$output" && pwd)
GOOS=windows GOARCH=amd64 CGO_ENABLED=0 "${GO:-go}" -C "$repo/third_party/blitzkvm" build -trimpath -o "$output/blitzkvm-engine.exe" ./cmd/blitzkvm-engine
printf 'Engine built in %s\n' "$output"
