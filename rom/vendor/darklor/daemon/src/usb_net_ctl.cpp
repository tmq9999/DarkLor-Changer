#include "darklor/usb_net_ctl.h"

#include "darklor/darklor_num.h"
#include "darklor/process_exec.h"
#include "darklor/rpc_protocol.h"
#include "darklor/sha256.h"

#ifdef __ANDROID__
#include <android-base/properties.h>
#endif

#include <arpa/inet.h>
#include <cerrno>
#include <cstdio>
#include <cstring>
#include <fcntl.h>
#include <ifaddrs.h>
#include <net/if.h>
#include <netinet/in.h>
#include <poll.h>
#include <sys/ioctl.h>
#include <sys/random.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <unistd.h>

namespace darklor {
namespace {

constexpr uint8_t kDhcpMagicCookie[4] = {0x63, 0x82, 0x53, 0x63};
constexpr uint8_t kDhcpDiscover = 1;
constexpr uint8_t kDhcpOffer = 2;
constexpr uint8_t kDhcpRequest = 3;
constexpr uint8_t kDhcpAck = 5;

std::string JsonEscapeLocal(std::string_view value) {
    std::string out;
    out.reserve(value.size() + 8);
    for (const unsigned char c : value) {
        switch (c) {
            case '"': out += "\\\""; break;
            case '\\': out += "\\\\"; break;
            case '\n': out += "\\n"; break;
            case '\r': out += "\\r"; break;
            case '\t': out += "\\t"; break;
            default:
                if (c >= 0x20 && c < 0x7f) {
                    out.push_back(static_cast<char>(c));
                }
                break;
        }
    }
    return out;
}

bool IsHexToken(std::string_view sv, size_t min_len, size_t max_len) {
    if (sv.size() < min_len || sv.size() > max_len) return false;
    for (const char c : sv) {
        const bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
        if (!ok) return false;
    }
    return true;
}

void WriteBe32(uint8_t* dst, uint32_t value) {
    dst[0] = static_cast<uint8_t>((value >> 24U) & 0xffU);
    dst[1] = static_cast<uint8_t>((value >> 16U) & 0xffU);
    dst[2] = static_cast<uint8_t>((value >> 8U) & 0xffU);
    dst[3] = static_cast<uint8_t>(value & 0xffU);
}

bool ReadInterfaceIpv4Host(const std::string& iface, uint32_t* out_ip_host, bool* out_up) {
    const int fd = ::socket(AF_INET, SOCK_DGRAM | SOCK_CLOEXEC, 0);
    if (fd < 0) return false;

    ifreq ifr{};
    std::strncpy(ifr.ifr_name, iface.c_str(), IFNAMSIZ - 1);

    bool is_up = false;
    if (::ioctl(fd, SIOCGIFFLAGS, &ifr) == 0) {
        is_up = (ifr.ifr_flags & IFF_UP) != 0;
    }
    if (out_up != nullptr) *out_up = is_up;

    uint32_t ip_host = 0;
    bool has_ip = false;
    if (::ioctl(fd, SIOCGIFADDR, &ifr) == 0) {
        const auto* sin = reinterpret_cast<const sockaddr_in*>(&ifr.ifr_addr);
        ip_host = ntohl(sin->sin_addr.s_addr);
        has_ip = ip_host != 0;
    }
    ::close(fd);
    if (out_ip_host != nullptr) *out_ip_host = ip_host;
    return has_ip;
}

int OpenDhcpSocket(const std::string& iface) {
    const int fd = ::socket(AF_INET, SOCK_DGRAM | SOCK_CLOEXEC, IPPROTO_UDP);
    if (fd < 0) return -1;

    int one = 1;
    (void)::setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &one, sizeof(one));
    (void)::setsockopt(fd, SOL_SOCKET, SO_BROADCAST, &one, sizeof(one));
#ifdef SO_BINDTODEVICE
    if (::setsockopt(fd, SOL_SOCKET, SO_BINDTODEVICE, iface.c_str(),
                     static_cast<socklen_t>(iface.size() + 1)) != 0) {
        ::close(fd);
        return -1;
    }
#endif
    sockaddr_in addr{};
    addr.sin_family = AF_INET;
    addr.sin_port = htons(kDhcpServerPort);
    addr.sin_addr.s_addr = htonl(INADDR_ANY);
    if (::bind(fd, reinterpret_cast<const sockaddr*>(&addr), sizeof(addr)) != 0) {
        ::close(fd);
        return -1;
    }
    return fd;
}

void EnforceUsbModeIfNeeded(const std::string& cache_dir) {
#ifdef __ANDROID__
    if (android::base::GetProperty("sys.boot_completed", "") != "1") {
        return;
    }
    const std::string desired_mode = ReadPersistedUsbMode(cache_dir);
    std::string desired_cfg;
    bool want_adb = false;
    if (desired_mode == "rndis" || desired_mode == "ncm") {
        desired_cfg = desired_mode;
        want_adb = false;
    } else if (desired_mode == "rndis_adb") {
        desired_cfg = "rndis,adb";
        want_adb = true;
    } else if (desired_mode == "ncm_adb") {
        desired_cfg = "ncm,adb";
        want_adb = true;
    } else {
        return;
    }
    const std::string current = android::base::GetProperty("sys.usb.config", "");
    const bool adbd_alive = android::base::GetProperty("init.svc.adbd", "") == "running";
    if (!want_adb && (current != desired_cfg || adbd_alive)) {
        (void)RunArgvWithTimeout({"/system/bin/settings", "put", "global", "adb_enabled", "0"}, 2000, false);
        (void)RunArgvWithTimeout({"/system/bin/settings", "put", "global", "development_settings_enabled", "0"}, 2000, false);
        (void)android::base::SetProperty("ctl.stop", "adbd");
        (void)android::base::SetProperty("persist.sys.usb.config", desired_cfg);
        (void)android::base::SetProperty("sys.darklor.usb_mode", desired_mode);
        (void)android::base::SetProperty("sys.usb.config", desired_cfg);
    } else if (want_adb && (current != desired_cfg || !adbd_alive)) {
        (void)android::base::SetProperty("persist.sys.usb.config", desired_cfg);
        (void)android::base::SetProperty("sys.darklor.usb_mode", desired_mode);
        (void)android::base::SetProperty("sys.usb.config", desired_cfg);
        (void)android::base::SetProperty("ctl.start", "adbd");
    }
#else
    (void)cache_dir;
#endif
}

}  // namespace

