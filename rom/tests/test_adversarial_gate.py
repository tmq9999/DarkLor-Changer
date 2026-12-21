import copy
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import live_adversarial_gate as gate


def _clean_xiaomi15_fixture() -> dict:
    return {
        "properties": {
            "build": {
                "fingerprint": "Xiaomi/dada/dada:15/AQ3A.240812.002/OS2.0.102.0.VOCCNXM:user/release-keys",
                "sdk": 33,
                "release": "15",
            },
            "product": {"device": "dada", "model": "24129PN74G", "name": "dada", "board": "sun"},
            "vendor": {"brand": "Xiaomi", "manufacturer": "Xiaomi", "security_patch": "2025-02-01"},
            "boot": {"serialno": "5a91c8d3f204"},
            "secure": {"patch": "2025-02-01", "prop_patch": "2025-02-01"},
        },
        "all_props": {
            "ro.product.brand": "Xiaomi",
            "ro.product.model": "24129PN74G",
            "ro.product.first_api_level": "33",
            "ro.vendor.api_level": "33",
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
            "ro.product.first_api_level": "33",
            "ro.build.selinux": "",
            "ro.boot.selinux": "",
        },
        "exec_getprop": {
            "ok": True,
            "total_count": 420,
            "watched": {
                "ro.hardware": "qcom",
                "ro.boot.hardware": "qcom",
                "ro.product.board": "sun",
                "ro.board.platform": "sun",
                "ro.boot.serialno": "5a91c8d3f204",
                "ro.soc.model": "SM8750",
                "ro.product.first_api_level": "33",
                "ro.build.selinux": "",
                "ro.boot.selinux": "",
                "sys.usb.config": "mtp",
                "sys.usb.state": "mtp",
                "init.svc.adbd": "stopped",
            },
            "direct_ro_hardware": "qcom",
            "leaked_keys": [],
        },
        "kernel": {
            "uname": {"release": "6.6.30-android15-8-g9c21a4b8f102-ab12481920", "version": "#1 SMP PREEMPT", "machine": "aarch64"},
            "sysctl": {"osrelease": "6.6.30-android15-8-g9c21a4b8f102-ab12481920", "version": "#1 SMP PREEMPT"},
            "proc_version": "Linux version 6.6.30-android15-8-g9c21a4b8f102-ab12481920",
            "cmdline": "androidboot.verifiedbootstate=green androidboot.flash.locked=1 androidboot.vbmeta.device_state=locked",
            "cpuinfo": {
                "hardware": "Qualcomm Technologies, Inc SM8750",
                "cores": [
                    {"processor": str(i), "implementer": "0x51", "part": "0x001", "model_name": "Qualcomm Oryon", "bogomips": "38.40"}
                    for i in range(8)
                ],
            },
            "midr_el1": {"raw_hex": "0x00000000510f0011", "implementer": "0x51", "part": "0x001"},
            "cpufreq": [
                {"cpu": 0, "cpuinfo_max_freq": "3532800", "scaling_max_freq": "3532800", "scaling_driver": "qcom-cpufreq-hw"},
                {"cpu": 6, "cpuinfo_max_freq": "4320000", "scaling_max_freq": "4320000", "scaling_driver": "qcom-cpufreq-hw"},
            ],
            "soc0": {"family": "Snapdragon", "machine": "SM8750", "revision": "2.0", "soc_id": "618"},
            "meminfo": {"mem_total": "12058624 kB", "mem_total_kb": 12058624},
            "storage": {
                "statfs_data_total_bytes": 244_000_000_000,
                "sda_model": "HN8T15DEHKX075",
                "sda_vendor": "SKhynix",
                "has_efs_mount": False,
                "has_11120000_ufs": False,
            },
            "net": {
                "proc_net_dev_ifaces": ["lo", "wlan0", "rmnet_data0"],
                "if_inet6_ifaces": ["lo", "wlan0"],
                "route_ifaces": ["wlan0"],
                "proc_net_exposed_ports": [],
            },
            "input_device_names": ["Xiaomi Touch", "gpio-keys"],
            "proc_misc_darklor_visible": False,
        },
        "media_codecs": [{"name": "c2.qti.avc.decoder", "canonical_name": "c2.qti.avc.decoder"}],
        "media_codecs_probe": {"omx_exynos_avc_dec_allowed": False, "c2_exynos_h264_dec_allowed": False},
        "framework": {
            "build": {
                "release": "15",
                "sdk": 33,
                "os_version": "6.6.30-android15-8-g9c21a4b8f102-ab12481920",
                "user": "builder",
                "host": "pangu-build",
                "tags": "release-keys",
                "type": "user",
                "device_initial_sdk_int": 33,
                "supported_32_bit_abis": [],
            },
            "memory_storage": {
                "total_mem_bytes": int(11.5 * (1024 ** 3)),
                "statfs_data_total_bytes": 244_000_000_000,
                "storage_stats_total_bytes": 256_000_000_000,
            },
            "telephony": {"sim_state": 5, "default_data_sub_id": 1, "euicc_enabled": True},
            "settings": {
                "android_id": "89abcdef01234567",
                "screen_off_timeout": "60000",
                "stay_on_while_plugged_in": "0",
                "gsf_android_id": "3456789012345678901",
                "partner_client_id": "android-xiaomi",
            },
            "wifi": {"ssid": "\"Home5G\"", "bssid": "50:d4:f7:11:22:33", "mac_address": "02:00:00:00:00:00"},
            "bluetooth": {"name": "Xiaomi 15", "address": "02:00:00:00:00:00"},
            "network": {"interfaces": ["lo", "wlan0"], "dns_servers": ["8.8.8.8"]},
            "sensors": [
                {"name": "Accelerometer", "vendor": "Qualcomm", "type": 1, "string_type": "android.sensor.accelerometer"},
                {"name": "Gyroscope", "vendor": "Qualcomm", "type": 4, "string_type": "android.sensor.gyroscope"},
                {"name": "Magnetometer", "vendor": "Qualcomm", "type": 2, "string_type": "android.sensor.magnetic_field"},
                {"name": "Barometer", "vendor": "Qualcomm", "type": 6, "string_type": "android.sensor.pressure"},
                {"name": "Light Sensor", "vendor": "Qualcomm", "type": 5, "string_type": "android.sensor.light"},
                {"name": "Proximity Sensor", "vendor": "Qualcomm", "type": 8, "string_type": "android.sensor.proximity"},
            ],
            "input": {"devices": [{"id": 1, "name": "Xiaomi Touch"}], "imes": ["com.google.android.inputmethod.latin"]},
            "visible_packages": ["com.android.vending", "com.darklor.audit"],
            "system_features": ["android.hardware.wifi", "android.hardware.telephony.euicc"],
        },
        "native_gfx_drm": {
            "gl_vendor": "Qualcomm",
            "gl_renderer": "Adreno (TM) 830",
            "gl_version": "OpenGL ES 3.2 V@0777.0",
            "gl_sl_version": "OpenGL ES GLSL ES 3.20",
            "gl_extensions": "GL_OES_EGL_image GL_QCOM_tiled_rendering",
            "egl_extensions": "EGL_KHR_image_base",
            "gl_ext_indexed_arm_mali": [],
            "gl_shader_binary_formats": [],
            "vk_vendor_id": "0x5143",
            "vk_device_name": "Adreno (TM) 830",
            "vk_driver_id": 8,
            "vk_driver_name": "Qualcomm Technologies Inc. Adreno Vulkan Driver",
            "vk_pipeline_cache_uuid_hex": "a1b2c3d4e5f60718293a4b5c6d7e8f90",
            "vk_device_uuid_hex": "11223344556677889900aabbccddeeff",
            "vk_driver_uuid_hex": "ffeeddccbbaa00998877665544332211",
            "widevine_device_unique_id_hex": "9f8e7d6c5b4a39281706f5e4d3c2b1a09f8e7d6c5b4a39281706f5e4d3c2b1a0",
            "widevine": {
                "device_unique_id_hex": "9f8e7d6c5b4a39281706f5e4d3c2b1a09f8e7d6c5b4a39281706f5e4d3c2b1a0",
                "security_level": "L1",
                "system_id": "24680",
            },
        },
        "stealth_integrity": {
            "adb_enabled_visible": "0",
            "adb_wifi_enabled_visible": "0",
            "development_settings_visible": "0",
            "can_read_darklor_cache": False,
            "can_connect_darklord_socket": False,
            "su_found": False,
            "tun0_present": False,
            "transport_vpn": False,
            "loopback_41935_rpc_accepted": False,
            "loopback_12345_tcp_connected": False,
            "vfs_errno": {
                p: {"stat": "ENOENT", "lstat": "ENOENT", "open": "ENOENT"}
                for p in gate.MUST_BE_ENOENT_VFS_PATHS
            },
        },
    }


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
    clean = _clean_xiaomi15_fixture()
    res = gate.evaluate_audit(clean, min_ram_gb=8.0, expect_keybox=False)
    assert res["passed"] is True, f"Unexpected failures: {res['failures']}"


