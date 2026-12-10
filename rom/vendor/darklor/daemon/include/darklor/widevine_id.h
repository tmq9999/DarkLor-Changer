#pragma once

#include <array>
#include <cstdint>
#include <string_view>

namespace darklor {

std::array<uint8_t, 32> DeriveWidevineUniqueId(std::string_view seed_hex, std::string_view package_name);

}  // namespace darklor
