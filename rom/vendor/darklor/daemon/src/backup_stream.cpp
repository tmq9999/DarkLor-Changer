#include "darklor/backup_stream.h"

#include "darklor/darklor_num.h"
#include "darklor/process_exec.h"
#include "darklor/profile_kv.h"
#include "darklor/sha256.h"

#include <array>
#include <cerrno>
#include <cstring>
#include <dirent.h>
#include <fcntl.h>
#include <limits.h>
#include <map>
#include <set>
#include <sys/stat.h>
#include <unistd.h>

namespace darklor {
namespace {

constexpr char kArchiveMagic[8] = {'D', 'L', 'B', 'K', 'V', '1', '\0', '\n'};
constexpr size_t kMaxArchiveBytes = 512ULL * 1024ULL * 1024ULL;
constexpr size_t kMaxSingleEntryBytes = 480ULL * 1024ULL * 1024ULL;

struct AllowedEntrySpec {
    const char* name;
    mode_t mode;
    bool required;
};

constexpr uid_t kAidRoot = 0;
constexpr gid_t kAidKeystore = 1017;
constexpr gid_t kAidExtDataRw = 1078;
constexpr gid_t kAidCacheOffset = 10000;

constexpr AllowedEntrySpec kAllowedFiles[] = {
    {"profile.kv", 0644, true},
    {"profile.json", 0600, false},
    {"pif.json", 0644, false},
    {"keybox.xml", 0640, false},
    {"proxy.conf", 0600, false},
    {"packages.txt", 0644, false},
    {"appdata.tar.gz", 0600, false},
};

bool IsSafePackageName(std::string_view pkg) {
    if (pkg.empty() || pkg.size() > 128 || pkg.find("..") != std::string_view::npos) {
        return false;
    }
    bool has_dot = false;
    for (char c : pkg) {
        if (c == '.') {
            has_dot = true;
        } else if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                     (c >= '0' && c <= '9') || c == '_')) {
            return false;
        }
    }
    return has_dot;
}

bool IsExcludedFromAutoBackup(std::string_view pkg) {
    return pkg.rfind("com.google.android.gms", 0) == 0 ||
           pkg.rfind("com.google.android.gsf", 0) == 0 ||
           pkg == "com.android.vending" ||
           pkg == "com.darklor.audit" ||
           pkg.rfind("org.lineageos.", 0) == 0 ||
           pkg.rfind("com.android.", 0) == 0;
}

bool PathExists(const std::string& p) {
    struct stat st{};
    return ::lstat(p.c_str(), &st) == 0;
}

bool PathIsDirNoFollow(const std::string& p) {
    struct stat st{};
    return ::lstat(p.c_str(), &st) == 0 && S_ISDIR(st.st_mode);
}

bool PathIsSymlink(const std::string& p) {
    struct stat st{};
    return ::lstat(p.c_str(), &st) == 0 && S_ISLNK(st.st_mode);
}

std::string NormalizeRootPrefix(std::string root_dir) {
    while (root_dir.size() > 1 && root_dir.back() == '/') {
        root_dir.pop_back();
    }
    if (root_dir.empty()) {
        return "/";
    }
    return root_dir;
}

std::string RootJoin(const std::string& norm_root, std::string_view rel_no_leading_slash) {
    if (norm_root == "/") {
        return "/" + std::string(rel_no_leading_slash);
    }
    return norm_root + "/" + std::string(rel_no_leading_slash);
}

BackupEnvOptions NormalizeBackupEnv(BackupEnvOptions env) {
    env.root_dir = NormalizeRootPrefix(std::move(env.root_dir));
    if (env.packages_list_path.empty()) {
        env.packages_list_path = RootJoin(env.root_dir, "data/system/packages.list");
    }
    if (env.tar_bin.empty()) {
        env.tar_bin = (::access("/system/bin/tar", X_OK) == 0) ? "/system/bin/tar" : "/bin/tar";
    }
    if (env.am_bin.empty()) {
        env.am_bin = "/system/bin/am";
    }
    if (env.restorecon_bin.empty()) {
        env.restorecon_bin = "/system/bin/restorecon";
    }
    if (!env.process_runner.run) {
        env.process_runner = DefaultProcessRunner();
    }
    return env;
}

