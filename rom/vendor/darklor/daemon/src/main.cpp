#include "darklor/darklor_num.h"
#include "darklor/early_init.h"
#include "darklor/profile_kv.h"
#include "darklor/rpc_protocol.h"
#include "darklor/tproxy_manager.h"
#include "darklor/usb_net_ctl.h"

#ifdef __ANDROID__
#include <android-base/properties.h>
#endif

#include <arpa/inet.h>
#include <atomic>
#include <cctype>
#include <cerrno>
#include <chrono>
#include <csignal>
#include <cstdio>
#include <cstring>
#include <fcntl.h>
#include <map>
#include <mutex>
#include <netinet/in.h>
#include <netinet/tcp.h>
#include <optional>
#include <poll.h>
#include <string>
#include <string_view>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/time.h>
#include <sys/un.h>
#include <thread>
#include <unistd.h>
#include <vector>

namespace {

constexpr const char* kDefaultSocket = "/dev/socket/darklord";
constexpr const char* kDefaultSecret = "/system/etc/darklor_auth.key";
constexpr const char* kDefaultCacheDir = "/cache/darklor";
constexpr int kMaxConcurrentClients = 32;
constexpr int kMaxAuthFailuresPerWindow = 5;
constexpr int kAuthWindowSeconds = 60;
constexpr int kAuthLockoutSeconds = 60;

std::atomic<int> g_active_clients{0};

struct AuthRateEntry {
    int failures = 0;
    int64_t window_start = 0;
    int64_t blocked_until = 0;
};

class AuthRateLimiter {
 public:
    bool IsBlocked(const std::string& peer_ip) {
        if (peer_ip.empty()) return false;
        const int64_t now = NowSeconds();
        std::lock_guard<std::mutex> lock(mu_);
        const auto it = entries_.find(peer_ip);
        if (it == entries_.end()) return false;
        return now < it->second.blocked_until;
    }

    void RecordFailure(const std::string& peer_ip) {
        if (peer_ip.empty()) return;
        const int64_t now = NowSeconds();
        std::lock_guard<std::mutex> lock(mu_);
        if (entries_.size() > 256) {
            for (auto it = entries_.begin(); it != entries_.end();) {
                if (now >= it->second.blocked_until && now - it->second.window_start > kAuthWindowSeconds) {
                    it = entries_.erase(it);
                } else {
                    ++it;
                }
            }
        }
        auto& e = entries_[peer_ip];
        if (e.window_start == 0 || now - e.window_start > kAuthWindowSeconds) {
            e.window_start = now;
            e.failures = 0;
        }
        ++e.failures;
        if (e.failures >= kMaxAuthFailuresPerWindow) {
            e.blocked_until = now + kAuthLockoutSeconds;
            e.failures = 0;
        }
    }

    void RecordSuccess(const std::string& peer_ip) {
        if (peer_ip.empty()) return;
        std::lock_guard<std::mutex> lock(mu_);
        entries_.erase(peer_ip);
    }

 private:
    static int64_t NowSeconds() {
        return std::chrono::duration_cast<std::chrono::seconds>(
                   std::chrono::steady_clock::now().time_since_epoch())
            .count();
    }

