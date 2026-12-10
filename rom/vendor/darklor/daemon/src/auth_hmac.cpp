#include "darklor/rpc_protocol.h"

#include "darklor/sha256.h"

#include <array>
#include <cctype>
#include <vector>

namespace darklor {
namespace {

std::optional<std::vector<uint8_t>> DecodeHex(std::string_view hex) {
    if (hex.empty() || hex.size() % 2 != 0) {
        return std::nullopt;
    }
    auto nibble = [](char c) -> int {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        return -1;
    };
    std::vector<uint8_t> out;
    out.reserve(hex.size() / 2);
    for (size_t i = 0; i < hex.size(); i += 2) {
        const int hi = nibble(hex[i]);
        const int lo = nibble(hex[i + 1]);
        if (hi < 0 || lo < 0) {
            return std::nullopt;
        }
        out.push_back(static_cast<uint8_t>((hi << 4U) | lo));
    }
    return out;
}

}  // namespace

std::string ComputeHmacSha256Hex(std::string_view key_hex, std::string_view message) {
    const auto key = DecodeHex(key_hex);
    if (!key.has_value() || key->empty()) {
        return {};
    }

    constexpr size_t kBlockSize = 64;
    std::array<uint8_t, kBlockSize> block{};
    if (key->size() > kBlockSize) {
        Sha256 sha;
        sha.Update(key->data(), key->size());
        const auto digest = sha.Final();
        std::copy(digest.begin(), digest.end(), block.begin());
    } else {
        std::copy(key->begin(), key->end(), block.begin());
    }

    std::array<uint8_t, kBlockSize> inner{};
    std::array<uint8_t, kBlockSize> outer{};
    for (size_t i = 0; i < kBlockSize; ++i) {
        inner[i] = block[i] ^ 0x36U;
        outer[i] = block[i] ^ 0x5cU;
    }

    Sha256 sha;
    sha.Update(inner.data(), inner.size());
    sha.Update(message);
    const auto inner_digest = sha.Final();

    Sha256 outer_sha;
    outer_sha.Update(outer.data(), outer.size());
    outer_sha.Update(inner_digest.data(), inner_digest.size());
    return Sha256::Hex(outer_sha.Final());
}

bool ConstantTimeHexEquals(std::string_view a, std::string_view b) {
    if (a.size() != b.size()) {
        return false;
    }
    uint8_t diff = 0;
    for (size_t i = 0; i < a.size(); ++i) {
        diff |= static_cast<uint8_t>(a[i] ^ b[i]);
    }
    return diff == 0;
}

}  // namespace darklor
