#include <arpa/inet.h>
#include <algorithm>
#include <atomic>
#include <cctype>
#include <cerrno>
#include <condition_variable>
#include <csignal>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <ctime>
#include <fcntl.h>
#include <grp.h>
#include <linux/netfilter_ipv4.h>
#include <map>
#include <memory>
#include <mutex>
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
#include <vector>

#if __has_include(<openssl/ssl.h>)
#define DARKLOR_HAVE_OPENSSL 1
#include <openssl/err.h>
#include <openssl/ssl.h>
#else
#define DARKLOR_HAVE_OPENSSL 0
#endif

#ifndef SO_ORIGINAL_DST
#define SO_ORIGINAL_DST 80
#endif

namespace {

constexpr int kConnectTimeoutMs = 8000;
constexpr int kHandshakeTimeoutSec = 12;
constexpr int kDnsConnectTimeoutMs = 5000;
constexpr int kDnsIoTimeoutSec = 6;
constexpr int kSniInitialWaitMs = 1500;
constexpr int kSniFragmentWaitMs = 400;
constexpr size_t kMaxSniffBytes = 8192;
constexpr int kMaxConcurrentWorkers = 256;
constexpr gid_t kTproxyBypassGid = 2999;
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

bool IsValidHostname(std::string_view host) {
    if (host.empty() || host.size() > 253) return false;
    bool has_alpha = false;
    for (const unsigned char c : host) {
        if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')) {
            has_alpha = true;
            continue;
        }
        if ((c >= '0' && c <= '9') || c == '.' || c == '-' || c == '_') continue;
        return false;
    }
    return has_alpha && host.find('.') != std::string_view::npos;
}

// Extract RFC 6066 TLS SNI hostname from a ClientHello (including PQ multi-segment ClientHellos).
std::string ParseTlsSni(const std::vector<uint8_t>& data) {
    if (data.size() < 43 || data[0] != 0x16 || data[5] != 0x01) return {};
    size_t pos = 43;
    if (pos >= data.size()) return {};
    const size_t sid_len = data[pos];
    pos += 1 + sid_len;
    if (pos + 2 > data.size()) return {};
    const size_t cs_len = (static_cast<size_t>(data[pos]) << 8U) | data[pos + 1];
    pos += 2 + cs_len;
    if (pos + 1 > data.size()) return {};
    const size_t cm_len = data[pos];
    pos += 1 + cm_len;
    if (pos + 2 > data.size()) return {};
    const size_t ext_len = (static_cast<size_t>(data[pos]) << 8U) | data[pos + 1];
    pos += 2;
    const size_t end = std::min(data.size(), pos + ext_len);
    while (pos + 4 <= end) {
        const uint16_t etype = static_cast<uint16_t>((static_cast<uint16_t>(data[pos]) << 8U) | data[pos + 1]);
        const uint16_t elen = static_cast<uint16_t>((static_cast<uint16_t>(data[pos + 2]) << 8U) | data[pos + 3]);
        pos += 4;
        if (etype == 0x0000 && pos + 5 <= end) {
            const size_t list_end = std::min(end, pos + static_cast<size_t>(elen));
            size_t p = pos + 2;
            while (p + 3 <= list_end) {
                const uint8_t ntype = data[p];
                const uint16_t nlen = static_cast<uint16_t>((static_cast<uint16_t>(data[p + 1]) << 8U) | data[p + 2]);
                p += 3;
                if (ntype == 0x00 && p + nlen <= list_end) {
                    std::string host(reinterpret_cast<const char*>(data.data() + p), nlen);
                    return IsValidHostname(host) ? host : std::string{};
                }
                p += nlen;
            }
        }
        pos += elen;
    }
    return {};
}

