#include <arpa/inet.h>
#include <algorithm>
#include <atomic>
#include <cerrno>
#include <csignal>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fcntl.h>
#include <linux/netfilter_ipv4.h>
#include <netdb.h>
#include <netinet/in.h>
#include <netinet/tcp.h>
#include <poll.h>
#include <string>
#include <string_view>
#include <sys/socket.h>
#include <sys/time.h>
#include <sys/types.h>
#include <thread>
#include <unistd.h>

#ifndef SO_ORIGINAL_DST
#define SO_ORIGINAL_DST 80
#endif

namespace {

constexpr int kConnectTimeoutMs = 8000;
constexpr int kHandshakeTimeoutSec = 12;
constexpr int kMaxConcurrentWorkers = 256;
std::atomic<int> g_active_workers{0};

struct Config {
    std::string scheme = "socks5";
    std::string host;
    uint16_t port = 0;
    std::string user;
    std::string pass;
    bool fail_closed = true;
};

struct WorkerGuard {
    bool accepted = false;
    WorkerGuard() {
        if (g_active_workers.fetch_add(1, std::memory_order_relaxed) < kMaxConcurrentWorkers) {
            accepted = true;
        } else {
            g_active_workers.fetch_sub(1, std::memory_order_relaxed);
        }
    }
    ~WorkerGuard() {
        if (accepted) {
            g_active_workers.fetch_sub(1, std::memory_order_relaxed);
        }
    }
};

void SetSocketTimeouts(int fd, int seconds) {
    timeval tv{};
    tv.tv_sec = seconds;
    (void)setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &tv, sizeof(tv));
    (void)setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &tv, sizeof(tv));
}

void EnableTcpNoDelay(int fd) {
    int one = 1;
    (void)setsockopt(fd, IPPROTO_TCP, TCP_NODELAY, &one, sizeof(one));
    (void)setsockopt(fd, SOL_SOCKET, SO_KEEPALIVE, &one, sizeof(one));
}

bool WriteAll(int fd, const void* data, size_t size) {
    const uint8_t* p = static_cast<const uint8_t*>(data);
    while (size > 0) {
        const ssize_t n = write(fd, p, size);
        if (n < 0) {
            if (errno == EINTR) continue;
            return false;
        }
        if (n == 0) return false;
        p += n;
        size -= static_cast<size_t>(n);
    }
    return true;
}

bool ReadAll(int fd, void* data, size_t size) {
    uint8_t* p = static_cast<uint8_t*>(data);
    while (size > 0) {
        const ssize_t n = read(fd, p, size);
        if (n < 0) {
            if (errno == EINTR) continue;
            return false;
        }
        if (n == 0) return false;
        p += n;
        size -= static_cast<size_t>(n);
    }
    return true;
}

std::string Base64Encode(std::string_view input) {
    static constexpr char kTable[] =
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    std::string out;
    out.reserve(((input.size() + 2) / 3) * 4);
    size_t i = 0;
    while (i + 3 <= input.size()) {
        const uint32_t v = (static_cast<uint32_t>(static_cast<uint8_t>(input[i])) << 16U) |
                           (static_cast<uint32_t>(static_cast<uint8_t>(input[i + 1])) << 8U) |
                           static_cast<uint32_t>(static_cast<uint8_t>(input[i + 2]));
        out.push_back(kTable[(v >> 18U) & 0x3fU]);
        out.push_back(kTable[(v >> 12U) & 0x3fU]);
        out.push_back(kTable[(v >> 6U) & 0x3fU]);
        out.push_back(kTable[v & 0x3fU]);
        i += 3;
    }
    const size_t rem = input.size() - i;
    if (rem == 1) {
        const uint32_t v = static_cast<uint32_t>(static_cast<uint8_t>(input[i])) << 16U;
        out.push_back(kTable[(v >> 18U) & 0x3fU]);
        out.push_back(kTable[(v >> 12U) & 0x3fU]);
        out.push_back('=');
        out.push_back('=');
    } else if (rem == 2) {
        const uint32_t v = (static_cast<uint32_t>(static_cast<uint8_t>(input[i])) << 16U) |
                           (static_cast<uint32_t>(static_cast<uint8_t>(input[i + 1])) << 8U);
        out.push_back(kTable[(v >> 18U) & 0x3fU]);
        out.push_back(kTable[(v >> 12U) & 0x3fU]);
        out.push_back(kTable[(v >> 6U) & 0x3fU]);
        out.push_back('=');
    }
    return out;
}

