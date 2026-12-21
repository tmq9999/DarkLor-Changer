from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[1]
PATCHES = ROOT / "patches"


def _patch(*parts):
    return (PATCHES / Path(*parts)).read_text(encoding="utf-8")


def _all_layer4():
    return "\n".join(p.read_text(encoding="utf-8") for p in [
        PATCHES / "frameworks_base" / "0001-darklor-profile-cache-and-build-pif-sdk.patch",
        PATCHES / "frameworks_base" / "0002-darklor-settings-adb-hide-and-ssaid.patch",
        PATCHES / "frameworks_base" / "0003-darklor-location-gnss-wifi-bt.patch",
        PATCHES / "frameworks_base" / "0004-darklor-sensors-battery-pm-hide.patch",
        PATCHES / "frameworks_opt_telephony" / "0001-darklor-telephony-sim-cellinfo.patch",
    ])


def test_no_service_manager_darklor_registration():
    all_patches = _all_layer4()
    assert not re.search(r'ServiceManager\.addService\(["\']darklor', all_patches)
    assert "com.android.internal.os.DarkLorProfileCache" in all_patches


def test_build_pif_scoped_to_gms_unstable_and_sdk_never_elevated():
    p = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")
    for needle in [
        "DarkLorProfileCache", "ActivityThread", "com.google.android.gms.unstable",
        "/cache/darklor/pif.json", "ro.build.version.sdk", "SDK_INT", "strict_match",
        "downward_full", "upward_safe", "pin_a13", "Math.min(33",
    ]:
        assert needle in p
    assert "SDK_INT > 33" not in p


def test_settings_hides_adb_dev_mock_and_modes_ssaid():
    p = _patch("frameworks_base", "0002-darklor-settings-adb-hide-and-ssaid.patch")
    for needle in [
        "SettingsProvider", "Binder.getCallingUid() >= Process.FIRST_APPLICATION_UID",
        "adb_enabled", "adb_wifi_enabled", "development_settings_enabled", "mock_location",
        "android_id", "per_package_hmac", "global_fixed", "HMAC",
    ]:
        assert needle in p


def test_location_gnss_wifi_bluetooth_clears_mock_and_synthesizes_results():
    p = _patch("frameworks_base", "0003-darklor-location-gnss-wifi-bt.patch")
    for needle in [
        "LocationManagerService", "setMock(false)", "isMock", "Gaussian", "GnssStatus",
        "8", "14", "WifiServiceImpl", "getScanResults", "SSID", "BSSID", "MAC",
        "BluetoothAdapter",
    ]:
        assert needle in p


def test_sensors_battery_and_package_manager_hide_surfaces():
    p = _patch("frameworks_base", "0004-darklor-sensors-battery-pm-hide.patch")
    for needle in [
        "SensorService", "BatteryService", "PackageManagerService", "untrusted_app",
        "org.lineageos.", "com.android.adbkeyboard", "com.darklor.audit", "vendor",
    ]:
        assert needle in p


def test_telephony_synthesizes_sim_and_lte_cell_without_physical_sim():
    p = _patch("frameworks_opt_telephony", "0001-darklor-telephony-sim-cellinfo.patch")
    for needle in [
        "SIM_STATE_READY", "IMEI0", "IMEI1", "MEID", "IMSI", "ICCID", "EID",
        "Line1Number", "MCC", "MNC", "CountryIso", "CellInfoLte", "no physical SIM",
    ]:
        assert needle in p


