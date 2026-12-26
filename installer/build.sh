#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DIST_DIR="$ROOT_DIR/dist"
OUT_EXE="$DIST_DIR/AGUsageOverlay.exe"
SETUP_EXE="$DIST_DIR/AGUsageOverlay_Setup_1.0.1.exe"

mkdir -p "$DIST_DIR"

echo "==> Building AGUsageOverlay (Release, net48)..."
dotnet build "$ROOT_DIR/src/AgUsage.Overlay/AgUsage.Overlay.csproj" -c Release --nologo

BUILD_EXE="$ROOT_DIR/src/AgUsage.Overlay/bin/Release/net48/AGUsageOverlay.exe"
if [[ ! -f "$BUILD_EXE" ]]; then
  echo "ERROR: Expected build output not found: $BUILD_EXE" >&2
  exit 1
fi

cp -f "$BUILD_EXE" "$OUT_EXE"
echo "==> Copied executable to $OUT_EXE ($(stat -c%s "$OUT_EXE") bytes)"

echo "==> Building NSIS installer..."
makensis -V2 "$ROOT_DIR/installer/AGUsageOverlay.nsi"

if [[ ! -f "$SETUP_EXE" ]]; then
  echo "ERROR: Expected installer output not found: $SETUP_EXE" >&2
  exit 1
fi

echo "==> Installer built: $SETUP_EXE ($(stat -c%s "$SETUP_EXE") bytes)"
