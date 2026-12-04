#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
HTTP_PORT="${PICOARENA_HTTP_PORT:-${HADO_HTTP_PORT:-8765}}"
UDP_PORT="${PICOARENA_UDP_PORT:-${HADO_UDP_PORT:-47910}}"
DISCOVERY_PORT="${PICOARENA_DISCOVERY_PORT:-${HADO_DISCOVERY_PORT:-47911}}"

LAN_IP="$(hostname -I 2>/dev/null | awk '{print $1}' || true)"
LAN_IP="${LAN_IP:-127.0.0.1}"

if [[ -x "${SCRIPT_DIR}/bin/mediamtx" ]]; then
  MTX_STATUS="READY (${SCRIPT_DIR}/bin/mediamtx)"
elif command -v mediamtx >/dev/null 2>&1; then
  MTX_STATUS="READY ($(command -v mediamtx))"
else
  MTX_STATUS="NOT INSTALLED (run bash ${SCRIPT_DIR}/install_mediamtx.sh for zero-transcoding WebRTC)"
fi

echo "================================================================"
echo "  HADO MR Arena V2/V3 Control Server + Zero-Transcoding WebRTC"
echo "  Web Console : http://localhost:${HTTP_PORT}"
echo "  LAN Console : http://${LAN_IP}:${HTTP_PORT}"
echo "  UDP Game    : 0.0.0.0:${UDP_PORT} (60Hz V3 + DSCP EF)"
echo "  LAN Beacon  : UDP broadcast :${DISCOVERY_PORT} (1 Hz)"
echo "  MediaMTX    : ${MTX_STATUS}"
echo "================================================================"

exec python3 "${SCRIPT_DIR}/arena_server.py" \
  --http-port "${HTTP_PORT}" \
  --udp-port "${UDP_PORT}" \
  --discovery-port "${DISCOVERY_PORT}" \
  "$@"
