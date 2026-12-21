#include "darklor/early_init.h"

#include "darklor/darklor_num.h"
#include "darklor/profile_kv.h"

#include <cerrno>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <fcntl.h>
#include <string>
#include <string_view>
#include <sys/ioctl.h>
#include <sys/stat.h>
#include <unistd.h>

namespace darklor {
namespace {

// Mirror of include/uapi/linux/darklor_ctl.h — kept local so the daemon does
// not depend on kernel headers at build time.
struct KState {
    uint32_t version;
    uint32_t valid;
    uint32_t mem_total_mb;
    uint32_t battery_flags;
    int32_t battery_level_start;
    int32_t battery_drain_decipct_hour;
    int32_t battery_temp_decidegc;
    int32_t battery_voltage_mv;
    uint8_t boot_id[16];
    uint8_t wlan_mac[6];
    uint8_t reserved[2];
    char cmdline[1024];
    char cpu_hardware[128];
    char cpu_model_name[128];
    char soc_id[128];
    char kernel_release[128];
    char kernel_version[128];
    char cpu_implementer[16];
    char cpu_part_little[16];
    char cpu_part_big[16];
    char cpu_variant[16];
    char cpu_revision[16];
    char cpu_features[256];
    char soc_family[64];
    char soc_machine[64];
    char soc_revision[32];
    uint32_t storage_total_gb;
    uint32_t cpu_little_max_khz;
    uint32_t cpu_big_max_khz;
    uint32_t cpu_prime_max_khz;
};

static_assert(sizeof(KState) == 2232, "KState ABI must match darklor_kstate_uapi v3");

// _IOW('D', 0x1, struct darklor_kstate_uapi):
// v3 sizeof == 2232 (0x8b8) -> 0x48b84401; v2 sizeof == 2216 (0x8a8) -> 0x48a84401.
constexpr unsigned long kIocSetStateV3 = 0x48b84401UL;
constexpr unsigned long kIocSetStateV2 = 0x48a84401UL;

void CopyStr(char* dst, size_t dst_size, std::string_view src) {
    if (dst_size == 0) return;
    const size_t n = src.size() < dst_size - 1 ? src.size() : dst_size - 1;
    if (n > 0) std::memcpy(dst, src.data(), n);
    dst[n] = '\0';
}

bool ParseHexByte(std::string_view sv, size_t at, uint8_t* out) {
    auto hex = [](char c) -> int {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        return -1;
    };
    if (at + 1 >= sv.size()) return false;
    const int hi = hex(sv[at]);
    const int lo = hex(sv[at + 1]);
    if (hi < 0 || lo < 0) return false;
    *out = static_cast<uint8_t>((hi << 4) | lo);
    return true;
}

bool ParseMac(std::string_view sv, uint8_t out[6]) {
    // "aa:bb:cc:dd:ee:ff"
    if (sv.size() < 17) return false;
    for (int i = 0; i < 6; ++i) {
        if (!ParseHexByte(sv, static_cast<size_t>(i * 3), &out[i])) return false;
    }
    return true;
}

bool ParseUuidBytes(std::string_view sv, uint8_t out[16]) {
    // "xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx" -> 16 bytes
    size_t src = 0, dst = 0;
    while (src < sv.size() && dst < 16) {
        if (sv[src] == '-') { ++src; continue; }
        if (!ParseHexByte(sv, src, &out[dst])) return false;
        src += 2;
        ++dst;
    }
    return dst == 16;
}

int ParseBatteryFlag(std::string_view key, const std::map<std::string, std::string>& kv) {
    const auto it = kv.find(std::string(key));
    if (it == kv.end()) return 0;
    return it->second == "1" ? 1 : 0;
}

int32_t ParseSignedField(std::string_view sv) {
    long long parsed = 0;
    if (!ParseStrictLong(sv, &parsed)) return 0;
    if (parsed < -2147483648LL || parsed > 2147483647LL) return 0;
    return static_cast<int32_t>(parsed);
}

}  // namespace

KernelPushResult PushKernelStateDetailed(const char* kv_path, const char* ctl_path) {
    KernelPushResult res;
    if (kv_path == nullptr || ctl_path == nullptr) {
        res.stage = "open_kv";
        res.err_no = EINVAL;
        return res;
    }

    const int kfd = ::open(kv_path, O_RDONLY | O_CLOEXEC);
    if (kfd < 0) {
        res.stage = "open_kv";
        res.err_no = errno;
        return res;
    }
    std::string raw;
    raw.resize(kProfileKvMaxSize + 1);
    size_t total = 0;
    while (total < raw.size()) {
        const ssize_t n = ::read(kfd, raw.data() + total, raw.size() - total);
        if (n < 0) {
            if (errno == EINTR) continue;
            res.err_no = errno;
            ::close(kfd);
            res.stage = "read_kv";
            return res;
        }
        if (n == 0) break;
        total += static_cast<size_t>(n);
    }
    ::close(kfd);
    if (total == 0 || total > kProfileKvMaxSize) {
        res.stage = "read_kv";
        return res;
    }
    raw.resize(total);

    const auto kv = ParseAndVerifyProfileKv(raw);
    if (!kv.has_value()) {
        res.stage = "parse_kv";
        return res;
    }

    KState st{};
    st.version = 3;
    st.valid = 1;

    const auto get = [&](const char* k) -> std::string_view {
        const auto it = kv->find(std::string(k));
        return it == kv->end() ? std::string_view{} : std::string_view(it->second);
    };

    CopyStr(st.cmdline, sizeof(st.cmdline), get("KERNEL_CMDLINE"));
    CopyStr(st.cpu_hardware, sizeof(st.cpu_hardware), get("HARDWARE_CPU_HARDWARE"));
    CopyStr(st.cpu_model_name, sizeof(st.cpu_model_name), get("KERNEL_CPU_MODEL_NAME"));
    CopyStr(st.soc_id, sizeof(st.soc_id), get("KERNEL_SOC_ID"));
    CopyStr(st.kernel_release, sizeof(st.kernel_release), get("KERNEL_RELEASE"));
    CopyStr(st.kernel_version, sizeof(st.kernel_version), get("KERNEL_VERSION"));

    const std::string_view brand = get("BUILD_BRAND");
    const std::string_view hw = get("BUILD_HARDWARE");
    const bool is_qcom_like = (hw == "qcom") || (!brand.empty() && brand != "samsung" && brand != "Samsung");
    const std::string_view impl = get("HARDWARE_CPU_IMPLEMENTER");
    const std::string_view part_l = get("HARDWARE_CPU_PART_LITTLE");
    const std::string_view part_b = get("HARDWARE_CPU_PART_BIG");
    const std::string_view var = get("HARDWARE_CPU_VARIANT");
    const std::string_view rev = get("HARDWARE_CPU_REVISION");
    const std::string_view feats = get("HARDWARE_CPU_FEATURES");
    CopyStr(st.cpu_implementer, sizeof(st.cpu_implementer), !impl.empty() ? impl : (is_qcom_like ? "0x51" : ""));
    CopyStr(st.cpu_part_little, sizeof(st.cpu_part_little), !part_l.empty() ? part_l : (is_qcom_like ? "0x001" : ""));
    CopyStr(st.cpu_part_big, sizeof(st.cpu_part_big), !part_b.empty() ? part_b : (is_qcom_like ? "0x001" : ""));
    CopyStr(st.cpu_variant, sizeof(st.cpu_variant), !var.empty() ? var : (is_qcom_like ? "0x2" : ""));
    CopyStr(st.cpu_revision, sizeof(st.cpu_revision), !rev.empty() ? rev : (is_qcom_like ? "1" : ""));
    CopyStr(st.cpu_features, sizeof(st.cpu_features), feats);
    CopyStr(st.soc_family, sizeof(st.soc_family), get("HARDWARE_SOC_FAMILY"));
    CopyStr(st.soc_machine, sizeof(st.soc_machine), get("HARDWARE_SOC_MACHINE"));
    CopyStr(st.soc_revision, sizeof(st.soc_revision), get("HARDWARE_SOC_REVISION"));

    const std::string_view mem_hw = get("HARDWARE_MEM_TOTAL_MB");
    const std::string_view mem_kern = get("KERNEL_MEM_TOTAL_MB");
    st.mem_total_mb = static_cast<uint32_t>(ParseUlong(!mem_hw.empty() ? mem_hw : mem_kern, 0));
    st.battery_flags = static_cast<uint32_t>(ParseBatteryFlag("BATTERY_HIDE_USB_CHARGING", *kv));
    st.battery_level_start = ParseSignedField(get("BATTERY_LEVEL_START"));
    st.battery_drain_decipct_hour = ParseSignedField(get("BATTERY_DRAIN_DECIPCT_HOUR"));
    st.battery_temp_decidegc = ParseSignedField(get("BATTERY_TEMP_DECIDEGC"));
    st.battery_voltage_mv = ParseSignedField(get("BATTERY_VOLTAGE_MV"));

    ParseUuidBytes(get("KERNEL_BOOT_ID"), st.boot_id);
    ParseMac(get("KERNEL_WLAN_MAC"), st.wlan_mac);

    st.storage_total_gb = static_cast<uint32_t>(ParseUlong(get("HARDWARE_STORAGE_TOTAL_GB"), 0));
    st.cpu_little_max_khz = static_cast<uint32_t>(ParseUlong(get("HARDWARE_CPU_MAX_FREQ_LITTLE_KHZ"), 0));
    st.cpu_big_max_khz = static_cast<uint32_t>(ParseUlong(get("HARDWARE_CPU_MAX_FREQ_BIG_KHZ"), 0));
    st.cpu_prime_max_khz = static_cast<uint32_t>(ParseUlong(get("HARDWARE_CPU_MAX_FREQ_PRIME_KHZ"), 0));

    const int cfd = ::open(ctl_path, O_WRONLY | O_CLOEXEC);
    if (cfd < 0) {
        res.err_no = errno;
        res.ctl_missing = (res.err_no == ENOENT);
        res.stage = "open_ctl";
        return res;
    }
    int rc = ::ioctl(cfd, kIocSetStateV3, &st);
    int saved_errno = errno;
    if (rc != 0 && (saved_errno == EINVAL || saved_errno == ENOTTY)) {
        st.version = 2;
        rc = ::ioctl(cfd, kIocSetStateV2, &st);
        saved_errno = errno;
    }
    ::close(cfd);
    if (rc == 0) {
        res.ok = true;
        res.stage = "ok";
        return res;
    }
    res.err_no = saved_errno;
    char stagebuf[32];
    std::snprintf(stagebuf, sizeof(stagebuf), "ioctl_e%d", saved_errno);
    res.stage = stagebuf;
    return res;
}

bool PushKernelStateFromProfile(const char* kv_path, const char* ctl_path) {
    return PushKernelStateDetailed(kv_path, ctl_path).ok;
}

const char* PushKernelStateDiagnose(const char* kv_path, const char* ctl_path) {
    const KernelPushResult res = PushKernelStateDetailed(kv_path, ctl_path);
    static char stagebuf[32];
    CopyStr(stagebuf, sizeof(stagebuf), res.stage);
    return stagebuf;
}

}  // namespace darklor