def test_zygote_preloads_darklor_profile_cache_and_pif_before_fork():
    p = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")
    assert "core/java/com/android/internal/os/ZygoteInit.java" in p
    assert "DarkLorProfileCache.preloadInZygote();" in p
    assert "preloadInZygote()" in p
    assert "sPreloadedPif" in p
    assert "Collections.emptyMap()" in p
    assert "Process.ROOT_UID" in p and "Process.SYSTEM_UID" in p
    # Ensure PIF is preloaded in Zygote, not opened on disk inside configureProcess.
    cfg_idx = p.index("void configureProcess(")
    cfg_end = p.index("\n+    }", cfg_idx)
    cfg_body = p[cfg_idx:cfg_end]
    assert "sPreloadedPif" in cfg_body
    assert "readAll(PIF_PATH)" not in cfg_body
    # Required helpers for Layer 4 / Task 5 consumers.
    for helper in (
        "wifiScanSynthetic",
        "locationAltitude",
        "telephony(",
        "buildString(",
        "buildSdkInt(",
        "buildSerial(",
        "androidId(",
        "hideSettingValue(",
        "isHiddenPackage(",
        "sensorVendor(",
        "batteryLevel(",
    ):
        assert helper in p, f"missing helper {helper} in DarkLorProfileCache"


def test_build_java_hooks_all_identity_fields_and_serial():
    p = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")
    build_start = p.index("diff --git a/core/java/android/os/Build.java")
    build_end = p.index("diff --git a/core/java/com/android/internal/os/DarkLorProfileCache.java")
    build_diff = p[build_start:build_end]
    for field_hook in (
        "BRAND = DarkLorProfileCache.buildString",
        "MANUFACTURER = DarkLorProfileCache.buildString",
        "MODEL = DarkLorProfileCache.buildString",
        "DEVICE = DarkLorProfileCache.buildString",
        "PRODUCT = DarkLorProfileCache.buildString",
        "BOARD = DarkLorProfileCache.buildString",
        "HARDWARE = DarkLorProfileCache.buildString",
        "BOOTLOADER = DarkLorProfileCache.buildString",
        "FINGERPRINT = DarkLorProfileCache.buildString",
        "ID = DarkLorProfileCache.buildString",
        "DISPLAY = DarkLorProfileCache.buildString",
        "TAGS = DarkLorProfileCache.buildString",
        "TYPE = DarkLorProfileCache.buildString",
        "HOST = DarkLorProfileCache.buildString",
        "USER = DarkLorProfileCache.buildString",
        "RELEASE = DarkLorProfileCache.buildString",
        "INCREMENTAL = DarkLorProfileCache.buildString",
        "SECURITY_PATCH = DarkLorProfileCache.buildString",
        "SDK_INT = DarkLorProfileCache.buildSdkInt",
        "DarkLorProfileCache.buildSerial",
        "getRadioVersion()",
    ):
        assert field_hook in build_diff, f"missing Build.java hook: {field_hook}"


def test_layer4_has_zero_stub_class_fields_and_no_app_disk_reads():
    layer4_patches = [
        ("frameworks_base", "0002-darklor-settings-adb-hide-and-ssaid.patch"),
        ("frameworks_base", "0003-darklor-location-gnss-wifi-bt.patch"),
        ("frameworks_base", "0004-darklor-sensors-battery-pm-hide.patch"),
        ("frameworks_opt_telephony", "0001-darklor-telephony-sim-cellinfo.patch"),
        ("packages_modules_Wifi", "0001-darklor-wifi-identity-and-scan-results.patch"),
        ("packages_modules_Bluetooth", "0001-darklor-bluetooth-identity.patch"),
    ]
    for parts in layer4_patches:
        p = _patch(*parts)
        assert not re.search(r"static\s+final\s+Class<\?>", p), f"stub Class<?> field found in {parts}"
        assert "/cache/darklor" not in p, f"direct /cache/darklor access found in {parts}"
        assert "FileInputStream" not in p, f"direct FileInputStream found in {parts}"


