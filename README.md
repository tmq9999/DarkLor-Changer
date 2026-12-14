# DarkLor-Changer

> **Phiên bản phát hành hiện tại: `v0.9.0-beta.1` (First Public Beta — 2026-12-14)**  
> **Rootless ROM-Native Android Identity Changer, Kernel Transparent Proxy & Zero-ADB Fleet Controller** dành cho **Samsung Galaxy S9+ (`SM-G965N` / `star2lte`, Exynos 9810)**.

DarkLor-Changer xây dựng lại toàn bộ kiến trúc changer từ mã nguồn **LineageOS 20.0 (Android 13) + Kernel Exynos 9810 4.9.118** kết hợp bộ điều khiển **Windows .NET 10** theo cơ chế **Pure Zero-ADB (`USB-Direct RNDIS` + `LAN` fallback)**. Không cần Magisk, không cần Zygisk, không cần TWRP reboot loop, không remount `/system` — toàn bộ 5 tầng spoofing đọc cùng một hồ sơ `ProfileV1` đồng nhất, vượt kiểm định toàn vẹn phần cứng **`3/3 MEETS_STRONG_INTEGRITY`**.

---

## Mục lục

1. [Tổng quan tính năng](#tổng-quan-tính-năng)
2. [Kiến trúc hệ thống & Sơ đồ (Diagrams)](#kiến-trúc-hệ-thống--sơ-đồ-diagrams)
3. [Tech Stack](#tech-stack)
4. [Cấu trúc thư mục](#cấu-trúc-thư-mục)
5. [Hướng dẫn triển khai (Deployment)](#hướng-dẫn-triển-khai-deployment)
6. [Hướng dẫn sử dụng (User Guide)](#hướng-dẫn-sử-dụng-user-guide)
7. [Local HTTP Automation API](#local-http-automation-api)
8. [Mô hình bảo mật & Kiểm chứng thực tế](#mô-hình-bảo-mật--kiểm-chứng-thực-tế)

---

## Tổng quan tính năng

- **Đổi danh tính 5 lớp đồng nhất (Rootless ROM-Native)**:
  - **Layer 1 — Kernel 4.9.118 (`/dev/darklor_ctl`)**: giả lập `/proc/cmdline`, `/proc/cpuinfo` (8/8 core MIDR/Hardware/SoC), `/proc/meminfo`, `do_sysinfo()`, `/proc/version`, `uname`, `soc0`, `boot_id`, `wlan0` MAC, pin sysfs (ẩn sạc USB, trạng thái `Discharging`).
  - **Layer 2 — Early Init & Bionic**: nạp overlay `ro.*` toàn bộ 7 phân vùng từ `/cache/darklor/profile.kv` ở `first_stage_mount`, ẩn `ro.lineage.*` / `init.svc.darklor*` / `init.svc.adb_root` khỏi `uid >= 10000`, đồng bộ `ro.boot.vbmeta.digest` và 8 cờ Verified Boot (`green` / `locked` / `enforcing`).
  - **Layer 3 — Native HAL, GPU, Widevine & KeyMint 3.0 RKP**: preload EGL/GLES & Vulkan (`vkGetPhysicalDeviceProperties*`) từ Zygote, xoay `Widevine DEVICE_UNIQUE_ID` theo HMAC, ký chuỗi chứng chỉ X.509 **RKP KeyMint 3.0 (5-cert)** bằng BoringSSL ngay trong `keystore2`/`km_compat` (giữ khóa gốc TEE, đạt **`3/3 MEETS_STRONG_INTEGRITY`**).
  - **Layer 4 — AOSP Framework & APEX**: `DarkLorProfileCache` preload trong Zygote (0 file I/O từ `untrusted_app`), giả lập `Build.*`, `os.version`, `com.google.android.gsf`, 27 tính năng `PIXEL_2017..2026_MIDYEAR_EXPERIENCE` khi dùng profile Google Pixel, Telephony/SIM (`IMEI`, `IMSI`, `ICCID`, `CarrierId`, `SubscriptionManager` hiển thị đầy đủ **SIM status & Phone number** trong `Settings -> About phone` ngay cả khi không cắm SIM vật lý), Location/GNSS, Wi-Fi/BT APEX, Sensor/MediaCodec, SSAID per-package HMAC, ẩn gói Lineage/Audit & ẩn Developer Options.
  - **Layer 5 — Stealth Self-Audit (`DarkLorAudit`)**: ứng dụng `untrusted_app` tự đọc lại cả 10 bề mặt hệ thống và đối chiếu chống rò rỉ (`0` leak Exynos/Samsung/Lineage/DarkLor).
- **Pure Zero-ADB Dual-Transport (`USB-Direct` + `LAN` Fallback)**:
  - Tắt hoàn toàn `adbd` (`adbd_running=false`, `usb_mode=rndis`), điều khiển trực tiếp `darklord` qua TCP `:41935` xác thực HMAC-SHA256 challenge/response (tự khám phá qua UDP broadcast `:41936`).
- **Kernel Transparent Proxy hỗ trợ Multi-Segment TLS 1.3 SNI & HTTP Host**:
  - Chạy qua AOSP `/system/bin/ip{,6}tables-wrapper-1.0` (`u:r:netutils_wrapper:s0`) + `hev-socks5-tproxy`: chặn rò IPv6/QUIC, hỗ trợ fail-closed, tự tách SNI (kể cả `ClientHello` hậu lượng tử `X25519MLKEM768` phân mảnh nhiều TCP segment) để gửi `SOCKS5 ATYP=0x03 (DOMAINNAME)` / `HTTP CONNECT <domain>:443` — hoạt động trực tiếp với các proxy residential chặn kết nối IP trần mà **không cần VPN (`tun0` = 0)** hay bridge trung gian.
- **Zero-ADB Scrcpy nhúng (FFmpeg H.264 @ 60fps)**:
  - Điều khiển chuột, cuộn, **gõ phím PC trực tiếp (Unicode + phím điều hướng + `Ctrl+A/C/V/X/Z`)**, đồng bộ clipboard 2 chiều và **tự động giữ cửa sổ chờ điện thoại lên nguồn kết nối lại** sau mỗi lần Change/Reboot.
- **Danh mục 4,122 thiết bị & 60 hồ sơ Audited (Official OTA / Pixel-Props Dec 2026)**:
  - Đã chuẩn hóa sẵn toàn bộ dòng Pixel 6–11 (`cubs`, `grizzly`, `kodiak`, `yogi` Tensor G6 `spacecraft` kernel `6.18`, `PowerVR DXT-48-1536`, `M90`), bộ lọc tìm nhanh hỗ trợ gõ Telex tiếng Việt, và **DarkLor.ProfileServer** đồng bộ Catalog/PIF/Keybox tự động từ server quản trị.
- **Giao diện Desktop gọn nhẹ, responsive, song ngữ `VI ↔ EN` toàn diện**:
  - 3 tab tinh gọn (`Đổi danh tính`, `Sao lưu & Khôi phục`, `Cài đặt & API`), bảng Fleet luôn hiển thị phía trên, thanh trạng thái Change cập nhật sống theo từng pha thực tế, nút `Change + Factory` riêng biệt, mọi tiện ích phụ gom gọn trong menu chuột phải.

---

## Kiến trúc hệ thống & Sơ đồ (Diagrams)

### 1. Kiến trúc tổng thể & Dual-Transport Zero-ADB

```mermaid
flowchart LR
    subgraph Host["Windows Host (.NET 10)"]
        UI["DarkLorChanger.exe<br/>(WinForms UI + Fleet Grid)"]
        API["DarkLor.Api<br/>(HTTP :8889 MiChanger Compat)"]
        SCR["DarkLor.Scrcpy<br/>(FFmpeg H.264 + Key/Touch)"]
        CORE["DarkLor.Core<br/>(ProfileV1, RPC HMAC, GeoIP)"]
        PSRV["DarkLor.ProfileServer<br/>(Catalog + PIF + Keybox Admin)"]
        UI --> CORE
        API --> CORE
        UI --> SCR
        CORE -. "Auto Sync (HTTPS/Bearer)" .-> PSRV
    end

    subgraph Transport["Zero-ADB Transport (adbd OFF)"]
        USB["USB-Direct RNDIS<br/>10.99.51.161:41935"]
        LAN["Wi-Fi LAN Fallback<br/>192.168.x.x:41935"]
        UDP["Discovery UDP :41936"]
    end

    subgraph Phone["SM-G965N (Rootless LineageOS 20.0)"]
        DAEMON["darklord (C++20 Root Daemon)"]
        TPROXY["hev-socks5-tproxy<br/>(TLS 1.3 SNI -> SOCKS5/HTTP)"]
        CACHE["/cache/darklor/<br/>profile.kv · pif.json · keybox.xml"]
        CTL["/dev/darklor_ctl<br/>(Kernel 4.9.118 ioctl)"]
        KS2["keystore2 / km_compat<br/>(RKP KeyMint 3.0 Signer)"]
        FW["Zygote + Frameworks + Bionic<br/>(Per-UID Spoof & Pixel Features)"]
        DAEMON --> CACHE
        DAEMON --> CTL
        DAEMON --> TPROXY
        CACHE --> KS2
        CACHE --> FW
    end

    CORE --> USB
    CORE --> LAN
    CORE --> UDP
    SCR --> USB
    USB --> DAEMON
    LAN --> DAEMON
```

### 2. Kiến trúc 5 lớp Spoofing đồng nhất từ một hồ sơ `profile.kv`

```mermaid
flowchart TB
    P["/cache/darklor/profile.kv + pif.json + keybox.xml<br/>(SHA-256 Verified, 0 untrusted_app disk reads)"]

    subgraph L1["Layer 1 — Linux Kernel 4.9.118"]
        K1["/proc/cmdline · /proc/cpuinfo · /proc/meminfo · /proc/version<br/>uname · do_sysinfo · soc0 · boot_id · wlan0 MAC · Battery sysfs"]
    end

    subgraph L2["Layer 2 — Early Init & Bionic libc"]
        B1["7-partition ro.* overlay · Verified Boot props (green/locked)<br/>Per-UID SDK policy · Hide ro.lineage.* & darklor props"]
    end

    subgraph L3["Layer 3 — Native Graphics, DRM & KeyMint 3.0"]
        N1["Zygote EGL/GLES & Vulkan preload · Widevine HMAC ID<br/>Keystore2 RKP 5-cert X.509 signer (vbmeta == RootOfTrust)"]
    end

    subgraph L4["Layer 4 — AOSP Framework & APEX"]
        F1["DarkLorProfileCache · Build.* · os.version · GSF spoof<br/>SubscriptionManager/Telephony SIM · Pixel 2017-2026 Features<br/>Location/GNSS · Wi-Fi/BT APEX · Sensors · SSAID · Hide Dev Options"]
    end

    subgraph L5["Layer 5 — Unprivileged Self-Audit"]
        A1["com.darklor.audit (10-Surface Adversarial Leak Gate)"]
    end

    P --> L1
    P --> L2
    P --> L3
    P --> L4
    L1 --> L5
    L2 --> L5
    L3 --> L5
    L4 --> L5
```

### 3. Luồng Đổi Danh Tính (Change & Verify) + Scrcpy Auto-Reconnect

```mermaid
sequenceDiagram
    actor User
    participant Host as DarkLorChanger.exe
    participant Scrcpy as RemoteScreenForm
    participant Daemon as darklord (:41935)
    participant Kernel as Kernel & Zygote

    User->>Host: Bấm Change Device / Change + Wipe / Change + Factory
    Host->>Host: Tạo ProfileV1 đồng bộ (TAC IMEI, Carrier, GeoIP)
    Host->>Daemon: AUTH_CHALLENGE / AUTH_VERIFY (HMAC-SHA256)
    Host->>Daemon: Auto Integrity (SET_KEYBOX + SET_PIF từ Server)
    Host->>Daemon: APPLY_AND_REBOOT (profile.kv, wipe_spec, proxy)
    Daemon->>Daemon: Ghi /cache/darklor/* atomic + Wipe theo mode
    Daemon->>Kernel: sys.powerctl = reboot
    Note over Scrcpy: Stream H.264 ngắt do reboot -> giữ cửa sổ mở,<br/>hiện "Thiết bị đang khởi động lại (Xs)..."
    Kernel->>Daemon: Boot -> first_stage_mount -> EARLY_INIT ioctl
    loop Poll kết nối lại mỗi 1-2s
        Host->>Daemon: Thử kết nối lại USB-Direct / LAN
    end
    Daemon-->>Host: Online -> STATUS (profile_loaded=true) + EARLY_INIT (pushed=true)
    Host->>Host: Đối chiếu danh tính -> Trạng thái "Sẵn sàng"
    Scrcpy->>Daemon: Auto-Reconnect START_SCREEN_STREAM
    Daemon-->>Scrcpy: Khôi phục khung hình H.264 60fps
```

### 4. Luồng Kernel Transparent Proxy + Multi-Segment TLS 1.3 SNI

```mermaid
flowchart LR
    APP["App (Chrome / Cronet / GMS / Google One)"]
    IPT["ip{,6}tables-wrapper-1.0<br/>oem_darklor_nat / udp / v6<br/>(Chặn IPv6 & QUIC UDP 443)"]
    HEV["hev-socks5-tproxy (:12345)<br/>Gom đủ TLS ClientHello (tối đa 8KB)<br/>ParseTlsSni / ParseHttpHost"]
    UP["Upstream SOCKS5 / HTTP Proxy<br/>ATYP=0x03 DOMAINNAME / CONNECT host:443"]
    NET["Target HTTPS Server<br/>(US Residential Exit IP · Zero VPN Flag)"]

    APP -- "TCP 80/443 & DNS 53" --> IPT
    IPT -- "NAT REDIRECT" --> HEV
    HEV -- "Domain-based Tunnel" --> UP
    UP --> NET
```

---

## Tech Stack

| Thành phần | Công nghệ & Phiên bản | Vai trò |
|---|---|---|
| **Base ROM** | LineageOS 20.0 (AOSP Android 13, API 33), BiTGApps v5.1 | ROM nguồn ký `release-keys`, SELinux Enforcing, `ro.debuggable=0` |
| **Kernel** | Linux 4.9.118 (`samsung/exynos9810`, `star2lte`) | Driver `/dev/darklor_ctl`, procfs/sysfs/net/sysinfo hooks, `CONFIG_NET_CLS_BPF` |
| **Native Daemon** | C++20 (`darklord`, `hev-socks5-tproxy`), CMake + CTest `-Werror` | Điều khiển Zero-ADB TCP `:41935`, HMAC-SHA256, Wipe engine, TPROXY SNI, `DLBKV1` backup |
| **Attestation** | Rust + C++ (`keystore2` / `km_compat`), BoringSSL | Ký chứng chỉ X.509 RKP KeyMint 3.0 & đồng bộ `RootOfTrust.verifiedBootHash` |
| **Windows Host** | .NET 10 (`net10.0-windows`), C# WinForms, xUnit | Fleet Controller (`DarkLor.UI`), `DarkLor.Core`, `DarkLor.Api`, `DarkLor.Scrcpy` |
| **Remote Display** | Scrcpy server + FFmpeg `libavcodec` (`FFmpeg.AutoGen`) | Giải mã H.264 60fps không cần ADB, nhập phím/chuột/clipboard, auto-reconnect |
| **Profile Server** | ASP.NET Core Minimal API (.NET 10) + Python 3 extractors | Cấp phát Catalog OTA thật, Pixel Beta PIF, Keybox CRL-checked qua Bearer auth |
| **Testing & Gate** | xUnit (`131/131`), pytest (`58/58`), CTest (`6/6`), `live_adversarial_gate.py` | Kiểm thử tự động 3 tầng + cổng kiểm định 10 bề mặt trên phần cứng `SM-G965N` |

---

## Cấu trúc thư mục

```text
DarkLor-Changer/
├── rom/                                 # Mã nguồn phía điện thoại (LineageOS 20.0)
│   ├── patches/                         # 22 patch sạch áp lên 13 repo AOSP/LineageOS
│   │   ├── kernel_samsung_exynos9810/   # /dev/darklor_ctl + procfs/sysfs/do_sysinfo hooks
│   │   ├── bionic/                      # Per-UID prop hiding, SDK policy, verified boot
│   │   ├── system_core/                 # Early-init 7-partition overlay & fstab fallback
│   │   ├── system_security_keystore2/   # RKP KeyMint 3.0 X.509 attestation signer
│   │   ├── frameworks_base/             # DarkLorProfileCache, GSF, Pixel features, SIM, Settings
│   │   ├── frameworks_native/           # Zygote EGL/GLES & Vulkan preload spoof
│   │   ├── frameworks_av/               # Widevine HMAC ID & MediaCodec vendor alias
│   │   ├── packages_modules_{Wifi,Bluetooth}/
│   │   └── device_samsung_*/            # USB configfs, first_stage_mount /cache, vendor hook
│   ├── vendor/darklor/
│   │   ├── daemon/                      # darklord (C++20 + CTest suite)
│   │   ├── tproxy/                      # hev-socks5-tproxy (multi-segment TLS SNI + HTTP Host)
│   │   ├── sepolicy/                    # SELinux policy (darklord + netutils_wrapper)
│   │   ├── init/                        # init.darklor.rc, fail-closed & boot screen scripts
│   │   └── audit-app/                   # DarkLorAudit (untrusted_app 10-surface collector)
│   ├── scripts/                         # vps_bootstrap.sh, apply_patches.sh, build_vps.sh
│   └── tests/                           # 58 pytest contract tests + live_adversarial_gate.py
├── host/                                # Ứng dụng Windows .NET 10
│   ├── DarkLor.Core/                    # Models, Generator, Validator, RPC Client, Backup, GeoIP
│   ├── DarkLor.Api/                     # Local HTTP API (:8889) tương thích MiChanger + DarkLor
│   ├── DarkLor.Scrcpy/                  # Zero-ADB Scrcpy H.264 decoder & control protocol
│   ├── DarkLor.UI/                      # WinForms Fleet Controller (3 tab, VI/EN, responsive)
│   ├── DarkLor.ProfileServer/           # Admin server quản lý Catalog/PIF/Keybox
│   ├── DarkLor.Tests/                   # 131 unit & wire-harness tests (xUnit)
│   └── DarkLor.DeviceTests/             # Live hardware integration tests (tách khỏi sln mặc định)
├── shared/
│   ├── catalogs/                        # 4,122 thiết bị + 60 hồ sơ Audited OTA/Pixel-Props
│   ├── pif/                             # Pixel Beta PIF mặc định
│   └── schema/                          # profile-v1.schema.json & rpc-v1.md
├── tools/profile-builder/               # Bộ extractor OTA / Pixel-Props / ADB harvester
├── CHANGELOG.md                         # Lịch sử phiên bản (v0.9.0-beta.1)
└── STATE.md                             # Nhật ký mốc kỹ thuật & xác minh phần cứng
```

---

## Hướng dẫn triển khai (Deployment)

### Bước 1: Build ROM ký `release-keys` trên Ubuntu VPS

Yêu cầu tối thiểu: Ubuntu 22.04+, 32 cores / 64–128 GB RAM / 1 TB SSD.

```bash
# 1. Cài công cụ và đồng bộ mã nguồn LineageOS 20.0
rom/scripts/vps_bootstrap.sh

# 2. Khai báo biến bí mật (không commit vào git)
export DARKLOR_AUTH_SECRET="<64_hex_chars>"        # Trùng khớp với cấu hình trên Windows Host
export DARKLOR_HOST_ADB_PUBKEY="$HOME/.android/adbkey.pub"
export SIGNING_KEYS_DIR="$HOME/lineage-keys"       # Tạo bằng development/tools/make_key

# 3. Áp 22 patch ROM + stage BiTGApps và build bản ký hoàn chỉnh
rom/scripts/apply_patches.sh
rom/scripts/stage_gapps.sh /path/to/BiTGApps.zip
rom/scripts/build_vps.sh --target all
```

Đầu ra tại `$ANDROID_BUILD_TOP/out/darklor/`:
- `AP_DarkLor.tar` (gồm `boot.img`, `recovery.img`, `system.img`, `vendor.img` đã ký private `release-keys`)
- `darklor-20.0-star2lte-signed.zip`, `darklor-ota.zip` và `SHA256SUMS.txt`.

### Bước 2: Flash lên `SM-G965N` qua Odin3 (Windows)

1. Mở khóa OEM Bootloader trên `SM-G965N` (chỉ cần làm 1 lần).
2. Tải `AP_DarkLor.tar` + `SHA256SUMS.txt`, đối chiếu SHA-256 khớp 100%.
3. Đưa máy vào **Download Mode**, mở **Odin3 v3.14.4**:
   - Nạp `AP_DarkLor.tar` vào ô **AP** (chỉ tích `Auto Reboot` và `F. Reset Time`; tuyệt đối **không** tích `Re-Partition` hay `Nand Erase`).
   - Nhấn **Start** và đợi `All threads completed. (succeed 1 / failed 0)`.
4. Lần đầu cài mới từ stock/ROM khác: vào Recovery thực hiện `Format Data` 1 lần. Các lần cập nhật bản ROM DarkLor kế tiếp chỉ cần flash `AP_DarkLor.tar` giữ nguyên `/data` và tài khoản Google.

### Bước 3: Build & chạy Windows Host (.NET 10)

Yêu cầu: Windows 10/11 x64, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
# Chạy toàn bộ 131 unit test (không cần cắm điện thoại)
dotnet test host/DarkLorChanger.sln -c Release

# Publish ứng dụng Desktop và Profile Server
dotnet publish host/DarkLor.UI/DarkLor.UI.csproj -c Release -r win-x64 --self-contained false -o host/dist/win-x64
dotnet publish host/DarkLor.ProfileServer/DarkLor.ProfileServer.csproj -c Release -r win-x64 --self-contained false -o host/dist/profile-server-win-x64
```

Tạo file `appsettings.local.json` cạnh `DarkLorChanger.exe` (không đẩy file chứa secret lên git):

```json
{
  "DARKLOR_AUTH_SECRET": "<64_hex_chars_cùng_bản_build_ROM>",
  "BackupRoot": "backups",
  "Api": { "Enabled": false, "Port": 8889 }
}
```

---

## Hướng dẫn sử dụng (User Guide)

1. **Kết nối thiết bị (Pure Zero-ADB)**:
   - Cắm cáp USB vào `SM-G965N` (hoặc chung mạng Wi-Fi LAN) và mở `DarkLorChanger.exe`.
   - Bảng **Danh sách thiết bị kết nối** tự nhận máy qua `USB-Direct` (`10.99.51.161:41935`) hoặc `LAN` mà **không cần bật USB Debugging (`adbd` tắt hoàn toàn)**.
   - Góc trên bên phải cho phép chuyển nhanh giao diện **`VI` ↔ `EN`** toàn bộ cửa sổ, nút bấm và menu chuột phải.

2. **Đổi danh tính (`Đổi danh tính` / `Change Info`)**:
   - Chọn **Quốc gia / Nhà mạng**, **SDK Mode** (`strict_match` cho máy Android 13 đồng nhất tuyệt đối; `upward_safe` cho máy Android 14–17), **Wipe** (`none`, `lite`, `standard`, `deep`) và lọc **Hãng / Model / Android** trong **Bộ lọc thiết bị** (hỗ trợ gõ tìm trực tiếp có/không dấu Telex).
   - 5 nút thao tác chính:
     - `Random Device`: sinh xem trước hồ sơ ở cột trái (có thể sửa tay IMEI/Serial/MAC/Tọa độ trước khi áp).
     - `Change Device`: áp đúng hồ sơ đang hiển thị với chế độ Wipe đã chọn (mặc định `none`, giữ nguyên Google Account).
     - `Random + Change`: random hồ sơ mới theo bộ lọc và áp ngay.
     - `Change + Wipe`: đổi danh tính kèm wipe các gói đã chọn trong **Package Manager**.
     - `Change + Factory`: đổi danh tính kèm deep wipe toàn máy (như reset sạch).
   - Cột **Action Message** cập nhật trực tiếp theo từng pha: `Đang kết nối` → `Đang ghi hồ sơ mới & khởi động lại` → `Thiết bị đang khởi động (Xs)...` → `Thiết bị đã lên nguồn, đang chuẩn bị dịch vụ...` → `Sẵn sàng`.

3. **Proxy Kernel (Zero-VPN) & Menu chuột phải**:
   - Nhập `host:port` hoặc `host:port:user:pass` (SOCKS5 / HTTP) ngay trên dòng thiết bị rồi bấm **Bật** (`Set`) hoặc **Xóa** (`Clear`).
   - **Chuột phải vào dòng thiết bị** để dùng nhanh các tiện ích:
     - Mở màn hình Scrcpy · Quản lý Package (Wipe / Gỡ)
     - Đổi SIM / Đổi Vị trí / Đổi Pin nóng (không cần reboot)
     - Bật/Xóa/Check IP Proxy · Cài đặt APK/XAPK · Truyền file · Cài ADB Keyboard
     - Update Integrity · Tự kiểm tra toàn vẹn (5 lớp) · Chuyển Zero-ADB ↔ ADB bảo trì · Reboot.

4. **Màn hình điều khiển từ xa (Zero-ADB Scrcpy)**:
   - **Double-click** vào dòng thiết bị để mở cửa sổ Scrcpy H.264 60fps.
   - Hỗ trợ click/kéo thả/cuộn chuột, gõ chữ trực tiếp từ bàn phím PC (gồm Unicode, `Enter`, `Backspace`, `Delete`, `Esc`, phím mũi tên, `Ctrl+A/C/V/X/Z`).
   - Khi thiết bị reboot lúc Change, cửa sổ Scrcpy **tự giữ mở và tự động kết nối lại** ngay khi máy lên nguồn.

5. **Sao lưu & Khôi phục (`Sao lưu & Khôi phục` / `Backup & Restore`)**:
   - Lưu trữ định dạng `DLBKV1` có xác thực SHA-256 (`.tar.zst` + `.meta.json`). Hỗ trợ khôi phục lại trên cùng thiết bị giữ nguyên ngữ cảnh khóa phần cứng.

---

## Local HTTP Automation API

Bật tại tab **Cài đặt & API** (mặc định `http://127.0.0.1:8889`), tương thích cú pháp phản hồi MiChanger (`{Name, Success, Message, ProcessTime}`):

| Endpoint | Tham số chính | Chức năng |
|---|---|---|
| `GET /listdevices` | — | Liệt kê thiết bị đang online |
| `GET /getdeviceinfo` | `deviceid` | Đọc `STATUS` & hồ sơ đang hoạt động |
| `GET /changedevice` | `deviceid, brand, model, os, country, sdk_mode, wipe` | Đổi danh tính 5 lớp + Reboot + Xác minh |
| `GET /changesiminfo` | `deviceid, country, carrier` | Đổi SIM nóng không reboot |
| `GET /changelocation` | `deviceid, lat, lon, tz` | Đổi GPS & Timezone nóng |
| `GET /setsocks` / `GET /clearsocks` | `deviceid, host, port, user, pass, type` | Bật/tắt Kernel TPROXY SOCKS5/HTTP |
| `GET /wipeclean` | `deviceid, mode, packages` | Wipe dữ liệu ứng dụng & quảng cáo |
| `GET /setbattery` | `deviceid, pct, temp, hide_usb` | Giả lập pin & ẩn sạc USB |
| `GET /selfaudit` | `deviceid` | Chạy `DarkLorAudit` 5 lớp |
| `GET /installapk` | `deviceid, path` | Cài APK/XAPK từ máy tính |
| `GET /backup` / `GET /restore` | `deviceid, name` | Sao lưu & khôi phục hồ sơ |

---

## Mô hình bảo mật & Kiểm chứng thực tế

### Bảo mật
- **Zero-ADB mặc định**: `adbd` dừng hoàn toàn ở chế độ vận hành thường (`adbd_running=false`, `usb_mode=rndis`), không để lộ `adb_enabled`, `development_settings_enabled` hay `adb_root`.
- **Xác thực HMAC-SHA256**: mọi lệnh RPC tới `darklord` đều xác thực challenge/response; khóa bí mật không truyền plaintext và không lộ ra system property.
- **Không lộ Keybox ở client UI**: quản trị Keybox/PIF chạy tự động từ backend server; giao diện người dùng cuối không phơi bày file `.xml` hay token quản trị.
- **SELinux Enforcing**: toàn bộ bản build ký `user/release-keys`, `0` `su`/Magisk/Zygisk.

### Kết quả kiểm chứng phần cứng (`SM-G965N` — `darklor.20261214.0754`)
- **Automated Test Gates**: `131/131` Host Release xUnit · `58/58` ROM pytest · `6/6` Daemon CTest (`-Wall -Wextra -Werror`) — **100% PASS**.
- **Play Integrity API Checker** (Pure Zero-ADB + Native US Residential SNI Proxy): **`3/3` ALL GREEN (`MEETS_BASIC_INTEGRITY`, `MEETS_DEVICE_INTEGRITY`, `MEETS_STRONG_INTEGRITY`)**.
- **10-Surface Adversarial Audit**: `0` leak phần cứng S9+/Exynos/Lineage/DarkLor, `20` Pixel/Google Experience features active trên profile Pixel 11, `SIM status (sim slot 1)` & `Phone number (sim slot 1)` hiển thị hợp lệ trong `Settings -> About phone`, mặc định khóa xoay màn hình (`AUTO_ROTATE=0`).

---

## Giấy phép

Dự án nghiên cứu & tương thích phần mềm trên thiết bị phần cứng thuộc quyền sở hữu của người dùng. Xem chi tiết lịch sử thay đổi tại [CHANGELOG.md](CHANGELOG.md).
