#pragma once

#include <cstddef>
#include <cstdint>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace darklor {

struct BackupRequest {
    std::vector<std::string> packages;
    bool include_gms = true;
    bool include_keystore2 = true;
    bool include_profile = true;
    bool include_sdcard = false;
};

class BackupStream {
 public:
    static bool ValidateManifest(std::string_view manifest_json);
    static bool PackToFd(int out_fd, const BackupRequest& request);
    static bool RestoreFromFd(int in_fd);

    static bool PackDirectory(const std::string& cache_dir,
                              std::vector<uint8_t>* out_archive,
                              std::string* out_sha256_hex,
                              size_t* out_file_count,
                              std::string* out_error,
                              std::string_view packages_csv = {});

    static bool RestoreDirectory(const std::string& cache_dir,
                                 std::span<const uint8_t> archive,
                                 std::string* out_sha256_hex,
                                 std::string* out_error);
};

}  // namespace darklor
