#include "darklor/backup_stream.h"

#include "darklor/darklor_num.h"
#include "darklor/process_exec.h"
#include "darklor/profile_kv.h"
#include "darklor/sha256.h"

#include <array>
#include <cerrno>
#include <cstring>
#include <fcntl.h>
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

constexpr AllowedEntrySpec kAllowedFiles[] = {
    {"profile.kv", 0644, true},
    {"profile.json", 0600, false},
    {"pif.json", 0644, false},
    {"keybox.xml", 0644, false},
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

std::vector<std::string> ResolveBackupPackages(std::string_view packages_csv) {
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
        if (ReadSmallTextFile("/data/system/packages.list", &plist)) {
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

int LookupPackageUid(std::string_view target_pkg) {
    std::string plist;
    if (!ReadSmallTextFile("/data/system/packages.list", &plist)) return -1;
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
                                 std::string_view packages_csv) {
    if (!out_archive || !out_sha256_hex) return false;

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
    const std::vector<std::string> pkgs = ResolveBackupPackages(packages_csv);
    if (!pkgs.empty()) {
        std::vector<std::string> tar_args = {"/system/bin/tar", "-czf"};
        const std::string tmp_tar = cache_dir + "/.dlbk_appdata.tar.gz";
        (void)::unlink(tmp_tar.c_str());
        tar_args.push_back(tmp_tar);
        tar_args.push_back("-C");
        tar_args.push_back("/");

        std::string pkg_list_body;
        std::vector<std::string> rel_paths;
        for (const auto& pkg : pkgs) {
            bool added_pkg = false;
            const std::string p_ce = "data/user/0/" + pkg;
            const std::string p_de = "data/user_de/0/" + pkg;
            const std::string p_ext = "data/media/0/Android/data/" + pkg;
            if (PathExists("/" + p_ce)) { rel_paths.push_back(p_ce); added_pkg = true; }
            if (PathExists("/" + p_de)) { rel_paths.push_back(p_de); added_pkg = true; }
            if (PathExists("/" + p_ext)) { rel_paths.push_back(p_ext); added_pkg = true; }
            if (added_pkg) {
                pkg_list_body += pkg;
                pkg_list_body.push_back('\n');
            }
        }
        if (!rel_paths.empty()) {
            for (const auto& rp : rel_paths) tar_args.push_back(rp);
            const CommandResult tar_res = RunArgvWithTimeout(tar_args, 120000, false, 0);
            if (tar_res.ok) {
                std::string appdata_body;
                if (ReadBoundedFile(tmp_tar, &appdata_body) == ReadStatus::kOk && !appdata_body.empty()) {
                    items.push_back(PackedItem{"packages.txt", 0644U, std::move(pkg_list_body)});
                    items.push_back(PackedItem{"appdata.tar.gz", 0600U, std::move(appdata_body)});
                }
            }
            (void)::unlink(tmp_tar.c_str());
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
                                    std::string* out_error) {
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

    // All archive checks passed before any disk mutation; write atomically now.
    std::string restored_packages_txt;
    std::string restored_appdata_tar;
    for (const auto& f : files) {
        if (f.name == "packages.txt") {
            restored_packages_txt = f.body;
            continue;
        }
        if (f.name == "appdata.tar.gz") {
            restored_appdata_tar = f.body;
            continue;
        }
        if (!AtomicWriteFile(cache_dir + "/" + f.name, f.body, f.mode)) {
            if (out_error) *out_error = "ERR_IO";
            return false;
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
                if (out_error) *out_error = "ERR_IO";
                return false;
            }
        }
    }

    // Restore optional user app data tarball + fix UID/GID ownership and SELinux contexts
    if (!restored_appdata_tar.empty()) {
        const std::string tmp_tar = cache_dir + "/.dlbk_restore.tar.gz";
        if (AtomicWriteFile(tmp_tar, restored_appdata_tar, 0600)) {
            (void)RunArgvWithTimeout({"/system/bin/tar", "-xzf", tmp_tar, "-C", "/"}, 120000, false, 0);
            (void)::unlink(tmp_tar.c_str());

            size_t ppos = 0;
            while (ppos < restored_packages_txt.size()) {
                const size_t nl = restored_packages_txt.find('\n', ppos);
                const std::string_view raw_pkg = nl == std::string_view::npos
                    ? std::string_view(restored_packages_txt).substr(ppos)
                    : std::string_view(restored_packages_txt).substr(ppos, nl - ppos);
                const std::string pkg(raw_pkg);
                if (IsSafePackageName(pkg)) {
                    const int uid = LookupPackageUid(pkg);
                    if (uid >= 10000) {
                        const std::string owner = LongToString(uid) + ":" + LongToString(uid);
                        const std::string ce = "/data/user/0/" + pkg;
                        const std::string de = "/data/user_de/0/" + pkg;
                        if (PathExists(ce)) {
                            (void)RunArgvWithTimeout({"/system/bin/chown", "-R", owner, ce}, 15000, false, 0);
                            (void)RunArgvWithTimeout({"/system/bin/restorecon", "-R", ce}, 15000, false, 0);
                        }
                        if (PathExists(de)) {
                            (void)RunArgvWithTimeout({"/system/bin/chown", "-R", owner, de}, 15000, false, 0);
                            (void)RunArgvWithTimeout({"/system/bin/restorecon", "-R", de}, 15000, false, 0);
                        }
                    }
                }
                if (nl == std::string_view::npos) break;
                ppos = nl + 1;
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