def test_settings_provider_hooks_call_and_query_paths_with_caller_uid():
    p = _patch("frameworks_base", "0002-darklor-settings-adb-hide-and-ssaid.patch")
    for needle in (
        "mSettingsRegistry.getSettingLocked(SETTINGS_TYPE_GLOBAL",
        "mSettingsRegistry.getSettingLocked(SETTINGS_TYPE_SECURE",
        "mascaradeSsaidSetting(",
        "DarkLorSettingsHooks.isCallerAppUid()",
        "DarkLorSettingsHooks.isHiddenSetting(name)",
        "DarkLorSettingsHooks.resolveAndroidId(",
        "DarkLorSettingsHooks.spoofSettingValue(",
        "DarkLorProfileCache.androidId(",
        "IDENTIFIERS_ANDROID_ID_MODE",
        "IDENTIFIERS_ANDROID_ID_SEED",
    ):
        assert needle in p, f"missing SettingsProvider hook: {needle}"
    # SettingsProvider runs as system_server (UID 1000), so calling Process.myUid()-based
    # DarkLorProfileCache.hideSettingValue() there would always evaluate false.
    assert "DarkLorProfileCache.hideSettingValue(" not in p


def test_location_gnss_and_telephony_framework_hooks_are_real():
    p0001 = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")
    p0003 = _patch("frameworks_base", "0003-darklor-location-gnss-wifi-bt.patch")
    assert "SupplicantManager.java" not in p0003
    assert "DarkLorWifiIdentity.java" not in p0003
    # TelephonyManager.java must live EXCLUSIVELY in 0001 (0 duplicate hunks in 0003!).
    assert "TelephonyManager.java" not in p0003 or "diff --git a/telephony/java/android/telephony/TelephonyManager.java" not in p0003
    assert "diff --git a/telephony/java/android/telephony/TelephonyManager.java" not in p0003
    assert "diff --git a/telephony/java/android/telephony/TelephonyManager.java" in p0001

    for needle in (
        "LocationManagerService.java",
        "LocationProviderManager.java",
        "GnssStatusProvider.java",
        "buildSpoofedLocation(",
        "hasProfileLocation()",
        "scheduleDarkLorSyntheticPulseLocked()",
        "buildSyntheticGnssStatus()",
        "GnssStatus.Builder",
        "listener.onSvStatusChanged(",
        "DarkLorProfileCache.gaussianMicroDrift(",
        "DarkLorProfileCache.locationAltitude(",
        "out.setMock(false)",
        "ServiceState.java",
        "buildDarkLorNetworkRegistrationInfos()",
        "EuiccManager.java",
        "DarkLorProfileCache.hasEuicc()",
    ):
        assert needle in p0003, f"missing Location/GNSS/ServiceState/Euicc hook in 0003: {needle}"

    for tm_needle in (
        "TelephonyManager.java",
        "SubscriptionManager.java",
        "buildDarkLorCellInfoLte()",
        "buildDarkLorCellInfoNr()",
        "getActiveModemCount()",
        "getDeviceSoftwareVersionForSlot(",
        "getDefaultDataSubscriptionId()",
        "DarkLorProfileCache.telephony(\"IMEI0\"",
        "DarkLorProfileCache.telephony(\"IMEI1\"",
        "DarkLorProfileCache.telephony(\"IMEI_SV\"",
        "DarkLorProfileCache.telephony(\"MEID\"",
        "DarkLorProfileCache.telephony(\"IMSI\"",
        "DarkLorProfileCache.telephony(\"ICCID\"",
        "DarkLorProfileCache.telephony(\"LINE1NUMBER\"",
        "DarkLorProfileCache.telephony(\"OPERATOR_NAME\"",
        "DarkLorProfileCache.telephony(\"OPERATOR_NUMERIC\"",
        "DarkLorProfileCache.telephony(\"COUNTRY_ISO\"",
        "DarkLorProfileCache.telephony(\"NETWORK_TYPE\"",
        "return SIM_STATE_READY;",
    ):
        assert tm_needle in p0001, f"missing consolidated Telephony/Subscription hook in 0001: {tm_needle}"
    assert 'DarkLorProfileCache.telephony("EID"' in p0003