    std::mutex mu_;
    std::map<std::string, AuthRateEntry> entries_;
};

AuthRateLimiter g_rate_limiter;

bool ReadExact(int fd, uint8_t* data, size_t size) {
    size_t done = 0;
    while (done < size) {
        const ssize_t n = ::read(fd, data + done, size - done);
        if (n < 0) {
            if (errno == EINTR) continue;
            return false;
        }
        if (n == 0) return false;
        done += static_cast<size_t>(n);
    }
    return true;
}

bool WriteAll(int fd, const uint8_t* data, size_t size) {
    size_t done = 0;
    while (done < size) {
        const ssize_t n = ::write(fd, data + done, size - done);
        if (n < 0) {
            if (errno == EINTR) continue;
            return false;
        }
        done += static_cast<size_t>(n);
    }
    return true;
}

std::optional<std::vector<uint8_t>> ReadFrame(int fd) {
    uint8_t header_len[4];
    if (!ReadExact(fd, header_len, sizeof(header_len))) return std::nullopt;
    const uint32_t len = (static_cast<uint32_t>(header_len[0]) << 24U) |
                         (static_cast<uint32_t>(header_len[1]) << 16U) |
                         (static_cast<uint32_t>(header_len[2]) << 8U) |
                         static_cast<uint32_t>(header_len[3]);
    if (len == 0 || len > darklor::kRpcMaxHeaderBytes) return std::nullopt;
    std::vector<uint8_t> frame(4 + len);
    std::memcpy(frame.data(), header_len, 4);
    if (!ReadExact(fd, frame.data() + 4, len)) return std::nullopt;
    const auto first = darklor::DecodeRequest(frame);
    if (!first.has_value()) {
        const std::string_view header(reinterpret_cast<const char*>(frame.data() + 4), len);
        const auto marker = header.find("\"stream_bytes\":");
        if (marker == std::string_view::npos) return std::nullopt;
        size_t pos = marker + 15;
        size_t end = pos;
        while (end < header.size() && header[end] >= '0' && header[end] <= '9') ++end;
        const uint64_t stream_len = darklor::ParseUllong(header.substr(pos, end - pos));
        if (stream_len > darklor::kRpcMaxStreamBytes) return std::nullopt;
        frame.resize(4 + len + stream_len);
        if (!ReadExact(fd, frame.data() + 4 + len, stream_len)) return std::nullopt;
    }
    return frame;
}

std::string LoadSecret(const std::string& path) {
    const int fd = ::open(path.c_str(), O_RDONLY | O_CLOEXEC);
    if (fd < 0) return {};
    char buf[256];
    const ssize_t n = ::read(fd, buf, sizeof(buf) - 1);
    ::close(fd);
    if (n <= 0) return {};
    std::string secret(buf, static_cast<size_t>(n));
    while (!secret.empty() &&
           (secret.back() == '\n' || secret.back() == '\r' || secret.back() == ' ' || secret.back() == '\t')) {
        secret.pop_back();
    }
    return secret;
}

void DebugLog(const char* msg) {
    const int fd = ::open("/dev/kmsg", O_WRONLY | O_CLOEXEC);
    if (fd >= 0) {
        std::string line = "<6>darklord: ";
        line += msg;
        line.push_back('\n');
        (void)WriteAll(fd, reinterpret_cast<const uint8_t*>(line.data()), line.size());
        ::close(fd);
    }
}

std::optional<std::string> ReadFileBounded(const std::string& path, size_t max_bytes) {
    const int fd = ::open(path.c_str(), O_RDONLY | O_CLOEXEC);
    if (fd < 0) return std::nullopt;
    std::string raw(max_bytes, '\0');
    size_t total = 0;
    while (total < max_bytes) {
        const ssize_t n = ::read(fd, raw.data() + total, max_bytes - total);
        if (n < 0) {
            if (errno == EINTR) continue;
            ::close(fd);
            return std::nullopt;
        }
        if (n == 0) break;
        total += static_cast<size_t>(n);
    }
    ::close(fd);
    raw.resize(total);
    return raw;
}

darklor::DiscoveryDeviceInfo BuildLiveDiscoveryInfo(const std::string& cache_dir, uint16_t tcp_port) {
    darklor::DiscoveryDeviceInfo info;
    info.hw_serial = darklor::ReadHardwareSerial();
    info.tcp_port = tcp_port;
    const auto subnet = darklor::GetBootUsbNetSubnet();
    info.usb_ip = subnet.phone_ip;
    info.usb_iface = darklor::DetectActiveUsbNetInterface();
    info.lan_ip = darklor::DetectLanIpv4();
    info.usb_mode = darklor::ReadPersistedUsbMode(cache_dir);
    info.keybox_present = ::access((cache_dir + "/keybox.xml").c_str(), R_OK) == 0;
    info.pif_present = ::access((cache_dir + "/pif.json").c_str(), R_OK) == 0;

    if (const auto raw = ReadFileBounded(cache_dir + "/profile.kv", darklor::kProfileKvMaxSize)) {
        if (const auto parsed = darklor::ParseAndVerifyProfileKv(*raw)) {
            info.profile_loaded = true;
            if (const auto it = parsed->find("BUILD_MODEL"); it != parsed->end()) info.model = it->second;
            if (const auto it = parsed->find("BUILD_BRAND"); it != parsed->end()) info.brand = it->second;
        }
    }
    info.proxy_active = darklor::TproxyManager(cache_dir).IsActive();
#ifdef __ANDROID__
    info.usb_config = android::base::GetProperty("sys.usb.config", "");
    info.adbd_running = android::base::GetProperty("init.svc.adbd", "") == "running";
#else
    info.usb_config = info.usb_mode;
    info.adbd_running = false;
#endif
    return info;
}

bool IsValidScidHex8(std::string_view scid) {
    if (scid.size() != 8) return false;
    for (const char c : scid) {
        const bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
        if (!ok) return false;
    }
    return true;
}

int ConnectAbstractScrcpySocket(std::string_view scid) {
    std::string name = "scrcpy_";
    for (const char c : scid) {
        name.push_back(static_cast<char>(std::tolower(static_cast<unsigned char>(c))));
    }
    sockaddr_un addr{};
    addr.sun_family = AF_UNIX;
    addr.sun_path[0] = '\0';
    if (1 + name.size() >= sizeof(addr.sun_path)) return -1;
    std::memcpy(addr.sun_path + 1, name.data(), name.size());
    const socklen_t addr_len =
        static_cast<socklen_t>(offsetof(sockaddr_un, sun_path) + 1 + name.size());

    for (int attempt = 0; attempt < 40; ++attempt) {
        const int fd = ::socket(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC, 0);
        if (fd < 0) return -1;
        if (::connect(fd, reinterpret_cast<const sockaddr*>(&addr), addr_len) == 0) {
            return fd;
        }
        ::close(fd);
        ::usleep(50000);
    }
    return -1;
}

void SpliceBidirectional(int client_fd, int scrcpy_fd) {
    // Clear RPC socket read timeout so idle screen stream stays open indefinitely.
    timeval zero_tv{};
    (void)::setsockopt(client_fd, SOL_SOCKET, SO_RCVTIMEO, &zero_tv, sizeof(zero_tv));

    std::vector<uint8_t> buf(65536);
    pollfd pfds[2]{};
    pfds[0].fd = client_fd;
    pfds[0].events = POLLIN;
    pfds[1].fd = scrcpy_fd;
    pfds[1].events = POLLIN;

    for (;;) {
        const int pr = ::poll(pfds, 2, 30000);
        if (pr < 0) {
            if (errno == EINTR) continue;
            break;
        }
        if (pr == 0) continue;

        if ((pfds[0].revents & (POLLIN | POLLERR | POLLHUP)) != 0) {
            const ssize_t n = ::read(client_fd, buf.data(), buf.size());
            if (n <= 0) break;
            if (!WriteAll(scrcpy_fd, buf.data(), static_cast<size_t>(n))) break;
        }
        if ((pfds[1].revents & (POLLIN | POLLERR | POLLHUP)) != 0) {
            const ssize_t n = ::read(scrcpy_fd, buf.data(), buf.size());
            if (n <= 0) break;
            if (!WriteAll(client_fd, buf.data(), static_cast<size_t>(n))) break;
        }
    }
}

void HandleClientConnection(int client, bool is_unix, std::string peer_ip,
                            std::string secret, std::string cache_dir) {
    struct ClientGuard {
        int fd;
        ~ClientGuard() {
            if (fd >= 0) ::close(fd);
            g_active_clients.fetch_sub(1, std::memory_order_relaxed);
        }
    } guard{client};

    darklor::RpcSession session(secret, cache_dir);
    if (is_unix) {
        ucred cred{};
        socklen_t cred_len = sizeof(cred);
        if (::getsockopt(client, SOL_SOCKET, SO_PEERCRED, &cred, &cred_len) != 0 ||
            !session.VerifyPeerUid(cred.uid)) {
            DebugLog("unix peer rejected");
            return;
        }
    } else {
        if (const auto local_uid = darklor::LookupLocalTcpPeerUid(client)) {
            if (darklor::IsRejectedLocalAppPeerUid(*local_uid)) {
                DebugLog("tcp local app peer rejected");
                return;
            }
        }
        int one = 1;
        (void)::setsockopt(client, IPPROTO_TCP, TCP_NODELAY, &one, sizeof(one));
        (void)::setsockopt(client, SOL_SOCKET, SO_KEEPALIVE, &one, sizeof(one));
        timeval tv{};
        tv.tv_sec = 120;
        (void)::setsockopt(client, SOL_SOCKET, SO_RCVTIMEO, &tv, sizeof(tv));
    }

    for (;;) {
        const auto frame = ReadFrame(client);
        if (!frame.has_value()) break;
        const auto request = darklor::DecodeRequest(*frame);
        if (!request.has_value()) break;

        if (!is_unix && request->cmd == "AUTH_VERIFY" && g_rate_limiter.IsBlocked(peer_ip)) {
            darklor::RpcResponse blocked;
            blocked.id = request->id;
            blocked.ok = false;
            blocked.error_code = "ERR_RATE_LIMITED";
            const auto enc = darklor::EncodeResponse(blocked);
            (void)WriteAll(client, enc.data(), enc.size());
            break;
        }

        if (request->cmd == "ATTACH_SCREEN_STREAM") {
            if (!session.authenticated()) {
                darklor::RpcResponse unauth;
                unauth.id = request->id;
                unauth.ok = false;
                unauth.error_code = "ERR_UNAUTHORIZED";
                const auto enc = darklor::EncodeResponse(unauth);
                (void)WriteAll(client, enc.data(), enc.size());
                continue;
            }
            const auto scid_it = request->payload.find("scid");
            if (scid_it == request->payload.end() || !IsValidScidHex8(scid_it->second)) {
                darklor::RpcResponse bad;
                bad.id = request->id;
                bad.ok = false;
                bad.error_code = "ERR_BAD_PAYLOAD";
                const auto enc = darklor::EncodeResponse(bad);
                (void)WriteAll(client, enc.data(), enc.size());
                continue;
            }
            const int scrcpy_fd = ConnectAbstractScrcpySocket(scid_it->second);
            if (scrcpy_fd < 0) {
                darklor::RpcResponse fail;
                fail.id = request->id;
                fail.ok = false;
                fail.error_code = "ERR_STREAM_UNAVAILABLE";
                const auto enc = darklor::EncodeResponse(fail);
                (void)WriteAll(client, enc.data(), enc.size());
                continue;
            }
            darklor::RpcResponse attached;
            attached.id = request->id;
            attached.ok = true;
            attached.data["attached"] = "true";
            attached.data["scid"] = scid_it->second;
            const auto enc = darklor::EncodeResponse(attached);
            if (WriteAll(client, enc.data(), enc.size())) {
                SpliceBidirectional(client, scrcpy_fd);
            }
            ::close(scrcpy_fd);
            break;
        }

        const auto resp = session.Dispatch(*request);
        if (!is_unix && request->cmd == "AUTH_VERIFY") {
            if (resp.ok) {
                g_rate_limiter.RecordSuccess(peer_ip);
            } else {
                g_rate_limiter.RecordFailure(peer_ip);
            }
        }
        const auto encoded = darklor::EncodeResponse(resp);
        if (!WriteAll(client, encoded.data(), encoded.size())) break;
    }
}

void RunUdpDiscoveryLoop(uint16_t udp_port, uint16_t tcp_port, std::string secret, std::string cache_dir) {
    const int fd = ::socket(AF_INET, SOCK_DGRAM | SOCK_CLOEXEC, IPPROTO_UDP);
    if (fd < 0) {
        DebugLog("udp discovery socket() failed");
        return;
    }
    int one = 1;
    (void)::setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &one, sizeof(one));
    (void)::setsockopt(fd, SOL_SOCKET, SO_BROADCAST, &one, sizeof(one));

