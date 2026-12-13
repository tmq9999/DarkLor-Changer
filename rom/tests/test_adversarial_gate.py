import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import live_adversarial_gate as gate


def test_adversarial_gate_catches_stock_s9_leaks():
    dirty = {
        "all_props": {
            "ro.modversion": "20.0-20261213-UNOFFICIAL-star2lte",
            "gsm.version.baseband": "G965NKOU5FVA1,G965NKOU5FVA1",
            "ril.modem.board": "SHANNON360",
            "ro.boot.odin_download": "1",
            "ro.boot.wb.snapQB": "CUSTOM",
            "ro.vendor.api_level": "26",
            "ro.kernel.version": "4.9",
            "sys.darklor.hw_serial": "2173758730027ece",
        },
        "verified_boot_props": {
            "ro.boot.verifiedbootstate": "green",
            "ro.boot.flash.locked": "1",
            "ro.boot.vbmeta.device_state": "locked",
            "ro.product.first_api_level": "26",
        },
        "kernel": {
            "uname": {"release": "6.1.0-android14-0-g0", "version": "#1", "machine": "aarch64"},
            "proc_version": "Linux version 6.1.0-android14-0-g0",
            "cmdline": "",
            "cpuinfo": {
                "hardware": "Qualcomm sun",
                "cores": [
                    {"processor": str(i), "implementer": "0x53" if i >= 4 else "0x41", "part": "0x002" if i >= 4 else "0xd05"}
                    for i in range(8)
                ],
            },
            "soc0": {"family": "Exynos", "machine": "EXYNOS9810"},
            "meminfo": {"mem_total": "3884032 kB", "mem_total_kb": 3884032},
        },
        "media_codecs": [{"name": "OMX.Exynos.avc.dec", "canonical_name": "OMX.Exynos.avc.dec"}],
        "framework": {
            "sensors": [{"name": "MAX86915 IR", "vendor": "MAXIM", "type": 65571, "string_type": ""}],
            "visible_packages": ["com.stevesoltys.seedvault", "lineageos.platform"],
            "system_features": ["org.lineageos.livedisplay"],
        },
        "native_gfx_drm": {"gl_vendor": "Qualcomm", "gl_renderer": "Adreno (TM) 830"},
        "stealth_integrity": {"adb_enabled_visible": "0", "development_settings_visible": "0"},
    }
    res = gate.evaluate_audit(dirty, min_ram_gb=8.0, expect_keybox=False)
    assert res["passed"] is False
    for surf in (
        "all_props",
        "verified_boot_props",
        "kernel_uname",
        "kernel_cpuinfo",
        "kernel_soc0",
        "kernel_meminfo",
        "media_codecs",
        "sensors",
        "packages",
        "system_features",
    ):
        assert surf in res["failures"], f"Expected failure on surface {surf}"


def test_adversarial_gate_passes_clean_xiaomi15_profile():
    clean = {
        "all_props": {
            "ro.product.brand": "Xiaomi",
            "ro.product.model": "24129PN74G",
            "ro.product.first_api_level": "35",
            "ro.vendor.api_level": "35",
            "ro.kernel.version": "6.6",
            "gsm.version.ril-impl": "Qualcomm RIL 1.0",
            "ro.com.google.clientidbase": "android-xiaomi",
            "ro.hardware.egl": "adreno",
            "ro.hardware.vulkan": "adreno",
            "ro.hardware.gralloc": "sun",
            "ro.hardware.keystore": "default",
        },
        "verified_boot_props": {
            "ro.boot.verifiedbootstate": "green",
            "ro.boot.flash.locked": "1",
            "ro.boot.vbmeta.device_state": "locked",
            "ro.product.first_api_level": "35",
        },
        "kernel": {
            "uname": {"release": "6.6.30-android15-8-g9c21a4b8f102-ab12481920", "version": "#1 SMP PREEMPT", "machine": "aarch64"},
            "proc_version": "Linux version 6.6.30-android15-8-g9c21a4b8f102-ab12481920",
            "cmdline": "androidboot.verifiedbootstate=green androidboot.flash.locked=1 androidboot.vbmeta.device_state=locked",
            "cpuinfo": {
                "hardware": "Qualcomm Technologies, Inc SM8750",
                "cores": [
                    {"processor": str(i), "implementer": "0x51", "part": "0x001", "model_name": "Qualcomm Oryon"}
                    for i in range(8)
                ],
            },
            "soc0": {"family": "Snapdragon", "machine": "SM8750", "revision": "2.0", "soc_id": "618"},
            "meminfo": {"mem_total": "12058624 kB", "mem_total_kb": 12058624},
        },
        "media_codecs": [{"name": "c2.qti.avc.decoder", "canonical_name": "c2.qti.avc.decoder"}],
        "framework": {
            "sensors": [{"name": "Accelerometer", "vendor": "Qualcomm", "type": 1, "string_type": "android.sensor.accelerometer"}],
            "visible_packages": ["com.android.vending", "com.darklor.audit"],
            "system_features": ["android.hardware.wifi"],
        },
        "native_gfx_drm": {"gl_vendor": "Qualcomm", "gl_renderer": "Adreno (TM) 830", "vk_device_name": "Adreno (TM) 830"},
        "stealth_integrity": {"adb_enabled_visible": "0", "development_settings_visible": "0"},
    }
    res = gate.evaluate_audit(clean, min_ram_gb=8.0, expect_keybox=False)
    assert res["passed"] is True, f"Unexpected failures: {res['failures']}"