def test_ws5_ram_storage_mac_redaction_gsf_sensors_input_and_battery_hardening():
    p0001 = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")
    p0002 = _patch("frameworks_base", "0002-darklor-settings-adb-hide-and-ssaid.patch")
    p0004 = _patch("frameworks_base", "0004-darklor-sensors-battery-pm-hide.patch")
    wifi = _patch("packages_modules_Wifi", "0001-darklor-wifi-identity-and-scan-results.patch")
    bt = _patch("packages_modules_Bluetooth", "0001-darklor-bluetooth-identity.patch")

    # 1. os.version reflection on Properties.defaults at top of configureProcess(), isolated UIDs, 64-bit ABI, initial SDK clamp
    cfg_idx = p0001.index("public static void configureProcess(String processName, boolean isSystemApp)")
    cfg_end = p0001.index("\n+    }", cfg_idx)
    cfg_body = p0001[cfg_idx:cfg_end]
    assert "KERNEL_RELEASE" in cfg_body
    assert "skipOsVersion" in cfg_body
    assert cfg_body.index("KERNEL_RELEASE") < cfg_body.index("if (usePifSplit)")
    assert '"os.version"' in p0001
    assert '"defaults"' in p0001
    assert "Process.isIsolated(Process.myUid())" in cfg_body
    assert "DEVICE_INITIAL_SDK_INT" in p0001
    assert "MEDIA_PERFORMANCE_CLASS" in p0001
    assert "SUPPORTED_32_BIT_ABIS" in p0001

    # 2. GSF gservices android_id (excluding ALL com.google.* processes incl. com.google.process.gapps/.gservices!) + screen_off_timeout masking
    assert '"com.google.android.gsf.gservices".equals(authority)' in p0002
    assert "wrapDarkLorGsfGservicesCursor(" in p0002
    assert "DarkLorProfileCache.isGsfIdSpoofAllowed()" in p0002
    gsf_idx = p0001.index("public static boolean isGsfIdSpoofAllowed()")
    gsf_end = p0001.index("\n+    }", gsf_idx)
    gsf_body = p0001[gsf_idx:gsf_end]
    assert '"com.google."' in gsf_body or "com.google.process." in gsf_body
    assert '"screen_off_timeout".equals(name)' in p0002
    assert 'return "60000";' in p0002

    # 3. ActivityManagerService RAM + StorageStatsService storage + MAX86915 hidden on Samsung + TMD4906 kept + Input/IME + StrongBox/eUICC features
    for needle4 in (
        "ActivityManagerService.java",
        "DarkLorProfileCache.hardwareMemTotalMb(",
        "StorageStatsService.java",
        "DarkLorProfileCache.hardwareStorageTotalGb(",
        "!DarkLorProfileCache.isS9HardwareTarget()",
        "TYPE_LIGHT:",
        "TYPE_PROXIMITY:",
        "DarkLorProfileCache.batteryDrainDeciPctPerHour(",
        "InputMethodManagerService.java",
        '"com.android.adbkeyboard".equals(pkg)',
        "InputDevice.java",
        '"goodix_ts"',
        "FEATURE_TELEPHONY_EUICC",
        "FEATURE_STRONGBOX_KEYSTORE",
    ):
        assert needle4 in p0004, f"0004 missing WS5 hardening: {needle4}"

    # 4. Stock Android 13 02:00:00:00:00:00 MAC redaction for unprivileged 3P apps in Wifi & Bluetooth
    assert "REDACT_FOR_LOCAL_MAC_ADDRESS" in wifi
    assert "info.setMacAddress(WifiInfo.DEFAULT_MAC_ADDRESS);" in wifi
    assert "WIFI_STANDARD_11AX" in wifi
    assert "Manifest.permission.LOCAL_MAC_ADDRESS" in bt
    assert "return BluetoothAdapter.DEFAULT_MAC_ADDRESS;" in bt