def test_adversarial_gate_catches_all_ws7_deep_audit_surfaces():
    leaky = _clean_xiaomi15_fixture()
    leaky["verified_boot_props"]["ro.build.selinux"] = "1"
    leaky["all_props"]["ro.build.selinux"] = "1"
    leaky["exec_getprop"]["watched"]["sys.usb.config"] = "rndis,adb"
    leaky["exec_getprop"]["direct_ro_hardware"] = "samsungexynos9810"
    leaky["kernel"]["midr_el1"] = {"raw_hex": "0x00000000531f0020", "implementer": "0x53", "part": "0x002"}
    leaky["kernel"]["cpufreq"] = [
        {"cpu": 0, "cpuinfo_max_freq": "1794000", "scaling_driver": "exynos_cpufreq"},
        {"cpu": 4, "cpuinfo_max_freq": "2704000", "scaling_driver": "exynos_cpufreq"},
    ]
    leaky["kernel"]["storage"] = {
        "statfs_data_total_bytes": 53_800_000_000,
        "sda_model": "KLUCG4J1ED-B0C1",
        "sda_vendor": "SAMSUNG",
        "has_efs_mount": True,
        "has_11120000_ufs": True,
    }
    leaky["kernel"]["net"]["proc_net_dev_ifaces"].append("rndis0")
    leaky["kernel"]["net"]["proc_net_exposed_ports"].append(41935)
    leaky["framework"]["build"]["os_version"] = "4.9.118-g12345-dirty"
    leaky["framework"]["memory_storage"]["total_mem_bytes"] = int(5.5 * (1024 ** 3))
    leaky["framework"]["wifi"]["mac_address"] = "a2:51:ab:11:22:33"
    leaky["framework"]["settings"]["screen_off_timeout"] = "2147483647"
    leaky["framework"]["input"]["devices"] = [{"id": 2, "name": "sec_touchscreen"}]
    leaky["framework"]["input"]["imes"] = ["com.android.adbkeyboard"]
    leaky["framework"]["telephony"]["default_data_sub_id"] = -1
    # Remove TYPE_LIGHT (5) to simulate mistakenly deleting TMD4906 instead of renaming it
    leaky["framework"]["sensors"] = [s for s in leaky["framework"]["sensors"] if s["type"] != 5]
    leaky["media_codecs_probe"]["omx_exynos_avc_dec_allowed"] = True
    leaky["native_gfx_drm"]["gl_ext_indexed_arm_mali"] = ["GL_ARM_mali_shader_binary"]
    leaky["native_gfx_drm"]["gl_shader_binary_formats"] = ["0x9650"]
    leaky["native_gfx_drm"]["vk_driver_id"] = 2
    leaky["native_gfx_drm"]["widevine"]["device_unique_id_hex"] = "0" * 64
    leaky["stealth_integrity"]["loopback_41935_rpc_accepted"] = True
    leaky["stealth_integrity"]["vfs_errno"]["/cache/darklor"]["stat"] = "EACCES"

    res = gate.evaluate_audit(leaky, min_ram_gb=8.0, expect_keybox=False)
    assert res["passed"] is False
    for expected_surf in (
        "selinux",
        "exec_getprop",
        "kernel_uname",
        "kernel_midr_el1",
        "kernel_cpufreq",
        "framework_memory",
        "storage",
        "media_codecs",
        "sensors",
        "input_ime",
        "native_gfx_drm",
        "widevine_drm",
        "network_stealth",
        "mac_privacy",
        "stealth",
        "vfs_stealth",
        "settings",
        "telephony",
    ):
        assert expected_surf in res["failures"], f"Expected failure on {expected_surf}, got {list(res['failures'])}"


