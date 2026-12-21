# DarkLor rootless ROM-native overlay for star2lte / SM-G965N.

DARKLOR_GENERATED_DIR := vendor/darklor/generated

# Custom DarkLor boot animation (overrides LineageOS default in /product/media/bootanimation.zip)
TARGET_BOOTANIMATION := vendor/darklor/branding/bootanimation.zip

PRODUCT_PACKAGES += \
    darklord \
    hev-socks5-tproxy \
    DarkLorAudit \
    SetupWizardPartnerProvider \
    DarkLorWallpaperOverlay

PRODUCT_COPY_FILES += \
    vendor/darklor/init/init.darklor.rc:$(TARGET_COPY_OUT_SYSTEM)/etc/init/init.darklor.rc \
    vendor/darklor/init/darklor_failclosed.sh:$(TARGET_COPY_OUT_SYSTEM)/bin/darklor_failclosed.sh \
    vendor/darklor/init/darklor_scrcpy.sh:$(TARGET_COPY_OUT_SYSTEM)/bin/darklor_scrcpy.sh \
    vendor/darklor/init/darklor_boot_screen.sh:$(TARGET_COPY_OUT_SYSTEM)/bin/darklor_boot_screen.sh \
    $(DARKLOR_GENERATED_DIR)/darklor_auth.key:$(TARGET_COPY_OUT_SYSTEM)/etc/darklor_auth.key \
    $(DARKLOR_GENERATED_DIR)/adb_keys:$(TARGET_COPY_OUT_SYSTEM)/adb_keys

# Optional out-of-git GApps prebuilts staged by rom/scripts/stage_gapps.sh
$(call inherit-product-if-exists, $(DARKLOR_GENERATED_DIR)/gapps/gapps.mk)

