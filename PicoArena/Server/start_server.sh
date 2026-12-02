#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
HTTP_PORT="${HADO_HTTP_PORT:-8765}"
UDP_PORT="${HADO_UDP_PORT:-47910}"
DISCOVERY_PORT="${HADO_DISCOVERY_PORT:-47911}"

LAN_IP="$(hostname -I 2>/dev/null | awk '{print $1}' || true)"
LAN_IP="${LAN_IP:-127.0.0.1}"

echo "================================================================"
echo "  HADO MR Arena V2 Control Server + 3D Spectator Console (3v3)"
echo "  Web Console : http://localhost:${HTTP_PORT}"
echo "  LAN Console : http://${LAN_IP}:${HTTP_PORT}"
echo "  UDP Game    : 0.0.0.0:${UDP_PORT}"
echo "  LAN Beacon  : UDP broadcast :${DISCOVERY_PORT} (1 Hz)"
echo "================================================================"

exec python3 "${SCRIPT_DIR}/arena_server.py" \
  --http-port "${HTTP_PORT}" \
  --udp-port "${UDP_PORT}" \
  --discovery-port "${DISCOVERY_PORT}" \
  "$@"
