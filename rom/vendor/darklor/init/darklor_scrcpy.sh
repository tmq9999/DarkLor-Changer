#!/system/bin/sh
# DarkLor Zero-ADB Scrcpy launcher (runs in u:r:shell:s0 via init service darklor_scrcpy).
ARGS_FILE=/data/local/tmp/darklor_scrcpy.args
JAR_FILE=/data/local/tmp/scrcpy-server.jar

[ -f "$ARGS_FILE" ] || exit 1
[ -f "$JAR_FILE" ] || exit 1

SCID=""
MAX_SIZE="720"
MAX_FPS="30"
BIT_RATE="4000000"
CONTROL="true"
STAY_AWAKE="true"
POWER_ON="true"

while IFS='=' read -r k v; do
    case "$k" in
        scid) SCID="$v" ;;
        max_size) MAX_SIZE="$v" ;;
        max_fps) MAX_FPS="$v" ;;
        video_bit_rate) BIT_RATE="$v" ;;
        control) CONTROL="$v" ;;
        stay_awake) STAY_AWAKE="$v" ;;
        power_on) POWER_ON="$v" ;;
    esac
done < "$ARGS_FILE"

[ -n "$SCID" ] || exit 1

export CLASSPATH="$JAR_FILE"
exec /system/bin/app_process / com.genymobile.scrcpy.Server 3.1 \
    "scid=$SCID" \
    log_level=info \
    tunnel_forward=true \
    audio=false \
    "control=$CONTROL" \
    "max_size=$MAX_SIZE" \
    "max_fps=$MAX_FPS" \
    "video_bit_rate=$BIT_RATE" \
    "power_on=$POWER_ON" \
    "stay_awake=$STAY_AWAKE" \
    clipboard_autosync=true
