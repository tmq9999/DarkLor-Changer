#pragma once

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

bool IsForbiddenTarget(std::string_view target);
std::vector<std::string> BuildWipePlan(const WipeSpec& spec, const std::vector<std::string>& installed_3p);

}  // namespace darklor
