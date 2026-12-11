#!/usr/bin/env bash
# Flash DarkLor LineageOS 20 onto SM-G965N (star2lte).
# Samsung devices have NO fastboot mode — they use Download Mode + heimdall
# (or Odin). This script drives heimdall over USB for the boot+recovery
# images, then sideloads the signed ROM zip through Lineage recovery.
set -euo pipefail

BOOT=${1:-boot.img}
RECOVERY=${2:-recovery.img}
ZIP=${3:-}

BOOTLOADER=$(adb shell getprop ro.boot.bootloader | tr -d '\r')
BASEBAND=$(adb shell getprop gsm.version.baseband | tr -d '\r')
[[ "$BOOTLOADER" == *G965N* && "$BASEBAND" == *G965N* ]] || { echo "not SM-G965N: $BOOTLOADER / $BASEBAND" >&2; exit 1; }
LOCKED=$(adb shell getprop ro.boot.flash.locked | tr -d '\r')
[[ "$LOCKED" == "0" ]] || { echo "bootloader locked (flash.locked=$LOCKED) — OEM unlock first" >&2; exit 1; }

command -v heimdall >/dev/null || { echo "heimdall not found — install heimdall-suite first" >&2; exit 1; }

echo ">>> Rebooting to Download Mode (confirm on device screen)"
adb reboot download
sleep 8
until heimdall detect >/dev/null 2>&1; do sleep 2; done
echo ">>> Device in download mode"

echo ">>> Flashing recovery: $RECOVERY"
heimdall flash --RECOVERY "$RECOVERY" --no-reboot
echo ">>> Flashing boot: $BOOT"
heimdall flash --BOOT "$BOOT"
# device auto-reboots into recovery on heimdall default
sleep 15

if [[ -n "$ZIP" ]]; then
  echo ">>> Waiting for recovery, then sideload $ZIP"
  until adb get-state 2>/dev/null | grep -q sideload; do sleep 3; done
  adb sideload "$ZIP"
  echo ">>> Rebooting"
  adb reboot
fi
