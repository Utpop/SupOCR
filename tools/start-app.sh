#!/bin/bash
# Starts the desktop app against a data root, replacing any previous instance.
# Usage: tools/start-app.sh [DATA_ROOT]
set -e
ROOT="${1:-C:/Users/LocalAcc/Documents/SUPTOSRT/.e2e-data}"
BIN="src/SupOCR.App/bin/Debug/net10.0-windows10.0.26100.0/win-x64"

bash tools/stop-app.sh
cd "$BIN"
rm -f data/app.log
SUPOCR_DATA="$ROOT" ./SupOCR.App.exe &
echo "started, data=$ROOT"
