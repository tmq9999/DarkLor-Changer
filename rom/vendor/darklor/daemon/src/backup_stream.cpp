#include "darklor/backup_stream.h"

#include "darklor/darklor_num.h"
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
constexpr size_t kMaxArchiveBytes = 16 * 1024 * 1024;
constexpr size_t kMaxSingleEntryBytes = 4 * 1024 * 1024;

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
};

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
                                 std::string* out_error) {
    if (!out_archive || !out_sha256_hex) return false;

    struct PackedItem {
        std::string name;
        uint32_t mode;
        std::string body;
    };
    std::vector<PackedItem> items;

    for (const auto& spec : kAllowedFiles) {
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
    for (const auto& f : files) {
        if (!AtomicWriteFile(cache_dir + "/" + f.name, f.body, f.mode)) {
            if (out_error) *out_error = "ERR_IO";
            return false;
        }
    }
    for (const auto& spec : kAllowedFiles) {
        if (spec.required) continue;
        if (seen_names.find(spec.name) == seen_names.end()) {
            const std::string path = cache_dir + "/" + spec.name;
            if (::unlink(path.c_str()) != 0 && errno != ENOENT) {
                if (out_error) *out_error = "ERR_IO";
                return false;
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
