#include "darklor/process_exec.h"

#include "darklor/darklor_num.h"

#include <cerrno>
#include <csignal>
#include <cstdlib>
#include <cstring>
#include <ctime>
#include <fcntl.h>
#include <poll.h>
#include <sys/types.h>
#include <sys/wait.h>
#include <unistd.h>

namespace darklor {
namespace {

long long NowMonotonicNs() {
    struct timespec ts{};
    ::clock_gettime(CLOCK_MONOTONIC, &ts);
    return static_cast<long long>(ts.tv_sec) * 1000000000LL + ts.tv_nsec;
}

void CloseInheritedFds(int keep_fd) {
    long max_fd = ::sysconf(_SC_OPEN_MAX);
    if (max_fd < 0 || max_fd > 1024) {
        max_fd = 1024;
    }
    for (int fd = 3; fd < static_cast<int>(max_fd); ++fd) {
        if (fd != keep_fd) {
            (void)::close(fd);
        }
    }
}

bool SetCloexec(int fd) {
    const int flags = ::fcntl(fd, F_GETFD);
    if (flags < 0) return false;
    return ::fcntl(fd, F_SETFD, flags | FD_CLOEXEC) == 0;
}

bool SetNonBlock(int fd) {
    const int flags = ::fcntl(fd, F_GETFL);
    if (flags < 0) return false;
    return ::fcntl(fd, F_SETFL, flags | O_NONBLOCK) == 0;
}

std::vector<char*> BuildExecArgv(const std::vector<std::string>& argv) {
    std::vector<char*> out;
    out.reserve(argv.size() + 1);
    for (const auto& arg : argv) {
        out.push_back(const_cast<char*>(arg.c_str()));
    }
    out.push_back(nullptr);
    return out;
}

void DrainPipeNonBlocking(int fd, std::string* out, size_t max_bytes, bool* eof) {
    char buf[4096];
    for (;;) {
        const ssize_t n = ::read(fd, buf, sizeof(buf));
        if (n > 0) {
            if (out != nullptr && out->size() < max_bytes) {
                const size_t avail = max_bytes - out->size();
                const size_t copy = static_cast<size_t>(n) < avail ? static_cast<size_t>(n) : avail;
                out->append(buf, copy);
            }
            continue;
        }
        if (n == 0) {
            if (eof != nullptr) *eof = true;
            return;
        }
        if (errno == EINTR) continue;
        if (errno == EAGAIN || errno == EWOULDBLOCK) return;
        if (eof != nullptr) *eof = true;
        return;
    }
}

enum class ProcMatch {
    kMatch,
    kMismatch,
    kGone,
};

ProcMatch VerifyProcIdentity(pid_t pid, std::string_view expected_substr) {
    if (expected_substr.empty()) {
        return ::kill(pid, 0) == 0 || errno == EPERM ? ProcMatch::kMatch : ProcMatch::kGone;
    }
    const std::string base = "/proc/" + LongToString(static_cast<long>(pid));
    const std::string stat_path = base + "/stat";
    const int sfd = ::open(stat_path.c_str(), O_RDONLY | O_CLOEXEC);
    if (sfd < 0) {
        return errno == ENOENT ? ProcMatch::kGone : ProcMatch::kMismatch;
    }
    char sbuf[512];
    const ssize_t sn = ::read(sfd, sbuf, sizeof(sbuf) - 1);
    ::close(sfd);
    if (sn > 0) {
        sbuf[sn] = '\0';
        const std::string_view stat_sv(sbuf, static_cast<size_t>(sn));
        const size_t rparen = stat_sv.rfind(')');
        if (rparen != std::string_view::npos && rparen + 2 < stat_sv.size() && stat_sv[rparen + 2] == 'Z') {
            return ProcMatch::kGone;
        }
    }

    const std::string cmd_path = base + "/cmdline";
    const int cfd = ::open(cmd_path.c_str(), O_RDONLY | O_CLOEXEC);
    if (cfd < 0) {
        return errno == ENOENT ? ProcMatch::kGone : ProcMatch::kMismatch;
    }
    char cbuf[1024];
    const ssize_t cn = ::read(cfd, cbuf, sizeof(cbuf));
    ::close(cfd);
    if (cn <= 0) {
        return ProcMatch::kMismatch;
    }
    std::string cmdline(cbuf, static_cast<size_t>(cn));
    for (char& c : cmdline) {
        if (c == '\0') c = ' ';
    }
    return cmdline.find(expected_substr) != std::string::npos ? ProcMatch::kMatch : ProcMatch::kMismatch;
}

}  // namespace

CommandResult RunArgvWithTimeout(const std::vector<std::string>& argv,
                                 int timeout_ms,
                                 bool capture_stdout,
                                 size_t max_stdout_bytes) {
    CommandResult res;
    if (argv.empty() || argv[0].empty() || argv[0][0] != '/') {
        return res;
    }
    for (const auto& arg : argv) {
        if (arg.find('\0') != std::string::npos) {
            return res;
        }
    }

    int pipefd[2] = {-1, -1};
    if (capture_stdout) {
        if (::pipe(pipefd) != 0) {
            return res;
        }
        (void)SetCloexec(pipefd[0]);
        (void)SetCloexec(pipefd[1]);
    }

    std::vector<char*> c_argv = BuildExecArgv(argv);
    const pid_t pid = ::fork();
    if (pid < 0) {
        if (pipefd[0] >= 0) ::close(pipefd[0]);
        if (pipefd[1] >= 0) ::close(pipefd[1]);
        return res;
    }

    if (pid == 0) {
        (void)::setpgid(0, 0);
        const int devnull = ::open("/dev/null", O_RDWR);
        if (devnull >= 0) {
            (void)::dup2(devnull, STDIN_FILENO);
            if (!capture_stdout) {
                (void)::dup2(devnull, STDOUT_FILENO);
                (void)::dup2(devnull, STDERR_FILENO);
            }
            if (devnull > STDERR_FILENO) ::close(devnull);
        }
        if (capture_stdout) {
            ::close(pipefd[0]);
            (void)::dup2(pipefd[1], STDOUT_FILENO);
            (void)::dup2(pipefd[1], STDERR_FILENO);
            if (pipefd[1] > STDERR_FILENO) ::close(pipefd[1]);
        }
        (void)::fcntl(STDIN_FILENO, F_SETFD, 0);
        (void)::fcntl(STDOUT_FILENO, F_SETFD, 0);
        (void)::fcntl(STDERR_FILENO, F_SETFD, 0);
        CloseInheritedFds(-1);
        if (::chdir("/") != 0) {}
        ::execv(argv[0].c_str(), c_argv.data());
        _exit(127);
    }

    res.launched = true;
    if (capture_stdout) {
        ::close(pipefd[1]);
        pipefd[1] = -1;
        (void)SetNonBlock(pipefd[0]);
    }

    const int clamped_ms = timeout_ms < 0 ? 0 : timeout_ms;
    const long long deadline_ns = NowMonotonicNs() + static_cast<long long>(clamped_ms) * 1000000LL;
    bool pipe_eof = !capture_stdout;
    int status = 0;

    for (;;) {
        if (capture_stdout && !pipe_eof) {
            struct pollfd pfd{};
            pfd.fd = pipefd[0];
            pfd.events = POLLIN;
            const int prc = ::poll(&pfd, 1, 20);
            if (prc > 0) {
                DrainPipeNonBlocking(pipefd[0], &res.stdout_data, max_stdout_bytes, &pipe_eof);
            }
        }

        const pid_t waited = ::waitpid(pid, &status, WNOHANG);
        if (waited == pid) {
            if (capture_stdout && !pipe_eof) {
                DrainPipeNonBlocking(pipefd[0], &res.stdout_data, max_stdout_bytes, &pipe_eof);
            }
            if (pipefd[0] >= 0) ::close(pipefd[0]);
            if (WIFEXITED(status)) {
                res.exit_code = WEXITSTATUS(status);
                res.ok = (res.exit_code == 0);
            } else if (WIFSIGNALED(status)) {
                res.exit_code = 128 + WTERMSIG(status);
                res.ok = false;
            }
            return res;
        }
        if (waited < 0) {
            if (errno == EINTR) continue;
            if (pipefd[0] >= 0) ::close(pipefd[0]);
            return res;
        }

        if (NowMonotonicNs() >= deadline_ns) {
            (void)::kill(-pid, SIGKILL);
            (void)::kill(pid, SIGKILL);
            while (::waitpid(pid, &status, 0) < 0 && errno == EINTR) {
            }
            if (pipefd[0] >= 0) ::close(pipefd[0]);
            res.timed_out = true;
            res.ok = false;
            return res;
        }

        if (!capture_stdout || pipe_eof) {
            ::usleep(20000);
        }
    }
}

pid_t SpawnDetachedArgv(const std::vector<std::string>& argv, int startup_check_ms) {
    if (argv.empty() || argv[0].empty() || argv[0][0] != '/') {
        return -1;
    }
    for (const auto& arg : argv) {
        if (arg.find('\0') != std::string::npos) {
            return -1;
        }
    }

    std::vector<char*> c_argv = BuildExecArgv(argv);
    const pid_t pid = ::fork();
    if (pid < 0) {
        return -1;
    }
    if (pid == 0) {
        (void)::setpgid(0, 0);
        const int devnull = ::open("/dev/null", O_RDWR);
        if (devnull >= 0) {
            (void)::dup2(devnull, STDIN_FILENO);
            (void)::dup2(devnull, STDOUT_FILENO);
            (void)::dup2(devnull, STDERR_FILENO);
            if (devnull > STDERR_FILENO) ::close(devnull);
        }
        (void)::fcntl(STDIN_FILENO, F_SETFD, 0);
        (void)::fcntl(STDOUT_FILENO, F_SETFD, 0);
        (void)::fcntl(STDERR_FILENO, F_SETFD, 0);
        CloseInheritedFds(-1);
        if (::chdir("/") != 0) {}
        ::execv(argv[0].c_str(), c_argv.data());
        _exit(127);
    }

    const int clamped_ms = startup_check_ms < 0 ? 0 : startup_check_ms;
    const long long deadline_ns = NowMonotonicNs() + static_cast<long long>(clamped_ms) * 1000000LL;
    int status = 0;
    for (;;) {
        const pid_t waited = ::waitpid(pid, &status, WNOHANG);
        if (waited == pid) {
            return -1;
        }
        if (waited < 0 && errno != EINTR) {
            return -1;
        }
        if (NowMonotonicNs() >= deadline_ns) {
            return pid;
        }
        ::usleep(10000);
    }
}

bool StopManagedProcess(pid_t pid, int timeout_ms, std::string_view expected_comm_substr) {
    if (pid <= 1) {
        return true;
    }

    int status = 0;
    const pid_t initial = ::waitpid(pid, &status, WNOHANG);
    if (initial == pid) {
        return true;
    }
    const bool is_direct_child = !(initial < 0 && errno == ECHILD);
    if (!is_direct_child) {
        const ProcMatch match = VerifyProcIdentity(pid, expected_comm_substr);
        if (match == ProcMatch::kGone || match == ProcMatch::kMismatch) {
            return true;
        }
    }

    if (is_direct_child) {
        (void)::kill(-pid, SIGTERM);
    }
    if (::kill(pid, SIGTERM) != 0 && errno == ESRCH) {
        if (is_direct_child) {
            while (::waitpid(pid, &status, WNOHANG) < 0 && errno == EINTR) {
            }
        }
        return true;
    }

    const int clamped_ms = timeout_ms < 0 ? 0 : timeout_ms;
    const long long deadline_ns = NowMonotonicNs() + static_cast<long long>(clamped_ms) * 1000000LL;
    for (;;) {
        if (is_direct_child) {
            const pid_t waited = ::waitpid(pid, &status, WNOHANG);
            if (waited == pid) return true;
            if (waited < 0 && errno == ECHILD) return true;
        } else {
            if (VerifyProcIdentity(pid, expected_comm_substr) != ProcMatch::kMatch) {
                return true;
            }
        }
        if (NowMonotonicNs() >= deadline_ns) {
            break;
        }
        ::usleep(20000);
    }

    if (is_direct_child) {
        (void)::kill(-pid, SIGKILL);
    }
    (void)::kill(pid, SIGKILL);
    if (is_direct_child) {
        while (::waitpid(pid, &status, 0) < 0 && errno == EINTR) {
        }
        return true;
    }

    const long long kill_deadline = NowMonotonicNs() + 500000000LL;
    while (NowMonotonicNs() < kill_deadline) {
        if (VerifyProcIdentity(pid, expected_comm_substr) != ProcMatch::kMatch) {
            return true;
        }
        ::usleep(20000);
    }
    return VerifyProcIdentity(pid, expected_comm_substr) != ProcMatch::kMatch;
}

bool IsManagedProcessAlive(pid_t pid, std::string_view expected_comm_substr) {
    if (pid <= 1) {
        return false;
    }
    int status = 0;
    const pid_t waited = ::waitpid(pid, &status, WNOHANG);
    if (waited == pid) {
        return false;
    }
    if (waited == 0) {
        return true;
    }
    if (errno == ECHILD) {
        return VerifyProcIdentity(pid, expected_comm_substr) == ProcMatch::kMatch;
    }
    return false;
}

ProcessRunner DefaultProcessRunner(std::string expected_comm_substr) {
    ProcessRunner runner;
    runner.run = [](const std::vector<std::string>& argv, int timeout_ms, bool capture_stdout) {
        return RunArgvWithTimeout(argv, timeout_ms, capture_stdout);
    };
    runner.spawn = [](const std::vector<std::string>& argv) {
        return SpawnDetachedArgv(argv, 50);
    };
    runner.stop = [expected = expected_comm_substr](pid_t pid, int timeout_ms) {
        return StopManagedProcess(pid, timeout_ms, expected);
    };
    runner.is_alive = [expected = std::move(expected_comm_substr)](pid_t pid) {
        return IsManagedProcessAlive(pid, expected);
    };
    return runner;
}

}  // namespace darklor
