from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
PATCHES = ROOT / "patches"


def _patch(*parts):
    return (PATCHES / Path(*parts)).read_text(encoding="utf-8")


def test_0001_unified_vs_pif_split_contract_for_gms_unstable_and_vending():
    p = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")

    # Preload forcePifWithKeybox / force_pif_with_keybox in Zygote without app disk I/O.
    preload_idx = p.index("private static void preloadInZygoteLocked()")
    preload_end = p.index("\n+    }", preload_idx)
    preload_body = p[preload_idx:preload_end]
    assert 'jsonStringAnyIgnoreCase(pifJson, "forcePifWithKeybox", "force_pif_with_keybox")' in preload_body
    assert "sHasKeybox = new File(KEYBOX_PATH).isFile();" in preload_body

    # shouldUsePifSplitLocked matches cross-layer contract: false (unified) when keybox present,
    # valid :user/release-keys BUILD_FINGERPRINT, mode != pif_split, !forcePifWithKeybox, and
    # either mode == unified_strict or BUILD_SDK == 33 (auto pif_split when BUILD_SDK != 33).
    fn_idx = p.index("private static boolean shouldUsePifSplitLocked()")
    fn_end = p.index("\n+    }", fn_idx)
    fn_body = p[fn_idx:fn_end]
    assert "if (!sHasKeybox || sPifForceWithKeybox)" in fn_body
    assert "if (!hasValidReleaseFingerprint(sProfile))" in fn_body
    assert '"INTEGRITY_IDENTITY_MODE"' in fn_body
    assert '"pif_split".equalsIgnoreCase(' in fn_body
    assert '"unified_strict".equalsIgnoreCase(' in fn_body
    assert '"BUILD_SDK"' in fn_body
    assert "configuredSdk != 33" in fn_body
    assert ':user/release-keys' in p

    # configureProcess gates BOTH gms.unstable and com.android.vending PIF overwrite AND
    # vendingSdk32 behind usePifSplit, so unified mode keeps profile.kv + SDK_INT=33 even if
    # leftover pif.json has spoofVendingFinger=true or spoofVendingSdk=true.
    cfg_idx = p.index("void configureProcess(")
    cfg_end = p.index("\n+    }", cfg_idx)
    cfg_body = p[cfg_idx:cfg_end]
    assert "final boolean usePifSplit = shouldUsePifSplitLocked();" in cfg_body
    assert "final boolean vendingSdk32 = usePifSplit && isVendingSdk32Active();" in cfg_body
    assert "if (usePifSplit)" in cfg_body
    assert "new HashMap<>(sProfile)" not in cfg_body

    # shouldBlockDroidGuardAttestation must never block Keybox attestation in unified mode
    # even when leftover pif.json sets spoofVendingSdk=true.
    block_idx = p.index("public static boolean shouldBlockDroidGuardAttestation()")
    block_end = p.index("\n+    }", block_idx)
    block_body = p[block_idx:block_end]
    assert "!GMS_UNSTABLE.equals(sProcessName) || (sHasKeybox && !isVendingSdk32Active())" in block_body
    assert "if (!shouldUsePifSplitLocked())" in block_body


