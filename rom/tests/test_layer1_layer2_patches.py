import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
PATCHES = ROOT / "patches"


def _patch(*parts):
    return (PATCHES / Path(*parts)).read_text(encoding="utf-8")


def _added_lines(patch_text: str) -> list[str]:
    return [
        line[1:]
        for line in patch_text.splitlines()
        if line.startswith("+") and not line.startswith("+++")
    ]


def _extract_c_string_array(text: str, var_name: str) -> list[str]:
    m = re.search(rf"{var_name}\[\]\s*=\s*\{{(.*?)\}};", text, re.DOTALL)
    assert m, f"missing array {var_name}"
    return re.findall(r'"([^"]*)"', m.group(1))


def _extract_c_pair_array(text: str, var_name: str) -> list[tuple[str, str]]:
    m = re.search(rf"{var_name}\[\]\s*=\s*\{{(.*?)\}};", text, re.DOTALL)
    assert m, f"missing pair array {var_name}"
    return re.findall(r'\{\s*"([^"]+)"\s*,\s*"([^"]+)"\s*\}', m.group(1))


def test_kernel_driver_patch_defines_ioctl_locking_uid_gate_and_proc_misc_hiding():
    p = _patch("kernel_samsung_exynos9810", "0001-darklor-kern-driver.patch")
    assert "DARKLOR_IOC_SET_STATE" in p
    assert "rcu_read_lock" in p
    assert "spinlock" in p or "spin_lock" in p
    assert "current_uid().val >= 10000" in p or "uid.val >= 10000" in p
    assert "/proc/misc" in p or "proc_misc" in p
    assert "darklor_ctl" in p


def test_kernel_procfs_sysfs_battery_hooks_cover_required_leaks():
    p = _patch("kernel_samsung_exynos9810", "0002-darklor-procfs-sysfs-battery-hooks.patch")
    for needle in [
        "fs/proc/cmdline.c", "arch/arm64/kernel/cpuinfo.c", "fs/proc/meminfo.c",
        "fs/proc/version.c", "kernel/sys.c", "drivers/char/random.c", "soc0",
        "net/core/dev.c", "power_supply", "Discharging", "usb/online",
    ]:
        assert needle in p


def test_star2lte_defconfig_enables_tproxy_and_stealth():
    p = _patch("kernel_samsung_exynos9810", "0003-star2lte-defconfig-tproxy-stealth.patch")
    for cfg in [
        "CONFIG_DARKLOR_STEALTH=y", "CONFIG_NETFILTER_XT_TARGET_TPROXY=y",
        "CONFIG_NF_TPROXY_IPV4=y", "CONFIG_NF_TPROXY_IPV6=y",
        "CONFIG_IP_ADVANCED_ROUTER=y", "CONFIG_IP_MULTIPLE_TABLES=y",
        "CONFIG_NETFILTER_XT_MATCH_OWNER=y", "CONFIG_NETFILTER_XT_MATCH_MARK=y",
        "CONFIG_NET_CLS_BPF=y",
    ]:
        assert cfg in p


def test_system_core_patch_verifies_kv_fstab_fallback_and_usb_serial():
    p = _patch("system_core", "0001-init-early-profile-props-and-fstab-fallback.patch")
    for needle in [
        "profile.kv", "SHA256", "fstab.samsungexynos9810", "serialnumber",
        "ro.serialno", "ro.boot.hardware", "ro.build.version.sdk",
    ]:
        assert needle in p
    assert "sdk > 33" in p or "SDK <= 33" in p or "sdk <= 33" in p


def test_bionic_patch_gates_sdk_override_by_uid_and_mode():
    p = _patch("bionic", "0001-bionic-per-uid-sdk-hook.patch")
    assert "getuid() >= 10000" in p
    assert "downward_full" in p
    assert "native_sdk_prop_packages" in p
    assert "ro.build.version.sdk" in p
    assert "33" in p


