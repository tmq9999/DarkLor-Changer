#pragma once

#include <cstddef>
#include <functional>
#include <string>
#include <string_view>
#include <sys/types.h>
#include <vector>

namespace darklor {

struct CommandResult {
    bool launched = false;
    bool ok = false;
    bool timed_out = false;
    int exit_code = -1;
    std::string stdout_data;
};

struct ProcessRunner {
    std::function<CommandResult(const std::vector<std::string>& argv, int timeout_ms, bool capture_stdout)> run;
    std::function<pid_t(const std::vector<std::string>& argv)> spawn;
    std::function<bool(pid_t pid, int timeout_ms)> stop;
    std::function<bool(pid_t pid)> is_alive;
};

CommandResult RunArgvWithTimeout(const std::vector<std::string>& argv,
                                 int timeout_ms,
                                 bool capture_stdout = false,
                                 size_t max_stdout_bytes = 512 * 1024);

pid_t SpawnDetachedArgv(const std::vector<std::string>& argv, int startup_check_ms = 50);

bool StopManagedProcess(pid_t pid, int timeout_ms = 1500, std::string_view expected_comm_substr = {});

bool IsManagedProcessAlive(pid_t pid, std::string_view expected_comm_substr = {});

ProcessRunner DefaultProcessRunner(std::string expected_comm_substr = "hev-socks5-tproxy");

}  // namespace darklor
