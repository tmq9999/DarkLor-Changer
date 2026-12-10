#include "darklor/backup_stream.h"
#include "darklor/tproxy_manager.h"
#include "darklor/wipe_engine.h"

#include <algorithm>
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

bool Contains(const std::vector<std::string>& items, const std::string& needle) {
    return std::any_of(items.begin(), items.end(), [&](const std::string& s) { return s.find(needle) != std::string::npos; });
}

bool ContainsForbiddenPath(const std::vector<std::string>& items) {
    return std::any_of(items.begin(), items.end(), [](const std::string& s) {
        return darklor::IsForbiddenTarget(s);
    });
}

void TestStandardWipeClearsKeystore2SqliteAndTrackingDotfilesPreservingExempt() {
    darklor::WipeSpec spec;
    spec.mode = "standard";
    spec.exempt_packages = {"com.android.adbkeyboard", "com.darklor.audit"};
    spec.wipe_packages = {"com.target.app"};
    spec.uninstall_packages = {"com.remove.app"};
    spec.wipe_sdcard_dotfiles = true;
    spec.wipe_sdcard_all = false;

    const auto plan = darklor::BuildWipePlan(spec, {"com.target.app", "com.android.adbkeyboard", "com.darklor.audit"});
    Check(Contains(plan, "/data/misc/keystore/persistent.sqlite*"), "standard wipe clears Android 13 Keystore2 DB");
    Check(Contains(plan, "com.google.android.gms"), "standard wipe clears GMS");
    Check(Contains(plan, "com.google.android.gsf"), "standard wipe clears GSF");
    Check(Contains(plan, "com.android.vending"), "standard wipe clears Vending");
    Check(Contains(plan, "com.android.providers.media"), "standard wipe resets MediaStore DB");
    Check(Contains(plan, "/sdcard/.utdid"), "standard wipe removes .utdid tracker");
    Check(Contains(plan, "/sdcard/.DataStorage"), "standard wipe removes .DataStorage tracker");
    Check(Contains(plan, "pm clear com.target.app"), "explicit package wipe included");
    Check(Contains(plan, "pm uninstall com.remove.app"), "explicit uninstall included");
    Check(!Contains(plan, "pm clear com.android.adbkeyboard"), "ADBKeyboard exempt");
    Check(!Contains(plan, "pm clear com.darklor.audit"), "audit app exempt");
    Check(!ContainsForbiddenPath(plan), "wipe plan never targets EFS/CPEFS/system/vendor");
}

void TestFactoryResetWipesAll3pExceptExempt() {
    darklor::WipeSpec spec;
    spec.mode = "factory_reset";
    spec.exempt_packages = {"com.android.adbkeyboard", "com.darklor.audit"};
    spec.wipe_sdcard_all = true;
    const auto plan = darklor::BuildWipePlan(spec, {"com.a", "com.b", "com.android.adbkeyboard"});
    Check(Contains(plan, "pm uninstall com.a"), "factory reset removes third-party app A");
    Check(Contains(plan, "pm uninstall com.b"), "factory reset removes third-party app B");
    Check(!Contains(plan, "pm uninstall com.android.adbkeyboard"), "factory reset preserves exempt helper");
    Check(Contains(plan, "/sdcard/*"), "factory reset clears sdcard");
    Check(!ContainsForbiddenPath(plan), "factory reset never targets forbidden paths");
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
    Check(Contains(rules, "TPROXY --on-ip 127.0.0.1 --on-port 12345 --tproxy-mark 0x1/0x1"), "TPROXY rule uses local port/mark");
    Check(Contains(rules, "ip rule add fwmark 1 lookup 100"), "fwmark routes table 100");
    Check(Contains(rules, "--uid-owner 10000-99999"), "TPROXY scoped to app UIDs");
    Check(Contains(rules, "127.0.0.0/8"), "loopback bypassed");
    Check(Contains(rules, "10.0.0.0/8") && Contains(rules, "192.168.0.0/16"), "LAN bypassed");
    Check(Contains(rules, "ip6tables") && Contains(rules, "DROP"), "IPv6 app traffic dropped");
    const auto failclosed = std::find_if(rules.begin(), rules.end(), [](const std::string& s) { return s.find("DARKLOR_FAILCLOSED") != std::string::npos && s.find("-F") != std::string::npos; });
    const auto tproxy = std::find_if(rules.begin(), rules.end(), [](const std::string& s) { return s.find("TPROXY") != std::string::npos; });
    Check(tproxy != rules.end() && failclosed != rules.end() && failclosed > tproxy, "fail-closed chain flushed only after TPROXY active");
    Check(!ContainsForbiddenPath(rules), "TPROXY rules contain no forbidden targets");
}

void TestBackupManifestRejectsNonDarklorFormat() {
    Check(darklor::BackupStream::ValidateManifest("{\"format\":\"darklor-v1\"}"), "darklor-v1 manifest accepted");
    Check(!darklor::BackupStream::ValidateManifest("{\"format\":\"michanger-v1\"}"), "foreign manifest rejected");
    Check(!darklor::BackupStream::ValidateManifest("{\"format\":\"darklor-v2\"}"), "future format rejected");
    Check(!darklor::BackupStream::ValidateManifest("{}"), "missing format rejected");
}

}  // namespace

int main() {
    TestStandardWipeClearsKeystore2SqliteAndTrackingDotfilesPreservingExempt();
    TestFactoryResetWipesAll3pExceptExempt();
    TestTproxyRulesBlockIpv6AndSwapFailClosedAtomic();
    TestBackupManifestRejectsNonDarklorFormat();
    if (g_failures == 0) {
        std::cout << "test_wipe_and_tproxy: all tests passed\n";
        return EXIT_SUCCESS;
    }
    return EXIT_FAILURE;
}
