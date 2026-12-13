#!/system/bin/sh

CONF=${DARKLOR_PROXY_CONF:-/cache/darklor/proxy.conf}
IPTABLES=${IPTABLES:-/system/bin/iptables}
IP6TABLES=${IP6TABLES:-/system/bin/ip6tables}

# Fail-open by default when no proxy is configured so Play Store, GMS, and user apps have internet.
# Only arm DARKLOR_FAILCLOSED when proxy.conf exists with a non-empty host= AND fail_closed=1|true|yes.
[ -f "$CONF" ] || exit 0

trim_ws() {
    s="$1"
    cr=$(printf '\r')
    while :; do
        case "$s" in
            *"$cr") s=${s%"$cr"} ;;
            *) break ;;
        esac
    done
    while :; do
        case "$s" in
            ' '*|'	'*) s=${s#?} ;;
            *) break ;;
        esac
    done
    while :; do
        case "$s" in
            *' '|*'	') s=${s%?} ;;
            *) break ;;
        esac
    done
    printf '%s' "$s"
}

host_val=""
fc_val=""
while IFS= read -r line || [ -n "$line" ]; do
    case "$line" in
        host=*)
            host_val=${line#host=}
            ;;
        fail_closed=*)
            fc_val=${line#fail_closed=}
            ;;
    esac
done < "$CONF"

host_trimmed=$(trim_ws "$host_val")
fc_trimmed=$(trim_ws "$fc_val")

[ -n "$host_trimmed" ] || exit 0

fail_closed=0
case "$fc_trimmed" in
    1|true|yes|TRUE|YES) fail_closed=1 ;;
esac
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
