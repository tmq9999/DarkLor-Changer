#!/usr/bin/env bash
set -euo pipefail

TOP="${ANDROID_BUILD_TOP:-$HOME/android/lineage}"
cd "$TOP"

: "${DARKLOR_AUTH_SECRET:?}"
: "${DARKLOR_HOST_ADB_PUBKEY:?}"
: "${SIGNING_KEYS_DIR:?}"

TARGET=all
if [[ "${1:-}" == "--target" ]]; then
  TARGET=${2:?}
fi

# Stage runtime secrets into vendor/darklor/generated without echoing values.
mkdir -p vendor/darklor/generated
if [[ -f "$DARKLOR_AUTH_SECRET" ]]; then
  if [[ "$(readlink -f "$DARKLOR_AUTH_SECRET")" != "$(readlink -f vendor/darklor/generated/darklor_auth.key)" ]]; then
    cp "$DARKLOR_AUTH_SECRET" vendor/darklor/generated/darklor_auth.key
  fi
else
  printf '%s' "$DARKLOR_AUTH_SECRET" > vendor/darklor/generated/darklor_auth.key
fi
chmod 0600 vendor/darklor/generated/darklor_auth.key

if [[ -f "$DARKLOR_HOST_ADB_PUBKEY" ]]; then
  if [[ "$(readlink -f "$DARKLOR_HOST_ADB_PUBKEY")" != "$(readlink -f vendor/darklor/generated/adb_keys)" ]]; then
    cp "$DARKLOR_HOST_ADB_PUBKEY" vendor/darklor/generated/adb_keys
  fi
else
  printf '%s\n' "$DARKLOR_HOST_ADB_PUBKEY" > vendor/darklor/generated/adb_keys
fi
chmod 0644 vendor/darklor/generated/adb_keys

if command -v ccache >/dev/null 2>&1; then
  export USE_CCACHE=1
  export CCACHE_EXEC
  CCACHE_EXEC=$(command -v ccache)
fi

export BUILD_NUMBER="${BUILD_NUMBER:-darklor.$(date -u +%Y%m%d.%H%M)}"

# Keep nounset disabled after sourcing Android's envsetup.sh because mka()
# references optional env vars (e.g. USE_RBE) without default guards.
set +u
source build/envsetup.sh
lunch lineage_star2lte-user

case "$TARGET" in
  bootimage) mka bootimage ;;
  framework) mka framework ;;
  darklord) mka darklord ;;
  keystore2) mka keystore2 ;;
  all)
    mka bootimage recoveryimage systemimage vendorimage target-files-package
    ;;
  *) echo "unknown target $TARGET" >&2; exit 2 ;;
esac

if [[ "$TARGET" == all ]]; then
  OUT_DARKLOR="$TOP/out/darklor"
  rm -rf "$OUT_DARKLOR"
  mkdir -p "$OUT_DARKLOR"

  TF_DIR="$TOP/out/target/product/star2lte/obj/PACKAGING/target_files_intermediates"
  TARGET_FILES_ZIP="$TF_DIR/lineage_star2lte-target_files-${BUILD_NUMBER}.zip"
  if [[ ! -f "$TARGET_FILES_ZIP" ]]; then
    TARGET_FILES_ZIP=$(ls -1t "$TF_DIR"/lineage_star2lte-target_files-*.zip | head -n 1)
  fi
  echo ">>> Signing target_files: $TARGET_FILES_ZIP"

  sign_target_files_apks -o -d "$SIGNING_KEYS_DIR" \
    "$TARGET_FILES_ZIP" \
    "$OUT_DARKLOR/star2lte-signed-target_files.zip"

  echo ">>> Building signed 4-partition image zip"
  img_from_target_files \
    "$OUT_DARKLOR/star2lte-signed-target_files.zip" \
    "$OUT_DARKLOR/darklor-20.0-star2lte-signed.zip"

  if command -v ota_from_target_files >/dev/null 2>&1; then
    echo ">>> Building signed sideloadable OTA zip"
    ota_from_target_files -k "$SIGNING_KEYS_DIR/releasekey" \
      "$OUT_DARKLOR/star2lte-signed-target_files.zip" \
      "$OUT_DARKLOR/darklor-ota.zip"
  fi

  echo ">>> Extracting signed 4-partition images (boot, recovery, system, vendor)"
  unzip -o -j "$OUT_DARKLOR/star2lte-signed-target_files.zip" \
    IMAGES/boot.img IMAGES/recovery.img IMAGES/system.img IMAGES/vendor.img \
    -d "$OUT_DARKLOR"

  BUILD_EPOCH=$(date -u +%s)
  for img in boot.img recovery.img system.img vendor.img; do
    [[ -s "$OUT_DARKLOR/$img" ]] || { echo "ERROR: missing or empty $OUT_DARKLOR/$img" >&2; exit 1; }
    touch -d "@$BUILD_EPOCH" "$OUT_DARKLOR/$img"
  done

  echo ">>> Packaging Odin ustar tar archives"
  (
    cd "$OUT_DARKLOR"
    tar --format=ustar -cf boot.tar boot.img
    tar --format=ustar -cf recovery.tar recovery.img
    tar --format=ustar -cf system.tar system.img
    tar --format=ustar -cf vendor.tar vendor.img
    tar --format=ustar -cf AP_DarkLor.tar boot.img recovery.img system.img vendor.img
    touch -d "@$BUILD_EPOCH" boot.tar recovery.tar system.tar vendor.tar AP_DarkLor.tar

    SHA_FILES=(boot.img recovery.img system.img vendor.img boot.tar recovery.tar system.tar vendor.tar AP_DarkLor.tar darklor-20.0-star2lte-signed.zip)
    if [[ -f darklor-ota.zip ]]; then
      SHA_FILES+=(darklor-ota.zip)
    fi
    sha256sum "${SHA_FILES[@]}" > SHA256SUMS.txt
  )

  echo ">>> Build complete: $OUT_DARKLOR (BUILD_NUMBER=$BUILD_NUMBER)"
  ls -lh "$OUT_DARKLOR"
fi
