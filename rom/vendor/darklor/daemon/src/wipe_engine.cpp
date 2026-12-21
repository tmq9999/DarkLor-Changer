#include "darklor/wipe_engine.h"

#include <algorithm>
#include <cerrno>
#include <csignal>
#include <cstdlib>
#include <ctime>
#include <dirent.h>
#include <fcntl.h>
#include <limits.h>
#include <set>
#include <sys/stat.h>
#include <sys/types.h>
#include <sys/wait.h>
#include <unistd.h>

namespace darklor {
namespace {

static constexpr const char* kDefaultResetPackages[] = {
    "com.google.android.gms",
    "com.google.android.gsf",
    "com.google.android.gsf.login",
    "com.android.vending",
    "com.google.android.apps.subscriptions.red",
    "com.android.webview",
    "com.google.android.webview",
    "com.android.providers.media",
    "com.google.android.adservices.api",
    "com.android.chrome",
};

void RecordOp(bool ok, size_t removed, WipeExecResult* res) {
    res->wiped_paths += removed;
    if (ok) ++res->executed_actions;
    else ++res->failed_actions;
}

bool IsExempt(const WipeSpec& spec, const std::string& package) {
    return std::find(spec.exempt_packages.begin(), spec.exempt_packages.end(), package) != spec.exempt_packages.end();
}

void Add(std::vector<std::string>& out, std::set<std::string>& seen, std::string action) {
    if (!IsForbiddenTarget(action) && seen.insert(action).second) {
        out.push_back(std::move(action));
    }
}

std::string NormalizePathToken(std::string_view token) {
    while (!token.empty() && (token.front() == '\'' || token.front() == '"' || token.front() == '-')) {
        token.remove_prefix(1);
    }
    while (!token.empty() && (token.back() == '\'' || token.back() == '"' || token.back() == ',')) {
        token.remove_suffix(1);
    }
    std::string out;
    out.reserve(token.size());
    for (const char c : token) {
        if (c == '/' && !out.empty() && out.back() == '/') {
            continue;
        }
        out.push_back(c);
    }
    while (out.size() > 1 && out.back() == '/') {
        out.pop_back();
    }
    return out;
}

bool HasParentTraversal(std::string_view path) {
    size_t pos = 0;
    while (pos <= path.size()) {
        const size_t slash = path.find('/', pos);
        const auto seg = path.substr(pos, slash == std::string_view::npos ? std::string_view::npos : slash - pos);
        if (seg == "..") {
            return true;
        }
        if (slash == std::string_view::npos) break;
        pos = slash + 1;
    }
    return false;
}

bool PathMatchesOrUnder(std::string_view path, std::string_view prefix) {
    return path == prefix ||
           (path.size() > prefix.size() && path.starts_with(prefix) && path[prefix.size()] == '/');
}

bool PathTokenForbidden(std::string_view token) {
    const std::string p = NormalizePathToken(token);
    if (p.empty()) return false;
    if (HasParentTraversal(p)) return true;
    if (p.front() != '/') return false;

    static constexpr std::string_view kForbiddenSubtrees[] = {
        "/mnt/vendor/efs",
        "/mnt/vendor/cpefs",
        "/system",
        "/vendor",
        "/cache",
        "/data/user",
        "/data/user_de",
        "/data/data",
        "/data/vendor",
        "/data/property",
        "/data/app",
        "/data/dalvik-cache",
        "/data/misc/vold",
    };
    for (const auto prefix : kForbiddenSubtrees) {
        if (PathMatchesOrUnder(p, prefix)) {
            return true;
        }
    }

    static constexpr std::string_view kForbiddenExact[] = {
        "/",
        "/data",
        "/data/*",
        "/data/system",
        "/data/system/*",
        "/data/system/users",
        "/data/system/users/*",
        "/data/system/users/0",
        "/data/system/users/0/*",
        "/data/system/packages.xml",
        "/data/system/packages.list",
        "/data/system/users/0.xml",
        "/data/misc",
        "/data/misc/*",
        "/data/misc/keystore",
        "/data/misc/keystore/*",
    };
    for (const auto exact : kForbiddenExact) {
        if (p == exact) {
            return true;
        }
    }
    return false;
}

std::string JoinWithRoot(std::string_view root_prefix, std::string_view abs_path) {
    if (root_prefix.empty()) {
        return std::string(abs_path);
    }
    std::string out(root_prefix);
    while (out.size() > 1 && out.back() == '/') {
        out.pop_back();
    }
    if (!abs_path.starts_with('/')) {
        out.push_back('/');
    }
    out.append(abs_path);
    return out;
}

bool RemoveEntryRecursiveCount(const std::string& path, size_t* removed_count) {
    struct stat st{};
    if (::lstat(path.c_str(), &st) != 0) {
        return errno == ENOENT;
    }
    if (!S_ISDIR(st.st_mode)) {
        if (::unlink(path.c_str()) == 0 || errno == ENOENT) {
            if (removed_count) ++(*removed_count);
            return true;
        }
        return false;
    }

    DIR* dir = ::opendir(path.c_str());
    if (!dir) {
        return errno == ENOENT;
    }
    bool ok = true;
    while (struct dirent* ent = ::readdir(dir)) {
        const std::string_view name(ent->d_name);
        if (name == "." || name == "..") continue;
        std::string child = path;
        if (child.back() != '/') child.push_back('/');
        child.append(name);
        if (!RemoveEntryRecursiveCount(child, removed_count)) {
            ok = false;
        }
    }
    ::closedir(dir);

    if (::rmdir(path.c_str()) == 0 || errno == ENOENT) {
        if (removed_count) ++(*removed_count);
        return ok;
    }
    return false;
}

bool RemoveTreeContentsOnlyCount(const std::string& dir_path, size_t* removed_count) {
    struct stat st{};
    if (::lstat(dir_path.c_str(), &st) != 0) {
        return errno == ENOENT || errno == ENOTDIR;
    }
    if (!S_ISDIR(st.st_mode)) {
        return false;
    }
    DIR* dir = ::opendir(dir_path.c_str());
    if (!dir) {
        return errno == ENOENT;
    }
    bool ok = true;
    while (struct dirent* ent = ::readdir(dir)) {
        const std::string_view name(ent->d_name);
        if (name == "." || name == "..") continue;
        std::string child = dir_path;
        if (child.back() != '/') child.push_back('/');
        child.append(name);
        if (!RemoveEntryRecursiveCount(child, removed_count)) {
            ok = false;
        }
    }
    ::closedir(dir);
    return ok;
}

template <typename Pred>
bool RemoveMatchingEntries(const std::string& dir_path, Pred pred, size_t* removed_count) {
    struct stat st{};
    if (::lstat(dir_path.c_str(), &st) != 0) {
        return errno == ENOENT || errno == ENOTDIR;
    }
    if (!S_ISDIR(st.st_mode)) {
        return false;
    }
    DIR* dir = ::opendir(dir_path.c_str());
    if (!dir) {
        return errno == ENOENT;
    }
    bool ok = true;
    while (struct dirent* ent = ::readdir(dir)) {
        const std::string_view name(ent->d_name);
        if (name == "." || name == "..") continue;
        if (pred(name)) {
            std::string child = dir_path;
            if (child.back() != '/') child.push_back('/');
            child.append(name);
            if (!RemoveEntryRecursiveCount(child, removed_count)) {
                ok = false;
            }
        }
    }
    ::closedir(dir);
    return ok;
}

bool RunPmCommand(const char* subcmd, const std::string& package) {
    if (!IsValidPackageName(package)) {
        return false;
    }
    char arg0[] = "/system/bin/pm";
    char* const argv[] = {
        arg0,
        const_cast<char*>(subcmd),
        const_cast<char*>(package.c_str()),
        nullptr,
    };
    return RunCommandWithTimeout(arg0, argv, 15000);
}

bool PackageDataDirExistsOnDevice(const std::string& package) {
    const std::string ce = "/data/user/0/" + package;
    const std::string legacy = "/data/data/" + package;
    return ::access(ce.c_str(), F_OK) == 0 || ::access(legacy.c_str(), F_OK) == 0;
}

void CleanPerAppWebviewCaches(std::string_view root_prefix,
                              const WipeSpec& spec,
                              WipeExecResult* res) {
    const std::string user0 = JoinWithRoot(root_prefix, "/data/user/0");
    struct stat root_st{};
    if (::lstat(user0.c_str(), &root_st) != 0 || !S_ISDIR(root_st.st_mode)) {
        return;
    }
    DIR* dir = ::opendir(user0.c_str());
    if (!dir) {
        return;
    }
    while (struct dirent* ent = ::readdir(dir)) {
        const std::string_view name(ent->d_name);
        if (name == "." || name == "..") continue;
        const std::string pkg(name);
        if (!IsValidPackageName(pkg) || IsExempt(spec, pkg)) continue;
        if ((pkg.starts_with("com.android.") && pkg != "com.android.chrome") ||
            pkg.starts_with("org.lineageos.")) {
            continue;
        }
        const std::string pkg_dir = user0 + "/" + pkg;
        struct stat pst{};
        if (::lstat(pkg_dir.c_str(), &pst) != 0 || !S_ISDIR(pst.st_mode)) continue;

        for (const char* sub : {"/app_webview", "/cache/WebView", "/cache/org.chromium.android_webview"}) {
            const std::string sub_dir = pkg_dir + sub;
            struct stat sst{};
            if (::lstat(sub_dir.c_str(), &sst) == 0 && S_ISDIR(sst.st_mode)) {
                size_t removed = 0;
                const bool ok = RemoveTreeContentsOnlyCount(sub_dir, &removed);
                if (removed > 0 || !ok) {
                    RecordOp(ok, removed, res);
                }
            }
        }
    }
    ::closedir(dir);
}

void CleanSdcardBase(std::string_view root_prefix,
                     std::string_view base_dir,
                     bool clear_all,
                     bool clear_dotfiles,
                     WipeExecResult* res) {
    std::string target_base = JoinWithRoot(root_prefix, base_dir);
    struct stat st{};
    if (::lstat(target_base.c_str(), &st) == 0 && S_ISLNK(st.st_mode)) {
        char resolved[PATH_MAX];
        if (::realpath(target_base.c_str(), resolved) == nullptr) {
            return;
        }
        if (IsForbiddenTarget(resolved)) {
            return;
        }
        target_base = resolved;
    }
    if (clear_all) {
        size_t removed = 0;
        const bool ok = RemoveTreeContentsOnlyCount(target_base, &removed);
        RecordOp(ok, removed, res);
        return;
    }
    if (!clear_dotfiles) return;

    for (const char* exact : {".utdid", ".DataStorage"}) {
        size_t removed = 0;
        const std::string full = target_base + "/" + exact;
        const bool ok = RemoveEntryRecursiveCount(full, &removed);
        RecordOp(ok, removed, res);
    }
    for (const std::string_view prefix : {".facebook", ".gs_fs", ".probe"}) {
        size_t removed = 0;
        const bool ok = RemoveMatchingEntries(
            target_base,
            [prefix](std::string_view name) { return name.starts_with(prefix); },
            &removed);
        RecordOp(ok, removed, res);
    }
}

}  // namespace

bool IsValidPackageName(std::string_view package) {
    if (package.empty() || package.size() > 255) {
        return false;
    }
    if (package.front() == '.' || package.back() == '.') {
        return false;
    }
    if (package.find("..") != std::string_view::npos) {
        return false;
    }
    for (const char c : package) {
        const bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                        (c >= '0' && c <= '9') || c == '.' || c == '_';
        if (!ok) {
            return false;
        }
    }
    return true;
}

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

bool RemoveTreeContentsOnly(const std::string& dir_path) {
    return RemoveTreeContentsOnlyCount(dir_path, nullptr);
}

bool RunCommandWithTimeout(const char* exe_path, char* const argv[], int timeout_ms) {
    if (exe_path == nullptr || exe_path[0] == '\0' || argv == nullptr || argv[0] == nullptr) {
        return false;
    }
    const pid_t pid = ::fork();
    if (pid < 0) {
        return false;
    }
    if (pid == 0) {
        (void)::setpgid(0, 0);
        const int devnull = ::open("/dev/null", O_RDWR);
        if (devnull >= 0) {
            (void)::dup2(devnull, STDIN_FILENO);
            (void)::dup2(devnull, STDOUT_FILENO);
            (void)::dup2(devnull, STDERR_FILENO);
            (void)::fcntl(STDIN_FILENO, F_SETFD, 0);
            (void)::fcntl(STDOUT_FILENO, F_SETFD, 0);
            (void)::fcntl(STDERR_FILENO, F_SETFD, 0);
            if (devnull > STDERR_FILENO) ::close(devnull);
        }
        ::execv(exe_path, argv);
        _exit(127);
    }

    const int clamped_ms = timeout_ms < 0 ? 0 : timeout_ms;
    struct timespec start{};
    ::clock_gettime(CLOCK_MONOTONIC, &start);
    const long long deadline_ns =
        static_cast<long long>(start.tv_sec) * 1000000000LL + start.tv_nsec +
        static_cast<long long>(clamped_ms) * 1000000LL;

    int status = 0;
    for (;;) {
        const pid_t waited = ::waitpid(pid, &status, WNOHANG);
        if (waited == pid) {
            return WIFEXITED(status) && WEXITSTATUS(status) == 0;
        }
        if (waited < 0) {
            if (errno == EINTR) continue;
            return false;
        }
        struct timespec now{};
        ::clock_gettime(CLOCK_MONOTONIC, &now);
        const long long now_ns = static_cast<long long>(now.tv_sec) * 1000000000LL + now.tv_nsec;
        if (now_ns >= deadline_ns) {
            (void)::kill(-pid, SIGKILL);
            (void)::kill(pid, SIGKILL);
            while (::waitpid(pid, &status, 0) < 0 && errno == EINTR) {
            }
            return false;
        }
        ::usleep(20000);
    }
}

std::vector<std::string> BuildWipePlan(const WipeSpec& spec, const std::vector<std::string>& installed_3p) {
    std::vector<std::string> out;
    std::set<std::string> seen;

    const bool wipe_accounts_and_gms =
        (spec.mode == "standard" || spec.mode == "deep" || spec.mode == "factory_reset");
    const bool wipe_telemetry =
        (spec.mode == "lite" || wipe_accounts_and_gms);

    if (wipe_accounts_and_gms) {
        for (const char* package : kDefaultResetPackages) {
            if (!IsExempt(spec, package)) {
                Add(out, seen, std::string("pm clear ") + package);
            }
        }
    }

    const bool deep_wipe = spec.mode == "deep" || spec.mode == "factory_reset";
    if (deep_wipe) {
        Add(out, seen, "rm -f /data/misc/keystore/persistent.sqlite*");
    }
    if (wipe_accounts_and_gms) {
        Add(out, seen, "rm -rf /data/system/sync/*");
        Add(out, seen, "rm -f /data/system/users/0/accounts_*.db*");
    }
    if (wipe_telemetry) {
        for (const char* path : {
                 "rm -rf /data/system/dropbox/*",
                 "rm -f /data/system/batterystats*",
                 "rm -rf /data/system/procstats/*",
                 "rm -rf /data/system/netstats/*",
                 "rm -rf /data/system/usagestats/*",
             }) {
            Add(out, seen, path);
        }
    }

    for (const auto& package : spec.wipe_packages) {
        if (IsValidPackageName(package) && !IsExempt(spec, package)) {
            Add(out, seen, "pm clear " + package);
        }
    }
    for (const auto& package : spec.uninstall_packages) {
        if (IsValidPackageName(package) && !IsExempt(spec, package)) {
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
            if (IsValidPackageName(package) && !IsExempt(spec, package)) {
                Add(out, seen, "pm uninstall " + package);
            }
        }
        Add(out, seen, "rm -rf /sdcard/*");
    } else if (spec.wipe_sdcard_all) {
        Add(out, seen, "rm -rf /sdcard/*");
    }

    return out;
}

WipeExecResult ExecuteWipePlan(const WipeSpec& spec,
                               const std::vector<std::string>& installed_3p,
                               std::string_view root_prefix,
                               std::function<bool(const char* op, const std::string& pkg)> pm_executor) {
    WipeExecResult res;
    const auto plan = BuildWipePlan(spec, installed_3p);
    res.planned_actions = plan.size();

    const bool wipe_accounts_and_gms =
        (spec.mode == "standard" || spec.mode == "deep" || spec.mode == "factory_reset");
    const bool wipe_telemetry =
        (spec.mode == "lite" || wipe_accounts_and_gms);

    // 1. Safe package-manager resets / uninstalls (skip real /system/bin/pm inside test sandboxes
    //    unless an injectable pm_executor was explicitly provided).
    if (root_prefix.empty() || pm_executor) {
        std::set<std::string> cleared;
        std::set<std::string> uninstalled;
        auto run_pm = [&](const char* op, std::set<std::string>& done, const std::string& package,
                          bool skip_if_absent_on_device) {
            if (!IsValidPackageName(package) || IsExempt(spec, package) || !done.insert(package).second) {
                return;
            }
            if (pm_executor) {
                RecordOp(pm_executor(op, package), 0, &res);
                return;
            }
            if (skip_if_absent_on_device && !PackageDataDirExistsOnDevice(package)) {
                RecordOp(true, 0, &res);
                return;
            }
            RecordOp(RunPmCommand(op, package), 0, &res);
        };
        if (wipe_accounts_and_gms) {
            for (const char* package : kDefaultResetPackages) {
                run_pm("clear", cleared, package, true);
            }
        }
        for (const auto& package : spec.wipe_packages) {
            run_pm("clear", cleared, package, true);
        }
        for (const auto& package : spec.uninstall_packages) {
            run_pm("uninstall", uninstalled, package, false);
        }
        if (spec.mode == "factory_reset") {
            for (const auto& package : installed_3p) {
                run_pm("uninstall", uninstalled, package, false);
            }
        }
    }

    // 2. Native POSIX content-only removal of safe telemetry directories (preserving root dirs).
    // On Android Enforcing builds, init (post-fs-data) and keystore2 handle /data/system/* and
    // /data/misc/keystore/* in their authorized domains; skip here when root_prefix is empty
    // to avoid SELinux AVC denials and spurious failed_actions while keeping sandbox tests active.
#ifdef __ANDROID__
    const bool run_sys_dir_wipes = !root_prefix.empty();
#else
    const bool run_sys_dir_wipes = true;
#endif
    if (run_sys_dir_wipes && wipe_telemetry) {
        for (const char* rel_dir : {
                 "/data/system/dropbox",
                 "/data/system/procstats",
                 "/data/system/netstats",
                 "/data/system/usagestats",
             }) {
            if (IsForbiddenTarget(rel_dir)) continue;
            size_t removed = 0;
            const bool ok = RemoveTreeContentsOnlyCount(JoinWithRoot(root_prefix, rel_dir), &removed);
            RecordOp(ok, removed, &res);
        }

        if (wipe_accounts_and_gms) {
            size_t removed = 0;
            const bool ok = RemoveTreeContentsOnlyCount(JoinWithRoot(root_prefix, "/data/system/sync"), &removed);
            RecordOp(ok, removed, &res);
        }

        {
            size_t removed = 0;
            const bool ok = RemoveMatchingEntries(
                JoinWithRoot(root_prefix, "/data/system"),
                [](std::string_view name) { return name.starts_with("batterystats"); },
                &removed);
            RecordOp(ok, removed, &res);
        }

        if (wipe_accounts_and_gms) {
            size_t removed = 0;
            const bool ok = RemoveMatchingEntries(
                JoinWithRoot(root_prefix, "/data/system/users/0"),
                [](std::string_view name) {
                    return name.starts_with("accounts_") && name.find(".db") != std::string_view::npos;
                },
                &removed);
            RecordOp(ok, removed, &res);
        }

        // Keystore2 DB removal is strictly gated to explicit deep / factory_reset only.
        if (spec.mode == "deep" || spec.mode == "factory_reset") {
            size_t removed = 0;
            const bool ok = RemoveMatchingEntries(
                JoinWithRoot(root_prefix, "/data/misc/keystore"),
                [](std::string_view name) { return name.starts_with("persistent.sqlite"); },
                &removed);
            RecordOp(ok, removed, &res);
        }
    }

    // 3. Per-app Chromium WebView storage/cookie/shader cleanup across surviving 3P apps.
    if (wipe_telemetry) {
        CleanPerAppWebviewCaches(root_prefix, spec, &res);
    }

    // 4. Safe /sdcard (and /data/media/0 on-device backing dir) tracker dotfile / full media cleanup.
    const bool clear_all_sd = spec.mode == "factory_reset" || spec.wipe_sdcard_all;
    CleanSdcardBase(root_prefix, "/sdcard", clear_all_sd, spec.wipe_sdcard_dotfiles, &res);
    if (root_prefix.empty()) {
        CleanSdcardBase(root_prefix, "/data/media/0", clear_all_sd, spec.wipe_sdcard_dotfiles, &res);
    }

    return res;
}

}  // namespace darklor
