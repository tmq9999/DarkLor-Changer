#pragma once

#include <cstdint>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace darklor {

inline constexpr uint16_t kControlTcpPort = 41935;
inline constexpr uint16_t kDiscoveryUdpPort = 41936;
inline constexpr uint16_t kDhcpServerPort = 67;
inline constexpr uint16_t kDhcpClientPort = 68;

struct UsbNetSubnet {
    uint32_t phone_ip_host = 0;     // Host byte order: 10.99.x.(4k+1)
    uint32_t host_ip_host = 0;      // Host byte order: 10.99.x.(4k+2)
    uint32_t netmask_host = 0;      // Host byte order: 255.255.255.252
    uint32_t broadcast_host = 0;    // Host byte order: 10.99.x.(4k+3)
    std::string phone_ip;
    std::string host_ip;
    std::string netmask;
    std::string broadcast;
    std::string cidr_network;       // e.g. "10.99.12.4/30"
};

struct DiscoveryDeviceInfo {
    std::string hw_serial;
    uint16_t tcp_port = kControlTcpPort;
    std::string usb_ip;
    std::string usb_iface;
    std::string lan_ip;
    std::string model;
    std::string brand;
    std::string usb_mode;
    std::string usb_config;
    bool profile_loaded = false;
    bool keybox_present = false;
    bool pif_present = false;
    bool proxy_active = false;
    bool adbd_running = false;
};

// Derives a deterministic /30 point-to-point subnet in 10.99.0.0/16 from seed.
UsbNetSubnet DeriveUsbNetSubnet(std::string_view seed);

// Returns a per-boot randomized /30 point-to-point subnet in 10.99.0.0/16 (never derived
// from immutable hardware serialro.boot.serialno). Stable across calls within the same boot.
UsbNetSubnet GetBootUsbNetSubnet();

// Identifies the local UID owning the client side of an accepted loopback/local TCP socket
// via SO_PEERCRED (when supported) or /proc/net/tcp{,6} socket table lookup.
std::optional<uint32_t> LookupLocalTcpPeerUid(int client_fd);

// Returns true if a local peer UID belongs to an unprivileged/app sandbox or webview_zygote.
bool IsRejectedLocalAppPeerUid(uint32_t uid);

// Formats a host-byte-order IPv4 address as dotted quad.
std::string FormatIpv4Host(uint32_t ip_host);

// Builds an RFC 2131 gateway-less DHCP reply (OFFER for DISCOVER, ACK for REQUEST).
// Deliberately omits Option 3 (Router) and Option 6 (DNS) so Windows never alters PC routing.
std::optional<std::vector<uint8_t>> BuildGatewaylessDhcpReply(
    std::span<const uint8_t> request,
    const UsbNetSubnet& subnet,
    uint8_t* out_reply_type = nullptr);

// Validates an HMAC-signed UDP discovery probe ("DARKLOR_PROBE|<nonce>|<hmac>") and returns
// an HMAC-signed JSON discovery reply, or std::nullopt on any unauthenticated/malformed input.
std::optional<std::string> BuildDiscoveryReply(
    std::string_view probe,
    std::string_view secret_hex,
    const DiscoveryDeviceInfo& info);

// Reads the immutable hardware bootloader serial (ro.boot.serialno on Android, fallback on host).
std::string ReadHardwareSerial();

// Returns the active USB network gadget interface ("rndis0", "ncm0", or "usb0") if present.
std::string DetectActiveUsbNetInterface();

// Returns the active LAN/Wi-Fi IPv4 address (excluding loopback and 10.99.x.x USB-Net).
std::string DetectLanIpv4();

// Reads persisted USB mode from <cache_dir>/usb_mode ("rndis", "ncm", "rndis_adb", "adb").
// Defaults to "rndis" (Zero-ADB USB-Net primary) when absent.
std::string ReadPersistedUsbMode(const std::string& cache_dir);

// Persists USB mode to <cache_dir>/usb_mode after validating.
bool IsValidUsbMode(std::string_view mode);
std::string NormalizeUsbMode(std::string_view raw_mode);

// Brings up the USB gadget network interface with its deterministic /30 IPv4 address.
bool ConfigureUsbNetInterface(const std::string& iface, const UsbNetSubnet& subnet);

// Runs the background USB-Net monitor + gateway-less DHCP responder loop (never returns).
void RunUsbNetMonitorLoop(std::string hw_serial, std::string cache_dir);

}  // namespace darklor
