#pragma once

#include <cstddef>
#include <functional>
#include <string>
#include <string_view>
#include <vector>

namespace darklor {

struct WipeSpec {
    std::string mode = "standard";
    std::vector<std::string> wipe_packages;
    std::vector<std::string> uninstall_packages;
    std::vector<std::string> exempt_packages = {"com.android.adbkeyboard", "com.darklor.audit"};
    bool wipe_sdcard_dotfiles = true;
    bool wipe_sdcard_all = false;
};

struct WipeExecResult {
    size_t planned_actions = 0;
    size_t executed_actions = 0;
    size_t wiped_paths = 0;
    size_t failed_actions = 0;
};

bool IsForbiddenTarget(std::string_view target);
bool IsValidPackageName(std::string_view package);
bool RemoveTreeContentsOnly(const std::string& dir_path);
bool RunCommandWithTimeout(const char* exe_path, char* const argv[], int timeout_ms);
std::vector<std::string> BuildWipePlan(const WipeSpec& spec, const std::vector<std::string>& installed_3p);
WipeExecResult ExecuteWipePlan(const WipeSpec& spec,
                               const std::vector<std::string>& installed_3p,
                               std::string_view root_prefix = {},
                               std::function<bool(const char* op, const std::string& pkg)> pm_executor = {});

}  // namespace darklor