def test_device_patches_include_overlay_and_pinned_usb_serial():
    common = _patch("device_samsung_exynos9810-common", "0001-darklor-usb-pinned-serial-and-init.patch")
    star2lte = _patch("device_samsung_star2lte", "0001-include-vendor-darklor.patch")
    assert "serialnumber" in common and "init.samsungexynos9810.usb.rc" in common
    assert "vendor/darklor/darklor.mk" in star2lte


def test_system_core_never_maps_ro_hardware_or_boot_hardware_or_boot_serialno():
    p = _patch("system_core", "0001-init-early-profile-props-and-fstab-fallback.patch")
    added = "\n".join(_added_lines(p))
    assert "BUILD_HARDWARE" not in added
    assert "HARDWARE_CPU_HARDWARE" not in added
    assert "BUILD_BOARD" not in added
    assert "BUILD_PLATFORM" not in added
    assert "BUILD_RELEASE" not in added
    assert "BUILD_SECURITY_PATCH" not in added

    mapped_pairs = re.findall(r'\{\s*"([A-Z0-9_]+)"\s*,\s*"([^"]+)"\s*\}', added)
    direct_sets = re.findall(r'DarklorApplyOverlayProperty\([^,]+,\s*"([^"]+)"', added)
    map_writes = re.findall(r'\(\*properties\)\["([^"]+)"\]', added)
    all_targets = {prop for _, prop in mapped_pairs} | set(direct_sets) | set(map_writes)
    for forbidden in (
        "ro.hardware",
        "ro.boot.hardware",
        "ro.boot.serialno",
        "ro.product.board",
        "ro.board.platform",
        "ro.build.version.security_patch",
        "ro.vendor.build.security_patch",
        "ro.build.version.release",
        "ro.build.version.release_or_codename",
        "ro.build.version.release_or_preview_display",
        "ro.boot.verifiedbootstate",
        "build.version.release",
        "build.version.release_or_codename",
        "build.version.release_or_preview_display",
    ):
        assert forbidden not in all_targets, f"init must never map {forbidden}"

    for guard in (
        '"ro.boot.verifiedbootstate"',
        '"ro.product.board"',
        '"ro.board.platform"',
        '"ro.build.version.security_patch"',
        '"ro.vendor.build.security_patch"',
        '"ro.build.version.release"',
        '"ro.build.version.release_or_codename"',
        '"ro.build.version.release_or_preview_display"',
        '".build.version.release"',
        '".build.version.release_or_codename"',
        '".build.version.release_or_preview_display"',
        '".build.version.security_patch"',
        '".build.security_patch"',
    ):
        assert guard in added, f"IsForbiddenGlobalProperty must guard {guard}"


def test_system_core_maps_partition_scoped_and_extended_build_properties():
    p = _patch("system_core", "0001-init-early-profile-props-and-fstab-fallback.patch")
    added = "\n".join(_added_lines(p))

    partitions = _extract_c_string_array(added, "kPartitions")
    product_props = _extract_c_pair_array(added, "kProductProps")
    build_props = _extract_c_pair_array(added, "kBuildProps")
    top_level_props = _extract_c_pair_array(added, "kTopLevelProps")

    expanded = {prop for _, prop in top_level_props}
    for part in partitions:
        for _, suffix in product_props:
            expanded.add(f"ro.product.{part}{suffix}")
        for _, suffix in build_props:
            expanded.add(f"ro.{part}{suffix}")
        expanded.add(f"ro.{part}build.tags")
        expanded.add(f"ro.{part}build.type")

    expected = {
        "ro.product.system.model",
        "ro.product.vendor.model",
        "ro.product.odm.model",
        "ro.product.product.model",
        "ro.product.system_ext.model",
        "ro.product.bootimage.model",
        "ro.system.build.fingerprint",
        "ro.vendor.build.fingerprint",
        "ro.odm.build.fingerprint",
        "ro.product.build.fingerprint",
        "ro.system_ext.build.fingerprint",
        "ro.bootimage.build.fingerprint",
        "ro.build.id",
        "ro.build.flavor",
        "ro.build.host",
        "ro.build.date",
        "ro.build.date.utc",
        "ro.soc.manufacturer",
        "ro.soc.model",
        "gsm.version.baseband",
    }
    assert expected <= expanded

    # Moved to per-UID bionic spoofing to protect libhardware HALs and Keymaster 3.0 / vold FBE.
    forbidden_global = {
        "ro.product.board",
        "ro.board.platform",
        "ro.build.version.security_patch",
        "ro.vendor.build.security_patch",
    }
    for part in partitions:
        forbidden_global.add(f"ro.{part}build.version.release")
        forbidden_global.add(f"ro.{part}build.version.release_or_codename")
        forbidden_global.add(f"ro.{part}build.version.release_or_preview_display")
    assert expanded.isdisjoint(forbidden_global), (
        f"Forbidden global props still mapped: {sorted(expanded & forbidden_global)}"
    )

    assert '"ro.debuggable"' in added and '"0"' in added
    assert '"release-keys"' in added and '"user"' in added
    assert "__system_property_update" in added