def test_sensors_battery_and_computer_engine_pm_hooks_are_real():
    p = _patch("frameworks_base", "0004-darklor-sensors-battery-pm-hide.patch")
    assert "DarkLorSensorHooks.java" not in p
    for needle in (
        "core/java/android/hardware/Sensor.java",
        "core/java/android/hardware/SystemSensorManager.java",
        "applyDarkLorSpoof()",
        "resolveDarkLorVendor()",
        "DarkLorProfileCache.sensorVendor(",
        "Process.myUid() < Process.FIRST_APPLICATION_UID",
        "mVendor = mapped;",
        "BatteryService.java",
        "DarkLorProfileCache.batteryLevel(",
        "DarkLorProfileCache.batteryTemperature(",
        "DarkLorProfileCache.batteryVoltageMv(",
        "DarkLorProfileCache.batteryHideCharging()",
        "ComputerEngine.java",
        "DarkLorProfileCache.isHiddenPackage(ps.getPackageName())",
        "DarkLorProfileCache.isHiddenPackage(info.activityInfo.packageName)",
        "PackageManagerService.java",
    ):
        assert needle in p, f"missing Sensor/Battery/PM hook: {needle}"


def test_opt_telephony_hooks_phone_sub_info_and_subscription_controller():
    p = _patch("frameworks_opt_telephony", "0001-darklor-telephony-sim-cellinfo.patch")
    for needle in (
        "PhoneSubInfoController.java",
        "SubscriptionController.java",
        "DarkLorTelephonyIdentity.java",
        "DarkLorProfileCache.telephony(",
        "getDeviceIdForPhone(",
        "getImeiForSubscriber(",
        '"getSubscriberIdForSubscriber"',
        "DarkLorTelephonyIdentity.imsi(",
        "getIccSerialNumberForSubscriber(",
        "getLine1NumberForSubscriber(",
        "getMsisdnForSubscriber(",
        "getActiveSubscriptionInfoList(",
        "getSimStateForSlotIndex(",
        "buildSyntheticSubscriptionInfoList()",
        "buildSyntheticCellInfoLte()",
        "TelephonyManager.SIM_STATE_READY",
    ):
        assert needle in p, f"missing opt/telephony hook: {needle}"


def test_packages_modules_wifi_and_bluetooth_real_hooks():
    wifi = _patch("packages_modules_Wifi", "0001-darklor-wifi-identity-and-scan-results.patch")
    for needle in (
        "framework/java/android/net/wifi/WifiInfo.java",
        "framework/java/android/net/wifi/DarkLorWifiBridge.java",
        "service/java/com/android/server/wifi/WifiServiceImpl.java",
        "service/java/com/android/server/wifi/DarkLorWifiServiceBridge.java",
        "com.android.internal.os.DarkLorProfileCache",
        "DarkLorWifiBridge.wifiSsid(",
        "DarkLorWifiBridge.wifiBssid(",
        "DarkLorWifiBridge.wifiMac(",
        "DarkLorWifiServiceBridge.applyToWifiInfo(",
        "DarkLorWifiServiceBridge.buildSyntheticScanResults()",
        "getScanResults(",
        "getMatchingScanResults(",
    ):
        assert needle in wifi, f"missing Wifi module hook: {needle}"

    bt = _patch("packages_modules_Bluetooth", "0001-darklor-bluetooth-identity.patch")
    for needle in (
        "framework/java/android/bluetooth/BluetoothAdapter.java",
        "framework/java/android/bluetooth/DarkLorBluetoothBridge.java",
        "service/java/com/android/server/bluetooth/BluetoothManagerService.java",
        "service/java/com/android/server/bluetooth/DarkLorBluetoothServiceBridge.java",
        "com.android.internal.os.DarkLorProfileCache",
        "DarkLorBluetoothBridge.bluetoothMac(",
        "DarkLorBluetoothBridge.bluetoothName(",
        "DarkLorBluetoothServiceBridge.bluetoothMac(",
        "DarkLorBluetoothServiceBridge.bluetoothName(",
    ):
        assert needle in bt, f"missing Bluetooth module hook: {needle}"


