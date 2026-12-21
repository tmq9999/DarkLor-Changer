#include "darklor/tproxy_manager.h"

#include "darklor/darklor_num.h"
#include "darklor/profile_kv.h"

#include <cerrno>
#include <fcntl.h>
#include <stdexcept>
#include <unistd.h>

namespace darklor {
namespace {

// AOSP /system/bin/ip{,6}tables-wrapper-1.0 transitions darklord -> u:r:netutils_wrapper:s0,
// which is the CTS-blessed domain permitted by bpfloader.te/network_stack.te to reload tables
// containing netd's xt_bpf programs when managing oem_* vendor chains with -w.
constexpr const char* kIptablesBin = "/system/bin/iptables-wrapper-1.0";
constexpr const char* kIp6tablesBin = "/system/bin/ip6tables-wrapper-1.0";

bool IsSafeHost(std::string_view host) {
    if (host.empty() || host.size() > 253 || host.front() == '-') {
        return false;
    }
    for (const unsigned char c : host) {
        const bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                        (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '_' || c == ':';
        if (!ok) {
            return false;
        }
    }
    return true;
}

bool IsSafeCredential(std::string_view value) {
    if (value.size() > 255) {
        return false;
    }
    for (const unsigned char c : value) {
        if (c <= 0x20 || c >= 0x7f) {
            return false;
        }
        switch (c) {
            case '\'':
            case '"':
            case '\\':
            case '`':
            case '$':
            case ';':
            case '&':
            case '|':
            case '<':
            case '>':
            case '(':
            case ')':
            case '{':
            case '}':
            case '[':
            case ']':
            case '#':
            case '!':
            case '*':
            case '?':
            case '~':
                return false;
            default:
                break;
        }
    }
    return true;
}

std::string JoinArgvSummary(const std::vector<std::string>& argv) {
    std::string out;
    for (size_t i = 0; i < argv.size(); ++i) {
        if (i > 0) out.push_back(' ');
        out += argv[i];
    }
    return out;
}

std::string_view TrimAsciiWs(std::string_view sv) {
    while (!sv.empty() && IsSpaceAscii(sv.front())) sv.remove_prefix(1);
    while (!sv.empty() && IsSpaceAscii(sv.back())) sv.remove_suffix(1);
    return sv;
}

}  // namespace

bool ValidateProxySpec(const ProxySpec& spec) {
    if (spec.scheme != "socks5" && spec.scheme != "http") {
        return false;
    }
    if (spec.port == 0 || !IsSafeHost(spec.host)) {
        return false;
    }
    if (!IsSafeCredential(spec.user) || !IsSafeCredential(spec.pass)) {
        return false;
    }
    return true;
}

std::vector<std::string> BuildTproxyRules(const ProxySpec& spec, uint16_t local_port) {
    if (!ValidateProxySpec(spec) || local_port == 0) {
        throw std::invalid_argument("invalid proxy spec");
    }
    auto format_rule = [](const RuleStep& step) {
        std::string s = JoinArgvSummary(step.argv);
        constexpr std::string_view kSysBin = "/system/bin/";
        if (s.rfind(kSysBin, 0) == 0) {
            s.erase(0, kSysBin.size());
        }
        return s;
    };
    std::vector<std::string> out;
    for (const auto& step : BuildTproxyApplySteps(local_port)) {
        out.push_back(format_rule(step));
    }
    out.push_back("start hev-socks5-tproxy " + SerializeProxyConfig(spec));
    for (const auto& step : BuildFailClosedDisarmSteps()) {
        out.push_back(format_rule(step));
    }
    return out;
}

std::string SerializeProxyConfig(const ProxySpec& spec) {
    if (!ValidateProxySpec(spec)) {
        throw std::invalid_argument("invalid proxy spec");
    }
    return "scheme=" + spec.scheme + "\n"
         + "host=" + spec.host + "\n"
         + "port=" + U64ToString(spec.port) + "\n"
         + "user=" + spec.user + "\n"
         + "pass=" + spec.pass + "\n"
         + "fail_closed=" + (spec.fail_closed ? "1" : "0") + "\n";
}

std::optional<ProxySpec> ParseProxyConfig(std::string_view raw) {
    ProxySpec spec;
    spec.scheme = "socks5";
    spec.fail_closed = false;
    bool saw_port = false;

    size_t pos = 0;
    while (pos < raw.size()) {
        const size_t nl = raw.find('\n', pos);
        std::string_view line = (nl == std::string_view::npos) ? raw.substr(pos) : raw.substr(pos, nl - pos);
        pos = (nl == std::string_view::npos) ? raw.size() : nl + 1;
        if (!line.empty() && line.back() == '\r') line.remove_suffix(1);
        const size_t eq = line.find('=');
        if (eq == std::string_view::npos) continue;
        const std::string_view key = TrimAsciiWs(line.substr(0, eq));
        const std::string_view val = TrimAsciiWs(line.substr(eq + 1));

        if (key == "scheme") {
            spec.scheme = std::string(val);
        } else if (key == "host") {
            spec.host = std::string(val);
        } else if (key == "port") {
            long long parsed = 0;
            if (!ParseStrictLong(val, &parsed) || parsed <= 0 || parsed > 65535) {
                return std::nullopt;
            }
            spec.port = static_cast<uint16_t>(parsed);
            saw_port = true;
        } else if (key == "user") {
            spec.user = std::string(val);
        } else if (key == "pass") {
            spec.pass = std::string(val);
        } else if (key == "fail_closed") {
            spec.fail_closed = (val == "1" || val == "true" || val == "yes" || val == "TRUE" || val == "YES");
        }
    }

    if (!saw_port || !ValidateProxySpec(spec)) {
        return std::nullopt;
    }
    return spec;
}

std::string GenerateHevSocks5Yaml(const ProxySpec& spec, uint16_t local_port) {
    if (!ValidateProxySpec(spec) || local_port == 0) {
        throw std::invalid_argument("invalid proxy spec");
    }
    std::string out;
    out.reserve(512);
    out += "tunnel:\n";
    out += "  name: darklor-tproxy\n";
    out += "  type: " + spec.scheme + "\n";
    out += "socks5:\n";
    out += "  port: " + U64ToString(spec.port) + "\n";
    out += "  address: '" + spec.host + "'\n";
    out += "  udp: 'udp'\n";
    if (!spec.user.empty()) {
        out += "  username: '" + spec.user + "'\n";
    }
    if (!spec.pass.empty()) {
        out += "  password: '" + spec.pass + "'\n";
    }
    out += "tcp:\n";
    out += "  port: " + U64ToString(local_port) + "\n";
    out += "  address: '127.0.0.1'\n";
    out += "udp:\n";
    out += "  port: " + U64ToString(local_port) + "\n";
    out += "  address: '127.0.0.1'\n";
    out += "misc:\n";
    out += "  task-stack-size: 81920\n";
    out += "  connect-timeout: 5000\n";
    out += "  read-write-timeout: 60000\n";
    out += "  fail-closed: ";
    out += (spec.fail_closed ? "true\n" : "false\n");
    return out;
}

std::vector<RuleStep> BuildPermanentGuardSteps(uint16_t local_port) {
    const std::string port = U64ToString(local_port == 0 ? 12345 : local_port);
    return {
        // Permanent app-isolation guard (active even when proxy is disabled):
        // blocks app UIDs (10000-99999) from probing darklord (:41935), discovery (:41936),
        // direct TPROXY listener (:12345 without DNAT state), and USB-Direct 10.99.0.0/16.
        {{kIptablesBin, "-w", "-N", "oem_darklor_guard"}, true},
        {{kIptablesBin, "-w", "-F", "oem_darklor_guard"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_guard", "-d", "10.99.0.0/16", "-p", "tcp",
          "-j", "REJECT", "--reject-with", "tcp-reset"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_guard", "-d", "10.99.0.0/16",
          "-j", "REJECT", "--reject-with", "icmp-port-unreachable"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_guard", "-p", "tcp", "--dport", "41935",
          "-j", "REJECT", "--reject-with", "tcp-reset"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_guard", "-p", "udp", "--dport", "41935",
          "-j", "REJECT", "--reject-with", "icmp-port-unreachable"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_guard", "-p", "tcp", "--dport", "41936",
          "-j", "REJECT", "--reject-with", "tcp-reset"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_guard", "-p", "udp", "--dport", "41936",
          "-j", "REJECT", "--reject-with", "icmp-port-unreachable"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_guard", "-p", "tcp", "--dport", port,
          "-m", "conntrack", "!", "--ctstate", "DNAT",
          "-j", "REJECT", "--reject-with", "tcp-reset"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_guard", "-p", "udp", "--dport", port,
          "-m", "conntrack", "!", "--ctstate", "DNAT",
          "-j", "REJECT", "--reject-with", "icmp-port-unreachable"}, false},
        {{kIptablesBin, "-w", "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999",
          "-j", "oem_darklor_guard"}, true},
        {{kIptablesBin, "-w", "-I", "OUTPUT", "1", "-m", "owner", "--uid-owner", "10000-99999",
          "-j", "oem_darklor_guard"}, false},

        {{kIp6tablesBin, "-w", "-N", "oem_darklor_guard"}, true},
        {{kIp6tablesBin, "-w", "-F", "oem_darklor_guard"}, false},
        {{kIp6tablesBin, "-w", "-A", "oem_darklor_guard", "-p", "tcp", "--dport", "41935",
          "-j", "REJECT", "--reject-with", "tcp-reset"}, false},
        {{kIp6tablesBin, "-w", "-A", "oem_darklor_guard", "-p", "udp", "--dport", "41935",
          "-j", "REJECT", "--reject-with", "icmp6-port-unreachable"}, false},
        {{kIp6tablesBin, "-w", "-A", "oem_darklor_guard", "-p", "tcp", "--dport", "41936",
          "-j", "REJECT", "--reject-with", "tcp-reset"}, false},
        {{kIp6tablesBin, "-w", "-A", "oem_darklor_guard", "-p", "udp", "--dport", "41936",
          "-j", "REJECT", "--reject-with", "icmp6-port-unreachable"}, false},
        {{kIp6tablesBin, "-w", "-A", "oem_darklor_guard", "-p", "tcp", "--dport", port,
          "-j", "REJECT", "--reject-with", "tcp-reset"}, false},
        {{kIp6tablesBin, "-w", "-A", "oem_darklor_guard", "-p", "udp", "--dport", port,
          "-j", "REJECT", "--reject-with", "icmp6-port-unreachable"}, false},
        {{kIp6tablesBin, "-w", "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999",
          "-j", "oem_darklor_guard"}, true},
        {{kIp6tablesBin, "-w", "-I", "OUTPUT", "1", "-m", "owner", "--uid-owner", "10000-99999",
          "-j", "oem_darklor_guard"}, false},
    };
}

std::vector<RuleStep> BuildTproxyApplySteps(uint16_t local_port) {
    const std::string port = U64ToString(local_port);
    const std::string gid = U64ToString(kTproxyBypassGid);
    std::vector<RuleStep> steps = BuildPermanentGuardSteps(local_port);

    const std::vector<RuleStep> proxy_steps = {
        // 1. Global DNS interception (oem_darklor_dns) for ALL non-tproxy processes (! --gid-owner 2999),
        //    including netd (UID 0 / AID_DNS 1051) and DNS queries targeting LAN routers (:53).
        {{kIptablesBin, "-w", "-t", "nat", "-N", "oem_darklor_dns"}, true},
        {{kIptablesBin, "-w", "-t", "nat", "-F", "oem_darklor_dns"}, false},
        {{kIptablesBin, "-w", "-t", "nat", "-A", "oem_darklor_dns", "-p", "udp", "--dport", "53",
          "-j", "REDIRECT", "--to-ports", port}, false},
        {{kIptablesBin, "-w", "-t", "nat", "-A", "oem_darklor_dns", "-p", "tcp", "--dport", "53",
          "-j", "REDIRECT", "--to-ports", port}, false},

        // 2. IPv4 NAT REDIRECT for app UIDs (10000-99999): tunnels DNS (UDP/TCP 53) and all public
        //    TCP to 127.0.0.1:local_port without touching netd Fwmark.netId.
        {{kIptablesBin, "-w", "-t", "nat", "-N", "oem_darklor_nat"}, true},
        {{kIptablesBin, "-w", "-t", "nat", "-F", "oem_darklor_nat"}, false},
        {{kIptablesBin, "-w", "-t", "nat", "-A", "oem_darklor_nat", "-d", "127.0.0.0/8", "-j", "RETURN"}, false},
        {{kIptablesBin, "-w", "-t", "nat", "-A", "oem_darklor_nat", "-p", "udp", "--dport", "53",
          "-j", "REDIRECT", "--to-ports", port}, false},
        {{kIptablesBin, "-w", "-t", "nat", "-A", "oem_darklor_nat", "-p", "tcp", "--dport", "53",
          "-j", "REDIRECT", "--to-ports", port}, false},
        {{kIptablesBin, "-w", "-t", "nat", "-A", "oem_darklor_nat", "-d", "10.0.0.0/8", "-j", "RETURN"}, false},
        {{kIptablesBin, "-w", "-t", "nat", "-A", "oem_darklor_nat", "-d", "172.16.0.0/12", "-j", "RETURN"}, false},
        {{kIptablesBin, "-w", "-t", "nat", "-A", "oem_darklor_nat", "-d", "192.168.0.0/16", "-j", "RETURN"}, false},
        {{kIptablesBin, "-w", "-t", "nat", "-A", "oem_darklor_nat", "-d", "169.254.0.0/16", "-j", "RETURN"}, false},
        {{kIptablesBin, "-w", "-t", "nat", "-A", "oem_darklor_nat", "-d", "224.0.0.0/4", "-j", "RETURN"}, false},
        {{kIptablesBin, "-w", "-t", "nat", "-A", "oem_darklor_nat", "-p", "tcp",
          "-j", "REDIRECT", "--to-ports", port}, false},
        {{kIptablesBin, "-w", "-t", "nat", "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999",
          "-j", "oem_darklor_nat"}, true},
        {{kIptablesBin, "-w", "-t", "nat", "-I", "OUTPUT", "1", "-m", "owner", "--uid-owner", "10000-99999",
          "-j", "oem_darklor_nat"}, false},
        {{kIptablesBin, "-w", "-t", "nat", "-D", "OUTPUT", "-m", "owner", "!", "--gid-owner", gid,
          "-j", "oem_darklor_dns"}, true},
        {{kIptablesBin, "-w", "-t", "nat", "-I", "OUTPUT", "1", "-m", "owner", "!", "--gid-owner", gid,
          "-j", "oem_darklor_dns"}, false},

        // 3. Reject DoT (:853) in IPv4 and both :53/:853 in IPv6 for ! --gid-owner 2999 so netd
        //    Private DNS / IPv6 resolver immediately falls back to IPv4 :53 through hev-socks5-tproxy.
        {{kIptablesBin, "-w", "-N", "oem_darklor_dns_blk"}, true},
        {{kIptablesBin, "-w", "-F", "oem_darklor_dns_blk"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_dns_blk", "-p", "tcp", "--dport", "853",
          "-j", "REJECT", "--reject-with", "tcp-reset"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_dns_blk", "-p", "udp", "--dport", "853",
          "-j", "REJECT", "--reject-with", "icmp-port-unreachable"}, false},
        {{kIptablesBin, "-w", "-D", "OUTPUT", "-m", "owner", "!", "--gid-owner", gid,
          "-j", "oem_darklor_dns_blk"}, true},
        {{kIptablesBin, "-w", "-I", "OUTPUT", "1", "-m", "owner", "!", "--gid-owner", gid,
          "-j", "oem_darklor_dns_blk"}, false},

        {{kIp6tablesBin, "-w", "-N", "oem_darklor_dns_blk"}, true},
        {{kIp6tablesBin, "-w", "-F", "oem_darklor_dns_blk"}, false},
        {{kIp6tablesBin, "-w", "-A", "oem_darklor_dns_blk", "-p", "udp", "--dport", "53",
          "-j", "REJECT", "--reject-with", "icmp6-port-unreachable"}, false},
        {{kIp6tablesBin, "-w", "-A", "oem_darklor_dns_blk", "-p", "tcp", "--dport", "53",
          "-j", "REJECT", "--reject-with", "tcp-reset"}, false},
        {{kIp6tablesBin, "-w", "-A", "oem_darklor_dns_blk", "-p", "tcp", "--dport", "853",
          "-j", "REJECT", "--reject-with", "tcp-reset"}, false},
        {{kIp6tablesBin, "-w", "-A", "oem_darklor_dns_blk", "-p", "udp", "--dport", "853",
          "-j", "REJECT", "--reject-with", "icmp6-port-unreachable"}, false},
        {{kIp6tablesBin, "-w", "-D", "OUTPUT", "-m", "owner", "!", "--gid-owner", gid,
          "-j", "oem_darklor_dns_blk"}, true},
        {{kIp6tablesBin, "-w", "-I", "OUTPUT", "1", "-m", "owner", "!", "--gid-owner", gid,
          "-j", "oem_darklor_dns_blk"}, false},

        // 4. Block direct RFC1918 / link-local LAN access from app UIDs while proxy is active
        //    (note: DNS to LAN router :53 was already DNAT-redirected to 127.0.0.1:local_port in nat OUTPUT).
        {{kIptablesBin, "-w", "-N", "oem_darklor_lan"}, true},
        {{kIptablesBin, "-w", "-F", "oem_darklor_lan"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_lan", "-d", "10.0.0.0/8", "-p", "tcp",
          "-j", "REJECT", "--reject-with", "tcp-reset"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_lan", "-d", "10.0.0.0/8",
          "-j", "REJECT", "--reject-with", "icmp-port-unreachable"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_lan", "-d", "172.16.0.0/12", "-p", "tcp",
          "-j", "REJECT", "--reject-with", "tcp-reset"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_lan", "-d", "172.16.0.0/12",
          "-j", "REJECT", "--reject-with", "icmp-port-unreachable"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_lan", "-d", "192.168.0.0/16", "-p", "tcp",
          "-j", "REJECT", "--reject-with", "tcp-reset"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_lan", "-d", "192.168.0.0/16",
          "-j", "REJECT", "--reject-with", "icmp-port-unreachable"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_lan", "-d", "169.254.0.0/16", "-p", "tcp",
          "-j", "REJECT", "--reject-with", "tcp-reset"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_lan", "-d", "169.254.0.0/16",
          "-j", "REJECT", "--reject-with", "icmp-port-unreachable"}, false},
        {{kIptablesBin, "-w", "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999",
          "-j", "oem_darklor_lan"}, true},
        {{kIptablesBin, "-w", "-I", "OUTPUT", "1", "-m", "owner", "--uid-owner", "10000-99999",
          "-j", "oem_darklor_lan"}, false},

        // 5. IPv4 UDP leak & QUIC (UDP 443) fast-reject so Cronet/Play Store/GMS/Google One
        //    immediately fall back to TCP 443 through the proxy and WebRTC STUN never leaks direct IP.
        {{kIptablesBin, "-w", "-N", "oem_darklor_udp"}, true},
        {{kIptablesBin, "-w", "-F", "oem_darklor_udp"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_udp", "-d", "127.0.0.0/8", "-j", "RETURN"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_udp", "-p", "udp", "--dport", "53", "-j", "RETURN"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_udp", "-p", "udp",
          "-j", "REJECT", "--reject-with", "icmp-port-unreachable"}, false},
        {{kIptablesBin, "-w", "-D", "OUTPUT", "-p", "udp", "-m", "owner", "--uid-owner", "10000-99999",
          "-j", "oem_darklor_udp"}, true},
        {{kIptablesBin, "-w", "-I", "OUTPUT", "1", "-p", "udp", "-m", "owner", "--uid-owner", "10000-99999",
          "-j", "oem_darklor_udp"}, false},

        // 6. IPv6 app traffic block (Happy Eyeballs TCP reset + UDP drop, including ULA/link-local LAN).
        {{kIp6tablesBin, "-w", "-N", "oem_darklor_v6"}, true},
        {{kIp6tablesBin, "-w", "-F", "oem_darklor_v6"}, false},
        {{kIp6tablesBin, "-w", "-A", "oem_darklor_v6", "-d", "::1/128", "-j", "RETURN"}, false},
        {{kIp6tablesBin, "-w", "-A", "oem_darklor_v6", "-p", "tcp",
          "-j", "REJECT", "--reject-with", "tcp-reset"}, false},
        {{kIp6tablesBin, "-w", "-A", "oem_darklor_v6", "-j", "DROP"}, false},
        {{kIp6tablesBin, "-w", "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999",
          "-j", "oem_darklor_v6"}, true},
        {{kIp6tablesBin, "-w", "-I", "OUTPUT", "1", "-m", "owner", "--uid-owner", "10000-99999",
          "-j", "oem_darklor_v6"}, false},
    };
    steps.insert(steps.end(), proxy_steps.begin(), proxy_steps.end());
    return steps;
}

std::vector<RuleStep> BuildFailClosedArmSteps() {
    return {
        {{kIptablesBin, "-w", "-N", "oem_darklor_fc"}, true},
        {{kIptablesBin, "-w", "-F", "oem_darklor_fc"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_fc", "-d", "127.0.0.0/8", "-j", "RETURN"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_fc", "-d", "10.0.0.0/8", "-j", "RETURN"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_fc", "-d", "172.16.0.0/12", "-j", "RETURN"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_fc", "-d", "192.168.0.0/16", "-j", "RETURN"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_fc", "-p", "tcp", "-j", "REJECT", "--reject-with", "tcp-reset"}, false},
        {{kIptablesBin, "-w", "-A", "oem_darklor_fc", "-j", "DROP"}, false},
        {{kIptablesBin, "-w", "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999", "-j", "oem_darklor_fc"}, true},
        {{kIptablesBin, "-w", "-I", "OUTPUT", "1", "-m", "owner", "--uid-owner", "10000-99999", "-j", "oem_darklor_fc"}, false},

        {{kIp6tablesBin, "-w", "-N", "oem_darklor_fc"}, true},
        {{kIp6tablesBin, "-w", "-F", "oem_darklor_fc"}, false},
        {{kIp6tablesBin, "-w", "-A", "oem_darklor_fc", "-d", "::1/128", "-j", "RETURN"}, false},
        {{kIp6tablesBin, "-w", "-A", "oem_darklor_fc", "-d", "fc00::/7", "-j", "RETURN"}, false},
        {{kIp6tablesBin, "-w", "-A", "oem_darklor_fc", "-d", "fe80::/10", "-j", "RETURN"}, false},
        {{kIp6tablesBin, "-w", "-A", "oem_darklor_fc", "-j", "DROP"}, false},
        {{kIp6tablesBin, "-w", "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999", "-j", "oem_darklor_fc"}, true},
        {{kIp6tablesBin, "-w", "-I", "OUTPUT", "1", "-m", "owner", "--uid-owner", "10000-99999", "-j", "oem_darklor_fc"}, false},
    };
}

std::vector<RuleStep> BuildFailClosedDisarmSteps() {
    return {
        {{kIptablesBin, "-w", "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999", "-j", "oem_darklor_fc"}, true},
        {{kIptablesBin, "-w", "-F", "oem_darklor_fc"}, true},
        {{kIptablesBin, "-w", "-X", "oem_darklor_fc"}, true},
        {{kIp6tablesBin, "-w", "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999", "-j", "oem_darklor_fc"}, true},
        {{kIp6tablesBin, "-w", "-F", "oem_darklor_fc"}, true},
        {{kIp6tablesBin, "-w", "-X", "oem_darklor_fc"}, true},
    };
}

std::vector<RuleStep> BuildTproxyTeardownSteps() {
    const std::string gid = U64ToString(kTproxyBypassGid);
    return {
        {{kIptablesBin, "-w", "-t", "nat", "-D", "OUTPUT", "-m", "owner", "!", "--gid-owner", gid, "-j", "oem_darklor_dns"}, true},
        {{kIptablesBin, "-w", "-t", "nat", "-F", "oem_darklor_dns"}, true},
        {{kIptablesBin, "-w", "-t", "nat", "-X", "oem_darklor_dns"}, true},
        {{kIptablesBin, "-w", "-t", "nat", "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999", "-j", "oem_darklor_nat"}, true},
        {{kIptablesBin, "-w", "-t", "nat", "-F", "oem_darklor_nat"}, true},
        {{kIptablesBin, "-w", "-t", "nat", "-X", "oem_darklor_nat"}, true},
        {{kIptablesBin, "-w", "-D", "OUTPUT", "-m", "owner", "!", "--gid-owner", gid, "-j", "oem_darklor_dns_blk"}, true},
        {{kIptablesBin, "-w", "-F", "oem_darklor_dns_blk"}, true},
        {{kIptablesBin, "-w", "-X", "oem_darklor_dns_blk"}, true},
        {{kIp6tablesBin, "-w", "-D", "OUTPUT", "-m", "owner", "!", "--gid-owner", gid, "-j", "oem_darklor_dns_blk"}, true},
        {{kIp6tablesBin, "-w", "-F", "oem_darklor_dns_blk"}, true},
        {{kIp6tablesBin, "-w", "-X", "oem_darklor_dns_blk"}, true},
        {{kIptablesBin, "-w", "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999", "-j", "oem_darklor_lan"}, true},
        {{kIptablesBin, "-w", "-F", "oem_darklor_lan"}, true},
        {{kIptablesBin, "-w", "-X", "oem_darklor_lan"}, true},
        {{kIptablesBin, "-w", "-D", "OUTPUT", "-p", "udp", "-m", "owner", "--uid-owner", "10000-99999", "-j", "oem_darklor_udp"}, true},
        {{kIptablesBin, "-w", "-F", "oem_darklor_udp"}, true},
        {{kIptablesBin, "-w", "-X", "oem_darklor_udp"}, true},
        {{kIp6tablesBin, "-w", "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999", "-j", "oem_darklor_v6"}, true},
        {{kIp6tablesBin, "-w", "-F", "oem_darklor_v6"}, true},
        {{kIp6tablesBin, "-w", "-X", "oem_darklor_v6"}, true},
    };
}

TproxyManager::TproxyManager(std::string config_dir,
                             ProcessRunner runner,
                             uint16_t local_port,
                             std::string tproxy_bin,
                             int cmd_timeout_ms)
    : config_dir_(std::move(config_dir)),
      runner_(std::move(runner)),
      local_port_(local_port),
      tproxy_bin_(std::move(tproxy_bin)),
      cmd_timeout_ms_(cmd_timeout_ms) {
    while (config_dir_.size() > 1 && config_dir_.back() == '/') {
        config_dir_.pop_back();
    }
    if (config_dir_.empty()) {
        config_dir_ = "/cache/darklor";
    }
    ProcessRunner defaults = DefaultProcessRunner("hev-socks5-tproxy");
    if (!runner_.run) runner_.run = std::move(defaults.run);
    if (!runner_.spawn) runner_.spawn = std::move(defaults.spawn);
    if (!runner_.stop) runner_.stop = std::move(defaults.stop);
    if (!runner_.is_alive) runner_.is_alive = std::move(defaults.is_alive);
}

std::string TproxyManager::PathFor(const char* leaf) const {
    return config_dir_ + "/" + leaf;
}

pid_t TproxyManager::ReadPidFile() const {
    const int fd = ::open(PathFor("hev-socks5-tproxy.pid").c_str(), O_RDONLY | O_CLOEXEC);
    if (fd < 0) return -1;
    char buf[32];
    const ssize_t n = ::read(fd, buf, sizeof(buf) - 1);
    ::close(fd);
    if (n <= 0) return -1;
    std::string_view sv(buf, static_cast<size_t>(n));
    while (!sv.empty() && IsSpaceAscii(sv.back())) {
        sv.remove_suffix(1);
    }
    long long parsed = 0;
    if (!ParseStrictLong(sv, &parsed) || parsed <= 1) {
        return -1;
    }
    return static_cast<pid_t>(parsed);
}

bool TproxyManager::WritePidFile(pid_t pid) const {
    return AtomicWriteFile(PathFor("hev-socks5-tproxy.pid"), LongToString(static_cast<long>(pid)) + "\n", 0600);
}

void TproxyManager::RemovePidFile() const {
    (void)::unlink(PathFor("hev-socks5-tproxy.pid").c_str());
}

bool TproxyManager::RunSteps(const std::vector<RuleStep>& steps, size_t* applied_count, std::string* failed_step) const {
    for (const auto& step : steps) {
        const CommandResult res = runner_.run(step.argv, cmd_timeout_ms_, false);
        if (res.ok) {
            if (applied_count != nullptr) ++(*applied_count);
            continue;
        }
        if (!step.ignore_failure) {
            if (failed_step != nullptr) {
                *failed_step = JoinArgvSummary(step.argv);
            }
            return false;
        }
    }
    return true;
}

pid_t TproxyManager::TrackedPid() const {
    return ReadPidFile();
}

bool TproxyManager::IsActive() const {
    const pid_t pid = ReadPidFile();
    if (pid <= 1) return false;
    return runner_.is_alive(pid);
}

bool TproxyManager::InstallPermanentGuard() const {
    return RunSteps(BuildPermanentGuardSteps(local_port_), nullptr, nullptr);
}

TproxyResult TproxyManager::Apply(const ProxySpec& spec) {
    TproxyResult res;
    if (!ValidateProxySpec(spec) || local_port_ == 0) {
        res.error_code = "ERR_BAD_PAYLOAD";
        res.failed_step = "validate_proxy_spec";
        return res;
    }

    const std::string conf_path = PathFor("proxy.conf");
    const std::string yaml_path = PathFor("hev-socks5-tproxy.yml");
    const std::string conf_body = SerializeProxyConfig(spec);
    const std::string yaml_body = GenerateHevSocks5Yaml(spec, local_port_);

    // Arm fail-closed BEFORE stopping any prior proxy so there is no leak window during replacement.
    bool fail_closed_armed = false;
    if (spec.fail_closed) {
        fail_closed_armed = RunSteps(BuildFailClosedArmSteps(), nullptr, nullptr);
    }

    const pid_t old_pid = ReadPidFile();
    if (old_pid > 1) {
        (void)runner_.stop(old_pid, 1500);
        RemovePidFile();
    }
    (void)RunSteps(BuildTproxyTeardownSteps(), nullptr, nullptr);

    if (!AtomicWriteFile(conf_path, conf_body, 0600) || !AtomicWriteFile(yaml_path, yaml_body, 0600)) {
        res.error_code = "ERR_IO";
        res.failed_step = "write_proxy_config";
        res.fail_closed_armed = fail_closed_armed;
        return res;
    }

    const std::vector<std::string> launch_argv = {
        tproxy_bin_,
        "--config",
        conf_path,
        "--port",
        U64ToString(local_port_),
    };
    const pid_t pid = runner_.spawn(launch_argv);
    if (pid <= 1) {
        (void)::unlink(yaml_path.c_str());
        (void)::unlink(conf_path.c_str());
        res.error_code = "ERR_PROXY_FAILED";
        res.failed_step = "spawn_hev_socks5_tproxy";
        res.fail_closed_armed = fail_closed_armed;
        return res;
    }

    if (!WritePidFile(pid)) {
        (void)runner_.stop(pid, 1500);
        (void)::unlink(yaml_path.c_str());
        (void)::unlink(conf_path.c_str());
        res.error_code = "ERR_IO";
        res.failed_step = "write_pid_file";
        res.fail_closed_armed = fail_closed_armed;
        return res;
    }

    size_t applied_rules = 0;
    std::string failed_step;
    if (!RunSteps(BuildTproxyApplySteps(local_port_), &applied_rules, &failed_step)) {
        if (spec.fail_closed && !fail_closed_armed) {
            fail_closed_armed = RunSteps(BuildFailClosedArmSteps(), nullptr, nullptr);
        }
        (void)RunSteps(BuildTproxyTeardownSteps(), nullptr, nullptr);
        (void)runner_.stop(pid, 1500);
        RemovePidFile();
        (void)::unlink(yaml_path.c_str());
        (void)::unlink(conf_path.c_str());
        res.error_code = "ERR_PROXY_FAILED";
        res.failed_step = std::move(failed_step);
        res.fail_closed_armed = fail_closed_armed;
        return res;
    }

    if (!runner_.is_alive(pid)) {
        if (spec.fail_closed && !fail_closed_armed) {
            fail_closed_armed = RunSteps(BuildFailClosedArmSteps(), nullptr, nullptr);
        }
        (void)RunSteps(BuildTproxyTeardownSteps(), nullptr, nullptr);
        (void)runner_.stop(pid, 1500);
        RemovePidFile();
        (void)::unlink(yaml_path.c_str());
        (void)::unlink(conf_path.c_str());
        res.error_code = "ERR_PROXY_FAILED";
        res.failed_step = "tproxy_exited";
        res.fail_closed_armed = fail_closed_armed;
        return res;
    }

    // Disarm fail-closed ONLY after transparent proxy rules and hev-socks5-tproxy are both confirmed live.
    (void)RunSteps(BuildFailClosedDisarmSteps(), &applied_rules, nullptr);

    res.ok = true;
    res.active = true;
    res.fail_closed_armed = false;
    res.pid = pid;
    res.applied_rules = applied_rules;
    return res;
}

TproxyResult TproxyManager::Clear(bool keep_fail_closed) {
    TproxyResult res;
    bool fail_closed_armed = false;
    std::string failed_step;

    // 1. Arm fail-closed BEFORE removing proxy rules or killing the proxy process.
    if (keep_fail_closed) {
        fail_closed_armed = RunSteps(BuildFailClosedArmSteps(), nullptr, &failed_step);
    } else {
        (void)RunSteps(BuildFailClosedDisarmSteps(), nullptr, nullptr);
    }

    // 2. Remove NAT/UDP/IPv6 proxy chains cleanly (best-effort for partial states).
    (void)RunSteps(BuildTproxyTeardownSteps(), nullptr, nullptr);

    // 3. Stop running hev-socks5-tproxy process and clean PID file.
    const pid_t pid = ReadPidFile();
    if (pid > 1) {
        (void)runner_.stop(pid, 1500);
        res.pid = pid;
    }
    RemovePidFile();

    // 4. Clean proxy config files so reboot without a configured proxy stays fail-open.
    (void)::unlink(PathFor("hev-socks5-tproxy.yml").c_str());
    const std::string conf_path = PathFor("proxy.conf");
    if (::unlink(conf_path.c_str()) != 0 && errno != ENOENT) {
        res.error_code = "ERR_IO";
        res.failed_step = "unlink_proxy_conf";
        res.fail_closed_armed = fail_closed_armed;
        return res;
    }

    if (keep_fail_closed && !fail_closed_armed) {
        res.ok = false;
        res.active = false;
        res.fail_closed_armed = false;
        res.error_code = "ERR_PROXY_FAILED";
        res.failed_step = failed_step.empty() ? "arm_fail_closed" : std::move(failed_step);
        return res;
    }

    res.ok = true;
    res.active = false;
    res.fail_closed_armed = keep_fail_closed;
    return res;
}

}  // namespace darklor
