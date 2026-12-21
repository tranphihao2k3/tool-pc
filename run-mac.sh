#!/usr/bin/env bash
set -euo pipefail

if [ "$(uname -s)" != "Darwin" ]; then
  echo "Loi: Script nay chi danh cho macOS (MacBook / iMac / Mac mini)."
  exit 1
fi

ARCH="$(uname -m)"
case "$ARCH" in
  arm64)  ASSET="lapdoctor-mac-arm64" ;;
  x86_64) ASSET="lapdoctor-mac-amd64" ;;
  *)
    echo "Khong ho tro kien truc CPU: $ARCH"
    exit 1
    ;;
esac

URL="https://github.com/tranphihao2k3/tool-pc/releases/latest/download/${ASSET}"
TMP_BIN="/tmp/lapdoctor-mac-$$"

cleanup() {
  rm -f "$TMP_BIN" 2>/dev/null || true
}
trap cleanup EXIT INT TERM

echo "===================================================="
echo "  LapDoctor Mac — LapLapCanTho.store"
echo "  Kien truc phat hien: ${ARCH} (${ASSET})"
echo "===================================================="
echo "Dang tai ban moi nhat tu GitHub..."

curl -fL --progress-bar "$URL" -o "$TMP_BIN"
chmod +x "$TMP_BIN"
xattr -d com.apple.quarantine "$TMP_BIN" 2>/dev/null || true

echo "Tai xong! Dang khoi chay LapDoctor Mac..."
"$TMP_BIN" "$@"
