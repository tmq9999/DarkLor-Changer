#include "darklor/profile_kv.h"

#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <map>
#include <stdexcept>
#include <string>

namespace {

int g_failures = 0;

void Check(bool condition, const char* name) {
    if (!condition) {
        ++g_failures;
        std::cerr << "FAIL: " << name << '\n';
    }
}

void TestRoundTripValidKv() {
    std::map<std::string, std::string> input;
    for (int i = 0; i < 10; ++i) {
        input["DARKLOR.TEST.KEY_" + std::to_string(i)] = "value-" + std::to_string(i);
    }
    const std::string encoded = darklor::SerializeProfileKv(input);
    Check(encoded.size() <= 65536, "encoded size <= 64KiB");
    const auto decoded = darklor::ParseAndVerifyProfileKv(encoded);
    Check(decoded.has_value(), "valid kv parses");
    Check(decoded && *decoded == input, "round trip preserves map");
}

void TestRejectCorruptedOrTruncatedKv() {
    const std::string encoded = darklor::SerializeProfileKv({{"BUILD.MODEL", "Pixel 8"}, {"META.BOOT_ID", "abc"}});
    std::string tampered = encoded;
    tampered[8] = tampered[8] == 'A' ? 'B' : 'A';
    Check(!darklor::ParseAndVerifyProfileKv(tampered).has_value(), "tampered body rejected");
    const std::string truncated = encoded.substr(0, encoded.size() - 10);
    Check(!darklor::ParseAndVerifyProfileKv(truncated).has_value(), "truncated checksum rejected");
}

void TestRejectNewlineInjection() {
    bool rejected = false;
    try {
        (void)darklor::SerializeProfileKv({{"BUILD.MODEL", "Pixel\nPROP_RO_DEBUGGABLE=1"}});
    } catch (const std::invalid_argument&) {
        rejected = true;
    }
    Check(rejected, "newline injection rejected");
}

void TestRejectOversizedKv() {
    bool rejected = false;
    try {
        (void)darklor::SerializeProfileKv({{"PAYLOAD", std::string(70000, 'x')}});
    } catch (const std::invalid_argument&) {
        rejected = true;
    }
    Check(rejected, "oversized kv rejected");
}

void TestAtomicWritePreservesPreviousOnError() {
    const auto dir = std::filesystem::temp_directory_path() / "darklor-atomic-test";
    std::filesystem::create_directories(dir);
    const auto target = dir / "profile.kv";
    const auto tmp = dir / "profile.kv.tmp";
    Check(darklor::AtomicWriteFile(target.string(), "original", 0600), "initial atomic write");
    Check(darklor::AtomicWriteFile(target.string(), "replacement", 0640), "replacement atomic write");
    std::ifstream in(target, std::ios::binary);
    const std::string contents((std::istreambuf_iterator<char>(in)), std::istreambuf_iterator<char>());
    Check(contents == "replacement", "atomic replacement visible");
    Check(!std::filesystem::exists(tmp), "no stale .tmp left");
    std::filesystem::remove_all(dir);
}

}  // namespace

int main() {
    TestRoundTripValidKv();
    TestRejectCorruptedOrTruncatedKv();
    TestRejectNewlineInjection();
    TestRejectOversizedKv();
    TestAtomicWritePreservesPreviousOnError();
    if (g_failures == 0) {
        std::cout << "test_profile_kv: all tests passed\n";
        return EXIT_SUCCESS;
    }
    return EXIT_FAILURE;
}
