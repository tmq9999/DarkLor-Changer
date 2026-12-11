#!/usr/bin/env bash
set -euo pipefail
ROOT=$(cd "$(dirname "$0")/../.." && pwd)
TOP=${ANDROID_BUILD_TOP:-$HOME/android/lineage}
revert_tree(){ local tree=$1 dir=$2; for p in "$ROOT/rom/patches/$dir"/*.patch; do git -C "$TOP/$tree" apply --reverse --check "$p" && git -C "$TOP/$tree" apply --reverse "$p" || true; done; }
revert_tree frameworks/opt/telephony frameworks_opt_telephony
revert_tree frameworks/base frameworks_base
revert_tree system/security system_security_keystore2
revert_tree frameworks/av frameworks_av
revert_tree frameworks/native frameworks_native
revert_tree device/samsung/star2lte device_samsung_star2lte
revert_tree device/samsung/exynos9810-common device_samsung_exynos9810-common
revert_tree bionic bionic
revert_tree system/core system_core
revert_tree kernel/samsung/exynos9810 kernel_samsung_exynos9810
