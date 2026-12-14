#!/system/bin/sh
# DarkLor boot-time always-on screen + disabled lockscreen + profile settings enforcer.
# Runs once per boot as u:r:shell:s0 on sys.boot_completed=1 (shell has cache_file:dir search
# and darklor_data_file r_file_perms in privileged_readers.te; profile.kv is 0644).
SETTINGS_BIN="${DARKLOR_SETTINGS_BIN:-/system/bin/settings}"
SVC_BIN="${DARKLOR_SVC_BIN:-/system/bin/svc}"
LOCKSETTINGS_BIN="${DARKLOR_LOCKSETTINGS_BIN:-/system/bin/locksettings}"
WM_BIN="${DARKLOR_WM_BIN:-/system/bin/wm}"
PROFILE_KV="${DARKLOR_PROFILE_KV:-/cache/darklor/profile.kv}"

"$SETTINGS_BIN" put system screen_off_timeout 2147483647 >/dev/null 2>&1 || true
"$SETTINGS_BIN" put system dim_screen 0 >/dev/null 2>&1 || true
"$SETTINGS_BIN" put system accelerometer_rotation 0 >/dev/null 2>&1 || true
"$SETTINGS_BIN" put system user_rotation 0 >/dev/null 2>&1 || true
"$SETTINGS_BIN" put global stay_on_while_plugged_in 7 >/dev/null 2>&1 || true
"$SETTINGS_BIN" put secure screensaver_enabled 0 >/dev/null 2>&1 || true
"$SVC_BIN" power stayon true >/dev/null 2>&1 || true
"$LOCKSETTINGS_BIN" set-disabled true >/dev/null 2>&1 || true
"$WM_BIN" user-rotation lock 0 >/dev/null 2>&1 || true
"$WM_BIN" dismiss-keyguard >/dev/null 2>&1 || true

is_safe_label() {
    v="$1"
    [ -n "$v" ] || return 1
    [ "${#v}" -le 128 ] || return 1
    case "$v" in
        -*) return 1 ;;
    esac
    clean=$(printf '%s' "$v" | tr -cd "A-Za-z0-9 _+().:/,'-")
    [ "$clean" = "$v" ] || return 1
    trimmed=$(printf '%s' "$v" | tr -d ' ')
    [ -n "$trimmed" ] || return 1
    return 0
}

is_safe_tz() {
    v="$1"
    [ -n "$v" ] || return 1
    [ "${#v}" -le 64 ] || return 1
    case "$v" in
        *..*) return 1 ;;
    esac
    clean=$(printf '%s' "$v" | tr -cd 'A-Za-z0-9/_+-')
    [ "$clean" = "$v" ] || return 1
    return 0
}

if [ -r "$PROFILE_KV" ]; then
    DEV_NAME=""
    MODEL_NAME=""
    BT_NAME=""
    TZ_VAL=""
    while IFS= read -r line || [ -n "$line" ]; do
        case "$line" in
            IDENTIFIERS_DEVICE_NAME=*) DEV_NAME="${line#IDENTIFIERS_DEVICE_NAME=}" ;;
            BUILD_MODEL=*) MODEL_NAME="${line#BUILD_MODEL=}" ;;
            NETWORK_BLUETOOTH_NAME=*) BT_NAME="${line#NETWORK_BLUETOOTH_NAME=}" ;;
            LOCATION_TIMEZONE=*) TZ_VAL="${line#LOCATION_TIMEZONE=}" ;;
        esac
    done < "$PROFILE_KV"

    [ -n "$DEV_NAME" ] || DEV_NAME="$MODEL_NAME"
    [ -n "$BT_NAME" ] || BT_NAME="$DEV_NAME"

    if is_safe_tz "$TZ_VAL"; then
        "$SETTINGS_BIN" put global auto_time_zone 0 >/dev/null 2>&1 || true
    fi
    if is_safe_label "$DEV_NAME"; then
        "$SETTINGS_BIN" put global device_name "$DEV_NAME" >/dev/null 2>&1 || true
    fi
    if is_safe_label "$BT_NAME"; then
        "$SETTINGS_BIN" put secure bluetooth_name "$BT_NAME" >/dev/null 2>&1 || true
    fi
fi

exit 0
