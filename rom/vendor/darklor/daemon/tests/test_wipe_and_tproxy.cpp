#include "darklor/backup_stream.h"
#include "darklor/darklor_num.h"
#include "darklor/profile_kv.h"
#include "darklor/rpc_protocol.h"
#include "darklor/tproxy_manager.h"
#include "darklor/wipe_engine.h"

#include <algorithm>
#include <cerrno>
#include <cstdlib>
#include <fcntl.h>
#include <iostream>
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

bool Contains(const std::vector<std::string>& items, const std::string& needle) {
    return std::any_of(items.begin(), items.end(), [&](const std::string& s) { return s.find(needle) != std::string::npos; });
}

bool ContainsForbiddenPath(const std::vector<std::string>& items) {
    return std::any_of(items.begin(), items.end(), [](const std::string& s) {
        return darklor::IsForbiddenTarget(s);
    });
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

bool MakeDirs(const std::string& path) {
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

bool WriteDummyFile(const std::string& path, const std::string& body = "x") {
    const size_t slash = path.rfind('/');
    if (slash != std::string::npos && !MakeDirs(path.substr(0, slash))) {
        return false;
    }
    const int fd = ::open(path.c_str(), O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC, 0644);
    if (fd < 0) return false;
    const ssize_t n = ::write(fd, body.data(), body.size());
    ::close(fd);
    return n == static_cast<ssize_t>(body.size());
}

bool PathExists(const std::string& path) {
    struct stat st{};
    return ::lstat(path.c_str(), &st) == 0;
}

bool IsDir(const std::string& path) {
    struct stat st{};
    return ::lstat(path.c_str(), &st) == 0 && S_ISDIR(st.st_mode);
}

void TestStandardWipePreservesKeystoreAndTargetsOnlySafeStateAndPackages() {
    darklor::WipeSpec spec;
    spec.mode = "standard";
    spec.exempt_packages = {"com.android.adbkeyboard", "com.darklor.audit"};
    spec.wipe_packages = {"com.target.app"};
    spec.uninstall_packages = {"com.remove.app"};
    spec.wipe_sdcard_dotfiles = true;
    spec.wipe_sdcard_all = false;

    const auto plan = darklor::BuildWipePlan(spec, {"com.target.app", "com.android.adbkeyboard", "com.darklor.audit"});
    Check(!Contains(plan, "/data/misc/keystore/persistent.sqlite*"), "standard wipe preserves Android 13 Keystore2 DB");
    Check(!Contains(plan, "/data/data/"), "standard wipe never emits direct /data/data rm");
    Check(!Contains(plan, "/data/user_de/"), "standard wipe never emits direct /data/user_de rm");
    Check(Contains(plan, "com.google.android.gms"), "standard wipe clears GMS");
    Check(Contains(plan, "com.google.android.gsf"), "standard wipe clears GSF");
    Check(Contains(plan, "com.google.android.gsf.login"), "standard wipe clears GSF login");
    Check(Contains(plan, "com.android.vending"), "standard wipe clears Vending");
    Check(Contains(plan, "com.google.android.apps.subscriptions.red"), "standard wipe clears Google One");
    Check(Contains(plan, "com.android.providers.media"), "standard wipe resets MediaStore DB");
    Check(Contains(plan, "com.google.android.adservices.api"), "standard wipe clears AdServices GAID");
    Check(Contains(plan, "com.android.chrome"), "standard wipe clears Chrome");
    Check(Contains(plan, "/sdcard/.utdid"), "standard wipe removes .utdid tracker");
    Check(Contains(plan, "/sdcard/.DataStorage"), "standard wipe removes .DataStorage tracker");
    Check(Contains(plan, "pm clear com.target.app"), "explicit package wipe included");
    Check(Contains(plan, "pm uninstall com.remove.app"), "explicit uninstall included");
    Check(!Contains(plan, "pm clear com.android.adbkeyboard"), "ADBKeyboard exempt");
    Check(!Contains(plan, "pm clear com.darklor.audit"), "audit app exempt");
    Check(!ContainsForbiddenPath(plan), "wipe plan never targets EFS/CPEFS/system/vendor/FBE roots");
}

void TestFactoryResetWipesAll3pExceptExempt() {
    darklor::WipeSpec spec;
    spec.mode = "factory_reset";
    spec.exempt_packages = {"com.android.adbkeyboard", "com.darklor.audit"};
    spec.wipe_sdcard_all = true;
    const auto plan = darklor::BuildWipePlan(spec, {"com.a", "com.b", "com.android.adbkeyboard"});
    Check(Contains(plan, "/data/misc/keystore/persistent.sqlite*"), "factory_reset clears Keystore2 DB");
    Check(Contains(plan, "pm uninstall com.a"), "factory reset removes third-party app A");
    Check(Contains(plan, "pm uninstall com.b"), "factory reset removes third-party app B");
    Check(!Contains(plan, "pm uninstall com.android.adbkeyboard"), "factory reset preserves exempt helper");
    Check(Contains(plan, "/sdcard/*"), "factory reset clears sdcard");
    Check(!ContainsForbiddenPath(plan), "factory reset never targets forbidden paths");
}

void TestWipeForbiddenGuardsProtectUserRootsAndVendor() {
    Check(darklor::IsForbiddenTarget("/data/user/0"), "protects /data/user/0");
    Check(darklor::IsForbiddenTarget("/data/user_de/0"), "protects /data/user_de/0");
    Check(darklor::IsForbiddenTarget("/data/vendor/mcRegistry"), "protects /data/vendor/mcRegistry");
    Check(darklor::IsForbiddenTarget("/data/property/persistent_properties"), "protects /data/property/persistent_properties");
    Check(darklor::IsForbiddenTarget("/data/data/"), "protects /data/data/");
    Check(darklor::IsForbiddenTarget("/data/app/base.apk"), "protects /data/app");
    Check(darklor::IsForbiddenTarget("/data/system"), "protects /data/system root");
    Check(darklor::IsForbiddenTarget("/data/system/*"), "protects /data/system/* wildcard");
    Check(darklor::IsForbiddenTarget("/data/misc/keystore"), "protects /data/misc/keystore dir");
    Check(darklor::IsForbiddenTarget("/data/system/dropbox/../../user/0"), "rejects .. traversal");
    Check(darklor::IsForbiddenTarget("/mnt/vendor/efs/imei"), "protects /mnt/vendor/efs");
    Check(darklor::IsForbiddenTarget("/mnt/vendor/cpefs"), "protects /mnt/vendor/cpefs");
    Check(!darklor::IsForbiddenTarget("/data/system/dropbox"), "allows safe /data/system/dropbox");
    Check(!darklor::IsForbiddenTarget("/data/system/procstats"), "allows safe /data/system/procstats");
    Check(!darklor::IsForbiddenTarget("/data/system/netstats"), "allows safe /data/system/netstats");
    Check(!darklor::IsForbiddenTarget("/data/system/usagestats"), "allows safe /data/system/usagestats");
    Check(!darklor::IsForbiddenTarget("/data/system/sync"), "allows safe /data/system/sync");
    Check(!darklor::IsForbiddenTarget("/sdcard/.utdid"), "allows safe /sdcard/.utdid");
}

void TestRpcApplyAndRebootNeverWipesFbeOrSystemRoots() {
#ifdef DARKLOR_DAEMON_SRC_DIR
    const std::string rpc_path = std::string(DARKLOR_DAEMON_SRC_DIR) + "/src/rpc_protocol.cpp";
#else
    const std::string rpc_path = "src/rpc_protocol.cpp";
#endif
    const std::string src = ReadTextFile(rpc_path);
    Check(!src.empty(), "rpc_protocol.cpp readable for invariant verification");
    if (src.empty()) return;

    Check(src.find("kDataWipePrefixes") == std::string::npos, "kDataWipePrefixes removed");
    Check(src.find("/data/user/") == std::string::npos, "no /data/user/ wildcard wipe");
    Check(src.find("/data/user_de/") == std::string::npos, "no /data/user_de/ wildcard wipe");
    Check(src.find("/data/data/") == std::string::npos, "no /data/data/ wildcard wipe");
    Check(src.find("/data/vendor/") == std::string::npos, "no /data/vendor/ wildcard wipe");
    Check(src.find("/data/property/") == std::string::npos, "no /data/property/ wildcard wipe");
    Check(src.find("/data/app/") == std::string::npos, "no /data/app/ wildcard wipe");
    Check(src.find("::system(") == std::string::npos, "no ::system() shell execution in rpc_protocol.cpp");
    Check(src.find("ExecuteWipePlan") != std::string::npos, "APPLY_AND_REBOOT calls ExecuteWipePlan");

    const size_t apply_pos = src.find("request.cmd == \"APPLY_AND_REBOOT\"");
    const size_t sync_pos = src.find("::sync()", apply_pos == std::string::npos ? 0 : apply_pos);
    const size_t usleep_pos = src.find("::usleep(250000)", sync_pos == std::string::npos ? 0 : sync_pos);
    const size_t reboot_pos = src.find("TriggerReboot()", usleep_pos == std::string::npos ? 0 : usleep_pos);
    Check(apply_pos != std::string::npos && sync_pos != std::string::npos &&
              usleep_pos != std::string::npos && reboot_pos != std::string::npos &&
              apply_pos < sync_pos && sync_pos < usleep_pos && usleep_pos < reboot_pos,
          "APPLY_AND_REBOOT calls ::sync() and ::usleep(250000) before TriggerReboot()");
    Check(src.find(".pending_sys_wipe") != std::string::npos, "writes .pending_sys_wipe marker");
    Check(src.find("ks/pending_wipe") != std::string::npos, "writes ks/pending_wipe marker");
    Check(src.find("0644") != std::string::npos, "shared profile/keybox/pif/marker readable by privileged readers");
    Check(src.find("timezone_applied") != std::string::npos && src.find("locale_preserved") != std::string::npos,
          "surfaces timezone_applied and locale_preserved");
    Check(src.find("persist.sys.locale") == std::string::npos && src.find("locale_applied") == std::string::npos,
          "never mutates persist.sys.locale so system UI language stays user default");
    Check(src.find("failed_actions") != std::string::npos && src.find("pending_boot_wipe") != std::string::npos,
          "surfaces failed_actions and pending_boot_wipe");

#ifdef DARKLOR_DAEMON_SRC_DIR
    const std::string main_src = ReadTextFile(std::string(DARKLOR_DAEMON_SRC_DIR) + "/src/main.cpp");
    const std::string wipe_src = ReadTextFile(std::string(DARKLOR_DAEMON_SRC_DIR) + "/src/wipe_engine.cpp");
#else
    const std::string main_src = ReadTextFile("src/main.cpp");
    const std::string wipe_src = ReadTextFile("src/wipe_engine.cpp");
#endif
    Check(main_src.find("FD_CLOEXEC") != std::string::npos, "main.cpp sets FD_CLOEXEC on inherited socket");
    Check(wipe_src.find("::execv(exe_path, argv)") != std::string::npos, "wipe_engine uses execv without PATH lookup");
    Check(wipe_src.find("SIGKILL") != std::string::npos, "wipe_engine kills timed-out pm child");
    Check(wipe_src.find("const bool run_sys_dir_wipes = !root_prefix.empty();") != std::string::npos,
          "wipe_engine gates Android runtime /data/system & keystore unlinks cleanly to init/keystore2");
}

void TestExecuteWipePlanPreservesFbeMountRootsAndCleansTelemetry() {
    const std::string root = "/tmp/darklor_wipe_sandbox_" + darklor::U64ToString(static_cast<unsigned long long>(::getpid()));
    darklor::RemoveTreeContentsOnly(root);
    ::rmdir(root.c_str());

    Check(MakeDirs(root + "/data/user/0"), "create sandbox user/0");
    Check(MakeDirs(root + "/data/user_de/0"), "create sandbox user_de/0");
    Check(MakeDirs(root + "/data/data/com.android.settings"), "create sandbox system app data");
    Check(MakeDirs(root + "/data/vendor/mcRegistry"), "create sandbox vendor mcRegistry");
    Check(MakeDirs(root + "/data/property"), "create sandbox property");
    Check(MakeDirs(root + "/data/app/com.example"), "create sandbox app");
    Check(MakeDirs(root + "/data/system/dropbox"), "create sandbox dropbox");
    Check(MakeDirs(root + "/data/system/procstats"), "create sandbox procstats");
    Check(MakeDirs(root + "/data/system/netstats"), "create sandbox netstats");
    Check(MakeDirs(root + "/data/system/usagestats/0"), "create sandbox usagestats");
    Check(MakeDirs(root + "/data/system/sync"), "create sandbox sync");
    Check(MakeDirs(root + "/data/system/users/0"), "create sandbox users/0");
    Check(MakeDirs(root + "/data/misc/keystore"), "create sandbox keystore");
    Check(MakeDirs(root + "/sdcard/DCIM"), "create sandbox sdcard DCIM");

    Check(WriteDummyFile(root + "/data/user/0/keep.txt"), "seed user/0");
    Check(WriteDummyFile(root + "/data/user/0/com.target.shop/shared_prefs/auth.xml"), "seed surviving 3p prefs");
    Check(WriteDummyFile(root + "/data/user/0/com.target.shop/app_webview/Default/Cookies"), "seed surviving 3p webview cookies");
    Check(WriteDummyFile(root + "/data/user_de/0/keep.txt"), "seed user_de/0");
    Check(WriteDummyFile(root + "/data/data/com.android.settings/keep.txt"), "seed settings");
    Check(WriteDummyFile(root + "/data/vendor/mcRegistry/00000000.tlbin"), "seed mcRegistry");
    Check(WriteDummyFile(root + "/data/property/persistent_properties"), "seed persistent_properties");
    Check(WriteDummyFile(root + "/data/app/com.example/base.apk"), "seed apk");
    Check(WriteDummyFile(root + "/data/system/packages.xml"), "seed packages.xml");
    Check(WriteDummyFile(root + "/data/system/users/0.xml"), "seed users/0.xml");
    Check(WriteDummyFile(root + "/data/misc/keystore/persistent.sqlite"), "seed keystore sqlite");

    Check(WriteDummyFile(root + "/data/system/dropbox/crash@1.txt"), "seed dropbox");
    Check(WriteDummyFile(root + "/data/system/procstats/state.bin"), "seed procstats");
    Check(WriteDummyFile(root + "/data/system/netstats/xt.bin"), "seed netstats");
    Check(WriteDummyFile(root + "/data/system/usagestats/0/daily.bin"), "seed usagestats");
    Check(WriteDummyFile(root + "/data/system/sync/accounts.xml"), "seed sync");
    Check(WriteDummyFile(root + "/data/system/batterystats.bin"), "seed batterystats");
    Check(WriteDummyFile(root + "/data/system/users/0/accounts_ce.db"), "seed accounts_ce");
    Check(WriteDummyFile(root + "/data/system/users/0/accounts_de.db-wal"), "seed accounts_de-wal");
    Check(WriteDummyFile(root + "/sdcard/.utdid"), "seed .utdid");
    Check(WriteDummyFile(root + "/sdcard/.DataStorage/id.dat"), "seed .DataStorage");
    Check(WriteDummyFile(root + "/sdcard/.facebook_cache/f.bin"), "seed .facebook");
    Check(WriteDummyFile(root + "/sdcard/.gs_fs0/x"), "seed .gs_fs0");
    Check(WriteDummyFile(root + "/sdcard/.probe_1"), "seed .probe");
    Check(WriteDummyFile(root + "/sdcard/DCIM/keep.jpg"), "seed user photo");

    // Symlink inside dropbox pointing to protected /data/user/0 must NOT traverse into user/0.
    Check(::symlink((root + "/data/user/0").c_str(), (root + "/data/system/dropbox/escape").c_str()) == 0,
          "seed symlink trap");

    darklor::WipeSpec spec;
    spec.mode = "standard";
    spec.wipe_sdcard_dotfiles = true;
    spec.wipe_sdcard_all = false;
    const auto res = darklor::ExecuteWipePlan(spec, {}, root);
    Check(res.wiped_paths > 0, "standard execute wiped telemetry paths");

    // Protected FBE, vendor, system, keystore2 (standard mode), and user media must survive.
    Check(PathExists(root + "/data/user/0/keep.txt"), "user/0 preserved");
    Check(PathExists(root + "/data/user/0/com.target.shop/shared_prefs/auth.xml"), "surviving 3p prefs preserved");
    Check(!PathExists(root + "/data/user/0/com.target.shop/app_webview/Default/Cookies"), "per-app app_webview cookies cleaned");
    Check(PathExists(root + "/data/user_de/0/keep.txt"), "user_de/0 preserved");
    Check(PathExists(root + "/data/data/com.android.settings/keep.txt"), "system app data preserved");
    Check(PathExists(root + "/data/vendor/mcRegistry/00000000.tlbin"), "mcRegistry preserved");
    Check(PathExists(root + "/data/property/persistent_properties"), "persistent_properties preserved");
    Check(PathExists(root + "/data/app/com.example/base.apk"), "data/app preserved");
    Check(PathExists(root + "/data/system/packages.xml"), "packages.xml preserved");
    Check(PathExists(root + "/data/system/users/0.xml"), "users/0.xml preserved");
    Check(PathExists(root + "/data/misc/keystore/persistent.sqlite"), "keystore2 preserved in standard mode");
    Check(PathExists(root + "/sdcard/DCIM/keep.jpg"), "user DCIM preserved in standard mode");

    // Telemetry files must be gone, while their parent dirs remain intact.
    Check(IsDir(root + "/data/system/dropbox") && !PathExists(root + "/data/system/dropbox/crash@1.txt"), "dropbox emptied, dir kept");
    Check(!PathExists(root + "/data/system/dropbox/escape"), "symlink trap unlinked without traversing");
    Check(IsDir(root + "/data/system/procstats") && !PathExists(root + "/data/system/procstats/state.bin"), "procstats emptied, dir kept");
    Check(IsDir(root + "/data/system/netstats") && !PathExists(root + "/data/system/netstats/xt.bin"), "netstats emptied, dir kept");
    Check(IsDir(root + "/data/system/usagestats") && !PathExists(root + "/data/system/usagestats/0/daily.bin"), "usagestats emptied, dir kept");
    Check(IsDir(root + "/data/system/sync") && !PathExists(root + "/data/system/sync/accounts.xml"), "sync emptied, dir kept");
    Check(!PathExists(root + "/data/system/batterystats.bin"), "batterystats removed");
    Check(!PathExists(root + "/data/system/users/0/accounts_ce.db"), "accounts_ce.db removed");
    Check(!PathExists(root + "/data/system/users/0/accounts_de.db-wal"), "accounts_de.db-wal removed");
    Check(!PathExists(root + "/sdcard/.utdid"), ".utdid removed");
    Check(!PathExists(root + "/sdcard/.DataStorage"), ".DataStorage removed");
    Check(!PathExists(root + "/sdcard/.facebook_cache"), ".facebook_cache removed");
    Check(!PathExists(root + "/sdcard/.gs_fs0"), ".gs_fs0 removed");
    Check(!PathExists(root + "/sdcard/.probe_1"), ".probe removed");

    // Deep mode may remove persistent.sqlite while still preserving FBE/vendor.
    darklor::WipeSpec deep_spec;
    deep_spec.mode = "deep";
    (void)darklor::ExecuteWipePlan(deep_spec, {}, root);
    Check(!PathExists(root + "/data/misc/keystore/persistent.sqlite"), "deep mode clears keystore2 sqlite");
    Check(PathExists(root + "/data/user/0/keep.txt"), "deep mode still preserves user/0");

    // Verify /sdcard symlink -> /data/media/0 (Android layout) cleans dotfiles cleanly.
    const std::string sym_root = root + "_sym";
    darklor::RemoveTreeContentsOnly(sym_root);
    ::rmdir(sym_root.c_str());
    Check(MakeDirs(sym_root + "/data/media/0"), "create symlink sandbox data/media/0");
    Check(::symlink((sym_root + "/data/media/0").c_str(), (sym_root + "/sdcard").c_str()) == 0,
          "create /sdcard -> /data/media/0 symlink");
    Check(WriteDummyFile(sym_root + "/data/media/0/.utdid"), "seed symlink .utdid");
    Check(WriteDummyFile(sym_root + "/data/media/0/.facebook_id"), "seed symlink .facebook_id");
    Check(WriteDummyFile(sym_root + "/data/media/0/photo.jpg"), "seed symlink user photo");
    (void)darklor::ExecuteWipePlan(spec, {}, sym_root);
    Check(PathExists(sym_root + "/sdcard"), "/sdcard symlink preserved");
    Check(IsDir(sym_root + "/data/media/0"), "media/0 dir preserved");
    Check(!PathExists(sym_root + "/data/media/0/.utdid"), "symlink .utdid removed");
    Check(!PathExists(sym_root + "/data/media/0/.facebook_id"), "symlink .facebook_id removed");
    Check(PathExists(sym_root + "/data/media/0/photo.jpg"), "symlink user photo preserved");
    darklor::RemoveTreeContentsOnly(sym_root);
    ::rmdir(sym_root.c_str());

    darklor::RemoveTreeContentsOnly(root);
    ::rmdir(root.c_str());
}

void TestPackageNameValidationRejectsShellInjection() {
    Check(darklor::IsValidPackageName("com.google.android.gms"), "valid GMS pkg");
    Check(darklor::IsValidPackageName("com.a_1.B2"), "valid alphanumeric underscore pkg");
    Check(!darklor::IsValidPackageName(""), "empty pkg rejected");
    Check(!darklor::IsValidPackageName("-rf"), "leading dash rejected");
    Check(!darklor::IsValidPackageName("com.a;rm -rf /"), "semicolon injection rejected");
    Check(!darklor::IsValidPackageName("com.a && id"), "shell && rejected");
    Check(!darklor::IsValidPackageName("com.a$(id)"), "command substitution rejected");
    Check(!darklor::IsValidPackageName("com.a/b"), "slash rejected");
    Check(!darklor::IsValidPackageName("com..a"), "double dot rejected");
    Check(!darklor::IsValidPackageName(".com.a"), "leading dot rejected");
}

void TestApplyAndRebootRejectsBadProfileAndProxyPayloads() {
    const std::string secret(64, 'c');
    darklor::RpcSession session(secret);
    const std::string nonce = session.IssueChallenge();
    Check(session.VerifyChallenge(darklor::ComputeHmacSha256Hex(secret, nonce)), "session authenticated");

    darklor::RpcRequest bad_kv;
    bad_kv.id = "r1";
    bad_kv.cmd = "APPLY_AND_REBOOT";
    bad_kv.payload["profile_kv"] = "BUILD_MODEL=Pixel\n";  // missing SHA256
    const auto r1 = session.Dispatch(bad_kv);
    Check(!r1.ok && r1.error_code == "ERR_BAD_PAYLOAD", "tampered profile_kv rejected");

    darklor::RpcRequest bad_proxy_action;
    bad_proxy_action.id = "r2";
    bad_proxy_action.cmd = "APPLY_AND_REBOOT";
    bad_proxy_action.payload["proxy_action"] = "drop_all";
    const auto r2 = session.Dispatch(bad_proxy_action);
    Check(!r2.ok && r2.error_code == "ERR_BAD_PAYLOAD", "invalid proxy_action rejected");

    darklor::RpcRequest bad_proxy_host;
    bad_proxy_host.id = "r3";
    bad_proxy_host.cmd = "APPLY_AND_REBOOT";
    bad_proxy_host.payload["proxy_action"] = "replace";
    bad_proxy_host.payload["scheme"] = "socks5";
    bad_proxy_host.payload["host"] = "1.2.3.4\nfail_closed=0";
    bad_proxy_host.payload["port"] = "1080";
    const auto r3 = session.Dispatch(bad_proxy_host);
    Check(!r3.ok && r3.error_code == "ERR_BAD_PAYLOAD", "newline injection in proxy host rejected");

    darklor::RpcRequest bad_proxy_port;
    bad_proxy_port.id = "r4";
    bad_proxy_port.cmd = "APPLY_AND_REBOOT";
    bad_proxy_port.payload["proxy_action"] = "replace";
    bad_proxy_port.payload["scheme"] = "socks5";
    bad_proxy_port.payload["host"] = "1.2.3.4";
    bad_proxy_port.payload["port"] = "70000";
    const auto r4 = session.Dispatch(bad_proxy_port);
    Check(!r4.ok && r4.error_code == "ERR_BAD_PAYLOAD", "out-of-range proxy port rejected");
}

void TestApplyAndRebootPreWriteValidationPreservesExistingProfileAndWritesPendingMarker() {
    const std::string cache_dir =
        "/tmp/darklor_rpc_cache_" + darklor::U64ToString(static_cast<unsigned long long>(::getpid()));
    darklor::RemoveTreeContentsOnly(cache_dir);
    ::rmdir(cache_dir.c_str());
    Check(MakeDirs(cache_dir), "create sandbox cache_dir");

    const std::string orig_kv = darklor::SerializeProfileKv({{"BUILD_MODEL", "OrigModel"}});
    const std::string new_kv = darklor::SerializeProfileKv({{"BUILD_MODEL", "NewModel"}});
    Check(darklor::AtomicWriteFile(cache_dir + "/profile.kv", orig_kv, 0640), "seed original profile.kv");
    Check(darklor::AtomicWriteFile(cache_dir + "/profile.json", "{\"orig\":1}", 0600), "seed original profile.json");

    const std::string secret(64, 'd');
    darklor::RpcSession session(secret, cache_dir);
    const std::string nonce = session.IssueChallenge();
    Check(session.VerifyChallenge(darklor::ComputeHmacSha256Hex(secret, nonce)), "sandbox session auth");

    // 1. Trailing garbage in port must fail BEFORE touching profile.kv / profile.json / proxy.conf / .pending_sys_wipe.
    darklor::RpcRequest bad_port;
    bad_port.id = "p1";
    bad_port.cmd = "APPLY_AND_REBOOT";
    bad_port.payload["profile_kv"] = new_kv;
    bad_port.payload["profile_json"] = "{\"new\":2}";
    bad_port.payload["proxy_action"] = "replace";
    bad_port.payload["scheme"] = "socks5";
    bad_port.payload["host"] = "203.0.113.5";
    bad_port.payload["port"] = "1080abc";
    const auto rp1 = session.Dispatch(bad_port);
    Check(!rp1.ok && rp1.error_code == "ERR_BAD_PAYLOAD", "trailing non-digits in port rejected");
    Check(ReadTextFile(cache_dir + "/profile.kv") == orig_kv, "rejected port preserves profile.kv");
    Check(ReadTextFile(cache_dir + "/profile.json") == "{\"orig\":1}", "rejected port preserves profile.json");
    Check(!PathExists(cache_dir + "/proxy.conf"), "rejected port writes no proxy.conf");
    Check(!PathExists(cache_dir + "/.pending_sys_wipe"), "rejected port writes no .pending_sys_wipe");

    // 2. Control character < 0x20 in host must fail BEFORE touching profile.kv.
    darklor::RpcRequest bad_ctrl = bad_port;
    bad_ctrl.id = "p2";
    bad_ctrl.payload["port"] = "1080";
    bad_ctrl.payload["host"] = std::string("203.0.113.5\x07");
    const auto rp2 = session.Dispatch(bad_ctrl);
    Check(!rp2.ok && rp2.error_code == "ERR_BAD_PAYLOAD", "control char < 0x20 in proxy host rejected");
    Check(ReadTextFile(cache_dir + "/profile.kv") == orig_kv, "rejected control char preserves profile.kv");

    // 3. Invalid wipe mode must fail BEFORE touching profile.kv.
    darklor::RpcRequest bad_mode;
    bad_mode.id = "p3";
    bad_mode.cmd = "APPLY_AND_REBOOT";
    bad_mode.payload["profile_kv"] = new_kv;
    bad_mode.payload["mode"] = "nuke_everything";
    const auto rp3 = session.Dispatch(bad_mode);
    Check(!rp3.ok && rp3.error_code == "ERR_BAD_PAYLOAD", "unknown wipe mode rejected");
    Check(ReadTextFile(cache_dir + "/profile.kv") == orig_kv, "rejected wipe mode preserves profile.kv");

    // 4. Valid standard APPLY_AND_REBOOT writes profile/proxy/.pending_sys_wipe and clears stale keystore marker.
    Check(MakeDirs(cache_dir + "/ks"), "create sandbox ks dir");
    Check(darklor::AtomicWriteFile(cache_dir + "/ks/pending_wipe", "1\n", 0644),
          "seed stale ks/pending_wipe");
    darklor::RpcRequest std_req = bad_port;
    std_req.id = "p4s";
    std_req.payload["port"] = "1080";
    std_req.payload["mode"] = "standard";
    const auto rps = session.Dispatch(std_req);
    Check(rps.ok, "valid standard APPLY_AND_REBOOT succeeds");
    Check(ReadTextFile(cache_dir + "/.pending_sys_wipe") == "standard\n",
          "standard APPLY_AND_REBOOT writes .pending_sys_wipe");
    Check(!PathExists(cache_dir + "/ks/pending_wipe"),
          "standard APPLY_AND_REBOOT removes stale ks/pending_wipe");
    Check(rps.data.count("pending_keystore_wipe") == 1 && rps.data.at("pending_keystore_wipe") == "false",
          "standard response reports pending_keystore_wipe=false");

    // 5. Valid deep APPLY_AND_REBOOT atomically writes profile.kv (0644), profile.json (0600),
    //    proxy.conf (0600), and ks/pending_wipe (0644 inside 0770 ks dir).
    darklor::RpcRequest ok_req = bad_port;
    ok_req.id = "p4";
    ok_req.payload["port"] = "1080";
    ok_req.payload["mode"] = "deep";
    const auto rp4 = session.Dispatch(ok_req);
    Check(rp4.ok, "valid APPLY_AND_REBOOT succeeds");
    Check(ReadTextFile(cache_dir + "/profile.kv") == new_kv, "valid APPLY_AND_REBOOT writes profile.kv");
    Check(ReadTextFile(cache_dir + "/profile.json") == "{\"new\":2}", "valid APPLY_AND_REBOOT writes profile.json");
    Check(ReadTextFile(cache_dir + "/proxy.conf").find("host=203.0.113.5") != std::string::npos,
          "valid APPLY_AND_REBOOT writes proxy.conf");
    Check(ReadTextFile(cache_dir + "/.pending_sys_wipe") == "deep\n",
          "valid APPLY_AND_REBOOT writes .pending_sys_wipe mode marker");
    Check(ReadTextFile(cache_dir + "/ks/pending_wipe") == "1\n",
          "deep APPLY_AND_REBOOT writes ks/pending_wipe marker");
    struct stat st_kv{};
    struct stat st_json{};
    struct stat st_proxy{};
    struct stat st_ks_dir{};
    struct stat st_ks_file{};
    Check(::lstat((cache_dir + "/profile.kv").c_str(), &st_kv) == 0 && (st_kv.st_mode & 0777) == 0644,
          "profile.kv written with mode 0644");
    Check(::lstat((cache_dir + "/profile.json").c_str(), &st_json) == 0 && (st_json.st_mode & 0777) == 0600,
          "profile.json written with mode 0600");
    Check(::lstat((cache_dir + "/proxy.conf").c_str(), &st_proxy) == 0 && (st_proxy.st_mode & 0777) == 0600,
          "proxy.conf written with mode 0600");
    Check(::lstat((cache_dir + "/ks").c_str(), &st_ks_dir) == 0 && (st_ks_dir.st_mode & 0777) == 0770,
          "ks marker dir has mode 0770");
    Check(::lstat((cache_dir + "/ks/pending_wipe").c_str(), &st_ks_file) == 0 && (st_ks_file.st_mode & 0777) == 0644,
          "ks/pending_wipe written with mode 0644");
    Check(rp4.data.count("pending_boot_wipe") == 1 && rp4.data.at("pending_boot_wipe") == "true",
          "response reports pending_boot_wipe=true");
    Check(rp4.data.count("pending_keystore_wipe") == 1 && rp4.data.at("pending_keystore_wipe") == "true",
          "deep response reports pending_keystore_wipe=true");
    Check(rp4.data.count("failed_actions") == 1, "response surfaces failed_actions");

    darklor::RemoveTreeContentsOnly(cache_dir);
    ::rmdir(cache_dir.c_str());
}

void TestRunCommandWithTimeoutKillsHungChild() {
    const char* true_bin = ::access("/bin/true", X_OK) == 0 ? "/bin/true" : "/usr/bin/true";
    char* const ok_argv[] = {const_cast<char*>(true_bin), nullptr};
    Check(darklor::RunCommandWithTimeout(true_bin, ok_argv, 2000), "fast binary succeeds under timeout");

    char missing_bin[] = "/nonexistent_darklor_pm_test_bin";
    char* const bad_argv[] = {missing_bin, nullptr};
    Check(!darklor::RunCommandWithTimeout(missing_bin, bad_argv, 2000), "missing binary fails immediately");

    const char* sleep_bin = ::access("/bin/sleep", X_OK) == 0 ? "/bin/sleep" : "/usr/bin/sleep";
    char arg_sec[] = "5";
    char* const sleep_argv[] = {const_cast<char*>(sleep_bin), arg_sec, nullptr};
    Check(!darklor::RunCommandWithTimeout(sleep_bin, sleep_argv, 120), "hung child killed by timeout");
}

void TestTproxyRulesBlockIpv6AndSwapFailClosedAtomic() {
    darklor::ProxySpec spec;
    spec.scheme = "socks5";
    spec.host = "203.0.113.10";
    spec.port = 1080;
    spec.user = "u";
    spec.pass = "p";
    spec.fail_closed = true;
    const auto rules = darklor::BuildTproxyRules(spec, 12345);
    Check(Contains(rules, "-t nat -A oem_darklor_dns -p udp --dport 53 -j REDIRECT --to-ports 12345"),
          "global netd/system DNS UDP 53 redirected");
    Check(Contains(rules, "-t nat -A oem_darklor_dns -p tcp --dport 53 -j REDIRECT --to-ports 12345"),
          "global netd/system DNS TCP 53 redirected");
    Check(Contains(rules, "! --gid-owner 2999 -j oem_darklor_dns"),
          "global DNS chain exempts GID 2999 tproxy worker");
    Check(Contains(rules, "-A oem_darklor_dns_blk -p tcp --dport 853 -j REJECT --reject-with tcp-reset"),
          "DoT TCP 853 rejected so netd falls back to tunneled :53");
    Check(Contains(rules, "-A oem_darklor_guard -d 10.99.0.0/16"),
          "permanent guard blocks app access to USB-Direct 10.99.0.0/16");
    Check(Contains(rules, "-A oem_darklor_guard -p tcp --dport 41935 -j REJECT"),
          "permanent guard blocks app access to darklord :41935");
    Check(Contains(rules, "-A oem_darklor_guard -p udp --dport 41936 -j REJECT"),
          "permanent guard blocks app access to discovery :41936");
    Check(Contains(rules, "--dport 12345 -m conntrack ! --ctstate DNAT -j REJECT"),
          "permanent guard blocks direct :12345 probes while permitting DNAT-redirected traffic");
    Check(Contains(rules, "-A oem_darklor_lan -d 192.168.0.0/16"),
          "RFC1918 LAN blocked for app UIDs while proxy active");
    Check(Contains(rules, "-t nat -A oem_darklor_nat -p tcp -j REDIRECT --to-ports 12345"), "NAT REDIRECT TCP rule uses local port");
    Check(Contains(rules, "-t nat -A oem_darklor_nat -p udp --dport 53 -j REDIRECT --to-ports 12345"), "NAT REDIRECT DNS UDP 53 rule uses local port");
    Check(Contains(rules, "-A oem_darklor_udp -p udp -j REJECT --reject-with icmp-port-unreachable"), "QUIC/WebRTC UDP rejected fast");
    Check(Contains(rules, "--uid-owner 10000-99999"), "proxy chains scoped to app UIDs");
    Check(Contains(rules, "127.0.0.0/8"), "loopback bypassed");
    Check(Contains(rules, "10.0.0.0/8") && Contains(rules, "192.168.0.0/16"), "LAN bypassed");
    Check(Contains(rules, "ip6tables-wrapper-1.0") && Contains(rules, "DROP"), "IPv6 app traffic dropped via wrapper");
    const auto failclosed = std::find_if(rules.begin(), rules.end(), [](const std::string& s) { return s.find("oem_darklor_fc") != std::string::npos && s.find("-F") != std::string::npos; });
    const auto redirect_rule = std::find_if(rules.begin(), rules.end(), [](const std::string& s) { return s.find("REDIRECT --to-ports 12345") != std::string::npos; });
    Check(redirect_rule != rules.end() && failclosed != rules.end() && failclosed > redirect_rule, "fail-closed chain flushed only after proxy chains active");
    Check(!ContainsForbiddenPath(rules), "TPROXY rules contain no forbidden targets");
}

void TestBackupManifestRejectsNonDarklorFormat() {
    Check(darklor::BackupStream::ValidateManifest("{\"format\":\"darklor-v1\"}"), "darklor-v1 manifest accepted");
    Check(!darklor::BackupStream::ValidateManifest("{\"format\":\"michanger-v1\"}"), "foreign manifest rejected");
    Check(!darklor::BackupStream::ValidateManifest("{\"format\":\"darklor-v2\"}"), "future format rejected");
    Check(!darklor::BackupStream::ValidateManifest("{}"), "missing format rejected");
}

void TestNoneAndLiteWipeModesPreserveAccountsAndGms() {
    darklor::WipeSpec none_spec;
    none_spec.mode = "none";
    none_spec.exempt_packages = {"com.android.adbkeyboard", "com.darklor.audit"};
    none_spec.wipe_packages = {"com.target.only"};
    none_spec.wipe_sdcard_dotfiles = false;
    const auto none_plan = darklor::BuildWipePlan(none_spec, {"com.target.only", "com.other.app"});
    Check(!Contains(none_plan, "com.google.android.gms"), "none mode preserves GMS");
    Check(!Contains(none_plan, "com.google.android.gsf"), "none mode preserves GSF");
    Check(!Contains(none_plan, "com.android.vending"), "none mode preserves Vending");
    Check(!Contains(none_plan, "accounts_ce.db"), "none mode preserves accounts_ce.db");
    Check(!Contains(none_plan, "accounts_de.db"), "none mode preserves accounts_de.db");
    Check(!Contains(none_plan, "/data/system/sync"), "none mode preserves /data/system/sync");
    Check(!Contains(none_plan, "/sdcard/.utdid"), "none mode skips dotfiles by default");
    Check(Contains(none_plan, "pm clear com.target.only"), "none mode still honors explicit wipe_packages");

    darklor::WipeSpec lite_spec;
    lite_spec.mode = "lite";
    lite_spec.exempt_packages = {"com.android.adbkeyboard", "com.darklor.audit"};
    lite_spec.wipe_sdcard_dotfiles = true;
    const auto lite_plan = darklor::BuildWipePlan(lite_spec, {});
    Check(!Contains(lite_plan, "com.google.android.gms"), "lite mode preserves GMS");
    Check(!Contains(lite_plan, "com.google.android.gsf"), "lite mode preserves GSF");
    Check(!Contains(lite_plan, "com.android.vending"), "lite mode preserves Vending");
    Check(!Contains(lite_plan, "accounts_ce.db"), "lite mode preserves accounts_ce.db");
    Check(!Contains(lite_plan, "/data/system/sync"), "lite mode preserves /data/system/sync");
    Check(Contains(lite_plan, "/data/system/dropbox"), "lite mode cleans non-account telemetry");
    Check(Contains(lite_plan, "/sdcard/.utdid"), "lite mode cleans sdcard tracker dotfiles");

    // Verify RPC APPLY_AND_REBOOT with mode=none unlinks stale .pending_sys_wipe and sets pending_boot_wipe=false.
    const std::string cache_dir =
        "/tmp/darklor_rpc_none_" + darklor::U64ToString(static_cast<unsigned long long>(::getpid()));
    darklor::RemoveTreeContentsOnly(cache_dir);
    ::rmdir(cache_dir.c_str());
    Check(MakeDirs(cache_dir), "create none-mode sandbox cache_dir");
    Check(darklor::AtomicWriteFile(cache_dir + "/.pending_sys_wipe", "standard\n", 0600),
          "seed stale .pending_sys_wipe");

    const std::string secret(64, 'e');
    darklor::RpcSessionOptions opts;
    opts.cache_dir = cache_dir;
    opts.reboot_trigger = []() { return true; };
    darklor::RpcSession session(secret, opts);
    const std::string nonce = session.IssueChallenge();
    Check(session.VerifyChallenge(darklor::ComputeHmacSha256Hex(secret, nonce)), "none-mode session auth");

    darklor::RpcRequest req;
    req.id = "n1";
    req.cmd = "APPLY_AND_REBOOT";
    req.payload["mode"] = "none";
    req.payload["profile_kv"] = darklor::SerializeProfileKv({{"BUILD_MODEL", "Pixel 11 Pro"}});
    const auto resp = session.Dispatch(req);
    Check(resp.ok, "APPLY_AND_REBOOT mode=none succeeds");
    Check(resp.data.count("pending_boot_wipe") == 1 && resp.data.at("pending_boot_wipe") == "false",
          "mode=none reports pending_boot_wipe=false");
    Check(!PathExists(cache_dir + "/.pending_sys_wipe"), "mode=none unlinks stale .pending_sys_wipe");
    Check(resp.data.at("planned_actions") == "0", "mode=none without explicit packages plans 0 wipe actions");

    darklor::RemoveTreeContentsOnly(cache_dir);
    ::rmdir(cache_dir.c_str());
}

}  // namespace

int main() {
    TestStandardWipePreservesKeystoreAndTargetsOnlySafeStateAndPackages();
    TestFactoryResetWipesAll3pExceptExempt();
    TestWipeForbiddenGuardsProtectUserRootsAndVendor();
    TestRpcApplyAndRebootNeverWipesFbeOrSystemRoots();
    TestExecuteWipePlanPreservesFbeMountRootsAndCleansTelemetry();
    TestPackageNameValidationRejectsShellInjection();
    TestApplyAndRebootRejectsBadProfileAndProxyPayloads();
    TestApplyAndRebootPreWriteValidationPreservesExistingProfileAndWritesPendingMarker();
    TestRunCommandWithTimeoutKillsHungChild();
    TestTproxyRulesBlockIpv6AndSwapFailClosedAtomic();
    TestBackupManifestRejectsNonDarklorFormat();
    TestNoneAndLiteWipeModesPreserveAccountsAndGms();
    if (g_failures == 0) {
        std::cout << "test_wipe_and_tproxy: all tests passed\n";
        return EXIT_SUCCESS;
    }
    return EXIT_FAILURE;
}
