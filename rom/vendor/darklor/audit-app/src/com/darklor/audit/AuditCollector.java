package com.darklor.audit;

import android.app.ActivityManager;
import android.app.usage.StorageStatsManager;
import android.bluetooth.BluetoothAdapter;
import android.content.ContentResolver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.pm.FeatureInfo;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.database.Cursor;
import android.hardware.Sensor;
import android.hardware.SensorManager;
import android.location.LocationManager;
import android.media.MediaCodec;
import android.media.MediaCodecInfo;
import android.media.MediaCodecList;
import android.media.MediaDrm;
import android.net.ConnectivityManager;
import android.net.LinkProperties;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.Uri;
import android.net.wifi.WifiInfo;
import android.net.wifi.WifiManager;
import android.os.BatteryManager;
import android.os.Build;
import android.os.Environment;
import android.os.Process;
import android.os.StatFs;
import android.os.storage.StorageManager;
import android.provider.Settings;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.telephony.SubscriptionManager;
import android.telephony.TelephonyManager;
import android.telephony.euicc.EuiccManager;
import android.util.Base64;
import android.view.InputDevice;
import android.view.inputmethod.InputMethodInfo;
import android.view.inputmethod.InputMethodManager;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.lang.reflect.Field;
import java.lang.reflect.Method;
import java.net.InetAddress;
import java.net.NetworkInterface;
import java.nio.charset.StandardCharsets;
import java.security.KeyPairGenerator;
import java.security.KeyStore;
import java.security.cert.Certificate;
import java.security.spec.ECGenParameterSpec;
import java.util.Arrays;
import java.util.Collections;
import java.util.Enumeration;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.TimeUnit;
import java.util.regex.Pattern;

public final class AuditCollector {
    private static final UUID WIDEVINE = new UUID(0xedef8ba979d64aceL, 0xa3c827dcd51d21edL);
    private static final Pattern EXEC_GETPROP_LEAK_RE = Pattern.compile(
            "(exynos9810|universal9810|samsungexynos9810|star2|g965|g960|shannon360|"
                    + "klucg4j1ed|11120000\\.ufs|lineage|seedvault|darklor|max86915)",
            Pattern.CASE_INSENSITIVE);
    private static final String[] EXEC_GETPROP_WATCH_KEYS = new String[] {
            "ro.hardware",
            "ro.boot.hardware",
            "ro.product.board",
            "ro.board.platform",
            "ro.boot.serialno",
            "ro.serialno",
            "ro.soc.model",
            "ro.soc.manufacturer",
            "ro.product.first_api_level",
            "ro.build.selinux",
            "ro.boot.selinux",
            "ro.build.PDA",
            "ro.boot.bootdevice",
            "ro.boot.em.model",
            "sys.usb.config",
            "sys.usb.state",
            "sys.usb.controller",
            "init.svc.adbd",
            "ro.lineage.device",
            "init.svc.darklord",
    };
    private static final String[] VERIFIED_BOOT_AND_ID_PROPS = new String[] {
            "ro.boot.vbmeta.digest",
            "ro.boot.verifiedbootstate",
            "ro.boot.flash.locked",
            "ro.boot.vbmeta.device_state",
            "ro.boot.veritymode",
            "ro.product.first_api_level",
            "ro.modversion",
            "gsm.version.ril-impl",
            "ro.com.google.clientidbase",
            "ro.com.google.clientidbase.ms",
            "ro.com.google.clientidbase.am",
            "ro.com.google.clientidbase.yt",
            "ro.com.google.clientidbase.gmm",
            "ro.hardware.egl",
            "ro.hardware.vulkan",
            "ro.hardware.gralloc",
            "ro.hardware.keystore",
            "ro.build.tags",
            "ro.build.type",
            "ro.build.flavor",
            "ro.build.description",
            "ro.build.user",
            "ro.build.host",
            "ro.build.selinux",
            "ro.boot.selinux",
            "ro.bootloader",
            "gsm.version.baseband",
            "ro.board.platform",
            "ro.hardware",
            "ro.product.board",
            "ro.soc.manufacturer",
            "ro.soc.model",
            "sys.usb.config",
            "sys.usb.state",
            "sys.usb.controller",
            "init.svc.adbd",
    };

    private AuditCollector() {}
    static { System.loadLibrary("darklor_audit_probe"); }
    private static native String nativeProbeJson();
    private static native String nativeGetProp(String key);

