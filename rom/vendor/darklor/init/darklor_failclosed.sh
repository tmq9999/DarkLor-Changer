#!/system/bin/sh

CONF=/cache/darklor/proxy.conf
IPTABLES=${IPTABLES:-/system/bin/iptables}
IP6TABLES=${IP6TABLES:-/system/bin/ip6tables}

fail_closed=1
if [ -f "$CONF" ]; then
    value=$(/system/bin/toybox grep -E '^fail_closed=' "$CONF" | /system/bin/toybox tail -n 1 | /system/bin/toybox cut -d= -f2)
    case "$value" in
        0|false|no) fail_closed=0 ;;
    esac
fi
[ "$fail_closed" = "1" ] || exit 0

$IPTABLES -N DARKLOR_FAILCLOSED 2>/dev/null || true
$IPTABLES -F DARKLOR_FAILCLOSED
$IPTABLES -A DARKLOR_FAILCLOSED -d 127.0.0.0/8 -j RETURN
$IPTABLES -A DARKLOR_FAILCLOSED -d 10.0.0.0/8 -j RETURN
$IPTABLES -A DARKLOR_FAILCLOSED -d 172.16.0.0/12 -j RETURN
$IPTABLES -A DARKLOR_FAILCLOSED -d 192.168.0.0/16 -j RETURN
$IPTABLES -A DARKLOR_FAILCLOSED -p tcp -j REJECT --reject-with tcp-reset
$IPTABLES -A DARKLOR_FAILCLOSED -j DROP
$IPTABLES -C OUTPUT -m owner --uid-owner 10000-99999 -j DARKLOR_FAILCLOSED 2>/dev/null || \
    $IPTABLES -A OUTPUT -m owner --uid-owner 10000-99999 -j DARKLOR_FAILCLOSED

$IP6TABLES -N DARKLOR_FAILCLOSED 2>/dev/null || true
$IP6TABLES -F DARKLOR_FAILCLOSED
$IP6TABLES -A DARKLOR_FAILCLOSED -d ::1/128 -j RETURN
$IP6TABLES -A DARKLOR_FAILCLOSED -d fc00::/7 -j RETURN
$IP6TABLES -A DARKLOR_FAILCLOSED -j DROP
$IP6TABLES -C OUTPUT -m owner --uid-owner 10000-99999 -j DARKLOR_FAILCLOSED 2>/dev/null || \
    $IP6TABLES -A OUTPUT -m owner --uid-owner 10000-99999 -j DARKLOR_FAILCLOSED

exit 0