std::string FormatIpv4Host(uint32_t ip_host) {
    char buf[32];
    std::snprintf(buf, sizeof(buf), "%u.%u.%u.%u",
                  (ip_host >> 24U) & 0xffU,
                  (ip_host >> 16U) & 0xffU,
                  (ip_host >> 8U) & 0xffU,
                  ip_host & 0xffU);
    return std::string(buf);
}

UsbNetSubnet DeriveUsbNetSubnet(std::string_view seed_input) {
    std::string seed = "darklor-usbnet-v1:";
    seed += seed_input.empty() ? "default" : seed_input;
    Sha256 sha;
    sha.Update(seed);
    const auto digest = sha.Final();

    // 14-bit /30 index inside 10.99.0.0/16 -> 16,382 distinct /30 subnets (avoid 0 and 16383).
    uint32_t idx = ((static_cast<uint32_t>(digest[0]) << 8U) | static_cast<uint32_t>(digest[1])) & 0x3fffU;
    if (idx == 0) idx = 1;
    if (idx >= 0x3fffU) idx = 0x3ffeU;

    const uint32_t base = (10U << 24U) | (99U << 16U) | (idx << 2U);
    UsbNetSubnet sub;
    sub.phone_ip_host = base + 1U;
    sub.host_ip_host = base + 2U;
    sub.netmask_host = 0xfffffffcU;  // 255.255.255.252 (/30)
    sub.broadcast_host = base + 3U;
    sub.phone_ip = FormatIpv4Host(sub.phone_ip_host);
    sub.host_ip = FormatIpv4Host(sub.host_ip_host);
    sub.netmask = FormatIpv4Host(sub.netmask_host);
    sub.broadcast = FormatIpv4Host(sub.broadcast_host);
    sub.cidr_network = FormatIpv4Host(base) + "/30";
    return sub;
}

