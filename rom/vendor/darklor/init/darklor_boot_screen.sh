#!/system/bin/sh
# DarkLor boot-time always-on screen + disabled lockscreen enforcer.
# Runs once per boot as u:r:shell:s0 on sys.boot_completed=1 so both fresh
# installs and dirty flashes (preserving /data) never sleep or lock the screen.
/system/bin/settings put system screen_off_timeout 2147483647 >/dev/null 2>&1 || true
/system/bin/settings put system dim_screen 0 >/dev/null 2>&1 || true
/system/bin/settings put global stay_on_while_plugged_in 7 >/dev/null 2>&1 || true
/system/bin/settings put secure screensaver_enabled 0 >/dev/null 2>&1 || true
/system/bin/svc power stayon true >/dev/null 2>&1 || true
/system/bin/locksettings set-disabled true >/dev/null 2>&1 || true
/system/bin/wm dismiss-keyguard >/dev/null 2>&1 || true
exit 0
