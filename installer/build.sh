#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DIST_DIR="$ROOT_DIR/dist"
CSPROJ="$ROOT_DIR/src/AgUsage.Overlay/AgUsage.Overlay.csproj"
MODELS="$ROOT_DIR/src/AgUsage.Core/Models.cs"
NSI="$ROOT_DIR/installer/AGUsageOverlay.nsi"
OUT_EXE="$DIST_DIR/AGUsageOverlay.exe"
MAX_EXE_BYTES=614400

if [[ ! -f "$CSPROJ" ]]; then
  echo "ERROR: Missing project file: $CSPROJ" >&2
  exit 1
fi

VERSION="$(sed -n 's|.*<Version>\([^<]*\)</Version>.*|\1|p' "$CSPROJ" | head -n 1 | tr -d '\r\t ')"
if [[ ! "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
  echo "ERROR: Invalid or missing <Version> in $CSPROJ: '$VERSION'" >&2
  exit 1
fi

if [[ ! -f "$MODELS" ]]; then
  echo "ERROR: Missing Models.cs: $MODELS" >&2
  exit 1
fi

MODELS_VERSION="$(sed -n 's/.*public const string AppVersion *= *"\([^"]*\)".*/\1/p' "$MODELS" | head -n 1 | tr -d '\r\t ')"
if [[ "$MODELS_VERSION" != "$VERSION" ]]; then
  echo "ERROR: Version mismatch: csproj='$VERSION' vs Models.cs AppVersion='$MODELS_VERSION'" >&2
  exit 1
fi

SETUP_EXE="$DIST_DIR/AGUsageOverlay_Setup_${VERSION}.exe"

mkdir -p "$DIST_DIR"

echo "==> Version verified: $VERSION"
echo "==> Building AGUsageOverlay (Release, net48)..."
dotnet build "$CSPROJ" -c Release --nologo

BUILD_EXE="$ROOT_DIR/src/AgUsage.Overlay/bin/Release/net48/AGUsageOverlay.exe"
if [[ ! -f "$BUILD_EXE" ]]; then
  echo "ERROR: Expected build output not found: $BUILD_EXE" >&2
  exit 1
fi

cp -f "$BUILD_EXE" "$OUT_EXE"
OUT_SIZE="$(stat -c%s "$OUT_EXE" 2>/dev/null || wc -c < "$OUT_EXE" | tr -d '[:space:]')"
echo "==> Copied executable to $OUT_EXE ($OUT_SIZE bytes)"

if (( OUT_SIZE >= MAX_EXE_BYTES )); then
  echo "ERROR: Executable size ($OUT_SIZE bytes) exceeds limit (< $MAX_EXE_BYTES bytes)" >&2
  exit 1
fi

echo "==> Building NSIS installer..."
NSI_ARG="$NSI"
if command -v cygpath >/dev/null 2>&1; then
  NSI_ARG="$(cygpath -w "$NSI")"
fi
MSYS_NO_PATHCONV=1 makensis -V2 -DAPP_VERSION="$VERSION" "$NSI_ARG"

if [[ ! -f "$SETUP_EXE" ]]; then
  echo "ERROR: Expected installer output not found: $SETUP_EXE" >&2
  exit 1
fi

SETUP_SIZE="$(stat -c%s "$SETUP_EXE" 2>/dev/null || wc -c < "$SETUP_EXE" | tr -d '[:space:]')"
echo "==> Installer built: $SETUP_EXE ($SETUP_SIZE bytes)"