namespace {

std::string ReadBootRandomSeed() {
    const int fd = ::open("/proc/sys/kernel/random/boot_id", O_RDONLY | O_CLOEXEC);
    if (fd >= 0) {
        char buf[64]{};
        const ssize_t n = ::read(fd, buf, sizeof(buf) - 1);
        ::close(fd);
        if (n > 0) {
            std::string boot_id(buf, static_cast<size_t>(n));
            while (!boot_id.empty() &&
                   (boot_id.back() == '\n' || boot_id.back() == '\r' || boot_id.back() == ' ')) {
                boot_id.pop_back();
            }
            if (boot_id.size() >= 16) {
                return "boot:" + boot_id;
            }
        }
    }
    uint8_t rnd[16]{};
#ifdef __linux__
    if (::getrandom(rnd, sizeof(rnd), 0) == static_cast<ssize_t>(sizeof(rnd))) {
        return "rnd:" + Sha256::Hex(rnd, sizeof(rnd));
    }
#endif
    return "pid:" + U64ToString(static_cast<unsigned long long>(::getpid()));
}

bool ParseHexU32(std::string_view sv, uint32_t* out) {
    if (sv.empty() || sv.size() > 8) return false;
    uint32_t val = 0;
    for (const char c : sv) {
        uint32_t d = 0;
        if (c >= '0' && c <= '9') d = static_cast<uint32_t>(c - '0');
        else if (c >= 'a' && c <= 'f') d = static_cast<uint32_t>(c - 'a' + 10);
        else if (c >= 'A' && c <= 'F') d = static_cast<uint32_t>(c - 'A' + 10);
        else return false;
        val = (val << 4U) | d;
    }
    *out = val;
    return true;
}

std::optional<uint32_t> ScanProcNetTcpForUid(const char* proc_path,
                                             std::string_view expected_local_addr,
                                             std::string_view expected_rem_addr) {
    const int fd = ::open(proc_path, O_RDONLY | O_CLOEXEC);
    if (fd < 0) return std::nullopt;
    std::string content;
    content.reserve(16384);
    char buf[4096];
    for (;;) {
        const ssize_t n = ::read(fd, buf, sizeof(buf));
        if (n < 0) {
            if (errno == EINTR) continue;
            ::close(fd);
            return std::nullopt;
        }
        if (n == 0) break;
        if (content.size() + static_cast<size_t>(n) > 1024U * 1024U) break;
        content.append(buf, static_cast<size_t>(n));
    }
    ::close(fd);

    size_t pos = 0;
    bool first_line = true;
    while (pos < content.size()) {
        const size_t nl = content.find('\n', pos);
        const std::string_view line = (nl == std::string_view::npos)
                                          ? std::string_view(content).substr(pos)
                                          : std::string_view(content).substr(pos, nl - pos);
        pos = (nl == std::string_view::npos) ? content.size() : nl + 1;
        if (first_line) {
            first_line = false;
            continue;
        }

        // Tokenize whitespace-separated columns:
        // 0:sl  1:local_address  2:rem_address  3:st  4:queues  5:tr  6:retrnsmt  7:uid
        size_t tpos = 0;
        std::string_view cols[8];
        int col_idx = 0;
        while (tpos < line.size() && col_idx < 8) {
            while (tpos < line.size() && (line[tpos] == ' ' || line[tpos] == '\t')) ++tpos;
            if (tpos >= line.size()) break;
            const size_t start = tpos;
            while (tpos < line.size() && line[tpos] != ' ' && line[tpos] != '\t') ++tpos;
            cols[col_idx++] = line.substr(start, tpos - start);
        }
        if (col_idx < 8) continue;
        if (cols[1] == expected_local_addr && cols[2] == expected_rem_addr) {
            long long parsed_uid = -1;
            if (ParseStrictLong(cols[7], &parsed_uid) && parsed_uid >= 0) {
                return static_cast<uint32_t>(parsed_uid);
            }
        }
    }
    return std::nullopt;
}

}  // namespace