Config LoadConfig(const char* path) {
    Config cfg;
    FILE* f = fopen(path, "r");
    if (!f) return cfg;
    char line[512];
    while (fgets(line, sizeof(line), f)) {
        char* eq = strchr(line, '=');
        if (!eq) continue;
        *eq++ = 0;
        eq[strcspn(eq, "\r\n")] = 0;
        if (!strcmp(line, "scheme")) cfg.scheme = eq;
        else if (!strcmp(line, "host")) cfg.host = eq;
        else if (!strcmp(line, "port")) cfg.port = static_cast<uint16_t>(atoi(eq));
        else if (!strcmp(line, "user")) cfg.user = eq;
        else if (!strcmp(line, "pass")) cfg.pass = eq;
        else if (!strcmp(line, "fail_closed")) cfg.fail_closed = strcmp(eq, "0") != 0;
    }
    fclose(f);
    return cfg;
}

bool ConnectWithTimeout(int fd, const sockaddr* addr, socklen_t addrlen, int timeout_ms) {
    const int flags = fcntl(fd, F_GETFL, 0);
    if (flags < 0) return false;
    if (fcntl(fd, F_SETFL, flags | O_NONBLOCK) != 0) return false;

    const int rc = connect(fd, addr, addrlen);
    if (rc == 0) {
        (void)fcntl(fd, F_SETFL, flags);
        return true;
    }
    if (errno != EINPROGRESS) {
        return false;
    }

    pollfd pfd{};
    pfd.fd = fd;
    pfd.events = POLLOUT;
    int prc = 0;
    do {
        prc = poll(&pfd, 1, timeout_ms);
    } while (prc < 0 && errno == EINTR);
    if (prc <= 0) {
        return false;
    }

    int so_err = 0;
    socklen_t err_len = sizeof(so_err);
    if (getsockopt(fd, SOL_SOCKET, SO_ERROR, &so_err, &err_len) != 0 || so_err != 0) {
        return false;
    }
    (void)fcntl(fd, F_SETFL, flags);
    return true;
}

int ConnectTcp(const std::string& host, uint16_t port) {
    addrinfo hints{};
    hints.ai_family = AF_UNSPEC;
    hints.ai_socktype = SOCK_STREAM;
    addrinfo* result = nullptr;
    const std::string service = std::to_string(port);
    if (getaddrinfo(host.c_str(), service.c_str(), &hints, &result) != 0) return -1;
    int fd = -1;
    for (addrinfo* ai = result; ai; ai = ai->ai_next) {
        fd = socket(ai->ai_family, ai->ai_socktype | SOCK_CLOEXEC, ai->ai_protocol);
        if (fd >= 0 && ConnectWithTimeout(fd, ai->ai_addr, ai->ai_addrlen, kConnectTimeoutMs)) {
            EnableTcpNoDelay(fd);
            SetSocketTimeouts(fd, kHandshakeTimeoutSec);
            break;
        }
        if (fd >= 0) close(fd);
        fd = -1;
    }
    freeaddrinfo(result);
    return fd;
}

bool Socks5Connect(int upstream, const sockaddr_in& dst, const Config& cfg) {
    const bool auth = !cfg.user.empty();
    uint8_t hello[4] = {0x05, static_cast<uint8_t>(auth ? 2 : 1), 0x00, 0x02};
    if (!WriteAll(upstream, hello, auth ? 4 : 3)) return false;
    uint8_t method[2];
    if (!ReadAll(upstream, method, 2) || method[0] != 0x05) return false;
    if (method[1] == 0x02) {
        if (!auth) return false;
        uint8_t req[3 + 255 + 255];
        req[0] = 0x01;
        req[1] = static_cast<uint8_t>(std::min<size_t>(cfg.user.size(), 255));
        memcpy(req + 2, cfg.user.data(), req[1]);
        req[2 + req[1]] = static_cast<uint8_t>(std::min<size_t>(cfg.pass.size(), 255));
        memcpy(req + 3 + req[1], cfg.pass.data(), req[2 + req[1]]);
        if (!WriteAll(upstream, req, 3 + req[1] + req[2 + req[1]])) return false;
        uint8_t auth_resp[2];
        if (!ReadAll(upstream, auth_resp, 2) || auth_resp[1] != 0) return false;
    } else if (method[1] != 0x00) {
        return false;
    }

    uint8_t req[10] = {0x05, 0x01, 0x00, 0x01};
    memcpy(req + 4, &dst.sin_addr, 4);
    memcpy(req + 8, &dst.sin_port, 2);
    if (!WriteAll(upstream, req, sizeof(req))) return false;
    uint8_t resp[4];
    if (!ReadAll(upstream, resp, 4) || resp[0] != 0x05 || resp[1] != 0) return false;
    size_t skip = resp[3] == 1 ? 6 : resp[3] == 4 ? 18 : 0;
    uint8_t domain_len = 0;
    if (resp[3] == 3) {
        if (!ReadAll(upstream, &domain_len, 1)) return false;
        skip = static_cast<size_t>(domain_len) + 2;
    }
    if (skip == 0 || skip > 260) return false;
    uint8_t discard[260];
    return ReadAll(upstream, discard, skip);
}

