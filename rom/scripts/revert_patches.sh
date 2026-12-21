#!/usr/bin/env bash
set -euo pipefail
shopt -s nullglob

ROOT=$(cd "$(dirname "$0")/../.." && pwd)
TOP=${ANDROID_BUILD_TOP:-$HOME/android/lineage}

CLEAN_MODE=0
if [[ "${1:-}" == "--clean" ]]; then
  CLEAN_MODE=1
fi

REPOS=(
  packages/modules/Bluetooth
  packages/modules/Wifi
  frameworks/opt/telephony
  frameworks/base
  system/security
  frameworks/av
  frameworks/native
  hardware/libhardware
  device/samsung/star2lte
  device/samsung/exynos9810-common
  bionic
  system/sepolicy
  system/core
  kernel/samsung/exynos9810
)

if [[ "$CLEAN_MODE" -eq 1 ]]; then
  for tree in "${REPOS[@]}"; do
    echo ">>> Cleaning $tree to HEAD"
    git -C "$TOP/$tree" reset --hard HEAD
    git -C "$TOP/$tree" clean -fd
  done
  echo ">>> All target repos reset cleanly to HEAD."
  exit 0
fi

revert_tree() {
  local tree=$1 dir=$2 filter=${3:-all}
  local patches=("$ROOT/rom/patches/$dir"/*.patch)
  local i
  for ((i=${#patches[@]}-1; i>=0; i--)); do
    local p=${patches[$i]}
    local base
    base=$(basename "$p")
    if [[ "$filter" == "non_sepolicy" && "$base" == *sepolicy* ]]; then
      continue
    fi
    if [[ "$filter" == "sepolicy_only" && "$base" != *sepolicy* ]]; then
      continue
    fi
    if git -C "$TOP/$tree" apply --reverse --check "$p" 2>/dev/null; then
      echo ">>> Reverting $base <- $tree"
      git -C "$TOP/$tree" apply --reverse "$p"
    elif git -C "$TOP/$tree" apply --reverse --recount --unidiff-zero --check "$p" 2>/dev/null; then
      echo ">>> Reverting $base <- $tree"
      git -C "$TOP/$tree" apply --reverse --recount --unidiff-zero "$p"
    fi
  done
}

rm -f "$TOP/system/sepolicy/private"/darklor_*.te
git -C "$TOP/system/sepolicy" checkout -- private/file_contexts 2>/dev/null || true

revert_tree packages/modules/Bluetooth packages_modules_Bluetooth
revert_tree packages/modules/Wifi packages_modules_Wifi
revert_tree frameworks/opt/telephony frameworks_opt_telephony
revert_tree frameworks/base frameworks_base
revert_tree system/security system_security_keystore2
revert_tree frameworks/av frameworks_av
revert_tree frameworks/native frameworks_native
revert_tree hardware/libhardware hardware_libhardware
revert_tree device/samsung/star2lte device_samsung_star2lte
revert_tree device/samsung/exynos9810-common device_samsung_exynos9810-common
revert_tree bionic bionic
revert_tree system/sepolicy system_core sepolicy_only
revert_tree system/core system_core non_sepolicy
revert_tree kernel/samsung/exynos9810 kernel_samsung_exynos9810

echo ">>> DarkLor patches reverted."