def test_bionic_patch_spoofs_hardware_serial_and_sdk_allowlist_per_uid():
    p = _patch("bionic", "0001-bionic-per-uid-sdk-hook.patch")
    added = "\n".join(_added_lines(p))
    assert "BUILD_HARDWARE" in added
    assert "HARDWARE_CPU_HARDWARE" not in added
    assert "HARDWARE_SERIAL_NO" in added
    assert "BUILD_BOARD" in added
    assert "BUILD_PLATFORM" in added
    assert "BUILD_RELEASE" in added
    assert "BUILD_SECURITY_PATCH" in added
    assert '"ro.hardware"' in added
    assert '"ro.boot.hardware"' in added
    assert '"ro.boot.serialno"' in added
    assert '"ro.product.board"' in added
    assert '"ro.board.platform"' in added
    assert '"ro.build.version.security_patch"' in added
    assert '"ro.vendor.build.security_patch"' in added
    assert '"build.version.release"' in added
    assert '"build.version.release_or_codename"' in added
    assert '"build.version.release_or_preview_display"' in added
    assert "darklor_is_release_prop" in added
    assert "darklor_is_settings_process" in added
    assert '"com.android.settings"' in added
    assert '"<pre-initialized>"' in added
    assert '"zygote64"' in added
    assert "getuid() >= 10000" in added or "getuid() < 10000" in added
    assert "__system_property_get" in p
    assert "__system_property_read_callback" in p
    assert "__system_property_read(" in p
    assert "darklor_read_callback_trampoline" in added
    assert "darklor_apply_prop_override" in added
    assert "sdk = 33;" not in added

    # Guard against mid-token truncation in native_sdk_prop_packages and process_name
    pkg_buf = re.search(r"char\s+native_sdk_prop_packages\[(\d+)\]", added)
    assert pkg_buf and int(pkg_buf.group(1)) >= 4096
    proc_buf = re.search(r"char\s+process_name\[(\d+)\]", added)
    assert proc_buf and int(proc_buf.group(1)) >= 512
    assert "value_size >= out_size" in added or "value_size < out_size" in added
    assert "strrchr(" in added or "comma" in added
    assert "memchr(out, '\\0'" in added


def test_device_common_patch_pins_fstab_directly_in_init_rc():
    common = _patch("device_samsung_exynos9810-common", "0001-darklor-usb-pinned-serial-and-init.patch")
    assert "-    mount_all /vendor/etc/fstab.${ro.hardware}" in common
    assert "-    swapon_all /vendor/etc/fstab.${ro.hardware}" in common
    assert "+    mount_all /vendor/etc/fstab.samsungexynos9810" in common
    assert "+    swapon_all /vendor/etc/fstab.samsungexynos9810" in common