    sockaddr_in addr{};
    addr.sin_family = AF_INET;
    addr.sin_port = htons(udp_port);
    addr.sin_addr.s_addr = htonl(INADDR_ANY);
    if (::bind(fd, reinterpret_cast<const sockaddr*>(&addr), sizeof(addr)) != 0) {
        ::close(fd);
        DebugLog("udp discovery bind() failed");
        return;
    }

    char buf[512];
    for (;;) {
        sockaddr_in src{};
        socklen_t src_len = sizeof(src);
        const ssize_t n = ::recvfrom(fd, buf, sizeof(buf), 0,
                                     reinterpret_cast<sockaddr*>(&src), &src_len);
        if (n <= 0) {
            if (errno == EINTR) continue;
            ::usleep(50000);
            continue;
        }
        const auto info = BuildLiveDiscoveryInfo(cache_dir, tcp_port);
        const auto reply = darklor::BuildDiscoveryReply(
            std::string_view(buf, static_cast<size_t>(n)), secret, info);
        if (!reply.has_value()) {
            // Silently drop all unauthenticated / malformed probes.
            continue;
        }
        (void)::sendto(fd, reply->data(), reply->size(), 0,
                       reinterpret_cast<const sockaddr*>(&src), src_len);
    }
}

int OpenUnixListener(const std::string& socket_path) {
    int server = -1;
    bool need_listen = false;
    const char* env = ::getenv("ANDROID_SOCKET_darklord");
    if (env != nullptr) {
        server = static_cast<int>(darklor::ParseUlong(env, 0));
        if (server > 0) {
            const int flags = ::fcntl(server, F_GETFD);
            if (flags >= 0) (void)::fcntl(server, F_SETFD, flags | FD_CLOEXEC);
            need_listen = true;
        }
    }
    if (server <= 0 && !socket_path.empty()) {
        server = ::socket(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC, 0);
        if (server < 0) return -1;
        ::unlink(socket_path.c_str());
        sockaddr_un addr{};
        addr.sun_family = AF_UNIX;
        if (socket_path.size() >= sizeof(addr.sun_path)) {
            ::close(server);
            return -1;
        }
        std::strncpy(addr.sun_path, socket_path.c_str(), sizeof(addr.sun_path) - 1);
        if (::bind(server, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) != 0) {
            ::close(server);
            return -1;
        }
        ::chmod(socket_path.c_str(), 0660);
        need_listen = true;
    }
    if (server >= 0 && need_listen && ::listen(server, 16) != 0) {
        ::close(server);
        return -1;
    }
    return server;
}

