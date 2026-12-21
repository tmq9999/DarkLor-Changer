#!/usr/bin/env bash
set -euo pipefail
shopt -s nullglob

ROOT=$(cd "$(dirname "$0")/../.." && pwd)
TOP=${ANDROID_BUILD_TOP:-$HOME/android/lineage}

apply_patch() {
  local tree=$1 patch=$2
  echo ">>> Applying $(basename "$patch") -> $tree"
  if git -C "$TOP/$tree" apply --check "$patch" 2>/dev/null; then
    git -C "$TOP/$tree" apply "$patch"
  else
    git -C "$TOP/$tree" apply --recount --unidiff-zero --check "$patch"
    git -C "$TOP/$tree" apply --recount --unidiff-zero "$patch"
  fi
}

apply_tree() {
  local tree=$1 dir=$2 filter=${3:-all}
  local applied=0
  for p in "$ROOT/rom/patches/$dir"/*.patch; do
    local base
    base=$(basename "$p")
    if [[ "$filter" == "non_sepolicy" && "$base" == *sepolicy* ]]; then
      continue
    fi
    if [[ "$filter" == "sepolicy_only" && "$base" != *sepolicy* ]]; then
      continue
    fi
    apply_patch "$tree" "$p"
    applied=$((applied + 1))
  done
  if [[ "$applied" -eq 0 ]]; then
    echo "ERROR: no patches applied for $tree ($dir, filter=$filter)" >&2
    exit 1
  fi
}

apply_tree kernel/samsung/exynos9810 kernel_samsung_exynos9810
printf '' > "$TOP/kernel/samsung/exynos9810/.scmversion"
rm -f "$TOP/kernel/samsung/exynos9810"/localversion*
apply_tree system/core system_core non_sepolicy
apply_tree system/sepolicy system_core sepolicy_only
apply_tree bionic bionic
apply_tree device/samsung/exynos9810-common device_samsung_exynos9810-common
apply_tree device/samsung/star2lte device_samsung_star2lte
apply_tree hardware/libhardware hardware_libhardware
apply_tree frameworks/native frameworks_native
apply_tree frameworks/av frameworks_av
apply_tree system/security system_security_keystore2
apply_tree frameworks/base frameworks_base
apply_tree frameworks/opt/telephony frameworks_opt_telephony
apply_tree packages/modules/Wifi packages_modules_Wifi
apply_tree packages/modules/Bluetooth packages_modules_Bluetooth

echo ">>> Syncing vendor/darklor overlay (preserving generated/ and keys/)"
mkdir -p "$TOP/vendor/darklor"
rsync -a --delete \
  --exclude='generated' \
  --exclude='generated/**' \
  --exclude='keys' \
  --exclude='keys/**' \
  --exclude='.pytest_cache' \
  --exclude='__pycache__' \
  --exclude='build' \
  "$ROOT/rom/vendor/darklor/" "$TOP/vendor/darklor/"

echo ">>> Wiring DarkLor private SELinux policy into system/sepolicy/private"
rm -f "$TOP/system/sepolicy/private"/darklor_*.te
for te in "$ROOT/rom/vendor/darklor/sepolicy/private"/*.te; do
  cp "$te" "$TOP/system/sepolicy/private/darklor_$(basename "$te")"
done

FC_SRC="$ROOT/rom/vendor/darklor/sepolicy/private/file_contexts"
FC_DST="$TOP/system/sepolicy/private/file_contexts"
if ! grep -q '/system/bin/darklord' "$FC_DST"; then
  cat "$FC_SRC" >> "$FC_DST"
fi

echo ">>> All DarkLor patches, vendor overlay, and sepolicy applied cleanly."
