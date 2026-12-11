#pragma once

// Locale-free integer conversion helpers. Bionic libc++ (static) has no full
// locale facets, so std::to_string/std::stoul/std::stoull throw through
// std::locale::use_facet and abort the daemon. Use these instead.

#include <cstdlib>
#include <string>
#include <string_view>

namespace darklor {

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

inline bool IsDigitAscii(char c) {
    return c >= '0' && c <= '9';
}

}  // namespace darklor
