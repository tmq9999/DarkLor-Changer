#pragma once

#include <map>
#include <optional>
#include <string>
#include <string_view>
#include <sys/types.h>

namespace darklor {

inline constexpr size_t kProfileKvMaxSize = 65536;

std::string SerializeProfileKv(const std::map<std::string, std::string>& kv);
std::optional<std::map<std::string, std::string>> ParseAndVerifyProfileKv(std::string_view raw);
bool AtomicWriteFile(const std::string& path, std::string_view data, mode_t mode);

}  // namespace darklor
