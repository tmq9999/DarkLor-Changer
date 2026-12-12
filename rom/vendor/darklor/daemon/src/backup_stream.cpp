#include "darklor/backup_stream.h"

namespace darklor {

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

// Fail-closed until rootless archive streaming is implemented without shell helpers.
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