bool HttpConnect(int upstream, const sockaddr_in& dst, const Config& cfg) {
    char ip_buf[INET_ADDRSTRLEN]{};
    if (!inet_ntop(AF_INET, &dst.sin_addr, ip_buf, sizeof(ip_buf))) return false;
    const std::string target = std::string(ip_buf) + ":" + std::to_string(ntohs(dst.sin_port));

    std::string req = "CONNECT " + target + " HTTP/1.1\r\nHost: " + target + "\r\n";
    if (!cfg.user.empty()) {
        req += "Proxy-Authorization: Basic " + Base64Encode(cfg.user + ":" + cfg.pass) + "\r\n";
    }
    req += "\r\n";
    if (!WriteAll(upstream, req.data(), req.size())) return false;

    std::string hdr;
    hdr.reserve(256);
    char ch = 0;
    while (hdr.size() < 8192) {
        if (!ReadAll(upstream, &ch, 1)) return false;
        hdr.push_back(ch);
        if (hdr.size() >= 4 && hdr.compare(hdr.size() - 4, 4, "\r\n\r\n") == 0) {
            const size_t sp = hdr.find(' ');
            if (sp == std::string::npos || sp + 4 > hdr.size()) return false;
            return hdr.compare(sp + 1, 3, "200") == 0;
        }
    }
    return false;
}

int OpenUpstreamTunnel(const Config& cfg, const sockaddr_in& dst) {
    const int upstream = ConnectTcp(cfg.host, cfg.port);
    if (upstream < 0) return -1;
    const bool ok = (cfg.scheme == "http")
                        ? HttpConnect(upstream, dst, cfg)
                        : Socks5Connect(upstream, dst, cfg);
    if (!ok) {
        close(upstream);
        return -1;
    }
    return upstream;
}

void Relay(int a, int b) {
    SetSocketTimeouts(a, 0);
    SetSocketTimeouts(b, 0);
    pollfd fds[2]{{a, POLLIN, 0}, {b, POLLIN, 0}};
    uint8_t buf[32768];
    for (;;) {
        const int prc = poll(fds, 2, 120000);
        if (prc < 0) {
            if (errno == EINTR) continue;
            return;
        }
        if (prc == 0) return;
        for (int i = 0; i < 2; ++i) {
            if (!(fds[i].revents & POLLIN)) continue;
            const ssize_t n = read(fds[i].fd, buf, sizeof(buf));
            if (n < 0 && errno == EINTR) continue;
            if (n <= 0 || !WriteAll(i == 0 ? b : a, buf, static_cast<size_t>(n))) return;
        }
        if ((fds[0].revents & (POLLERR | POLLHUP | POLLNVAL)) ||
            (fds[1].revents & (POLLERR | POLLHUP | POLLNVAL))) {
            return;
        }
    }
}

void HandleTcpClient(int client, Config cfg, uint16_t local_port) {
    WorkerGuard wg;
    if (!wg.accepted) {
        close(client);
        return;
    }
    EnableTcpNoDelay(client);
    sockaddr_in dst{};
    socklen_t len = sizeof(dst);
    if (getsockopt(client, SOL_IP, SO_ORIGINAL_DST, &dst, &len) != 0) {
        close(client);
        return;
    }
    if (ntohl(dst.sin_addr.s_addr) == INADDR_LOOPBACK && ntohs(dst.sin_port) == local_port) {
        close(client);
        return;
    }
    const int upstream = OpenUpstreamTunnel(cfg, dst);
    if (upstream < 0) {
        close(client);
        return;
    }
    Relay(client, upstream);
    close(upstream);
    close(client);
}

