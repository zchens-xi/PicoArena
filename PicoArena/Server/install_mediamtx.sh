#!/usr/bin/env bash
set -euo pipefail

# Installs the official MediaMTX single-binary zero-transcoding media router
# into Server/bin/mediamtx for PICO 4 Ultra Enterprise RTMP -> WebRTC (WHEP).

VERSION="${MEDIAMTX_VERSION:-v1.22.0}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BIN_DIR="${SCRIPT_DIR}/bin"
mkdir -p "${BIN_DIR}"

UNAME_S="$(uname -s | tr '[:upper:]' '[:lower:]')"
UNAME_M="$(uname -m)"

case "${UNAME_S}" in
  linux*) OS="linux" ;;
  darwin*) OS="darwin" ;;
  *)
    echo "Unsupported OS for bash installer: ${UNAME_S}" >&2
    echo "On Windows, download mediamtx_${VERSION}_windows_amd64.zip from:" >&2
    echo "  https://github.com/bluenviron/mediamtx/releases/tag/${VERSION}" >&2
    echo "and extract mediamtx.exe into ${BIN_DIR}/mediamtx.exe" >&2
    exit 1
    ;;
esac

case "${UNAME_M}" in
  x86_64|amd64) ARCH="amd64" ;;
  aarch64|arm64) ARCH="arm64" ;;
  *)
    echo "Unsupported CPU architecture: ${UNAME_M}" >&2
    exit 1
    ;;
esac

ARCHIVE="mediamtx_${VERSION}_${OS}_${ARCH}.tar.gz"
URL="https://github.com/bluenviron/mediamtx/releases/download/${VERSION}/${ARCHIVE}"
TMP_FILE="$(mktemp "/tmp/${ARCHIVE}.XXXXXX")"
trap 'rm -f "${TMP_FILE}"' EXIT

echo "[PicoArena] Downloading MediaMTX ${VERSION} (${OS}/${ARCH})..."
curl -fsSL -H "User-Agent: PicoArena" "${URL}" -o "${TMP_FILE}"
tar -xzf "${TMP_FILE}" -C "${BIN_DIR}" mediamtx
chmod +x "${BIN_DIR}/mediamtx"

echo "[PicoArena] Installed: ${BIN_DIR}/mediamtx ($("${BIN_DIR}/mediamtx" --version))"