// Extract Host header from plaintext HTTP/1.x request.
std::string ParseHttpHost(const std::vector<uint8_t>& data) {
    if (data.size() < 12) return {};
    const std::string_view sv(reinterpret_cast<const char*>(data.data()), data.size());
    size_t pos = 0;
    while (pos < sv.size()) {
        const size_t nl = sv.find("\r\n", pos);
        const std::string_view line = (nl == std::string_view::npos) ? sv.substr(pos) : sv.substr(pos, nl - pos);
        if (line.empty()) break;
        if (line.size() > 5 &&
            std::tolower(static_cast<unsigned char>(line[0])) == 'h' &&
            std::tolower(static_cast<unsigned char>(line[1])) == 'o' &&
            std::tolower(static_cast<unsigned char>(line[2])) == 's' &&
            std::tolower(static_cast<unsigned char>(line[3])) == 't' &&
            line[4] == ':') {
            std::string_view val = line.substr(5);
            while (!val.empty() && (val.front() == ' ' || val.front() == '\t')) val.remove_prefix(1);
            const size_t colon = val.find(':');
            if (colon != std::string_view::npos) val = val.substr(0, colon);
            while (!val.empty() && (val.back() == ' ' || val.back() == '\t' || val.back() == '\r')) val.remove_suffix(1);
            return IsValidHostname(val) ? std::string(val) : std::string{};
        }
        if (nl == std::string_view::npos) break;
        pos = nl + 2;
    }
    return {};
}

