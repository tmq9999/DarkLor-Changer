package com.darklor.audit;

import android.bluetooth.BluetoothAdapter;
import android.content.ContentResolver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.pm.FeatureInfo;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.hardware.Sensor;
import android.hardware.SensorManager;
import android.location.LocationManager;
import android.media.MediaCodecInfo;
import android.media.MediaCodecList;
import android.media.MediaDrm;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.wifi.WifiInfo;
import android.net.wifi.WifiManager;
import android.os.BatteryManager;
import android.os.Build;
import android.os.Process;
import android.provider.Settings;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.telephony.TelephonyManager;
import android.util.Base64;

import org.json.JSONArray;
import org.json.JSONObject;

import java.lang.reflect.Method;
import java.nio.charset.StandardCharsets;
import java.security.KeyPairGenerator;
import java.security.KeyStore;
import java.security.cert.Certificate;
import java.security.spec.ECGenParameterSpec;
import java.util.List;
import java.util.UUID;

public final class AuditCollector {
    private static final UUID WIDEVINE = new UUID(0xedef8ba979d64aceL, 0xa3c827dcd51d21edL);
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
            "ro.bootloader",
            "gsm.version.baseband",
            "ro.board.platform",
            "ro.hardware",
            "ro.product.board",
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
                .put("release", getSystemProperty("ro.build.version.release", Build.VERSION.RELEASE)));
        props.put("product", new JSONObject()
                .put("device", Build.DEVICE)
                .put("model", Build.MODEL)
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
        out.put("attestation", collectAttestation());
        out.put("framework", framework(c));

        JSONObject stealth = probe.getJSONObject("stealth_integrity");
        ContentResolver cr = c.getContentResolver();
        stealth.put("transport_vpn", hasVpnTransport(c));
        stealth.put("adb_enabled_visible", safeSettingGlobal(cr, Settings.Global.ADB_ENABLED, "0"));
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
                .put("release_or_codename", Build.VERSION.RELEASE_OR_CODENAME));

        JSONObject tel = new JSONObject();
        try {
            TelephonyManager tm = c.getSystemService(TelephonyManager.class);
            if (tm != null) {
                tel.put("sim_state", tm.getSimState());
                tel.put("operator", tm.getSimOperator() == null ? "" : tm.getSimOperator());
                tel.put("operator_name", tm.getSimOperatorName() == null ? "" : tm.getSimOperatorName());
                tel.put("country_iso", tm.getSimCountryIso() == null ? "" : tm.getSimCountryIso());
            } else {
                tel.put("sim_state", -1).put("operator", "").put("country_iso", "");
            }
        } catch (Throwable ignored) {
            tel.put("sim_state", -1).put("operator", "").put("country_iso", "");
        }
        f.put("telephony", tel);

        JSONObject settingsObj = new JSONObject();
        settingsObj.put("android_id", safeSettingSecure(c.getContentResolver(), Settings.Secure.ANDROID_ID, ""));
        f.put("settings", settingsObj);

        JSONObject wifiObj = new JSONObject();
        try {
            Context appCtx = c.getApplicationContext() != null ? c.getApplicationContext() : c;
            WifiManager wm = appCtx.getSystemService(WifiManager.class);
            WifiInfo info = wm != null ? wm.getConnectionInfo() : null;
            wifiObj.put("ssid", info != null && info.getSSID() != null ? info.getSSID() : "");
            wifiObj.put("bssid", info != null && info.getBSSID() != null ? info.getBSSID() : "");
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
            btObj.put("name", safeSettingSecure(c.getContentResolver(), "bluetooth_name", ""));
        } catch (RuntimeException ignored) {
            btObj.put("name", safeSettingSecure(c.getContentResolver(), "bluetooth_name", ""));
        }
        f.put("bluetooth", btObj);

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

    private static JSONObject collectWidevine() {
        JSONObject wv = new JSONObject();
        try (MediaDrm drm = new MediaDrm(WIDEVINE)) {
            byte[] id = drm.getPropertyByteArray("deviceUniqueId");
            StringBuilder hex = new StringBuilder(id == null ? 0 : id.length * 2);
            if (id != null) {
                for (byte b : id) hex.append(String.format("%02x", b));
            }
            wv.put("device_unique_id_hex", hex.toString());
            wv.put("security_level", safeDrmProp(drm, "securityLevel"));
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