UsbNetSubnet GetBootUsbNetSubnet() {
    static const UsbNetSubnet kBootSubnet = DeriveUsbNetSubnet(ReadBootRandomSeed());
    return kBootSubnet;
}

bool IsRejectedLocalAppPeerUid(uint32_t uid) {
    return (uid % 100000U) >= 10000U || uid == 1053U;
}

std::optional<uint32_t> LookupLocalTcpPeerUid(int client_fd) {
    if (client_fd < 0) return std::nullopt;

    // Note: On Linux AF_INET/AF_INET6 sockets, getsockopt(SOL_SOCKET, SO_PEERCRED) returns 0
    // with sk_peer_cred == NULL -> uid = -1 / overflowuid (65534), even for remote peers!
    // Always resolve local AF_INET peers directly from /proc/net/tcp{,6} by 4-tuple.
    sockaddr_in local_sin{};
    socklen_t local_len = sizeof(local_sin);
    sockaddr_in peer_sin{};
    socklen_t peer_len = sizeof(peer_sin);
    if (::getsockname(client_fd, reinterpret_cast<sockaddr*>(&local_sin), &local_len) != 0 ||
        ::getpeername(client_fd, reinterpret_cast<sockaddr*>(&peer_sin), &peer_len) != 0) {
        return std::nullopt;
    }
    if (local_sin.sin_family != AF_INET || peer_sin.sin_family != AF_INET) {
        return std::nullopt;
    }

    const uint32_t peer_host = ntohl(peer_sin.sin_addr.s_addr);
    const uint32_t local_host = ntohl(local_sin.sin_addr.s_addr);
    const bool is_loopback = (peer_host >> 24U) == 127U;
    const bool is_self_ip = (peer_host != 0 && peer_host == local_host);
    if (!is_loopback && !is_self_ip) {
        return std::nullopt;
    }

    // In /proc/net/tcp, client's outbound socket has local = peer_sin and rem = local_sin.
    // s_addr in memory is already in the exact 32-bit hex byte order printed by Linux tcp4_seq_show.
    char client_local_v4[24]{};
    char client_rem_v4[24]{};
    std::snprintf(client_local_v4, sizeof(client_local_v4), "%08X:%04X",
                  static_cast<unsigned>(peer_sin.sin_addr.s_addr),
                  static_cast<unsigned>(ntohs(peer_sin.sin_port)));
    std::snprintf(client_rem_v4, sizeof(client_rem_v4), "%08X:%04X",
                  static_cast<unsigned>(local_sin.sin_addr.s_addr),
                  static_cast<unsigned>(ntohs(local_sin.sin_port)));

    if (const auto uid4 = ScanProcNetTcpForUid("/proc/net/tcp", client_local_v4, client_rem_v4)) {
        return uid4;
    }

    // Also check IPv4-mapped IPv6 sockets (::ffff:a.b.c.d) in /proc/net/tcp6.
    char client_local_v6[48]{};
    char client_rem_v6[48]{};
    std::snprintf(client_local_v6, sizeof(client_local_v6), "0000000000000000FFFF0000%08X:%04X",
                  static_cast<unsigned>(peer_sin.sin_addr.s_addr),
                  static_cast<unsigned>(ntohs(peer_sin.sin_port)));
    std::snprintf(client_rem_v6, sizeof(client_rem_v6), "0000000000000000FFFF0000%08X:%04X",
                  static_cast<unsigned>(local_sin.sin_addr.s_addr),
                  static_cast<unsigned>(ntohs(local_sin.sin_port)));
    (void)ParseHexU32;
    return ScanProcNetTcpForUid("/proc/net/tcp6", client_local_v6, client_rem_v6);
}