int OpenTcpListener(uint16_t tcp_port) {
    if (tcp_port == 0) return -1;
    const int fd = ::socket(AF_INET, SOCK_STREAM | SOCK_CLOEXEC, IPPROTO_TCP);
    if (fd < 0) return -1;
    int one = 1;
    (void)::setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &one, sizeof(one));
    sockaddr_in addr{};
    addr.sin_family = AF_INET;
    addr.sin_port = htons(tcp_port);
    addr.sin_addr.s_addr = htonl(INADDR_ANY);
    if (::bind(fd, reinterpret_cast<const sockaddr*>(&addr), sizeof(addr)) != 0 ||
        ::listen(fd, 32) != 0) {
        ::close(fd);
        return -1;
    }
    return fd;
}

int Serve(const std::string& socket_path, const std::string& cache_dir,
          const std::string& secret, uint16_t tcp_port, uint16_t udp_port, bool enable_usb_net) {
    ::signal(SIGPIPE, SIG_IGN);

    const int unix_fd = OpenUnixListener(socket_path);
    const int tcp_fd = OpenTcpListener(tcp_port);
    if (unix_fd < 0 && tcp_fd < 0) {
        DebugLog("failed opening both unix and tcp listeners");
        return 1;
    }

    (void)darklor::SyncKeyboxMeta(cache_dir);
    {
        const auto boot_kres = darklor::PushKernelStateDetailed(
            (cache_dir + "/profile.kv").c_str(), "/dev/darklor_ctl");
        if (boot_kres.ok) {
            DebugLog("boot kernel state pushed from profile");
        }
    }
    (void)darklor::TproxyManager(cache_dir).InstallPermanentGuard();
    if (udp_port > 0) {
        std::thread(RunUdpDiscoveryLoop, udp_port, tcp_port, secret, cache_dir).detach();
    }
    if (enable_usb_net) {
        std::thread(darklor::RunUsbNetMonitorLoop, darklor::ReadHardwareSerial(), cache_dir).detach();
    }
    if (const auto raw_proxy = ReadFileBounded(cache_dir + "/proxy.conf", 4096)) {
        if (const auto boot_spec = darklor::ParseProxyConfig(*raw_proxy)) {
            darklor::TproxyManager boot_tproxy(cache_dir);
            const auto boot_res = boot_tproxy.Apply(*boot_spec);
            DebugLog(boot_res.ok ? "boot proxy restored" : "boot proxy restore failed");
        }
    }

    {
        char b[160];
        std::snprintf(b, sizeof(b), "listening unix_fd=%d tcp_fd=%d tcp_port=%u udp_port=%u usb_net=%d",
                      unix_fd, tcp_fd, static_cast<unsigned>(tcp_port),
                      static_cast<unsigned>(udp_port), enable_usb_net ? 1 : 0);
        DebugLog(b);
    }

    for (;;) {
        pollfd pfds[2]{};
        nfds_t nfds = 0;
        int unix_idx = -1;
        int tcp_idx = -1;
        if (unix_fd >= 0) {
            unix_idx = static_cast<int>(nfds);
            pfds[nfds].fd = unix_fd;
            pfds[nfds].events = POLLIN;
            ++nfds;
        }
        if (tcp_fd >= 0) {
            tcp_idx = static_cast<int>(nfds);
            pfds[nfds].fd = tcp_fd;
            pfds[nfds].events = POLLIN;
            ++nfds;
        }

        const int pr = ::poll(pfds, nfds, -1);
        if (pr < 0) {
            if (errno == EINTR) continue;
            return 1;
        }

        auto dispatch_accept = [&](int client_fd, bool is_unix, std::string peer_ip) {
            if (client_fd < 0) return;
            if (g_active_clients.fetch_add(1, std::memory_order_relaxed) >= kMaxConcurrentClients) {
                g_active_clients.fetch_sub(1, std::memory_order_relaxed);
                ::close(client_fd);
                return;
            }
            std::thread(HandleClientConnection, client_fd, is_unix, std::move(peer_ip), secret, cache_dir)
                .detach();
        };

        if (unix_idx >= 0 && (pfds[unix_idx].revents & POLLIN) != 0) {
            const int c = ::accept4(unix_fd, nullptr, nullptr, SOCK_CLOEXEC);
            dispatch_accept(c, true, {});
        }
        if (tcp_idx >= 0 && (pfds[tcp_idx].revents & POLLIN) != 0) {
            sockaddr_in peer{};
            socklen_t peer_len = sizeof(peer);
            const int c = ::accept4(tcp_fd, reinterpret_cast<sockaddr*>(&peer), &peer_len, SOCK_CLOEXEC);
            char ip_buf[INET_ADDRSTRLEN]{};
            if (c >= 0) {
                (void)::inet_ntop(AF_INET, &peer.sin_addr, ip_buf, sizeof(ip_buf));
            }
            dispatch_accept(c, false, std::string(ip_buf));
        }
    }
}

}  // namespace