def test_0001_pif_split_clears_soc_and_hardware_leaks_in_build_gms_unstable_pif_map():
    p = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")

    # parsePifMap accepts explicit optional SoC/board/platform keys from pif.json.
    for needle in (
        '"BUILD_SOC_MANUFACTURER"',
        '"soc_manufacturer", "SOC_MANUFACTURER", "socManufacturer"',
        '"BUILD_SOC_MODEL"',
        '"soc_model", "SOC_MODEL", "socModel"',
        '"BUILD_PLATFORM"',
    ):
        assert needle in p, f"missing parsePifMap key in 0001: {needle}"

    # buildCertifiedFallbackPifMap matches 7518d45: keeps stock hardware/board fallback without
    # injecting synthetic BUILD_SOC_MANUFACTURER / BUILD_SOC_MODEL entries.
    fb_idx = p.index("private static Map<String, String> buildCertifiedFallbackPifMap()")
    fb_end = p.index("\n+    }", fb_idx)
    fb_body = p[fb_idx:fb_end]
    assert '"BUILD_HARDWARE", "samsungexynos9810"' in fb_body
    assert '"BUILD_BOARD", "exynos9810"' in fb_body
    assert '"BUILD_SOC_MANUFACTURER"' not in fb_body
    assert '"BUILD_SOC_MODEL"' not in fb_body

    # buildGmsUnstablePifMap restores 7518d45 / PlayIntegrityFork behavior: NEVER fabricates
    # BUILD_SOC_MODEL / BUILD_SOC_MANUFACTURER / BUILD_HARDWARE / BUILD_BOARD from device/board/brand,
    # and only applies explicit pif.json fields via certified.putAll(preloadedPif).
    pif_idx = p.index("private static Map<String, String> buildGmsUnstablePifMap(")
    pif_end = p.index("\n+    }", pif_idx)
    pif_body = p[pif_idx:pif_end]
    assert "certified.putAll(preloadedPif);" in pif_body
    assert "resolvedBoard" not in pif_body
    assert "resolvedDevice" not in pif_body
    assert "resolvedManufacturer" not in pif_body
    assert '"BUILD_SOC_MODEL"' not in pif_body
    assert '"BUILD_SOC_MANUFACTURER"' not in pif_body
    assert '"BUILD_HARDWARE"' not in pif_body
    assert '"BUILD_BOARD"' not in pif_body

    # Package-aware device_name / bluetooth_name helpers retain sPifModel across configureProcess()
    # so system_server (SettingsProvider) stays coherent in pif_split mode.
    assert "private static volatile String sPifModel" in p
    preload_idx = p.index("private static void preloadInZygoteLocked()")
    preload_end = p.index("\n+    }", preload_idx)
    preload_body = p[preload_idx:preload_end]
    assert "sPifModel =" in preload_body
    assert "public static String deviceNameForPackage(String packageName, String fallback)" in p
    assert "public static String bluetoothNameForPackage(String packageName, String fallback)" in p


def test_0001_java_sdk_allowlist_and_device_name_and_sensor_name_helpers():
    p = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")

    # BUILD_JAVA_SDK_ALLOWLIST allows configured > MAX_SDK_INT ONLY for explicitly allowlisted
    # app processes, never for GMS, Play Store, or UID < 10000.
    allow_idx = p.index("private static boolean isJavaSdkAllowlisted(")
    allow_end = p.index("\n+    }", allow_idx)
    allow_body = p[allow_idx:allow_end]
    assert "!isAppUid()" in allow_body
    assert "sProcessName.startsWith(GMS_PREFIX)" in allow_body
    assert "PLAY_STORE.equals(sProcessName)" in allow_body
    assert '"BUILD_JAVA_SDK_ALLOWLIST"' in allow_body

    res_idx = p.index("private static int resolveSdkInt(")
    res_end = p.index("\n+    }", res_idx)
    res_body = p[res_idx:res_end]
    assert "configured > MAX_SDK_INT && isJavaSdkAllowlisted(values)" in res_body
    assert "return configured;" in res_body
    assert "Math.min(33, MAX_SDK_INT)" in res_body
    assert "SDK_INT > 33" not in p

    # deviceName() reads IDENTIFIERS_DEVICE_NAME with BUILD_MODEL fallback.
    dev_idx = p.index("public static String deviceName(String fallback)")
    dev_end = p.index("\n+    }", dev_idx)
    dev_body = p[dev_idx:dev_end]
    assert '"IDENTIFIERS_DEVICE_NAME"' in dev_body
    assert '"BUILD_MODEL"' in dev_body

    # sensorName() reads HARDWARE_SENSOR_NAME_MAP.
    sn_idx = p.index("public static String sensorName(String sensorKey, String fallback)")
    sn_end = p.index("\n+    }", sn_idx)
    sn_body = p[sn_idx:sn_end]
    assert '"HARDWARE_SENSOR_NAME_MAP"' in sn_body


