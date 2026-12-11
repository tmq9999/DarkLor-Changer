#include "darklor/wipe_engine.h"

#include <algorithm>
#include <set>

namespace darklor {
namespace {

bool IsExempt(const WipeSpec& spec, const std::string& package) {
    return std::find(spec.exempt_packages.begin(), spec.exempt_packages.end(), package) != spec.exempt_packages.end();
}

void Add(std::vector<std::string>& out, std::set<std::string>& seen, std::string action) {
    if (!IsForbiddenTarget(action) && seen.insert(action).second) {
        out.push_back(std::move(action));
    }
}

bool PathTokenForbidden(std::string_view token) {
    while (!token.empty() && (token.front() == '\'' || token.front() == '"' || token.front() == '-')) token.remove_prefix(1);
    while (!token.empty() && (token.back() == '\'' || token.back() == '"' || token.back() == ',')) token.remove_suffix(1);
    return token.starts_with("/mnt/vendor/efs") || token.starts_with("/mnt/vendor/cpefs") ||
           token == "/system" || token.starts_with("/system/") || token == "/vendor" ||
           token.starts_with("/vendor/");
}

}  // namespace

bool IsForbiddenTarget(std::string_view target) {
    size_t start = 0;
    while (start < target.size()) {
        while (start < target.size() && (target[start] == ' ' || target[start] == '\t')) ++start;
        size_t end = start;
        while (end < target.size() && target[end] != ' ' && target[end] != '\t') ++end;
        if (end > start && PathTokenForbidden(target.substr(start, end - start))) {
            return true;
        }
        start = end + 1;
    }
    return false;
}

std::vector<std::string> BuildWipePlan(const WipeSpec& spec, const std::vector<std::string>& installed_3p) {
    std::vector<std::string> out;
    std::set<std::string> seen;

    for (const char* package : {
             "com.google.android.gms", "com.google.android.gsf", "com.android.vending",
             "com.google.android.webview", "com.android.providers.media",
         }) {
        Add(out, seen, std::string("pm clear ") + package);
    }

    const bool deep_wipe = spec.mode == "deep" || spec.mode == "factory_reset";
    if (deep_wipe) {
        Add(out, seen, "rm -f /data/misc/keystore/persistent.sqlite*");
    }
    for (const char* path : {
             "rm -rf /data/system/sync",
             "rm -f /data/system/users/0/accounts_*.db",
             "rm -rf /data/system/dropbox/*",
             "rm -f /data/system/batterystats*",
             "rm -rf /data/system/procstats/*",
             "rm -rf /data/system/netstats/*",
             "rm -rf /data/system/usagestats/*",
             "rm -rf /data/data/com.android.providers.media/databases/*",
         }) {
        Add(out, seen, path);
    }

    for (const auto& package : spec.wipe_packages) {
        if (!IsExempt(spec, package)) {
            Add(out, seen, "pm clear " + package);
            Add(out, seen, "rm -rf /data/data/" + package);
            Add(out, seen, "rm -rf /data/user_de/0/" + package);
        }
    }
    for (const auto& package : spec.uninstall_packages) {
        if (!IsExempt(spec, package)) {
            Add(out, seen, "pm uninstall " + package);
        }
    }

    if (spec.wipe_sdcard_dotfiles || spec.wipe_sdcard_all) {
        for (const char* path : {
                 "rm -rf /sdcard/.utdid",
                 "rm -rf /sdcard/.DataStorage",
                 "rm -rf /sdcard/.facebook*",
                 "rm -rf /sdcard/.gs_fs*",
                 "rm -rf /sdcard/.probe*",
             }) {
            Add(out, seen, path);
        }
    }

    if (spec.mode == "factory_reset") {
        for (const auto& package : installed_3p) {
            if (!IsExempt(spec, package)) {
                Add(out, seen, "pm uninstall " + package);
            }
        }
        Add(out, seen, "rm -rf /sdcard/*");
    } else if (spec.wipe_sdcard_all) {
        Add(out, seen, "rm -rf /sdcard/*");
    }

    return out;
}

}  // namespace darklor
