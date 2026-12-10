from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
PATCHES = ROOT / "patches"


def _patch(*parts):
    return (PATCHES / Path(*parts)).read_text(encoding="utf-8")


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