def test_0002_settings_provider_spoofs_device_name_bluetooth_name_and_hidden_settings():
    p = _patch("frameworks_base", "0002-darklor-settings-adb-hide-and-ssaid.patch")

    for needle in (
        "static String resolveSpoofedGlobalSetting(String name, String callingPackage)",
        "static String resolveSpoofedSecureSetting(String name, String callingPackage)",
        '"device_name".equals(name)',
        'DarkLorProfileCache.deviceNameForPackage(callingPackage, "")',
        '"bluetooth_name".equals(name)',
        "DarkLorProfileCache.bluetoothNameForPackage(",
        '"stay_on_while_plugged_in".equals(name)',
        '"ID_HIDE_DEV_OPTIONS"',
        "DarkLorSettingsHooks.isHiddenSetting(name)",
    ):
        assert needle in p, f"missing Settings hook in 0002: {needle}"

    # Both single-get and cursor-query paths in SettingsProvider.java must call the resolvers
    # with callingPackage gated by DarkLorSettingsHooks.isCallerAppUid().
    sp_start = p.index("diff --git a/packages/SettingsProvider/src/com/android/providers/settings/SettingsProvider.java")
    next_diff = p.find("\ndiff --git ", sp_start + 1)
    sp_diff = p[sp_start:] if next_diff == -1 else p[sp_start:next_diff]
    assert sp_diff.count("DarkLorSettingsHooks.resolveSpoofedGlobalSetting(name, callingPackage)") == 2
    assert sp_diff.count("DarkLorSettingsHooks.resolveSpoofedSecureSetting(name, callingPackage)") == 2
    assert sp_diff.count("DarkLorSettingsHooks.isCallerAppUid()") == 4


def test_0002_settings_provider_passes_calling_package_for_pif_split_coherence():
    p = _patch("frameworks_base", "0002-darklor-settings-adb-hide-and-ssaid.patch")
    assert "static String resolveSpoofedGlobalSetting(String name, String callingPackage)" in p
    assert "static String resolveSpoofedSecureSetting(String name, String callingPackage)" in p
    assert "DarkLorProfileCache.deviceNameForPackage(callingPackage," in p
    assert "DarkLorProfileCache.bluetoothNameForPackage(" in p
    sp_start = p.index("diff --git a/packages/SettingsProvider/src/com/android/providers/settings/SettingsProvider.java")
    sp_diff = p[sp_start:]
    assert sp_diff.count("final String callingPackage = getCallingPackage();") == 4