def test_build_and_sdk_never_spoofed_in_zygote_system_server_or_core_system_apps():
    p = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")
    # preloadInZygote must only preload maps and never mutate Build.* or SDK_INT in Zygote.
    preload_start = p.index("public static void preloadInZygote()")
    preload_end = p.index("\n+    }", preload_start)
    preload_body = p[preload_start:preload_end]
    assert "applyMapToBuildFields(" not in preload_body

    # ActivityThread must pass system-app status into DarkLorProfileCache.configureProcess.
    assert "data.appInfo.isSystemApp() || data.appInfo.isUpdatedSystemApp()" in p
    assert "public static void configureProcess(String processName, boolean isSystemApp)" in p

    # buildString/buildSdkInt/buildLong/buildSerial must gate on sAllowBuildSpoof / isAppUid()+sAllowSdkOverride.
    for guard in (
        "if (!sAllowBuildSpoof)",
        "if (!isAppUid() || !sAllowSdkOverride)",
        "resolveSdkInt(",
        "if (allowSdkOverride && isAppUid())",
    ):
        assert guard in p, f"missing boot-safe guard in 0001: {guard}"


def test_settings_about_phone_gets_build_spoof_with_sdk_pinned_to_33():
    p = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")
    assert 'private static final String SETTINGS_PROCESS = "com.android.settings";' in p
    assert "SETTINGS_PROCESS.equals(sProcessName)" in p
    settings_idx = p.index("if (isSettingsProcess)")
    settings_end = p.index("} else if (!isAppUid())", settings_idx)
    settings_branch = p[settings_idx:settings_end]
    assert "sAllowBuildSpoof = true;" in settings_branch
    assert "sAllowSdkOverride = false;" in settings_branch
    assert "buildToApply = sProfile;" in settings_branch
    assert "allowSdkOverride = false;" in settings_branch

    # applyMapToBuildFields must update all Settings -> About phone Build.* fields while keeping
    # SDK_INT strictly gated to allowSdkOverride && isAppUid().
    apply_idx = p.index("private static void applyMapToBuildFields(")
    apply_end = p.index("\n+    }", apply_idx)
    apply_body = p[apply_idx:apply_end]
    assert "!sAllowBuildSpoof" in apply_body
    for field_name in (
        '"RELEASE"',
        '"RELEASE_OR_CODENAME"',
        '"RELEASE_OR_PREVIEW_DISPLAY"',
        '"SECURITY_PATCH"',
        '"MODEL"',
        '"BRAND"',
        '"MANUFACTURER"',
        '"DEVICE"',
        '"BOARD"',
        '"HARDWARE"',
        '"FINGERPRINT"',
        '"DISPLAY"',
        '"ID"',
        '"INCREMENTAL"',
        '"BOOTLOADER"',
    ):
        assert field_name in apply_body, f"missing About Phone Build field in applyMapToBuildFields: {field_name}"
    assert "if (allowSdkOverride && isAppUid())" in apply_body


def test_computer_engine_never_filters_system_or_platform_apps_from_lineage_providers():
    p = _patch("frameworks_base", "0004-darklor-sensors-battery-pm-hide.patch")
    for needle in (
        "private boolean isDarkLorUntrustedCaller(int callingUid)",
        "mSettings.getSettingBase(appId)",
        "callingSetting instanceof PackageStateInternal",
        "callingSetting instanceof SharedUserSetting",
        "!callingPs.isSystem()",
        "member != null && member.isSystem()",
        "isDarkLorUntrustedCaller(filterCallingUid)",
        "isDarkLorUntrustedCaller(callingUid)",
        "snapshot.shouldFilterApplication(",
    ):
        assert needle in p, f"missing system-caller exemption in 0004: {needle}"


