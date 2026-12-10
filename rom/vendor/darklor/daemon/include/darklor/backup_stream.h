#pragma once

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
};

}  // namespace darklor