bool RemoveEntryNoFollow(const std::string& path, int depth = 0) {
    struct stat st{};
    if (::lstat(path.c_str(), &st) != 0) {
        return errno == ENOENT;
    }
    if (!S_ISDIR(st.st_mode)) {
        if (::unlink(path.c_str()) == 0 || errno == ENOENT) {
            return true;
        }
        // Best-effort clear immutable/readonly permissions before retrying unlink.
        (void)::chmod(path.c_str(), 0600);
        return ::unlink(path.c_str()) == 0 || errno == ENOENT;
    }
    if ((st.st_mode & 0700) != 0700) {
        (void)::chmod(path.c_str(), 0700);
    }
    bool ok = true;
    for (int pass = 0; pass < 3; ++pass) {
        DIR* dir = ::opendir(path.c_str());
        if (!dir) {
            if (errno == ENOENT) {
                return true;
            }
            if ((errno == EACCES || errno == EPERM) && pass == 0) {
                (void)::chmod(path.c_str(), 0700);
                continue;
            }
            return false;
        }
        ok = true;
        while (struct dirent* ent = ::readdir(dir)) {
            const std::string_view name(ent->d_name);
            if (name == "." || name == "..") continue;
            if (!RemoveEntryNoFollow(path + "/" + std::string(name), depth + 1)) {
                ok = false;
            }
        }
        ::closedir(dir);
        if (::rmdir(path.c_str()) == 0 || errno == ENOENT) {
            return true;
        }
        if ((errno == ENOTEMPTY || errno == EEXIST) && depth < 64 && pass < 2) {
            continue;
        }
        ok = false;
        break;
    }
    return ok;
}

// Clears existing entries inside an app data dir before extracting backup tarball,
// while strictly preserving any `lib` symlink pointing into /data/app/~~.../lib/*.
bool ClearAppDirPreservingLibSymlink(const std::string& dir_path) {
    if (!PathIsDirNoFollow(dir_path)) {
        return true;
    }
    (void)::chmod(dir_path.c_str(), 0700);
    for (int pass = 0; pass < 3; ++pass) {
        DIR* dir = ::opendir(dir_path.c_str());
        if (!dir) {
            return errno == ENOENT;
        }
        bool ok = true;
        while (struct dirent* ent = ::readdir(dir)) {
            const std::string_view name(ent->d_name);
            if (name == "." || name == "..") continue;
            const std::string child = dir_path + "/" + std::string(name);
            if (name == "lib" && PathIsSymlink(child)) {
                continue;
            }
            if (!RemoveEntryNoFollow(child)) {
                ok = false;
            }
        }
        ::closedir(dir);
        if (ok) {
            return true;
        }
    }
    return false;
}

bool ChownTreeNoFollow(const std::string& path,
                       uid_t uid,
                       gid_t gid,
                       bool enforce_chown,
                       bool is_root = true,
                       std::string* out_detail = nullptr) {
    struct stat st{};
    if (::lstat(path.c_str(), &st) != 0) {
        if (!is_root && errno == ENOENT) {
            return true;
        }
        if (out_detail && out_detail->empty()) {
            *out_detail = "lstat " + path + " errno=" + std::to_string(errno);
        }
        return false;
    }
    // Never touch the `lib` symlink owned by system/installd.
    if (S_ISLNK(st.st_mode)) {
        return true;
    }
    if (enforce_chown) {
        if (::lchown(path.c_str(), uid, gid) != 0) {
            if (!is_root && errno == ENOENT) {
                return true;
            }
            if (out_detail && out_detail->empty()) {
                *out_detail = "lchown " + path + " errno=" + std::to_string(errno);
            }
            return false;
        }
    }
    if (!S_ISDIR(st.st_mode)) {
        return true;
    }
    DIR* dir = ::opendir(path.c_str());
    if (!dir) {
        if (!is_root && errno == ENOENT) {
            return true;
        }
        if (out_detail && out_detail->empty()) {
            *out_detail = "opendir " + path + " errno=" + std::to_string(errno);
        }
        return false;
    }
    bool ok = true;
    while (struct dirent* ent = ::readdir(dir)) {
        const std::string_view name(ent->d_name);
        if (name == "." || name == "..") continue;
        const std::string child = path + "/" + std::string(name);
        if (name == "lib" && PathIsSymlink(child)) {
            continue;
        }
        if (!ChownTreeNoFollow(child, uid, gid, enforce_chown, false, out_detail)) {
            ok = false;
        }
    }
    ::closedir(dir);
    return ok;
}

bool EnsureCacheSubdir(const std::string& sub_path, uid_t uid, gid_t cache_gid, mode_t mode, bool enforce_chown) {
    if (PathIsSymlink(sub_path)) {
        if (::unlink(sub_path.c_str()) != 0) return false;
    }
    if (!PathIsDirNoFollow(sub_path)) {
        if (::mkdir(sub_path.c_str(), mode) != 0 && errno != EEXIST) {
            return false;
        }
    }
    if (enforce_chown) {
        if (::lchown(sub_path.c_str(), uid, cache_gid) != 0) {
            return false;
        }
    }
    // Run chmod AFTER lchown so Linux does not clear the 02000 setgid bit!
    return ::chmod(sub_path.c_str(), mode) == 0;
}

bool ReadSmallTextFile(const std::string& path, std::string* out) {
    const int fd = ::open(path.c_str(), O_RDONLY | O_CLOEXEC);
    if (fd < 0) return false;
    std::string body;
    char buf[4096];
    for (;;) {
        const ssize_t n = ::read(fd, buf, sizeof(buf));
        if (n < 0) {
            if (errno == EINTR) continue;
            ::close(fd);
            return false;
        }
        if (n == 0) break;
        if (body.size() + static_cast<size_t>(n) > 8U * 1024U * 1024U) {
            ::close(fd);
            return false;
        }
        body.append(buf, static_cast<size_t>(n));
    }
    ::close(fd);
    *out = std::move(body);
    return true;
}

