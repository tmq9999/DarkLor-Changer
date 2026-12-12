#include "darklor/profile_kv.h"
#include "darklor/darklor_num.h"
#include "darklor/rpc_protocol.h"
#include "darklor/early_init.h"

#include <cerrno>
#include <fcntl.h>
#include <csignal>
#include <cstring>
#include <optional>
#include <string>
#include <string_view>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/un.h>
#include <unistd.h>

namespace {

constexpr const char* kDefaultSocket = "/dev/socket/darklord";
constexpr const char* kDefaultSecret = "/system/etc/darklor_auth.key";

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
        // DecodeRequest needs stream bytes too. Inspect stream_bytes by decoding after reading it.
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
    // POSIX read — no iostreams: bionic static libc++ has no locale facets,
    // and every std::ifstream read goes through std::locale::use_facet.
    const int fd = ::open(path.c_str(), O_RDONLY | O_CLOEXEC);
    if (fd < 0) return {};
    char buf[256];
    const ssize_t n = ::read(fd, buf, sizeof(buf) - 1);
    ::close(fd);
    if (n <= 0) return {};
    std::string secret(buf, static_cast<size_t>(n));
    while (!secret.empty() && (secret.back() == '\n' || secret.back() == '\r' || secret.back() == ' ' || secret.back() == '\t')) {
        secret.pop_back();
    }
    return secret;
}


void DebugLog(const char* msg) {
    const int fd = ::open("/dev/kmsg", O_WRONLY | O_CLOEXEC);
    if (fd >= 0) {
        static constexpr char kPrefix[] = "<6>darklord: ";
        (void)WriteAll(fd, reinterpret_cast<const uint8_t*>(kPrefix), sizeof(kPrefix) - 1);
        (void)WriteAll(fd, reinterpret_cast<const uint8_t*>(msg), std::strlen(msg));
        static constexpr uint8_t kNl = '\n';
        (void)WriteAll(fd, &kNl, 1);
        ::close(fd);
    }
}

int Serve(const std::string& socket_path, const std::string& secret) {
    ::signal(SIGPIPE, SIG_IGN);
    // Prefer the socket init created for us via the rc `socket` directive —
    // it carries the correct darklord_socket SELinux label. Self-binding would
    // unlink+recreate it with whatever type_transition yields, and adbd's
    // connect rules are written for the labeled socket.
    int server = -1;
    bool need_listen = false;
    const char* env = ::getenv("ANDROID_SOCKET_darklord");
    if (env != nullptr) {
        server = static_cast<int>(darklor::ParseUlong(env, 0));
        if (server > 0) {
            const int flags = ::fcntl(server, F_GETFD);
            if (flags >= 0) {
                (void)::fcntl(server, F_SETFD, flags | FD_CLOEXEC);
            }
        }
        // init binds but does NOT listen on handed-down sockets — we must listen.
        need_listen = true;
        { char b[160]; int n = std::snprintf(b, sizeof(b), "darklord: env='%s' fd=%d", env, server); if (n > 0) { b[n < 160 ? n : 159] = 0; DebugLog(b); } }
    } else {
        DebugLog("darklord: no ANDROID_SOCKET env, self-binding");
    }
    if (server <= 0) {
        server = ::socket(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC, 0);
        if (server < 0) { DebugLog("darklord: socket() failed"); return 1; }
        ::unlink(socket_path.c_str());

        sockaddr_un addr{};
        addr.sun_family = AF_UNIX;
        if (socket_path.size() >= sizeof(addr.sun_path)) return 1;
        std::strncpy(addr.sun_path, socket_path.c_str(), sizeof(addr.sun_path) - 1);
        if (::bind(server, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) != 0) { char b[96]; int n = std::snprintf(b, sizeof(b), "darklord: bind failed errno=%d", errno); if (n>0) DebugLog(b); return 1; }
        ::chmod(socket_path.c_str(), 0660);
        if (::listen(server, 16) != 0) { DebugLog("darklord: listen failed"); return 1; }
    }

    if (need_listen && ::listen(server, 16) != 0) { DebugLog("darklord: listen failed on env fd"); return 1; }
    DebugLog("darklord: entering accept loop");
    for (;;) {
        const int client = ::accept4(server, nullptr, nullptr, SOCK_CLOEXEC);
        if (client < 0) {
            if (errno == EINTR) continue;
            return 1;
        }

        ucred cred{};
        socklen_t cred_len = sizeof(cred);
        if (::getsockopt(client, SOL_SOCKET, SO_PEERCRED, &cred, &cred_len) != 0) {
            ::close(client);
            continue;
        }
        darklor::RpcSession session(secret);
        { char b[128]; int n = std::snprintf(b, sizeof(b), "darklord: client peer uid=%u pid=%u", cred.uid, cred.pid); if (n > 0) DebugLog(b); }
        if (!session.VerifyPeerUid(cred.uid)) {
            DebugLog("darklord: peer rejected");
            ::close(client);
            continue;
        }
        DebugLog("darklord: peer accepted");

        for (;;) {
            const auto frame = ReadFrame(client);
            if (!frame.has_value()) { DebugLog("darklord: readframe nullopt"); break; }
            const auto request = darklor::DecodeRequest(*frame);
            if (!request.has_value()) { DebugLog("darklord: decode nullopt"); break; }
            DebugLog("darklord: dispatching");
            const auto response = darklor::EncodeResponse(session.Dispatch(*request));
            if (!WriteAll(client, response.data(), response.size())) break;
        }
        ::close(client);
    }
}

}  // namespace

int main(int argc, char** argv) {
    std::string socket_path = kDefaultSocket;
    std::string secret_path = kDefaultSecret;
    for (int i = 1; i < argc; ++i) {
        const std::string_view arg(argv[i]);
        if (arg == "--socket" && i + 1 < argc) {
            socket_path = argv[++i];
        } else if (arg == "--secret-file" && i + 1 < argc) {
            secret_path = argv[++i];
        } else if (arg == "--early-init") {
            if (darklor::PushKernelStateFromProfile("/cache/darklor/profile.kv", "/dev/darklor_ctl")) {
                DebugLog("darklord: kernel state pushed from profile");
            } else {
                DebugLog("darklord: early-init kernel push skipped (no profile or ctl)");
            }
            return 0;
        }
    }
    const std::string secret = LoadSecret(secret_path);
    DebugLog("darklord: starting, secret len check done");
    if (secret.empty()) {
        static const char msg[] = "darklord: missing or invalid secret file\n";
        (void)WriteAll(STDERR_FILENO, reinterpret_cast<const uint8_t*>(msg), sizeof(msg) - 1);
        return 1;
    }
    return Serve(socket_path, secret);
}
