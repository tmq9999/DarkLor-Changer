package com.darklor.audit;

import android.bluetooth.BluetoothAdapter;
import android.content.ContentResolver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.hardware.Sensor;
import android.hardware.SensorManager;
import android.location.LocationManager;
import android.media.MediaDrm;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.wifi.WifiInfo;
import android.net.wifi.WifiManager;
import android.os.BatteryManager;
import android.os.Build;
import android.provider.Settings;
import android.telephony.TelephonyManager;

import org.json.JSONArray;
import org.json.JSONObject;

import java.lang.reflect.Method;
import java.util.List;
import java.util.UUID;

public final class AuditCollector {
    private static final UUID WIDEVINE = new UUID(0xedef8ba979d64aceL, 0xa3c827dcd51d21edL);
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

        JSONObject gfxDrm = probe.getJSONObject("native_gfx_drm");
        try {
            String wv = widevineId();
            if (wv != null && wv.matches("[0-9a-fA-F]{64}")) {
                gfxDrm.put("widevine_device_unique_id_hex", wv);
            }
        } catch (Throwable ignored) {
            // Keep 64-hex zero fallback when Widevine MediaDrm is unavailable.
        }
        out.put("native_gfx_drm", gfxDrm);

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
                                .put("vendor", s.getVendor() == null ? "" : s.getVendor()));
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
            }
        } catch (Throwable ignored) {
            // Return empty array on package query failure.
        }
        f.put("visible_packages", pk);
        return f;
    }

    static String widevineId() throws Exception {
        MediaDrm drm = new MediaDrm(WIDEVINE);
        try {
            byte[] id = drm.getPropertyByteArray("deviceUniqueId");
            if (id == null) return "";
            StringBuilder hex = new StringBuilder(id.length * 2);
            for (byte b : id) hex.append(String.format("%02x", b));
            return hex.toString();
        } finally {
            drm.close();
        }
    }
}
