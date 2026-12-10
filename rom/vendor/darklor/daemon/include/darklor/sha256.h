#pragma once

#include <array>
#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>

namespace darklor {

class Sha256 {
 public:
  Sha256();

  void Update(const uint8_t* data, size_t size);
  void Update(std::string_view data);
  std::array<uint8_t, 32> Final();

  static std::array<uint8_t, 32> Hash(std::string_view data);
  static std::string Hex(const uint8_t* data, size_t size);
  static std::string Hex(const std::array<uint8_t, 32>& digest);
  static std::string HashHex(std::string_view data);

 private:
  void TransformBlock();

  std::array<uint32_t, 8> state_{};
  std::array<uint8_t, 64> block_{};
  size_t block_len_ = 0;
  uint64_t total_len_ = 0;
};

}  // namespace darklor