def test_adversarial_gate_supports_modern_samsung_s24_ultra_and_still_catches_s9_sensor_leaks():
    s24u = copy.deepcopy(_clean_xiaomi15_fixture())
    s24u["properties"]["vendor"] = {"brand": "samsung", "manufacturer": "samsung", "security_patch": "2025-02-01"}
    s24u["properties"]["product"] = {"device": "e3q", "model": "SM-S928B", "name": "e3qxeea", "board": "pineapple"}
    s24u["all_props"]["ro.product.brand"] = "samsung"
    s24u["all_props"]["ro.product.model"] = "SM-S928B"
    s24u["all_props"]["ro.com.google.clientidbase"] = "android-samsung-ss"
    s24u["framework"]["settings"]["partner_client_id"] = "android-samsung-ss"

    res_clean = gate.evaluate_audit(s24u, min_ram_gb=8.0, expect_keybox=False)
    assert res_clean["passed"] is True, f"Clean S24U failed unexpectedly: {res_clean['failures']}"

    # Even on a Samsung S24U profile, S9+ raw part names (TMD4906 / MAX86915) or Mali/Exynos must fail!
    s24u_leaky = copy.deepcopy(s24u)
    s24u_leaky["framework"]["sensors"][3]["name"] = "TMD4906 ALS"
    s24u_leaky["native_gfx_drm"]["gl_renderer"] = "Mali-G72"
    res_leaky = gate.evaluate_audit(s24u_leaky, min_ram_gb=8.0, expect_keybox=False)
    assert res_leaky["passed"] is False
    assert "sensors" in res_leaky["failures"]
    assert "native_gfx_drm" in res_leaky["failures"]