bool ParsePackagesListLine(std::string_view line, std::string* pkg, int* uid, std::string* data_dir) {
    size_t pos = 0;
    auto next_tok = [&](std::string_view* tok) -> bool {
        while (pos < line.size() && (line[pos] == ' ' || line[pos] == '\t' || line[pos] == '\r')) ++pos;
        if (pos >= line.size()) return false;
        const size_t start = pos;
        while (pos < line.size() && line[pos] != ' ' && line[pos] != '\t' && line[pos] != '\r') ++pos;
        *tok = line.substr(start, pos - start);
        return true;
    };
    std::string_view t_pkg, t_uid, t_dbg, t_dir;
    if (!next_tok(&t_pkg) || !next_tok(&t_uid)) return false;
    int parsed_uid = 0;
    for (char c : t_uid) {
        if (c < '0' || c > '9') return false;
        parsed_uid = parsed_uid * 10 + (c - '0');
    }
    *pkg = std::string(t_pkg);
    *uid = parsed_uid;
    if (data_dir != nullptr) {
        if (next_tok(&t_dbg) && next_tok(&t_dir)) {
            *data_dir = std::string(t_dir);
        } else {
            data_dir->clear();
        }
    }
    return true;
}

std::vector<std::string> ResolveBackupPackages(std::string_view packages_csv,
                                               const std::string& packages_list_path) {
    std::vector<std::string> out;
    if (packages_csv.empty()) return out;

    bool all_user = false;
    std::set<std::string> seen;
    size_t start = 0;
    while (start < packages_csv.size()) {
        const size_t comma = packages_csv.find(',', start);
        const std::string_view tok = comma == std::string_view::npos
            ? packages_csv.substr(start)
            : packages_csv.substr(start, comma - start);
        if (tok == "__all_user__") {
            all_user = true;
        } else if (IsSafePackageName(tok) && seen.insert(std::string(tok)).second) {
            out.emplace_back(tok);
        }
        if (comma == std::string_view::npos) break;
        start = comma + 1;
    }

    if (all_user) {
        std::string plist;
        if (ReadSmallTextFile(packages_list_path, &plist)) {
            size_t pos = 0;
            while (pos < plist.size()) {
                const size_t nl = plist.find('\n', pos);
                const std::string_view line = nl == std::string_view::npos
                    ? std::string_view(plist).substr(pos)
                    : std::string_view(plist).substr(pos, nl - pos);
                std::string pkg;
                int uid = 0;
                std::string data_dir;
                if (ParsePackagesListLine(line, &pkg, &uid, &data_dir) && uid >= 10000 &&
                    IsSafePackageName(pkg) && !IsExcludedFromAutoBackup(pkg) &&
                    (data_dir.rfind("/data/user/0/", 0) == 0 || data_dir.rfind("/data/data/", 0) == 0)) {
                    if (seen.insert(pkg).second) {
                        out.push_back(std::move(pkg));
                    }
                }
                if (nl == std::string_view::npos) break;
                pos = nl + 1;
            }
        }
    }
    return out;
}

int LookupPackageUid(const std::string& packages_list_path, std::string_view target_pkg) {
    std::string plist;
    if (!ReadSmallTextFile(packages_list_path, &plist)) return -1;
    size_t pos = 0;
    while (pos < plist.size()) {
        const size_t nl = plist.find('\n', pos);
        const std::string_view line = nl == std::string_view::npos
            ? std::string_view(plist).substr(pos)
            : std::string_view(plist).substr(pos, nl - pos);
        std::string pkg;
        int uid = 0;
        if (ParsePackagesListLine(line, &pkg, &uid, nullptr) && pkg == target_pkg && uid >= 10000) {
            return uid;
        }
        if (nl == std::string_view::npos) break;
        pos = nl + 1;
    }
    return -1;
}

void AppendBe16(std::vector<uint8_t>* out, uint16_t v) {
    out->push_back(static_cast<uint8_t>((v >> 8U) & 0xffU));
    out->push_back(static_cast<uint8_t>(v & 0xffU));
}

void AppendBe32(std::vector<uint8_t>* out, uint32_t v) {
    out->push_back(static_cast<uint8_t>((v >> 24U) & 0xffU));
    out->push_back(static_cast<uint8_t>((v >> 16U) & 0xffU));
    out->push_back(static_cast<uint8_t>((v >> 8U) & 0xffU));
    out->push_back(static_cast<uint8_t>(v & 0xffU));
}

bool ReadBe16(std::span<const uint8_t> buf, size_t* pos, uint16_t* out) {
    if (*pos + 2 > static_cast<size_t>(buf.size())) return false;
    *out = static_cast<uint16_t>((static_cast<uint16_t>(buf[*pos]) << 8U) |
                                 static_cast<uint16_t>(buf[*pos + 1]));
    *pos += 2;
    return true;
}