def test_telephony_patches_spoof_sim_carrier_id_and_gid1():
    p_base = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")
    p_tel = _patch("frameworks_opt_telephony", "0001-darklor-telephony-sim-cellinfo.patch")

    # DarkLorProfileCache.simCarrierId reads TELEPHONY_CARRIER_ID with MCC/MNC fallback table.
    assert "public static int simCarrierId(int fallback)" in p_base
    cid_idx = p_base.index("public static int simCarrierId(int fallback)")
    cid_end = p_base.index("\n+    }", cid_idx)
    cid_body = p_base[cid_idx:cid_end]
    for needle in (
        '"CARRIER_ID"',
        '"OPERATOR_NUMERIC"',
        '"45204"', "1989",
        '"45202"', "1990",
        '"45201"', "1991",
        '"311480"', '"311284"', "1839",
        '"310260"', "1187",
        '"310410"', "1",
        '"23415"', "29",
        '"26201"', "3",
        '"44010"', "1506",
        '"45005"', "1892",
    ):
        assert needle in cid_body, f"simCarrierId missing {needle}"

    # TelephonyManager.getSimCarrierId() + companion getters in 0001 return spoofed carrier ID.
    assert "diff --git a/telephony/java/android/telephony/TelephonyManager.java" in p_base
    tm_diff = p_base[p_base.index("diff --git a/telephony/java/android/telephony/TelephonyManager.java"):]
    for needle in (
        "public int getSimCarrierId()",
        "public @Nullable CharSequence getSimCarrierIdName()",
        "public int getSimSpecificCarrierId()",
        "public int getCarrierIdFromSimMccMnc()",
        "DarkLorProfileCache.simCarrierId(UNKNOWN_CARRIER_ID)",
    ):
        assert needle in tm_diff, f"TelephonyManager carrier ID hook missing {needle}"

    # opt/telephony exposes carrierId(), gid1(), passes carrierId() into SubscriptionInfo,
    # and hooks PhoneSubInfoController.getGroupIdLevel1ForSubscriber.
    assert "static int carrierId()" in p_tel
    assert "static String gid1(String fallback)" in p_tel
    assert "carrierId()," in p_tel
    assert "SubscriptionManager.PROFILE_CLASS_UNSET" in p_tel
    assert "getGroupIdLevel1ForSubscriber" in p_tel
    assert "DarkLorTelephonyIdentity.gid1(null)" in p_tel
    assert "TelephonyPermissions.checkCallingOrSelfReadPhoneState(" in p_tel


def test_gsf_partner_client_id_hook_in_0001_and_0002_content_resolver():
    p0001 = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")
    p0002 = _patch("frameworks_base", "0002-darklor-settings-adb-hide-and-ssaid.patch")

    # 0001 exposes public isAppUid() and clientIdBase(fallback) reading
    # PROP_RO_COM_GOOGLE_CLIENTIDBASE with "android-" + lowercase BUILD_BRAND fallback.
    assert "public static boolean isAppUid()" in p0001
    assert "public static String clientIdBase(String fallback)" in p0001
    cid_idx = p0001.index("public static String clientIdBase(String fallback)")
    cid_end = p0001.index("\n+    }", cid_idx)
    cid_body = p0001[cid_idx:cid_end]
    assert '"PROP_RO_COM_GOOGLE_CLIENTIDBASE"' in cid_body
    assert '"BUILD_BRAND"' in cid_body
    assert '"android-"' in cid_body
    assert "toLowerCase(Locale.ROOT)" in cid_body

    # 0002 hooks ContentResolver.query(Uri, String[], Bundle, CancellationSignal) to wrap
    # content://com.google.settings/partner cursors for app UIDs and override only client_id.
    cr_start = p0002.index("diff --git a/core/java/android/content/ContentResolver.java")
    cr_end = p0002.index("\ndiff --git ", cr_start + 1)
    cr_diff = p0002[cr_start:cr_end]
    for needle in (
        "wrapDarkLorGsfPartnerCursor(",
        '"com.google.settings".equals(uri.getAuthority())',
        'path.startsWith("/partner")',
        "DarkLorProfileCache.isAppUid()",
        'DarkLorProfileCache.clientIdBase("")',
        "CursorWrapper",
        "public String getString(int columnIndex)",
        '"client_id".equals(super.getString(nameIdx))',
        "QUERY_ARG_SQL_SELECTION",
        "QUERY_ARG_SQL_SELECTION_ARGS",
        '"name=?"',
        '"name=\'client_id\'"',
        '"/partner/client_id"',
    ):
        assert needle in cr_diff, f"ContentResolver GSF partner hook missing {needle}"


