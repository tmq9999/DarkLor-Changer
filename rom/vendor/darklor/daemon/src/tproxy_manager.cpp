#include "darklor/tproxy_manager.h"

#include <sstream>
#include <stdexcept>

namespace darklor {

std::vector<std::string> BuildTproxyRules(const ProxySpec& spec, uint16_t local_port) {
    if ((spec.scheme != "socks5" && spec.scheme != "http") || spec.host.empty() || spec.port == 0) {
        throw std::invalid_argument("invalid proxy spec");
    }
    const std::string port = std::to_string(local_port);
    return {
        "iptables -t mangle -N DARKLOR_TPROXY",
        "iptables -t mangle -F DARKLOR_TPROXY",
        "iptables -t mangle -A DARKLOR_TPROXY -d 127.0.0.0/8 -j RETURN",
        "iptables -t mangle -A DARKLOR_TPROXY -d 10.0.0.0/8 -j RETURN",
        "iptables -t mangle -A DARKLOR_TPROXY -d 172.16.0.0/12 -j RETURN",
        "iptables -t mangle -A DARKLOR_TPROXY -d 192.168.0.0/16 -j RETURN",
        "iptables -t mangle -A DARKLOR_TPROXY -d 169.254.0.0/16 -j RETURN",
        "iptables -t mangle -A DARKLOR_TPROXY -p tcp -m owner --uid-owner 10000-99999 -j TPROXY --on-ip 127.0.0.1 --on-port " + port + " --tproxy-mark 0x1/0x1",
        "iptables -t mangle -A DARKLOR_TPROXY -p udp --dport 53 -m owner --uid-owner 10000-99999 -j TPROXY --on-ip 127.0.0.1 --on-port " + port + " --tproxy-mark 0x1/0x1",
        "iptables -t mangle -A OUTPUT -j DARKLOR_TPROXY",
        "ip rule add fwmark 1 lookup 100",
        "ip route add local 0.0.0.0/0 dev lo table 100",
        "ip6tables -N DARKLOR_V6_DROP",
        "ip6tables -F DARKLOR_V6_DROP",
        "ip6tables -A DARKLOR_V6_DROP -j DROP",
        "ip6tables -A OUTPUT -m owner --uid-owner 10000-99999 -j DARKLOR_V6_DROP",
        "start hev-socks5-tproxy " + SerializeProxyConfig(spec),
        "iptables -F DARKLOR_FAILCLOSED",
        "iptables -X DARKLOR_FAILCLOSED",
        "ip6tables -F DARKLOR_FAILCLOSED",
        "ip6tables -X DARKLOR_FAILCLOSED",
    };
}

std::string SerializeProxyConfig(const ProxySpec& spec) {
    std::ostringstream out;
    out << "scheme=" << spec.scheme << '\n'
        << "host=" << spec.host << '\n'
        << "port=" << spec.port << '\n'
        << "user=" << spec.user << '\n'
        << "pass=" << spec.pass << '\n'
        << "fail_closed=" << (spec.fail_closed ? "1" : "0") << '\n';
    return out.str();
}

}  // namespace darklor