std::optional<std::vector<uint8_t>> BuildGatewaylessDhcpReply(
    std::span<const uint8_t> request,
    const UsbNetSubnet& subnet,
    uint8_t* out_reply_type) {
    // Minimal BOOTP header (236 bytes) + 4-byte magic cookie.
    const size_t req_size = static_cast<size_t>(request.size());
    if (req_size < 240 || request[0] != 1) {
        return std::nullopt;
    }
    if (std::memcmp(request.data() + 236, kDhcpMagicCookie, 4) != 0) {
        return std::nullopt;
    }

    uint8_t msg_type = 0;
    size_t pos = 240;
    while (pos < req_size) {
        const uint8_t opt = request[pos++];
        if (opt == 0) continue;      // PAD
        if (opt == 255) break;       // END
        if (pos >= req_size) break;
        const uint8_t len = request[pos++];
        if (pos + len > req_size) break;
        if (opt == 53 && len == 1) {
            msg_type = request[pos];
        }
        pos += len;
    }

    uint8_t reply_type = 0;
    if (msg_type == kDhcpDiscover) {
        reply_type = kDhcpOffer;
    } else if (msg_type == kDhcpRequest) {
        reply_type = kDhcpAck;
    } else {
        return std::nullopt;
    }
    if (out_reply_type != nullptr) {
        *out_reply_type = reply_type;
    }

    // Standard 300-byte RFC 2131 DHCP reply packet.
    std::vector<uint8_t> resp(300, 0);
    resp[0] = 2;             // BOOTREPLY
    resp[1] = request[1];    // htype (Ethernet = 1)
    resp[2] = request[2];    // hlen (6)
    resp[3] = 0;             // hops
    std::memcpy(resp.data() + 4, request.data() + 4, 4);    // xid
    std::memcpy(resp.data() + 10, request.data() + 10, 2);  // flags
    WriteBe32(resp.data() + 16, subnet.host_ip_host);       // yiaddr (PC host IP)
    WriteBe32(resp.data() + 20, subnet.phone_ip_host);      // siaddr (phone server IP)
    std::memcpy(resp.data() + 28, request.data() + 28, 16); // chaddr
    std::memcpy(resp.data() + 236, kDhcpMagicCookie, 4);

    size_t o = 240;
    // Option 53: DHCP Message Type
    resp[o++] = 53; resp[o++] = 1; resp[o++] = reply_type;
    // Option 54: Server Identifier
    resp[o++] = 54; resp[o++] = 4; WriteBe32(resp.data() + o, subnet.phone_ip_host); o += 4;
    // Option 51: IP Address Lease Time (86400s = 24h)
    resp[o++] = 51; resp[o++] = 4; WriteBe32(resp.data() + o, 86400U); o += 4;
    // Option 1: Subnet Mask (/30 = 255.255.255.252)
    resp[o++] = 1;  resp[o++] = 4; WriteBe32(resp.data() + o, subnet.netmask_host); o += 4;
    // Option 28: Broadcast Address
    resp[o++] = 28; resp[o++] = 4; WriteBe32(resp.data() + o, subnet.broadcast_host); o += 4;
    // Deliberately NO Option 3 (Router) and NO Option 6 (DNS) so host internet routing stays untouched.
    resp[o++] = 255;  // END
    return resp;
}