    private static String getSystemProperty(String key, String fallback) {
        try {
            String nativeVal = nativeGetProp(key);
            if (nativeVal != null && !nativeVal.isEmpty()) {
                return nativeVal;
            }
        } catch (Throwable ignored) {
            // Fall through to reflection if JNI lookup fails.
        }
        try {
            Class<?> sp = Class.forName("android.os.SystemProperties");
            Method get = sp.getMethod("get", String.class, String.class);
            Object val = get.invoke(null, key, fallback);
            return val == null ? fallback : val.toString();
        } catch (Throwable ignored) {
            return fallback;
        }
    }

    private static String safeSerial() {
        try {
            String serial = Build.getSerial();
            if (serial != null && !serial.isEmpty() && !Build.UNKNOWN.equalsIgnoreCase(serial)) {
                return serial;
            }
        } catch (SecurityException ignored) {
            // Unprivileged apps lack READ_PRIVILEGED_PHONE_STATE on Android 10+;
            // fall through to ro.boot.serialno (hooked per-UID in bionic).
        } catch (RuntimeException ignored) {
            // Fall through to ro.boot.serialno.
        }
        String propSerial = getSystemProperty("ro.boot.serialno", "");
        if (!propSerial.isEmpty()) {
            return propSerial;
        }
        try {
            @SuppressWarnings("deprecation")
            String legacy = Build.SERIAL;
            return legacy == null ? Build.UNKNOWN : legacy;
        } catch (Throwable ignored) {
            return Build.UNKNOWN;
        }
    }

    private static String safeSettingGlobal(ContentResolver cr, String key, String fallback) {
        if (cr == null) return fallback;
        try {
            String v = Settings.Global.getString(cr, key);
            return v == null ? fallback : v;
        } catch (Throwable ignored) {
            return fallback;
        }
    }

    private static String safeSettingSecure(ContentResolver cr, String key, String fallback) {
        if (cr == null) return fallback;
        try {
            String v = Settings.Secure.getString(cr, key);
            return v == null ? fallback : v;
        } catch (Throwable ignored) {
            return fallback;
        }
    }

    private static String safeSettingSystem(ContentResolver cr, String key, String fallback) {
        if (cr == null) return fallback;
        try {
            String v = Settings.System.getString(cr, key);
            return v == null ? fallback : v;
        } catch (Throwable ignored) {
            return fallback;
        }
    }