int main(int argc, char** argv) {
    std::string socket_path = kDefaultSocket;
    std::string secret_path = kDefaultSecret;
    std::string cache_dir = kDefaultCacheDir;
    uint16_t tcp_port = darklor::kControlTcpPort;
    uint16_t udp_port = darklor::kDiscoveryUdpPort;
#ifdef __ANDROID__
    bool enable_usb_net = true;
#else
    bool enable_usb_net = false;
#endif

    for (int i = 1; i < argc; ++i) {
        const std::string_view arg(argv[i]);
        if (arg == "--socket" && i + 1 < argc) {
            socket_path = argv[++i];
        } else if (arg == "--secret-file" && i + 1 < argc) {
            secret_path = argv[++i];
        } else if (arg == "--cache-dir" && i + 1 < argc) {
            cache_dir = argv[++i];
        } else if (arg == "--tcp-port" && i + 1 < argc) {
            tcp_port = static_cast<uint16_t>(darklor::ParseUlong(argv[++i], 0));
        } else if (arg == "--udp-port" && i + 1 < argc) {
            udp_port = static_cast<uint16_t>(darklor::ParseUlong(argv[++i], 0));
        } else if (arg == "--no-usb-net") {
            enable_usb_net = false;
        } else if (arg == "--early-init") {
            (void)darklor::SyncKeyboxMeta("/cache/darklor");
            if (darklor::PushKernelStateFromProfile("/cache/darklor/profile.kv", "/dev/darklor_ctl")) {
                DebugLog("kernel state pushed from profile");
            } else {
                DebugLog("early-init kernel push skipped (no profile or ctl)");
            }
            return 0;
        }
    }

    const std::string secret = LoadSecret(secret_path);
    if (secret.empty()) {
        static const char msg[] = "darklord: missing or invalid secret file\n";
        (void)WriteAll(STDERR_FILENO, reinterpret_cast<const uint8_t*>(msg), sizeof(msg) - 1);
        return 1;
    }
    return Serve(socket_path, cache_dir, secret, tcp_port, udp_port, enable_usb_net);
}
