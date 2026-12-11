#!/usr/bin/env bash
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/../.." && pwd)
TOP=${ANDROID_BUILD_TOP:-$HOME/android/lineage}
apply_tree(){ local tree=$1 dir=$2; for p in "$ROOT/rom/patches/$dir"/*.patch; do git -C "$TOP/$tree" apply --check "$p"; git -C "$TOP/$tree" apply "$p"; done; }
apply_tree kernel/samsung/exynos9810 kernel_samsung_exynos9810
apply_tree system/core system_core
apply_tree bionic bionic
apply_tree device/samsung/exynos9810-common device_samsung_exynos9810-common
apply_tree device/samsung/star2lte device_samsung_star2lte
apply_tree frameworks/native frameworks_native
apply_tree frameworks/av frameworks_av
apply_tree system/security system_security_keystore2
apply_tree frameworks/base frameworks_base
apply_tree frameworks/opt/telephony frameworks_opt_telephony
