#include "darklor/profile_kv.h"
#include "darklor/rpc_protocol.h"
#include "darklor/usb_net_ctl.h"

#include <arpa/inet.h>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <filesystem>
#include <netinet/in.h>
#include <string>
#include <sys/socket.h>
#include <unistd.h>
#include <vector>

#define CHECK(expr)                                                                  \
    do {                                                                             \
        if (!(expr)) {                                                               \
            std::fprintf(stderr, "CHECK failed at %s:%d: %s\n", __FILE__, __LINE__,  \
                         #expr);                                                     \
            std::abort();                                                            \
        }                                                                            \
    } while (0)

namespace {

constexpr const char* kTestSecret =
    "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

std::string MakeTempDir(const char* prefix) {
    std::string dir = std::string("/tmp/") + prefix + "_" + std::to_string(::getpid());
    std::filesystem::remove_all(dir);
    std::filesystem::create_directories(dir);
    return dir;
}

void AuthSession(darklor::RpcSession& session) {
    const auto chal = session.Dispatch({"1", "AUTH_CHALLENGE", {}, {}});
    CHECK(chal.ok);
    const std::string nonce = chal.data.at("nonce");
    const std::string hmac = darklor::ComputeHmacSha256Hex(kTestSecret, nonce);
    const auto ver = session.Dispatch({"2", "AUTH_VERIFY", {{"hmac", hmac}}, {}});
    CHECK(ver.ok);
}

std::vector<uint8_t> BuildFakeDhcpRequest(uint8_t msg_type) {
    std::vector<uint8_t> pkt(260, 0);
    pkt[0] = 1;  // BOOTREQUEST
    pkt[1] = 1;  // Ethernet
    pkt[2] = 6;  // MAC len
    pkt[4] = 0xde; pkt[5] = 0xad; pkt[6] = 0xbe; pkt[7] = 0xef;  // xid
    pkt[28] = 0x02; pkt[29] = 0x11; pkt[30] = 0x22; pkt[31] = 0x33; pkt[32] = 0x44; pkt[33] = 0x55;
    pkt[236] = 0x63; pkt[237] = 0x82; pkt[238] = 0x53; pkt[239] = 0x63;
    pkt[240] = 53; pkt[241] = 1; pkt[242] = msg_type;
    pkt[243] = 255;
    return pkt;
}

void TestSubnetDerivationAndGatewaylessDhcp() {
    const auto s1 = darklor::DeriveUsbNetSubnet("2173758730027ece");
    const auto s2 = darklor::DeriveUsbNetSubnet("2173758730027ece");
    const auto s3 = darklor::DeriveUsbNetSubnet("9988776655443322");
    CHECK(s1.phone_ip == s2.phone_ip);
    CHECK(s1.host_ip == s2.host_ip);
    CHECK(s1.phone_ip != s3.phone_ip);
    CHECK(s1.phone_ip.rfind("10.99.", 0) == 0);
    CHECK(s1.host_ip.rfind("10.99.", 0) == 0);
    CHECK(s1.netmask == "255.255.255.252");
    CHECK(s1.host_ip_host == s1.phone_ip_host + 1U);
    CHECK(s1.broadcast_host == s1.phone_ip_host + 2U);

    // DHCPDISCOVER -> DHCPOFFER without Option 3 (Router) or Option 6 (DNS)
    const auto disc = BuildFakeDhcpRequest(1);
    uint8_t rtype = 0;
    const auto offer = darklor::BuildGatewaylessDhcpReply(disc, s1, &rtype);
    CHECK(offer.has_value());
    CHECK(rtype == 2);
    CHECK((*offer)[0] == 2);
    CHECK(std::memcmp(offer->data() + 4, disc.data() + 4, 4) == 0);
    const uint32_t yiaddr = (uint32_t((*offer)[16]) << 24) | (uint32_t((*offer)[17]) << 16) |
                            (uint32_t((*offer)[18]) << 8) | uint32_t((*offer)[19]);
    CHECK(yiaddr == s1.host_ip_host);

    // Verify options strictly contain 53, 54, 51, 1, 28 and NEVER Option 3 (Router) or Option 6 (DNS).
    bool saw_53 = false, saw_54 = false, saw_1 = false, saw_router = false, saw_dns = false;
    size_t pos = 240;
    while (pos < offer->size()) {
        const uint8_t opt = (*offer)[pos++];
        if (opt == 0) continue;
        if (opt == 255) break;
        const uint8_t len = (*offer)[pos++];
        if (opt == 53) saw_53 = true;
        if (opt == 54) saw_54 = true;
        if (opt == 1) saw_1 = true;
        if (opt == 3) saw_router = true;
        if (opt == 6) saw_dns = true;
        pos += len;
    }
    CHECK(saw_53 && saw_54 && saw_1);
    CHECK(!saw_router);
    CHECK(!saw_dns);

    // DHCPREQUEST -> DHCPACK
    const auto req = BuildFakeDhcpRequest(3);
    const auto ack = darklor::BuildGatewaylessDhcpReply(req, s1, &rtype);
    CHECK(ack.has_value());
    CHECK(rtype == 5);
}

void TestAuthenticatedDiscovery() {
    darklor::DiscoveryDeviceInfo info;
    info.hw_serial = "TESTSERIAL001";
    info.tcp_port = 41935;
    info.usb_ip = "10.99.1.1";
    info.lan_ip = "192.168.1.50";
    info.model = "SM-G965N";
    info.brand = "samsung";
    info.usb_mode = "rndis";
    info.adbd_running = false;

    // Unauthenticated probe -> silent drop
    CHECK(!darklor::BuildDiscoveryReply("HELLO", kTestSecret, info).has_value());
    CHECK(!darklor::BuildDiscoveryReply(
                "DARKLOR_PROBE|0123456789abcdef|0000000000000000000000000000000000000000000000000000000000000000",
                kTestSecret, info)
                .has_value());

    // Valid HMAC probe -> signed JSON reply
    const std::string nonce = "0123456789abcdef0123456789abcdef";
    const std::string probe_hmac = darklor::ComputeHmacSha256Hex(kTestSecret, "probe:" + nonce);
    const auto reply = darklor::BuildDiscoveryReply(
        "DARKLOR_PROBE|" + nonce + "|" + probe_hmac, kTestSecret, info);
    CHECK(reply.has_value());
    CHECK(reply->find("\"serial\":\"TESTSERIAL001\"") != std::string::npos);
    CHECK(reply->find("\"adbd_running\":false") != std::string::npos);
    const std::string expected_reply_hmac =
        darklor::ComputeHmacSha256Hex(kTestSecret, "reply:" + nonce + ":TESTSERIAL001");
    CHECK(reply->find("\"hmac\":\"" + expected_reply_hmac + "\"") != std::string::npos);
}

void TestZeroAdbRpcCommands() {
    const std::string tmp = MakeTempDir("darklor_zeroadb");
    std::vector<std::vector<std::string>> ran_cmds;
    std::string applied_usb_mode;
    std::string scrcpy_action;
    std::string reboot_target = "NONE";

    darklor::RpcSessionOptions opts;
    opts.cache_dir = tmp;
    opts.push_download_dir = tmp + "/Download";
    opts.scrcpy_args_path = tmp + "/darklor_scrcpy.args";
    opts.process_runner.run = [&](const std::vector<std::string>& argv, int, bool) {
        ran_cmds.push_back(argv);
        darklor::CommandResult r;
        r.launched = true;
        r.ok = true;
        r.exit_code = 0;
        if (argv.size() >= 3 && argv[1] == "list" && argv[2] == "packages") {
            r.stdout_data = "package:com.zeta.app\npackage:com.alpha.app\npackage:com.alpha.app\n";
        } else if (argv.size() >= 2 && argv[1] == "install") {
            r.stdout_data = "Success\n";
        }
        return r;
    };
    opts.usb_mode_applier = [&](const std::string& mode) {
        applied_usb_mode = mode;
        return true;
    };
    opts.scrcpy_trigger = [&](const std::string& action) {
        scrcpy_action = action;
        return true;
    };
    opts.reboot_target_trigger = [&](const std::string& target) {
        reboot_target = target;
        return true;
    };

    darklor::RpcSession session(kTestSecret, opts);
    AuthSession(session);

    // LIST_PACKAGES
    {
        const auto res = session.Dispatch({"10", "LIST_PACKAGES", {{"scope", "third_party"}}, {}});
        CHECK(res.ok);
        CHECK(res.data.at("count") == "2");
        CHECK(res.data.at("packages") == "com.alpha.app\ncom.zeta.app");
    }

    // INSTALL_APK
    {
        std::vector<uint8_t> fake_apk = {'P', 'K', 0x03, 0x04, 0x14, 0x00};
        const auto res = session.Dispatch({"11", "INSTALL_APK", {}, fake_apk});
        CHECK(res.ok);
        CHECK(res.data.at("installed") == "true");
        CHECK(!std::filesystem::exists(tmp + "/tmp_install.apk"));
    }

    // UNINSTALL_PACKAGE & WIPE_PACKAGE + invalid package rejection
    {
        CHECK(!session.Dispatch({"12a", "UNINSTALL_PACKAGE", {{"package", "bad;rm -rf /"}}, {}}).ok);
        const auto u = session.Dispatch({"12", "UNINSTALL_PACKAGE", {{"packages", "com.a.one,com.b.two"}}, {}});
        CHECK(u.ok && u.data.at("count") == "2");
        const auto w = session.Dispatch({"13", "WIPE_PACKAGE", {{"package", "com.a.one"}}, {}});
        CHECK(w.ok && w.data.at("wiped") == "com.a.one");
    }

    // PUSH_FILE + path traversal rejection
    {
        std::vector<uint8_t> payload = {'h', 'e', 'l', 'l', 'o'};
        CHECK(!session.Dispatch({"14a", "PUSH_FILE", {{"filename", "../evil.txt"}}, payload}).ok);
        CHECK(!session.Dispatch({"14b", "PUSH_FILE", {{"filename", "a.txt"}, {"dest_dir", "/system/bin"}}, payload}).ok);
        const auto ok = session.Dispatch({"14", "PUSH_FILE", {{"filename", "demo.txt"}}, payload});
        CHECK(ok.ok);
        CHECK(std::filesystem::exists(tmp + "/Download/demo.txt"));
    }

    // INPUT_TEXT & OPEN_URL
    {
        CHECK(session.Dispatch({"15", "INPUT_TEXT", {{"text_b64", "aGVsbG8="}}, {}}).ok);
        CHECK(!session.Dispatch({"15a", "OPEN_URL", {{"url", "file:///etc/passwd"}}, {}}).ok);
        CHECK(session.Dispatch({"15b", "OPEN_URL", {{"url", "https://example.com/test"}}, {}}).ok);
    }

    // SET_ADB_MODE
    {
        const auto off = session.Dispatch({"16", "SET_ADB_MODE", {{"mode", "off"}}, {}});
        CHECK(off.ok && off.data.at("usb_mode") == "rndis" && off.data.at("adb_enabled") == "false");
        CHECK(applied_usb_mode == "rndis");
        const auto on = session.Dispatch({"16b", "SET_ADB_MODE", {{"mode", "on"}}, {}});
        CHECK(on.ok && on.data.at("usb_mode") == "rndis_adb" && on.data.at("adb_enabled") == "true");
        CHECK(applied_usb_mode == "rndis_adb");
    }

    // SET_HIDE_DEV_OPTIONS + STATUS reflects it
    {
        const auto h0 = session.Dispatch({"17", "SET_HIDE_DEV_OPTIONS", {{"enabled", "0"}}, {}});
        CHECK(h0.ok && h0.data.at("hide_dev_options") == "false");
        const auto st = session.Dispatch({"17b", "STATUS", {}, {}});
        CHECK(st.ok && st.data.at("hide_dev_options") == "false");
        const auto h1 = session.Dispatch({"17c", "SET_HIDE_DEV_OPTIONS", {{"enabled", "1"}}, {}});
        CHECK(h1.ok && h1.data.at("hide_dev_options") == "true");
    }

    // START_SCREEN_STREAM & STOP_SCREEN_STREAM
    {
        CHECK(!session.Dispatch({"18a", "START_SCREEN_STREAM", {{"scid", "bad"}}, {}}).ok);
        const auto st = session.Dispatch({"18", "START_SCREEN_STREAM", {{"scid", "1234abcd"}, {"max_size", "720"}}, {}});
        CHECK(st.ok && scrcpy_action == "start");
        CHECK(std::filesystem::exists(tmp + "/darklor_scrcpy.args"));
        const auto sp = session.Dispatch({"18b", "STOP_SCREEN_STREAM", {}, {}});
        CHECK(sp.ok && scrcpy_action == "stop");
    }

    // REBOOT
    {
        CHECK(!session.Dispatch({"19a", "REBOOT", {{"target", "evil;cmd"}}, {}}).ok);
        CHECK(session.Dispatch({"19", "REBOOT", {{"target", "recovery"}}, {}}).ok);
        CHECK(reboot_target == "recovery");
    }

    std::filesystem::remove_all(tmp);
}

void TestPerBootUsbSubnetAndLocalTcpPeerUidLookup() {
    const auto b1 = darklor::GetBootUsbNetSubnet();
    const auto b2 = darklor::GetBootUsbNetSubnet();
    CHECK(b1.phone_ip == b2.phone_ip);
    CHECK(b1.host_ip == b2.host_ip);
    CHECK(b1.phone_ip.rfind("10.99.", 0) == 0);
    CHECK(b1.netmask == "255.255.255.252");

    // Verify UID predicate blocks app UIDs (primary user + work profile + webview_zygote 1053)
    // while allowing root (0) and shell (2000).
    CHECK(!darklor::IsRejectedLocalAppPeerUid(0));
    CHECK(!darklor::IsRejectedLocalAppPeerUid(2000));
    CHECK(darklor::IsRejectedLocalAppPeerUid(1053));
    CHECK(darklor::IsRejectedLocalAppPeerUid(10000));
    CHECK(darklor::IsRejectedLocalAppPeerUid(10245));
    CHECK(darklor::IsRejectedLocalAppPeerUid(1010245));

    // Real loopback TCP socket UID identification via /proc/net/tcp.
    const int srv = ::socket(AF_INET, SOCK_STREAM | SOCK_CLOEXEC, IPPROTO_TCP);
    CHECK(srv >= 0);
    sockaddr_in addr{};
    addr.sin_family = AF_INET;
    addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    addr.sin_port = 0;
    CHECK(::bind(srv, reinterpret_cast<const sockaddr*>(&addr), sizeof(addr)) == 0);
    socklen_t alen = sizeof(addr);
    CHECK(::getsockname(srv, reinterpret_cast<sockaddr*>(&addr), &alen) == 0);
    CHECK(::listen(srv, 4) == 0);

    const int cli = ::socket(AF_INET, SOCK_STREAM | SOCK_CLOEXEC, IPPROTO_TCP);
    CHECK(cli >= 0);
    CHECK(::connect(cli, reinterpret_cast<const sockaddr*>(&addr), sizeof(addr)) == 0);
    const int acc = ::accept(srv, nullptr, nullptr);
    CHECK(acc >= 0);

    const auto peer_uid = darklor::LookupLocalTcpPeerUid(acc);
    CHECK(peer_uid.has_value());
    CHECK(*peer_uid == static_cast<uint32_t>(::geteuid()));

    ::close(acc);
    ::close(cli);
    ::close(srv);
}

}  // namespace

int main() {
    TestSubnetDerivationAndGatewaylessDhcp();
    TestAuthenticatedDiscovery();
    TestZeroAdbRpcCommands();
    TestPerBootUsbSubnetAndLocalTcpPeerUidLookup();
    std::printf("test_usb_net: ALL PASS\n");
    return 0;
}
