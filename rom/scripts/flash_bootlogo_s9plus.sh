#!/usr/bin/env bash
# Dump stock Samsung Galaxy S9+ (SM-G965N / star2lte) `up_param` partition in Lineage Recovery / TWRP,
# patch ONLY `logo.jpg` (+ `svb_orange.jpg` if present) with DarkLor splash while preserving every
# stock Download Mode / charging asset, and flash back via Odin3 BL/AP tar or Heimdall.
set -euo pipefail

ROOT=$(cd "$(dirname "$0")/../.." && pwd)
OUT_DIR="${1:-$ROOT/out/bootlogo}"
STOCK_BIN="${2:-}"

mkdir -p "$OUT_DIR"

if [[ -z "$STOCK_BIN" ]]; then
  echo ">>> Dumping stock up_param from connected SM-G965N in Recovery (adb root required)..."
  adb wait-for-recovery || true
  UP_DEV=$(adb shell "for p in /dev/block/platform/11120000.ufs/by-name/up_param /dev/block/by-name/up_param; do [ -e \"\$p\" ] && echo \"\$p\" && break; done" | tr -d '\r')
  [[ -n "$UP_DEV" ]] || { echo "ERROR: up_param block device not found. Boot into Lineage Recovery or pass stock up_param.bin path as arg 2." >&2; exit 1; }
  STOCK_BIN="$OUT_DIR/up_param_stock_backup.bin"
  adb shell "dd if=$UP_DEV of=/tmp/up_param_stock.bin bs=4096"
  adb pull /tmp/up_param_stock.bin "$STOCK_BIN"
  adb shell "rm -f /tmp/up_param_stock.bin"
  echo ">>> Stock backup saved at: $STOCK_BIN"
fi

python3 "$ROOT/rom/scripts/patch_up_param.py" \
  --stock "$STOCK_BIN" \
  --out-dir "$OUT_DIR"

echo ""
echo ">>> Ready to flash onto SM-G965N (star2lte):"
echo "  Option A (Odin3 — recommended): Reboot to Download Mode, load $OUT_DIR/BL_DarkLor_BootLogo_star2lte.tar into BL (or AP) slot, Start."
echo "  Option B (Heimdall):            heimdall flash --UP_PARAM $OUT_DIR/up_param.bin"
echo "  Option C (Lineage Recovery):    adb push $OUT_DIR/up_param.bin /tmp/up_param.bin && adb shell dd if=/tmp/up_param.bin of=/dev/block/platform/11120000.ufs/by-name/up_param bs=4096 && adb reboot"