    private static boolean hasVpnTransport(Context c) {
        try {
            ConnectivityManager cm = c.getSystemService(ConnectivityManager.class);
            if (cm == null) return false;
            Network active = cm.getActiveNetwork();
            if (active == null) return false;
            NetworkCapabilities caps = cm.getNetworkCapabilities(active);
            return caps != null && caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN);
        } catch (Throwable ignored) {
            return false;
        }
    }

    private static String execSingleGetprop(String key) {
        java.lang.Process proc = null;
        try {
            proc = new ProcessBuilder("/system/bin/getprop", key)
                    .redirectErrorStream(true)
                    .start();
            String line = "";
            try (BufferedReader br = new BufferedReader(
                    new InputStreamReader(proc.getInputStream(), StandardCharsets.UTF_8))) {
                String s = br.readLine();
                if (s != null) line = s.trim();
            }
            proc.waitFor(2, TimeUnit.SECONDS);
            return line;
        } catch (Throwable ignored) {
            return "";
        } finally {
            if (proc != null) proc.destroy();
        }
    }

    private static JSONObject collectExecGetprop() {
        JSONObject out = new JSONObject();
        Map<String, String> parsed = new HashMap<>();
        JSONArray leaked = new JSONArray();
        java.lang.Process proc = null;
        try {
            proc = new ProcessBuilder("/system/bin/getprop")
                    .redirectErrorStream(true)
                    .start();
            try (BufferedReader br = new BufferedReader(
                    new InputStreamReader(proc.getInputStream(), StandardCharsets.UTF_8))) {
                String line;
                while ((line = br.readLine()) != null) {
                    String t = line.trim();
                    if (!t.startsWith("[") || !t.endsWith("]")) continue;
                    int mid = t.indexOf("]: [");
                    if (mid <= 1) continue;
                    String k = t.substring(1, mid);
                    String v = t.substring(mid + 4, t.length() - 1);
                    parsed.put(k, v);
                    if (leaked.length() < 32
                            && (EXEC_GETPROP_LEAK_RE.matcher(k).find()
                                    || EXEC_GETPROP_LEAK_RE.matcher(v).find())) {
                        leaked.put(k + "=" + v);
                    }
                }
            }
            proc.waitFor(3, TimeUnit.SECONDS);
            out.put("ok", true);
            out.put("total_count", parsed.size());
        } catch (Throwable t) {
            try {
                out.put("ok", false);
                out.put("error", t.getClass().getSimpleName());
            } catch (Exception ignored) {}
        } finally {
            if (proc != null) proc.destroy();
        }
        try {
            JSONObject watched = new JSONObject();
            for (String key : EXEC_GETPROP_WATCH_KEYS) {
                watched.put(key, parsed.containsKey(key) ? parsed.get(key) : "");
            }
            out.put("watched", watched);
            out.put("direct_ro_hardware", execSingleGetprop("ro.hardware"));
            out.put("direct_ro_boot_serialno", execSingleGetprop("ro.boot.serialno"));
            out.put("leaked_keys", leaked);
        } catch (Exception ignored) {}
        return out;
    }

    private static int readDeviceInitialSdkInt() {
        try {
            Field f = Build.VERSION.class.getField("DEVICE_INITIAL_SDK_INT");
            return f.getInt(null);
        } catch (Throwable ignored) {
            return -1;
        }
    }

    private static String queryGsfAndroidId(ContentResolver cr) {
        if (cr == null) return "";
        Uri uri = Uri.parse("content://com.google.android.gsf.gservices");
        try (Cursor cur = cr.query(uri, null, null, new String[] {"android_id"}, null)) {
            if (cur != null && cur.moveToFirst() && cur.getColumnCount() >= 2) {
                String v = cur.getString(1);
                return v == null ? "" : v;
            }
        } catch (Throwable ignored) {}
        return "";
    }

    private static String queryPartnerClientId(ContentResolver cr) {
        if (cr == null) return "";
        Uri uri = Uri.parse("content://com.google.settings/partner");
        try (Cursor cur = cr.query(
                uri, new String[] {"name", "value"}, "name=?", new String[] {"client_id"}, null)) {
            if (cur != null && cur.moveToFirst()) {
                int idx = cur.getColumnIndex("value");
                String v = cur.getString(idx >= 0 ? idx : 1);
                return v == null ? "" : v;
            }
        } catch (Throwable ignored) {}
        return "";
    }

    public static JSONObject collect(Context c) throws Exception {
        JSONObject out = new JSONObject();
        JSONObject probe = new JSONObject(nativeProbeJson());
        out.put("schema_version", 1);
        out.put("uid", Process.myUid());
        out.put("profile_id", System.getProperty("darklor.profile_id", "unknown"));
        out.put("kernel", probe.getJSONObject("kernel"));

        JSONObject props = new JSONObject();
        props.put("build", new JSONObject()
                .put("fingerprint", Build.FINGERPRINT)
                .put("sdk", Build.VERSION.SDK_INT)
                .put("id", Build.ID)
                .put("hardware", getSystemProperty("ro.hardware", Build.HARDWARE))
                .put("board", getSystemProperty("ro.product.board", Build.BOARD))
                .put("platform", getSystemProperty("ro.board.platform", ""))
                .put("release", getSystemProperty("ro.build.version.release", Build.VERSION.RELEASE))
                .put("user", Build.USER)
                .put("host", Build.HOST)
                .put("tags", Build.TAGS)
                .put("type", Build.TYPE));
        props.put("product", new JSONObject()
                .put("device", Build.DEVICE)
                .put("model", Build.MODEL)
                .put("name", Build.PRODUCT)
                .put("board", Build.BOARD));
        props.put("vendor", new JSONObject()
                .put("brand", Build.BRAND)
                .put("manufacturer", Build.MANUFACTURER)
                .put("security_patch", getSystemProperty("ro.vendor.build.security_patch", "")));
        props.put("boot", new JSONObject().put("serialno", safeSerial()));
        props.put("secure", new JSONObject()
                .put("patch", Build.VERSION.SECURITY_PATCH)
                .put("prop_patch", getSystemProperty("ro.build.version.security_patch", Build.VERSION.SECURITY_PATCH)));
        out.put("properties", props);

        JSONObject vbProps = new JSONObject();
        for (String key : VERIFIED_BOOT_AND_ID_PROPS) {
            vbProps.put(key, getSystemProperty(key, ""));
        }
        out.put("verified_boot_props", vbProps);
        out.put("exec_getprop", collectExecGetprop());
        if (probe.has("all_props")) {
            out.put("all_props", probe.getJSONObject("all_props"));
            out.put("all_props_count", probe.optInt("all_props_count", 0));
            out.put("all_props_total", probe.optInt("all_props_total", 0));
            out.put("all_props_truncated", probe.optBoolean("all_props_truncated", false));
        }

        JSONObject gfxDrm = probe.getJSONObject("native_gfx_drm");
        JSONObject wvInfo = collectWidevine();
        gfxDrm.put("widevine", wvInfo);
        String wvHex = wvInfo.optString("device_unique_id_hex", "");
        if (wvHex.matches("[0-9a-fA-F]{64}")) {
            gfxDrm.put("widevine_device_unique_id_hex", wvHex);
        }
        out.put("native_gfx_drm", gfxDrm);

        out.put("media_codecs", collectMediaCodecs());
        out.put("media_codecs_probe", collectMediaCodecsProbe());
        out.put("attestation", collectAttestation());
        out.put("framework", framework(c));

        JSONObject stealth = probe.getJSONObject("stealth_integrity");
        ContentResolver cr = c.getContentResolver();
        stealth.put("transport_vpn", hasVpnTransport(c));
        stealth.put("adb_enabled_visible", safeSettingGlobal(cr, Settings.Global.ADB_ENABLED, "0"));
        stealth.put("adb_wifi_enabled_visible", safeSettingGlobal(cr, "adb_wifi_enabled", "0"));
        stealth.put("development_settings_visible",
                safeSettingGlobal(cr, Settings.Global.DEVELOPMENT_SETTINGS_ENABLED, "0"));
        stealth.put("mock_location_visible", safeSettingSecure(cr, "mock_location", "0"));
        out.put("stealth_integrity", stealth);
        return out;
    }

    private static JSONArray collectMediaCodecs() {
        JSONArray arr = new JSONArray();
        try {
            MediaCodecList list = new MediaCodecList(MediaCodecList.ALL_CODECS);
            MediaCodecInfo[] infos = list.getCodecInfos();
            if (infos != null) {
                for (MediaCodecInfo info : infos) {
                    if (info == null) continue;
                    arr.put(new JSONObject()
                            .put("name", info.getName() == null ? "" : info.getName())
                            .put("canonical_name", info.getCanonicalName() == null ? "" : info.getCanonicalName())
                            .put("is_encoder", info.isEncoder())
                            .put("is_hardware_accelerated", info.isHardwareAccelerated())
                            .put("is_vendor", info.isVendor()));
                }
            }
        } catch (Throwable ignored) {
            // Return partial or empty codec list on MediaCodecList failure.
        }
        return arr;
    }

    private static boolean canCreateCodecByName(String codecName) {
        MediaCodec mc = null;
        try {
            mc = MediaCodec.createByCodecName(codecName);
            return mc != null;
        } catch (Throwable ignored) {
            return false;
        } finally {
            if (mc != null) {
                try {
                    mc.release();
                } catch (Throwable ignored) {}
            }
        }
    }

    private static JSONObject collectMediaCodecsProbe() {
        JSONObject res = new JSONObject();
        try {
            res.put("omx_exynos_avc_dec_allowed", canCreateCodecByName("OMX.Exynos.avc.dec"));
            res.put("c2_exynos_h264_dec_allowed", canCreateCodecByName("c2.exynos.h264.decoder"));
        } catch (Exception ignored) {}
        return res;
    }

    private static JSONObject collectAttestation() {
        JSONObject res = new JSONObject();
        try {
            res.put("ec", generateAttestedKey("darklor_audit_ec", true));
        } catch (Throwable t) {
            try {
                res.put("ec", new JSONObject().put("ok", false).put("error", t.toString()));
            } catch (Exception ignored) {}
        }
        try {
            res.put("rsa", generateAttestedKey("darklor_audit_rsa", false));
        } catch (Throwable t) {
            try {
                res.put("rsa", new JSONObject().put("ok", false).put("error", t.toString()));
            } catch (Exception ignored) {}
        }
        return res;
    }

    private static JSONObject generateAttestedKey(String alias, boolean isEc) throws Exception {
        JSONObject out = new JSONObject();
        KeyStore ks = KeyStore.getInstance("AndroidKeyStore");
        ks.load(null);
        try {
            ks.deleteEntry(alias);
        } catch (Throwable ignored) {}
        try {
            KeyPairGenerator kpg = KeyPairGenerator.getInstance(
                    isEc ? KeyProperties.KEY_ALGORITHM_EC : KeyProperties.KEY_ALGORITHM_RSA,
                    "AndroidKeyStore");
            KeyGenParameterSpec.Builder b = new KeyGenParameterSpec.Builder(
                    alias,
                    KeyProperties.PURPOSE_SIGN | KeyProperties.PURPOSE_VERIFY)
                    .setDigests(KeyProperties.DIGEST_SHA256)
                    .setAttestationChallenge("darklor-adversarial-audit".getBytes(StandardCharsets.UTF_8));
            if (isEc) {
                b.setAlgorithmParameterSpec(new ECGenParameterSpec("secp256r1"));
            } else {
                b.setKeySize(2048);
                b.setSignaturePaddings(KeyProperties.SIGNATURE_PADDING_RSA_PKCS1);
            }
            kpg.initialize(b.build());
            kpg.generateKeyPair();
            Certificate[] chain = ks.getCertificateChain(alias);
            JSONArray chainB64 = new JSONArray();
            if (chain != null) {
                for (Certificate cert : chain) {
                    chainB64.put(Base64.encodeToString(cert.getEncoded(), Base64.NO_WRAP));
                }
            }
            out.put("ok", chainB64.length() > 0);
            out.put("chain_len", chainB64.length());
            out.put("chain_b64", chainB64);
        } catch (Throwable t) {
            out.put("ok", false);
            out.put("error", t.getClass().getName() + ": " + (t.getMessage() == null ? "" : t.getMessage()));
        } finally {
            try {
                ks.deleteEntry(alias);
            } catch (Throwable ignored) {}
        }
        return out;
    }

    private static JSONObject framework(Context c) throws Exception {
        JSONObject f = new JSONObject();
        f.put("build", new JSONObject()
                .put("release", Build.VERSION.RELEASE)
                .put("sdk", Build.VERSION.SDK_INT)
                .put("release_or_codename", Build.VERSION.RELEASE_OR_CODENAME)
                .put("os_version", System.getProperty("os.version", ""))
                .put("http_agent", System.getProperty("http.agent", ""))
                .put("user", Build.USER)
                .put("host", Build.HOST)
                .put("tags", Build.TAGS)
                .put("type", Build.TYPE)
                .put("soc_manufacturer", Build.SOC_MANUFACTURER)
                .put("soc_model", Build.SOC_MODEL)
                .put("radio_version", Build.getRadioVersion() == null ? "" : Build.getRadioVersion())
                .put("device_initial_sdk_int", readDeviceInitialSdkInt())
                .put("media_performance_class", Build.VERSION.MEDIA_PERFORMANCE_CLASS)
                .put("supported_abis", new JSONArray(Arrays.asList(Build.SUPPORTED_ABIS)))
                .put("supported_32_bit_abis", new JSONArray(Arrays.asList(Build.SUPPORTED_32_BIT_ABIS)))
                .put("supported_64_bit_abis", new JSONArray(Arrays.asList(Build.SUPPORTED_64_BIT_ABIS)))
                .put("selinux_build", getSystemProperty("ro.build.selinux", ""))
                .put("selinux_boot", getSystemProperty("ro.boot.selinux", "")));

        JSONObject memStore = new JSONObject();
        try {
            ActivityManager am = c.getSystemService(ActivityManager.class);
            if (am != null) {
                ActivityManager.MemoryInfo mi = new ActivityManager.MemoryInfo();
                am.getMemoryInfo(mi);
                memStore.put("total_mem_bytes", mi.totalMem);
                memStore.put("avail_mem_bytes", mi.availMem);
            }
        } catch (Throwable ignored) {}
        try {
            StatFs dataStat = new StatFs(Environment.getDataDirectory().getPath());
            memStore.put("statfs_data_total_bytes", dataStat.getTotalBytes());
            memStore.put("statfs_data_avail_bytes", dataStat.getAvailableBytes());
        } catch (Throwable ignored) {}
        try {
            StorageStatsManager ssm = c.getSystemService(StorageStatsManager.class);
            if (ssm != null) {
                memStore.put("storage_stats_total_bytes",
                        ssm.getTotalBytes(StorageManager.UUID_DEFAULT));
            }
        } catch (Throwable ignored) {}
        f.put("memory_storage", memStore);

        JSONObject tel = new JSONObject();
        try {
            TelephonyManager tm = c.getSystemService(TelephonyManager.class);
            if (tm != null) {
                tel.put("sim_state", tm.getSimState());
                tel.put("operator", tm.getSimOperator() == null ? "" : tm.getSimOperator());
                tel.put("operator_name", tm.getSimOperatorName() == null ? "" : tm.getSimOperatorName());
                tel.put("country_iso", tm.getSimCountryIso() == null ? "" : tm.getSimCountryIso());
                tel.put("network_operator", tm.getNetworkOperator() == null ? "" : tm.getNetworkOperator());
                tel.put("network_operator_name",
                        tm.getNetworkOperatorName() == null ? "" : tm.getNetworkOperatorName());
                tel.put("network_country_iso",
                        tm.getNetworkCountryIso() == null ? "" : tm.getNetworkCountryIso());
                tel.put("phone_count", tm.getPhoneCount());
                tel.put("active_modem_count", tm.getActiveModemCount());
                tel.put("phone_type", tm.getPhoneType());
                tel.put("sim_carrier_id", tm.getSimCarrierId());
                tel.put("sim_specific_carrier_id", tm.getSimSpecificCarrierId());
                CharSequence cidName = tm.getSimCarrierIdName();
                tel.put("sim_carrier_id_name", cidName == null ? "" : cidName.toString());
                try {
                    String sv = tm.getDeviceSoftwareVersion();
                    tel.put("imei_sv", sv == null ? "" : sv);
                } catch (SecurityException ignored) {
                    tel.put("imei_sv", "SECURITY_EXCEPTION");
                }
            } else {
                tel.put("sim_state", -1).put("operator", "").put("country_iso", "");
            }
        } catch (Throwable ignored) {
            tel.put("sim_state", -1).put("operator", "").put("country_iso", "");
        }
        try {
            tel.put("default_data_sub_id", SubscriptionManager.getDefaultDataSubscriptionId());
            tel.put("default_sms_sub_id", SubscriptionManager.getDefaultSmsSubscriptionId());
            tel.put("default_voice_sub_id", SubscriptionManager.getDefaultVoiceSubscriptionId());
        } catch (Throwable ignored) {}
        try {
            EuiccManager em = c.getSystemService(EuiccManager.class);
            tel.put("euicc_enabled", em != null && em.isEnabled());
        } catch (Throwable ignored) {}
        f.put("telephony", tel);

        ContentResolver cr = c.getContentResolver();
        JSONObject settingsObj = new JSONObject();
        settingsObj.put("android_id", safeSettingSecure(cr, Settings.Secure.ANDROID_ID, ""));
        settingsObj.put("device_name", safeSettingGlobal(cr, "device_name", ""));
        settingsObj.put("bluetooth_name", safeSettingSecure(cr, "bluetooth_name", ""));
        settingsObj.put("screen_off_timeout", safeSettingSystem(cr, Settings.System.SCREEN_OFF_TIMEOUT, ""));
        settingsObj.put("stay_on_while_plugged_in",
                safeSettingGlobal(cr, Settings.Global.STAY_ON_WHILE_PLUGGED_IN, ""));
        settingsObj.put("gsf_android_id", queryGsfAndroidId(cr));
        settingsObj.put("partner_client_id", queryPartnerClientId(cr));
        f.put("settings", settingsObj);

        JSONObject wifiObj = new JSONObject();
        try {
            Context appCtx = c.getApplicationContext() != null ? c.getApplicationContext() : c;
            WifiManager wm = appCtx.getSystemService(WifiManager.class);
            WifiInfo info = wm != null ? wm.getConnectionInfo() : null;
            wifiObj.put("ssid", info != null && info.getSSID() != null ? info.getSSID() : "");
            wifiObj.put("bssid", info != null && info.getBSSID() != null ? info.getBSSID() : "");
            String mac = "";
            if (info != null) {
                try {
                    mac = info.getMacAddress() == null ? "" : info.getMacAddress();
                } catch (SecurityException ignored) {
                    mac = "SECURITY_EXCEPTION";
                }
                wifiObj.put("frequency_mhz", info.getFrequency());
                wifiObj.put("wifi_standard", info.getWifiStandard());
                wifiObj.put("rssi", info.getRssi());
                wifiObj.put("link_speed_mbps", info.getLinkSpeed());
            }
            wifiObj.put("mac_address", mac);
        } catch (Throwable ignored) {
            wifiObj.put("ssid", "").put("bssid", "");
        }
        f.put("wifi", wifiObj);

        JSONObject btObj = new JSONObject();
        try {
            BluetoothAdapter bt = BluetoothAdapter.getDefaultAdapter();
            String name = bt == null ? "" : bt.getName();
            btObj.put("name", name == null ? "" : name);
        } catch (SecurityException ignored) {
            btObj.put("name", safeSettingSecure(cr, "bluetooth_name", ""));
        } catch (RuntimeException ignored) {
            btObj.put("name", safeSettingSecure(cr, "bluetooth_name", ""));
        }
        try {
            BluetoothAdapter bt = BluetoothAdapter.getDefaultAdapter();
            String addr = bt == null ? "" : bt.getAddress();
            btObj.put("address", addr == null ? "" : addr);
        } catch (SecurityException ignored) {
            btObj.put("address", "SECURITY_EXCEPTION");
        } catch (Throwable ignored) {
            btObj.put("address", "");
        }
        f.put("bluetooth", btObj);

        JSONObject netObj = new JSONObject();
        JSONArray ifacesArr = new JSONArray();
        try {
            Enumeration<NetworkInterface> en = NetworkInterface.getNetworkInterfaces();
            if (en != null) {
                for (NetworkInterface ni : Collections.list(en)) {
                    if (ni != null && ni.getName() != null) {
                        ifacesArr.put(ni.getName());
                    }
                }
            }
        } catch (Throwable ignored) {}
        netObj.put("interfaces", ifacesArr);
        JSONArray dnsArr = new JSONArray();
        try {
            ConnectivityManager cm = c.getSystemService(ConnectivityManager.class);
            Network active = cm != null ? cm.getActiveNetwork() : null;
            LinkProperties lp = (cm != null && active != null) ? cm.getLinkProperties(active) : null;
            if (lp != null) {
                for (InetAddress dns : lp.getDnsServers()) {
                    if (dns != null && dns.getHostAddress() != null) {
                        dnsArr.put(dns.getHostAddress());
                    }
                }
                netObj.put("private_dns_server_name",
                        lp.getPrivateDnsServerName() == null ? "" : lp.getPrivateDnsServerName());
            }
        } catch (Throwable ignored) {}
        netObj.put("dns_servers", dnsArr);
        f.put("network", netObj);

        JSONObject locObj = new JSONObject();
        try {
            LocationManager lm = c.getSystemService(LocationManager.class);
            locObj.put("gps_provider", LocationManager.GPS_PROVIDER);
            locObj.put("gps_enabled", lm != null && lm.isProviderEnabled(LocationManager.GPS_PROVIDER));
        } catch (Throwable ignored) {
            locObj.put("gps_provider", LocationManager.GPS_PROVIDER);
        }
        f.put("location", locObj);

        JSONArray sensors = new JSONArray();
        try {
            SensorManager sm = c.getSystemService(SensorManager.class);
            if (sm != null) {
                List<Sensor> list = sm.getSensorList(Sensor.TYPE_ALL);
                if (list != null) {
                    for (Sensor s : list) {
                        sensors.put(new JSONObject()
                                .put("name", s.getName() == null ? "" : s.getName())
                                .put("vendor", s.getVendor() == null ? "" : s.getVendor())
                                .put("type", s.getType())
                                .put("string_type", s.getStringType() == null ? "" : s.getStringType()));
                    }
                }
            }
        } catch (Throwable ignored) {
            // Return empty array on sensor service failure.
        }
        f.put("sensors", sensors);

        JSONObject inputObj = new JSONObject();
        JSONArray inputDevs = new JSONArray();
        try {
            int[] ids = InputDevice.getDeviceIds();
            if (ids != null) {
                for (int id : ids) {
                    InputDevice dev = InputDevice.getDevice(id);
                    if (dev == null) continue;
                    inputDevs.put(new JSONObject()
                            .put("id", id)
                            .put("name", dev.getName() == null ? "" : dev.getName())
                            .put("vendor_id", dev.getVendorId())
                            .put("product_id", dev.getProductId())
                            .put("is_virtual", dev.isVirtual()));
                }
            }
        } catch (Throwable ignored) {}
        inputObj.put("devices", inputDevs);
        JSONArray imes = new JSONArray();
        try {
            InputMethodManager imm = c.getSystemService(InputMethodManager.class);
            if (imm != null) {
                List<InputMethodInfo> list = imm.getInputMethodList();
                if (list != null) {
                    for (InputMethodInfo imi : list) {
                        if (imi != null && imi.getPackageName() != null) {
                            imes.put(imi.getPackageName());
                        }
                    }
                }
            }
        } catch (Throwable ignored) {}
        inputObj.put("imes", imes);
        f.put("input", inputObj);

        JSONObject batObj = new JSONObject();
        try {
            Intent bat = c.registerReceiver(null, new IntentFilter(Intent.ACTION_BATTERY_CHANGED));
            if (bat != null) {
                batObj.put("level", bat.getIntExtra(BatteryManager.EXTRA_LEVEL, -1));
                batObj.put("status", bat.getIntExtra(BatteryManager.EXTRA_STATUS, -1));
                batObj.put("temperature", bat.getIntExtra(BatteryManager.EXTRA_TEMPERATURE, -1));
                batObj.put("voltage", bat.getIntExtra(BatteryManager.EXTRA_VOLTAGE, -1));
                batObj.put("plugged", bat.getIntExtra(BatteryManager.EXTRA_PLUGGED, -1));
            } else {
                batObj.put("level", -1).put("status", -1);
            }
        } catch (Throwable ignored) {
            batObj.put("level", -1).put("status", -1);
        }
        f.put("battery", batObj);

        JSONArray pk = new JSONArray();
        JSONArray features = new JSONArray();
        try {
            PackageManager pm = c.getPackageManager();
            if (pm != null) {
                List<PackageInfo> pkgs = pm.getInstalledPackages(0);
                if (pkgs != null) {
                    for (PackageInfo p : pkgs) {
                        if (p != null && p.packageName != null) {
                            pk.put(p.packageName);
                        }
                    }
                }
                FeatureInfo[] feats = pm.getSystemAvailableFeatures();
                if (feats != null) {
                    for (FeatureInfo fi : feats) {
                        if (fi != null && fi.name != null) {
                            features.put(fi.name);
                        }
                    }
                }
            }
        } catch (Throwable ignored) {
            // Return empty arrays on package query failure.
        }
        f.put("visible_packages", pk);
        f.put("system_features", features);
        return f;
    }

    private static String safeDrmProp(MediaDrm drm, String key) {
        try {
            String v = drm.getPropertyString(key);
            return v == null ? "" : v;
        } catch (Throwable ignored) {
            return "";
        }
    }

    private static String safeDrmBytesHex(MediaDrm drm, String key) {
        try {
            byte[] raw = drm.getPropertyByteArray(key);
            if (raw == null || raw.length == 0) return "";
            StringBuilder sb = new StringBuilder(raw.length * 2);
            for (byte b : raw) {
                sb.append(String.format(Locale.ROOT, "%02x", b));
            }
            return sb.toString();
        } catch (Throwable ignored) {
            return "";
        }
    }

    private static JSONObject collectWidevine() {
        JSONObject wv = new JSONObject();
        try (MediaDrm drm = new MediaDrm(WIDEVINE)) {
            wv.put("device_unique_id_hex", safeDrmBytesHex(drm, "deviceUniqueId"));
            wv.put("provisioning_unique_id_hex", safeDrmBytesHex(drm, "provisioningUniqueId"));
            wv.put("system_id", safeDrmProp(drm, "systemId"));
            wv.put("security_level", safeDrmProp(drm, "securityLevel"));
            wv.put("hdcp_level", safeDrmProp(drm, "hdcpLevel"));
            wv.put("max_hdcp_level", safeDrmProp(drm, "maxHdcpLevel"));
            wv.put("vendor", safeDrmProp(drm, "vendor"));
            wv.put("version", safeDrmProp(drm, "version"));
            wv.put("description", safeDrmProp(drm, "description"));
            wv.put("algorithms", safeDrmProp(drm, "algorithms"));
        } catch (Throwable t) {
            try {
                wv.put("error", t.getClass().getSimpleName());
            } catch (Exception ignored) {}
        }
        return wv;
    }
}
