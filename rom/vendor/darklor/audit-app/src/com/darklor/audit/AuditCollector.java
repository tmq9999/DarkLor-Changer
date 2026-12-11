package com.darklor.audit;

import android.content.Context;
import android.content.pm.PackageInfo;
import android.media.MediaDrm;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.os.Build;
import android.provider.Settings;
import android.telephony.TelephonyManager;
import android.hardware.Sensor;
import android.hardware.SensorManager;
import android.location.LocationManager;
import android.net.wifi.WifiManager;
import android.bluetooth.BluetoothAdapter;
import android.os.BatteryManager;
import android.content.IntentFilter;
import android.content.Intent;
import org.json.JSONArray;
import org.json.JSONObject;
import java.util.UUID;

public final class AuditCollector {
    private static final UUID WIDEVINE = new UUID(0xedef8ba979d64aceaL, 0xc098cd91a0de272fL);
    private AuditCollector() {}
    static { System.loadLibrary("darklor_audit_probe"); }
    private static native String nativeProbeJson();

    public static JSONObject collect(Context c) throws Exception {
        JSONObject out = new JSONObject();
        JSONObject probe = new JSONObject(nativeProbeJson());
        out.put("schema_version", 1);
        out.put("profile_id", System.getProperty("darklor.profile_id", "unknown"));
        out.put("kernel", probe.getJSONObject("kernel"));
        JSONObject props = new JSONObject();
        props.put("build", new JSONObject().put("fingerprint", Build.FINGERPRINT).put("sdk", Build.VERSION.SDK_INT));
        props.put("product", new JSONObject().put("device", Build.DEVICE).put("model", Build.MODEL));
        props.put("vendor", new JSONObject().put("brand", Build.BRAND).put("manufacturer", Build.MANUFACTURER));
        props.put("boot", new JSONObject().put("serialno", Build.getSerial()));
        props.put("secure", new JSONObject().put("patch", Build.VERSION.SECURITY_PATCH));
        out.put("properties", props);
        out.put("native_gfx_drm", probe.getJSONObject("native_gfx_drm"));
        out.put("framework", framework(c));
        out.put("stealth_integrity", probe.getJSONObject("stealth_integrity"));
        return out;
    }

    private static JSONObject framework(Context c) throws Exception {
        JSONObject f = new JSONObject();
        f.put("build", new JSONObject().put("release", Build.VERSION.RELEASE).put("sdk", Build.VERSION.SDK_INT));
        TelephonyManager tm = c.getSystemService(TelephonyManager.class);
        f.put("telephony", new JSONObject().put("sim_state", tm.getSimState()).put("operator", tm.getSimOperator()).put("country_iso", tm.getSimCountryIso()));
        f.put("settings", new JSONObject().put("android_id", Settings.Secure.getString(c.getContentResolver(), Settings.Secure.ANDROID_ID)));
        WifiManager wm = c.getApplicationContext().getSystemService(WifiManager.class);
        f.put("wifi", new JSONObject().put("ssid", wm.getConnectionInfo().getSSID()).put("bssid", wm.getConnectionInfo().getBSSID()));
        BluetoothAdapter bt = BluetoothAdapter.getDefaultAdapter();
        f.put("bluetooth", new JSONObject().put("name", bt == null ? "" : bt.getName()));
        f.put("location", new JSONObject().put("gps_provider", LocationManager.GPS_PROVIDER));
        JSONArray sensors = new JSONArray();
        for (Sensor s : c.getSystemService(SensorManager.class).getSensorList(Sensor.TYPE_ALL)) {
            sensors.put(new JSONObject().put("name", s.getName()).put("vendor", s.getVendor()));
        }
        f.put("sensors", sensors);
        Intent bat = c.registerReceiver(null, new IntentFilter(Intent.ACTION_BATTERY_CHANGED));
        f.put("battery", new JSONObject().put("level", bat.getIntExtra(BatteryManager.EXTRA_LEVEL, -1)).put("status", bat.getIntExtra(BatteryManager.EXTRA_STATUS, -1)));
        JSONArray pk = new JSONArray();
        for (PackageInfo p : c.getPackageManager().getInstalledPackages(0)) pk.put(p.packageName);
        f.put("visible_packages", pk);
        return f;
    }

    static String widevineId() throws Exception {
        MediaDrm drm = new MediaDrm(WIDEVINE);
        try {
            byte[] id = drm.getPropertyByteArray("deviceUniqueId");
            StringBuilder hex = new StringBuilder(64);
            for (byte b : id) hex.append(String.format("%02x", b));
            return hex.toString();
        } finally { drm.close(); }
    }
}