std::optional<std::string> BuildDiscoveryReply(
    std::string_view probe,
    std::string_view secret_hex,
    const DiscoveryDeviceInfo& info) {
    if (secret_hex.empty() || probe.size() < 24 || probe.size() > 256) {
        return std::nullopt;
    }
    while (!probe.empty() && (probe.back() == '\n' || probe.back() == '\r' || probe.back() == ' ')) {
        probe.remove_suffix(1);
    }
    static constexpr std::string_view kPrefix = "DARKLOR_PROBE|";
    if (!probe.starts_with(kPrefix)) {
        return std::nullopt;
    }
    const std::string_view rest = probe.substr(kPrefix.size());
    const size_t sep = rest.find('|');
    if (sep == std::string_view::npos) {
        return std::nullopt;
    }
    const std::string_view nonce = rest.substr(0, sep);
    const std::string_view hmac = rest.substr(sep + 1);
    if (!IsHexToken(nonce, 16, 64) || !IsHexToken(hmac, 64, 64)) {
        return std::nullopt;
    }
    const std::string expected_probe_hmac = ComputeHmacSha256Hex(secret_hex, "probe:" + std::string(nonce));
    if (!ConstantTimeHexEquals(expected_probe_hmac, hmac)) {
        return std::nullopt;
    }

    const std::string reply_hmac = ComputeHmacSha256Hex(
        secret_hex, "reply:" + std::string(nonce) + ":" + info.hw_serial);

    std::string out = "{\"v\":1";
    out += ",\"serial\":\"" + JsonEscapeLocal(info.hw_serial) + "\"";
    out += ",\"tcp_port\":" + U64ToString(info.tcp_port);
    out += ",\"usb_ip\":\"" + JsonEscapeLocal(info.usb_ip) + "\"";
    out += ",\"usb_iface\":\"" + JsonEscapeLocal(info.usb_iface) + "\"";
    out += ",\"lan_ip\":\"" + JsonEscapeLocal(info.lan_ip) + "\"";
    out += ",\"model\":\"" + JsonEscapeLocal(info.model) + "\"";
    out += ",\"brand\":\"" + JsonEscapeLocal(info.brand) + "\"";
    out += ",\"usb_mode\":\"" + JsonEscapeLocal(info.usb_mode) + "\"";
    out += ",\"usb_config\":\"" + JsonEscapeLocal(info.usb_config) + "\"";
    out += ",\"profile_loaded\":"; out += info.profile_loaded ? "true" : "false";
    out += ",\"keybox_present\":"; out += info.keybox_present ? "true" : "false";
    out += ",\"pif_present\":"; out += info.pif_present ? "true" : "false";
    out += ",\"proxy_active\":"; out += info.proxy_active ? "true" : "false";
    out += ",\"adbd_running\":"; out += info.adbd_running ? "true" : "false";
    out += ",\"nonce\":\"" + std::string(nonce) + "\"";
    out += ",\"hmac\":\"" + reply_hmac + "\"}";
    return out;
}

std::string ReadHardwareSerial() {
#ifdef __ANDROID__
    std::string serial = android::base::GetProperty("sys.darklor.hw_serial", "");
    if (!serial.empty()) return serial;
    serial = android::base::GetProperty("ro.boot.serialno", "");
    if (!serial.empty()) return serial;
    serial = android::base::GetProperty("ro.serialno", "");
    if (!serial.empty()) return serial;
#endif
    return "darklor-local";
}

std::string DetectActiveUsbNetInterface() {
    static constexpr const char* kCandidates[] = {"rndis0", "ncm0", "usb0"};
    for (const char* name : kCandidates) {
        std::string sys_path = std::string("/sys/class/net/") + name;
        struct stat st{};
        if (::stat(sys_path.c_str(), &st) == 0) {
            return std::string(name);
        }
    }
    return {};
}

