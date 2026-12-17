#!/usr/bin/env bash
# Local-only guarantee (P-07): product source must not reference network APIs.
# Telemetry is off by default and no cloud analysis exists; this audit fails CI
# if that ever changes without a deliberate, reviewed decision.
set -euo pipefail
cd "$(dirname "$0")/.."
if grep -rnE "HttpClient|WebRequest|TcpClient|UdpClient|Socket\(|Dns\." src/ --include='*.cs'; then
  echo "PRIVACY AUDIT FAILED: network API found in product source" >&2
  exit 1
fi
echo "Privacy audit passed: no network APIs in src/."
