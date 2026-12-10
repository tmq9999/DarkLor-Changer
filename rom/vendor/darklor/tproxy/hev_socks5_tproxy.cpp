#include <arpa/inet.h>
#include <algorithm>
#include <errno.h>
#include <fcntl.h>
#include <linux/netfilter_ipv4.h>
#include <netdb.h>
#include <poll.h>
#include <signal.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <string>
#include <sys/socket.h>
#include <sys/types.h>
#include <thread>
#include <unistd.h>

#ifndef SO_ORIGINAL_DST
#define SO_ORIGINAL_DST 80
#endif

namespace {

struct Config {
    std::string scheme = "socks5";
    std::string host;
    uint16_t port = 0;
    std::string user;
    std::string pass;
    bool fail_closed = true;
};

bool WriteAll(int fd, const void* data, size_t size) {
    const uint8_t* p = static_cast<const uint8_t*>(data);
    while (size) {
        ssize_t n = write(fd, p, size);
        if (n <= 0) return false;
        p += n;
        size -= static_cast<size_t>(n);
    }
    return true;
}

bool ReadAll(int fd, void* data, size_t size) {
    uint8_t* p = static_cast<uint8_t*>(data);
    while (size) {
        ssize_t n = read(fd, p, size);
        if (n <= 0) return false;
        p += n;
        size -= static_cast<size_t>(n);
    }
    return true;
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
        if (fd >= 0 && connect(fd, ai->ai_addr, ai->ai_addrlen) == 0) break;
        if (fd >= 0) close(fd);
        fd = -1;
    }
    freeaddrinfo(result);
    return fd;
}

bool Socks5Connect(int upstream, const sockaddr_in& dst, const Config& cfg) {
    const bool auth = !cfg.user.empty();
    const uint8_t hello[] = {0x05, 1, static_cast<uint8_t>(auth ? 0x02 : 0x00)};
    if (!WriteAll(upstream, hello, sizeof(hello))) return false;
    uint8_t method[2];
    if (!ReadAll(upstream, method, 2) || method[0] != 0x05 || method[1] != (auth ? 0x02 : 0x00)) return false;
    if (auth) {
        uint8_t req[3 + 255 + 255];
        req[0] = 0x01;
        req[1] = static_cast<uint8_t>(std::min<size_t>(cfg.user.size(), 255));
        memcpy(req + 2, cfg.user.data(), req[1]);
        req[2 + req[1]] = static_cast<uint8_t>(std::min<size_t>(cfg.pass.size(), 255));
        memcpy(req + 3 + req[1], cfg.pass.data(), req[2 + req[1]]);
        if (!WriteAll(upstream, req, 3 + req[1] + req[2 + req[1]])) return false;
        uint8_t auth_resp[2];
        if (!ReadAll(upstream, auth_resp, 2) || auth_resp[1] != 0) return false;
    }
    uint8_t req[10] = {0x05, 0x01, 0x00, 0x01};
    memcpy(req + 4, &dst.sin_addr, 4);
    memcpy(req + 8, &dst.sin_port, 2);
    if (!WriteAll(upstream, req, sizeof(req))) return false;
    uint8_t resp[4];
    if (!ReadAll(upstream, resp, 4) || resp[1] != 0) return false;
    size_t skip = resp[3] == 1 ? 6 : resp[3] == 4 ? 18 : 0;
    uint8_t domain_len = 0;
    if (resp[3] == 3) {
        if (!ReadAll(upstream, &domain_len, 1)) return false;
        skip = domain_len + 2;
    }
    uint8_t discard[256];
    return skip <= sizeof(discard) && ReadAll(upstream, discard, skip);
}

void Relay(int a, int b) {
    pollfd fds[2]{{a, POLLIN, 0}, {b, POLLIN, 0}};
    uint8_t buf[16384];
    while (poll(fds, 2, -1) > 0) {
        for (int i = 0; i < 2; ++i) {
            if (!(fds[i].revents & POLLIN)) continue;
            ssize_t n = read(fds[i].fd, buf, sizeof(buf));
            if (n <= 0 || !WriteAll(i == 0 ? b : a, buf, static_cast<size_t>(n))) return;
        }
        if (fds[0].revents & (POLLERR | POLLHUP) || fds[1].revents & (POLLERR | POLLHUP)) return;
    }
}

void HandleClient(int client, const Config& cfg) {
    sockaddr_in dst{};
    socklen_t len = sizeof(dst);
    if (getsockopt(client, SOL_IP, SO_ORIGINAL_DST, &dst, &len) != 0) {
        close(client);
        return;
    }
    int upstream = ConnectTcp(cfg.host, cfg.port);
    if (upstream < 0 || !Socks5Connect(upstream, dst, cfg)) {
        if (upstream >= 0) close(upstream);
        close(client);
        return;
    }
    Relay(client, upstream);
    close(upstream);
    close(client);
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

    int listener = socket(AF_INET, SOCK_STREAM | SOCK_CLOEXEC, 0);
    int one = 1;
    setsockopt(listener, SOL_SOCKET, SO_REUSEADDR, &one, sizeof(one));
    setsockopt(listener, SOL_IP, IP_TRANSPARENT, &one, sizeof(one));
    sockaddr_in local{};
    local.sin_family = AF_INET;
    local.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    local.sin_port = htons(local_port);
    if (bind(listener, reinterpret_cast<sockaddr*>(&local), sizeof(local)) != 0 || listen(listener, 128) != 0) return 3;

    for (;;) {
        int client = accept4(listener, nullptr, nullptr, SOCK_CLOEXEC);
        if (client < 0) {
            if (errno == EINTR) continue;
            return 4;
        }
        std::thread(HandleClient, client, cfg).detach();
    }
}
