#include "darklor/backup_stream.h"

#include "darklor/profile_kv.h"

#include <cstdio>
#include <cstdlib>
#include <filesystem>
#include <array>
#include <memory>
#include <string>
#include <fcntl.h>
#include <sys/stat.h>
#include <unistd.h>

namespace darklor {
namespace {

bool WriteAll(int fd, const uint8_t* data, size_t size) {
    size_t done = 0;
    while (done < size) {
        const ssize_t n = ::write(fd, data + done, size - done);
        if (n <= 0) return false;
        done += static_cast<size_t>(n);
    }
    return true;
}

bool CopyStream(FILE* in, int out_fd) {
    std::array<uint8_t, 64 * 1024> buffer{};
    while (true) {
        const size_t n = std::fread(buffer.data(), 1, buffer.size(), in);
        if (n > 0 && !WriteAll(out_fd, buffer.data(), n)) return false;
        if (n < buffer.size()) return std::feof(in) != 0;
    }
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

bool BackupStream::PackToFd(int out_fd, const BackupRequest& request) {
    std::string command = "tar --zstd --xattrs --selinux --numeric-owner -cf - -C / cache/darklor/profile.json";
    if (request.include_keystore2) {
        command += " data/misc/keystore";
    }
    if (request.include_gms) {
        command += " data/data/com.google.android.gms data/data/com.google.android.gsf data/data/com.android.vending";
    }
    for (const auto& package : request.packages) {
        command += " data/data/" + package;
    }
    if (request.include_sdcard) {
        command += " sdcard";
    }
    std::unique_ptr<FILE, int (*)(FILE*)> pipe(::popen(command.c_str(), "r"), &::pclose);
    return pipe && CopyStream(pipe.get(), out_fd);
}

bool BackupStream::RestoreFromFd(int in_fd) {
    const std::string tmp = "/cache/darklor/restore.tar.zst";
    const int out = ::open(tmp.c_str(), O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC, 0600);
    if (out < 0) return false;
    std::array<uint8_t, 64 * 1024> buffer{};
    bool ok = true;
    while (true) {
        const ssize_t n = ::read(in_fd, buffer.data(), buffer.size());
        if (n < 0) {
            ok = false;
            break;
        }
        if (n == 0) break;
        if (!WriteAll(out, buffer.data(), static_cast<size_t>(n))) {
            ok = false;
            break;
        }
    }
    ::close(out);
    if (!ok) {
        ::unlink(tmp.c_str());
        return false;
    }

    const std::string manifest_cmd = "tar --zstd -xOf " + tmp + " MANIFEST.json 2>/dev/null";
    std::unique_ptr<FILE, int (*)(FILE*)> manifest(::popen(manifest_cmd.c_str(), "r"), &::pclose);
    std::string manifest_json;
    if (manifest) {
        char chunk[4096];
        while (const size_t n = std::fread(chunk, 1, sizeof(chunk), manifest.get())) {
            manifest_json.append(chunk, n);
        }
    }
    if (!ValidateManifest(manifest_json)) {
        ::unlink(tmp.c_str());
        return false;
    }
    const int rc = std::system(("tar --zstd -xf " + tmp + " -C / && restorecon -RF /data /cache/darklor").c_str());
    ::unlink(tmp.c_str());
    return rc == 0;
}

}  // namespace darklor
