#include "darklor/backup_stream.h"
#include "darklor/darklor_num.h"
#include "darklor/early_init.h"
#include "darklor/process_exec.h"
#include "darklor/profile_kv.h"
#include "darklor/rpc_protocol.h"
#include "darklor/tproxy_manager.h"
#include "darklor/wipe_engine.h"

#include <algorithm>
#include <cerrno>
#include <cstdlib>
#include <cstring>
#include <fcntl.h>
#include <iostream>
#include <map>
#include <set>
#include <stdexcept>
#include <string>
#include <sys/stat.h>
#include <unistd.h>
#include <vector>

namespace {

int g_failures = 0;

void Check(bool condition, const char* name) {
    if (!condition) {
        ++g_failures;
        std::cerr << "FAIL: " << name << '\n';
    }
}

std::string MakeSandboxDir(const char* tag) {
    const std::string dir = std::string("/tmp/darklor_ops_") + tag + "_" +
                            darklor::U64ToString(static_cast<unsigned long long>(::getpid()));
    darklor::RemoveTreeContentsOnly(dir);
    ::rmdir(dir.c_str());
    ::mkdir(dir.c_str(), 0755);
    return dir;
}

void CleanupSandboxDir(const std::string& dir) {
    darklor::RemoveTreeContentsOnly(dir);
    ::rmdir(dir.c_str());
}

std::string ReadTextFile(const std::string& path) {
    const int fd = ::open(path.c_str(), O_RDONLY | O_CLOEXEC);
    if (fd < 0) return {};
    std::string out;
    char buf[4096];
    for (;;) {
        const ssize_t n = ::read(fd, buf, sizeof(buf));
        if (n < 0) {
            if (errno == EINTR) continue;
            break;
        }
        if (n == 0) break;
        out.append(buf, static_cast<size_t>(n));
    }
    ::close(fd);
    return out;
}

bool PathExists(const std::string& path) {
    struct stat st{};
    return ::lstat(path.c_str(), &st) == 0;
}

mode_t FileMode(const std::string& path) {
    struct stat st{};
    if (::lstat(path.c_str(), &st) != 0) return 0;
    return st.st_mode & 0777;
}

void Authenticate(darklor::RpcSession& session, const std::string& secret) {
    const std::string nonce = session.IssueChallenge();
    const std::string hmac = darklor::ComputeHmacSha256Hex(secret, nonce);
    Check(session.VerifyChallenge(hmac), "mock session authenticates");
}

struct MockRuntime {
    std::vector<std::vector<std::string>> ran_argvs;
    std::vector<bool> ran_capture_flags;
    std::vector<std::vector<std::string>> spawned_argvs;
    std::vector<pid_t> stopped_pids;
    std::set<pid_t> alive_pids;
    pid_t next_pid = 41000;
    std::string fail_on_substring;
    bool fail_spawn = false;
    bool kill_on_alive_check = false;
    darklor::CommandResult audit_result;

    darklor::ProcessRunner Runner() {
        darklor::ProcessRunner r;
        r.run = [this](const std::vector<std::string>& argv, int /*timeout_ms*/, bool capture_stdout) {
            ran_argvs.push_back(argv);
            ran_capture_flags.push_back(capture_stdout);
            if (!argv.empty() && argv[0].find("cmd") != std::string::npos && capture_stdout) {
                return audit_result;
            }
            std::string joined;
            for (const auto& a : argv) {
                if (!joined.empty()) joined.push_back(' ');
                joined += a;
            }
            darklor::CommandResult res;
            res.launched = true;
            if (!fail_on_substring.empty() && joined.find(fail_on_substring) != std::string::npos) {
                res.ok = false;
                res.exit_code = 1;
                return res;
            }
            res.ok = true;
            res.exit_code = 0;
            return res;
        };
        r.spawn = [this](const std::vector<std::string>& argv) -> pid_t {
            spawned_argvs.push_back(argv);
            if (fail_spawn) return -1;
            const pid_t pid = next_pid++;
            alive_pids.insert(pid);
            return pid;
        };
        r.stop = [this](pid_t pid, int /*timeout_ms*/) -> bool {
            stopped_pids.push_back(pid);
            alive_pids.erase(pid);
            return true;
        };
        r.is_alive = [this](pid_t pid) -> bool {
            if (kill_on_alive_check) {
                alive_pids.erase(pid);
                return false;
            }
            return alive_pids.count(pid) > 0;
        };
        return r;
    }