void HandleDnsQuery(int udp_fd, sockaddr_in client_addr, std::string query, Config cfg) {
    WorkerGuard wg;
    if (!wg.accepted || query.empty() || query.size() > 2048) return;

    static constexpr const char* kDnsServers[] = {"8.8.8.8", "1.1.1.1"};
    for (const char* dns_ip : kDnsServers) {
        sockaddr_in dns_dst{};
        dns_dst.sin_family = AF_INET;
        dns_dst.sin_port = htons(53);
        (void)inet_pton(AF_INET, dns_ip, &dns_dst.sin_addr);

        const int upstream = OpenUpstreamTunnel(cfg, dns_dst);
        if (upstream < 0) continue;
        SetSocketTimeouts(upstream, 6);

        const uint16_t qlen = static_cast<uint16_t>(query.size());
        uint8_t prefix[2] = {static_cast<uint8_t>((qlen >> 8U) & 0xffU),
                             static_cast<uint8_t>(qlen & 0xffU)};
        bool sent = WriteAll(upstream, prefix, 2) && WriteAll(upstream, query.data(), query.size());
        uint8_t rlen_buf[2]{};
        if (sent && ReadAll(upstream, rlen_buf, 2)) {
            const uint16_t rlen = static_cast<uint16_t>((static_cast<uint16_t>(rlen_buf[0]) << 8U) |
                                                        static_cast<uint16_t>(rlen_buf[1]));
            if (rlen > 0 && rlen <= 4096) {
                std::string resp(rlen, '\0');
                if (ReadAll(upstream, resp.data(), rlen)) {
                    (void)sendto(udp_fd, resp.data(), resp.size(), 0,
                                 reinterpret_cast<const sockaddr*>(&client_addr), sizeof(client_addr));
                    close(upstream);
                    return;
                }
            }
        }
        close(upstream);
    }
}

void RunUdpDnsLoop(int udp_fd, Config cfg) {
    uint8_t buf[2048];
    for (;;) {
        sockaddr_in client_addr{};
        socklen_t addr_len = sizeof(client_addr);
        const ssize_t n = recvfrom(udp_fd, buf, sizeof(buf), 0,
                                   reinterpret_cast<sockaddr*>(&client_addr), &addr_len);
        if (n < 0) {
            if (errno == EINTR) continue;
            usleep(20000);
            continue;
        }
        if (n < 12) continue;
        std::string query(reinterpret_cast<const char*>(buf), static_cast<size_t>(n));
        std::thread(HandleDnsQuery, udp_fd, client_addr, std::move(query), cfg).detach();
    }
}

}  // namespace

int main(int argc, char** argv) {
    const char* config_path = "/cache/darklor/proxy.conf";
    uint16_t local_port = 12345;
    for (int i = 1; i < argc; ++i) {
        if (!strcmp(argv[i], "--config") && i + 1 < argc) config_path = argv[++i];
        else if (!strcmp(argv[i], "--port") && i + 1 < argc) local_port = static_cast<uint16_t>(atoi(argv[++i]));
    }
    const Config cfg = LoadConfig(config_path);
    if (cfg.host.empty() || !cfg.port) return 2;
    signal(SIGPIPE, SIG_IGN);

    sockaddr_in local{};
    local.sin_family = AF_INET;
    local.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    local.sin_port = htons(local_port);

    const int tcp_listener = socket(AF_INET, SOCK_STREAM | SOCK_CLOEXEC, 0);
    if (tcp_listener < 0) return 3;
    int one = 1;
    (void)setsockopt(tcp_listener, SOL_SOCKET, SO_REUSEADDR, &one, sizeof(one));
    if (bind(tcp_listener, reinterpret_cast<sockaddr*>(&local), sizeof(local)) != 0 ||
        listen(tcp_listener, 128) != 0) {
        close(tcp_listener);
        return 3;
    }

    const int udp_listener = socket(AF_INET, SOCK_DGRAM | SOCK_CLOEXEC, 0);
    if (udp_listener >= 0) {
        (void)setsockopt(udp_listener, SOL_SOCKET, SO_REUSEADDR, &one, sizeof(one));
        if (bind(udp_listener, reinterpret_cast<sockaddr*>(&local), sizeof(local)) == 0) {
            std::thread(RunUdpDnsLoop, udp_listener, cfg).detach();
        } else {
            close(udp_listener);
        }
    }

    for (;;) {
        const int client = accept4(tcp_listener, nullptr, nullptr, SOCK_CLOEXEC);
        if (client < 0) {
            if (errno == EINTR) continue;
            return 4;
        }
        std::thread(HandleTcpClient, client, cfg, local_port).detach();
    }
}