std::vector<uint8_t> ReadInitialClientBytes(int client) {
    std::vector<uint8_t> out;
    pollfd pfd{client, POLLIN, 0};
    int prc = 0;
    do {
        prc = poll(&pfd, 1, kSniInitialWaitMs);
    } while (prc < 0 && errno == EINTR);
    if (prc <= 0 || !(pfd.revents & POLLIN)) return out;

    uint8_t chunk[4096];
    const ssize_t n = read(client, chunk, sizeof(chunk));
    if (n <= 0) return out;
    out.insert(out.end(), chunk, chunk + n);

    // If TLS Handshake record is fragmented across TCP segments (e.g. PQ X25519MLKEM768 ClientHello),
    // read remaining record bytes so SNI extension is complete before opening upstream tunnel.
    if (out.size() >= 5 && out[0] == 0x16) {
        const size_t rec_len = (static_cast<size_t>(out[3]) << 8U) | out[4];
        const size_t target = std::min<size_t>(5 + rec_len, kMaxSniffBytes);
        while (out.size() < target) {
            pollfd pfd2{client, POLLIN, 0};
            int p2 = 0;
            do {
                p2 = poll(&pfd2, 1, kSniFragmentWaitMs);
            } while (p2 < 0 && errno == EINTR);
            if (p2 <= 0 || !(pfd2.revents & POLLIN)) break;
            const size_t want = std::min(sizeof(chunk), target - out.size());
            const ssize_t m = read(client, chunk, want);
            if (m <= 0) break;
            out.insert(out.end(), chunk, chunk + m);
        }
    }
    return out;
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

int ConnectTcp(const std::string& host,
               uint16_t port,
               int connect_timeout_ms = kConnectTimeoutMs,
               int io_timeout_sec = kHandshakeTimeoutSec) {
    addrinfo hints{};
    hints.ai_family = AF_UNSPEC;
    hints.ai_socktype = SOCK_STREAM;
    addrinfo* result = nullptr;
    const std::string service = std::to_string(port);
    if (getaddrinfo(host.c_str(), service.c_str(), &hints, &result) != 0) return -1;
    int fd = -1;
    for (addrinfo* ai = result; ai; ai = ai->ai_next) {
        fd = socket(ai->ai_family, ai->ai_socktype | SOCK_CLOEXEC, ai->ai_protocol);
        if (fd >= 0 && ConnectWithTimeout(fd, ai->ai_addr, ai->ai_addrlen, connect_timeout_ms)) {
            EnableTcpNoDelay(fd);
            SetSocketTimeouts(fd, io_timeout_sec);
            break;
        }
        if (fd >= 0) close(fd);
        fd = -1;
    }
    freeaddrinfo(result);
    return fd;
}

bool Socks5Connect(int upstream, const sockaddr_in& dst, const std::string& sni_host, const Config& cfg) {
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

    if (!sni_host.empty() && sni_host.size() <= 255) {
        std::vector<uint8_t> req(7 + sni_host.size());
        req[0] = 0x05;
        req[1] = 0x01;
        req[2] = 0x00;
        req[3] = 0x03;  // DOMAINNAME so residential proxies allow & resolve on exit node
        req[4] = static_cast<uint8_t>(sni_host.size());
        memcpy(req.data() + 5, sni_host.data(), sni_host.size());
        memcpy(req.data() + 5 + sni_host.size(), &dst.sin_port, 2);
        if (!WriteAll(upstream, req.data(), req.size())) return false;
    } else {
        uint8_t req[10] = {0x05, 0x01, 0x00, 0x01};
        memcpy(req + 4, &dst.sin_addr, 4);
        memcpy(req + 8, &dst.sin_port, 2);
        if (!WriteAll(upstream, req, sizeof(req))) return false;
    }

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

bool HttpConnect(int upstream, const sockaddr_in& dst, const std::string& sni_host, const Config& cfg) {
    std::string target_host = sni_host;
    if (target_host.empty()) {
        char ip_buf[INET_ADDRSTRLEN]{};
        if (!inet_ntop(AF_INET, &dst.sin_addr, ip_buf, sizeof(ip_buf))) return false;
        target_host = ip_buf;
    }
    const std::string target = target_host + ":" + std::to_string(ntohs(dst.sin_port));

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

int OpenUpstreamTunnel(const Config& cfg,
                       const sockaddr_in& dst,
                       const std::string& sni_host,
                       int connect_timeout_ms = kConnectTimeoutMs,
                       int io_timeout_sec = kHandshakeTimeoutSec) {
    const int upstream = ConnectTcp(cfg.host, cfg.port, connect_timeout_ms, io_timeout_sec);
    if (upstream < 0) return -1;
    const bool ok = (cfg.scheme == "http")
                        ? HttpConnect(upstream, dst, sni_host, cfg)
                        : Socks5Connect(upstream, dst, sni_host, cfg);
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

struct DnsTarget {
    const char* ip;
    const char* host;
};

constexpr DnsTarget kDnsServers[] = {
    {"1.1.1.1", "cloudflare-dns.com"},
    {"8.8.8.8", "dns.google"},
};

#if DARKLOR_HAVE_OPENSSL
SSL_CTX* GetSharedTlsClientCtx() {
    static std::once_flag once;
    static SSL_CTX* ctx = nullptr;
    std::call_once(once, []() {
        SSL_library_init();
        ctx = SSL_CTX_new(TLS_client_method());
        if (ctx != nullptr) {
            SSL_CTX_set_verify(ctx, SSL_VERIFY_NONE, nullptr);
            SSL_CTX_set_min_proto_version(ctx, TLS1_2_VERSION);
        }
    });
    return ctx;
}

bool SslWriteAll(SSL* ssl, const void* data, size_t size) {
    const uint8_t* p = static_cast<const uint8_t*>(data);
    while (size > 0) {
        const int chunk = static_cast<int>(std::min<size_t>(size, 16384));
        const int n = SSL_write(ssl, p, chunk);
        if (n <= 0) return false;
        p += n;
        size -= static_cast<size_t>(n);
    }
    return true;
}

bool SslReadExact(SSL* ssl, void* data, size_t size) {
    uint8_t* p = static_cast<uint8_t*>(data);
    while (size > 0) {
        const int chunk = static_cast<int>(std::min<size_t>(size, 16384));
        const int n = SSL_read(ssl, p, chunk);
        if (n <= 0) return false;
        p += n;
        size -= static_cast<size_t>(n);
    }
    return true;
}

std::string DecodeChunkedBody(std::string_view raw, size_t max_bytes) {
    std::string out;
    size_t pos = 0;
    while (pos < raw.size() && out.size() <= max_bytes) {
        const size_t crlf = raw.find("\r\n", pos);
        if (crlf == std::string_view::npos) break;
        std::string_view hex_sv = raw.substr(pos, crlf - pos);
        const size_t semi = hex_sv.find(';');
        if (semi != std::string_view::npos) hex_sv = hex_sv.substr(0, semi);
        if (hex_sv.empty()) break;
        size_t chunk_len = 0;
        for (const char c : hex_sv) {
            size_t d = 0;
            if (c >= '0' && c <= '9') d = static_cast<size_t>(c - '0');
            else if (c >= 'a' && c <= 'f') d = static_cast<size_t>(c - 'a' + 10);
            else if (c >= 'A' && c <= 'F') d = static_cast<size_t>(c - 'A' + 10);
            else return {};
            chunk_len = (chunk_len << 4U) | d;
            if (chunk_len > max_bytes) return {};
        }
        pos = crlf + 2;
        if (chunk_len == 0) return out;
        if (pos + chunk_len + 2 > raw.size()) return {};
        out.append(raw.data() + pos, chunk_len);
        pos += chunk_len + 2;
    }
    return {};
}

std::string QueryDnsOverTlsSingle(const std::string& query, const Config& cfg, const DnsTarget& target) {
    SSL_CTX* ctx = GetSharedTlsClientCtx();
    if (ctx == nullptr) return {};

    sockaddr_in dns_dst{};
    dns_dst.sin_family = AF_INET;
    dns_dst.sin_port = htons(853);
    (void)inet_pton(AF_INET, target.ip, &dns_dst.sin_addr);

    const int upstream = OpenUpstreamTunnel(cfg, dns_dst, target.host, kDnsConnectTimeoutMs, kDnsIoTimeoutSec);
    if (upstream < 0) return {};
    SetSocketTimeouts(upstream, kDnsIoTimeoutSec);

    SSL* ssl = SSL_new(ctx);
    if (ssl == nullptr) {
        close(upstream);
        return {};
    }
    (void)SSL_set_tlsext_host_name(ssl, target.host);
    SSL_set_fd(ssl, upstream);

    std::string result;
    if (SSL_connect(ssl) == 1) {
        const uint16_t qlen = static_cast<uint16_t>(query.size());
        const uint8_t prefix[2] = {static_cast<uint8_t>((qlen >> 8U) & 0xffU),
                                   static_cast<uint8_t>(qlen & 0xffU)};
        uint8_t rlen_buf[2]{};
        if (SslWriteAll(ssl, prefix, 2) &&
            SslWriteAll(ssl, query.data(), query.size()) &&
            SslReadExact(ssl, rlen_buf, 2)) {
            const uint16_t rlen = static_cast<uint16_t>((static_cast<uint16_t>(rlen_buf[0]) << 8U) |
                                                        static_cast<uint16_t>(rlen_buf[1]));
            if (rlen >= 12 && rlen <= 4096) {
                std::string body(rlen, '\0');
                if (SslReadExact(ssl, body.data(), rlen)) {
                    result = std::move(body);
                }
            }
        }
        (void)SSL_shutdown(ssl);
    }
    SSL_free(ssl);
    close(upstream);
    return result;
}

struct PooledDohConn {
    std::string key;
    int fd = -1;
    SSL* ssl = nullptr;
    time_t last_used = 0;
};

void ClosePooledDohConn(PooledDohConn& c) {
    if (c.ssl != nullptr) {
        (void)SSL_shutdown(c.ssl);
        SSL_free(c.ssl);
        c.ssl = nullptr;
    }
    if (c.fd >= 0) {
        close(c.fd);
        c.fd = -1;
    }
}

std::mutex& DohPoolMutex() {
    static std::mutex mu;
    return mu;
}

std::vector<PooledDohConn>& DohPoolStorage() {
    static std::vector<PooledDohConn> pool;
    return pool;
}

std::string MakeDohPoolKey(const Config& cfg, const DnsTarget& target) {
    return cfg.scheme + "|" + cfg.host + "|" + std::to_string(cfg.port) + "|" + cfg.user + "|" + target.ip;
}

bool TryBorrowDohConn(const std::string& key, int* out_fd, SSL** out_ssl) {
    const time_t now = std::time(nullptr);
    std::lock_guard<std::mutex> lk(DohPoolMutex());
    auto& pool = DohPoolStorage();
    for (auto it = pool.begin(); it != pool.end();) {
        if (it->last_used + 45 <= now) {
            ClosePooledDohConn(*it);
            it = pool.erase(it);
            continue;
        }
        if (it->key == key) {
            *out_fd = it->fd;
            *out_ssl = it->ssl;
            it->fd = -1;
            it->ssl = nullptr;
            pool.erase(it);
            return true;
        }
        ++it;
    }
    return false;
}

void ReturnDohConn(const std::string& key, int fd, SSL* ssl) {
    if (fd < 0 || ssl == nullptr) return;
    const time_t now = std::time(nullptr);
    std::lock_guard<std::mutex> lk(DohPoolMutex());
    auto& pool = DohPoolStorage();
    for (auto it = pool.begin(); it != pool.end();) {
        if (it->last_used + 45 <= now) {
            ClosePooledDohConn(*it);
            it = pool.erase(it);
        } else {
            ++it;
        }
    }
    while (pool.size() >= 4) {
        ClosePooledDohConn(pool.front());
        pool.erase(pool.begin());
    }
    pool.push_back(PooledDohConn{key, fd, ssl, now});
}

std::string ReadHttpResponseBounded(SSL* ssl, bool* out_keep_alive) {
    *out_keep_alive = false;
    std::string raw;
    raw.reserve(2048);
    char buf[2048];
    size_t hdr_end = std::string::npos;
    int status_code = 0;
    bool chunked = false;
    bool has_cl = false;
    size_t content_length = 0;
    bool conn_close = false;

    while (raw.size() < 16384) {
        const int want = static_cast<int>(std::min<size_t>(sizeof(buf), 16384 - raw.size()));
        const int n = SSL_read(ssl, buf, want);
        if (n <= 0) break;
        raw.append(buf, static_cast<size_t>(n));

        if (hdr_end == std::string::npos) {
            hdr_end = raw.find("\r\n\r\n");
            if (hdr_end == std::string::npos) continue;
            const std::string_view hdr(raw.data(), hdr_end);
            const size_t sp = hdr.find(' ');
            if (sp == std::string_view::npos || sp + 4 > hdr.size()) return {};
            status_code = static_cast<int>(std::strtol(std::string(hdr.substr(sp + 1, 3)).c_str(), nullptr, 10));
            if (status_code != 200) return {};

            std::string lower_hdr(hdr);
            for (char& c : lower_hdr) {
                c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
            }
            chunked = (lower_hdr.find("transfer-encoding: chunked") != std::string::npos);
            conn_close = (lower_hdr.find("connection: close") != std::string::npos);
            const size_t cl_pos = lower_hdr.find("content-length:");
            if (cl_pos != std::string::npos) {
                size_t vpos = cl_pos + 15;
                while (vpos < lower_hdr.size() && (lower_hdr[vpos] == ' ' || lower_hdr[vpos] == '\t')) {
                    ++vpos;
                }
                content_length = static_cast<size_t>(std::strtoull(lower_hdr.c_str() + vpos, nullptr, 10));
                if (content_length < 12 || content_length > 4096) return {};
                has_cl = true;
            }
        }

        const std::string_view body_part(raw.data() + hdr_end + 4, raw.size() - hdr_end - 4);
        if (has_cl && body_part.size() >= content_length) {
            *out_keep_alive = !conn_close;
            return std::string(body_part.data(), content_length);
        }
        if (chunked) {
            std::string decoded = DecodeChunkedBody(body_part, 4096);
            if (decoded.size() >= 12 && decoded.size() <= 4096) {
                *out_keep_alive = false;
                return decoded;
            }
        }
    }

    if (hdr_end == std::string::npos || status_code != 200) return {};
    const std::string_view body_part(raw.data() + hdr_end + 4, raw.size() - hdr_end - 4);
    if (chunked) {
        std::string decoded = DecodeChunkedBody(body_part, 4096);
        return (decoded.size() >= 12 && decoded.size() <= 4096) ? decoded : std::string{};
    }
    if (has_cl && body_part.size() >= content_length) {
        return std::string(body_part.data(), content_length);
    }
    if (!has_cl && body_part.size() >= 12 && body_part.size() <= 4096) {
        return std::string(body_part);
    }
    return {};
}

std::string QueryDnsOverHttpsSingle(const std::string& query, const Config& cfg, const DnsTarget& target) {
    SSL_CTX* ctx = GetSharedTlsClientCtx();
    if (ctx == nullptr) return {};

    const std::string pool_key = MakeDohPoolKey(cfg, target);
    const std::string req =
        "POST /dns-query HTTP/1.1\r\nHost: " + std::string(target.host) +
        "\r\nContent-Type: application/dns-message\r\n"
        "Accept: application/dns-message\r\n"
        "Content-Length: " + std::to_string(query.size()) + "\r\n"
        "Connection: keep-alive\r\n\r\n";

    for (int attempt = 0; attempt < 2; ++attempt) {
        int upstream = -1;
        SSL* ssl = nullptr;
        bool reused = false;

        if (attempt == 0 && TryBorrowDohConn(pool_key, &upstream, &ssl)) {
            reused = true;
            SetSocketTimeouts(upstream, kDnsIoTimeoutSec);
        } else {
            sockaddr_in dns_dst{};
            dns_dst.sin_family = AF_INET;
            dns_dst.sin_port = htons(443);
            (void)inet_pton(AF_INET, target.ip, &dns_dst.sin_addr);

            upstream = OpenUpstreamTunnel(cfg, dns_dst, target.host, kDnsConnectTimeoutMs, kDnsIoTimeoutSec);
            if (upstream < 0) return {};
            SetSocketTimeouts(upstream, kDnsIoTimeoutSec);

            ssl = SSL_new(ctx);
            if (ssl == nullptr) {
                close(upstream);
                return {};
            }
            (void)SSL_set_tlsext_host_name(ssl, target.host);
            SSL_set_fd(ssl, upstream);
            if (SSL_connect(ssl) != 1) {
                SSL_free(ssl);
                close(upstream);
                return {};
            }
        }

        bool keep_alive = false;
        std::string result;
        if (SslWriteAll(ssl, req.data(), req.size()) &&
            SslWriteAll(ssl, query.data(), query.size())) {
            result = ReadHttpResponseBounded(ssl, &keep_alive);
        }
        if (result.size() >= 12) {
            if (keep_alive) {
                ReturnDohConn(pool_key, upstream, ssl);
            } else {
                (void)SSL_shutdown(ssl);
                SSL_free(ssl);
                close(upstream);
            }
            return result;
        }

        (void)SSL_shutdown(ssl);
        SSL_free(ssl);
        close(upstream);
        if (!reused) break;
    }
    return {};
}
#endif

std::string QueryDnsOverTcp53Single(const std::string& query, const Config& cfg, const DnsTarget& target) {
    sockaddr_in dns_dst{};
    dns_dst.sin_family = AF_INET;
    dns_dst.sin_port = htons(53);
    (void)inet_pton(AF_INET, target.ip, &dns_dst.sin_addr);

    // Always use raw IPv4 (ATYP=0x01) on port 53 so proxies never receive DOMAINNAME:53.
    const int upstream = OpenUpstreamTunnel(cfg, dns_dst, "", kDnsConnectTimeoutMs, kDnsIoTimeoutSec);
    if (upstream < 0) return {};
    SetSocketTimeouts(upstream, kDnsIoTimeoutSec);

    const uint16_t qlen = static_cast<uint16_t>(query.size());
    const uint8_t prefix[2] = {static_cast<uint8_t>((qlen >> 8U) & 0xffU),
                               static_cast<uint8_t>(qlen & 0xffU)};
    std::string result;
    uint8_t rlen_buf[2]{};
    if (WriteAll(upstream, prefix, 2) &&
        WriteAll(upstream, query.data(), query.size()) &&
        ReadAll(upstream, rlen_buf, 2)) {
        const uint16_t rlen = static_cast<uint16_t>((static_cast<uint16_t>(rlen_buf[0]) << 8U) |
                                                    static_cast<uint16_t>(rlen_buf[1]));
        if (rlen >= 12 && rlen <= 4096) {
            std::string body(rlen, '\0');
            if (ReadAll(upstream, body.data(), rlen)) {
                result = std::move(body);
            }
        }
    }
    close(upstream);
    return result;
}

std::string ResolveDnsWireQuery(const std::string& query, const Config& cfg) {
    if (query.size() < 12 || query.size() > 2048) return {};

    struct DnsCacheEntry {
        std::string key;
        std::string resp;
        time_t expires_at;
    };
    struct InFlightLookup {
        std::condition_variable cv;
        bool done = false;
        std::string resp;
    };

    static std::mutex dns_mu;
    static std::vector<DnsCacheEntry> cache;
    static std::map<std::string, std::shared_ptr<InFlightLookup>> inflight;

    const std::string cache_key =
        cfg.scheme + ":" + cfg.host + ":" + std::to_string(cfg.port) + ":" + query.substr(2);
    const time_t now = std::time(nullptr);

    std::shared_ptr<InFlightLookup> leader;
    bool is_leader = false;
    {
        std::unique_lock<std::mutex> lk(dns_mu);
        for (const auto& entry : cache) {
            if (entry.expires_at > now && entry.key == cache_key && entry.resp.size() >= 12) {
                std::string hit = entry.resp;
                hit[0] = query[0];
                hit[1] = query[1];
                return hit;
            }
        }
        auto it = inflight.find(cache_key);
        if (it != inflight.end()) {
            auto wait_target = it->second;
            wait_target->cv.wait(lk, [&]() { return wait_target->done; });
            if (wait_target->resp.size() >= 12) {
                std::string hit = wait_target->resp;
                hit[0] = query[0];
                hit[1] = query[1];
                return hit;
            }
            return {};
        }
        leader = std::make_shared<InFlightLookup>();
        inflight[cache_key] = leader;
        is_leader = true;
    }
    (void)is_leader;

    std::string resolved;
#if DARKLOR_HAVE_OPENSSL
    // 1. HTTPS :443 DoH with Keep-Alive pool (works through proxies blocking :53 or :853).
    for (const auto& target : kDnsServers) {
        std::string resp = QueryDnsOverHttpsSingle(query, cfg, target);
        if (resp.size() >= 12) {
            resolved = std::move(resp);
            break;
        }
    }
#endif
    // 2. Plain DNS-over-TCP :53 by raw IP (works if proxy rejects DoH ATYP=0x03 or :443 stalls).
    if (resolved.size() < 12) {
        for (const auto& target : kDnsServers) {
            std::string resp = QueryDnsOverTcp53Single(query, cfg, target);
            if (resp.size() >= 12) {
                resolved = std::move(resp);
                break;
            }
        }
    }
#if DARKLOR_HAVE_OPENSSL
    // 3. Last-resort DoT :853 (most residential proxies drop :853, so keep it last).
    if (resolved.size() < 12) {
        for (const auto& target : kDnsServers) {
            std::string resp = QueryDnsOverTlsSingle(query, cfg, target);
            if (resp.size() >= 12) {
                resolved = std::move(resp);
                break;
            }
        }
    }
#endif

    {
        std::lock_guard<std::mutex> lk(dns_mu);
        if (resolved.size() >= 12 && (resolved[2] & 0x80) != 0) {
            const uint8_t rcode = static_cast<uint8_t>(resolved[3]) & 0x0FU;
            // Cache NOERROR (including empty AAAA NODATA!) for 45s and NXDOMAIN for 15s; never cache SERVFAIL/REFUSED.
            const time_t ttl = (rcode == 0) ? 45 : (rcode == 3 ? 15 : 0);
            if (ttl > 0) {
                const time_t exp = std::time(nullptr) + ttl;
                std::erase_if(cache, [&](const DnsCacheEntry& e) { return e.expires_at <= exp - ttl || e.key == cache_key; });
                if (cache.size() >= 512) cache.erase(cache.begin());
                cache.push_back(DnsCacheEntry{cache_key, resolved, exp});
            }
        }
        leader->resp = resolved;
        leader->done = true;
        inflight.erase(cache_key);
    }
    leader->cv.notify_all();
    return resolved;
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

    // Intercept redirected TCP:53 DNS queries (from netd or apps) and tunnel over DoT/DoH/TCP-53.
    if (ntohs(dst.sin_port) == 53) {
        SetSocketTimeouts(client, 8);
        for (int qidx = 0; qidx < 8; ++qidx) {
            uint8_t qlen_buf[2]{};
            if (!ReadAll(client, qlen_buf, 2)) break;
            const uint16_t qlen = static_cast<uint16_t>((static_cast<uint16_t>(qlen_buf[0]) << 8U) |
                                                        static_cast<uint16_t>(qlen_buf[1]));
            if (qlen < 12 || qlen > 2048) break;
            std::string query(qlen, '\0');
            if (!ReadAll(client, query.data(), qlen)) break;
            const std::string resp = ResolveDnsWireQuery(query, cfg);
            if (resp.empty() || resp.size() > 4096) break;
            const uint16_t rlen = static_cast<uint16_t>(resp.size());
            const uint8_t rlen_buf[2] = {static_cast<uint8_t>((rlen >> 8U) & 0xffU),
                                         static_cast<uint8_t>(rlen & 0xffU)};
            if (!WriteAll(client, rlen_buf, 2) || !WriteAll(client, resp.data(), resp.size())) break;
        }
        close(client);
        return;
    }

    // Sniff TLS SNI / HTTP Host from initial client bytes so residential proxies receive
    // DOMAINNAME (ATYP=0x03) / CONNECT host:port instead of banned raw IP addresses.
    const std::vector<uint8_t> first = ReadInitialClientBytes(client);
    std::string sni_host = ParseTlsSni(first);
    if (sni_host.empty()) {
        sni_host = ParseHttpHost(first);
    }

    const int upstream = OpenUpstreamTunnel(cfg, dst, sni_host);
    if (upstream < 0) {
        close(client);
        return;
    }
    if (!first.empty() && !WriteAll(upstream, first.data(), first.size())) {
        close(upstream);
        close(client);
        return;
    }
    Relay(client, upstream);
    close(upstream);
    close(client);
}

void HandleDnsQuery(int udp_fd, sockaddr_in client_addr, std::string query, Config cfg) {
    WorkerGuard wg;
    if (!wg.accepted || query.size() < 12 || query.size() > 2048) return;
    const std::string resp = ResolveDnsWireQuery(query, cfg);
    if (!resp.empty() && resp.size() <= 4096) {
        (void)sendto(udp_fd, resp.data(), resp.size(), 0,
                     reinterpret_cast<const sockaddr*>(&client_addr), sizeof(client_addr));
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

    // Switch to dedicated GID 2999 so iptables `! --gid-owner 2999` intercepts 100% of system/netd
    // and app DNS without ever looping hev-socks5-tproxy's own upstream proxy sockets.
    if (geteuid() == 0) {
        const gid_t gids[1] = {kTproxyBypassGid};
        if (setgroups(1, gids) != 0 || setgid(kTproxyBypassGid) != 0) {
            return 5;
        }
    }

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