    int FindCallIndex(const std::string& needle) const {
        for (size_t i = 0; i < ran_argvs.size(); ++i) {
            std::string joined;
            for (const auto& a : ran_argvs[i]) {
                if (!joined.empty()) joined.push_back(' ');
                joined += a;
            }
            if (joined.find(needle) != std::string::npos) {
                return static_cast<int>(i);
            }
        }
        return -1;
    }
};

void TestRpcMultiKeyPayloadAndResponseRoundTrip() {
    darklor::RpcRequest req;
    req.id = "m1";
    req.cmd = "HOT_UPDATE_SIM";
    req.payload["imei"] = "353912109876543";
    req.payload["imsi"] = "310260123456789";
    req.payload["carrier"] = "T-Mobile \"US\"";
    req.payload["country_iso"] = "us";

    const auto encoded_req = darklor::EncodeRequest(req);
    const auto decoded_req = darklor::DecodeRequest(encoded_req);
    Check(decoded_req.has_value(), "multi-key request decodes");
    Check(decoded_req && decoded_req->payload.size() == 4, "all 4 payload keys preserved");
    Check(decoded_req && decoded_req->payload.at("imei") == "353912109876543", "imei round-trips");
    Check(decoded_req && decoded_req->payload.at("imsi") == "310260123456789", "imsi round-trips");
    Check(decoded_req && decoded_req->payload.at("carrier") == "T-Mobile \"US\"", "escaped quotes round-trip");
    Check(decoded_req && decoded_req->payload.at("country_iso") == "us", "country_iso round-trips");

    darklor::RpcResponse resp;
    resp.id = "m1";
    resp.ok = true;
    resp.data["status"] = "ok";
    resp.data["audit"] = "{\"schema_version\":1,\"profile_id\":\"p-1\"}";
    const auto encoded_resp = darklor::EncodeResponse(resp);
    const auto decoded_resp = darklor::DecodeResponse(encoded_resp);
    Check(decoded_resp.has_value(), "multi-key response decodes");
    Check(decoded_resp && decoded_resp->ok, "response ok=true");
    Check(decoded_resp && decoded_resp->data.size() == 2, "response data map has 2 keys");
    Check(decoded_resp && decoded_resp->data.at("audit") == resp.data["audit"], "nested JSON string round-trips");
}

void TestProxyYamlGenerationAndValidation() {
    darklor::ProxySpec spec;
    spec.scheme = "socks5";
    spec.host = "203.0.113.42";
    spec.port = 1080;
    spec.user = "alice_01";
    spec.pass = "s3cr3t-Pass.9";
    spec.fail_closed = true;

    Check(darklor::ValidateProxySpec(spec), "valid SOCKS5 proxy accepted");
    const std::string yaml = darklor::GenerateHevSocks5Yaml(spec, 12345);
    Check(yaml.find("type: socks5\n") != std::string::npos, "YAML includes tunnel type");
    Check(yaml.find("port: 1080\n") != std::string::npos, "YAML includes upstream port");
    Check(yaml.find("address: '203.0.113.42'\n") != std::string::npos, "YAML quotes host safely");
    Check(yaml.find("username: 'alice_01'\n") != std::string::npos, "YAML includes username");
    Check(yaml.find("password: 's3cr3t-Pass.9'\n") != std::string::npos, "YAML includes password");
    Check(yaml.find("port: 12345\n") != std::string::npos, "YAML includes local TPROXY port");
    Check(yaml.find("fail-closed: true\n") != std::string::npos, "YAML includes fail-closed flag");

    darklor::ProxySpec no_auth = spec;
    no_auth.user.clear();
    no_auth.pass.clear();
    const std::string no_auth_yaml = darklor::GenerateHevSocks5Yaml(no_auth, 12345);
    Check(no_auth_yaml.find("username:") == std::string::npos, "empty user omitted from YAML");
    Check(no_auth_yaml.find("password:") == std::string::npos, "empty pass omitted from YAML");

    auto check_rejected = [](darklor::ProxySpec bad, const char* msg) {
        Check(!darklor::ValidateProxySpec(bad), msg);
        bool threw = false;
        try {
            (void)darklor::GenerateHevSocks5Yaml(bad, 12345);
        } catch (const std::invalid_argument&) {
            threw = true;
        }
        Check(threw, msg);
    };

    { auto b = spec; b.scheme = "ftp"; check_rejected(b, "invalid proxy scheme rejected"); }
    { auto b = spec; b.port = 0; check_rejected(b, "port 0 rejected"); }
    { auto b = spec; b.host = ""; check_rejected(b, "empty host rejected"); }
    { auto b = spec; b.host = "-flag"; check_rejected(b, "leading dash host rejected"); }
    { auto b = spec; b.host = "1.2.3.4;rm -rf /"; check_rejected(b, "semicolon in host rejected"); }
    { auto b = spec; b.host = "1.2.3.4\nfail_closed=0"; check_rejected(b, "newline in host rejected"); }
    { auto b = spec; b.user = "bob' #comment"; check_rejected(b, "quote/hash in user rejected"); }
    { auto b = spec; b.pass = "p$(id)"; check_rejected(b, "command substitution in pass rejected"); }
    { auto b = spec; b.pass = std::string("a\0b", 3); check_rejected(b, "embedded NUL in pass rejected"); }
    { auto b = spec; b.user = "u`id`"; check_rejected(b, "backtick in user rejected"); }
}

void TestSetProxyAndClearProxyLifecycleAndRollback() {
    const std::string dir = MakeSandboxDir("proxy");
    const std::string secret(64, 'a');
    MockRuntime mock;

    darklor::RpcSessionOptions opts;
    opts.cache_dir = dir;
    opts.process_runner = mock.Runner();
    darklor::RpcSession session(secret, opts);
    Authenticate(session, secret);

    // 1. Valid SET_PROXY writes proxy.conf + YAML, spawns hev-socks5-tproxy, applies rules, disarms fail-closed.
    darklor::RpcRequest set_req;
    set_req.id = "p1";
    set_req.cmd = "SET_PROXY";
    set_req.payload = {
        {"scheme", "socks5"},
        {"host", "198.51.100.7"},
        {"port", "1080"},
        {"user", "usr1"},
        {"pass", "pwd1"},
        {"fail_closed", "1"},
    };
    const auto r1 = session.Dispatch(set_req);
    Check(r1.ok, "SET_PROXY succeeds");
    Check(r1.data.at("active") == "true", "SET_PROXY active=true");
    Check(r1.data.at("local_port") == "12345", "SET_PROXY local_port=12345");
    Check(r1.data.at("pid") == "41000", "SET_PROXY reports spawned PID");
    Check(r1.data.at("fail_closed_armed") == "false", "SET_PROXY disarms fail-closed after TPROXY live");
    Check(FileMode(dir + "/proxy.conf") == 0600, "proxy.conf written 0600");
    Check(FileMode(dir + "/hev-socks5-tproxy.yml") == 0600, "hev-socks5-tproxy.yml written 0600");
    Check(FileMode(dir + "/hev-socks5-tproxy.pid") == 0600, "hev-socks5-tproxy.pid written 0600");
    Check(ReadTextFile(dir + "/hev-socks5-tproxy.yml").find("address: '198.51.100.7'") != std::string::npos,
          "generated YAML persisted to cache dir");
    Check(mock.spawned_argvs.size() == 1, "hev-socks5-tproxy spawned once");
    Check(mock.spawned_argvs[0] == std::vector<std::string>({"/system/bin/hev-socks5-tproxy",
                                                             "--config", dir + "/proxy.conf",
                                                             "--port", "12345"}),
          "exact hev-socks5-tproxy argv passed without shell");

    const int nat_idx = mock.FindCallIndex("-t nat -A oem_darklor_nat -p tcp -j REDIRECT --to-ports 12345");
    const int nat_out_idx = mock.FindCallIndex("-t nat -I OUTPUT 1 -m owner --uid-owner 10000-99999 -j oem_darklor_nat");
    const int udp_idx = mock.FindCallIndex("-I OUTPUT 1 -p udp -m owner --uid-owner 10000-99999 -j oem_darklor_udp");
    const int v6_idx = mock.FindCallIndex("/system/bin/ip6tables-wrapper-1.0 -w -A oem_darklor_v6 -j DROP");
    const int disarm_idx = mock.FindCallIndex("/system/bin/iptables-wrapper-1.0 -w -X oem_darklor_fc");
    Check(nat_idx >= 0 && nat_out_idx > nat_idx && udp_idx > nat_out_idx && v6_idx > udp_idx && disarm_idx > v6_idx,
          "NAT/UDP/IPv6 chains applied via netutils-wrapper in order before disarming fail-closed");

    // STATUS reflects live proxy_active=true, and ParseProxyConfig round-trips proxy.conf.
    const auto parsed_conf = darklor::ParseProxyConfig(ReadTextFile(dir + "/proxy.conf"));
    Check(parsed_conf.has_value() && parsed_conf->host == "198.51.100.7" && parsed_conf->port == 1080 &&
              parsed_conf->user == "usr1" && parsed_conf->pass == "pwd1" && parsed_conf->fail_closed,
          "ParseProxyConfig round-trips persisted proxy.conf for boot restore");
    darklor::RpcRequest st_req{"s1", "STATUS", {}, {}};
    const auto st1 = session.Dispatch(st_req);
    Check(st1.ok && st1.data.at("proxy_active") == "true", "STATUS reports proxy_active=true");

    // 2. Replacing proxy stops previous PID before spawning next PID.
    set_req.id = "p2";
    set_req.payload["host"] = "198.51.100.8";
    const auto r2 = session.Dispatch(set_req);
    Check(r2.ok && r2.data.at("pid") == "41001", "second SET_PROXY spawns replacement PID");
    Check(std::find(mock.stopped_pids.begin(), mock.stopped_pids.end(), 41000) != mock.stopped_pids.end(),
          "replacement SET_PROXY stops prior PID");

    // 3. Error rollback when iptables rule fails: kills newly spawned PID, tears down TPROXY, keeps fail-closed armed.
    mock.ran_argvs.clear();
    mock.stopped_pids.clear();
    mock.fail_on_substring = "oem_darklor_v6 -j DROP";
    set_req.id = "p3";
    set_req.payload["host"] = "198.51.100.9";
    const auto r3 = session.Dispatch(set_req);
    Check(!r3.ok && r3.error_code == "ERR_PROXY_FAILED", "iptables/ip failure returns ERR_PROXY_FAILED");
    Check(r3.data.at("active") == "false", "failed SET_PROXY reports active=false");
    Check(r3.data.at("fail_closed_armed") == "true", "failed SET_PROXY keeps fail_closed armed");
    Check(std::find(mock.stopped_pids.begin(), mock.stopped_pids.end(), 41002) != mock.stopped_pids.end(),
          "rollback stops newly spawned PID");
    Check(mock.FindCallIndex("-t nat -X oem_darklor_nat") >= 0, "rollback tears down oem_darklor_nat");
    Check(!PathExists(dir + "/hev-socks5-tproxy.pid"), "rollback removes pidfile");
    Check(!PathExists(dir + "/hev-socks5-tproxy.yml"), "rollback removes yaml");
    Check(!PathExists(dir + "/proxy.conf"), "rollback removes proxy.conf");
    mock.fail_on_substring.clear();

    // 4. Error rollback when hev-socks5-tproxy exits early during setup.
    mock.kill_on_alive_check = true;
    mock.ran_argvs.clear();
    set_req.id = "p3b";
    const auto r3b = session.Dispatch(set_req);
    Check(!r3b.ok && r3b.error_code == "ERR_PROXY_FAILED" && r3b.data.at("failed_step") == "tproxy_exited",
          "early tproxy exit triggers rollback");
    Check(mock.FindCallIndex("/system/bin/iptables-wrapper-1.0 -w -X oem_darklor_fc") < 0,
          "fail-closed never disarmed when tproxy exits early");
    mock.kill_on_alive_check = false;

    // 5. Re-apply then CLEAR_PROXY (default fail_closed=0): disarms fail-closed, tears down TPROXY, stops PID, unlinks proxy.conf.
    set_req.id = "p4";
    const auto r4 = session.Dispatch(set_req);
    Check(r4.ok, "re-apply proxy before clear");
    const pid_t active_pid = static_cast<pid_t>(darklor::ParseUlong(r4.data.at("pid"), 0));
    mock.ran_argvs.clear();
    mock.stopped_pids.clear();

    darklor::RpcRequest clear_req{"c1", "CLEAR_PROXY", {}, {}};
    const auto rc1 = session.Dispatch(clear_req);
    Check(rc1.ok, "CLEAR_PROXY default succeeds");
    Check(rc1.data.at("active") == "false", "CLEAR_PROXY active=false");
    Check(rc1.data.at("fail_closed_armed") == "false", "CLEAR_PROXY default disarms fail-closed");
    Check(rc1.data.at("stopped_pid") == darklor::LongToString(static_cast<long>(active_pid)), "CLEAR_PROXY reports stopped PID");
    Check(std::find(mock.stopped_pids.begin(), mock.stopped_pids.end(), active_pid) != mock.stopped_pids.end(),
          "CLEAR_PROXY stops tracked PID");
    Check(mock.FindCallIndex("/system/bin/iptables-wrapper-1.0 -w -X oem_darklor_fc") >= 0, "CLEAR_PROXY default disarms oem_darklor_fc");
    Check(mock.FindCallIndex("/system/bin/iptables-wrapper-1.0 -w -t nat -X oem_darklor_nat") >= 0, "CLEAR_PROXY tears down oem_darklor_nat");
    Check(!PathExists(dir + "/hev-socks5-tproxy.pid"), "CLEAR_PROXY removes pidfile");
    Check(!PathExists(dir + "/proxy.conf"), "CLEAR_PROXY removes proxy.conf");

    // 6. CLEAR_PROXY with explicit fail_closed=1 arms fail-closed BEFORE tearing down TPROXY and removes proxy.conf.
    set_req.id = "p5";
    Check(session.Dispatch(set_req).ok, "re-apply proxy before explicit fail-closed clear");
    mock.ran_argvs.clear();
    clear_req.id = "c2";
    clear_req.payload["fail_closed"] = "1";
    const auto rc2 = session.Dispatch(clear_req);
    Check(rc2.ok && rc2.data.at("fail_closed_armed") == "true", "CLEAR_PROXY fail_closed=1 keeps fail-closed armed");
    const int arm_idx = mock.FindCallIndex("/system/bin/iptables-wrapper-1.0 -w -A oem_darklor_fc -j DROP");
    const int tear_idx = mock.FindCallIndex("/system/bin/iptables-wrapper-1.0 -w -t nat -X oem_darklor_nat");
    Check(arm_idx >= 0 && tear_idx > arm_idx, "CLEAR_PROXY fail_closed=1 arms fail-closed before tearing down TPROXY");
    Check(!PathExists(dir + "/proxy.conf"), "CLEAR_PROXY fail_closed=1 removes proxy.conf");

    // 7. Reject shell-injection payload in SET_PROXY before spawning anything.
    mock.spawned_argvs.clear();
    darklor::RpcRequest bad_proxy{"p_bad", "SET_PROXY", {{"scheme", "socks5"}, {"host", "1.2.3.4;id"}, {"port", "1080"}}, {}};
    const auto rb = session.Dispatch(bad_proxy);
    Check(!rb.ok && rb.error_code == "ERR_BAD_PAYLOAD", "SET_PROXY rejects metachar host");
    Check(mock.spawned_argvs.empty(), "rejected SET_PROXY never spawns tproxy");

    CleanupSandboxDir(dir);
}

void TestHotUpdateSimAndLocationAndBattery() {
    const std::string dir = MakeSandboxDir("hotupdate");
    const std::string secret(64, 'b');
    const std::string kv_path = dir + "/profile.kv";

    const std::string initial_kv = darklor::SerializeProfileKv({
        {"BUILD_BRAND", "google"},
        {"BUILD_FINGERPRINT", "google/shiba/shiba:14/UQ1A/1:user/release-keys"},
        {"BUILD_MODEL", "Pixel 8"},
        {"META_PROFILE_ID", "prof-999"},
    });
    Check(darklor::AtomicWriteFile(kv_path, initial_kv, 0600), "seed initial profile.kv");

    int kernel_push_calls = 0;
    darklor::KernelPushResult next_kernel_result;
    next_kernel_result.ok = true;
    next_kernel_result.stage = "ok";

    darklor::RpcSessionOptions opts;
    opts.cache_dir = dir;
    opts.kernel_pusher = [&](const std::string& kp, const std::string& /*ctl*/) {
        ++kernel_push_calls;
        Check(kp == kv_path, "kernel pusher receives sandbox profile.kv path");
        return next_kernel_result;
    };
    darklor::RpcSession session(secret, opts);
    Authenticate(session, secret);

    // 1. HOT_UPDATE_SIM merges keys atomically with 0644 and preserves existing keys.
    darklor::RpcRequest sim_req;
    sim_req.id = "sim1";
    sim_req.cmd = "HOT_UPDATE_SIM";
    sim_req.payload = {
        {"imei", "353912109876543"},
        {"imsi", "310260123456789"},
        {"iccid", "89012601234567890123"},
        {"phone_number", "+14155550199"},
        {"carrier", "T-Mobile"},
        {"mccmnc", "310260"},
        {"country_iso", "us"},
    };
    const auto rs = session.Dispatch(sim_req);
    Check(rs.ok && rs.data.at("applied") == "true" && rs.data.at("profile_updated") == "true", "HOT_UPDATE_SIM succeeds");
    Check(FileMode(kv_path) == 0644, "HOT_UPDATE_SIM writes profile.kv with 0644");
    auto parsed = darklor::ParseAndVerifyProfileKv(ReadTextFile(kv_path));
    Check(parsed.has_value(), "merged profile.kv SHA256 verifies");
    Check(parsed && parsed->at("BUILD_MODEL") == "Pixel 8", "existing BUILD_MODEL preserved");
    Check(parsed && parsed->at("TELEPHONY_IMEI0") == "353912109876543", "TELEPHONY_IMEI0 updated");
    Check(parsed && parsed->at("TELEPHONY_IMSI") == "310260123456789", "TELEPHONY_IMSI updated");
    Check(parsed && parsed->at("TELEPHONY_OPERATOR_NAME") == "T-Mobile", "TELEPHONY_OPERATOR_NAME updated");
    Check(parsed && parsed->at("TELEPHONY_COUNTRY_ISO") == "us", "TELEPHONY_COUNTRY_ISO updated");

    // Invalid SIM payloads rejected without touching profile.kv.
    const std::string snapshot_after_sim = ReadTextFile(kv_path);
    {
        darklor::RpcRequest bad{"sim_bad1", "HOT_UPDATE_SIM", {{"carrier", "Evil\nBUILD_MODEL=Hacked"}}, {}};
        const auto r = session.Dispatch(bad);
        Check(!r.ok && r.error_code == "ERR_BAD_PAYLOAD", "HOT_UPDATE_SIM rejects newline injection");
    }
    {
        darklor::RpcRequest bad{"sim_bad2", "HOT_UPDATE_SIM", {{"carrier", std::string("a\0b", 3)}}, {}};
        const auto r = session.Dispatch(bad);
        Check(!r.ok && r.error_code == "ERR_BAD_PAYLOAD", "HOT_UPDATE_SIM rejects NUL byte");
    }
    {
        darklor::RpcRequest bad{"sim_bad3", "HOT_UPDATE_SIM", {{"imsi", "notdigits"}}, {}};
        const auto r = session.Dispatch(bad);
        Check(!r.ok && r.error_code == "ERR_BAD_PAYLOAD", "HOT_UPDATE_SIM rejects non-digit IMSI");
    }
    {
        darklor::RpcRequest bad{"sim_bad4", "HOT_UPDATE_SIM", {}, {}};
        const auto r = session.Dispatch(bad);
        Check(!r.ok && r.error_code == "ERR_BAD_PAYLOAD", "HOT_UPDATE_SIM rejects empty payload");
    }
    Check(ReadTextFile(kv_path) == snapshot_after_sim, "rejected HOT_UPDATE_SIM leaves profile.kv unchanged");

    // 2. HOT_UPDATE_LOCATION merges keys atomically with 0644 and validates bounds.
    darklor::RpcRequest loc_req;
    loc_req.id = "loc1";
    loc_req.cmd = "HOT_UPDATE_LOCATION";
    loc_req.payload = {
        {"lat", "37.774929"},
        {"lon", "-122.419416"},
        {"accuracy_m", "4.5"},
        {"gnss_satellites", "12"},
        {"timezone", "America/Los_Angeles"},
        {"locale", "en-US"},
    };
    const auto rl = session.Dispatch(loc_req);
    Check(rl.ok && rl.data.at("applied") == "true", "HOT_UPDATE_LOCATION succeeds");
    Check(FileMode(kv_path) == 0644, "HOT_UPDATE_LOCATION preserves 0644");
    parsed = darklor::ParseAndVerifyProfileKv(ReadTextFile(kv_path));
    Check(parsed && parsed->at("LOCATION_LATITUDE") == "37.774929", "LOCATION_LATITUDE updated");
    Check(parsed && parsed->at("LOCATION_LONGITUDE") == "-122.419416", "LOCATION_LONGITUDE updated");
    Check(parsed && parsed->at("LOCATION_TIMEZONE") == "America/Los_Angeles", "LOCATION_TIMEZONE updated");
    Check(parsed && parsed->at("LOCATION_LOCALE") == "en-US", "LOCATION_LOCALE updated");
    Check(parsed && parsed->at("TELEPHONY_IMSI") == "310260123456789", "prior SIM keys preserved");

    const std::string snapshot_after_loc = ReadTextFile(kv_path);
    Check(!session.Dispatch({"loc_b1", "HOT_UPDATE_LOCATION", {{"lat", "95.0"}}, {}}).ok, "lat > 90 rejected");
    Check(!session.Dispatch({"loc_b2", "HOT_UPDATE_LOCATION", {{"lon", "-181.0"}}, {}}).ok, "lon < -180 rejected");
    Check(!session.Dispatch({"loc_b3", "HOT_UPDATE_LOCATION", {{"lat", "37.5abc"}}, {}}).ok, "non-numeric lat rejected");
    Check(!session.Dispatch({"loc_b4", "HOT_UPDATE_LOCATION", {{"timezone", "UTC\r\nBAD=1"}}, {}}).ok, "CRLF in timezone rejected");
    Check(ReadTextFile(kv_path) == snapshot_after_loc, "rejected HOT_UPDATE_LOCATION leaves profile.kv unchanged");

    // 3. SET_BATTERY updates profile.kv (0644) and pushes kernel state honestly.
    darklor::RpcRequest bat_req;
    bat_req.id = "bat1";
    bat_req.cmd = "SET_BATTERY";
    bat_req.payload = {
        {"level", "78"},
        {"drain_pct_per_hour", "5"},
        {"temp_decidegc", "315"},
        {"voltage_mv", "4120"},
        {"hide_usb_charging", "1"},
    };
    const auto rb1 = session.Dispatch(bat_req);
    Check(rb1.ok && rb1.data.at("applied") == "true", "SET_BATTERY succeeds with kernel push");
    Check(rb1.data.at("kernel_pushed") == "true" && rb1.data.at("kernel_stage") == "ok", "SET_BATTERY reports kernel_pushed=true");
    Check(kernel_push_calls == 1, "kernel pusher called once");
    Check(FileMode(kv_path) == 0644, "SET_BATTERY keeps profile.kv 0644");
    parsed = darklor::ParseAndVerifyProfileKv(ReadTextFile(kv_path));
    Check(parsed && parsed->at("BATTERY_LEVEL_START") == "78", "BATTERY_LEVEL_START updated");
    Check(parsed && parsed->at("BATTERY_TEMP_DECIDEGC") == "315", "BATTERY_TEMP_DECIDEGC updated");
    Check(parsed && parsed->at("BATTERY_VOLTAGE_MV") == "4120", "BATTERY_VOLTAGE_MV updated");
    Check(parsed && parsed->at("BATTERY_HIDE_USB_CHARGING") == "1", "BATTERY_HIDE_USB_CHARGING updated");

    // Honest reporting when /dev/darklor_ctl is missing (ENOENT / unsupported).
    next_kernel_result = {false, true, "open_ctl", ENOENT};
    bat_req.id = "bat2";
    bat_req.payload["level"] = "64";
    const auto rb2 = session.Dispatch(bat_req);
    Check(rb2.ok && rb2.data.at("profile_updated") == "true", "SET_BATTERY updates profile even without ctl device");
    Check(rb2.data.at("kernel_pushed") == "false" && rb2.data.at("kernel_stage") == "unsupported",
          "SET_BATTERY honestly reports kernel_pushed=false when ctl missing");

    // Honest error when ctl device exists but ioctl fails.
    next_kernel_result = {false, false, "ioctl_e14", EFAULT};
    bat_req.id = "bat3";
    const auto rb3 = session.Dispatch(bat_req);
    Check(!rb3.ok && rb3.error_code == "ERR_IO" && rb3.data.at("kernel_pushed") == "false" &&
              rb3.data.at("kernel_stage") == "ioctl_e14",
          "SET_BATTERY fails honestly when ioctl errors");

    // Validation bounds on SET_BATTERY.
    Check(!session.Dispatch({"bat_b1", "SET_BATTERY", {{"level", "101"}}, {}}).ok, "battery level > 100 rejected");
    Check(!session.Dispatch({"bat_b2", "SET_BATTERY", {{"voltage_mv", "9000"}}, {}}).ok, "voltage out of range rejected");
    Check(!session.Dispatch({"bat_b3", "SET_BATTERY", {{"hide_usb_charging", "yes"}}, {}}).ok, "invalid bool rejected");

    // STATUS exposes profile_id, model, brand, fingerprint from verified profile.kv.
    const auto st = session.Dispatch({"st_id", "STATUS", {}, {}});
    Check(st.ok && st.data.at("profile_loaded") == "true", "STATUS reports verified profile_loaded=true");
    Check(st.data.at("profile_id") == "prof-999", "STATUS exposes profile_id");
    Check(st.data.at("model") == "Pixel 8", "STATUS exposes model");
    Check(st.data.at("brand") == "google", "STATUS exposes brand");
    Check(st.data.at("fingerprint") == "google/shiba/shiba:14/UQ1A/1:user/release-keys", "STATUS exposes fingerprint");

    // Corrupt profile.kv fails closed on merge and STATUS reports profile_loaded=false.
    Check(darklor::AtomicWriteFile(kv_path, "BUILD_MODEL=Corrupt\n", 0644), "corrupt profile.kv");
    const auto st_bad = session.Dispatch({"st_bad", "STATUS", {}, {}});
    Check(st_bad.ok && st_bad.data.at("profile_loaded") == "false", "STATUS reports profile_loaded=false for corrupt kv");
    const auto sim_corrupt = session.Dispatch(sim_req);
    Check(!sim_corrupt.ok && sim_corrupt.error_code == "ERR_BAD_STATE", "merge fails closed on corrupt profile.kv");

    CleanupSandboxDir(dir);
}

void TestRunSelfAuditRealOutputAndHonestErrors() {
    const std::string dir = MakeSandboxDir("audit");
    const std::string secret(64, 'c');
    MockRuntime mock;

    darklor::RpcSessionOptions opts;
    opts.cache_dir = dir;
    opts.process_runner = mock.Runner();
    darklor::RpcSession session(secret, opts);
    Authenticate(session, secret);

    // 1. Valid AuditReceiver broadcast output -> returns real JSON report.
    const std::string sample_report =
        "{\"schema_version\":1,\"profile_id\":\"p-42\",\"stealth_integrity\":{\"su_found\":false}}";
    mock.audit_result = {true, true, false, 0,
                         "Broadcasting: Intent { cmp=com.darklor.audit/.AuditReceiver }\n"
                         "Broadcast completed: result=0, data=\"" + sample_report + "\"\n"};
    const auto r_ok = session.Dispatch({"a1", "RUN_SELF_AUDIT", {}, {}});
    Check(r_ok.ok, "RUN_SELF_AUDIT succeeds on valid report");
    Check(r_ok.data.at("status") == "ok", "RUN_SELF_AUDIT status=ok");
    Check(r_ok.data.at("audit") == sample_report, "RUN_SELF_AUDIT returns exact AuditReportV1 JSON");
    Check(mock.ran_argvs.size() == 1 &&
              mock.ran_argvs[0] == std::vector<std::string>({"/system/bin/cmd", "activity", "broadcast",
                                                             "--user", "0", "--include-stopped-packages",
                                                             "--receiver-include-background", "-n",
                                                             "com.darklor.audit/.AuditReceiver"}),
          "RUN_SELF_AUDIT invokes exact cmd activity broadcast argv");
    Check(mock.ran_capture_flags.size() == 1 && mock.ran_capture_flags[0], "RUN_SELF_AUDIT captures stdout");

    // 2. Trailing extras clause still parses cleanly.
    mock.audit_result = {true, true, false, 0,
                         "Broadcast completed: result=0, data=\"" + sample_report + "\", extras: Bundle[EMPTY]\n"};
    const auto r_ext = session.Dispatch({"a2", "RUN_SELF_AUDIT", {}, {}});
    Check(r_ext.ok && r_ext.data.at("audit") == sample_report, "RUN_SELF_AUDIT parses report with trailing extras");

    // 3. AuditReceiver exception JSON fails honestly (status=error, collector_error).
    mock.audit_result = {true, true, false, 0,
                         "Broadcast completed: result=0, data=\"{\"schema_version\":1,\"error\":\"SecurityException\"}\"\n"};
    const auto r_col = session.Dispatch({"a3", "RUN_SELF_AUDIT", {}, {}});
    Check(!r_col.ok && r_col.error_code == "ERR_AUDIT_FAILED", "collector error fails closed");
    Check(r_col.data.at("status") == "error" && r_col.data.at("error") == "collector_error" &&
              r_col.data.at("detail") == "SecurityException",
          "collector error surfaces structured status=error + detail");

    // 4. Missing audit app (no data="..." in broadcast output).
    mock.audit_result = {true, true, false, 0, "Broadcast completed: result=0\n"};
    const auto r_nodata = session.Dispatch({"a4", "RUN_SELF_AUDIT", {}, {}});
    Check(!r_nodata.ok && r_nodata.error_code == "ERR_AUDIT_FAILED" &&
              r_nodata.data.at("status") == "error" && r_nodata.data.at("error") == "no_result_data",
          "missing audit data fails honestly");

    // 5. Timeout -> ERR_AUDIT_TIMEOUT + status=error.
    mock.audit_result = {true, false, true, -1, ""};
    const auto r_to = session.Dispatch({"a5", "RUN_SELF_AUDIT", {}, {}});
    Check(!r_to.ok && r_to.error_code == "ERR_AUDIT_TIMEOUT" &&
              r_to.data.at("status") == "error" && r_to.data.at("error") == "timeout",
          "audit timeout returns ERR_AUDIT_TIMEOUT");

    // 6. Exec failure -> ERR_AUDIT_FAILED + status=error.
    mock.audit_result = {true, false, false, 127, ""};
    const auto r_exec = session.Dispatch({"a6", "RUN_SELF_AUDIT", {}, {}});
    Check(!r_exec.ok && r_exec.error_code == "ERR_AUDIT_FAILED" &&
              r_exec.data.at("status") == "error" && r_exec.data.at("error") == "exec_failed",
          "audit exec failure returns status=error");

    // 7. Malformed non-JSON data -> invalid_json.
    mock.audit_result = {true, true, false, 0, "Broadcast completed: result=0, data=\"pending\"\n"};
    const auto r_bad = session.Dispatch({"a7", "RUN_SELF_AUDIT", {}, {}});
    Check(!r_bad.ok && r_bad.data.at("status") == "error" && r_bad.data.at("error") == "invalid_json",
          "non-JSON audit output rejected");

#ifdef DARKLOR_DAEMON_SRC_DIR
    const std::string rpc_src = ReadTextFile(std::string(DARKLOR_DAEMON_SRC_DIR) + "/src/rpc_protocol.cpp");
    Check(rpc_src.find("\"pending\"") == std::string::npos, "no fake audit=pending in rpc_protocol.cpp");
    const std::string tproxy_src = ReadTextFile(std::string(DARKLOR_DAEMON_SRC_DIR) + "/src/tproxy_manager.cpp");
    Check(tproxy_src.find("system(") == std::string::npos && tproxy_src.find("popen(") == std::string::npos,
          "no system/popen in tproxy_manager.cpp");
    const std::string backup_src = ReadTextFile(std::string(DARKLOR_DAEMON_SRC_DIR) + "/src/backup_stream.cpp");
    Check(backup_src.find("system(") == std::string::npos && backup_src.find("popen(") == std::string::npos,
          "no system/popen in backup_stream.cpp");
#endif

    CleanupSandboxDir(dir);
}

void TestBackupAndRestoreFailClosed() {
    const std::string dir = MakeSandboxDir("backup");
    const std::string secret(64, 'd');
    const std::string kv_path = dir + "/profile.kv";

    darklor::RpcSessionOptions opts;
    opts.cache_dir = dir;
    bool kernel_pushed_on_restore = false;
    opts.kernel_pusher = [&](const std::string&, const std::string&) {
        kernel_pushed_on_restore = true;
        return darklor::KernelPushResult{true, false, "ok", 0};
    };
    darklor::RpcSession session(secret, opts);
    Authenticate(session, secret);

    // 1. BACKUP_STREAM without active profile.kv fails closed with 0 stream bytes.
    darklor::RpcRequest backup_req{"b0", "BACKUP_STREAM", {{"packages", "com.example.app"}}, {}};
    const auto rb_empty = session.Dispatch(backup_req);
    Check(!rb_empty.ok && rb_empty.error_code == "ERR_NO_ACTIVE_PROFILE",
          "BACKUP_STREAM without profile.kv fails closed with ERR_NO_ACTIVE_PROFILE");
    Check(rb_empty.stream.empty(), "failed BACKUP_STREAM emits 0 stream bytes");

    // 2. Seed valid profile.kv + pif.json + keybox.xml and verify BACKUP_STREAM produces darklor-v1 archive.
    const std::string orig_kv = darklor::SerializeProfileKv({
        {"BUILD_BRAND", "Xiaomi"},
        {"BUILD_MODEL", "2602DPT53G"},
        {"META_PROFILE_ID", "prof-backup-1"},
    });
    const std::string orig_pif = "{\"MODEL\":\"Pixel 11 Pro\",\"DEVICE_INITIAL_SDK_INT\":\"37\"}\n";
    const std::string orig_kb = "<?xml version=\"1.0\"?><AndroidAttestation><NumberOfKeyboxes>1</NumberOfKeyboxes><Keybox><Key algorithm=\"ecdsa\"><PrivateKey format=\"pem\">-----BEGIN EC PRIVATE KEY-----\nMHcCAQEEIA==\n-----END EC PRIVATE KEY-----</PrivateKey><CertificateChain><NumberOfCertificates>1</NumberOfCertificates><Certificate format=\"pem\">-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----</Certificate></CertificateChain></Key></Keybox></AndroidAttestation>";
    Check(darklor::AtomicWriteFile(kv_path, orig_kv, 0644), "seed profile.kv for backup");
    Check(darklor::AtomicWriteFile(dir + "/pif.json", orig_pif, 0644), "seed pif.json for backup");
    Check(darklor::AtomicWriteFile(dir + "/keybox.xml", orig_kb, 0644), "seed keybox.xml for backup");

    backup_req.id = "b1";
    const auto rb = session.Dispatch(backup_req);
    Check(rb.ok, "BACKUP_STREAM succeeds when valid profile.kv exists");
    Check(!rb.stream.empty(), "BACKUP_STREAM emits non-empty archive bytes");
    Check(rb.data.at("format") == "darklor-v1", "BACKUP_STREAM reports format=darklor-v1");
    Check(rb.data.at("files") == "3", "BACKUP_STREAM packs 3 cache files");
    Check(rb.data.at("sha256").size() == 64, "BACKUP_STREAM returns 64-hex sha256");

    const auto rb_round = darklor::DecodeResponse(darklor::EncodeResponse(rb));
    Check(rb_round.has_value() && rb_round->ok && rb_round->stream == rb.stream &&
              rb_round->data.at("sha256") == rb.data.at("sha256"),
          "BACKUP_STREAM wire frame round-trips archive bytes intact");

    // 3. Empty, foreign, and tampered RESTORE_STREAM archives fail closed without mutating existing profile.kv.
    const std::string modified_kv = darklor::SerializeProfileKv({{"BUILD_MODEL", "KeepOnBadRestore"}});
    Check(darklor::AtomicWriteFile(kv_path, modified_kv, 0644), "overwrite profile.kv before bad restore tests");
    ::unlink((dir + "/pif.json").c_str());
    ::unlink((dir + "/keybox.xml").c_str());

    darklor::RpcRequest restore_empty{"r1", "RESTORE_STREAM", {}, {}};
    const auto rr1 = session.Dispatch(restore_empty);
    Check(!rr1.ok && rr1.error_code == "ERR_BAD_ARCHIVE", "empty RESTORE_STREAM fails closed");
    Check(rr1.data.count("rebooting") == 0, "RESTORE_STREAM never claims rebooting");

    darklor::RpcRequest restore_bytes{"r2", "RESTORE_STREAM", {}, {'t', 'a', 'r', 'z', 's', 't'}};
    const auto rr2 = session.Dispatch(restore_bytes);
    Check(!rr2.ok && rr2.error_code == "ERR_BAD_ARCHIVE", "garbage RESTORE_STREAM fails closed");

    auto tampered_stream = rb.stream;
    tampered_stream[tampered_stream.size() / 2] ^= 0xffU;
    darklor::RpcRequest restore_tampered{"r3", "RESTORE_STREAM", {}, tampered_stream};
    const auto rr3 = session.Dispatch(restore_tampered);
    Check(!rr3.ok && rr3.error_code == "ERR_BAD_ARCHIVE", "tampered RESTORE_STREAM fails SHA-256 verification");
    Check(ReadTextFile(kv_path) == modified_kv, "failed RESTORE_STREAM never mutates existing profile.kv");

    // 4. Valid RESTORE_STREAM atomically restores profile.kv, pif.json, keybox.xml and pushes kernel state.
    Check(darklor::AtomicWriteFile(dir + "/proxy.conf", "host=1.2.3.4\n", 0600), "seed stale proxy.conf not in backup");
    darklor::RpcRequest restore_ok{"r4", "RESTORE_STREAM", {}, rb.stream};
    const auto rr4 = session.Dispatch(restore_ok);
    Check(rr4.ok, "valid RESTORE_STREAM succeeds");
    Check(rr4.data.at("restored") == "true" && rr4.data.at("verified") == "true",
          "RESTORE_STREAM reports restored=true and verified=true");
    Check(rr4.data.at("sha256") == rb.data.at("sha256"), "RESTORE_STREAM sha256 matches BACKUP_STREAM sha256");
    Check(kernel_pushed_on_restore, "RESTORE_STREAM pushes restored profile.kv to kernel");
    Check(ReadTextFile(kv_path) == orig_kv, "RESTORE_STREAM restores exact profile.kv");
    Check(ReadTextFile(dir + "/pif.json") == orig_pif && FileMode(dir + "/pif.json") == 0644,
          "RESTORE_STREAM restores pif.json with 0644 perms");
    Check(ReadTextFile(dir + "/keybox.xml") == orig_kb && FileMode(dir + "/keybox.xml") == 0640,
          "RESTORE_STREAM restores keybox.xml with 0640 root:keystore perms");
    Check(!PathExists(dir + "/proxy.conf"), "RESTORE_STREAM removes stale optional file absent from backup");

    CleanupSandboxDir(dir);
}

void TestDaemonPolishFixes() {
    const std::string dir = MakeSandboxDir("polish");
    const std::string secret(64, 'e');

    // 1. TriggerReboot() == false returns ERR_REBOOT_FAILED.
    darklor::RpcSessionOptions opts;
    opts.cache_dir = dir;
    opts.reboot_trigger = []() { return false; };
    darklor::RpcSession session(secret, opts);
    Authenticate(session, secret);

    darklor::RpcRequest apply_req;
    apply_req.id = "reb1";
    apply_req.cmd = "APPLY_AND_REBOOT";
    apply_req.payload["mode"] = "standard";
    const auto r_reb = session.Dispatch(apply_req);
    Check(!r_reb.ok && r_reb.error_code == "ERR_REBOOT_FAILED", "APPLY_AND_REBOOT returns ERR_REBOOT_FAILED on reboot error");

    // 2. WIPE_CLEAN honors exempt_packages, wipe_sdcard_dotfiles, wipe_sdcard_all + includes com.google.android.webview.
    darklor::WipeSpec spec;
    spec.mode = "standard";
    const auto plan = darklor::BuildWipePlan(spec, {});
    Check(std::any_of(plan.begin(), plan.end(), [](const std::string& s) {
              return s == "pm clear com.google.android.webview";
          }),
          "default wipe plan clears com.google.android.webview");

    darklor::RpcRequest wipe_default{"w1", "WIPE_CLEAN", {{"mode", "standard"}}, {}};
    darklor::RpcRequest wipe_nodots{"w2", "WIPE_CLEAN", {{"mode", "standard"}, {"wipe_sdcard_dotfiles", "0"}}, {}};
    darklor::RpcRequest wipe_exempt{"w3", "WIPE_CLEAN", {{"mode", "standard"}, {"wipe_packages", "com.keep.me"}, {"exempt_packages", "com.keep.me"}}, {}};
    const auto rw1 = session.Dispatch(wipe_default);
    const auto rw2 = session.Dispatch(wipe_nodots);
    const auto rw3 = session.Dispatch(wipe_exempt);
    Check(rw1.ok && rw2.ok && rw3.ok, "WIPE_CLEAN variants succeed");
    const auto n1 = darklor::ParseUlong(rw1.data.at("planned_actions"), 0);
    const auto n2 = darklor::ParseUlong(rw2.data.at("planned_actions"), 0);
    const auto n3 = darklor::ParseUlong(rw3.data.at("planned_actions"), 0);
    Check(n2 < n1, "wipe_sdcard_dotfiles=0 reduces planned actions");
    Check(n3 == n1, "exempt_packages excludes com.keep.me from wipe_packages");

    CleanupSandboxDir(dir);
}

void TestRealProcessExecSubprocessControls() {
    // Reject non-absolute binary path (no PATH lookup / no shell).
    const auto rel = darklor::RunArgvWithTimeout({"echo", "hi"}, 1000, true);
    Check(!rel.launched && !rel.ok, "relative executable path rejected");

    const char* echo_bin = ::access("/bin/echo", X_OK) == 0 ? "/bin/echo" : "/usr/bin/echo";
    const auto ok_res = darklor::RunArgvWithTimeout({echo_bin, "hello-darklor"}, 2000, true);
    Check(ok_res.launched && ok_res.ok && ok_res.stdout_data.find("hello-darklor") != std::string::npos,
          "RunArgvWithTimeout captures stdout cleanly");

    const char* sleep_bin = ::access("/bin/sleep", X_OK) == 0 ? "/bin/sleep" : "/usr/bin/sleep";
    const auto to_res = darklor::RunArgvWithTimeout({sleep_bin, "5"}, 120, false);
    Check(to_res.launched && !to_res.ok && to_res.timed_out, "RunArgvWithTimeout kills hung process group on timeout");

    // Real SpawnDetachedArgv + IsManagedProcessAlive + StopManagedProcess.
    const pid_t pid = darklor::SpawnDetachedArgv({sleep_bin, "30"}, 30);
    Check(pid > 1, "SpawnDetachedArgv launches long-running child");
    Check(darklor::IsManagedProcessAlive(pid), "spawned child reported alive");
    Check(darklor::StopManagedProcess(pid, 1500), "StopManagedProcess terminates child cleanly");
    Check(!darklor::IsManagedProcessAlive(pid), "stopped child no longer alive");

    const pid_t bad_pid = darklor::SpawnDetachedArgv({"/nonexistent_darklor_tproxy_bin"}, 50);
    Check(bad_pid < 0, "SpawnDetachedArgv detects immediate exec failure");
}

void TestSetAndClearKeyboxLifecycle() {
    const std::string dir = MakeSandboxDir("keybox");
    const std::string secret(64, 'f');

    darklor::RpcSessionOptions opts;
    opts.cache_dir = dir;
    darklor::RpcSession session(secret, opts);
    Authenticate(session, secret);

    const auto st0 = session.Dispatch(darklor::RpcRequest{"k0", "STATUS", {}, {}});
    Check(st0.ok && st0.data.at("keybox_present") == "false", "initial STATUS keybox_present=false");

    // Idempotent CLEAR_KEYBOX when absent succeeds cleanly.
    const auto clr0 = session.Dispatch(darklor::RpcRequest{"k1", "CLEAR_KEYBOX", {}, {}});
    Check(clr0.ok && clr0.data.at("cleared") == "true" && clr0.data.at("keybox_present") == "false",
          "CLEAR_KEYBOX succeeds when keybox.xml absent");

    // Empty SET_KEYBOX fails closed.
    const auto bad_set = session.Dispatch(darklor::RpcRequest{"k2", "SET_KEYBOX", {}, {}});
    Check(!bad_set.ok && bad_set.error_code == "ERR_BAD_PAYLOAD", "empty SET_KEYBOX rejected");

    // Valid SET_KEYBOX installs keybox.xml 0640 (root:keystore so shell UID 2000 cannot read private keys).
    const std::string sample_xml = "<AndroidAttestation><NumberOfKeyboxes>1</NumberOfKeyboxes></AndroidAttestation>";
    darklor::RpcRequest set_req;
    set_req.id = "k3";
    set_req.cmd = "SET_KEYBOX";
    set_req.stream.assign(sample_xml.begin(), sample_xml.end());
    const auto set_ok = session.Dispatch(set_req);
    Check(set_ok.ok && set_ok.data.at("installed") == "true", "SET_KEYBOX installs keybox.xml");
    Check(PathExists(dir + "/keybox.xml") && FileMode(dir + "/keybox.xml") == 0640,
          "keybox.xml written with 0640 perms");
    Check(PathExists(dir + "/ks/pending_attest_purge") && FileMode(dir + "/ks/pending_attest_purge") == 0660,
          "SET_KEYBOX stages ks/pending_attest_purge with 0660 perms");
    ::unlink((dir + "/ks/pending_attest_purge").c_str());

    const auto st1 = session.Dispatch(darklor::RpcRequest{"k4", "STATUS", {}, {}});
    Check(st1.ok && st1.data.at("keybox_present") == "true", "STATUS reports keybox_present=true");

    // CLEAR_KEYBOX unlinks keybox.xml cleanly.
    const auto clr1 = session.Dispatch(darklor::RpcRequest{"k5", "CLEAR_KEYBOX", {}, {}});
    Check(clr1.ok && clr1.data.at("cleared") == "true" && clr1.data.at("keybox_present") == "false",
          "CLEAR_KEYBOX removes installed keybox.xml");
    Check(!PathExists(dir + "/keybox.xml"), "keybox.xml unlinked from disk");
    Check(PathExists(dir + "/ks/pending_attest_purge") && FileMode(dir + "/ks/pending_attest_purge") == 0660,
          "CLEAR_KEYBOX stages ks/pending_attest_purge with 0660 perms");

    const auto st2 = session.Dispatch(darklor::RpcRequest{"k6", "STATUS", {}, {}});
    Check(st2.ok && st2.data.at("keybox_present") == "false", "STATUS reports keybox_present=false after clear");

    CleanupSandboxDir(dir);
}

void TestRuntimeProfileSettingsPersistenceAndSafety() {
    const std::string dir = MakeSandboxDir("rtsettings");
    const std::string secret(64, 'g');
    MockRuntime mock;

    darklor::RpcSessionOptions opts;
    opts.cache_dir = dir;
    opts.process_runner = mock.Runner();
    int set_profile_kernel_pushes = 0;
    opts.kernel_pusher = [&](const std::string&, const std::string&) {
        ++set_profile_kernel_pushes;
        return darklor::KernelPushResult{true, false, "ok", 0};
    };
    opts.reboot_trigger = []() { return true; };
    darklor::RpcSession session(secret, opts);
    Authenticate(session, secret);

    auto has_exact_argv = [&](const std::vector<std::string>& expected) {
        return std::find(mock.ran_argvs.begin(), mock.ran_argvs.end(), expected) != mock.ran_argvs.end();
    };

    // 1. SET_PROFILE applies auto_time_zone=0, global device_name, and secure bluetooth_name via argv.
    const std::string kv_full = darklor::SerializeProfileKv({
        {"BUILD_BRAND", "Xiaomi"},
        {"BUILD_MODEL", "2602DPT53G"},
        {"IDENTIFIERS_DEVICE_NAME", "Xiaomi 17T"},
        {"NETWORK_BLUETOOTH_NAME", "Xiaomi 17T BT"},
        {"LOCATION_TIMEZONE", "America/New_York"},
    });
    const auto r1 = session.Dispatch(darklor::RpcRequest{"rt1", "SET_PROFILE", {{"profile_kv", kv_full}}, {}});
    Check(r1.ok, "SET_PROFILE with full runtime settings succeeds");
    Check(set_profile_kernel_pushes == 1 && r1.data.at("kernel_pushed") == "true",
          "SET_PROFILE pushes profile state to kernel");
    Check(r1.data.at("timezone_applied") == "true", "SET_PROFILE reports timezone_applied=true");
    Check(r1.data.at("device_name_applied") == "true", "SET_PROFILE reports device_name_applied=true");
    Check(r1.data.at("bluetooth_name_applied") == "true", "SET_PROFILE reports bluetooth_name_applied=true");
    Check(r1.data.at("locale_preserved") == "true", "SET_PROFILE reports locale_preserved=true");
    Check(has_exact_argv({"/system/bin/settings", "put", "global", "auto_time_zone", "0"}),
          "SET_PROFILE disables auto_time_zone via settings argv");
    Check(has_exact_argv({"/system/bin/settings", "put", "global", "device_name", "Xiaomi 17T"}),
          "SET_PROFILE sets global device_name with space via argv array");
    Check(has_exact_argv({"/system/bin/settings", "put", "secure", "bluetooth_name", "Xiaomi 17T BT"}),
          "SET_PROFILE sets secure bluetooth_name via argv array");

    // 2. Fallback chain: missing IDENTIFIERS_DEVICE_NAME & NETWORK_BLUETOOTH_NAME fall back to BUILD_MODEL.
    mock.ran_argvs.clear();
    const std::string kv_fallback = darklor::SerializeProfileKv({
        {"BUILD_MODEL", "2602DPT53G"},
    });
    const auto r2 = session.Dispatch(darklor::RpcRequest{"rt2", "SET_PROFILE", {{"profile_kv", kv_fallback}}, {}});
    Check(r2.ok && r2.data.at("device_name_applied") == "true" && r2.data.at("bluetooth_name_applied") == "true",
          "SET_PROFILE falls back to BUILD_MODEL for device_name and bluetooth_name");
    Check(has_exact_argv({"/system/bin/settings", "put", "global", "device_name", "2602DPT53G"}),
          "device_name falls back to BUILD_MODEL");
    Check(has_exact_argv({"/system/bin/settings", "put", "secure", "bluetooth_name", "2602DPT53G"}),
          "bluetooth_name falls back to BUILD_MODEL");
    Check(r2.data.find("timezone_applied") == r2.data.end(),
          "timezone_applied omitted when LOCATION_TIMEZONE absent");

    // 3. APPLY_AND_REBOOT (Change Device) applies timezone + device_name + bluetooth_name fallback.
    mock.ran_argvs.clear();
    const std::string kv_change = darklor::SerializeProfileKv({
        {"BUILD_MODEL", "2602DPT53G"},
        {"IDENTIFIERS_DEVICE_NAME", "Xiaomi 17T"},
        {"LOCATION_TIMEZONE", "Europe/Berlin"},
    });
    const auto r3 = session.Dispatch(darklor::RpcRequest{
        "rt3", "APPLY_AND_REBOOT", {{"mode", "standard"}, {"profile_kv", kv_change}}, {}});
    Check(r3.ok && r3.data.at("rebooting") == "true", "APPLY_AND_REBOOT succeeds");
    Check(r3.data.at("timezone_applied") == "true", "APPLY_AND_REBOOT reports timezone_applied=true");
    Check(r3.data.at("device_name_applied") == "true", "APPLY_AND_REBOOT reports device_name_applied=true");
    Check(r3.data.at("bluetooth_name_applied") == "true", "APPLY_AND_REBOOT reports bluetooth_name_applied=true");
    Check(has_exact_argv({"/system/bin/settings", "put", "global", "auto_time_zone", "0"}),
          "APPLY_AND_REBOOT disables auto_time_zone");
    Check(has_exact_argv({"/system/bin/settings", "put", "global", "device_name", "Xiaomi 17T"}),
          "APPLY_AND_REBOOT sets global device_name");
    Check(has_exact_argv({"/system/bin/settings", "put", "secure", "bluetooth_name", "Xiaomi 17T"}),
          "APPLY_AND_REBOOT bluetooth_name falls back to IDENTIFIERS_DEVICE_NAME");

    // 4. HOT_UPDATE_LOCATION updates timezone + disables auto_time_zone.
    mock.ran_argvs.clear();
    const auto r4 = session.Dispatch(darklor::RpcRequest{
        "rt4", "HOT_UPDATE_LOCATION", {{"timezone", "Asia/Tokyo"}}, {}});
    Check(r4.ok && r4.data.at("timezone_applied") == "true", "HOT_UPDATE_LOCATION reports timezone_applied=true");
    Check(has_exact_argv({"/system/bin/settings", "put", "global", "auto_time_zone", "0"}),
          "HOT_UPDATE_LOCATION disables auto_time_zone");

    // 5. Reject shell metachars / leading dash in device_name without executing settings put.
    mock.ran_argvs.clear();
    const std::string kv_unsafe = darklor::SerializeProfileKv({
        {"BUILD_MODEL", "-flag"},
        {"IDENTIFIERS_DEVICE_NAME", "Xiaomi;id"},
        {"LOCATION_TIMEZONE", "America/Chicago"},
    });
    const auto r5 = session.Dispatch(darklor::RpcRequest{"rt5", "SET_PROFILE", {{"profile_kv", kv_unsafe}}, {}});
    Check(r5.ok, "SET_PROFILE writes profile cleanly even when unsafe display label skipped");
    Check(r5.data.at("timezone_applied") == "true", "valid timezone still applied");
    Check(r5.data.at("device_name_applied") == "false", "unsafe device_name rejected");
    Check(r5.data.at("bluetooth_name_applied") == "false", "unsafe fallback bluetooth_name rejected");
    Check(mock.ran_argvs.size() == 1 &&
              has_exact_argv({"/system/bin/settings", "put", "global", "auto_time_zone", "0"}),
          "unsafe device_name/bluetooth_name never invokes settings put");

    CleanupSandboxDir(dir);
}

void TestStandardResetListIncludesGoogleOneAndNoContentCliAvc() {
    const std::string dir = MakeSandboxDir("reset_g1");
    const std::string secret(64, 'h');
    MockRuntime mock;

    darklor::RpcSessionOptions opts;
    opts.cache_dir = dir;
    opts.process_runner = mock.Runner();
    int set_profile_kernel_pushes = 0;
    opts.kernel_pusher = [&](const std::string&, const std::string&) {
        ++set_profile_kernel_pushes;
        return darklor::KernelPushResult{true, false, "ok", 0};
    };
    opts.reboot_trigger = []() { return true; };
    darklor::RpcSession session(secret, opts);
    Authenticate(session, secret);

    auto any_content_call = [&]() {
        return std::any_of(mock.ran_argvs.begin(), mock.ran_argvs.end(), [](const std::vector<std::string>& argv) {
            return !argv.empty() && argv[0].find("content") != std::string::npos;
        });
    };

    // 1. SET_PROFILE / APPLY_AND_REBOOT must NOT invoke /system/bin/content (avoids zygote_exec SELinux AVCs).
    mock.ran_argvs.clear();
    const std::string kv_xiaomi = darklor::SerializeProfileKv({
        {"BUILD_BRAND", "Xiaomi"},
        {"BUILD_MODEL", "2602DPT53G"},
        {"PROP_RO_COM_GOOGLE_CLIENTIDBASE", "android-xiaomi"},
        {"IDENTIFIERS_DEVICE_NAME", "Xiaomi 17T"},
        {"LOCATION_TIMEZONE", "Asia/Ho_Chi_Minh"},
    });
    const auto r_set = session.Dispatch(darklor::RpcRequest{"g1s", "SET_PROFILE", {{"profile_kv", kv_xiaomi}}, {}});
    Check(r_set.ok, "SET_PROFILE succeeds without invoking /system/bin/content");
    Check(!any_content_call(), "SET_PROFILE never spawns /system/bin/content");

    mock.ran_argvs.clear();
    const auto r_apply = session.Dispatch(darklor::RpcRequest{
        "g1a", "APPLY_AND_REBOOT", {{"mode", "standard"}, {"profile_kv", kv_xiaomi}}, {}});
    Check(r_apply.ok && r_apply.data.at("rebooting") == "true", "APPLY_AND_REBOOT succeeds without /system/bin/content");
    Check(!any_content_call(), "APPLY_AND_REBOOT never spawns /system/bin/content");

    // 2. Standard WIPE_CLEAN reset list includes com.google.android.apps.subscriptions.red (deduped & exempt-aware).
    const auto rw_base = session.Dispatch(darklor::RpcRequest{"pw1", "WIPE_CLEAN", {{"mode", "standard"}}, {}});
    const auto rw_dup = session.Dispatch(darklor::RpcRequest{
        "pw2", "WIPE_CLEAN", {{"mode", "standard"}, {"wipe_packages", "com.google.android.apps.subscriptions.red"}}, {}});
    const auto rw_exempt = session.Dispatch(darklor::RpcRequest{
        "pw3", "WIPE_CLEAN", {{"mode", "standard"}, {"exempt_packages", "com.google.android.apps.subscriptions.red"}}, {}});
    Check(rw_base.ok && rw_dup.ok && rw_exempt.ok, "WIPE_CLEAN standard/dup/exempt variants succeed");
    const auto n_base = darklor::ParseUlong(rw_base.data.at("planned_actions"), 0);
    const auto n_dup = darklor::ParseUlong(rw_dup.data.at("planned_actions"), 0);
    const auto n_exempt = darklor::ParseUlong(rw_exempt.data.at("planned_actions"), 0);
    Check(n_dup == n_base, "com.google.android.apps.subscriptions.red already included in standard WIPE_CLEAN reset list");
    Check(n_exempt + 1 == n_base, "exempting com.google.android.apps.subscriptions.red reduces planned_actions by 1");

    CleanupSandboxDir(dir);
}

bool MakeDirsRecursive(const std::string& path) {
    std::string cur;
    for (size_t i = 0; i < path.size(); ++i) {
        cur.push_back(path[i]);
        if (path[i] == '/' || i + 1 == path.size()) {
            if (cur == "/") continue;
            if (::mkdir(cur.c_str(), 0755) != 0 && errno != EEXIST) {
                return false;
            }
        }
    }
    return true;
}

bool WriteText(const std::string& path, const std::string& content) {
    const size_t slash = path.rfind('/');
    if (slash != std::string::npos && !MakeDirsRecursive(path.substr(0, slash))) return false;
    return darklor::AtomicWriteFile(path, content, 0644);
}

void TestFullAppDataBackupAndRestorePreservesLibSymlinkAndChecksExitCodes() {
    const std::string sb = MakeSandboxDir("full_appdata");
    const std::string cache_dir = sb + "/cache";
    const std::string root_dir = sb + "/root";
    Check(MakeDirsRecursive(cache_dir), "create appdata cache_dir");
    Check(MakeDirsRecursive(root_dir + "/data/system"), "create appdata data/system");
    Check(MakeDirsRecursive(root_dir + "/data/user/0/com.demo.social/shared_prefs"), "create CE prefs");
    Check(MakeDirsRecursive(root_dir + "/data/user/0/com.demo.social/cache"), "create CE cache");
    Check(MakeDirsRecursive(root_dir + "/data/user/0/com.demo.social/code_cache"), "create CE code_cache");
    Check(MakeDirsRecursive(root_dir + "/data/user_de/0/com.demo.social/files"), "create DE files");
    Check(MakeDirsRecursive(root_dir + "/data/media/0/Android/data/com.demo.social/files"), "create ext files");
    Check(::symlink("user/0", (root_dir + "/data/data").c_str()) == 0, "create /data/data -> user/0 symlink");
    Check(::symlink("/data/app/~~orig/com.demo.social/lib/arm64",
                    (root_dir + "/data/user/0/com.demo.social/lib").c_str()) == 0,
          "seed original CE lib symlink");

    Check(WriteText(root_dir + "/data/system/packages.list",
                    "com.demo.social 10234 0 /data/user/0/com.demo.social default:targetSdkVersion=33 none 0 1\n"),
          "seed packages.list");
    Check(WriteText(root_dir + "/data/user/0/com.demo.social/shared_prefs/session.xml", "<token>abc-123</token>"),
          "seed session.xml");
    Check(WriteText(root_dir + "/data/user/0/com.demo.social/cache/transient.tmp", "must_be_excluded"),
          "seed transient CE cache file");
    Check(WriteText(root_dir + "/data/user/0/com.demo.social/code_cache/compiled.oat", "must_be_excluded"),
          "seed transient CE code_cache file");
    Check(WriteText(root_dir + "/data/user_de/0/com.demo.social/files/de.txt", "device_encrypted_ok"),
          "seed DE file");
    Check(WriteText(root_dir + "/data/media/0/Android/data/com.demo.social/files/ext.txt", "external_ok"),
          "seed external file");

    const std::string kv = darklor::SerializeProfileKv({
        {"BUILD_BRAND", "Xiaomi"},
        {"BUILD_MODEL", "2602DPT53G"},
        {"META_PROFILE_ID", "prof-full-bk"},
    });
    Check(darklor::AtomicWriteFile(cache_dir + "/profile.kv", kv, 0644), "seed backup profile.kv");

    const char* real_tar = (::access("/bin/tar", X_OK) == 0) ? "/bin/tar" : "/usr/bin/tar";
    std::vector<std::vector<std::string>> cmds;
    bool fail_restorecon = false;

    darklor::BackupEnvOptions env;
    env.root_dir = root_dir;
    env.packages_list_path = root_dir + "/data/system/packages.list";
    env.tar_bin = real_tar;
    env.am_bin = "/mock/bin/am";
    env.restorecon_bin = "/mock/bin/restorecon";
    env.process_runner.run = [&](const std::vector<std::string>& argv, int timeout_ms, bool capture) {
        cmds.push_back(argv);
        if (!argv.empty() && argv[0] == real_tar) {
            return darklor::RunArgvWithTimeout(argv, timeout_ms, capture);
        }
        darklor::CommandResult r;
        r.launched = true;
        if (!argv.empty() && argv[0] == "/mock/bin/restorecon" && fail_restorecon) {
            r.ok = false;
            r.exit_code = 1;
            return r;
        }
        r.ok = true;
        r.exit_code = 0;
        return r;
    };

    std::vector<uint8_t> archive;
    std::string sha_hex;
    size_t file_count = 0;
    std::string err;
    Check(darklor::BackupStream::PackDirectory(cache_dir, &archive, &sha_hex, &file_count, &err, "__all_user__", env),
          "full appdata PackDirectory succeeds");
    Check(file_count == 3, "PackDirectory packs profile.kv + packages.txt + appdata.tar.gz");
    Check(!cmds.empty() && cmds[0] == std::vector<std::string>({"/mock/bin/am", "force-stop", "com.demo.social"}),
          "PackDirectory calls am force-stop before tar");

    // Simulate freshly reinstalled app on target profile with a new /data/app/~~new_hash/lib/arm64 symlink
    // and stale files that must be replaced without clobbering `lib`.
    ::unlink((root_dir + "/data/user/0/com.demo.social/lib").c_str());
    Check(::symlink("/data/app/~~new_hash/com.demo.social/lib/arm64",
                    (root_dir + "/data/user/0/com.demo.social/lib").c_str()) == 0,
          "seed reinstalled app lib symlink");
    Check(WriteText(root_dir + "/data/user/0/com.demo.social/shared_prefs/session.xml", "OVERWRITTEN"),
          "overwrite session.xml before restore");
    Check(WriteText(root_dir + "/data/user/0/com.demo.social/shared_prefs/stale_new.xml", "STALE"),
          "seed stale file before restore");

    cmds.clear();
    std::string restored_sha;
    Check(darklor::BackupStream::RestoreDirectory(cache_dir, archive, &restored_sha, &err, env),
          "full appdata RestoreDirectory succeeds");
    Check(restored_sha == sha_hex, "RestoreDirectory SHA-256 matches packed archive");
    Check(ReadTextFile(root_dir + "/data/user/0/com.demo.social/shared_prefs/session.xml") == "<token>abc-123</token>",
          "RestoreDirectory restores CE shared_prefs");
    Check(!PathExists(root_dir + "/data/user/0/com.demo.social/shared_prefs/stale_new.xml"),
          "RestoreDirectory clears pre-existing non-lib stale files");
    Check(!PathExists(root_dir + "/data/user/0/com.demo.social/cache/transient.tmp"),
          "CE cache file excluded from backup");
    Check(!PathExists(root_dir + "/data/user/0/com.demo.social/code_cache/compiled.oat"),
          "CE code_cache file excluded from backup");
    Check(ReadTextFile(root_dir + "/data/user_de/0/com.demo.social/files/de.txt") == "device_encrypted_ok",
          "RestoreDirectory restores DE file");
    Check(ReadTextFile(root_dir + "/data/media/0/Android/data/com.demo.social/files/ext.txt") == "external_ok",
          "RestoreDirectory restores external data file");

    // Verify `lib` symlink survived intact pointing to ~~new_hash!
    char link_target[256]{};
    const ssize_t lsz = ::readlink((root_dir + "/data/user/0/com.demo.social/lib").c_str(),
                                   link_target, sizeof(link_target) - 1);
    Check(lsz > 0 && std::string(link_target, static_cast<size_t>(lsz)) ==
                         "/data/app/~~new_hash/com.demo.social/lib/arm64",
          "RestoreDirectory strictly preserves reinstalled app lib symlink");

    // Verify 0700 on CE/DE roots and 02771 on recreated cache & code_cache (plus UID/GID when root).
    struct stat st_ce{}, st_cache{}, st_ext{};
    Check(::lstat((root_dir + "/data/user/0/com.demo.social").c_str(), &st_ce) == 0 &&
              (st_ce.st_mode & 0777) == 0700,
          "CE app root has mode 0700");
    Check(::lstat((root_dir + "/data/user/0/com.demo.social/cache").c_str(), &st_cache) == 0 &&
              (st_cache.st_mode & 07777) == 02771,
          "recreated CE cache dir has mode 02771 (setgid)");
    Check(::lstat((root_dir + "/data/media/0/Android/data/com.demo.social").c_str(), &st_ext) == 0,
          "external data dir exists");
    if (::geteuid() == 0) {
        Check(st_ce.st_uid == 10234 && st_ce.st_gid == 10234, "CE root chowned uid:uid (10234:10234)");
        Check(st_cache.st_uid == 10234 && st_cache.st_gid == 20234,
              "CE cache chowned uid:(uid+10000) (10234:20234)");
        Check(st_ext.st_uid == 10234 && st_ext.st_gid == 1078,
              "external data chowned uid:1078 (AID_EXT_DATA_RW)");
    }

    // Verify restorecon -RDF /data/data/<pkg> and /data/user_de/0/<pkg> were invoked.
    const bool saw_restorecon_ce = std::find(
        cmds.begin(), cmds.end(),
        std::vector<std::string>({"/mock/bin/restorecon", "-RDF", root_dir + "/data/data/com.demo.social"})) != cmds.end();
    const bool saw_restorecon_de = std::find(
        cmds.begin(), cmds.end(),
        std::vector<std::string>({"/mock/bin/restorecon", "-RDF", root_dir + "/data/user_de/0/com.demo.social"})) != cmds.end();
    Check(saw_restorecon_ce && saw_restorecon_de, "RestoreDirectory runs restorecon -RDF on /data/data/<pkg> and DE");

    // Verify fail-closed when restorecon fails or package is uninstalled.
    fail_restorecon = true;
    err.clear();
    std::string detail;
    Check(!darklor::BackupStream::RestoreDirectory(cache_dir, archive, &restored_sha, &err, env, &detail) &&
              err == "ERR_IO" && detail.find("restorecon_") != std::string::npos,
          "RestoreDirectory fails closed with detail when restorecon exits non-zero");
    fail_restorecon = false;

    Check(WriteText(root_dir + "/data/system/packages.list", ""), "empty packages.list");
    err.clear();
    Check(!darklor::BackupStream::RestoreDirectory(cache_dir, archive, &restored_sha, &err, env) &&
              err == "ERR_PACKAGE_NOT_INSTALLED",
          "RestoreDirectory fails closed when target package is not installed");

    CleanupSandboxDir(sb);
}

void TestWipeCleanExecutionFactoryResetDiscoveryAndKStateV3() {
    const std::string dir = MakeSandboxDir("wipe_exec_v3");
    const std::string secret(64, 'i');
    std::vector<std::vector<std::string>> ran_cmds;

    darklor::RpcSessionOptions opts;
    opts.cache_dir = dir;
    opts.pm_bin = "/mock/bin/pm";
    opts.process_runner.run = [&](const std::vector<std::string>& argv, int, bool) {
        ran_cmds.push_back(argv);
        darklor::CommandResult r;
        r.launched = true;
        r.ok = true;
        r.exit_code = 0;
        if (argv == std::vector<std::string>({"/mock/bin/pm", "list", "packages", "-3"})) {
            r.stdout_data = "package:com.third.one\npackage:com.third.two\npackage:com.darklor.audit\n";
        }
        return r;
    };

    darklor::RpcSession session(secret, opts);
    Authenticate(session, secret);

    Check(WriteText(dir + "/sdcard/.utdid", "tracker"), "seed sandbox .utdid for WIPE_CLEAN");
    Check(WriteText(dir + "/data/user/0/com.third.one/app_webview/Cookies", "wv"), "seed sandbox app_webview");
    Check(WriteText(dir + "/data/user/0/com.third.one/files/keep.dat", "ok"), "seed sandbox app file");

    // 1. WIPE_CLEAN standard executes plan (not dry-run!): clears adservices + chrome + webview + .utdid.
    const auto rw = session.Dispatch(darklor::RpcRequest{"wc1", "WIPE_CLEAN", {{"mode", "standard"}}, {}});
    Check(rw.ok, "WIPE_CLEAN standard succeeds");
    Check(darklor::ParseUlong(rw.data.at("executed_actions"), 0) > 0, "WIPE_CLEAN reports non-zero executed_actions");
    Check(rw.data.at("failed_actions") == "0", "WIPE_CLEAN reports 0 failed_actions");
    Check(!PathExists(dir + "/sdcard/.utdid"), "WIPE_CLEAN actually removes .utdid");
    Check(!PathExists(dir + "/data/user/0/com.third.one/app_webview/Cookies"), "WIPE_CLEAN cleans per-app app_webview");
    Check(PathExists(dir + "/data/user/0/com.third.one/files/keep.dat"), "WIPE_CLEAN preserves non-webview app data");
    Check(std::find(ran_cmds.begin(), ran_cmds.end(),
                    std::vector<std::string>({"/mock/bin/pm", "clear", "com.google.android.adservices.api"})) != ran_cmds.end(),
          "WIPE_CLEAN resets com.google.android.adservices.api");
    Check(std::find(ran_cmds.begin(), ran_cmds.end(),
                    std::vector<std::string>({"/mock/bin/pm", "clear", "com.android.chrome"})) != ran_cmds.end(),
          "WIPE_CLEAN resets com.android.chrome");

    // 2. WIPE_CLEAN factory_reset without installed_3p auto-discovers 3P packages via `pm list packages -3`.
    ran_cmds.clear();
    const auto rf = session.Dispatch(darklor::RpcRequest{"wc2", "WIPE_CLEAN", {{"mode", "factory_reset"}}, {}});
    Check(rf.ok, "WIPE_CLEAN factory_reset succeeds");
    Check(std::find(ran_cmds.begin(), ran_cmds.end(),
                    std::vector<std::string>({"/mock/bin/pm", "list", "packages", "-3"})) != ran_cmds.end(),
          "factory_reset queries pm list packages -3 when installed_3p omitted");
    Check(std::find(ran_cmds.begin(), ran_cmds.end(),
                    std::vector<std::string>({"/mock/bin/pm", "uninstall", "com.third.one"})) != ran_cmds.end() &&
              std::find(ran_cmds.begin(), ran_cmds.end(),
                        std::vector<std::string>({"/mock/bin/pm", "uninstall", "com.third.two"})) != ran_cmds.end(),
          "factory_reset uninstalls auto-discovered 3P packages");
    Check(std::find(ran_cmds.begin(), ran_cmds.end(),
                    std::vector<std::string>({"/mock/bin/pm", "uninstall", "com.darklor.audit"})) == ran_cmds.end(),
          "factory_reset preserves exempt com.darklor.audit");

    // 3. KState v3 early_init field parsing & v3->v2 ENOTTY fallback on regular file fd.
    const std::string kv_v3 = darklor::SerializeProfileKv({
        {"BUILD_BRAND", "Xiaomi"},
        {"HARDWARE_MEM_TOTAL_MB", "12288"},
        {"HARDWARE_STORAGE_TOTAL_GB", "256"},
        {"HARDWARE_CPU_MAX_FREQ_LITTLE_KHZ", "2100000"},
        {"HARDWARE_CPU_MAX_FREQ_BIG_KHZ", "3200000"},
        {"HARDWARE_CPU_MAX_FREQ_PRIME_KHZ", "3400000"},
    });
    const std::string kv_path = dir + "/v3_profile.kv";
    const std::string fake_ctl = dir + "/fake_ctl_node";
    Check(darklor::AtomicWriteFile(kv_path, kv_v3, 0644), "write v3 profile.kv");
    const auto missing_res = darklor::PushKernelStateDetailed(kv_path.c_str(), (dir + "/no_such_ctl").c_str());
    Check(!missing_res.ok && missing_res.ctl_missing && missing_res.stage == "open_ctl",
          "PushKernelStateDetailed parses v3 fields and detects missing ctl node");
    Check(darklor::AtomicWriteFile(fake_ctl, "", 0600), "create dummy regular file as fake ctl");
    const auto enotty_res = darklor::PushKernelStateDetailed(kv_path.c_str(), fake_ctl.c_str());
    Check(!enotty_res.ok && !enotty_res.ctl_missing && enotty_res.err_no == ENOTTY,
          "PushKernelStateDetailed attempts v3 ioctl then v2 fallback and reports ENOTTY honestly");

    // 4. KeyboxMeta (0644) tracking across O=TEE vs O=StrongBox PEM DER certs & CLEAR_KEYBOX.
    // Base64 of `\x06\x03\x55\x04\x0a\x13\x09StrongBox` (16 B) = "BgNVBAoTCVN0cm9uZ0JveA=="
    // Base64 of `\x06\x03\x55\x04\x0a\x13\x03TEE` (10 B)       = "BgNVBAoTA1RFRQ=="
    const std::string tee_xml =
        "<AndroidAttestation><Certificate>-----BEGIN CERTIFICATE-----\nBgNVBAoTA1RFRQ==\n-----END CERTIFICATE-----</Certificate></AndroidAttestation>";
    const std::string sb_xml =
        "<AndroidAttestation><Certificate>-----BEGIN CERTIFICATE-----\nBgNVBAoTCVN0cm9uZ0JveA==\n-----END CERTIFICATE-----</Certificate></AndroidAttestation>";
    Check(!darklor::KeyboxXmlHasStrongBoxCert(tee_xml), "O=TEE PEM cert detected as non-StrongBox");
    Check(darklor::KeyboxXmlHasStrongBoxCert(sb_xml), "O=StrongBox PEM cert detected as StrongBox");

    darklor::RpcRequest set_tee{"kb1", "SET_KEYBOX", {}, std::vector<uint8_t>(tee_xml.begin(), tee_xml.end())};
    const auto r_tee = session.Dispatch(set_tee);
    Check(r_tee.ok && r_tee.data.at("strongbox") == "false", "SET_KEYBOX TEE reports strongbox=false");
    Check(ReadTextFile(dir + "/keybox.meta") == "strongbox=0\n", "keybox.meta records strongbox=0 for TEE keybox");
    struct stat st_meta{};
    Check(::stat((dir + "/keybox.meta").c_str(), &st_meta) == 0 && (st_meta.st_mode & 0777) == 0644,
          "keybox.meta has 0644 permissions for system_server UID 1000 readability");

    darklor::RpcRequest set_sb{"kb2", "SET_KEYBOX", {}, std::vector<uint8_t>(sb_xml.begin(), sb_xml.end())};
    const auto r_sb = session.Dispatch(set_sb);
    Check(r_sb.ok && r_sb.data.at("strongbox") == "true", "SET_KEYBOX StrongBox reports strongbox=true");
    Check(ReadTextFile(dir + "/keybox.meta") == "strongbox=1\n", "keybox.meta records strongbox=1 for StrongBox keybox");

    const auto r_clr = session.Dispatch(darklor::RpcRequest{"kb3", "CLEAR_KEYBOX", {}, {}});
    Check(r_clr.ok && !PathExists(dir + "/keybox.meta"), "CLEAR_KEYBOX removes keybox.meta");

    CleanupSandboxDir(dir);
}

void TestLargeStreamFrameRoundTripAndSetKeyboxPurgeIds() {
    // 1. Regression: >1 MiB (kRpcMaxHeaderBytes) stream frames must round-trip cleanly via Encode/Decode.
    darklor::RpcRequest big_req;
    big_req.id = "big1";
    big_req.cmd = "RESTORE_STREAM";
    big_req.stream.assign(2U * 1024U * 1024U + 123U, 0x5AU);
    const auto enc_req = darklor::EncodeRequest(big_req);
    const auto dec_req = darklor::DecodeRequest(enc_req);
    Check(dec_req.has_value() && dec_req->cmd == "RESTORE_STREAM" &&
              dec_req->stream.size() == big_req.stream.size() &&
              dec_req->stream.front() == 0x5AU && dec_req->stream.back() == 0x5AU,
          "DecodeRequest accepts >1 MiB stream frame");

    darklor::RpcResponse big_resp;
    big_resp.id = "big2";
    big_resp.ok = true;
    big_resp.data["format"] = "darklor-v1";
    big_resp.stream.assign(2U * 1024U * 1024U + 7U, 0xA5U);
    const auto enc_resp = darklor::EncodeResponse(big_resp);
    const auto dec_resp = darklor::DecodeResponse(enc_resp);
    Check(dec_resp.has_value() && dec_resp->ok &&
              dec_resp->data.at("format") == "darklor-v1" &&
              dec_resp->stream.size() == big_resp.stream.size(),
          "DecodeResponse accepts >1 MiB stream frame");

    // Header-only buffer with nonzero stream_bytes still fails DecodeRequest until stream arrives.
    const std::string partial_hdr = "{\"id\":\"p1\",\"cmd\":\"RESTORE_STREAM\",\"payload\":{},\"stream_bytes\":2097275}";
    std::vector<uint8_t> partial_frame(4 + partial_hdr.size());
    const uint32_t plen = static_cast<uint32_t>(partial_hdr.size());
    partial_frame[0] = static_cast<uint8_t>((plen >> 24U) & 0xffU);
    partial_frame[1] = static_cast<uint8_t>((plen >> 16U) & 0xffU);
    partial_frame[2] = static_cast<uint8_t>((plen >> 8U) & 0xffU);
    partial_frame[3] = static_cast<uint8_t>(plen & 0xffU);
    std::memcpy(partial_frame.data() + 4, partial_hdr.data(), partial_hdr.size());
    Check(!darklor::DecodeRequest(partial_frame).has_value(),
          "DecodeRequest rejects header-only frame with nonzero stream_bytes");

    // 2. SET_KEYBOX optional purge_ids validation and persistence.
    const std::string dir = MakeSandboxDir("kb_purge_ids");
    const std::string secret(64, 'j');
    darklor::RpcSessionOptions opts;
    opts.cache_dir = dir;
    darklor::RpcSession session(secret, opts);
    Authenticate(session, secret);

    const std::string kb = "<AndroidAttestation><NumberOfKeyboxes>1</NumberOfKeyboxes></AndroidAttestation>";
    const std::vector<uint8_t> kb_bytes(kb.begin(), kb.end());
    const auto bad = session.Dispatch(darklor::RpcRequest{
        "kb_bad", "SET_KEYBOX", {{"purge_ids", "12;rm"}}, kb_bytes});
    Check(!bad.ok && bad.error_code == "ERR_BAD_PAYLOAD", "SET_KEYBOX rejects invalid purge_ids");

    const auto good = session.Dispatch(darklor::RpcRequest{
        "kb_ok", "SET_KEYBOX", {{"purge_ids", "12,34"}}, kb_bytes});
    Check(good.ok && ReadTextFile(dir + "/ks/pending_attest_purge") == "purge_ids=12,34\n",
          "SET_KEYBOX writes purge_ids directive to pending_attest_purge");

    CleanupSandboxDir(dir);
}

void TestStderrCaptureAndReadonlyDeRestoreRetry() {
    // 1. RunArgvWithTimeout must capture child STDERR alongside STDOUT.
    const char* sh_bin = ::access("/bin/sh", X_OK) == 0 ? "/bin/sh" : "/usr/bin/sh";
    if (::access(sh_bin, X_OK) == 0) {
        const auto err_res = darklor::RunArgvWithTimeout(
            {sh_bin, "-c", "echo darklor-stderr-probe >&2; exit 2"}, 2000, true);
        Check(err_res.launched && !err_res.ok && err_res.exit_code == 2 &&
                  err_res.stdout_data.find("darklor-stderr-probe") != std::string::npos,
              "RunArgvWithTimeout captures child stderr into stdout_data");
    }

    // 2. RestoreDirectory clears 0400/0500 read-only DE trees and retries transient restorecon after force-stop.
    const std::string base = MakeSandboxDir("ro_de_restore");
    const std::string root_dir = base + "/root";
    const std::string cache_dir = base + "/cache";
    auto mkpath = [](const std::string& p) {
        std::string cur;
        for (size_t i = 0; i < p.size(); ++i) {
            cur.push_back(p[i]);
            if (p[i] == '/' && cur.size() > 1) {
                (void)::mkdir(cur.c_str(), 0755);
            }
        }
        (void)::mkdir(p.c_str(), 0755);
    };
    mkpath(cache_dir);
    mkpath(root_dir + "/data/system");
    mkpath(root_dir + "/data/user/0/com.demo.social/files");
    mkpath(root_dir + "/data/user_de/0/com.demo.social/app_chimera");
    mkpath(root_dir + "/data/data/com.demo.social");

    const std::string pkg_line = "com.demo.social 10123 0 /data/user/0/com.demo.social\n";
    Check(darklor::AtomicWriteFile(root_dir + "/data/system/packages.list", pkg_line, 0644),
          "write packages.list for readonly DE test");
    Check(darklor::AtomicWriteFile(cache_dir + "/profile.kv",
                                   darklor::SerializeProfileKv({{"BUILD_MODEL", "2602DPT53G"}}), 0644),
          "write profile.kv for readonly DE test");
    Check(darklor::AtomicWriteFile(root_dir + "/data/user/0/com.demo.social/files/ok.txt", "clean\n", 0600),
          "seed user_0 data for readonly DE test");

    const char* host_tar = ::access("/bin/tar", X_OK) == 0 ? "/bin/tar" : "/usr/bin/tar";
    darklor::BackupEnvOptions pack_env;
    pack_env.root_dir = root_dir;
    pack_env.packages_list_path = root_dir + "/data/system/packages.list";
    pack_env.tar_bin = host_tar;
    pack_env.am_bin = "/mock/bin/am";
    pack_env.process_runner.run = [&](const std::vector<std::string>& argv, int timeout_ms, bool capture) {
        if (!argv.empty() && argv[0] == "/mock/bin/am") {
            darklor::CommandResult r;
            r.launched = true;
            r.ok = true;
            r.exit_code = 0;
            return r;
        }
        return darklor::RunArgvWithTimeout(argv, timeout_ms, capture);
    };
    std::vector<uint8_t> archive;
    std::string sha_hex, err, detail;
    size_t file_count = 0;
    Check(darklor::BackupStream::PackDirectory(cache_dir, &archive, &sha_hex, &file_count, &err,
                                               "com.demo.social", pack_env),
          "PackDirectory creates valid archive for readonly DE test");

    // Seed read-only DE subdirs/files mimicking GmsCore app_chimera 0400/0500 state before restore.
    const std::string ro_dir = root_dir + "/data/user_de/0/com.demo.social/app_chimera";
    const std::string ro_file = ro_dir + "/current_features.fb";
    Check(darklor::AtomicWriteFile(ro_file, "stale-readonly\n", 0400), "seed 0400 DE file");
    Check(::chmod(ro_dir.c_str(), 0500) == 0, "chmod 0500 DE subdir");

    int restorecon_ce_calls = 0;
    int force_stops = 0;
    bool saw_tar_xzomf = false;
    darklor::BackupEnvOptions rest_env = pack_env;
    rest_env.am_bin = "/mock/bin/am";
    rest_env.restorecon_bin = "/mock/bin/restorecon";
    rest_env.process_runner.run = [&](const std::vector<std::string>& argv, int timeout_ms, bool capture) {
        darklor::CommandResult res;
        res.launched = true;
        if (!argv.empty() && argv[0] == "/mock/bin/am") {
            ++force_stops;
            res.ok = true;
            res.exit_code = 0;
            return res;
        }
        if (!argv.empty() && argv[0] == "/mock/bin/restorecon") {
            const bool is_ce = argv.size() >= 3 && argv[2].find("/data/data/") != std::string::npos;
            if (is_ce) {
                ++restorecon_ce_calls;
                if (restorecon_ce_calls == 1) {
                    res.ok = false;
                    res.exit_code = 1;
                    res.stdout_data = "transient ENOENT";
                    return res;
                }
            }
            res.ok = true;
            res.exit_code = 0;
            return res;
        }
        const char* tar_path = ::access("/bin/tar", X_OK) == 0 ? "/bin/tar" : "/usr/bin/tar";
        std::vector<std::string> real_argv = argv;
        if (!real_argv.empty()) real_argv[0] = tar_path;
        if (real_argv.size() >= 2 && real_argv[1] == "-xzomf") {
            saw_tar_xzomf = true;
        }
        return darklor::RunArgvWithTimeout(real_argv, timeout_ms, capture);
    };

    const bool ok = darklor::BackupStream::RestoreDirectory(
        cache_dir, archive, &sha_hex, &err, rest_env, &detail);
    struct stat st_ro{};
    Check(ok && ::lstat(ro_file.c_str(), &st_ro) != 0,
          "RestoreDirectory clears 0400/0500 DE entries and recovers from transient restorecon error");
    Check(restorecon_ce_calls == 2 && force_stops >= 3,
          "RestoreDirectory re-runs am force-stop and retries restorecon once before failing");
    Check(saw_tar_xzomf, "RestoreDirectory extracts archives with -xzomf");

    (void)::chmod(ro_dir.c_str(), 0700);
    CleanupSandboxDir(base);
}

void TestSetAndReadTraceDgLifecycle() {
    const std::string base = MakeSandboxDir("trace_dg");
    const std::string pkg_list = base + "/packages.list";
    const std::string secret(64, 'k');
    Check(darklor::AtomicWriteFile(
              pkg_list,
              "com.google.android.gms 10123 0 /data/user/0/com.google.android.gms\n"
              "com.google.android.apps.subscriptions.red 10245 0 /data/user/0/com.google.android.apps.subscriptions.red\n",
              0644),
          "write sandbox packages.list for TRACE_DG test");
    Check(darklor::AtomicWriteFile(base + "/profile.kv",
                                   darklor::SerializeProfileKv({{"BUILD_MODEL", "2602DPT53G"}}), 0644),
          "seed sandbox profile.kv for TRACE_DG test");

    bool saw_enable = false;
    bool saw_clear = false;
    std::vector<uint32_t> saw_uids;
    std::string trace_payload = "[100] uid=10123 app=10123 pid=900 comm=gms OPEN ret=3 /dev/null\n";

    darklor::RpcSessionOptions opts;
    opts.cache_dir = base;
    opts.packages_list_path = pkg_list;
    opts.trace_cfg_setter = [&](const std::string& /*ctl*/, bool enable, bool clear,
                                const std::vector<uint32_t>& uids, bool* unsup) {
        if (unsup != nullptr) *unsup = false;
        saw_enable = enable;
        saw_clear = clear;
        saw_uids = uids;
        return true;
    };
    opts.trace_reader = [&](const std::string& /*ctl*/, bool consume, uint32_t max_bytes,
                            std::vector<uint8_t>* out, uint32_t* dropped, bool* unsup) {
        if (unsup != nullptr) *unsup = false;
        if (dropped != nullptr) *dropped = 2;
        if (!consume || max_bytes < trace_payload.size()) return false;
        out->assign(trace_payload.begin(), trace_payload.end());
        return true;
    };

    darklor::RpcSession session(secret, opts);
    Authenticate(session, secret);

    const auto bad_en = session.Dispatch(darklor::RpcRequest{"t1", "SET_TRACE_DG", {{"enable", "maybe"}}, {}});
    Check(!bad_en.ok && bad_en.error_code == "ERR_BAD_PAYLOAD", "SET_TRACE_DG rejects invalid enable");

    const auto bad_pkg = session.Dispatch(darklor::RpcRequest{
        "t2", "SET_TRACE_DG", {{"enable", "1"}, {"packages", "bad;pkg"}}, {}});
    Check(!bad_pkg.ok && bad_pkg.error_code == "ERR_BAD_PAYLOAD", "SET_TRACE_DG rejects invalid packages");

    const auto on_resp = session.Dispatch(darklor::RpcRequest{
        "t3",
        "SET_TRACE_DG",
        {{"enable", "1"}, {"packages", "com.google.android.gms,com.google.android.apps.subscriptions.red"}},
        {}});
    const auto kv_after_on = darklor::ParseAndVerifyProfileKv(ReadTextFile(base + "/profile.kv"));
    Check(on_resp.ok && on_resp.data.at("enabled") == "true" && on_resp.data.at("uids") == "10123,10245",
          "SET_TRACE_DG resolves UIDs and persists TRACE_DG=1");
    Check(saw_enable && saw_clear && saw_uids.size() == 2 &&
              kv_after_on.has_value() && kv_after_on->at("TRACE_DG") == "1",
          "SET_TRACE_DG pushes kernel config and updates SHA256-verified profile.kv");

    const auto bad_max = session.Dispatch(darklor::RpcRequest{"t4", "READ_TRACE_DG", {{"max_bytes", "0"}}, {}});
    Check(!bad_max.ok && bad_max.error_code == "ERR_BAD_PAYLOAD", "READ_TRACE_DG rejects max_bytes=0");

    const auto read_resp = session.Dispatch(darklor::RpcRequest{"t5", "READ_TRACE_DG", {{"consume", "1"}}, {}});
    const auto roundtrip = darklor::DecodeResponse(darklor::EncodeResponse(read_resp));
    Check(roundtrip.has_value() && roundtrip->ok && roundtrip->data.at("dropped") == "2" &&
              std::string(roundtrip->stream.begin(), roundtrip->stream.end()) == trace_payload,
          "READ_TRACE_DG streams ringbuffer output cleanly");

    const auto off_resp = session.Dispatch(darklor::RpcRequest{"t6", "SET_TRACE_DG", {{"enable", "0"}}, {}});
    const auto kv_after_off = darklor::ParseAndVerifyProfileKv(ReadTextFile(base + "/profile.kv"));
    Check(off_resp.ok && !saw_enable && kv_after_off.has_value() && kv_after_off->at("TRACE_DG") == "0",
          "SET_TRACE_DG cleanly disables tracing and resets TRACE_DG=0");

    CleanupSandboxDir(base);
}

}  // namespace

int main() {
    TestRpcMultiKeyPayloadAndResponseRoundTrip();
    TestProxyYamlGenerationAndValidation();
    TestSetProxyAndClearProxyLifecycleAndRollback();
    TestHotUpdateSimAndLocationAndBattery();
    TestRunSelfAuditRealOutputAndHonestErrors();
    TestBackupAndRestoreFailClosed();
    TestDaemonPolishFixes();
    TestRealProcessExecSubprocessControls();
    TestSetAndClearKeyboxLifecycle();
    TestRuntimeProfileSettingsPersistenceAndSafety();
    TestStandardResetListIncludesGoogleOneAndNoContentCliAvc();
    TestFullAppDataBackupAndRestorePreservesLibSymlinkAndChecksExitCodes();
    TestWipeCleanExecutionFactoryResetDiscoveryAndKStateV3();
    TestLargeStreamFrameRoundTripAndSetKeyboxPurgeIds();
    TestStderrCaptureAndReadonlyDeRestoreRetry();
    TestSetAndReadTraceDgLifecycle();
    if (g_failures == 0) {
        std::cout << "test_daemon_ops: all tests passed\n";
        return EXIT_SUCCESS;
    }
    return EXIT_FAILURE;
}
