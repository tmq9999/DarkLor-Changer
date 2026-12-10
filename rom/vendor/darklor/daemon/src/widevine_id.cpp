#include "darklor/widevine_id.h"

#include "darklor/rpc_protocol.h"

#include <cctype>
#include <string>

namespace darklor {
namespace {

int HexNibble(char c) {
    if (c >= '0' && c <= '9') return c - '0';
    if (c >= 'a' && c <= 'f') return c - 'a' + 10;
    if (c >= 'A' && c <= 'F') return c - 'A' + 10;
    return -1;
}

bool ValidHexSeed(std::string_view seed_hex) {
    if (seed_hex.size() != 64) {
        return false;
    }
    for (const char c : seed_hex) {
        if (HexNibble(c) < 0) {
            return false;
        }
    }
    return true;
}

}  // namespace

std::array<uint8_t, 32> DeriveWidevineUniqueId(std::string_view seed_hex, std::string_view package_name) {
    std::array<uint8_t, 32> out{};
    if (!ValidHexSeed(seed_hex) || package_name.empty() || package_name.size() > 512) {
        return out;
    }

    std::string message;
    message.reserve(package_name.size() + 32);
    message.append("darklor.widevine.unique_id.v1");
    message.push_back('\0');
    message.append(package_name);
    const std::string digest_hex = ComputeHmacSha256Hex(seed_hex, message);
    if (digest_hex.size() != 64) {
        return {};
    }
    for (size_t i = 0; i < out.size(); ++i) {
        const int hi = HexNibble(digest_hex[i * 2]);
        const int lo = HexNibble(digest_hex[i * 2 + 1]);
        if (hi < 0 || lo < 0) {
            return {};
        }
        out[i] = static_cast<uint8_t>((hi << 4U) | lo);
    }
    return out;
}

}  // namespace darklor
