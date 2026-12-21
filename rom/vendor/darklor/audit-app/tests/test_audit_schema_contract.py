from pathlib import Path
import json
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
REPO_ROOT = ROOT.parents[3]
SCHEMA = json.loads((REPO_ROOT / "shared/schema/audit-report-v1.schema.json").read_text(encoding="utf-8"))

ALLOWED_NORMAL_PERMISSIONS = {
    "android.permission.INTERNET",
    "android.permission.ACCESS_NETWORK_STATE",
    "android.permission.ACCESS_WIFI_STATE",
    "com.google.android.providers.gsf.permission.READ_GSERVICES",
}


def _flatten_required(node, prefix=""):
    req = node.get("required", [])
    out = [f"{prefix}{x}" for x in req]
    for name, prop in node.get("properties", {}).items():
        if isinstance(prop, dict) and prop.get("type") == "object":
            out += _flatten_required(prop, f"{prefix}{name}.")
    return out


def _sources():
    return "\n".join(
        p.read_text(encoding="utf-8")
        for p in [
            ROOT / "src/com/darklor/audit/AuditCollector.java",
            ROOT / "jni/native_probe.cpp",
        ]
    )


def test_manifest_is_unprivileged_and_receiver_contract():
    android_ns = "{http://schemas.android.com/apk/res/android}"
    manifest = ET.parse(ROOT / "AndroidManifest.xml").getroot()
    assert manifest.get(f"{android_ns}sharedUserId") is None

    declared_perms = {
        elem.get(f"{android_ns}name")
        for elem in manifest.findall("uses-permission")
    }
    assert declared_perms <= ALLOWED_NORMAL_PERMISSIONS, (
        f"Unexpected non-normal permissions in DarkLorAudit: {declared_perms - ALLOWED_NORMAL_PERMISSIONS}"
    )

    text = (ROOT / "AndroidManifest.xml").read_text(encoding="utf-8")
    for forbidden in (
        'sharedUserId="android.uid.system"',
        "signature",
        "READ_PRIVILEGED_PHONE_STATE",
        "LOCAL_MAC_ADDRESS",
        "BLUETOOTH_PRIVILEGED",
        "INTERACT_ACROSS_USERS",
        "WRITE_SECURE_SETTINGS",
    ):
        assert forbidden not in text
    assert "com.darklor.audit.AuditReceiver" in text


def test_audit_collector_populates_every_schema_required_key():
    src = _sources()
    for key in _flatten_required(SCHEMA):
        leaf = key.split(".")[-1]
        assert leaf in src, f"Missing schema required key {key}"
    for needle in [
        "can_read_darklor_cache",
        "can_connect_darklord_socket",
        "su_found",
        "tun0_present",
        "transport_vpn",
        "adb_enabled_visible",
        "mock_location_visible",
        "development_settings_visible",
        "play_integrity",
        "deviceUniqueId",
        "glGetString",
        "vkGetPhysicalDeviceProperties",
        "/proc/cmdline",
        "/proc/cpuinfo",
        "/proc/version",
        "/proc/sys/kernel/random/boot_id",
        "/sys/class/net/wlan0/address",
    ]:
        assert needle in src, f"Missing core audit probe {needle}"


def test_audit_collector_handles_unprivileged_android13_and_all_25_ws7_surfaces():
    java = (ROOT / "src/com/darklor/audit/AuditCollector.java").read_text(encoding="utf-8")
    for java_needle in (
        "safeSerial()",
        "catch (SecurityException",
        "ro.boot.serialno",
        "android.os.SystemProperties",
        "ro.hardware",
        "ro.product.board",
        "ro.board.platform",
        "ro.build.version.release",
        "ro.vendor.build.security_patch",
        "ro.build.selinux",
        "ro.boot.selinux",
        "collectWidevine()",
        "systemId",
        "provisioningUniqueId",
        "hasVpnTransport",
        "Settings.Global.ADB_ENABLED",
        "Settings.Global.DEVELOPMENT_SETTINGS_ENABLED",
        "Settings.System.SCREEN_OFF_TIMEOUT",
        "/system/bin/getprop",
        "collectExecGetprop()",
        "ActivityManager.MemoryInfo",
        "StorageStatsManager",
        "StatFs",
        'System.getProperty("os.version"',
        "SUPPORTED_32_BIT_ABIS",
        "DEVICE_INITIAL_SDK_INT",
        "MEDIA_PERFORMANCE_CLASS",
        "SubscriptionManager.getDefaultDataSubscriptionId()",
        "EuiccManager",
        "getDeviceSoftwareVersion()",
        "getMacAddress()",
        "NetworkInterface.getNetworkInterfaces()",
        "InputDevice.getDeviceIds()",
        "InputMethodManager",
        "content://com.google.android.gsf.gservices",
        "content://com.google.settings/partner",
        "OMX.Exynos.avc.dec",
    ):
        assert java_needle in java, f"AuditCollector.java missing WS7 probe: {java_needle}"

    native = (ROOT / "jni/native_probe.cpp").read_text(encoding="utf-8")
    for native_needle in (
        "mrs %0, midr_el1",
        "cpufreq/",
        "cpuinfo_max_freq",
        "scaling_driver",
        "/proc/sys/kernel/osrelease",
        "/proc/sys/kernel/version",
        "/sys/block/sda/device/model",
        "/proc/mounts",
        "/proc/misc",
        "/proc/bus/input/devices",
        "/proc/net/dev",
        "/proc/net/tcp",
        "statfs(\"/data\"",
        "eglCreatePbufferSurface",
        "glGetString(GL_VENDOR)",
        "GL_SHADING_LANGUAGE_VERSION",
        "glGetStringi",
        "GL_SHADER_BINARY_FORMATS",
        "vkCreateInstance",
        "vkGetPhysicalDeviceProperties",
        "vkGetPhysicalDeviceProperties2",
        "pipelineCacheUUID",
        "deviceUUID",
        "driverID",
        "probeLoopbackTcp(41935",
        "vfs_errno",
        "/cache/darklor",
        "/dev/darklor_ctl",
        "/dev/socket/darklord",
        "/sys/kernel/gpu",
        "/proc/meminfo",
    ):
        assert native_needle in native, f"native_probe.cpp missing WS7 probe: {native_needle}"
