#include "darklor/profile_kv.h"

#include "darklor/darklor_num.h"

#include "darklor/sha256.h"

#include <cctype>
#include <stdexcept>
#include <vector>

namespace darklor {
namespace {

bool ValidKey(std::string_view key) {
    if (key.empty() || key.size() > 128) {
        return false;
    }
    for (const unsigned char c : key) {
        const bool valid = (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-';
        if (!valid) {
            return false;
        }
    }
    return true;
}

bool ValidValue(std::string_view value) {
    return value.find('\n') == std::string_view::npos && value.find('\r') == std::string_view::npos &&
           value.find('\0') == std::string_view::npos && value.size() <= 4096;
}

bool HexEquals(std::string_view a, std::string_view b) {
    if (a.size() != b.size()) {
        return false;
    }
    uint8_t diff = 0;
    for (size_t i = 0; i < a.size(); ++i) {
        diff |= static_cast<uint8_t>(LowerAscii(static_cast<char>(a[i])) ^
                                     LowerAscii(static_cast<char>(b[i])));
    }
    return diff == 0;
}

}  // namespace

std::string SerializeProfileKv(const std::map<std::string, std::string>& kv) {
    std::string body;
    body.reserve(4096);
    for (const auto& [key, value] : kv) {
        if (!ValidKey(key) || !ValidValue(value)) {
            throw std::invalid_argument("invalid profile.kv key or value");
        }
        body += key;
        body.push_back('=');
        body += value;
        body.push_back('\n');
        if (body.size() + 72 > kProfileKvMaxSize) {
            throw std::invalid_argument("profile.kv exceeds 64KiB");
        }
    }

    std::string out = body;
    out += "SHA256=";
    out += Sha256::HashHex(body);
    out.push_back('\n');
    if (out.size() > kProfileKvMaxSize) {
        throw std::invalid_argument("profile.kv exceeds 64KiB");
    }
    return out;
}

std::optional<std::map<std::string, std::string>> ParseAndVerifyProfileKv(std::string_view raw) {
    if (raw.empty() || raw.size() > kProfileKvMaxSize || raw.back() != '\n') {
        return std::nullopt;
    }
    const size_t sha_pos = raw.rfind("SHA256=");
    if (sha_pos == std::string_view::npos || raw.find('\n', sha_pos) != raw.size() - 1) {
        return std::nullopt;
    }
    const std::string_view digest = raw.substr(sha_pos + 7);
    if (digest.size() != 65 || digest.back() != '\n') {
        return std::nullopt;
    }
    const std::string_view body = raw.substr(0, sha_pos);
    const std::string expected = Sha256::HashHex(body);
    if (!HexEquals(expected, digest.substr(0, 64))) {
        return std::nullopt;
    }

    std::map<std::string, std::string> out;
    size_t pos = 0;
    while (pos < body.size()) {
        const size_t end = body.find('\n', pos);
        if (end == std::string_view::npos || end == pos) {
            return std::nullopt;
        }
        const std::string_view line = body.substr(pos, end - pos);
        const size_t eq = line.find('=');
        if (eq == std::string_view::npos) {
            return std::nullopt;
        }
        const std::string_view key = line.substr(0, eq);
        const std::string_view value = line.substr(eq + 1);
        if (!ValidKey(key) || !ValidValue(value) || key == "SHA256") {
            return std::nullopt;
        }
        const auto [_, inserted] = out.emplace(std::string(key), std::string(value));
        if (!inserted) {
            return std::nullopt;
        }
        pos = end + 1;
    }
    return out;
}

}  // namespace darklor
