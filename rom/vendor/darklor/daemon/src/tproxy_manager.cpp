#include "darklor/tproxy_manager.h"

#include "darklor/darklor_num.h"
#include "darklor/profile_kv.h"

#include <cerrno>
#include <fcntl.h>
#include <stdexcept>
#include <unistd.h>

namespace darklor {
namespace {

constexpr const char* kIptablesBin = "/system/bin/iptables";
constexpr const char* kIp6tablesBin = "/system/bin/ip6tables";
constexpr const char* kIpBin = "/system/bin/ip";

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
    const std::string port = U64ToString(local_port);
    return {
        "iptables -t mangle -N DARKLOR_TPROXY",
        "iptables -t mangle -F DARKLOR_TPROXY",
        "iptables -t mangle -A DARKLOR_TPROXY -d 127.0.0.0/8 -j RETURN",
        "iptables -t mangle -A DARKLOR_TPROXY -d 10.0.0.0/8 -j RETURN",
        "iptables -t mangle -A DARKLOR_TPROXY -d 172.16.0.0/12 -j RETURN",
        "iptables -t mangle -A DARKLOR_TPROXY -d 192.168.0.0/16 -j RETURN",
        "iptables -t mangle -A DARKLOR_TPROXY -d 169.254.0.0/16 -j RETURN",
        "iptables -t mangle -A DARKLOR_TPROXY -p tcp -m mark --mark 0x1/0x1 -j TPROXY --on-ip 127.0.0.1 --on-port " + port + " --tproxy-mark 0x1/0x1",
        "iptables -t mangle -A DARKLOR_TPROXY -p udp --dport 53 -m mark --mark 0x1/0x1 -j TPROXY --on-ip 127.0.0.1 --on-port " + port + " --tproxy-mark 0x1/0x1",
        "iptables -t mangle -A PREROUTING -j DARKLOR_TPROXY",
        "iptables -t mangle -N DARKLOR_TPROXY_OUT",
        "iptables -t mangle -F DARKLOR_TPROXY_OUT",
        "iptables -t mangle -A DARKLOR_TPROXY_OUT -d 127.0.0.0/8 -j RETURN",
        "iptables -t mangle -A DARKLOR_TPROXY_OUT -d 10.0.0.0/8 -j RETURN",
        "iptables -t mangle -A DARKLOR_TPROXY_OUT -d 172.16.0.0/12 -j RETURN",
        "iptables -t mangle -A DARKLOR_TPROXY_OUT -d 192.168.0.0/16 -j RETURN",
        "iptables -t mangle -A DARKLOR_TPROXY_OUT -d 169.254.0.0/16 -j RETURN",
        "iptables -t mangle -A DARKLOR_TPROXY_OUT -p tcp -m owner --uid-owner 10000-99999 -j MARK --set-mark 0x1/0x1",
        "iptables -t mangle -A DARKLOR_TPROXY_OUT -p udp --dport 53 -m owner --uid-owner 10000-99999 -j MARK --set-mark 0x1/0x1",
        "iptables -t mangle -A OUTPUT -j DARKLOR_TPROXY_OUT",
        "ip rule add fwmark 1 lookup 100",
        "ip route replace local 0.0.0.0/0 dev lo table 100",
        "ip6tables -N DARKLOR_V6_DROP",
        "ip6tables -F DARKLOR_V6_DROP",
        "ip6tables -A DARKLOR_V6_DROP -d ::1/128 -j RETURN",
        "ip6tables -A DARKLOR_V6_DROP -d fc00::/7 -j RETURN",
        "ip6tables -A DARKLOR_V6_DROP -j DROP",
        "ip6tables -A OUTPUT -m owner --uid-owner 10000-99999 -j DARKLOR_V6_DROP",
        "start hev-socks5-tproxy " + SerializeProxyConfig(spec),
        "iptables -D OUTPUT -m owner --uid-owner 10000-99999 -j DARKLOR_FAILCLOSED",
        "iptables -F DARKLOR_FAILCLOSED",
        "iptables -X DARKLOR_FAILCLOSED",
        "ip6tables -D OUTPUT -m owner --uid-owner 10000-99999 -j DARKLOR_FAILCLOSED",
        "ip6tables -F DARKLOR_FAILCLOSED",
        "ip6tables -X DARKLOR_FAILCLOSED",
    };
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

std::vector<RuleStep> BuildTproxyApplySteps(uint16_t local_port) {
    const std::string port = U64ToString(local_port);
    return {
        {{kIptablesBin, "-t", "mangle", "-N", "DARKLOR_TPROXY"}, true},
        {{kIptablesBin, "-t", "mangle", "-F", "DARKLOR_TPROXY"}, false},
        {{kIptablesBin, "-t", "mangle", "-A", "DARKLOR_TPROXY", "-d", "127.0.0.0/8", "-j", "RETURN"}, false},
        {{kIptablesBin, "-t", "mangle", "-A", "DARKLOR_TPROXY", "-d", "10.0.0.0/8", "-j", "RETURN"}, false},
        {{kIptablesBin, "-t", "mangle", "-A", "DARKLOR_TPROXY", "-d", "172.16.0.0/12", "-j", "RETURN"}, false},
        {{kIptablesBin, "-t", "mangle", "-A", "DARKLOR_TPROXY", "-d", "192.168.0.0/16", "-j", "RETURN"}, false},
        {{kIptablesBin, "-t", "mangle", "-A", "DARKLOR_TPROXY", "-d", "169.254.0.0/16", "-j", "RETURN"}, false},
        {{kIptablesBin, "-t", "mangle", "-A", "DARKLOR_TPROXY", "-p", "tcp", "-m", "mark", "--mark", "0x1/0x1",
          "-j", "TPROXY", "--on-ip", "127.0.0.1", "--on-port", port, "--tproxy-mark", "0x1/0x1"}, false},
        {{kIptablesBin, "-t", "mangle", "-A", "DARKLOR_TPROXY", "-p", "udp", "--dport", "53", "-m", "mark", "--mark", "0x1/0x1",
          "-j", "TPROXY", "--on-ip", "127.0.0.1", "--on-port", port, "--tproxy-mark", "0x1/0x1"}, false},
        {{kIptablesBin, "-t", "mangle", "-D", "PREROUTING", "-j", "DARKLOR_TPROXY"}, true},
        {{kIptablesBin, "-t", "mangle", "-A", "PREROUTING", "-j", "DARKLOR_TPROXY"}, false},

        {{kIptablesBin, "-t", "mangle", "-N", "DARKLOR_TPROXY_OUT"}, true},
        {{kIptablesBin, "-t", "mangle", "-F", "DARKLOR_TPROXY_OUT"}, false},
        {{kIptablesBin, "-t", "mangle", "-A", "DARKLOR_TPROXY_OUT", "-d", "127.0.0.0/8", "-j", "RETURN"}, false},
        {{kIptablesBin, "-t", "mangle", "-A", "DARKLOR_TPROXY_OUT", "-d", "10.0.0.0/8", "-j", "RETURN"}, false},
        {{kIptablesBin, "-t", "mangle", "-A", "DARKLOR_TPROXY_OUT", "-d", "172.16.0.0/12", "-j", "RETURN"}, false},
        {{kIptablesBin, "-t", "mangle", "-A", "DARKLOR_TPROXY_OUT", "-d", "192.168.0.0/16", "-j", "RETURN"}, false},
        {{kIptablesBin, "-t", "mangle", "-A", "DARKLOR_TPROXY_OUT", "-d", "169.254.0.0/16", "-j", "RETURN"}, false},
        {{kIptablesBin, "-t", "mangle", "-A", "DARKLOR_TPROXY_OUT", "-p", "tcp", "-m", "owner", "--uid-owner", "10000-99999",
          "-j", "MARK", "--set-mark", "0x1/0x1"}, false},
        {{kIptablesBin, "-t", "mangle", "-A", "DARKLOR_TPROXY_OUT", "-p", "udp", "--dport", "53", "-m", "owner", "--uid-owner", "10000-99999",
          "-j", "MARK", "--set-mark", "0x1/0x1"}, false},
        {{kIptablesBin, "-t", "mangle", "-D", "OUTPUT", "-j", "DARKLOR_TPROXY_OUT"}, true},
        {{kIptablesBin, "-t", "mangle", "-A", "OUTPUT", "-j", "DARKLOR_TPROXY_OUT"}, false},

        {{kIpBin, "rule", "del", "fwmark", "1", "lookup", "100"}, true},
        {{kIpBin, "rule", "add", "fwmark", "1", "lookup", "100"}, false},
        {{kIpBin, "route", "replace", "local", "0.0.0.0/0", "dev", "lo", "table", "100"}, false},

        {{kIp6tablesBin, "-N", "DARKLOR_V6_DROP"}, true},
        {{kIp6tablesBin, "-F", "DARKLOR_V6_DROP"}, false},
        {{kIp6tablesBin, "-A", "DARKLOR_V6_DROP", "-d", "::1/128", "-j", "RETURN"}, false},
        {{kIp6tablesBin, "-A", "DARKLOR_V6_DROP", "-d", "fc00::/7", "-j", "RETURN"}, false},
        {{kIp6tablesBin, "-A", "DARKLOR_V6_DROP", "-j", "DROP"}, false},
        {{kIp6tablesBin, "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999", "-j", "DARKLOR_V6_DROP"}, true},
        {{kIp6tablesBin, "-A", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999", "-j", "DARKLOR_V6_DROP"}, false},
    };
}

std::vector<RuleStep> BuildFailClosedArmSteps() {
    return {
        {{kIptablesBin, "-N", "DARKLOR_FAILCLOSED"}, true},
        {{kIptablesBin, "-F", "DARKLOR_FAILCLOSED"}, false},
        {{kIptablesBin, "-A", "DARKLOR_FAILCLOSED", "-d", "127.0.0.0/8", "-j", "RETURN"}, false},
        {{kIptablesBin, "-A", "DARKLOR_FAILCLOSED", "-d", "10.0.0.0/8", "-j", "RETURN"}, false},
        {{kIptablesBin, "-A", "DARKLOR_FAILCLOSED", "-d", "172.16.0.0/12", "-j", "RETURN"}, false},
        {{kIptablesBin, "-A", "DARKLOR_FAILCLOSED", "-d", "192.168.0.0/16", "-j", "RETURN"}, false},
        {{kIptablesBin, "-A", "DARKLOR_FAILCLOSED", "-p", "tcp", "-j", "REJECT", "--reject-with", "tcp-reset"}, false},
        {{kIptablesBin, "-A", "DARKLOR_FAILCLOSED", "-j", "DROP"}, false},
        {{kIptablesBin, "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999", "-j", "DARKLOR_FAILCLOSED"}, true},
        {{kIptablesBin, "-A", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999", "-j", "DARKLOR_FAILCLOSED"}, false},

        {{kIp6tablesBin, "-N", "DARKLOR_FAILCLOSED"}, true},
        {{kIp6tablesBin, "-F", "DARKLOR_FAILCLOSED"}, false},
        {{kIp6tablesBin, "-A", "DARKLOR_FAILCLOSED", "-d", "::1/128", "-j", "RETURN"}, false},
        {{kIp6tablesBin, "-A", "DARKLOR_FAILCLOSED", "-d", "fc00::/7", "-j", "RETURN"}, false},
        {{kIp6tablesBin, "-A", "DARKLOR_FAILCLOSED", "-j", "DROP"}, false},
        {{kIp6tablesBin, "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999", "-j", "DARKLOR_FAILCLOSED"}, true},
        {{kIp6tablesBin, "-A", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999", "-j", "DARKLOR_FAILCLOSED"}, false},
    };
}

std::vector<RuleStep> BuildFailClosedDisarmSteps() {
    return {
        {{kIptablesBin, "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999", "-j", "DARKLOR_FAILCLOSED"}, true},
        {{kIptablesBin, "-F", "DARKLOR_FAILCLOSED"}, true},
        {{kIptablesBin, "-X", "DARKLOR_FAILCLOSED"}, true},
        {{kIp6tablesBin, "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999", "-j", "DARKLOR_FAILCLOSED"}, true},
        {{kIp6tablesBin, "-F", "DARKLOR_FAILCLOSED"}, true},
        {{kIp6tablesBin, "-X", "DARKLOR_FAILCLOSED"}, true},
    };
}

std::vector<RuleStep> BuildTproxyTeardownSteps() {
    return {
        {{kIptablesBin, "-t", "mangle", "-D", "PREROUTING", "-j", "DARKLOR_TPROXY"}, true},
        {{kIptablesBin, "-t", "mangle", "-F", "DARKLOR_TPROXY"}, true},
        {{kIptablesBin, "-t", "mangle", "-X", "DARKLOR_TPROXY"}, true},
        {{kIptablesBin, "-t", "mangle", "-D", "OUTPUT", "-j", "DARKLOR_TPROXY_OUT"}, true},
        {{kIptablesBin, "-t", "mangle", "-F", "DARKLOR_TPROXY_OUT"}, true},
        {{kIptablesBin, "-t", "mangle", "-X", "DARKLOR_TPROXY_OUT"}, true},
        {{kIpBin, "route", "del", "local", "0.0.0.0/0", "dev", "lo", "table", "100"}, true},
        {{kIpBin, "rule", "del", "fwmark", "1", "lookup", "100"}, true},
        {{kIp6tablesBin, "-D", "OUTPUT", "-m", "owner", "--uid-owner", "10000-99999", "-j", "DARKLOR_V6_DROP"}, true},
        {{kIp6tablesBin, "-F", "DARKLOR_V6_DROP"}, true},
        {{kIp6tablesBin, "-X", "DARKLOR_V6_DROP"}, true},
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
    ProcessRunner defaults = DefaultProcessRunner();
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

    // Disarm fail-closed ONLY after TPROXY rules and hev-socks5-tproxy are both confirmed live.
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

    // 1. Arm fail-closed BEFORE removing TPROXY rules or killing the proxy process.
    if (keep_fail_closed) {
        fail_closed_armed = RunSteps(BuildFailClosedArmSteps(), nullptr, &failed_step);
    } else {
        (void)RunSteps(BuildFailClosedDisarmSteps(), nullptr, nullptr);
    }

    // 2. Remove TPROXY mangle/route/v6 rules cleanly (best-effort for partial states).
    (void)RunSteps(BuildTproxyTeardownSteps(), nullptr, nullptr);

    // 3. Stop running hev-socks5-tproxy process and clean PID file.
    const pid_t pid = ReadPidFile();
    if (pid > 1) {
        (void)runner_.stop(pid, 1500);
        res.pid = pid;
    }
    RemovePidFile();

    // 4. Clean proxy config files; persist fail_closed=0 only when explicitly requested.
    (void)::unlink(PathFor("hev-socks5-tproxy.yml").c_str());
    const std::string conf_path = PathFor("proxy.conf");
    if (keep_fail_closed) {
        if (::unlink(conf_path.c_str()) != 0 && errno != ENOENT) {
            res.error_code = "ERR_IO";
            res.failed_step = "unlink_proxy_conf";
            res.fail_closed_armed = fail_closed_armed;
            return res;
        }
    } else {
        if (!AtomicWriteFile(conf_path, "fail_closed=0\n", 0600)) {
            res.error_code = "ERR_IO";
            res.failed_step = "write_fail_open_conf";
            res.fail_closed_armed = false;
            return res;
        }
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