def test_adversarial_gate_supports_mali_pixel9_pro_and_rejects_32bit_abi_leak():
    p9p = copy.deepcopy(_clean_xiaomi15_fixture())
    p9p["properties"]["vendor"] = {"brand": "google", "manufacturer": "Google", "security_patch": "2025-02-05"}
    p9p["properties"]["product"] = {"device": "caiman", "model": "Pixel 9 Pro", "name": "caiman", "board": "caiman"}
    p9p["all_props"]["ro.product.brand"] = "google"
    p9p["all_props"]["ro.product.device"] = "caiman"
    p9p["all_props"]["ro.hardware.egl"] = "mali"
    p9p["all_props"]["ro.hardware.vulkan"] = "mali"
    p9p["all_props"]["ro.com.google.clientidbase"] = "android-google"
    p9p["framework"]["settings"]["partner_client_id"] = "android-google"
    p9p["native_gfx_drm"]["gl_vendor"] = "ARM"
    p9p["native_gfx_drm"]["gl_renderer"] = "Mali-G715"
    p9p["native_gfx_drm"]["vk_device_name"] = "Mali-G715"
    p9p["native_gfx_drm"]["vk_vendor_id"] = "0x13b5"
    p9p["native_gfx_drm"]["vk_driver_id"] = 2
    p9p["native_gfx_drm"]["vk_driver_name"] = "Arm Proprietary"

    res_clean = gate.evaluate_audit(p9p, min_ram_gb=8.0, expect_keybox=False)
    assert res_clean["passed"] is True, f"Clean Pixel 9 Pro failed unexpectedly: {res_clean['failures']}"

    p9p_32bit = copy.deepcopy(p9p)
    p9p_32bit["framework"]["build"]["supported_32_bit_abis"] = ["armeabi-v7a", "armeabi"]
    res_32bit = gate.evaluate_audit(p9p_32bit, min_ram_gb=8.0, expect_keybox=False)
    assert res_32bit["passed"] is False
    assert "framework_build" in res_32bit["failures"]

    # Xiaomi 17T (Mali-G720 MC8) must NOT false-positive on Mali-G72 regex, while PowerVR Pixel 10 rejects Mali!
    x17t = copy.deepcopy(_clean_xiaomi15_fixture())
    x17t["all_props"]["ro.hardware.egl"] = "mali"
    x17t["all_props"]["ro.hardware.vulkan"] = "mali"
    x17t["native_gfx_drm"]["gl_vendor"] = "ARM"
    x17t["native_gfx_drm"]["gl_renderer"] = "Mali-G720 MC8"
    x17t["native_gfx_drm"]["vk_device_name"] = "Mali-G720 MC8"
    x17t["native_gfx_drm"]["vk_vendor_id"] = "0x13b5"
    x17t["native_gfx_drm"]["vk_driver_id"] = 2
    assert gate.evaluate_audit(x17t, min_ram_gb=8.0, expect_keybox=False)["passed"] is True

    p10 = copy.deepcopy(_clean_xiaomi15_fixture())
    p10["properties"]["vendor"]["brand"] = "google"
    p10["properties"]["product"]["device"] = "frankel"
    p10["all_props"]["ro.product.brand"] = "google"
    p10["all_props"]["ro.com.google.clientidbase"] = "android-google"
    p10["framework"]["settings"]["partner_client_id"] = "android-google"
    p10["all_props"]["ro.hardware.egl"] = "powervr"
    p10["native_gfx_drm"]["gl_vendor"] = "Imagination Technologies"
    p10["native_gfx_drm"]["gl_renderer"] = "PowerVR DXT-48-1536"
    p10["native_gfx_drm"]["vk_device_name"] = "PowerVR DXT-48-1536"
    p10["native_gfx_drm"]["vk_vendor_id"] = "0x1010"
    p10["native_gfx_drm"]["vk_driver_id"] = 7
    p10["native_gfx_drm"]["gl_ext_indexed_arm_mali"] = ["GL_ARM_mali_program_binary"]
    res_p10_leak = gate.evaluate_audit(p10, min_ram_gb=8.0, expect_keybox=False)
    assert res_p10_leak["passed"] is False
    assert "native_gfx_drm" in res_p10_leak["failures"]


