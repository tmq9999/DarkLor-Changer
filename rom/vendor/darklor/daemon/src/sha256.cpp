#include "darklor/sha256.h"

#include <cstring>

namespace darklor {
namespace {

constexpr uint32_t kRoundConstants[64] = {
    0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
    0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
    0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
    0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
    0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
    0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
    0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
    0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
};

inline uint32_t Rotr(uint32_t value, uint32_t bits) {
    return (value >> bits) | (value << (32U - bits));
}

inline uint32_t LoadBe32(const uint8_t* p) {
    return (static_cast<uint32_t>(p[0]) << 24U) | (static_cast<uint32_t>(p[1]) << 16U) |
           (static_cast<uint32_t>(p[2]) << 8U) | static_cast<uint32_t>(p[3]);
}

}  // namespace

Sha256::Sha256()
    : state_{0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a,
             0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19} {}

void Sha256::Update(const uint8_t* data, size_t size) {
    total_len_ += size;
    while (size > 0) {
        const size_t take = std::min(size, block_.size() - block_len_);
        std::memcpy(block_.data() + block_len_, data, take);
        block_len_ += take;
        data += take;
        size -= take;
        if (block_len_ == block_.size()) {
            TransformBlock();
            block_len_ = 0;
        }
    }
}

void Sha256::Update(std::string_view data) {
    Update(reinterpret_cast<const uint8_t*>(data.data()), data.size());
}

std::array<uint8_t, 32> Sha256::Final() {
    const uint64_t bit_len = total_len_ * 8U;
    block_[block_len_++] = 0x80;
    if (block_len_ > 56) {
        std::memset(block_.data() + block_len_, 0, block_.size() - block_len_);
        TransformBlock();
        block_len_ = 0;
    }
    std::memset(block_.data() + block_len_, 0, 56 - block_len_);
    for (int i = 0; i < 8; ++i) {
        block_[56 + i] = static_cast<uint8_t>((bit_len >> (56 - i * 8)) & 0xffU);
    }
    TransformBlock();

    std::array<uint8_t, 32> digest{};
    for (size_t i = 0; i < state_.size(); ++i) {
        digest[i * 4 + 0] = static_cast<uint8_t>((state_[i] >> 24U) & 0xffU);
        digest[i * 4 + 1] = static_cast<uint8_t>((state_[i] >> 16U) & 0xffU);
        digest[i * 4 + 2] = static_cast<uint8_t>((state_[i] >> 8U) & 0xffU);
        digest[i * 4 + 3] = static_cast<uint8_t>(state_[i] & 0xffU);
    }
    return digest;
}

void Sha256::TransformBlock() {
    uint32_t w[64];
    for (size_t i = 0; i < 16; ++i) {
        w[i] = LoadBe32(block_.data() + i * 4);
    }
    for (size_t i = 16; i < 64; ++i) {
        const uint32_t s0 = Rotr(w[i - 15], 7) ^ Rotr(w[i - 15], 18) ^ (w[i - 15] >> 3U);
        const uint32_t s1 = Rotr(w[i - 2], 17) ^ Rotr(w[i - 2], 19) ^ (w[i - 2] >> 10U);
        w[i] = w[i - 16] + s0 + w[i - 7] + s1;
    }

    uint32_t a = state_[0];
    uint32_t b = state_[1];
    uint32_t c = state_[2];
    uint32_t d = state_[3];
    uint32_t e = state_[4];
    uint32_t f = state_[5];
    uint32_t g = state_[6];
    uint32_t h = state_[7];

    for (size_t i = 0; i < 64; ++i) {
        const uint32_t s1 = Rotr(e, 6) ^ Rotr(e, 11) ^ Rotr(e, 25);
        const uint32_t ch = (e & f) ^ ((~e) & g);
        const uint32_t temp1 = h + s1 + ch + kRoundConstants[i] + w[i];
        const uint32_t s0 = Rotr(a, 2) ^ Rotr(a, 13) ^ Rotr(a, 22);
        const uint32_t maj = (a & b) ^ (a & c) ^ (b & c);
        const uint32_t temp2 = s0 + maj;
        h = g;
        g = f;
        f = e;
        e = d + temp1;
        d = c;
        c = b;
        b = a;
        a = temp1 + temp2;
    }

    state_[0] += a;
    state_[1] += b;
    state_[2] += c;
    state_[3] += d;
    state_[4] += e;
    state_[5] += f;
    state_[6] += g;
    state_[7] += h;
}

std::array<uint8_t, 32> Sha256::Hash(std::string_view data) {
    Sha256 sha;
    sha.Update(data);
    return sha.Final();
}

std::string Sha256::Hex(const uint8_t* data, size_t size) {
    static constexpr char kHex[] = "0123456789abcdef";
    std::string out;
    out.reserve(size * 2);
    for (size_t i = 0; i < size; ++i) {
        out.push_back(kHex[data[i] >> 4U]);
        out.push_back(kHex[data[i] & 0x0fU]);
    }
    return out;
}

std::string Sha256::Hex(const std::array<uint8_t, 32>& digest) {
    return Hex(digest.data(), digest.size());
}

std::string Sha256::HashHex(std::string_view data) {
    return Hex(Hash(data));
}

}  // namespace darklor