def test_device_common_patch_pins_vendor_gralloc_hal():
    common = _patch("device_samsung_exynos9810-common", "0001-darklor-usb-pinned-serial-and-init.patch")
    assert "diff --git a/vendor.prop b/vendor.prop" in common
    assert "+ro.hardware.gralloc=exynos9810" in common


def test_system_core_patch_defines_darklor_pending_wipe_builtin():
    p = _patch("system_core", "0001-init-early-profile-props-and-fstab-fallback.patch")
    added = "\n".join(_added_lines(p))
    assert "do_darklor_pending_wipe" in added
    assert '"darklor_pending_wipe"' in added
    assert "/cache/darklor/.pending_sys_wipe" in added
    # Keystore marker & DB wipe belong exclusively to keystore2 (avoid async post-fs-data race).
    assert ".pending_keystore_wipe" not in added
    assert "ks/pending_wipe" not in added
    assert "S_ISREG" in added
    assert "PLOG(WARNING)" in added
    assert "errors=" in added
    for safe_target in (
        "/data/system/dropbox",
        "/data/system/procstats",
        "/data/system/netstats",
        "/data/system/usagestats",
        "/data/system/sync",
        "batterystats",
        "accounts_",
        "/data/system_de/0",
        "accounts_de.db",
        "/data/system_ce/0",
        "accounts_ce.db",
    ):
        assert safe_target in added
    # Keystore2 files belong exclusively to keystore domain (keystore2_main.rs), never init.
    assert "/data/misc/keystore" not in added
    assert "persistent.sqlite" not in added
    # Must never touch protected user/vendor/system roots.
    for forbidden in (
        '"/data/user/0"',
        '"/data/user_de/0"',
        '"/data/data"',
        '"/data/vendor"',
        '"/data/property"',
        '"/data/app"',
        '"/mnt/vendor/efs"',
        '"/mnt/vendor/cpefs"',
    ):
        assert forbidden not in added


def test_verified_boot_defaults_and_bionic_pif_parity_for_gms_unstable():
    sc = "\n".join(_added_lines(_patch("system_core", "0001-init-early-profile-props-and-fstab-fallback.patch")))
    assert "DarklorPopulateVerifiedBootDefaults" in sc
    for prop in (
        '"ro.boot.flash.locked"',
        '"ro.boot.vbmeta.device_state"',
        '"ro.boot.veritymode"',
        '"ro.boot.warranty_bit"',
        '"ro.warranty_bit"',
        '"ro.is_ever_orange"',
    ):
        assert prop in sc, f"system_core/0001 missing verified-boot default {prop}"
    assert "__system_property_find(prop_name) == nullptr" in sc

    bi = "\n".join(_added_lines(_patch("bionic", "0001-bionic-per-uid-sdk-hook.patch")))
    assert '"/cache/darklor/pif.json"' in bi
    assert "darklor_match_verified_boot_prop" in bi
    assert "darklor_is_gms_unstable_process" in bi
    assert "darklor_match_pif_prop" in bi
    assert '"com.google.android.gms.unstable"' in bi
    assert "samsung/star2ltexx/star2lte:10/QP1A.190711.020/G965FXXUHFVK1:user/release-keys" in bi
    for prop in (
        '"ro.boot.verifiedbootstate"',
        '"ro.boot.flash.locked"',
        '"ro.boot.vbmeta.device_state"',
        '"ro.boot.veritymode"',
        '"ro.boot.warranty_bit"',
        '"ro.warranty_bit"',
        '"ro.is_ever_orange"',
        '"sys.oem_unlock_allowed"',
        '"ro.product.first_api_level"',
    ):
        assert prop in bi, f"bionic/0001 missing {prop}"
    # Verified-boot and GMS unstable PIF overrides must execute BEFORE checking !g_darklor_prop_state.loaded.
    fn_start = bi.index("darklor_override_prop_value(")
    fn_body = bi[fn_start:]
    assert fn_body.index("darklor_match_verified_boot_prop") < fn_body.index("!g_darklor_prop_state.loaded")
    assert fn_body.index("darklor_is_gms_unstable_process") < fn_body.index("!g_darklor_prop_state.loaded")
    # Parity with DarkLorProfileCache.java / PifCatalogService.cs lowercase & camelCase pif.json keys.
    for alias in ('"fingerprint"', '"security_patch"', '"securityPatch"', '"first_api_level"', '"release"'):
        assert alias in bi, f"bionic/0001 missing pif.json alias {alias}"


