#!/usr/bin/env bash
set -euo pipefail
BOOTLOADER=$(adb shell getprop ro.boot.bootloader | tr -d '\r')
BASEBAND=$(adb shell getprop gsm.version.baseband | tr -d '\r')
[[ "$BOOTLOADER" == *G965N* && "$BASEBAND" == *G965N* ]] || { echo "not SM-G965N: $BOOTLOADER / $BASEBAND" >&2; exit 1; }
adb reboot bootloader
fastboot flash boot boot.img
fastboot flash recovery recovery.img
fastboot reboot
