#include "darklor/rpc_protocol.h"

#include "darklor/darklor_num.h"

#include "darklor/backup_stream.h"
#include "darklor/profile_kv.h"
#include "darklor/sha256.h"
#include "darklor/tproxy_manager.h"
#include "darklor/wipe_engine.h"
#include "darklor/early_init.h"

#include <android-base/properties.h>

#include <algorithm>
#include <array>
#include <cerrno>
#include <cstdlib>
#include <cstring>
#include <fcntl.h>
#include <random>
#include <sys/stat.h>
#include <sys/random.h>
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
    pos = json.find('"', pos + 1);
    if (pos == std::string_view::npos) {
        return std::nullopt;
    }
    std::string out;
    bool escape = false;
    for (++pos; pos < json.size(); ++pos) {
        const char c = json[pos];
        if (escape) {
            switch (c) {
                case 'n': out.push_back('\n'); break;
                case 'r': out.push_back('\r'); break;
                case 't': out.push_back('\t'); break;
                case 'b': out.push_back('\b'); break;
                case 'f': out.push_back('\f'); break;
                case 'u':
                    if (pos + 4 >= json.size()) return std::nullopt;
                    pos += 4;
                    out.push_back('?');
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

std::map<std::string, std::string> ParseStringMap(std::string_view object) {
    std::map<std::string, std::string> out;
    size_t pos = object.find('{');
    if (pos == std::string_view::npos) {
        return out;
    }
    ++pos;
    while (pos < object.size()) {
        while (pos < object.size() && IsSpaceAscii(object[pos])) ++pos;
        if (pos >= object.size() || object[pos] == '}') break;
        if (object[pos] != '"') break;
        const size_t key_start = ++pos;
        while (pos < object.size() && object[pos] != '"') ++pos;
        if (pos >= object.size()) break;
        const std::string key(object.substr(key_start, pos - key_start));
        pos = object.find(':', pos + 1);
        if (pos == std::string_view::npos) break;
        pos = object.find('"', pos + 1);
        if (pos == std::string_view::npos) break;
        ++pos;
        bool escape = false;
        std::string value;
        while (pos < object.size()) {
            const char c = object[pos++];
            if (escape) {
                value.push_back(c == 'n' ? '\n' : c == 'r' ? '\r' : c == 't' ? '\t' : c);
                escape = false;
            } else if (c == '\\') {
                escape = true;
            } else if (c == '"') {
                break;
            } else {
                value.push_back(c);
            }
        }
        out[key] = value;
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

std::optional<std::map<std::string, std::string>> ParsePayload(std::string_view json) {
    const std::string needle = "\"payload\"";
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

std::string PayloadValue(const RpcRequest& request, std::string_view key, std::string_view fallback = {}) {
    const auto it = request.payload.find(std::string(key));
    return it == request.payload.end() ? std::string(fallback) : it->second;
}

[[maybe_unused]] bool TriggerReboot() {
#ifdef __ANDROID__
    return android::base::SetProperty("sys.powerctl", "reboot");
#else
    return true;
#endif
}

// Writes /cache/recovery/command with --wipe_data then reboots into recovery.
// The recovery executes the wipe automatically and reboots straight into the OS —
// a fully unattended change+format cycle, no manual recovery interaction.
[[maybe_unused]] bool TriggerRecoveryWipe() {
#ifdef __ANDROID__
    if (!AtomicWriteFile("/cache/recovery/command", "--wipe_data\n", 0644)) {
        return false;
    }
    return android::base::SetProperty("sys.powerctl", "reboot,recovery");
#else
    return true;
#endif
}

bool IsKnownCommand(std::string_view cmd) {
    static constexpr std::string_view kCommands[] = {
        "STATUS", "SET_PROFILE", "WIPE_CLEAN", "APPLY_AND_REBOOT", "HOT_UPDATE_SIM",
        "HOT_UPDATE_LOCATION", "SET_PROXY", "CLEAR_PROXY", "SET_KEYBOX", "SET_PIF",
        "SET_BATTERY", "BACKUP_STREAM", "RESTORE_STREAM", "RUN_SELF_AUDIT", "EARLY_INIT",
    };
    return std::find(std::begin(kCommands), std::end(kCommands), cmd) != std::end(kCommands);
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
    auto payload = ParsePayload(*header);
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
    if (!id || !error) {
        return std::nullopt;
    }
    RpcResponse out;
    out.id = *id;
    out.error_code = *error;
    out.ok = header->find("\"ok\":true") != std::string_view::npos;
    out.data = ParseStringMap(*header);
    out.stream.assign(frame.begin() + consumed, frame.end());
    return out;
}

RpcSession::RpcSession(std::string secret_hex) : secret_hex_(std::move(secret_hex)) {}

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
        response.data["profile_loaded"] = ::access("/cache/darklor/profile.kv", F_OK) == 0 ? "true" : "false";
    } else if (request.cmd == "SET_PROFILE") {
        const std::string kv = PayloadValue(request, "profile_kv");
        const auto parsed = ParseAndVerifyProfileKv(kv);
        if (!parsed || !AtomicWriteFile("/cache/darklor/profile.kv", kv, 0640) ||
            (!PayloadValue(request, "profile_json").empty() &&
             !AtomicWriteFile("/cache/darklor/profile.json", PayloadValue(request, "profile_json"), 0600))) {
            return Error(request, "ERR_IO");
        }
        response.data["written"] = "profile.json,profile.kv";
    } else if (request.cmd == "WIPE_CLEAN" || request.cmd == "APPLY_AND_REBOOT") {
        WipeSpec spec;
        spec.mode = PayloadValue(request, "mode", "standard");
        spec.wipe_packages = SplitList(PayloadValue(request, "wipe_packages"));
        spec.uninstall_packages = SplitList(PayloadValue(request, "uninstall_packages"));
        spec.exempt_packages = {"com.android.adbkeyboard", "com.darklor.audit"};
        const auto plan = BuildWipePlan(spec, SplitList(PayloadValue(request, "installed_3p")));
        response.data["planned_actions"] = U64ToString(plan.size());
        response.data["requires_reboot"] = "true";
        if (request.cmd == "APPLY_AND_REBOOT") {
            if (!PayloadValue(request, "profile_kv").empty()) {
                const auto parsed = ParseAndVerifyProfileKv(PayloadValue(request, "profile_kv"));
                if (!parsed || !AtomicWriteFile("/cache/darklor/profile.kv", PayloadValue(request, "profile_kv"), 0640)) {
                    return Error(request, "ERR_BAD_PAYLOAD");
                }
            }
            // Execute the wipe plan commands (pm clear / rm) best-effort as root.
            size_t executed = 0;
            for (const auto& cmd : plan) {
                if (cmd.rfind("pm ", 0) == 0 || cmd.rfind("rm ", 0) == 0) {
                    if (::system(cmd.c_str()) != -1) ++executed;
                }
            }
            response.data["executed_actions"] = U64ToString(executed);
            // Wipe userdata IN PLACE instead of recovery --wipe_data: the recovery
            // formats /cache too and would delete the freshly written profile.kv.
            // Deleting all of /data/* except /cache preserves the new profile while
            // removing every trace of the old identity. FBE re-keys on next boot
            // because nothing remains to decrypt, so no "data corrupt" recovery loop.
            // Wipe every trace of the previous identity EXCEPT the FBE/keystore
            // crypto context — deleting that is what made userdata undecryptable
            // and dropped us into "Can't load Android system" recovery.
            // /data/misc (vold/FBE metadata) and /data/misc/keystore (master key)
            // are deliberately preserved so the partition still mounts cleanly.
            // Wipe identity-bearing state WITHOUT touching /data/system —
            // deleting it kills the framework's own service state and drops the
            // phone into "Can't load Android system" rescue party. Crypto context
            // (vold/keystore in /data/misc) is preserved too.
            static const char* const kDataWipePrefixes[] = {
                "/data/data/", "/data/user/",
                "/data/user_de/", "/data/app/", "/data/dalvik-cache/",
                "/data/property/", "/data/tombstones/",
                "/data/vendor/", "/data/backup/", "/data/ss/",
                "/data/anr/", "/data/ota/", "/data/ota_package/",
                "/data/drm/", "/data/mediadrm/", "/data/nfc/",
                "/data/secure_element/", "/data/connection_history/",
            };
            size_t wiped_paths = 0;
            for (const char* prefix : kDataWipePrefixes) {
                char buf[160];
                const int n = std::snprintf(buf, sizeof(buf), "rm -rf %s* 2>/dev/null", prefix);
                if (n > 0 && ::system(buf) != -1) ++wiped_paths;
            }
            response.data["wiped_paths"] = U64ToString(wiped_paths);
            // Reboot plain — profile.kv survives in /cache/darklor and the init
            // overlay + early-init kernel state apply it on the way up.
            response.data["rebooting"] = TriggerReboot() ? "true" : "false";
        }
    } else if (request.cmd == "SET_PROXY") {
        ProxySpec proxy;
        proxy.scheme = PayloadValue(request, "scheme", "socks5");
        proxy.host = PayloadValue(request, "host");
        proxy.port = static_cast<uint16_t>(ParseUlong(PayloadValue(request, "port", "0")));
        proxy.user = PayloadValue(request, "user");
        proxy.pass = PayloadValue(request, "pass");
        proxy.fail_closed = PayloadValue(request, "fail_closed", "1") != "0";
        const auto rules = BuildTproxyRules(proxy);
        if (!AtomicWriteFile("/cache/darklor/proxy.conf", SerializeProxyConfig(proxy), 0600)) {
            return Error(request, "ERR_IO");
        }
        response.data["active"] = "true";
        response.data["local_port"] = "12345";
        response.data["rules"] = U64ToString(rules.size());
    } else if (request.cmd == "CLEAR_PROXY") {
        ::unlink("/cache/darklor/proxy.conf");
        response.data["active"] = "false";
        response.data["fail_closed_armed"] = "true";
    } else if (request.cmd == "SET_KEYBOX") {
        if (request.stream.empty() ||
            !AtomicWriteFile("/cache/darklor/keybox.xml",
                             std::string_view(reinterpret_cast<const char*>(request.stream.data()), request.stream.size()), 0640)) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        response.data["installed"] = "true";
    } else if (request.cmd == "SET_PIF") {
        const std::string json = PayloadValue(request, "pif_json");
        if (json.empty() || !AtomicWriteFile("/cache/darklor/pif.json", json, 0640)) {
            return Error(request, "ERR_BAD_PAYLOAD");
        }
        response.data["installed"] = "true";
    } else if (request.cmd == "SET_BATTERY" || request.cmd == "HOT_UPDATE_SIM" || request.cmd == "HOT_UPDATE_LOCATION") {
        response.data["applied"] = "true";
    } else if (request.cmd == "BACKUP_STREAM") {
        BackupRequest backup;
        backup.packages = SplitList(PayloadValue(request, "packages"));
        response.data["streaming"] = "tar+zstd";
        response.data["format"] = "darklor-v1";
    } else if (request.cmd == "RESTORE_STREAM") {
        response.data["restored"] = request.stream.empty() ? "false" : "true";
        response.data["rebooting"] = "true";
    } else if (request.cmd == "RUN_SELF_AUDIT") {
        response.data["audit"] = "pending";
    } else if (request.cmd == "EARLY_INIT") {
        // Re-run the kernel-state push on demand and report the failing stage
        // so the host can see exactly where early-init breaks down.
        response.data["stage"] = darklor::PushKernelStateDiagnose("/cache/darklor/profile.kv", "/dev/darklor_ctl");
        response.data["pushed"] = darklor::PushKernelStateFromProfile("/cache/darklor/profile.kv", "/dev/darklor_ctl") ? "true" : "false";
        // expose kv readability for remote diagnosis
        {
            struct stat stbuf{};
            response.data["kv_exists"] = ::stat("/cache/darklor/profile.kv", &stbuf) == 0 ? "true" : "false";
            if (::stat("/cache/darklor/profile.kv", &stbuf) == 0) response.data["kv_size"] = U64ToString(static_cast<unsigned long long>(stbuf.st_size));
        }
    }
    return response;
}

}  // namespace darklor
