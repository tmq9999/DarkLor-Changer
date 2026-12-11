#!/usr/bin/env bash
set -euo pipefail
cd "${ANDROID_BUILD_TOP:-$HOME/android/lineage}"
: "${DARKLOR_AUTH_SECRET:?}"
: "${DARKLOR_HOST_ADB_PUBKEY:?}"
: "${SIGNING_KEYS_DIR:?}"
TARGET=all
if [[ "${1:-}" == "--target" ]]; then TARGET=${2:?}; fi
set +u
source build/envsetup.sh
lunch lineage_star2lte-user
case "$TARGET" in
  bootimage) mka bootimage ;;
  framework) mka framework ;;
  darklord) mma vendor/darklor/daemon ;;
  keystore2) mma system/security/keystore2 ;;
  all) mka bacon ;;
  *) echo "unknown target $TARGET" >&2; exit 2 ;;
esac
if [[ "$TARGET" == all ]]; then
  DIST=out/dist
  sign_target_files_apks -o -d "$SIGNING_KEYS_DIR" "$DIST/star2lte-target_files-*.zip" out/darklor/star2lte-signed-target_files.zip
  out/host/linux-x86/bin/simg2img out/darklor/star2lte-signed-target_files/IMAGES/*.img /tmp/ || true
  img_from_target_files out/darklor/star2lte-signed-target_files.zip out/darklor/darklor-20.0-star2lte-signed.zip
  cp out/target/product/star2lte/boot.img out/target/product/star2lte/recovery.img out/darklor/
fi