def test_settings_battery_and_sensor_boot_safety_hardening():
    p0002 = _patch("frameworks_base", "0002-darklor-settings-adb-hide-and-ssaid.patch")
    assert "settingsState.getNullSetting()" in p0002
    assert "settingsState.new Setting(base)" in p0002
    assert "new Setting(name, overrideValue, false, callingPackage, null)" not in p0002

    p0004 = _patch("frameworks_base", "0004-darklor-sensors-battery-pm-hide.patch")
    assert "Math.max(5, Math.min(100, spoofBatteryLevel))" in p0004
    assert "Math.max(150, Math.min(450, spoofBatteryTemp))" in p0004
    assert "Matcher.quoteReplacement(mapped)" in p0004


def test_gms_unstable_uses_certified_pif_fallback_and_droidguard_keystore_hook():
    p = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")

    # keybox presence is recorded once in Zygote (preloadInZygoteLocked), never touched in app runtime.
    assert 'private static final String KEYBOX_PATH = "/cache/darklor/keybox.xml";' in p
    preload_locked_idx = p.index("private static void preloadInZygoteLocked()")
    preload_locked_end = p.index("\n+    }", preload_locked_idx)
    preload_locked_body = p[preload_locked_idx:preload_locked_end]
    assert "sHasKeybox = new File(KEYBOX_PATH).isFile();" in preload_locked_body

    # com.google.android.gms.unstable must NEVER merge uncertified synthetic sProfile (profile.kv).
    cfg_idx = p.index("void configureProcess(")
    cfg_end = p.index("\n+    }", cfg_idx)
    cfg_body = p[cfg_idx:cfg_end]
    assert "buildGmsUnstablePifMap(" in cfg_body
    assert "new HashMap<>(sProfile)" not in cfg_body
    assert "new File(KEYBOX_PATH)" not in cfg_body

    # Certified stock fallback values must be present for when pif.json is absent.
    for needle in (
        "samsung/star2ltexx/star2lte:10/QP1A.190711.020/G965FXXUHFVK1:user/release-keys",
        '"SM-G965F"',
        '"star2lte"',
        '"star2ltexx"',
        '"QP1A.190711.020"',
        '"G965FXXUHFVK1"',
        '"2022-03-01"',
        '"PROP_RO_PRODUCT_FIRST_API_LEVEL", "26"',
        '"samsungexynos9810"',
        '"exynos9810"',
    ):
        assert needle in p, f"missing certified fallback field in 0001: {needle}"

    # DroidGuard KeyStore attestation fallback hook must gate on GMS_UNSTABLE + (!sHasKeybox || isVendingSdk32Active()) + stack trace.
    block_idx = p.index("public static boolean shouldBlockDroidGuardAttestation()")
    block_end = p.index("\n+    }", block_idx)
    block_body = p[block_idx:block_end]
    assert "!GMS_UNSTABLE.equals(sProcessName) || (sHasKeybox && !isVendingSdk32Active())" in block_body
    assert "Thread.currentThread().getStackTrace()" in block_body
    assert '"DroidGuard"' in block_body
    assert '"droidguard"' in block_body
    assert "new File(" not in block_body

    # AndroidKeyStoreSpi.engineGetCertificateChain must invoke the hook and throw UnsupportedOperationException.
    assert "diff --git a/keystore/java/android/security/keystore2/AndroidKeyStoreSpi.java" in p
    assert "com.android.internal.os.DarkLorProfileCache.shouldBlockDroidGuardAttestation()" in p
    assert "throw new UnsupportedOperationException();" in p