std::string DetectLanIpv4() {
    ifaddrs* ifaddr = nullptr;
    if (::getifaddrs(&ifaddr) != 0 || ifaddr == nullptr) {
        return {};
    }
    std::string fallback;
    std::string preferred;
    for (const ifaddrs* ifa = ifaddr; ifa != nullptr; ifa = ifa->ifa_next) {
        if (ifa->ifa_addr == nullptr || ifa->ifa_addr->sa_family != AF_INET) continue;
        if ((ifa->ifa_flags & IFF_UP) == 0 || (ifa->ifa_flags & IFF_LOOPBACK) != 0) continue;
        const std::string_view name(ifa->ifa_name != nullptr ? ifa->ifa_name : "");
        if (name == "rndis0" || name == "ncm0" || name == "usb0" || name.starts_with("rmnet") ||
            name.starts_with("tun")) {
            continue;
        }
        const auto* sin = reinterpret_cast<const sockaddr_in*>(ifa->ifa_addr);
        const uint32_t ip_host = ntohl(sin->sin_addr.s_addr);
        // Skip 127.0.0.0/8, 169.254.0.0/16, and 10.99.0.0/16 (USB-Net subnet).
        if ((ip_host >> 24U) == 127U || ((ip_host >> 16U) == ((169U << 8U) | 254U)) ||
            ((ip_host >> 16U) == ((10U << 8U) | 99U))) {
            continue;
        }
        const std::string ip = FormatIpv4Host(ip_host);
        if (name == "wlan0" || name == "eth0") {
            preferred = ip;
            break;
        }
        if (fallback.empty()) fallback = ip;
    }
    ::freeifaddrs(ifaddr);
    return !preferred.empty() ? preferred : fallback;
}

bool IsValidUsbMode(std::string_view mode) {
    return mode == "rndis" || mode == "ncm" || mode == "rndis_adb" || mode == "ncm_adb" || mode == "adb";
}

std::string NormalizeUsbMode(std::string_view raw_mode) {
    if (raw_mode == "off" || raw_mode == "usb_direct" || raw_mode == "zero_adb") return "rndis";
    if (raw_mode == "on" || raw_mode == "maintenance") return "rndis_adb";
    return std::string(raw_mode);
}

std::string ReadPersistedUsbMode(const std::string& cache_dir) {
    const std::string path = cache_dir + "/usb_mode";
    const int fd = ::open(path.c_str(), O_RDONLY | O_CLOEXEC);
    if (fd < 0) return "rndis";
    char buf[64]{};
    const ssize_t n = ::read(fd, buf, sizeof(buf) - 1);
    ::close(fd);
    if (n <= 0) return "rndis";
    std::string mode(buf, static_cast<size_t>(n));
    while (!mode.empty() && (mode.back() == '\n' || mode.back() == '\r' || mode.back() == ' ')) {
        mode.pop_back();
    }
    mode = NormalizeUsbMode(mode);
    return IsValidUsbMode(mode) ? mode : "rndis";
}

bool ConfigureUsbNetInterface(const std::string& iface, const UsbNetSubnet& subnet) {
    if (iface.empty() || iface.size() >= IFNAMSIZ) return false;
    const int fd = ::socket(AF_INET, SOCK_DGRAM | SOCK_CLOEXEC, 0);
    if (fd < 0) return false;

    ifreq ifr{};
    std::strncpy(ifr.ifr_name, iface.c_str(), IFNAMSIZ - 1);

    auto* addr = reinterpret_cast<sockaddr_in*>(&ifr.ifr_addr);
    addr->sin_family = AF_INET;
    addr->sin_addr.s_addr = htonl(subnet.phone_ip_host);
    if (::ioctl(fd, SIOCSIFADDR, &ifr) != 0) {
        ::close(fd);
        return false;
    }

    auto* mask = reinterpret_cast<sockaddr_in*>(&ifr.ifr_netmask);
    mask->sin_family = AF_INET;
    mask->sin_addr.s_addr = htonl(subnet.netmask_host);
    (void)::ioctl(fd, SIOCSIFNETMASK, &ifr);

    auto* brd = reinterpret_cast<sockaddr_in*>(&ifr.ifr_broadaddr);
    brd->sin_family = AF_INET;
    brd->sin_addr.s_addr = htonl(subnet.broadcast_host);
    (void)::ioctl(fd, SIOCSIFBRDADDR, &ifr);

    if (::ioctl(fd, SIOCGIFFLAGS, &ifr) == 0) {
        ifr.ifr_flags |= (IFF_UP | IFF_RUNNING | IFF_BROADCAST);
        (void)::ioctl(fd, SIOCSIFFLAGS, &ifr);
    }
    ::close(fd);
#ifdef __ANDROID__
    // Android netd policy routing omits `lookup main`; add a high-priority rule (pref 9000)
    // and local_network (table 97) route so SYN-ACKs & UDP replies always egress via the USB iface.
    (void)RunArgvWithTimeout({"/system/bin/ip", "route", "replace", subnet.cidr_network,
                              "dev", iface, "scope", "link", "src", subnet.phone_ip,
                              "table", "main"}, 2000, false);
    (void)RunArgvWithTimeout({"/system/bin/ip", "route", "replace", subnet.cidr_network,
                              "dev", iface, "scope", "link", "src", subnet.phone_ip,
                              "table", "97"}, 2000, false);
    (void)RunArgvWithTimeout({"/system/bin/ip", "rule", "del", "to", "10.99.0.0/16",
                              "lookup", "main", "pref", "9000"}, 2000, false);
    (void)RunArgvWithTimeout({"/system/bin/ip", "rule", "add", "to", "10.99.0.0/16",
                              "lookup", "main", "pref", "9000"}, 2000, false);
#endif
    return true;
}

