#include "darklor/rpc_protocol.h"

#include <cstdlib>
#include <iostream>
#include <string>
#include <vector>

namespace {

int g_failures = 0;

void Check(bool condition, const char* name) {
    if (!condition) {
        ++g_failures;
        std::cerr << "FAIL: " << name << '\n';
    }
}

void TestFrameEncodeDecodeRoundTrip() {
    darklor::RpcRequest request;
    request.id = "req-1";
    request.cmd = "BACKUP_STREAM";
    request.payload["include_profile"] = "true";
    request.stream = {'b', 'i', 'n', '\0', 'x'};

    const auto encoded = darklor::EncodeRequest(request);
    const auto decoded = darklor::DecodeRequest(encoded);
    Check(decoded.has_value(), "request frame decodes");
    Check(decoded && decoded->id == request.id && decoded->cmd == request.cmd, "request fields round trip");
    Check(decoded && decoded->payload.at("include_profile") == "true", "request payload round trip");
    Check(decoded && decoded->stream == request.stream, "binary stream round trip");

    const std::vector<uint8_t> oversized(1024 * 1024 + 4, 'x');
    Check(!darklor::DecodeRequest(oversized).has_value(), "oversized frame rejected");
}

void TestAuthRejectsWrongHmacAndReplayedNonce() {
    const std::string secret(64, 'a');
    darklor::RpcSession session(secret);
    const std::string nonce = session.IssueChallenge();
    Check(nonce.size() == 64, "nonce is 32-byte hex");
    const std::string valid = darklor::ComputeHmacSha256Hex(secret, nonce);
    Check(darklor::ConstantTimeHexEquals(valid, valid), "constant-time equality accepts identical HMAC");
    Check(session.VerifyChallenge(valid), "valid HMAC accepted once");
    Check(!session.VerifyChallenge(valid), "replayed nonce rejected");
    Check(session.LastError() == "ERR_AUTH_REPLAY", "replay reports ERR_AUTH_REPLAY");

    darklor::RpcSession second(secret);
    const std::string nonce2 = second.IssueChallenge();
    Check(!second.VerifyChallenge(darklor::ComputeHmacSha256Hex(std::string(64, 'b'), nonce2)),
          "wrong HMAC rejected");
    Check(second.LastError() == "ERR_AUTH_FAILED", "wrong HMAC reports ERR_AUTH_FAILED");
}

void TestPeerCredRejectsAppUid() {
    darklor::RpcSession session(std::string(64, 'a'));
    Check(!session.VerifyPeerUid(10123), "app UID rejected");
    Check(session.VerifyPeerUid(2000), "AID_SHELL accepted");
    Check(session.VerifyPeerUid(0), "AID_ROOT accepted");
}

void TestUnauthenticatedCommandBlocked() {
    darklor::RpcSession session(std::string(64, 'a'));
    darklor::RpcRequest status;
    status.id = "1";
    status.cmd = "STATUS";
    const auto status_response = session.Dispatch(status);
    Check(!status_response.ok && status_response.error_code == "ERR_UNAUTHORIZED", "STATUS blocked before auth");

    darklor::RpcRequest set_profile;
    set_profile.id = "2";
    set_profile.cmd = "SET_PROFILE";
    const auto profile_response = session.Dispatch(set_profile);
    Check(!profile_response.ok && profile_response.error_code == "ERR_UNAUTHORIZED", "SET_PROFILE blocked before auth");
}

}  // namespace

int main() {
    TestFrameEncodeDecodeRoundTrip();
    TestAuthRejectsWrongHmacAndReplayedNonce();
    TestPeerCredRejectsAppUid();
    TestUnauthenticatedCommandBlocked();
    if (g_failures == 0) {
        std::cout << "test_rpc_auth: all tests passed\n";
        return EXIT_SUCCESS;
    }
    return EXIT_FAILURE;
}
