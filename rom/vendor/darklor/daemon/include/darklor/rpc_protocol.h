#pragma once

#include <cstdint>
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

std::vector<uint8_t> EncodeRequest(const RpcRequest& request);
std::optional<RpcRequest> DecodeRequest(std::span<const uint8_t> frame);
std::vector<uint8_t> EncodeResponse(const RpcResponse& response);
std::optional<RpcResponse> DecodeResponse(std::span<const uint8_t> frame);

std::string ComputeHmacSha256Hex(std::string_view key_hex, std::string_view message);
bool ConstantTimeHexEquals(std::string_view a, std::string_view b);

class RpcSession {
 public:
    explicit RpcSession(std::string secret_hex, std::string cache_dir = "/cache/darklor");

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
    std::string cache_dir_;
    std::string nonce_hex_;
    bool nonce_used_ = true;
    bool authenticated_ = false;
    std::string last_error_;
};

}  // namespace darklor