def test_bionic_patch_hides_custom_rom_props_spoofs_vendor_dlkm_and_vending_sdk32():
    p = _patch("bionic", "0001-bionic-per-uid-sdk-hook.patch")
    added = "\n".join(_added_lines(p))

    # Custom-ROM / DarkLor prop hiding strictly for app UIDs (>= 10000).
    assert "darklor_is_hidden_prop" in added
    for prefix in (
        '"ro.lineage."',
        '"persist.lineage."',
        '"ro.lineagelegal."',
        '"init.svc.darklor"',
        '"init.svc_debug_pid.darklor"',
        '"ro.darklor."',
    ):
        assert prefix in added, f"bionic/0001 missing hidden prefix {prefix}"
    assert "__system_property_find(" in p
    assert "__system_property_foreach(" in p
    assert "darklor_foreach_trampoline" in added

    # vendor_dlkm partition coverage for both PIF (gms.unstable) and general app identity spoofing.
    partitions = _extract_c_string_array(added, "kDarklorPartitions")
    assert "vendor_dlkm." in partitions
    assert '"ro.product.vendor_dlkm."' in added
    assert '"ro.vendor_dlkm.build."' in added

    # spoofVendingSdk native parity: strictly "32" for com.android.vending, preloaded in Zygote (uid==0).
    assert '"/cache/darklor/keybox.xml"' in added
    assert '"spoofVendingSdk"' in added and '"spoof_vending_sdk"' in added
    assert "darklor_is_vending_process" in added
    assert '"com.android.vending"' in added
    assert "darklor_should_spoof_vending_sdk" in added
    assert '"32"' in added

    # Vending SDK=32 override must execute BEFORE checking !g_darklor_prop_state.loaded.
    fn_start = added.index("darklor_override_prop_value(")
    fn_body = added[fn_start:]
    assert fn_body.index("darklor_is_vending_process") < fn_body.index("!g_darklor_prop_state.loaded")


def test_bionic_and_init_sync_vbmeta_digest_from_rkp_keybox_and_attestation_id_props():
    sc = "\n".join(_added_lines(_patch("system_core", "0001-init-early-profile-props-and-fstab-fallback.patch")))
    assert '{"ro.boot.vbmeta.digest", ""}' in sc

    bi = "\n".join(_added_lines(_patch("bionic", "0001-bionic-per-uid-sdk-hook.patch")))
    for needle in (
        "darklor_preload_keybox_rkp_vbh",
        "darklor_extract_rkp_vbh_from_der",
        "darklor_parse_rkp_vbh_from_cbor",
        "darklor_copy_hex64_nonzero",
        '"ro.boot.vbmeta.digest"',
        '"ro.boot.vbmeta.public_key_digest"',
        "META_VERIFIED_BOOT_HASH",
        "META_VERIFIED_BOOT_KEY",
        '"ro.product.brand_for_attestation"',
        '"ro.product.device_for_attestation"',
        '"ro.product.name_for_attestation"',
        '"ro.product.manufacturer_for_attestation"',
        '"ro.product.model_for_attestation"',
    ):
        assert needle in bi, f"bionic/0001 missing {needle}"
    # RKP keybox VBH preload must run BEFORE profile.kv so RKP cert[0] 5.2 takes priority.
    ctor_start = bi.index("void darklor_preload_prop_state()")
    ctor_body = bi[ctor_start : ctor_start + 450]
    assert ctor_body.index("darklor_preload_keybox_rkp_vbh()") < ctor_body.index("darklor_preload_profile_kv()")

