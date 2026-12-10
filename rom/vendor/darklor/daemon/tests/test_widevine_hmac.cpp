#include "darklor/widevine_id.h"

#include <cstdlib>
#include <iostream>
#include <string_view>

namespace {

int g_failures = 0;

void Check(bool condition, const char* name) {
    if (!condition) {
        ++g_failures;
        std::cerr << "FAIL: " << name << '\n';
    }
}

void TestWidevineIdDeterministicPerSeedAndPackage() {
    constexpr std::string_view kSeed =
        "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";
    constexpr std::string_view kOtherSeed =
        "ffeeddccbbaa99887766554433221100ffeeddccbbaa99887766554433221100";

    const auto a1 = darklor::DeriveWidevineUniqueId(kSeed, "com.netflix.mediaclient");
    const auto a2 = darklor::DeriveWidevineUniqueId(kSeed, "com.netflix.mediaclient");
    const auto other_package = darklor::DeriveWidevineUniqueId(kSeed, "com.google.android.youtube");
    const auto other_seed = darklor::DeriveWidevineUniqueId(kOtherSeed, "com.netflix.mediaclient");

    Check(a1 == a2, "same seed+package yields identical 32 bytes");
    Check(a1 != other_package, "different package yields distinct 32 bytes");
    Check(a1 != other_seed, "different seed yields distinct 32 bytes");
    bool nonzero = false;
    for (const auto byte : a1) nonzero |= byte != 0;
    Check(nonzero, "derived id is non-zero for valid seed");
}

void TestWidevineIdRejectsInvalidSeed() {
    const auto invalid = darklor::DeriveWidevineUniqueId("not-hex", "com.example");
    bool all_zero = true;
    for (const auto byte : invalid) all_zero &= byte == 0;
    Check(all_zero, "invalid seed yields zeroed id rather than unstable passthrough");
}

}  // namespace

int main() {
    TestWidevineIdDeterministicPerSeedAndPackage();
    TestWidevineIdRejectsInvalidSeed();
    if (g_failures == 0) {
        std::cout << "test_widevine_hmac: all tests passed\n";
        return EXIT_SUCCESS;
    }
    return EXIT_FAILURE;
}
