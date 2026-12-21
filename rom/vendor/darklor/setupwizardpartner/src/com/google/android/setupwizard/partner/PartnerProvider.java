package com.google.android.setupwizard.partner;

import android.content.ContentProvider;
import android.content.ContentValues;
import android.database.Cursor;
import android.net.Uri;
import android.os.Bundle;

/**
 * SUW partner provider backing G1's PartnerConfigHelper (smali class scf).
 *
 * Contract recovered from classes2.dex.dump:
 *   resolver.call(Uri.parse("content://com.google.android.setupwizard.partner"),
 *                 method, null, null)
 *   G1 gates on ApplicationInfo.flags & 0x81 (FLAG_SYSTEM | FLAG_UPDATED_SYSTEM_APP),
 *   so the app must live on /system (privileged: true -> /system/priv-app).
 *
 * Methods and their Bundle keys (method name == key, read via
 * Bundle.getBoolean(key, false)):
 *   getOverlayConfig                 -> all four flags
 *   isEmbeddedActivityOnePaneEnabled -> isEmbeddedActivityOnePaneEnabled
 *   isGlifExpressiveEnabled          -> isGlifExpressiveEnabled
 *   isSuwDayNightEnabled             -> isSuwDayNightEnabled
 *   isSuwUseDesktopLayoutEnabled     -> isSuwUseDesktopLayoutEnabled
 *
 * Values are the Xiaomi 17 series (Android 16 SUW) profile: one-pane,
 * Glif expressive, day/night on, desktop layout off.
 */
public class PartnerProvider extends ContentProvider {

    private static final String METHOD_OVERLAY_CONFIG = "getOverlayConfig";

    private static final String KEY_ONE_PANE = "isEmbeddedActivityOnePaneEnabled";
    private static final String KEY_GLIF_EXPRESSIVE = "isGlifExpressiveEnabled";
    private static final String KEY_DAY_NIGHT = "isSuwDayNightEnabled";
    private static final String KEY_DESKTOP_LAYOUT = "isSuwUseDesktopLayoutEnabled";

    private static final boolean ONE_PANE_ENABLED = true;
    private static final boolean GLIF_EXPRESSIVE_ENABLED = true;
    private static final boolean DAY_NIGHT_ENABLED = true;
    private static final boolean DESKTOP_LAYOUT_ENABLED = false;

    @Override
    public boolean onCreate() {
        return true;
    }

    @Override
    public Bundle call(String method, String arg, Bundle extras) {
        if (method == null) {
            return null;
        }
        Bundle out = new Bundle();
        switch (method) {
            case METHOD_OVERLAY_CONFIG:
                out.putBoolean(KEY_ONE_PANE, ONE_PANE_ENABLED);
                out.putBoolean(KEY_GLIF_EXPRESSIVE, GLIF_EXPRESSIVE_ENABLED);
                out.putBoolean(KEY_DAY_NIGHT, DAY_NIGHT_ENABLED);
                out.putBoolean(KEY_DESKTOP_LAYOUT, DESKTOP_LAYOUT_ENABLED);
                return out;
            case KEY_ONE_PANE:
                out.putBoolean(KEY_ONE_PANE, ONE_PANE_ENABLED);
                return out;
            case KEY_GLIF_EXPRESSIVE:
                out.putBoolean(KEY_GLIF_EXPRESSIVE, GLIF_EXPRESSIVE_ENABLED);
                return out;
            case KEY_DAY_NIGHT:
                out.putBoolean(KEY_DAY_NIGHT, DAY_NIGHT_ENABLED);
                return out;
            case KEY_DESKTOP_LAYOUT:
                out.putBoolean(KEY_DESKTOP_LAYOUT, DESKTOP_LAYOUT_ENABLED);
                return out;
            default:
                return null;
        }
    }

    // G1 only exercises call() plus a ContentObserver on the authority; the
    // CRUD surface is never touched but must satisfy the base class.
    @Override
    public Cursor query(Uri url, String[] projection, String selection,
            String[] selectionArgs, String sortOrder) {
        return null;
    }

    @Override
    public String getType(Uri url) {
        return null;
    }

    @Override
    public Uri insert(Uri url, ContentValues values) {
        return null;
    }

    @Override
    public int delete(Uri url, String selection, String[] selectionArgs) {
        return 0;
    }

    @Override
    public int update(Uri url, ContentValues values, String selection,
            String[] selectionArgs) {
        return 0;
    }
}