bool ReadBe32(std::span<const uint8_t> buf, size_t* pos, uint32_t* out) {
    if (*pos + 4 > static_cast<size_t>(buf.size())) return false;
    *out = (static_cast<uint32_t>(buf[*pos]) << 24U) |
           (static_cast<uint32_t>(buf[*pos + 1]) << 16U) |
           (static_cast<uint32_t>(buf[*pos + 2]) << 8U) |
           static_cast<uint32_t>(buf[*pos + 3]);
    *pos += 4;
    return true;
}

enum class ReadStatus {
    kOk,
    kNotFound,
    kError,
};

ReadStatus ReadBoundedFile(const std::string& path, std::string* out) {
    const int fd = ::open(path.c_str(), O_RDONLY | O_CLOEXEC | O_NOFOLLOW);
    if (fd < 0) {
        return errno == ENOENT ? ReadStatus::kNotFound : ReadStatus::kError;
    }
    struct stat st{};
    if (::fstat(fd, &st) != 0 || !S_ISREG(st.st_mode) || st.st_size < 0 ||
        static_cast<size_t>(st.st_size) > kMaxSingleEntryBytes) {
        ::close(fd);
        return ReadStatus::kError;
    }
    std::string body;
    body.reserve(static_cast<size_t>(st.st_size));
    char chunk[8192];
    for (;;) {
        const ssize_t n = ::read(fd, chunk, sizeof(chunk));
        if (n < 0) {
            if (errno == EINTR) continue;
            ::close(fd);
            return ReadStatus::kError;
        }
        if (n == 0) break;
        if (body.size() + static_cast<size_t>(n) > kMaxSingleEntryBytes) {
            ::close(fd);
            return ReadStatus::kError;
        }
        body.append(chunk, static_cast<size_t>(n));
    }
    ::close(fd);
    *out = std::move(body);
    return ReadStatus::kOk;
}

const AllowedEntrySpec* FindAllowedSpec(std::string_view name) {
    for (const auto& spec : kAllowedFiles) {
        if (name == spec.name) return &spec;
    }
    return nullptr;
}

}  // namespace

bool BackupStream::ValidateManifest(std::string_view manifest_json) {
    const auto key = manifest_json.find("\"format\"");
    if (key == std::string_view::npos) return false;
    const auto colon = manifest_json.find(':', key + 8);
    if (colon == std::string_view::npos) return false;
    const auto open = manifest_json.find('"', colon + 1);
    if (open == std::string_view::npos) return false;
    const auto close = manifest_json.find('"', open + 1);
    return close != std::string_view::npos && manifest_json.substr(open + 1, close - open - 1) == "darklor-v1";
}

