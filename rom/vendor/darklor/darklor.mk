# DarkLor rootless ROM-native overlay for star2lte / SM-G965N.

DARKLOR_GENERATED_DIR := vendor/darklor/generated

PRODUCT_PACKAGES += \
    darklord \
    hev-socks5-tproxy \
    DarkLorAudit

PRODUCT_COPY_FILES += \
    vendor/darklor/init/init.darklor.rc:$(TARGET_COPY_OUT_SYSTEM)/etc/init/init.darklor.rc \
    vendor/darklor/init/darklor_failclosed.sh:$(TARGET_COPY_OUT_SYSTEM)/bin/darklor_failclosed.sh \
    $(DARKLOR_GENERATED_DIR)/darklor_auth.key:$(TARGET_COPY_OUT_SYSTEM)/etc/darklor_auth.key \
    $(DARKLOR_GENERATED_DIR)/adb_keys:$(TARGET_COPY_OUT_SYSTEM)/adb_keys

SYSTEM_EXT_PRIVATE_SEPOLICY_DIRS += vendor/darklor/sepolicy/private