def test_0004_sensor_remaps_mname_on_non_samsung_targets_to_strip_s9_models():
    p = _patch("frameworks_base", "0004-darklor-sensors-battery-pm-hide.patch")

    sensor_start = p.index("diff --git a/core/java/android/hardware/Sensor.java")
    sensor_end = p.index("diff --git a/core/java/android/hardware/SystemSensorManager.java")
    sensor_diff = p[sensor_start:sensor_end]

    for needle in (
        "private String resolveDarkLorName()",
        "DarkLorProfileCache.sensorName(",
        "DarkLorProfileCache.isSamsungTarget()",
        "canonicalSensorDisplayName(mType)",
        '"Accelerometer"',
        '"Gyroscope"',
        '"Magnetometer"',
        '"Light Sensor"',
        '"Proximity Sensor"',
        '"Barometer"',
        '"Gravity Sensor"',
        '"Linear Acceleration Sensor"',
        '"Rotation Vector Sensor"',
        '"Game Rotation Vector"',
        '"Step Detector"',
        '"Step Counter"',
        '"Significant Motion"',
        "lsm6dsl",
        "ak09916",
        "lps22hd",
        "tmd4906",
    ):
        assert needle in sensor_diff, f"missing Sensor.java mName normalization in 0004: {needle}"


def test_0001_and_0004_gsf_spoof_and_pixel_experience_features():
    p0001 = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")
    for needle in (
        'private static final String GSF_PREFIX = "com.google.android.gsf";',
        "sProcessName.startsWith(GSF_PREFIX)",
        '"com.google.android.feature.PIXEL_EXPERIENCE"',
        '"com.google.android.feature.PIXEL_2026_EXPERIENCE"',
        '"com.google.android.feature.PIXEL_2026_MIDYEAR_EXPERIENCE"',
        "public static boolean isPixelTarget()",
        "public static boolean isPixelFeatureEligibleCaller(String packageName)",
        "public static boolean isSpoofedPixelFeature(String featureName)",
        "public static String[] getSpoofedPixelFeatures()",
    ):
        assert needle in p0001, f"0001 missing {needle}"

    p0004 = _patch("frameworks_base", "0004-darklor-sensors-battery-pm-hide.patch")
    for needle in (
        "DarkLorProfileCache.isSpoofedPixelFeature(name)",
        "isDarkLorPixelFeatureCaller(callingUid)",
        "DarkLorProfileCache.getSpoofedPixelFeatures()",
        "isDarkLorUntrustedFeatureCaller(callingUid)",
    ):
        assert needle in p0004, f"0004 missing {needle}"


def test_tproxy_sni_sniffing_and_netutils_wrapper_avc_cleanup():
    tproxy_src = (ROOT / "vendor" / "darklor" / "tproxy" / "hev_socks5_tproxy.cpp").read_text(encoding="utf-8")
    for needle in ("ParseTlsSni", "ParseHttpHost", "0x03", "CONNECT "):
        assert needle in tproxy_src, f"hev_socks5_tproxy.cpp missing {needle}"

    exec_src = (ROOT / "vendor" / "darklor" / "daemon" / "src" / "process_exec.cpp").read_text(encoding="utf-8")
    assert '::chdir("/")' in exec_src

    te_src = (ROOT / "vendor" / "darklor" / "sepolicy" / "private" / "darklord.te").read_text(encoding="utf-8")
    assert "dontaudit netutils_wrapper cache_file:dir search;" in te_src


def test_0001_and_0004_non_pixel_feature_hiding_and_http_agent_sync():
    p0001 = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")
    assert "public static boolean isPixelExclusiveFeature(String featureName)" in p0001
    assert '"com.google.android.feature.GOOGLE_EXPERIENCE".equals(featureName)' in p0001
    assert '"com.google.android.apps.dialer.SUPPORTED".equals(featureName)' in p0001
    assert "private static void updateHttpAgentProperty(Map<String, String> values)" in p0001
    assert 'System.setProperty("http.agent"' in p0001

    p0004 = _patch("frameworks_base", "0004-darklor-sensors-battery-pm-hide.patch")
    assert "!DarkLorProfileCache.isPixelTarget()\n+                && DarkLorProfileCache.isPixelExclusiveFeature(name)" in p0004
    assert "DarkLorProfileCache.isPixelExclusiveFeature(feat.name)" in p0004