bool BackupStream::PackDirectory(const std::string& cache_dir,
                                 std::vector<uint8_t>* out_archive,
                                 std::string* out_sha256_hex,
                                 size_t* out_file_count,
                                 std::string* out_error,
                                 std::string_view packages_csv,
                                 const BackupEnvOptions& raw_env) {
    if (!out_archive || !out_sha256_hex) return false;
    const BackupEnvOptions env = NormalizeBackupEnv(raw_env);

    struct PackedItem {
        std::string name;
        uint32_t mode;
        std::string body;
    };
    std::vector<PackedItem> items;

    for (const auto& spec : kAllowedFiles) {
        if (std::string_view(spec.name) == "appdata.tar.gz" ||
            std::string_view(spec.name) == "packages.txt") {
            continue;
        }
        std::string body;
        const ReadStatus st = ReadBoundedFile(cache_dir + "/" + spec.name, &body);
        if (st == ReadStatus::kNotFound) {
            if (spec.required) {
                if (out_error) *out_error = "ERR_NO_ACTIVE_PROFILE";
                return false;
            }
            continue;
        }
        if (st != ReadStatus::kOk || body.empty()) {
            if (spec.required) {
                if (out_error) *out_error = "ERR_NO_ACTIVE_PROFILE";
                return false;
            }
            continue;
        }
        if (std::string_view(spec.name) == "profile.kv" && !ParseAndVerifyProfileKv(body).has_value()) {
            if (out_error) *out_error = "ERR_NO_ACTIVE_PROFILE";
            return false;
        }
        items.push_back(PackedItem{spec.name, static_cast<uint32_t>(spec.mode), std::move(body)});
    }

    // Optional Full Backup: pack user app data (/data/user/0, /data/user_de/0, Android/data)
    const std::vector<std::string> pkgs = ResolveBackupPackages(packages_csv, env.packages_list_path);
    if (!pkgs.empty()) {
        std::string pkg_list_body;
        std::vector<std::string> active_pkgs;
        std::vector<std::string> rel_paths;
        std::vector<std::string> exclude_flags;
        auto collect_non_excluded_children = [&](const std::string& rel_pkg_dir) -> bool {
            const std::string abs_dir = RootJoin(env.root_dir, rel_pkg_dir);
            if (!PathIsDirNoFollow(abs_dir)) {
                return false;
            }
            DIR* d = ::opendir(abs_dir.c_str());
            if (!d) {
                return false;
            }
            bool any_dir = true;
            while (struct dirent* ent = ::readdir(d)) {
                const std::string_view name(ent->d_name);
                if (name == "." || name == ".." ||
                    name == "lib" || name == "cache" || name == "code_cache") {
                    continue;
                }
                const std::string abs_child = abs_dir + "/" + std::string(name);
                // Skip symlinks inside app_data_file (public/domain.te:1150 forbids lnk_file read).
                if (PathIsSymlink(abs_child)) {
                    continue;
                }
                rel_paths.push_back(rel_pkg_dir + "/" + std::string(name));
            }
            ::closedir(d);
            return any_dir;
        };

        for (const auto& pkg : pkgs) {
            bool added_pkg = false;
            const std::string p_ce = "data/user/0/" + pkg;
            const std::string p_de = "data/user_de/0/" + pkg;
            const std::string p_ext = "data/media/0/Android/data/" + pkg;
            if (collect_non_excluded_children(p_ce)) added_pkg = true;
            if (collect_non_excluded_children(p_de)) added_pkg = true;
            if (collect_non_excluded_children(p_ext)) added_pkg = true;
            if (added_pkg) {
                active_pkgs.push_back(pkg);
                pkg_list_body += pkg;
                pkg_list_body.push_back('\n');
                for (const char* sub : {"lib", "cache", "code_cache"}) {
                    exclude_flags.push_back("--exclude=" + p_ce + "/" + sub);
                    exclude_flags.push_back("--exclude=" + p_ce + "/" + sub + "/*");
                    exclude_flags.push_back("--exclude=" + p_de + "/" + sub);
                    exclude_flags.push_back("--exclude=" + p_de + "/" + sub + "/*");
                    exclude_flags.push_back("--exclude=" + p_ext + "/" + sub);
                    exclude_flags.push_back("--exclude=" + p_ext + "/" + sub + "/*");
                }
            }
        }
        if (!rel_paths.empty()) {
            // Quiesce each target package before reading SQLite / MMKV / prefs files.
            for (const auto& pkg : active_pkgs) {
                const CommandResult am_res = env.process_runner.run({env.am_bin, "force-stop", pkg}, 10000, false);
                if (!am_res.ok) {
                    if (out_error) *out_error = "ERR_IO";
                    return false;
                }
            }

            const std::string tmp_tar = cache_dir + "/.dlbk_appdata.tar.gz";
            (void)::unlink(tmp_tar.c_str());
            std::vector<std::string> tar_args = {env.tar_bin, "-czf", tmp_tar};
            tar_args.insert(tar_args.end(), exclude_flags.begin(), exclude_flags.end());
            tar_args.push_back("-C");
            tar_args.push_back(env.root_dir);
            tar_args.insert(tar_args.end(), rel_paths.begin(), rel_paths.end());

            const CommandResult tar_res = env.process_runner.run(tar_args, 120000, false);
            if (!tar_res.ok) {
                (void)::unlink(tmp_tar.c_str());
                if (out_error) *out_error = "ERR_IO";
                return false;
            }
            std::string appdata_body;
            const ReadStatus tar_read = ReadBoundedFile(tmp_tar, &appdata_body);
            (void)::unlink(tmp_tar.c_str());
            if (tar_read != ReadStatus::kOk || appdata_body.empty()) {
                if (out_error) *out_error = "ERR_IO";
                return false;
            }
            items.push_back(PackedItem{"packages.txt", 0644U, std::move(pkg_list_body)});
            items.push_back(PackedItem{"appdata.tar.gz", 0600U, std::move(appdata_body)});
        }
    }

    std::string manifest = "{\"format\":\"darklor-v1\",\"version\":1,\"files\":" +
                           U64ToString(items.size()) + "}";

    std::vector<uint8_t> archive;
    archive.insert(archive.end(), std::begin(kArchiveMagic), std::end(kArchiveMagic));
    AppendBe32(&archive, static_cast<uint32_t>(items.size() + 1));

    auto append_entry = [&](std::string_view name, uint32_t mode, std::string_view body) {
        AppendBe16(&archive, static_cast<uint16_t>(name.size()));
        archive.insert(archive.end(), name.begin(), name.end());
        AppendBe32(&archive, mode);
        AppendBe32(&archive, static_cast<uint32_t>(body.size()));
        archive.insert(archive.end(), body.begin(), body.end());
    };

    append_entry("MANIFEST.json", 0644U, manifest);
    for (const auto& item : items) {
        append_entry(item.name, item.mode, item.body);
    }

    Sha256 inner_sha;
    inner_sha.Update(archive.data(), archive.size());
    const auto inner_digest = inner_sha.Final();
    archive.insert(archive.end(), inner_digest.begin(), inner_digest.end());

    Sha256 full_sha;
    full_sha.Update(archive.data(), archive.size());
    *out_sha256_hex = Sha256::Hex(full_sha.Final());
    if (out_file_count) *out_file_count = items.size();
    *out_archive = std::move(archive);
    return true;
}