def _der_len(n: int) -> bytes:
    if n < 0x80:
        return bytes([n])
    raw = n.to_bytes((n.bit_length() + 7) // 8, "big")
    return bytes([0x80 | len(raw)]) + raw


def _der_tlv(tag: int, body: bytes) -> bytes:
    return bytes([tag]) + _der_len(len(body)) + body


def _der_ctx(tag_num: int, inner: bytes) -> bytes:
    # Context-specific constructed [tag_num] EXPLICIT
    if tag_num < 31:
        hdr = bytes([0xA0 | tag_num])
    else:
        chunks = []
        v = tag_num
        chunks.append(v & 0x7F)
        v >>= 7
        while v > 0:
            chunks.append(0x80 | (v & 0x7F))
            v >>= 7
        hdr = bytes([0xBF]) + bytes(reversed(chunks))
    return hdr + _der_len(len(inner)) + inner


def _der_int_tlv(n: int) -> bytes:
    if n == 0:
        return b"\x02\x01\x00"
    length = (n.bit_length() + 8) // 8
    return _der_tlv(0x02, n.to_bytes(length, "big", signed=True))


def test_parse_key_description_extracts_tag717_model_and_keymint_versions():
    vbh = bytes.fromhex("ab" * 32)
    vbk = bytes.fromhex("cd" * 32)
    rot_seq = _der_tlv(
        0x30,
        _der_tlv(0x04, vbk)
        + _der_tlv(0x01, b"\xff")
        + _der_tlv(0x0A, b"\x00")
        + _der_tlv(0x04, vbh),
    )
    tee_seq = _der_tlv(
        0x30,
        _der_ctx(704, rot_seq)
        + _der_ctx(705, _der_int_tlv(130000))
        + _der_ctx(706, _der_int_tlv(202309))
        + _der_ctx(710, _der_tlv(0x04, b"google"))
        + _der_ctx(712, _der_tlv(0x04, b"cheetah"))
        + _der_ctx(717, _der_tlv(0x04, b"Pixel 7 Pro")),
    )
    kd_seq = _der_tlv(
        0x30,
        _der_int_tlv(200)          # attestationVersion
        + _der_tlv(0x0A, b"\x01")  # attestationSecurityLevel = TEE (1)
        + _der_int_tlv(200)        # keyMintVersion
        + _der_tlv(0x0A, b"\x01")  # keyMintSecurityLevel = TEE (1)
        + _der_tlv(0x04, b"darklor-adversarial-audit")
        + _der_tlv(0x04, b"")
        + _der_tlv(0x30, b"")      # softwareEnforced
        + tee_seq,                 # teeEnforced
    )
    fake_leaf_der = _der_tlv(
        0x30,
        gate.ATTEST_EXT_OID_DER + _der_tlv(0x04, kd_seq),
    )
    kd = gate.parse_key_description_from_leaf_der(fake_leaf_der)
    assert kd["present"] is True
    assert kd["attestationVersion"] == 200
    assert kd["keyMasterVersion"] == 200
    assert kd["osVersion"] == 130000
    assert kd["osPatchLevel"] == 202309
    assert kd["attestationProduct"] == "cheetah"
    assert kd["attestationModel"] == "Pixel 7 Pro"
    assert kd["rootOfTrust"]["deviceLocked"] is True
    assert kd["rootOfTrust"]["verifiedBootState"] == 0
    assert kd["rootOfTrust"]["verifiedBootHash_hex"] == ("ab" * 32)


def test_empty_watched_getprop_keys_are_absent_not_leaks():
    clean = _clean_xiaomi15_fixture()
    clean["exec_getprop"]["watched"]["ro.boot.em.model"] = ""
    clean["exec_getprop"]["watched"]["ro.lineage.device"] = ""
    clean["exec_getprop"]["watched"]["init.svc.darklord"] = ""
    res = gate.evaluate_audit(clean, min_ram_gb=8.0, expect_keybox=False)
    assert res["passed"] is True, f"Empty watched keys must not trigger leak: {res['failures']}"

    leaky = copy.deepcopy(clean)
    leaky["exec_getprop"]["watched"]["ro.lineage.device"] = "star2lte"
    res_leaky = gate.evaluate_audit(leaky, min_ram_gb=8.0, expect_keybox=False)
    assert res_leaky["passed"] is False
    assert "exec_getprop" in res_leaky["failures"]


def test_zygote_os_version_strict_by_default_and_never_allows_dirty():
    sample = _clean_xiaomi15_fixture()
    sample["framework"]["build"]["os_version"] = "4.9.118"
    strict_res = gate.evaluate_audit(sample, min_ram_gb=8.0, expect_keybox=False)
    assert strict_res["passed"] is False
    assert "kernel_uname" in strict_res["failures"]

    allowed_res = gate.evaluate_audit(
        sample,
        min_ram_gb=8.0,
        expect_keybox=False,
        allow_zygote_os_version=True,
    )
    assert allowed_res["passed"] is True, f"Unexpected failures: {allowed_res['failures']}"
    assert allowed_res["info"]["java_os_version_zygote_cached"] == "4.9.118"

    dirty_sample = copy.deepcopy(sample)
    dirty_sample["framework"]["build"]["os_version"] = "4.9.118-dirty"
    dirty_res = gate.evaluate_audit(
        dirty_sample,
        min_ram_gb=8.0,
        expect_keybox=False,
        allow_zygote_os_version=True,
    )
    assert dirty_res["passed"] is False
    assert "kernel_uname" in dirty_res["failures"]


def test_pif_split_allows_pif_os_patch_level_mismatch_vs_profile_security_patch(monkeypatch):
    sample = _clean_xiaomi15_fixture()
    sample["properties"]["build"]["release"] = "16"
    sample["all_props"]["ro.build.version.release"] = "16"
    sample["verified_boot_props"]["ro.boot.vbmeta.digest"] = "ab" * 32
    sample["properties"]["secure"]["patch"] = "2026-10-01"
    sample["properties"]["secure"]["prop_patch"] = "2026-10-01"
    sample["framework"]["build"]["release"] = "16"
    sample["framework"]["build"]["sdk"] = 33
    sample["framework"]["build"]["security_patch"] = "2026-10-01"

    rot_seq = _der_tlv(
        0x30,
        _der_tlv(0x04, b"\x00" * 32)
        + _der_tlv(0x01, b"\xff")
        + _der_tlv(0x0A, b"\x00")
        + _der_tlv(0x04, bytes.fromhex("ab" * 32)),
    )
    tee_seq = _der_tlv(
        0x30,
        _der_ctx(704, rot_seq)
        + _der_ctx(705, _der_int_tlv(130000))
        + _der_ctx(706, _der_int_tlv(202612)),
    )
    kd_seq = _der_tlv(
        0x30,
        _der_int_tlv(300)
        + _der_tlv(0x0A, b"\x01")
        + _der_int_tlv(300)
        + _der_tlv(0x0A, b"\x01")
        + _der_tlv(0x04, b"darklor-adversarial-audit")
        + _der_tlv(0x04, b"")
        + _der_tlv(0x30, b"")
        + tee_seq,
    )
    import base64
    fake_leaf = base64.b64encode(_der_tlv(0x30, gate.ATTEST_EXT_OID_DER + _der_tlv(0x04, kd_seq))).decode("ascii")
    sample["attestation"] = {
        "ec": {"ok": True, "chain_b64": [fake_leaf]},
        "rsa": {"ok": True, "chain_b64": [fake_leaf]},
    }
    monkeypatch.setattr(gate, "verify_cert_chain_openssl", lambda _chain: (True, "ok"))

    res = gate.evaluate_audit(
        sample,
        min_ram_gb=8.0,
        expect_keybox=True,
        allow_zygote_os_version=True,
    )
    assert res["passed"] is True, f"pif_split osPatchLevel check failed: {res['failures']}"
    assert res["info"].get("attestation_pif_split") is True

