#!/system/bin/sh

CONF=${DARKLOR_PROXY_CONF:-/cache/darklor/proxy.conf}
IPTABLES=${IPTABLES:-/system/bin/iptables-wrapper-1.0}
IP6TABLES=${IP6TABLES:-/system/bin/ip6tables-wrapper-1.0}

install_guard() {
    $IPTABLES -w -N oem_darklor_guard 2>/dev/null || true
    $IPTABLES -w -F oem_darklor_guard
    $IPTABLES -w -A oem_darklor_guard -d 10.99.0.0/16 -p tcp -j REJECT --reject-with tcp-reset
    $IPTABLES -w -A oem_darklor_guard -d 10.99.0.0/16 -j REJECT --reject-with icmp-port-unreachable
    $IPTABLES -w -A oem_darklor_guard -p tcp --dport 41935 -j REJECT --reject-with tcp-reset
    $IPTABLES -w -A oem_darklor_guard -p udp --dport 41935 -j REJECT --reject-with icmp-port-unreachable
    $IPTABLES -w -A oem_darklor_guard -p tcp --dport 41936 -j REJECT --reject-with tcp-reset
    $IPTABLES -w -A oem_darklor_guard -p udp --dport 41936 -j REJECT --reject-with icmp-port-unreachable
    $IPTABLES -w -A oem_darklor_guard -p tcp --dport 12345 -m conntrack ! --ctstate DNAT -j REJECT --reject-with tcp-reset
    $IPTABLES -w -A oem_darklor_guard -p udp --dport 12345 -m conntrack ! --ctstate DNAT -j REJECT --reject-with icmp-port-unreachable
    $IPTABLES -w -D OUTPUT -m owner --uid-owner 10000-99999 -j oem_darklor_guard 2>/dev/null || true
    $IPTABLES -w -I OUTPUT 1 -m owner --uid-owner 10000-99999 -j oem_darklor_guard

    $IP6TABLES -w -N oem_darklor_guard 2>/dev/null || true
    $IP6TABLES -w -F oem_darklor_guard
    $IP6TABLES -w -A oem_darklor_guard -p tcp --dport 41935 -j REJECT --reject-with tcp-reset
    $IP6TABLES -w -A oem_darklor_guard -p udp --dport 41935 -j REJECT --reject-with icmp6-port-unreachable
    $IP6TABLES -w -A oem_darklor_guard -p tcp --dport 41936 -j REJECT --reject-with tcp-reset
    $IP6TABLES -w -A oem_darklor_guard -p udp --dport 41936 -j REJECT --reject-with icmp6-port-unreachable
    $IP6TABLES -w -A oem_darklor_guard -p tcp --dport 12345 -j REJECT --reject-with tcp-reset
    $IP6TABLES -w -A oem_darklor_guard -p udp --dport 12345 -j REJECT --reject-with icmp6-port-unreachable
    $IP6TABLES -w -D OUTPUT -m owner --uid-owner 10000-99999 -j oem_darklor_guard 2>/dev/null || true
    $IP6TABLES -w -I OUTPUT 1 -m owner --uid-owner 10000-99999 -j oem_darklor_guard
}

# Always install permanent port & USB-subnet firewall on real post-fs-data boot (before Zygote).
if [ "${DARKLOR_INSTALL_GUARD:-0}" = "1" ] || [ -z "${DARKLOR_PROXY_CONF:-}" ]; then
    install_guard
fi

# Fail-open by default when no proxy is configured so Play Store, GMS, and user apps have internet.
# Only arm oem_darklor_fc when proxy.conf exists with a non-empty host= AND fail_closed=1|true|yes.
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

$IPTABLES -w -N oem_darklor_fc 2>/dev/null || true
$IPTABLES -w -F oem_darklor_fc
$IPTABLES -w -A oem_darklor_fc -d 127.0.0.0/8 -j RETURN
$IPTABLES -w -A oem_darklor_fc -d 10.0.0.0/8 -j RETURN
$IPTABLES -w -A oem_darklor_fc -d 172.16.0.0/12 -j RETURN
$IPTABLES -w -A oem_darklor_fc -d 192.168.0.0/16 -j RETURN
$IPTABLES -w -A oem_darklor_fc -p tcp -j REJECT --reject-with tcp-reset
$IPTABLES -w -A oem_darklor_fc -j DROP
$IPTABLES -w -D OUTPUT -m owner --uid-owner 10000-99999 -j oem_darklor_fc 2>/dev/null || true
$IPTABLES -w -I OUTPUT 1 -m owner --uid-owner 10000-99999 -j oem_darklor_fc

$IP6TABLES -w -N oem_darklor_fc 2>/dev/null || true
$IP6TABLES -w -F oem_darklor_fc
$IP6TABLES -w -A oem_darklor_fc -d ::1/128 -j RETURN
$IP6TABLES -w -A oem_darklor_fc -d fc00::/7 -j RETURN
$IP6TABLES -w -A oem_darklor_fc -d fe80::/10 -j RETURN
$IP6TABLES -w -A oem_darklor_fc -j DROP
$IP6TABLES -w -D OUTPUT -m owner --uid-owner 10000-99999 -j oem_darklor_fc 2>/dev/null || true
$IP6TABLES -w -I OUTPUT 1 -m owner --uid-owner 10000-99999 -j oem_darklor_fc

exit 0
