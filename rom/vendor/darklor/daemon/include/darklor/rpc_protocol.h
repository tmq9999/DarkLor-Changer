#pragma once

#include "darklor/early_init.h"
#include "darklor/process_exec.h"

#include <cstdint>
#include <functional>
#include <map>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace darklor {

inline constexpr uint32_t kRpcMaxHeaderBytes = 1024 * 1024;
inline constexpr uint64_t kRpcMaxStreamBytes = 8ULL * 1024 * 1024 * 1024;

struct RpcRequest {
    std::string id;
    std::string cmd;
    std::map<std::string, std::string> payload;
    std::vector<uint8_t> stream;
};

struct RpcResponse {
    std::string id;
    bool ok = false;
    std::string error_code;
    std::map<std::string, std::string> data;
    std::vector<uint8_t> stream;
};

struct RpcSessionOptions {
    std::string cache_dir = "/cache/darklor";
    std::string ctl_device = "/dev/darklor_ctl";
    std::string tproxy_bin = "/system/bin/hev-socks5-tproxy";
    std::string audit_cmd_bin = "/system/bin/cmd";
    std::string pm_bin = "/system/bin/pm";
    std::string am_bin = "/system/bin/am";
    std::string settings_bin = "/system/bin/settings";
    std::string input_bin = "/system/bin/input";
    std::string push_download_dir = "/sdcard/Download";
    std::string scrcpy_args_path = "/cache/darklor/darklor_scrcpy.args";
    uint16_t tproxy_local_port = 12345;
    int cmd_timeout_ms = 5000;
    int audit_timeout_ms = 20000;
    int install_timeout_ms = 120000;
    ProcessRunner process_runner{};
    std::function<KernelPushResult(const std::string& kv_path, const std::string& ctl_path)> kernel_pusher{};
    std::function<bool()> reboot_trigger{};
    std::function<bool(const std::string& target)> reboot_target_trigger{};
    std::function<bool(const std::string& mode)> usb_mode_applier{};
    std::function<bool(const std::string& action)> scrcpy_trigger{};
    std::string packages_list_path = "/data/system/packages.list";
    std::function<bool(const std::string& ctl_path,
                       bool enable,
                       bool clear,
                       const std::vector<uint32_t>& uids,
                       bool* out_unsupported)> trace_cfg_setter{};
    std::function<bool(const std::string& ctl_path,
                       bool consume,
                       uint32_t max_bytes,
                       std::vector<uint8_t>* out_data,
                       uint32_t* out_dropped,
                       bool* out_unsupported)> trace_reader{};
};

std::vector<uint8_t> EncodeRequest(const RpcRequest& request);
std::optional<RpcRequest> DecodeRequest(std::span<const uint8_t> frame);
std::vector<uint8_t> EncodeResponse(const RpcResponse& response);
std::optional<RpcResponse> DecodeResponse(std::span<const uint8_t> frame);

std::string ComputeHmacSha256Hex(std::string_view key_hex, std::string_view message);
bool ConstantTimeHexEquals(std::string_view a, std::string_view b);

bool KeyboxXmlHasStrongBoxCert(std::string_view xml);
bool SyncKeyboxMeta(const std::string& cache_dir);

class RpcSession {
 public:
    explicit RpcSession(std::string secret_hex, std::string cache_dir = "/cache/darklor");
    RpcSession(std::string secret_hex, RpcSessionOptions options);

    bool VerifyPeerUid(uint32_t uid);
    std::string IssueChallenge();
    bool VerifyChallenge(std::string_view hmac_hex);
    RpcResponse Dispatch(const RpcRequest& request);

    bool authenticated() const { return authenticated_; }
    const std::string& LastError() const { return last_error_; }

 private:
    RpcResponse Error(const RpcRequest& request, std::string error_code) const;
    std::string CachePath(std::string_view leaf) const;

    std::string secret_hex_;
    RpcSessionOptions options_;
    std::string nonce_hex_;
    bool nonce_used_ = true;
    bool authenticated_ = false;
    std::string last_error_;
};

}  // namespace darklor