def test_vending_sdk32_and_spoof_vending_finger_keyboxless_integrity():
    p = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")

    # pif.json toggles parsed case-insensitively in Zygote preload (incl. unquoted JSON booleans).
    assert "private static final int VENDING_SPOOF_SDK_INT = 32;" in p
    assert 'jsonStringAnyIgnoreCase(pifJson, "spoofVendingSdk", "spoof_vending_sdk")' in p
    assert 'jsonStringAnyIgnoreCase(pifJson, "spoofVendingFinger", "spoof_vending_finger")' in p
    assert "Character.isLetterOrDigit(json.charAt(end))" in p

    # Tri-state formula: true when !sHasKeybox or explicit true (1), false when explicit false (0).
    vending_fn_idx = p.index("private static boolean isVendingSdk32Active()")
    vending_fn_end = p.index("\n+    }", vending_fn_idx)
    vending_fn_body = p[vending_fn_idx:vending_fn_end]
    assert "if (sPifSpoofVendingSdk == 0)" in vending_fn_body
    assert "return !sHasKeybox || sPifSpoofVendingSdk == 1;" in vending_fn_body

    # com.android.vending pins SDK_INT strictly to 32 (never < 32), even if profile.kv is empty,
    # while non-unstable GMS, Settings, SystemUI, and system_server stay pinned at 33.
    cfg_idx = p.index("void configureProcess(")
    cfg_end = p.index("\n+    }", cfg_idx)
    cfg_body = p[cfg_idx:cfg_end]
    assert "else if (isPlayStore)" in cfg_body
    assert "vendingSdk32 ? VENDING_SPOOF_SDK_INT : 0" in cfg_body
    assert "sPifSpoofVendingFinger" in cfg_body
    assert "if (fixedSdkToApply > 0 && isAppUid())" in cfg_body
    assert "else if (isGmsProcess)" in cfg_body

    # buildSdkInt must return sFixedSdkOverride (32) when set for com.android.vending.
    sdk_idx = p.index("public static int buildSdkInt(int fallback)")
    sdk_end = p.index("\n+    }", sdk_idx)
    sdk_body = p[sdk_idx:sdk_end]
    assert "if (sFixedSdkOverride > 0)" in sdk_body


def test_pif_split_skips_abi_and_mpc_and_modern_samsung_hides_s9_custom_sensors():
    p0001 = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")
    p0004 = _patch("frameworks_base", "0004-darklor-sensors-battery-pm-hide.patch")

    # gms.unstable and spoofVendingFinger Play Store must skip applyAbiFields and
    # MEDIA_PERFORMANCE_CLASS in pif_split (86bf036 Java-vs-Bionic ABI parity), and must
    # never clamp DEVICE_INITIAL_SDK_INT to 33 even in unified_strict mode.
    apply_idx = p0001.index("private static void applyMapToBuildFields(")
    apply_end = p0001.index("\n+    }", apply_idx)
    apply_body = p0001[apply_idx:apply_end]
    assert "!GMS_UNSTABLE.equals(sProcessName) && !isPlayStoreWithPifFinger()" in apply_body
    assert "if (!isPifSplitIsolatedIdentityProcess())" in apply_body
    assert "isPifSplitIsolatedIdentityProcess()" in p0001

    # Modern Samsung targets (SM-S911B S23/S24/S25) must hide S9-only mType >= 65536 sensors
    # (TMD4906 RGB IR, SContext) and spoof sensor/input names; only literal S9 hardware keeps them.
    hide_idx = p0004.index("boolean shouldHideForDarkLor()")
    hide_end = p0004.index("\n+    }", hide_idx)
    hide_body = p0004[hide_idx:hide_end]
    assert "if (DarkLorProfileCache.isS9HardwareTarget())" in hide_body
    assert "if (DarkLorProfileCache.isSamsungTarget())" not in hide_body
    assert "if (!DarkLorProfileCache.isS9HardwareTarget())" in p0004


def test_pm_hiding_applies_to_google_integrity_callers_and_all_darklor_packages():
    p0001 = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")
    p0004 = _patch("frameworks_base", "0004-darklor-sensors-battery-pm-hide.patch")
    assert 'packageName.startsWith("com.darklor.")' in p0001
    assert "public static boolean isGoogleIntegrityCaller(String packageName)" in p0001
    assert "DarkLorProfileCache.isGoogleIntegrityCaller(callingPs.getPackageName())" in p0004
    assert "DarkLorProfileCache.isGoogleIntegrityCaller(member.getPackageName())" in p0004
    assert "DarkLorProfileCache.isGoogleIntegrityCaller(pkg)" in p0004






