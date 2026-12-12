#pragma once

// Locale-free integer conversion helpers. Bionic libc++ (static) has no full
// locale facets, so std::to_string/std::stoul/std::stoull throw through
// std::locale::use_facet and abort the daemon. Use these instead.

#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <limits>
#include <string>
#include <string_view>

namespace darklor {

inline bool IsDigitAscii(char c) {
    return c >= '0' && c <= '9';
}

inline unsigned long ParseUlong(std::string_view sv, unsigned long fallback = 0) {
    if (sv.empty()) return fallback;
    char buf[32];
    const size_t n = sv.size() < sizeof(buf) - 1 ? sv.size() : sizeof(buf) - 1;
    for (size_t i = 0; i < n; i++) buf[i] = sv[i];
    buf[n] = '\0';
    char* end = nullptr;
    const unsigned long v = std::strtoul(buf, &end, 10);
    return end == buf ? fallback : v;
}

inline unsigned long long ParseUllong(std::string_view sv, unsigned long long fallback = 0) {
    if (sv.empty()) return fallback;
    char buf[32];
    const size_t n = sv.size() < sizeof(buf) - 1 ? sv.size() : sizeof(buf) - 1;
    for (size_t i = 0; i < n; i++) buf[i] = sv[i];
    buf[n] = '\0';
    char* end = nullptr;
    const unsigned long long v = std::strtoull(buf, &end, 10);
    return end == buf ? fallback : v;
}

inline bool ParseStrictLong(std::string_view sv, long long* out) {
    if (sv.empty() || sv.size() > 24 || out == nullptr) return false;
    size_t i = 0;
    bool neg = false;
    if (sv[i] == '-') {
        neg = true;
        ++i;
    } else if (sv[i] == '+') {
        ++i;
    }
    if (i >= sv.size()) return false;
    uint64_t acc = 0;
    const uint64_t limit = neg
        ? (static_cast<uint64_t>(std::numeric_limits<long long>::max()) + 1ULL)
        : static_cast<uint64_t>(std::numeric_limits<long long>::max());
    for (; i < sv.size(); ++i) {
        if (!IsDigitAscii(sv[i])) return false;
        const uint64_t d = static_cast<uint64_t>(sv[i] - '0');
        if (acc > (limit - d) / 10ULL) return false;
        acc = acc * 10ULL + d;
    }
    if (neg) {
        if (acc == static_cast<uint64_t>(std::numeric_limits<long long>::max()) + 1ULL) {
            *out = std::numeric_limits<long long>::min();
        } else {
            *out = -static_cast<long long>(acc);
        }
    } else {
        *out = static_cast<long long>(acc);
    }
    return true;
}

inline bool ParseStrictDouble(std::string_view sv, double* out) {
    if (sv.empty() || sv.size() > 32 || out == nullptr) return false;
    size_t i = 0;
    bool neg = false;
    if (sv[i] == '-') {
        neg = true;
        ++i;
    } else if (sv[i] == '+') {
        ++i;
    }
    if (i >= sv.size() || !IsDigitAscii(sv[i])) return false;
    double value = 0.0;
    while (i < sv.size() && IsDigitAscii(sv[i])) {
        value = value * 10.0 + static_cast<double>(sv[i] - '0');
        ++i;
    }
    if (i < sv.size()) {
        if (sv[i] != '.') return false;
        ++i;
        if (i >= sv.size() || !IsDigitAscii(sv[i])) return false;
        double scale = 0.1;
        while (i < sv.size() && IsDigitAscii(sv[i])) {
            value += static_cast<double>(sv[i] - '0') * scale;
            scale *= 0.1;
            ++i;
        }
        if (i != sv.size()) return false;
    }
    if (neg) value = -value;
    if (!std::isfinite(value)) return false;
    *out = value;
    return true;
}

inline std::string U64ToString(unsigned long long v) {
    char buf[24];
    const int len = std::snprintf(buf, sizeof(buf), "%llu", v);
    return std::string(buf, static_cast<size_t>(len));
}

inline std::string LongToString(long v) {
    char buf[24];
    const int len = std::snprintf(buf, sizeof(buf), "%ld", v);
    return std::string(buf, static_cast<size_t>(len));
}

// ctype replacements — std::tolower/isspace/isdigit from <cctype> instantiate
// the ctype<char> locale facet, which bionic static libc++ does not ship.
inline char LowerAscii(char c) {
    return (c >= 'A' && c <= 'Z') ? static_cast<char>(c + 32) : c;
}

inline bool IsSpaceAscii(char c) {
    return c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\f' || c == '\v';
}

}  // namespace darklor
