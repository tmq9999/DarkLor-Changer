#include "darklor/rpc_protocol.h"

#include "darklor/backup_stream.h"
#include "darklor/darklor_num.h"
#include "darklor/early_init.h"
#include "darklor/profile_kv.h"
#include "darklor/sha256.h"
#include "darklor/tproxy_manager.h"
#include "darklor/usb_net_ctl.h"
#include "darklor/wipe_engine.h"

#ifdef __ANDROID__
#include <android-base/properties.h>
#endif

#include <algorithm>
#include <array>
#include <cerrno>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fcntl.h>
#include <random>
#include <set>
#include <stdexcept>
#include <sys/random.h>
#include <sys/stat.h>
#include <unistd.h>

namespace darklor {
namespace {

std::string JsonEscape(std::string_view value) {
    std::string out;
    out.reserve(value.size() + 8);
    for (const unsigned char c : value) {
        switch (c) {
            case '"': out += "\\\""; break;
            case '\\': out += "\\\\"; break;
            case '\b': out += "\\b"; break;
            case '\f': out += "\\f"; break;
            case '\n': out += "\\n"; break;
            case '\r': out += "\\r"; break;
            case '\t': out += "\\t"; break;
            default:
                if (c < 0x20) {
                    char buf[7];
                    std::snprintf(buf, sizeof(buf), "\\u%04x", c);
                    out += buf;
                } else {
                    out.push_back(static_cast<char>(c));
                }
        }
    }
    return out;
}

std::string SerializeStringMap(const std::map<std::string, std::string>& map) {
    std::string out = "{";
    bool first = true;
    for (const auto& [key, value] : map) {
        if (!first) {
            out.push_back(',');
        }
        first = false;
        out += '"';
        out += JsonEscape(key);
        out += "\":\"";
        out += JsonEscape(value);
        out += '"';
    }
    out += '}';
    return out;
}

int HexDigitValue(char c) {
    if (c >= '0' && c <= '9') return c - '0';
    if (c >= 'a' && c <= 'f') return c - 'a' + 10;
    if (c >= 'A' && c <= 'F') return c - 'A' + 10;
    return -1;
}

std::optional<std::string> ParseJsonStringAt(std::string_view json, size_t* pos) {
    if (pos == nullptr || *pos >= json.size() || json[*pos] != '"') {
        return std::nullopt;
    }
    ++(*pos);
    std::string out;
    bool escape = false;
    while (*pos < json.size()) {
        const char c = json[(*pos)++];
        if (escape) {
            switch (c) {
                case 'n': out.push_back('\n'); break;
                case 'r': out.push_back('\r'); break;
                case 't': out.push_back('\t'); break;
                case 'b': out.push_back('\b'); break;
                case 'f': out.push_back('\f'); break;
                case 'u':
                    if (*pos + 4 > json.size()) return std::nullopt;
                    {
                        const int h0 = HexDigitValue(json[*pos]);
                        const int h1 = HexDigitValue(json[*pos + 1]);
                        const int h2 = HexDigitValue(json[*pos + 2]);
                        const int h3 = HexDigitValue(json[*pos + 3]);
                        if (h0 == 0 && h1 == 0 && h2 >= 0 && h3 >= 0) {
                            out.push_back(static_cast<char>((h2 << 4) | h3));
                        } else {
                            out.push_back('?');
                        }
                        *pos += 4;
                    }
                    break;
                default: out.push_back(c); break;
            }
            escape = false;
            continue;
        }
        if (c == '\\') {
            escape = true;
            continue;
        }
        if (c == '"') {
            return out;
        }
        out.push_back(c);
    }
    return std::nullopt;
}

std::optional<std::string> JsonGetString(std::string_view json, std::string_view key) {
    const std::string needle = "\"" + std::string(key) + "\"";
    size_t pos = json.find(needle);
    if (pos == std::string_view::npos) {
        return std::nullopt;
    }
    pos = json.find(':', pos + needle.size());
    if (pos == std::string_view::npos) {
        return std::nullopt;
    }
    ++pos;
    while (pos < json.size() && IsSpaceAscii(json[pos])) ++pos;
    return ParseJsonStringAt(json, &pos);
}

std::optional<uint64_t> JsonGetUint(std::string_view json, std::string_view key) {
    const std::string needle = "\"" + std::string(key) + "\"";
    size_t pos = json.find(needle);
    if (pos == std::string_view::npos) {
        return std::nullopt;
    }
    pos = json.find(':', pos + needle.size());
    if (pos == std::string_view::npos) {
        return std::nullopt;
    }
    ++pos;
    while (pos < json.size() && IsSpaceAscii(json[pos])) ++pos;
    size_t end = pos;
    while (end < json.size() && IsDigitAscii(json[end])) ++end;
    if (end == pos) {
        return std::nullopt;
    }
    return ParseUllong(json.substr(pos, end - pos));
}

std::optional<size_t> FindMatchingBrace(std::string_view json, size_t open) {
    if (open >= json.size() || json[open] != '{') {
        return std::nullopt;
    }
    int depth = 0;
    bool in_string = false;
    bool escape = false;
    for (size_t i = open; i < json.size(); ++i) {
        const char c = json[i];
        if (in_string) {
            if (escape) {
                escape = false;
            } else if (c == '\\') {
                escape = true;
            } else if (c == '"') {
                in_string = false;
            }
            continue;
        }
        if (c == '"') {
            in_string = true;
        } else if (c == '{') {
            ++depth;
        } else if (c == '}' && --depth == 0) {
            return i;
        }
    }
    return std::nullopt;
}

bool HasTopLevelJsonKey(std::string_view json, std::string_view key) {
    if (json.size() < 2 || json.front() != '{') return false;
    int depth = 0;
    bool in_string = false;
    bool escape = false;
    for (size_t i = 0; i < json.size(); ++i) {
        const char c = json[i];
        if (in_string) {
            if (escape) {
                escape = false;
            } else if (c == '\\') {
                escape = true;
            } else if (c == '"') {
                in_string = false;
            }
            continue;
        }
        if (c == '{' || c == '[') {
            ++depth;
        } else if (c == '}' || c == ']') {
            --depth;
        } else if (c == '"' && depth == 1) {
            size_t pos = i;
            const auto parsed = ParseJsonStringAt(json, &pos);
            if (!parsed.has_value()) return false;
            while (pos < json.size() && IsSpaceAscii(json[pos])) ++pos;
            if (pos < json.size() && json[pos] == ':' && *parsed == key) {
                return true;
            }
            i = pos - 1;
        } else if (c == '"') {
            in_string = true;
        }
    }
    return false;
}

std::map<std::string, std::string> ParseStringMap(std::string_view object) {
    std::map<std::string, std::string> out;
    size_t pos = object.find('{');
    if (pos == std::string_view::npos) {
        return out;
    }
    ++pos;
    bool first = true;
    while (pos < object.size()) {
        while (pos < object.size() && IsSpaceAscii(object[pos])) ++pos;
        if (pos >= object.size() || object[pos] == '}') break;
        if (!first) {
            if (object[pos] != ',') break;
            ++pos;
            while (pos < object.size() && IsSpaceAscii(object[pos])) ++pos;
            if (pos >= object.size() || object[pos] == '}') break;
        }
        first = false;
        const auto key = ParseJsonStringAt(object, &pos);
        if (!key.has_value()) break;
        while (pos < object.size() && IsSpaceAscii(object[pos])) ++pos;
        if (pos >= object.size() || object[pos] != ':') break;
        ++pos;
        while (pos < object.size() && IsSpaceAscii(object[pos])) ++pos;
        const auto value = ParseJsonStringAt(object, &pos);
        if (!value.has_value()) break;
        out[*key] = *value;
    }
    return out;
}

std::optional<std::string_view> ParseHeader(std::span<const uint8_t> frame, size_t* consumed) {
    if (frame.size() < 4 || frame.size() > 4 + kRpcMaxHeaderBytes) {
        return std::nullopt;
    }
    const uint32_t len = (static_cast<uint32_t>(frame[0]) << 24U) |
                         (static_cast<uint32_t>(frame[1]) << 16U) |
                         (static_cast<uint32_t>(frame[2]) << 8U) |
                         static_cast<uint32_t>(frame[3]);
    if (len == 0 || len > kRpcMaxHeaderBytes || frame.size() < 4 + len) {
        return std::nullopt;
    }
    *consumed = 4 + len;
    return std::string_view(reinterpret_cast<const char*>(frame.data() + 4), len);
}

std::vector<uint8_t> PackFrame(std::string_view header, const std::vector<uint8_t>& stream) {
    std::vector<uint8_t> out(4 + header.size() + stream.size());
    const uint32_t len = static_cast<uint32_t>(header.size());
    out[0] = static_cast<uint8_t>((len >> 24U) & 0xffU);
    out[1] = static_cast<uint8_t>((len >> 16U) & 0xffU);
    out[2] = static_cast<uint8_t>((len >> 8U) & 0xffU);
    out[3] = static_cast<uint8_t>(len & 0xffU);
    std::memcpy(out.data() + 4, header.data(), header.size());
    if (!stream.empty()) {
        std::memcpy(out.data() + 4 + header.size(), stream.data(), stream.size());
    }
    return out;
}

std::optional<std::map<std::string, std::string>> ParseSubObject(std::string_view json, std::string_view field_name) {
    const std::string needle = "\"" + std::string(field_name) + "\"";
    const size_t key = json.find(needle);
    if (key == std::string_view::npos) {
        return std::map<std::string, std::string>{};
    }
    const size_t open = json.find('{', key + needle.size());
    if (open == std::string_view::npos) {
        return std::nullopt;
    }
    const auto close = FindMatchingBrace(json, open);
    if (!close.has_value()) {
        return std::nullopt;
    }
    return ParseStringMap(json.substr(open, *close - open + 1));
}

std::string RandomNonceHex() {
    std::array<uint8_t, 32> nonce{};
#ifdef __linux__
    size_t done = 0;
    while (done < nonce.size()) {
        const ssize_t n = ::getrandom(nonce.data() + done, nonce.size() - done, 0);
        if (n < 0) {
            if (errno == EINTR) continue;
            break;
        }
        done += static_cast<size_t>(n);
    }
    if (done == nonce.size()) {
        return Sha256::Hex(nonce.data(), nonce.size());
    }
#endif
    std::random_device rd;
    for (auto& byte : nonce) {
        byte = static_cast<uint8_t>(rd());
    }
    return Sha256::Hex(nonce.data(), nonce.size());
}

std::vector<std::string> SplitList(std::string_view value) {
    std::vector<std::string> out;
    size_t pos = 0;
    while (pos <= value.size()) {
        const size_t comma = value.find(',', pos);
        const auto item = value.substr(pos, comma == std::string_view::npos ? std::string_view::npos : comma - pos);
        if (!item.empty()) out.emplace_back(item);
        if (comma == std::string_view::npos) break;
        pos = comma + 1;
    }
    return out;
}

std::string JoinCsv(const std::vector<std::string>& items) {
    std::string out;
    for (size_t i = 0; i < items.size(); ++i) {
        if (i > 0) out.push_back(',');
        out += items[i];
    }
    return out;
}

std::string PayloadValue(const RpcRequest& request, std::string_view key, std::string_view fallback = {}) {
    const auto it = request.payload.find(std::string(key));
    return it == request.payload.end() ? std::string(fallback) : it->second;
}

bool HasInvalidKvChars(std::string_view sv) {
    if (sv.size() > 4096) return true;
    for (const unsigned char c : sv) {
        if (c < 0x20 || c > 0x7e || c == '=') {
            return true;
        }
    }
    return false;
}

bool AllDigitsInRange(std::string_view sv, size_t min_len, size_t max_len) {
    if (sv.size() < min_len || sv.size() > max_len) return false;
    for (const char c : sv) {
        if (!IsDigitAscii(c)) return false;
    }
    return true;
}

bool AllHexInRange(std::string_view sv, size_t min_len, size_t max_len) {
    if (sv.size() < min_len || sv.size() > max_len) return false;
    for (const char c : sv) {
        if (HexDigitValue(c) < 0) return false;
    }
    return true;
}

bool IsValidCountryIso(std::string_view sv) {
    if (sv.size() != 2) return false;
    for (const char c : sv) {
        const bool alpha = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
        if (!alpha) return false;
    }
    return true;
}

bool IsValidPhoneNumber(std::string_view sv) {
    if (sv.empty() || sv.size() > 32) return false;
    for (const char c : sv) {
        const bool ok = IsDigitAscii(c) || c == '+' || c == '-' || c == ' ' || c == '(' || c == ')' || c == '*' || c == '#';
        if (!ok) return false;
    }
    return true;
}

bool IsValidNetworkType(std::string_view sv) {
    if (sv.empty() || sv.size() > 32) return false;
    for (const char c : sv) {
        const bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                        IsDigitAscii(c) || c == '_' || c == '-' || c == '+';
        if (!ok) return false;
    }
    return true;
}

bool IsValidTimezone(std::string_view sv) {
    if (sv.empty() || sv.size() > 64 || sv.find("..") != std::string_view::npos) return false;
    for (const char c : sv) {
        const bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                        IsDigitAscii(c) || c == '/' || c == '_' || c == '+' || c == '-';
        if (!ok) return false;
    }
    return true;
}

bool IsValidLocaleTag(std::string_view sv) {
    if (sv.size() < 2 || sv.size() > 32) return false;
    for (const char c : sv) {
        const bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                        IsDigitAscii(c) || c == '_' || c == '-';
        if (!ok) return false;
    }
    return true;
}

bool PayloadHasAnyControlChars(const std::map<std::string, std::string>& payload) {
    for (const auto& [k, v] : payload) {
        for (const unsigned char c : k) {
            if (c < 0x20 || c >= 0x7f) return true;
        }
        for (const unsigned char c : v) {
            if (c < 0x20 || c >= 0x7f) return true;
        }
    }
    return false;
}

uint16_t ParseStrictPort(std::string_view sv) {
    if (sv.empty() || sv.size() > 5) return 0;
    uint32_t value = 0;
    for (const char c : sv) {
        if (!IsDigitAscii(c)) return 0;
        value = value * 10U + static_cast<uint32_t>(c - '0');
    }
    if (value == 0 || value > 65535U) return 0;
    return static_cast<uint16_t>(value);
}

bool IsValidWipeMode(std::string_view mode) {
    return mode == "none" || mode == "lite" || mode == "standard" || mode == "deep" || mode == "factory_reset";
}

enum class ProfileLoadStatus {
    kOk,
    kNotFound,
    kIoError,
    kCorrupt,
};

ProfileLoadStatus LoadProfileKvFile(const char* path, std::map<std::string, std::string>* out) {
    const int fd = ::open(path, O_RDONLY | O_CLOEXEC);
    if (fd < 0) {
        return errno == ENOENT ? ProfileLoadStatus::kNotFound : ProfileLoadStatus::kIoError;
    }
    std::string raw;
    raw.resize(kProfileKvMaxSize + 1);
    size_t total = 0;
    while (total < raw.size()) {
        const ssize_t n = ::read(fd, raw.data() + total, raw.size() - total);
        if (n < 0) {
            if (errno == EINTR) continue;
            ::close(fd);
            return ProfileLoadStatus::kIoError;
        }
        if (n == 0) break;
        total += static_cast<size_t>(n);
    }
    ::close(fd);
    if (total == 0 || total > kProfileKvMaxSize) {
        return ProfileLoadStatus::kCorrupt;
    }
    raw.resize(total);
    auto parsed = ParseAndVerifyProfileKv(raw);
    if (!parsed.has_value()) {
        return ProfileLoadStatus::kCorrupt;
    }
    *out = std::move(*parsed);
    return ProfileLoadStatus::kOk;
}

std::optional<std::map<std::string, std::string>> ReadProfileKvFile(const char* path) {
    std::map<std::string, std::string> parsed;
    if (LoadProfileKvFile(path, &parsed) != ProfileLoadStatus::kOk) {
        return std::nullopt;
    }
    return parsed;
}

std::string MergeAndWriteProfileKv(const std::string& kv_path,
                                   const std::map<std::string, std::string>& updates) {
    std::map<std::string, std::string> merged;
    const ProfileLoadStatus status = LoadProfileKvFile(kv_path.c_str(), &merged);
    if (status == ProfileLoadStatus::kIoError) {
        return "ERR_IO";
    }
    if (status == ProfileLoadStatus::kCorrupt) {
        return "ERR_BAD_STATE";
    }
    for (const auto& [k, v] : updates) {
        merged[k] = v;
    }
    std::string encoded;
    try {
        encoded = SerializeProfileKv(merged);
    } catch (const std::invalid_argument&) {
        return "ERR_BAD_PAYLOAD";
    }
    if (!AtomicWriteFile(kv_path, encoded, 0644)) {
        return "ERR_IO";
    }
    return {};
}

bool ExtractAuditReportJson(std::string_view stdout_text, std::string* report_out, std::string* error_reason) {
    const std::string_view marker = "Broadcast completed:";
    const size_t line_pos = stdout_text.find(marker);
    if (line_pos == std::string_view::npos) {
        *error_reason = "no_result_data";
        return false;
    }
    const size_t line_end = stdout_text.find('\n', line_pos);
    std::string_view line = line_end == std::string_view::npos
                                ? stdout_text.substr(line_pos)
                                : stdout_text.substr(line_pos, line_end - line_pos);
    while (!line.empty() && (line.back() == '\r' || line.back() == ' ' || line.back() == '\t')) {
        line.remove_suffix(1);
    }

    const std::string_view data_prefix = ", data=\"";
    const size_t data_pos = line.find(data_prefix);
    if (data_pos == std::string_view::npos) {
        *error_reason = "no_result_data";
        return false;
    }
    const size_t json_start = data_pos + data_prefix.size();
    if (json_start >= line.size() || line[json_start] != '{') {
        *error_reason = "invalid_json";
        return false;
    }
    const auto close_brace = FindMatchingBrace(line, json_start);
    if (!close_brace.has_value()) {
        *error_reason = "invalid_json";
        return false;
    }
    const size_t after_brace = *close_brace + 1;
    if (after_brace >= line.size() || line[after_brace] != '"') {
        *error_reason = "invalid_json";
        return false;
    }
    const std::string_view trailing = line.substr(after_brace + 1);
    if (!trailing.empty() && !trailing.starts_with(", extras:")) {
        *error_reason = "invalid_json";
        return false;
    }

    const std::string_view report = line.substr(json_start, *close_brace - json_start + 1);
    if (!JsonGetUint(report, "schema_version").has_value()) {
        *error_reason = "invalid_json";
        return false;
    }
    *report_out = std::string(report);
    return true;
}

[[maybe_unused]] bool TriggerRebootTarget(const std::string& target) {
#ifdef __ANDROID__
    if (target.empty()) {
        return android::base::SetProperty("sys.powerctl", "reboot");
    }
    if (target == "recovery" || target == "bootloader" || target == "download") {
        return android::base::SetProperty("sys.powerctl", "reboot," + target);
    }
    return false;
#else
    return target.empty() || target == "recovery" || target == "bootloader" || target == "download";
#endif
}

[[maybe_unused]] bool TriggerReboot() {
    return TriggerRebootTarget({});
}

bool IsSafeFilename(std::string_view name) {
    if (name.empty() || name.size() > 180 || name == "." || name == "..") return false;
    if (name.find("..") != std::string_view::npos) return false;
    for (const unsigned char c : name) {
        if (c <= 0x1f || c >= 0x7f || c == '/' || c == '\\' || c == ':' || c == '\0') {
            return false;
        }
    }
    return true;
}

bool IsSafeHttpUrl(std::string_view url) {
    if (url.size() < 8 || url.size() > 2048) return false;
    if (!url.starts_with("http://") && !url.starts_with("https://")) return false;
    for (const unsigned char c : url) {
        if (c <= 0x20 || c >= 0x7f || c == '"' || c == '\'' || c == '`' || c == '\\') {
            return false;
        }
    }
    return true;
}

bool IsSafeBase64(std::string_view sv) {
    if (sv.empty() || sv.size() > 16384) return false;
    for (const unsigned char c : sv) {
        const bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
                        (c >= '0' && c <= '9') || c == '+' || c == '/' || c == '=' ||
                        c == '-' || c == '_';
        if (!ok) return false;
    }
    return true;
}

bool IsSafeAsciiInput(std::string_view sv) {
    if (sv.empty() || sv.size() > 4096) return false;
    for (const unsigned char c : sv) {
        if (c < 0x20 || c >= 0x7f) return false;
    }
    return true;
}

bool IsSafeSettingLabel(std::string_view sv) {
    if (sv.empty() || sv.size() > 128 || sv.front() == '-') return false;
    bool has_non_space = false;
    for (const unsigned char c : sv) {
        if (c < 0x20 || c >= 0x7f) return false;
        if (c == '`' || c == '$' || c == '\\' || c == ';' || c == '|' || c == '&' || c == '<' || c == '>') {
            return false;
        }
        if (c != ' ') has_non_space = true;
    }
    return has_non_space;
}

bool ApplyRuntimeTimezone(const std::string& tz, const ProcessRunner& runner,
                          const std::string& settings_bin, int timeout_ms) {
    if (!IsValidTimezone(tz)) return false;
#ifdef __ANDROID__
    const bool prop_ok = android::base::SetProperty("persist.sys.timezone", tz);
#else
    const bool prop_ok = true;
#endif
    const CommandResult auto_tz =
        runner.run({settings_bin, "put", "global", "auto_time_zone", "0"}, timeout_ms, false);
    return prop_ok && auto_tz.ok;
}

void ApplyRuntimeProfileSettings(const std::map<std::string, std::string>& parsed_kv,
                                 const ProcessRunner& runner,
                                 const std::string& settings_bin,
                                 int timeout_ms,
                                 std::map<std::string, std::string>* out_data) {
    auto kv_get = [&](const char* key) -> std::string {
        const auto it = parsed_kv.find(key);
        return (it != parsed_kv.end()) ? it->second : std::string{};
    };

    const std::string tz = kv_get("LOCATION_TIMEZONE");
    if (!tz.empty()) {
        (*out_data)["timezone_applied"] =
            ApplyRuntimeTimezone(tz, runner, settings_bin, timeout_ms) ? "true" : "false";
    }

    std::string dev_name = kv_get("IDENTIFIERS_DEVICE_NAME");
    if (dev_name.empty()) dev_name = kv_get("BUILD_MODEL");
    if (!dev_name.empty()) {
        const bool ok = IsSafeSettingLabel(dev_name) &&
                        runner.run({settings_bin, "put", "global", "device_name", dev_name},
                                   timeout_ms, false).ok;
        (*out_data)["device_name_applied"] = ok ? "true" : "false";
    }

    std::string bt_name = kv_get("NETWORK_BLUETOOTH_NAME");
    if (bt_name.empty()) bt_name = dev_name;
    if (!bt_name.empty()) {
        const bool ok = IsSafeSettingLabel(bt_name) &&
                        runner.run({settings_bin, "put", "secure", "bluetooth_name", bt_name},
                                   timeout_ms, false).ok;
        (*out_data)["bluetooth_name_applied"] = ok ? "true" : "false";
    }
}

bool ApplyUsbModeDefault(const std::string& mode, const ProcessRunner& runner,
                         const std::string& settings_bin, int timeout_ms) {
#ifdef __ANDROID__
    const bool enable_adb = (mode == "rndis_adb" || mode == "ncm_adb" || mode == "adb");
    std::string usb_cfg = mode;
    if (mode == "rndis_adb") usb_cfg = "rndis,adb";
    else if (mode == "ncm_adb") usb_cfg = "ncm,adb";

    if (!enable_adb) {
        (void)runner.run({settings_bin, "put", "global", "adb_enabled", "0"}, timeout_ms, false);
        (void)runner.run({settings_bin, "put", "global", "development_settings_enabled", "0"}, timeout_ms, false);
        (void)android::base::SetProperty("ctl.stop", "adbd");
    } else {
        (void)runner.run({settings_bin, "put", "global", "development_settings_enabled", "1"}, timeout_ms, false);
        (void)runner.run({settings_bin, "put", "global", "adb_enabled", "1"}, timeout_ms, false);
    }
    const bool p1 = android::base::SetProperty("persist.sys.usb.config", usb_cfg);
    (void)android::base::SetProperty("sys.darklor.usb_mode", mode);
    const bool p2 = android::base::SetProperty("sys.usb.config", usb_cfg);
    if (enable_adb) {
        (void)android::base::SetProperty("ctl.start", "adbd");
    }
    return p1 || p2;
#else
    (void)mode; (void)runner; (void)settings_bin; (void)timeout_ms;
    return true;
#endif
}

bool TriggerScrcpyServiceDefault(const std::string& action) {
#ifdef __ANDROID__
    if (action == "start") {
        (void)android::base::SetProperty("sys.darklor.scrcpy", "idle");
    }
    return android::base::SetProperty("sys.darklor.scrcpy", action);
#else
    return action == "start" || action == "stop";
#endif
}

bool SyncDirectory(const std::string& dir) {
    const int dir_fd = ::open(dir.c_str(), O_RDONLY | O_DIRECTORY | O_CLOEXEC);
    if (dir_fd < 0) return false;
    const bool ok = ::fsync(dir_fd) == 0;
    ::close(dir_fd);
    return ok;
}

bool IsKnownCommand(std::string_view cmd) {
    static constexpr std::string_view kCommands[] = {
        "STATUS", "SET_PROFILE", "WIPE_CLEAN", "APPLY_AND_REBOOT", "HOT_UPDATE_SIM",
        "HOT_UPDATE_LOCATION", "SET_PROXY", "CLEAR_PROXY", "SET_KEYBOX", "CLEAR_KEYBOX",
        "SET_PIF", "SET_BATTERY", "BACKUP_STREAM", "RESTORE_STREAM", "RUN_SELF_AUDIT",
        "EARLY_INIT",
        "LIST_PACKAGES", "INSTALL_APK", "UNINSTALL_PACKAGE", "WIPE_PACKAGE",
        "PUSH_FILE", "INPUT_TEXT", "OPEN_URL", "REBOOT", "SET_ADB_MODE",
        "SET_HIDE_DEV_OPTIONS", "START_SCREEN_STREAM", "STOP_SCREEN_STREAM",
        "ATTACH_SCREEN_STREAM",
    };
    return std::find(std::begin(kCommands), std::end(kCommands), cmd) != std::end(kCommands);
}

RpcSessionOptions NormalizeOptions(RpcSessionOptions opts) {
    while (opts.cache_dir.size() > 1 && opts.cache_dir.back() == '/') {
        opts.cache_dir.pop_back();
    }
    if (opts.cache_dir.empty()) {
        opts.cache_dir = "/cache/darklor";
    }
    if (opts.ctl_device.empty()) {
        opts.ctl_device = "/dev/darklor_ctl";
    }
    if (opts.tproxy_bin.empty()) {
        opts.tproxy_bin = "/system/bin/hev-socks5-tproxy";
    }
    if (opts.audit_cmd_bin.empty()) {
        opts.audit_cmd_bin = "/system/bin/cmd";
    }
    if (opts.pm_bin.empty()) {
        opts.pm_bin = "/system/bin/pm";
    }
    if (opts.am_bin.empty()) {
        opts.am_bin = "/system/bin/am";
    }
    if (opts.settings_bin.empty()) {
        opts.settings_bin = "/system/bin/settings";
    }
    if (opts.input_bin.empty()) {
        opts.input_bin = "/system/bin/input";
    }
    if (opts.push_download_dir.empty()) {
        opts.push_download_dir = "/sdcard/Download";
    }
    if (opts.scrcpy_args_path.empty()) {
        opts.scrcpy_args_path = opts.cache_dir + "/darklor_scrcpy.args";
    }
    ProcessRunner defaults = DefaultProcessRunner();
    if (!opts.process_runner.run) opts.process_runner.run = std::move(defaults.run);
    if (!opts.process_runner.spawn) opts.process_runner.spawn = std::move(defaults.spawn);
    if (!opts.process_runner.stop) opts.process_runner.stop = std::move(defaults.stop);
    if (!opts.process_runner.is_alive) opts.process_runner.is_alive = std::move(defaults.is_alive);
    if (!opts.kernel_pusher) {
        opts.kernel_pusher = [](const std::string& kv_path, const std::string& ctl_path) {
            return PushKernelStateDetailed(kv_path.c_str(), ctl_path.c_str());
        };
    }
    return opts;
}

RpcSessionOptions MakeCacheDirOptions(std::string cache_dir) {
    RpcSessionOptions opts;
    opts.cache_dir = std::move(cache_dir);
    return opts;
}

}  // namespace

std::vector<uint8_t> EncodeRequest(const RpcRequest& request) {
    std::string header = "{\"id\":\"" + JsonEscape(request.id) + "\",\"cmd\":\"" + JsonEscape(request.cmd) +
                         "\",\"payload\":" + SerializeStringMap(request.payload) +
                         ",\"stream_bytes\":" + U64ToString(request.stream.size()) + '}';
    return PackFrame(header, request.stream);
}

std::optional<RpcRequest> DecodeRequest(std::span<const uint8_t> frame) {
    size_t consumed = 0;
    const auto header = ParseHeader(frame, &consumed);
    if (!header.has_value()) {
        return std::nullopt;
    }
    const auto stream_bytes = JsonGetUint(*header, "stream_bytes");
    if (!stream_bytes.has_value() || *stream_bytes > kRpcMaxStreamBytes || consumed + *stream_bytes != static_cast<size_t>(frame.size())) {
        return std::nullopt;
    }
    auto id = JsonGetString(*header, "id");
    auto cmd = JsonGetString(*header, "cmd");
    auto payload = ParseSubObject(*header, "payload");
    if (!id || !cmd || !payload) {
        return std::nullopt;
    }
    RpcRequest out{std::move(*id), std::move(*cmd), std::move(*payload), {}};
    out.stream.assign(frame.begin() + consumed, frame.end());
    return out;
}

std::vector<uint8_t> EncodeResponse(const RpcResponse& response) {
    std::string header = "{\"id\":\"" + JsonEscape(response.id) + "\",\"ok\":";
    header += response.ok ? "true" : "false";
    header += ",\"error_code\":\"" + JsonEscape(response.error_code) + "\",\"data\":" +
              SerializeStringMap(response.data) + ",\"stream_bytes\":" + U64ToString(response.stream.size()) + '}';
    return PackFrame(header, response.stream);
}

std::optional<RpcResponse> DecodeResponse(std::span<const uint8_t> frame) {
    size_t consumed = 0;
    const auto header = ParseHeader(frame, &consumed);
    if (!header.has_value()) {
        return std::nullopt;
    }
    const auto stream_bytes = JsonGetUint(*header, "stream_bytes");
    if (!stream_bytes.has_value() || *stream_bytes > kRpcMaxStreamBytes || consumed + *stream_bytes != static_cast<size_t>(frame.size())) {
        return std::nullopt;
    }
    auto id = JsonGetString(*header, "id");
    auto error = JsonGetString(*header, "error_code");
    auto data = ParseSubObject(*header, "data");
    if (!id || !error || !data) {
        return std::nullopt;
    }
    RpcResponse out;
    out.id = *id;
    out.error_code = *error;
    out.ok = header->find("\"ok\":true") != std::string_view::npos;
    out.data = std::move(*data);
    out.stream.assign(frame.begin() + consumed, frame.end());
    return out;
}

RpcSession::RpcSession(std::string secret_hex, std::string cache_dir)
    : RpcSession(std::move(secret_hex), MakeCacheDirOptions(std::move(cache_dir))) {}

RpcSession::RpcSession(std::string secret_hex, RpcSessionOptions options)
    : secret_hex_(std::move(secret_hex)), options_(NormalizeOptions(std::move(options))) {}

std::string RpcSession::CachePath(std::string_view leaf) const {
    return options_.cache_dir + "/" + std::string(leaf);
}

bool RpcSession::VerifyPeerUid(uint32_t uid) {
    const bool ok = uid == 0 || uid == 2000;
    last_error_ = ok ? "" : "ERR_PEER_REJECTED";
    return ok;
}

std::string RpcSession::IssueChallenge() {
    nonce_hex_ = RandomNonceHex();
    nonce_used_ = false;
    last_error_.clear();
    return nonce_hex_;
}

bool RpcSession::VerifyChallenge(std::string_view hmac_hex) {
    if (nonce_hex_.empty()) {
        last_error_ = "ERR_AUTH_FAILED";
        return false;
    }
    if (nonce_used_) {
        last_error_ = "ERR_AUTH_REPLAY";
        return false;
    }
    nonce_used_ = true;
    const std::string expected = ComputeHmacSha256Hex(secret_hex_, nonce_hex_);
    if (!ConstantTimeHexEquals(expected, hmac_hex)) {
        last_error_ = "ERR_AUTH_FAILED";
        authenticated_ = false;
        return false;
    }
    authenticated_ = true;
    last_error_.clear();
    return true;
}

RpcResponse RpcSession::Error(const RpcRequest& request, std::string error_code) const {
    RpcResponse response;
    response.id = request.id;
    response.ok = false;
    response.error_code = std::move(error_code);
    return response;
}

RpcResponse RpcSession::Dispatch(const RpcRequest& request) {
    if (request.cmd == "AUTH_CHALLENGE") {
        RpcResponse response;
        response.id = request.id;
        response.ok = true;
        response.data["nonce"] = IssueChallenge();
        return response;
    }
    if (request.cmd == "AUTH_VERIFY") {
        const auto hmac = request.payload.find("hmac");
        if (hmac == request.payload.end() || !VerifyChallenge(hmac->second)) {
            return Error(request, last_error_.empty() ? "ERR_AUTH_FAILED" : last_error_);
        }
        RpcResponse response;
        response.id = request.id;
        response.ok = true;
        response.data["authenticated"] = "true";
        return response;
    }
    if (!authenticated_) {
        return Error(request, "ERR_UNAUTHORIZED");
    }
    if (!IsKnownCommand(request.cmd)) {
        return Error(request, "ERR_BAD_COMMAND");
    }

    RpcResponse response;
    response.id = request.id;
    response.ok = true;

    if (request.cmd == "STATUS") {
        response.data["daemon"] = "darklord";
        response.data["version"] = "1";
        response.data["authenticated"] = "true";
        const auto parsed = ReadProfileKvFile(CachePath("profile.kv").c_str());
        response.data["profile_loaded"] = parsed.has_value() ? "true" : "false";
        if (parsed.has_value()) {
            const auto add_field = [&](const char* kv_key, const char* resp_key) {
                const auto it = parsed->find(kv_key);
                if (it != parsed->end() && !it->second.empty()) {
                    response.data[resp_key] = it->second;
                }
            };
            add_field("META_PROFILE_ID", "profile_id");
            add_field("BUILD_MODEL", "model");
            add_field("BUILD_BRAND", "brand");
            add_field("BUILD_FINGERPRINT", "fingerprint");
        }
        TproxyManager tproxy(options_.cache_dir, options_.process_runner, options_.tproxy_local_port,
                             options_.tproxy_bin, options_.cmd_timeout_ms);
        response.data["proxy_active"] = tproxy.IsActive() ? "true" : "false";
        response.data["keybox_present"] = ::access(CachePath("keybox.xml").c_str(), R_OK) == 0 ? "true" : "false";
        response.data["pif_present"] = ::access(CachePath("pif.json").c_str(), R_OK) == 0 ? "true" : "false";
        const std::string hw_serial = ReadHardwareSerial();
        const UsbNetSubnet subnet = DeriveUsbNetSubnet(hw_serial);
        response.data["hw_serial"] = hw_serial;
        response.data["usb_ip"] = subnet.phone_ip;
        response.data["usb_iface"] = DetectActiveUsbNetInterface();
        response.data["lan_ip"] = DetectLanIpv4();
        response.data["usb_mode"] = ReadPersistedUsbMode(options_.cache_dir);
        response.data["tcp_port"] = U64ToString(kControlTcpPort);
        std::string hide_dev = "1";
        if (parsed.has_value()) {
            const auto h_it = parsed->find("ID_HIDE_DEV_OPTIONS");
            if (h_it != parsed->end() && !h_it->second.empty()) {
                hide_dev = h_it->second;
            }
        }
        response.data["hide_dev_options"] = (hide_dev == "0" || hide_dev == "false") ? "false" : "true";
#ifdef __ANDROID__
        response.data["usb_config"] = android::base::GetProperty("sys.usb.config", "");
        response.data["adbd_running"] =
            android::base::GetProperty("init.svc.adbd", "") == "running" ? "true" : "false";
#else
        response.data["usb_config"] = ReadPersistedUsbMode(options_.cache_dir);
        response.data["adbd_running"] = "false";
#endif
    } else if (request.cmd == "SET_PROFILE") {
        const std::string kv = PayloadValue(request, "profile_kv");
        const auto parsed = ParseAndVerifyProfileKv(kv);
        if (!parsed || !AtomicWriteFile(CachePath("profile.kv"), kv, 0644) ||
            (!PayloadValue(request, "profile_json").empty() &&
             !AtomicWriteFile(CachePath("profile.json"), PayloadValue(request, "profile_json"), 0600))) {
            return Error(request, "ERR_IO");
        }
        ApplyRuntimeProfileSettings(*parsed, options_.process_runner, options_.settings_bin,
                                    options_.cmd_timeout_ms, &response.data);
        response.data["locale_preserved"] = "true";
        response.data["written"] = "profile.json,profile.kv";
    } else if (request.cmd == "WIPE_CLEAN" || request.cmd == "APPLY_AND_REBOOT") {
        WipeSpec spec;
        spec.mode = PayloadValue(request, "mode", "standard");
        if (!IsValidWipeMode(spec.mode)) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        spec.wipe_packages = SplitList(PayloadValue(request, "wipe_packages"));
        if (spec.mode != "none" && spec.mode != "lite") {
            static constexpr const char* kStandardExtraResetPackages[] = {
                "com.google.android.apps.subscriptions.red",
            };
            for (const char* pkg : kStandardExtraResetPackages) {
                if (std::find(spec.wipe_packages.begin(), spec.wipe_packages.end(), pkg) ==
                    spec.wipe_packages.end()) {
                    spec.wipe_packages.emplace_back(pkg);
                }
            }
        }
        spec.uninstall_packages = SplitList(PayloadValue(request, "uninstall_packages"));
        spec.exempt_packages = {"com.android.adbkeyboard", "com.darklor.audit"};
        for (const auto& extra_exempt : SplitList(PayloadValue(request, "exempt_packages"))) {
            if (IsValidPackageName(extra_exempt) &&
                std::find(spec.exempt_packages.begin(), spec.exempt_packages.end(), extra_exempt) ==
                    spec.exempt_packages.end()) {
                spec.exempt_packages.push_back(extra_exempt);
            }
        }
        const std::string wipe_dots = PayloadValue(request, "wipe_sdcard_dotfiles", spec.mode == "none" ? "0" : "1");
        spec.wipe_sdcard_dotfiles = (wipe_dots != "0" && wipe_dots != "false");
        const std::string wipe_all = PayloadValue(request, "wipe_sdcard_all", "0");
        spec.wipe_sdcard_all = (wipe_all == "1" || wipe_all == "true");

        const auto installed_3p = SplitList(PayloadValue(request, "installed_3p"));
        const auto plan = BuildWipePlan(spec, installed_3p);
        response.data["planned_actions"] = U64ToString(plan.size());
        response.data["requires_reboot"] = "true";
        if (request.cmd == "APPLY_AND_REBOOT") {
            // 1. Validate ALL inputs (profile_kv + proxy_action + ProxySpec) BEFORE any filesystem write.
            const std::string kv = PayloadValue(request, "profile_kv");
            const std::string json = PayloadValue(request, "profile_json");
            std::optional<std::map<std::string, std::string>> parsed_kv;
            if (!kv.empty()) {
                parsed_kv = ParseAndVerifyProfileKv(kv);
                if (!parsed_kv.has_value()) {
                    return Error(request, "ERR_BAD_PAYLOAD");
                }
            }

            const std::string proxy_action = PayloadValue(request, "proxy_action", "keep");
            if (proxy_action != "keep" && proxy_action != "clear" && proxy_action != "replace") {
                return Error(request, "ERR_BAD_PAYLOAD");
            }
            ProxySpec proxy;
            if (proxy_action == "replace") {
                proxy.scheme = PayloadValue(request, "scheme", "socks5");
                proxy.host = PayloadValue(request, "host");
                proxy.port = ParseStrictPort(PayloadValue(request, "port"));
                proxy.user = PayloadValue(request, "user");
                proxy.pass = PayloadValue(request, "pass");
                proxy.fail_closed = PayloadValue(request, "fail_closed", "1") != "0";
                if (!ValidateProxySpec(proxy)) {
                    return Error(request, "ERR_BAD_PAYLOAD");
                }
            }

            // 2. Atomically persist profile.kv (0644), profile.json (0600), proxy.conf (0600), and wipe markers.
            const std::string kv_path = CachePath("profile.kv");
            if (!kv.empty() && !AtomicWriteFile(kv_path, kv, 0644)) {
                return Error(request, "ERR_IO");
            }
            if (!json.empty() && !AtomicWriteFile(CachePath("profile.json"), json, 0600)) {
                return Error(request, "ERR_IO");
            }
            const std::string proxy_path = CachePath("proxy.conf");
            if (proxy_action == "clear") {
                if (PayloadValue(request, "fail_closed") == "0") {
                    if (!AtomicWriteFile(proxy_path, "fail_closed=0\n", 0600)) {
                        return Error(request, "ERR_IO");
                    }
                } else if (::unlink(proxy_path.c_str()) != 0 && errno != ENOENT) {
                    return Error(request, "ERR_IO");
                }
            } else if (proxy_action == "replace") {
                if (!AtomicWriteFile(proxy_path, SerializeProxyConfig(proxy), 0600)) {
                    return Error(request, "ERR_IO");
                }
            }

            const bool pending_boot_wipe =
                (spec.mode == "standard" || spec.mode == "deep" || spec.mode == "factory_reset");
            const std::string pending_sys_marker = CachePath(".pending_sys_wipe");
            if (pending_boot_wipe) {
                if (!AtomicWriteFile(pending_sys_marker, spec.mode + "\n", 0600)) {
                    return Error(request, "ERR_IO");
                }
            } else if (::unlink(pending_sys_marker.c_str()) != 0 && errno != ENOENT) {
                return Error(request, "ERR_IO");
            }
            response.data["pending_boot_wipe"] = pending_boot_wipe ? "true" : "false";

            const bool pending_keystore_wipe = (spec.mode == "deep" || spec.mode == "factory_reset");
            const std::string ks_dir = CachePath("ks");
            const std::string ks_marker = CachePath("ks/pending_wipe");
            if (pending_keystore_wipe) {
                if (::mkdir(ks_dir.c_str(), 0770) != 0 && errno != EEXIST) {
                    return Error(request, "ERR_IO");
                }
#ifdef __ANDROID__
                (void)::chown(ks_dir.c_str(), 0, 1017);  // AID_KEYSTORE
#endif
                if (::chmod(ks_dir.c_str(), 0770) != 0) {
                    return Error(request, "ERR_IO");
                }
                if (!AtomicWriteFile(ks_marker, "1\n", 0644)) {
                    return Error(request, "ERR_IO");
                }
            } else if (::unlink(ks_marker.c_str()) != 0 && errno != ENOENT) {
                return Error(request, "ERR_IO");
            }
            response.data["pending_keystore_wipe"] = pending_keystore_wipe ? "true" : "false";

            // 3. Execute FBE-preserving selective wipe (pm clear/uninstall + safe telemetry/dotfile cleanup).
            const std::string_view root_prefix =
                (options_.cache_dir == "/cache/darklor") ? std::string_view{} : std::string_view(options_.cache_dir);
            const auto exec_res = ExecuteWipePlan(spec, installed_3p, root_prefix);
            response.data["executed_actions"] = U64ToString(exec_res.executed_actions);
            response.data["wiped_paths"] = U64ToString(exec_res.wiped_paths);
            response.data["failed_actions"] = U64ToString(exec_res.failed_actions);

            // 4. Persist timezone, device_name, and bluetooth_name from profile.kv; never mutate system UI language.
            if (!parsed_kv.has_value()) {
                parsed_kv = ReadProfileKvFile(kv_path.c_str());
            }
            if (parsed_kv.has_value()) {
                ApplyRuntimeProfileSettings(*parsed_kv, options_.process_runner, options_.settings_bin,
                                            options_.cmd_timeout_ms, &response.data);
            }
            response.data["locale_preserved"] = "true";

            // 5. Flush filesystem buffers cleanly before rebooting so profile & proxy state survive.
            ::sync();
            ::usleep(250000);
            const bool rebooted = options_.reboot_trigger ? options_.reboot_trigger() : TriggerReboot();
            if (!rebooted) {
                return Error(request, "ERR_REBOOT_FAILED");
            }
            response.data["rebooting"] = "true";
        }
    } else if (request.cmd == "SET_PROXY") {
        ProxySpec proxy;
        proxy.scheme = PayloadValue(request, "scheme", "socks5");
        proxy.host = PayloadValue(request, "host");
        proxy.port = ParseStrictPort(PayloadValue(request, "port"));
        proxy.user = PayloadValue(request, "user");
        proxy.pass = PayloadValue(request, "pass");
        proxy.fail_closed = PayloadValue(request, "fail_closed", "1") != "0";
        if (!ValidateProxySpec(proxy)) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        TproxyManager tproxy(options_.cache_dir, options_.process_runner, options_.tproxy_local_port,
                             options_.tproxy_bin, options_.cmd_timeout_ms);
        const TproxyResult res = tproxy.Apply(proxy);
        if (!res.ok) {
            RpcResponse err = Error(request, res.error_code.empty() ? "ERR_PROXY_FAILED" : res.error_code);
            err.data["active"] = "false";
            err.data["fail_closed_armed"] = res.fail_closed_armed ? "true" : "false";
            if (!res.failed_step.empty()) err.data["failed_step"] = res.failed_step;
            return err;
        }
        response.data["active"] = "true";
        response.data["local_port"] = U64ToString(options_.tproxy_local_port);
        response.data["pid"] = LongToString(static_cast<long>(res.pid));
        response.data["rules"] = U64ToString(res.applied_rules);
        response.data["fail_closed_armed"] = "false";
    } else if (request.cmd == "CLEAR_PROXY") {
        // Default fail_closed=0 so clearing a proxy restores normal internet unless explicitly kept armed.
        const bool keep_fail_closed = PayloadValue(request, "fail_closed", "0") == "1";
        TproxyManager tproxy(options_.cache_dir, options_.process_runner, options_.tproxy_local_port,
                             options_.tproxy_bin, options_.cmd_timeout_ms);
        const TproxyResult res = tproxy.Clear(keep_fail_closed);
        if (!res.ok) {
            RpcResponse err = Error(request, res.error_code.empty() ? "ERR_PROXY_FAILED" : res.error_code);
            err.data["active"] = "false";
            err.data["fail_closed_armed"] = res.fail_closed_armed ? "true" : "false";
            if (!res.failed_step.empty()) err.data["failed_step"] = res.failed_step;
            return err;
        }
        response.data["active"] = "false";
        response.data["fail_closed_armed"] = res.fail_closed_armed ? "true" : "false";
        response.data["stopped_pid"] = res.pid > 0 ? LongToString(static_cast<long>(res.pid)) : "0";
    } else if (request.cmd == "SET_KEYBOX") {
        if (request.stream.empty() ||
            !AtomicWriteFile(CachePath("keybox.xml"),
                             std::string_view(reinterpret_cast<const char*>(request.stream.data()), request.stream.size()), 0644)) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        response.data["installed"] = "true";
    } else if (request.cmd == "CLEAR_KEYBOX") {
        const std::string kb_path = CachePath("keybox.xml");
        if (::unlink(kb_path.c_str()) != 0 && errno != ENOENT) {
            return Error(request, "ERR_IO");
        }
        (void)SyncDirectory(options_.cache_dir);
        response.data["cleared"] = "true";
        response.data["keybox_present"] = "false";
    } else if (request.cmd == "SET_PIF") {
        const std::string json = PayloadValue(request, "pif_json");
        if (json.empty() || !AtomicWriteFile(CachePath("pif.json"), json, 0644)) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        response.data["installed"] = "true";
    } else if (request.cmd == "HOT_UPDATE_SIM") {
        if (PayloadHasAnyControlChars(request.payload)) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        std::map<std::string, std::string> updates;
        std::vector<std::string> updated_keys;
        auto apply_field = [&](std::initializer_list<const char*> req_keys,
                               const char* kv_key,
                               auto validator) -> bool {
            for (const char* rk : req_keys) {
                const auto it = request.payload.find(rk);
                if (it == request.payload.end()) continue;
                if (it->second.empty()) continue;
                if (HasInvalidKvChars(it->second) || !validator(it->second)) {
                    return false;
                }
                updates[kv_key] = it->second;
                updated_keys.emplace_back(kv_key);
                break;
            }
            return true;
        };

        const bool valid =
            apply_field({"imei", "imei0"}, "TELEPHONY_IMEI0", [](std::string_view v) { return AllDigitsInRange(v, 8, 20); }) &&
            apply_field({"imei1"}, "TELEPHONY_IMEI1", [](std::string_view v) { return AllDigitsInRange(v, 8, 20); }) &&
            apply_field({"meid"}, "TELEPHONY_MEID", [](std::string_view v) { return AllHexInRange(v, 8, 20); }) &&
            apply_field({"imsi"}, "TELEPHONY_IMSI", [](std::string_view v) { return AllDigitsInRange(v, 5, 16); }) &&
            apply_field({"iccid"}, "TELEPHONY_ICCID", [](std::string_view v) { return AllDigitsInRange(v, 10, 22); }) &&
            apply_field({"eid"}, "TELEPHONY_EID", [](std::string_view v) { return AllHexInRange(v, 10, 40); }) &&
            apply_field({"phone_number", "line1_number"}, "TELEPHONY_LINE1NUMBER", IsValidPhoneNumber) &&
            apply_field({"carrier", "operator_name"}, "TELEPHONY_OPERATOR_NAME", [](std::string_view v) { return !v.empty() && v.size() <= 64; }) &&
            apply_field({"mccmnc", "operator_numeric"}, "TELEPHONY_OPERATOR_NUMERIC", [](std::string_view v) { return AllDigitsInRange(v, 5, 6); }) &&
            apply_field({"country_iso"}, "TELEPHONY_COUNTRY_ISO", IsValidCountryIso) &&
            apply_field({"network_type"}, "TELEPHONY_NETWORK_TYPE", IsValidNetworkType);

        if (!valid || updates.empty()) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        const std::string write_err = MergeAndWriteProfileKv(CachePath("profile.kv"), updates);
        if (!write_err.empty()) {
            return Error(request, write_err);
        }
        response.data["applied"] = "true";
        response.data["profile_updated"] = "true";
        response.data["updated_keys"] = JoinCsv(updated_keys);
        response.data["kernel_pushed"] = "false";
        response.data["kernel_stage"] = "not_applicable";
    } else if (request.cmd == "HOT_UPDATE_LOCATION") {
        if (PayloadHasAnyControlChars(request.payload)) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        std::map<std::string, std::string> updates;
        std::vector<std::string> updated_keys;
        auto apply_field = [&](std::initializer_list<const char*> req_keys,
                               const char* kv_key,
                               auto validator) -> bool {
            for (const char* rk : req_keys) {
                const auto it = request.payload.find(rk);
                if (it == request.payload.end()) continue;
                if (it->second.empty()) continue;
                if (HasInvalidKvChars(it->second) || !validator(it->second)) {
                    return false;
                }
                updates[kv_key] = it->second;
                updated_keys.emplace_back(kv_key);
                break;
            }
            return true;
        };

        const bool valid =
            apply_field({"lat", "latitude"}, "LOCATION_LATITUDE", [](std::string_view v) {
                double d = 0.0;
                return ParseStrictDouble(v, &d) && d >= -90.0 && d <= 90.0;
            }) &&
            apply_field({"lon", "longitude"}, "LOCATION_LONGITUDE", [](std::string_view v) {
                double d = 0.0;
                return ParseStrictDouble(v, &d) && d >= -180.0 && d <= 180.0;
            }) &&
            apply_field({"altitude", "alt"}, "LOCATION_ALTITUDE", [](std::string_view v) {
                double d = 0.0;
                return ParseStrictDouble(v, &d) && d >= -1000.0 && d <= 100000.0;
            }) &&
            apply_field({"accuracy", "accuracy_m"}, "LOCATION_ACCURACY_M", [](std::string_view v) {
                double d = 0.0;
                return ParseStrictDouble(v, &d) && d > 0.0 && d <= 100000.0;
            }) &&
            apply_field({"gnss_satellites", "gnss_sv_count"}, "LOCATION_GNSS_SV_COUNT", [](std::string_view v) {
                long long n = 0;
                return ParseStrictLong(v, &n) && n >= 1 && n <= 64;
            }) &&
            apply_field({"timezone"}, "LOCATION_TIMEZONE", IsValidTimezone) &&
            apply_field({"locale"}, "LOCATION_LOCALE", IsValidLocaleTag);

        if (!valid || updates.empty()) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        const std::string write_err = MergeAndWriteProfileKv(CachePath("profile.kv"), updates);
        if (!write_err.empty()) {
            return Error(request, write_err);
        }
        if (const auto tz_it = updates.find("LOCATION_TIMEZONE"); tz_it != updates.end()) {
            response.data["timezone_applied"] =
                ApplyRuntimeTimezone(tz_it->second, options_.process_runner, options_.settings_bin,
                                     options_.cmd_timeout_ms)
                    ? "true"
                    : "false";
        }
        response.data["locale_preserved"] = "true";
        response.data["applied"] = "true";
        response.data["profile_updated"] = "true";
        response.data["updated_keys"] = JoinCsv(updated_keys);
        response.data["kernel_pushed"] = "false";
        response.data["kernel_stage"] = "not_applicable";
    } else if (request.cmd == "SET_BATTERY") {
        if (PayloadHasAnyControlChars(request.payload)) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        std::map<std::string, std::string> updates;
        std::vector<std::string> updated_keys;
        auto apply_int = [&](std::initializer_list<const char*> req_keys,
                             const char* kv_key,
                             long long min_val,
                             long long max_val) -> bool {
            for (const char* rk : req_keys) {
                const auto it = request.payload.find(rk);
                if (it == request.payload.end()) continue;
                if (it->second.empty()) continue;
                long long n = 0;
                if (HasInvalidKvChars(it->second) || !ParseStrictLong(it->second, &n) || n < min_val || n > max_val) {
                    return false;
                }
                updates[kv_key] = LongToString(static_cast<long>(n));
                updated_keys.emplace_back(kv_key);
                break;
            }
            return true;
        };

        bool valid =
            apply_int({"level", "level_start"}, "BATTERY_LEVEL_START", 0, 100) &&
            apply_int({"drain_pct_per_hour", "drain_decipct_hour"}, "BATTERY_DRAIN_DECIPCT_HOUR", 0, 1000) &&
            apply_int({"temp_decidegc", "temp"}, "BATTERY_TEMP_DECIDEGC", -200, 1000) &&
            apply_int({"voltage_mv", "voltage"}, "BATTERY_VOLTAGE_MV", 2500, 5000);

        if (valid) {
            for (const char* rk : {"hide_usb_charging", "hide_usb"}) {
                const auto it = request.payload.find(rk);
                if (it == request.payload.end() || it->second.empty()) continue;
                if (it->second == "1" || it->second == "true") {
                    updates["BATTERY_HIDE_USB_CHARGING"] = "1";
                    updated_keys.emplace_back("BATTERY_HIDE_USB_CHARGING");
                } else if (it->second == "0" || it->second == "false") {
                    updates["BATTERY_HIDE_USB_CHARGING"] = "0";
                    updated_keys.emplace_back("BATTERY_HIDE_USB_CHARGING");
                } else {
                    valid = false;
                }
                break;
            }
        }

        if (!valid || updates.empty()) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        const std::string kv_path = CachePath("profile.kv");
        const std::string write_err = MergeAndWriteProfileKv(kv_path, updates);
        if (!write_err.empty()) {
            return Error(request, write_err);
        }

        const KernelPushResult kres = options_.kernel_pusher(kv_path, options_.ctl_device);
        if (!kres.ok && !kres.ctl_missing) {
            RpcResponse err = Error(request, "ERR_IO");
            err.data["applied"] = "false";
            err.data["profile_updated"] = "true";
            err.data["updated_keys"] = JoinCsv(updated_keys);
            err.data["kernel_pushed"] = "false";
            err.data["kernel_stage"] = kres.stage.empty() ? "ioctl_failed" : kres.stage;
            return err;
        }
        response.data["applied"] = "true";
        response.data["profile_updated"] = "true";
        response.data["updated_keys"] = JoinCsv(updated_keys);
        response.data["kernel_pushed"] = kres.ok ? "true" : "false";
        response.data["kernel_stage"] = kres.ok ? "ok" : "unsupported";
    } else if (request.cmd == "BACKUP_STREAM") {
        std::string sha_hex;
        size_t file_count = 0;
        std::string err_code;
        const auto pkg_it = request.payload.find("packages");
        const std::string_view packages_csv =
            (pkg_it != request.payload.end()) ? std::string_view(pkg_it->second) : std::string_view{};
        if (!BackupStream::PackDirectory(options_.cache_dir, &response.stream, &sha_hex, &file_count, &err_code, packages_csv)) {
            RpcResponse err = Error(request, err_code.empty() ? "BACKUP_UNAVAILABLE" : err_code);
            err.data["status"] = "error";
            return err;
        }
        response.data["status"] = "ok";
        response.data["format"] = "darklor-v1";
        response.data["sha256"] = sha_hex;
        response.data["bytes"] = U64ToString(response.stream.size());
        response.data["files"] = U64ToString(file_count);
    } else if (request.cmd == "RESTORE_STREAM") {
        std::string sha_hex;
        std::string err_code;
        if (!BackupStream::RestoreDirectory(options_.cache_dir, request.stream, &sha_hex, &err_code)) {
            RpcResponse err = Error(request, err_code.empty() ? "ERR_BAD_ARCHIVE" : err_code);
            err.data["status"] = "error";
            return err;
        }
        const std::string kv_path = CachePath("profile.kv");
        if (options_.kernel_pusher) {
            const KernelPushResult kres = options_.kernel_pusher(kv_path, options_.ctl_device);
            response.data["kernel_pushed"] = kres.ok ? "true" : "false";
        }
        const auto restored_kv = ReadProfileKvFile(kv_path.c_str());
        if (restored_kv.has_value()) {
            ApplyRuntimeProfileSettings(*restored_kv, options_.process_runner, options_.settings_bin,
                                        options_.cmd_timeout_ms, &response.data);
        }
        response.data["status"] = "ok";
        response.data["format"] = "darklor-v1";
        response.data["restored"] = "true";
        response.data["verified"] = "true";
        response.data["sha256"] = sha_hex;
    } else if (request.cmd == "RUN_SELF_AUDIT") {
        const std::vector<std::string> audit_argv = {
            options_.audit_cmd_bin,
            "activity",
            "broadcast",
            "--user",
            "0",
            "--include-stopped-packages",
            "--receiver-include-background",
            "-n",
            "com.darklor.audit/.AuditReceiver",
        };
        const CommandResult cmd_res = options_.process_runner.run(audit_argv, options_.audit_timeout_ms, true);
        if (cmd_res.timed_out) {
            RpcResponse err = Error(request, "ERR_AUDIT_TIMEOUT");
            err.data["status"] = "error";
            err.data["error"] = "timeout";
            return err;
        }
        if (!cmd_res.launched || !cmd_res.ok) {
            RpcResponse err = Error(request, "ERR_AUDIT_FAILED");
            err.data["status"] = "error";
            err.data["error"] = "exec_failed";
            err.data["exit_code"] = LongToString(static_cast<long>(cmd_res.exit_code));
            return err;
        }
        std::string report_json;
        std::string parse_err;
        if (!ExtractAuditReportJson(cmd_res.stdout_data, &report_json, &parse_err)) {
            RpcResponse err = Error(request, "ERR_AUDIT_FAILED");
            err.data["status"] = "error";
            err.data["error"] = parse_err;
            return err;
        }
        if (HasTopLevelJsonKey(report_json, "error")) {
            RpcResponse err = Error(request, "ERR_AUDIT_FAILED");
            err.data["status"] = "error";
            err.data["error"] = "collector_error";
            err.data["detail"] = JsonGetString(report_json, "error").value_or("unknown");
            return err;
        }
        response.data["status"] = "ok";
        response.data["audit"] = std::move(report_json);
    } else if (request.cmd == "EARLY_INIT") {
        // Re-run the kernel-state push on demand and report the failing stage
        // so the host can see exactly where early-init breaks down.
        const std::string kv_path = CachePath("profile.kv");
        const KernelPushResult kres = options_.kernel_pusher(kv_path, options_.ctl_device);
        response.data["stage"] = kres.stage.empty() ? "unknown" : kres.stage;
        response.data["pushed"] = kres.ok ? "true" : "false";
        // expose kv readability for remote diagnosis
        {
            struct stat stbuf{};
            const bool exists = ::stat(kv_path.c_str(), &stbuf) == 0;
            response.data["kv_exists"] = exists ? "true" : "false";
            if (exists) response.data["kv_size"] = U64ToString(static_cast<unsigned long long>(stbuf.st_size));
        }
    } else if (request.cmd == "LIST_PACKAGES") {
        const std::string scope = PayloadValue(request, "scope", "third_party");
        if (scope != "third_party" && scope != "all") {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        std::vector<std::string> argv = {options_.pm_bin, "list", "packages"};
        if (scope == "third_party") argv.emplace_back("-3");
        const CommandResult res = options_.process_runner.run(argv, options_.audit_timeout_ms, true);
        if (!res.launched || !res.ok) {
            return Error(request, res.timed_out ? "ERR_TIMEOUT" : "ERR_CMD_FAILED");
        }
        std::vector<std::string> pkgs;
        size_t pos = 0;
        while (pos < res.stdout_data.size()) {
            const size_t end = res.stdout_data.find('\n', pos);
            std::string_view line = end == std::string_view::npos
                                        ? std::string_view(res.stdout_data).substr(pos)
                                        : std::string_view(res.stdout_data).substr(pos, end - pos);
            while (!line.empty() && (line.back() == '\r' || line.back() == ' ')) line.remove_suffix(1);
            if (line.starts_with("package:")) line.remove_prefix(8);
            if (IsValidPackageName(line)) pkgs.emplace_back(line);
            if (end == std::string_view::npos) break;
            pos = end + 1;
        }
        std::sort(pkgs.begin(), pkgs.end());
        pkgs.erase(std::unique(pkgs.begin(), pkgs.end()), pkgs.end());
        std::string joined;
        for (size_t i = 0; i < pkgs.size(); ++i) {
            if (i > 0) joined.push_back('\n');
            joined += pkgs[i];
        }
        response.data["count"] = U64ToString(pkgs.size());
        response.data["packages"] = std::move(joined);
    } else if (request.cmd == "INSTALL_APK") {
        constexpr size_t kMaxApkBytes = 512ULL * 1024 * 1024;
        if (request.stream.empty() || request.stream.size() > kMaxApkBytes) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        const std::string tmp_apk = CachePath("tmp_install.apk");
        const std::string_view apk_view(reinterpret_cast<const char*>(request.stream.data()),
                                        request.stream.size());
        if (!AtomicWriteFile(tmp_apk, apk_view, 0644)) {
            return Error(request, "ERR_IO");
        }
        const std::string size_str = U64ToString(request.stream.size());
        CommandResult res;
        if (options_.pm_bin == "/system/bin/pm") {
            // Stream APK over stdin (`pm install -S <bytes>`) so system_server never needs path access
            // to /data/local/tmp (which violates domain.te shell_data_file neverallow on user builds).
            res = options_.process_runner.run(
                {"/system/bin/sh", "-c",
                 "pm install -r -g -S \"$1\" < \"$2\" || pm install -r -S \"$1\" < \"$2\"",
                 "darklor_install", size_str, tmp_apk},
                options_.install_timeout_ms, true);
        } else {
            res = options_.process_runner.run(
                {options_.pm_bin, "install", "-r", "-g", tmp_apk}, options_.install_timeout_ms, true);
            if (!res.ok) {
                res = options_.process_runner.run(
                    {options_.pm_bin, "install", "-r", tmp_apk}, options_.install_timeout_ms, true);
            }
        }
        (void)::unlink(tmp_apk.c_str());
        if (!res.launched || !res.ok) {
            RpcResponse err = Error(request, res.timed_out ? "ERR_TIMEOUT" : "ERR_INSTALL_FAILED");
            err.data["output"] = res.stdout_data;
            return err;
        }
        response.data["installed"] = "true";
        response.data["bytes"] = U64ToString(request.stream.size());
        response.data["output"] = res.stdout_data;
    } else if (request.cmd == "UNINSTALL_PACKAGE" || request.cmd == "WIPE_PACKAGE") {
        std::vector<std::string> pkgs = SplitList(PayloadValue(request, "packages"));
        const std::string single = PayloadValue(request, "package");
        if (!single.empty()) pkgs.push_back(single);
        if (pkgs.empty()) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        for (const auto& p : pkgs) {
            if (!IsValidPackageName(p)) {
                return Error(request, "ERR_BAD_PAYLOAD");
            }
        }
        const bool is_uninstall = (request.cmd == "UNINSTALL_PACKAGE");
        std::vector<std::string> succeeded;
        std::vector<std::string> failed;
        for (const auto& p : pkgs) {
            const std::vector<std::string> argv = is_uninstall
                ? std::vector<std::string>{options_.pm_bin, "uninstall", p}
                : std::vector<std::string>{options_.pm_bin, "clear", p};
            const CommandResult res = options_.process_runner.run(argv, options_.audit_timeout_ms, true);
            if (res.launched && res.ok) {
                succeeded.push_back(p);
            } else {
                failed.push_back(p);
            }
        }
        response.data[is_uninstall ? "uninstalled" : "wiped"] = JoinCsv(succeeded);
        response.data["failed"] = JoinCsv(failed);
        response.data["count"] = U64ToString(succeeded.size());
        if (succeeded.empty() && !failed.empty()) {
            RpcResponse err = Error(request, "ERR_CMD_FAILED");
            err.data = std::move(response.data);
            return err;
        }
    } else if (request.cmd == "PUSH_FILE") {
        constexpr size_t kMaxPushBytes = 512ULL * 1024 * 1024;
        const std::string filename = PayloadValue(request, "filename");
        const std::string dest_req = PayloadValue(request, "dest_dir", options_.push_download_dir);
        if (!IsSafeFilename(filename) || request.stream.empty() || request.stream.size() > kMaxPushBytes) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        const bool allowed_dir = (dest_req == options_.push_download_dir) ||
                                 (dest_req == "/sdcard/Download") ||
                                 (dest_req == options_.cache_dir);
        if (!allowed_dir) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        (void)::mkdir(dest_req.c_str(), 0755);
        const std::string full_path = dest_req + "/" + filename;
        const std::string_view data_view(reinterpret_cast<const char*>(request.stream.data()),
                                         request.stream.size());
        if (!AtomicWriteFile(full_path, data_view, 0644)) {
            return Error(request, "ERR_IO");
        }
        response.data["pushed"] = "true";
        response.data["path"] = full_path;
        response.data["bytes"] = U64ToString(request.stream.size());
    } else if (request.cmd == "INPUT_TEXT") {
        const std::string text_b64 = PayloadValue(request, "text_b64");
        const std::string text = PayloadValue(request, "text");
        CommandResult res;
        if (!text_b64.empty()) {
            if (!IsSafeBase64(text_b64)) return Error(request, "ERR_BAD_PAYLOAD");
            res = options_.process_runner.run(
                {options_.am_bin, "broadcast", "-a", "ADB_INPUT_B64", "--es", "msg", text_b64},
                options_.cmd_timeout_ms, true);
        } else if (!text.empty()) {
            if (!IsSafeAsciiInput(text)) return Error(request, "ERR_BAD_PAYLOAD");
            res = options_.process_runner.run(
                {options_.input_bin, "text", text}, options_.cmd_timeout_ms, true);
        } else {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        if (!res.launched || !res.ok) {
            return Error(request, res.timed_out ? "ERR_TIMEOUT" : "ERR_CMD_FAILED");
        }
        response.data["sent"] = "true";
    } else if (request.cmd == "OPEN_URL") {
        const std::string url = PayloadValue(request, "url");
        if (!IsSafeHttpUrl(url)) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        const CommandResult res = options_.process_runner.run(
            {options_.am_bin, "start", "-a", "android.intent.action.VIEW", "-d", url},
            options_.cmd_timeout_ms, true);
        if (!res.launched || !res.ok) {
            return Error(request, res.timed_out ? "ERR_TIMEOUT" : "ERR_CMD_FAILED");
        }
        response.data["opened"] = "true";
    } else if (request.cmd == "REBOOT") {
        const std::string target = PayloadValue(request, "target");
        if (!target.empty() && target != "recovery" && target != "bootloader" && target != "download") {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        ::sync();
        bool ok = false;
        if (options_.reboot_target_trigger) {
            ok = options_.reboot_target_trigger(target);
        } else if (target.empty() && options_.reboot_trigger) {
            ok = options_.reboot_trigger();
        } else {
            ok = TriggerRebootTarget(target);
        }
        if (!ok) {
            return Error(request, "ERR_REBOOT_FAILED");
        }
        response.data["rebooting"] = "true";
        response.data["target"] = target.empty() ? "normal" : target;
    } else if (request.cmd == "SET_ADB_MODE") {
        const std::string normalized = NormalizeUsbMode(PayloadValue(request, "mode"));
        if (!IsValidUsbMode(normalized)) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        if (!AtomicWriteFile(CachePath("usb_mode"), normalized + "\n", 0644)) {
            return Error(request, "ERR_IO");
        }
        const bool applied = options_.usb_mode_applier
            ? options_.usb_mode_applier(normalized)
            : ApplyUsbModeDefault(normalized, options_.process_runner, options_.settings_bin,
                                  options_.cmd_timeout_ms);
        if (!applied) {
            return Error(request, "ERR_CMD_FAILED");
        }
        response.data["usb_mode"] = normalized;
        response.data["adb_enabled"] =
            (normalized == "rndis_adb" || normalized == "ncm_adb" || normalized == "adb") ? "true" : "false";
    } else if (request.cmd == "SET_HIDE_DEV_OPTIONS") {
        const std::string raw = PayloadValue(request, "enabled");
        if (raw != "0" && raw != "1" && raw != "true" && raw != "false") {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        const bool hide = (raw == "1" || raw == "true");
        const std::string write_err = MergeAndWriteProfileKv(
            CachePath("profile.kv"), {{"ID_HIDE_DEV_OPTIONS", hide ? "1" : "0"}});
        if (!write_err.empty()) {
            return Error(request, write_err);
        }
        response.data["hide_dev_options"] = hide ? "true" : "false";
    } else if (request.cmd == "START_SCREEN_STREAM") {
        const std::string scid = PayloadValue(request, "scid");
        if (!AllHexInRange(scid, 8, 8)) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        auto parse_bound = [&](const char* key, long long def_val, long long lo, long long hi, long long* out) -> bool {
            const std::string raw = PayloadValue(request, key);
            if (raw.empty()) {
                *out = def_val;
                return true;
            }
            long long v = 0;
            if (!ParseStrictLong(raw, &v) || v < lo || v > hi) return false;
            *out = v;
            return true;
        };
        long long max_size = 720, max_fps = 30, bit_rate = 4000000;
        if (!parse_bound("max_size", 720, 0, 2160, &max_size) ||
            !parse_bound("max_fps", 30, 0, 120, &max_fps) ||
            !parse_bound("video_bit_rate", 4000000, 0, 32000000, &bit_rate)) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        const bool control = PayloadValue(request, "control", "1") != "0";
        const bool stay_awake = PayloadValue(request, "stay_awake", "1") != "0";
        const bool power_on = PayloadValue(request, "power_on", "1") != "0";

        std::string args = "scid=" + scid +
                           "\nmax_size=" + LongToString(static_cast<long>(max_size)) +
                           "\nmax_fps=" + LongToString(static_cast<long>(max_fps)) +
                           "\nvideo_bit_rate=" + LongToString(static_cast<long>(bit_rate)) +
                           "\ncontrol=" + (control ? "true" : "false") +
                           "\nstay_awake=" + (stay_awake ? "true" : "false") +
                           "\npower_on=" + (power_on ? "true" : "false") + "\n";
        if (!AtomicWriteFile(options_.scrcpy_args_path, args, 0644)) {
            return Error(request, "ERR_IO");
        }
        const bool started = options_.scrcpy_trigger
            ? options_.scrcpy_trigger("start")
            : TriggerScrcpyServiceDefault("start");
        if (!started) {
            return Error(request, "ERR_CMD_FAILED");
        }
        response.data["started"] = "true";
        response.data["scid"] = scid;
    } else if (request.cmd == "STOP_SCREEN_STREAM") {
        const bool stopped = options_.scrcpy_trigger
            ? options_.scrcpy_trigger("stop")
            : TriggerScrcpyServiceDefault("stop");
        if (!stopped) {
            return Error(request, "ERR_CMD_FAILED");
        }
        response.data["stopped"] = "true";
    } else if (request.cmd == "ATTACH_SCREEN_STREAM") {
        // Handled at transport level in main.cpp; unit-test dispatch returns ERR_BAD_STATE if called directly.
        return Error(request, "ERR_BAD_STATE");
    }
    return response;
}

}  // namespace darklor
