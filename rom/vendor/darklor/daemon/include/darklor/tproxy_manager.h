#pragma once

#include "darklor/process_exec.h"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <sys/types.h>
#include <vector>

namespace darklor {

inline constexpr uint32_t kTproxyBypassGid = 2999;

struct ProxySpec {
    std::string scheme = "socks5";
    std::string host;
    uint16_t port = 0;
    std::string user;
    std::string pass;
    bool fail_closed = true;
};

struct RuleStep {
    std::vector<std::string> argv;
    bool ignore_failure = false;
};

struct TproxyResult {
    bool ok = false;
    bool active = false;
    bool fail_closed_armed = false;
    pid_t pid = -1;
    size_t applied_rules = 0;
    std::string error_code;
    std::string failed_step;
};

bool ValidateProxySpec(const ProxySpec& spec);
std::vector<std::string> BuildTproxyRules(const ProxySpec& spec, uint16_t local_port = 12345);
std::string SerializeProxyConfig(const ProxySpec& spec);
std::optional<ProxySpec> ParseProxyConfig(std::string_view raw);
std::string GenerateHevSocks5Yaml(const ProxySpec& spec, uint16_t local_port = 12345);

std::vector<RuleStep> BuildPermanentGuardSteps(uint16_t local_port = 12345);
std::vector<RuleStep> BuildTproxyApplySteps(uint16_t local_port = 12345);
std::vector<RuleStep> BuildFailClosedArmSteps();
std::vector<RuleStep> BuildFailClosedDisarmSteps();
std::vector<RuleStep> BuildTproxyTeardownSteps();

class TproxyManager {
 public:
    TproxyManager(std::string config_dir,
                  ProcessRunner runner = DefaultProcessRunner(),
                  uint16_t local_port = 12345,
                  std::string tproxy_bin = "/system/bin/hev-socks5-tproxy",
                  int cmd_timeout_ms = 5000);

    bool InstallPermanentGuard() const;
    TproxyResult Apply(const ProxySpec& spec);
    TproxyResult Clear(bool keep_fail_closed = true);
    bool IsActive() const;
    pid_t TrackedPid() const;

 private:
    std::string PathFor(const char* leaf) const;
    pid_t ReadPidFile() const;
    bool WritePidFile(pid_t pid) const;
    void RemovePidFile() const;
    bool RunSteps(const std::vector<RuleStep>& steps, size_t* applied_count, std::string* failed_step) const;

    std::string config_dir_;
    ProcessRunner runner_;
    uint16_t local_port_ = 12345;
    std::string tproxy_bin_;
    int cmd_timeout_ms_ = 5000;
};

}  // namespace darklor