void RunUsbNetMonitorLoop(std::string hw_serial, std::string cache_dir) {
    (void)hw_serial;
    const UsbNetSubnet subnet = GetBootUsbNetSubnet();
    int dhcp_fd = -1;
    std::string bound_iface;
    int tick_counter = 0;

    for (;;) {
        if (++tick_counter >= 4) {  // Enforce configured USB mode every ~2 seconds after boot.
            tick_counter = 0;
            EnforceUsbModeIfNeeded(cache_dir);
        }

        const std::string active_iface = DetectActiveUsbNetInterface();
        if (active_iface.empty()) {
            if (dhcp_fd >= 0) {
                ::close(dhcp_fd);
                dhcp_fd = -1;
                bound_iface.clear();
            }
            ::usleep(500000);
            continue;
        }

        uint32_t current_ip = 0;
        bool is_up = false;
        const bool has_ip = ReadInterfaceIpv4Host(active_iface, &current_ip, &is_up);
        if (!has_ip || !is_up || current_ip != subnet.phone_ip_host) {
            (void)ConfigureUsbNetInterface(active_iface, subnet);
            if (dhcp_fd >= 0 && bound_iface != active_iface) {
                ::close(dhcp_fd);
                dhcp_fd = -1;
                bound_iface.clear();
            }
        }

        if (dhcp_fd < 0 || bound_iface != active_iface) {
            if (dhcp_fd >= 0) ::close(dhcp_fd);
            dhcp_fd = OpenDhcpSocket(active_iface);
            bound_iface = (dhcp_fd >= 0) ? active_iface : std::string{};
        }

        if (dhcp_fd < 0) {
            ::usleep(500000);
            continue;
        }

        pollfd pfd{};
        pfd.fd = dhcp_fd;
        pfd.events = POLLIN;
        const int pr = ::poll(&pfd, 1, 500);
        if (pr <= 0 || (pfd.revents & POLLIN) == 0) {
            continue;
        }

        uint8_t buf[1500];
        sockaddr_in src{};
        socklen_t src_len = sizeof(src);
        const ssize_t n = ::recvfrom(dhcp_fd, buf, sizeof(buf), 0,
                                     reinterpret_cast<sockaddr*>(&src), &src_len);
        if (n < 240) continue;

        const auto reply = BuildGatewaylessDhcpReply(
            std::span<const uint8_t>(buf, static_cast<size_t>(n)), subnet);
        if (!reply.has_value()) continue;

        sockaddr_in dst{};
        dst.sin_family = AF_INET;
        dst.sin_port = htons(kDhcpClientPort);
        // Always broadcast reply on the point-to-point /30 USB link so Windows DHCP client
        // accepts OFFER/ACK before its IP stack is configured.
        dst.sin_addr.s_addr = htonl(INADDR_BROADCAST);
        (void)::sendto(dhcp_fd, reply->data(), reply->size(), 0,
                       reinterpret_cast<const sockaddr*>(&dst), sizeof(dst));
    }
}

}  // namespace darklor
