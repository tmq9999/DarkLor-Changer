#pragma once

#include <cstdint>
#include <string>
#include <vector>

namespace darklor {

struct ProxySpec {
    std::string scheme = "socks5";
    std::string host;
    uint16_t port = 0;
    std::string user;
    std::string pass;
    bool fail_closed = true;
};

std::vector<std::string> BuildTproxyRules(const ProxySpec& spec, uint16_t local_port = 12345);
std::string SerializeProxyConfig(const ProxySpec& spec);

}  // namespace darklor