bool BackupStream::RestoreDirectory(const std::string& cache_dir,
                                    std::span<const uint8_t> archive,
                                    std::string* out_sha256_hex,
                                    std::string* out_error,
                                    const BackupEnvOptions& raw_env,
                                    std::string* out_detail) {
    const BackupEnvOptions env = NormalizeBackupEnv(raw_env);
    const size_t archive_len = static_cast<size_t>(archive.size());
    if (archive_len < sizeof(kArchiveMagic) + 4 + 32 || archive_len > kMaxArchiveBytes) {
        if (out_error) *out_error = "ERR_BAD_ARCHIVE";
        return false;
    }
    if (std::memcmp(archive.data(), kArchiveMagic, sizeof(kArchiveMagic)) != 0) {
        if (out_error) *out_error = "ERR_BAD_ARCHIVE";
        return false;
    }

    const size_t payload_end = archive_len - 32;
    Sha256 inner_sha;
    inner_sha.Update(archive.data(), payload_end);
    const auto expected_inner = inner_sha.Final();
    uint8_t diff = 0;
    for (size_t i = 0; i < 32; ++i) {
        diff |= static_cast<uint8_t>(expected_inner[i] ^ archive[payload_end + i]);
    }
    if (diff != 0) {
        if (out_error) *out_error = "ERR_BAD_ARCHIVE";
        return false;
    }

    const std::span<const uint8_t> body_span = archive.subspan(0, payload_end);
    const size_t body_len = static_cast<size_t>(body_span.size());
    size_t pos = sizeof(kArchiveMagic);
    uint32_t entry_count = 0;
    if (!ReadBe32(body_span, &pos, &entry_count) || entry_count < 2 || entry_count > 16) {
        if (out_error) *out_error = "ERR_BAD_ARCHIVE";
        return false;
    }

    struct ParsedEntry {
        std::string name;
        mode_t mode;
        std::string body;
    };
    std::vector<ParsedEntry> files;
    std::set<std::string> seen_names;
    bool has_valid_manifest = false;
    bool has_valid_profile_kv = false;

    for (uint32_t idx = 0; idx < entry_count; ++idx) {
        uint16_t name_len = 0;
        if (!ReadBe16(body_span, &pos, &name_len) || name_len == 0 || name_len > 64 ||
            pos + name_len > body_len) {
            if (out_error) *out_error = "ERR_BAD_ARCHIVE";
            return false;
        }
        std::string name(reinterpret_cast<const char*>(body_span.data() + pos), name_len);
        pos += name_len;

        uint32_t mode_raw = 0;
        uint32_t content_len = 0;
        if (!ReadBe32(body_span, &pos, &mode_raw) ||
            !ReadBe32(body_span, &pos, &content_len) ||
            content_len == 0 || content_len > kMaxSingleEntryBytes ||
            pos + content_len > body_len) {
            if (out_error) *out_error = "ERR_BAD_ARCHIVE";
            return false;
        }
        std::string content(reinterpret_cast<const char*>(body_span.data() + pos), content_len);
        pos += content_len;

        if (!seen_names.insert(name).second) {
            if (out_error) *out_error = "ERR_BAD_ARCHIVE";
            return false;
        }
        if (idx == 0) {
            if (name != "MANIFEST.json" || !ValidateManifest(content)) {
                if (out_error) *out_error = "ERR_BAD_ARCHIVE";
                return false;
            }
            has_valid_manifest = true;
            continue;
        }

        const AllowedEntrySpec* spec = FindAllowedSpec(name);
        if (!spec) {
            if (out_error) *out_error = "ERR_BAD_ARCHIVE";
            return false;
        }
        if (name == "profile.kv") {
            if (!ParseAndVerifyProfileKv(content).has_value()) {
                if (out_error) *out_error = "ERR_BAD_ARCHIVE";
                return false;
            }
            has_valid_profile_kv = true;
        }
        files.push_back(ParsedEntry{std::move(name), spec->mode, std::move(content)});
    }

    if (pos != body_len || !has_valid_manifest || !has_valid_profile_kv) {
        if (out_error) *out_error = "ERR_BAD_ARCHIVE";
        return false;
    }

    // Pre-validate app-data package list & installed UIDs BEFORE mutating cache or app dirs.
    std::string restored_packages_txt;
    std::string restored_appdata_tar;
    for (const auto& f : files) {
        if (f.name == "packages.txt") restored_packages_txt = f.body;
        else if (f.name == "appdata.tar.gz") restored_appdata_tar = f.body;
    }

    struct RestorePkgTarget {
        std::string pkg;
        uid_t uid = 0;
    };
    std::vector<RestorePkgTarget> app_targets;
    if (!restored_appdata_tar.empty()) {
        if (restored_packages_txt.empty()) {
            if (out_error) *out_error = "ERR_BAD_ARCHIVE";
            return false;
        }
        size_t ppos = 0;
        while (ppos < restored_packages_txt.size()) {
            const size_t nl = restored_packages_txt.find('\n', ppos);
            std::string_view raw_pkg = nl == std::string_view::npos
                ? std::string_view(restored_packages_txt).substr(ppos)
                : std::string_view(restored_packages_txt).substr(ppos, nl - ppos);
            if (!raw_pkg.empty() && raw_pkg.back() == '\r') raw_pkg.remove_suffix(1);
            if (!raw_pkg.empty()) {
                if (!IsSafePackageName(raw_pkg)) {
                    if (out_error) *out_error = "ERR_BAD_ARCHIVE";
                    return false;
                }
                const int uid = LookupPackageUid(env.packages_list_path, raw_pkg);
                if (uid < 10000) {
                    if (out_error) *out_error = "ERR_PACKAGE_NOT_INSTALLED";
                    return false;
                }
                app_targets.push_back(RestorePkgTarget{std::string(raw_pkg), static_cast<uid_t>(uid)});
            }
            if (nl == std::string_view::npos) break;
            ppos = nl + 1;
        }
        if (app_targets.empty()) {
            if (out_error) *out_error = "ERR_BAD_ARCHIVE";
            return false;
        }
    }

    // All archive checks passed before any disk mutation; write atomically now.
    auto fail_io = [&](const std::string& detail) -> bool {
        if (out_error) *out_error = "ERR_IO";
        if (out_detail && !detail.empty()) *out_detail = detail;
        return false;
    };
    const bool enforce_chown = (::geteuid() == 0);
    for (const auto& f : files) {
        if (f.name == "packages.txt" || f.name == "appdata.tar.gz") {
            continue;
        }
        const std::string out_path = cache_dir + "/" + f.name;
        if (!AtomicWriteFile(out_path, f.body, f.mode)) {
            return fail_io("write " + out_path + " errno=" + std::to_string(errno));
        }
        if (f.name == "keybox.xml" && enforce_chown) {
            if (::chown(out_path.c_str(), kAidRoot, kAidKeystore) != 0 ||
                ::chmod(out_path.c_str(), 0640) != 0) {
                return fail_io("chown_keybox errno=" + std::to_string(errno));
            }
        }
    }
    for (const auto& spec : kAllowedFiles) {
        if (spec.required || std::string_view(spec.name) == "appdata.tar.gz" ||
            std::string_view(spec.name) == "packages.txt") {
            continue;
        }
        if (seen_names.find(spec.name) == seen_names.end()) {
            const std::string path = cache_dir + "/" + spec.name;
            if (::unlink(path.c_str()) != 0 && errno != ENOENT) {
                return fail_io("unlink " + path + " errno=" + std::to_string(errno));
            }
        }
    }

    // Restore optional user app data tarball + fix UID/GID ownership, cache dirs, and SELinux contexts.
    if (!restored_appdata_tar.empty()) {
        for (const auto& target : app_targets) {
            const std::string ce = RootJoin(env.root_dir, "data/user/0/" + target.pkg);
            const std::string de = RootJoin(env.root_dir, "data/user_de/0/" + target.pkg);
            const std::string ext = RootJoin(env.root_dir, "data/media/0/Android/data/" + target.pkg);
            bool cleared = false;
            int last_errno = 0;
            std::string last_stage;
            for (int attempt = 0; attempt < 3; ++attempt) {
                const CommandResult am_res =
                    env.process_runner.run({env.am_bin, "force-stop", target.pkg}, 10000, true);
                if (!am_res.ok) {
                    return fail_io("am_pre_" + target.pkg + " exit=" + std::to_string(am_res.exit_code));
                }
                if (!ClearAppDirPreservingLibSymlink(ce)) {
                    last_errno = errno;
                    last_stage = "clear_ce ";
                    continue;
                }
                if (!ClearAppDirPreservingLibSymlink(de)) {
                    last_errno = errno;
                    last_stage = "clear_de ";
                    continue;
                }
                if (!ClearAppDirPreservingLibSymlink(ext)) {
                    last_errno = errno;
                    last_stage = "clear_ext ";
                    continue;
                }
                cleared = true;
                break;
            }
            if (!cleared) {
                return fail_io(last_stage + target.pkg + " errno=" + std::to_string(last_errno));
            }
        }

        // Re-stop target packages immediately before tar extraction so persistent processes
        // (e.g. GmsCore) do not recreate readonly dirs/lockfiles mid-extract.
        for (const auto& target : app_targets) {
            (void)env.process_runner.run({env.am_bin, "force-stop", target.pkg}, 10000, true);
        }

        const std::string tmp_tar = cache_dir + "/.dlbk_restore.tar.gz";
        if (!AtomicWriteFile(tmp_tar, restored_appdata_tar, 0600)) {
            return fail_io("write_tmp_tar errno=" + std::to_string(errno));
        }
        const CommandResult tar_res = env.process_runner.run(
            {env.tar_bin, "-xzomf", tmp_tar,
             "--exclude=data/user/0/*/lib", "--exclude=data/user/0/*/lib/*",
             "--exclude=data/data/*/lib", "--exclude=data/data/*/lib/*",
             "-C", env.root_dir},
            120000, true);
        (void)::unlink(tmp_tar.c_str());
        if (!tar_res.ok) {
            return fail_io("tar_extract exit=" + std::to_string(tar_res.exit_code) +
                           " out=" + tar_res.stdout_data.substr(0, 240));
        }

        for (const auto& target : app_targets) {
            // Re-stop persistent packages (e.g. GmsCore) before chown/restorecon so respawning threads
            // do not race directory walks.
            (void)env.process_runner.run({env.am_bin, "force-stop", target.pkg}, 10000, true);

            const uid_t uid = target.uid;
            const gid_t cache_gid = static_cast<gid_t>(uid + kAidCacheOffset);
            const std::string ce = RootJoin(env.root_dir, "data/user/0/" + target.pkg);
            const std::string de = RootJoin(env.root_dir, "data/user_de/0/" + target.pkg);
            const std::string ext = RootJoin(env.root_dir, "data/media/0/Android/data/" + target.pkg);
            const std::string data_data_pkg = RootJoin(env.root_dir, "data/data/" + target.pkg);

            if (PathIsDirNoFollow(ce)) {
                std::string chown_detail;
                if (!ChownTreeNoFollow(ce, uid, uid, enforce_chown, true, &chown_detail)) {
                    return fail_io("chown_ce " + target.pkg + ": " + chown_detail);
                }
                if (::chmod(ce.c_str(), 0700) != 0) {
                    return fail_io("chmod_ce " + target.pkg + " errno=" + std::to_string(errno));
                }
                if (!EnsureCacheSubdir(ce + "/cache", uid, cache_gid, 02771, enforce_chown) ||
                    !EnsureCacheSubdir(ce + "/code_cache", uid, cache_gid, 02771, enforce_chown)) {
                    return fail_io("cache_ce " + target.pkg + " errno=" + std::to_string(errno));
                }
                const std::string& restorecon_ce_target =
                    PathExists(data_data_pkg) ? data_data_pkg : ce;
                CommandResult rc_ce =
                    env.process_runner.run({env.restorecon_bin, "-RDF", restorecon_ce_target}, 30000, true);
                if (!rc_ce.ok) {
                    (void)env.process_runner.run({env.am_bin, "force-stop", target.pkg}, 10000, true);
                    rc_ce = env.process_runner.run({env.restorecon_bin, "-RDF", restorecon_ce_target}, 30000, true);
                }
                if (!rc_ce.ok) {
                    return fail_io("restorecon_ce " + target.pkg + " exit=" + std::to_string(rc_ce.exit_code) +
                                   " out=" + rc_ce.stdout_data.substr(0, 240));
                }
            }

            if (PathIsDirNoFollow(de)) {
                std::string chown_detail;
                if (!ChownTreeNoFollow(de, uid, uid, enforce_chown, true, &chown_detail)) {
                    return fail_io("chown_de " + target.pkg + ": " + chown_detail);
                }
                if (::chmod(de.c_str(), 0700) != 0) {
                    return fail_io("chmod_de " + target.pkg + " errno=" + std::to_string(errno));
                }
                if (!EnsureCacheSubdir(de + "/cache", uid, cache_gid, 02771, enforce_chown) ||
                    !EnsureCacheSubdir(de + "/code_cache", uid, cache_gid, 02771, enforce_chown)) {
                    return fail_io("cache_de " + target.pkg + " errno=" + std::to_string(errno));
                }
                CommandResult rc_de =
                    env.process_runner.run({env.restorecon_bin, "-RDF", de}, 30000, true);
                if (!rc_de.ok) {
                    (void)env.process_runner.run({env.am_bin, "force-stop", target.pkg}, 10000, true);
                    rc_de = env.process_runner.run({env.restorecon_bin, "-RDF", de}, 30000, true);
                }
                if (!rc_de.ok) {
                    return fail_io("restorecon_de " + target.pkg + " exit=" + std::to_string(rc_de.exit_code) +
                                   " out=" + rc_de.stdout_data.substr(0, 240));
                }
            }

            if (PathIsDirNoFollow(ext)) {
                std::string chown_detail;
                if (!ChownTreeNoFollow(ext, uid, kAidExtDataRw, enforce_chown, true, &chown_detail) ||
                    !EnsureCacheSubdir(ext + "/cache", uid, kAidExtDataRw, 02770, enforce_chown)) {
                    return fail_io("ext " + target.pkg + ": " + chown_detail);
                }
            }
        }
    }

    if (out_sha256_hex) {
        Sha256 full_sha;
        full_sha.Update(archive.data(), archive_len);
        *out_sha256_hex = Sha256::Hex(full_sha.Final());
    }
    return true;
}

bool BackupStream::PackToFd(int out_fd, const BackupRequest& request) {
    (void)out_fd;
    (void)request;
    return false;
}

bool BackupStream::RestoreFromFd(int in_fd) {
    (void)in_fd;
    return false;
}

}  // namespace darklor
