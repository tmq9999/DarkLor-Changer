# DarkLor-Changer — System Design Specification (MVP: Rootless ROM-Native Full-Stack)

Date: 2026-12-11  
Target Device: Samsung Galaxy S9+ Korean (`SM-G965N`, LineageOS codename `star2lte`, Exynos 9810)  
Base OS: LineageOS 20.0 (Android 13, API 33) + Linux Kernel 4.9.118 (`android_kernel_samsung_exynos9810`)  
Host Platform: Windows x64 (.NET 10)  
Build Environment: Ubuntu VPS (32 cores / 128 GB RAM / 1 TB storage)

---

## 1. Intent & Why

DarkLor-Changer is a custom Android device identity changer and fleet controller modeled on the workflow of MiChanger (`D:/GeminiWorkspaceNew/REMAKE/Michanger_Test_Builder/MiChangerPro_Source`), rebuilt from the ground up to surpass MiChanger in **stealth**, **spoofing depth**, **cross-layer coherence**, and **turnaround speed** on dedicated **Samsung Galaxy S9+ (SM-G965N)** hardware.

MiChanger operates externally on closed custom ROMs by rebooting into TWRP on every Change, remounting `/system` read-write to patch `build.prop`, dropping `/system/etc/mi/mi_info.json`, and layering Magisk + Zygisk-Next + Shamiko + TrickyStore + PlayIntegrityFix on top. That design has four structural limits:
1. **Detection surface**: Magisk/Zygisk/PLT hooks, `/data/adb`, modified `/system`, `TRANSPORT_VPN` (`tun0`) proxy apps, and untouched kernel/native hardware fingerprints.
2. **Identity leaks**: Widevine MediaDrm `DEVICE_UNIQUE_ID`, `/proc/cpuinfo`, `/proc/cmdline` (unlocked bootloader / Knox `warranty_bit=1`), `/proc/version`, `boot_id`, EGL/Vulkan GPU caps, raw GNSS/CellInfo/Sensor vendor strings, and USB-charging telemetry.
3. **Speed & fragility**: 2–3 minute TWRP reboot cycles and FBE decryption friction on Android 13.
4. **Bloat**: MiChanger's host carries AWS Cognito/GraphQL licensing and obfuscation overhead unrelated to device engineering.

By owning both the **LineageOS 20.0 + Kernel 4.9.118 source build** and the **Windows .NET 10 controller**, DarkLor-Changer eliminates Magisk/Zygisk/TWRP from routine operation and drives all 5 spoofing layers from one coherent profile source.

---

## 2. Goals, Non-Goals, and Anti-Goals

### Goals (MVP)
- **Single-source-of-truth spoofing**: One active profile (`/cache/darklor/profile.json` + `/cache/darklor/profile.kv`) drives Kernel 4.9, `init` read-only properties, Native EGL/GLES/Vulkan/MediaDrm/Keystore2, and AOSP Framework (`Telephony`, `Location/GNSS`, `Wi-Fi`, `Bluetooth`, `Settings/SSAID`, `Sensors`, `Battery`, `PackageManager`) with zero cross-layer contradiction.
- **Rootless production runtime**: Build `user` signed with private `release-keys`, `ro.debuggable=0`, `ro.secure=1`, SELinux `Enforcing`, zero `su`/Magisk/Zygisk/LSPosed binaries or `/data/adb` artifacts.
- **Fast Change without TWRP**: Native hidden control daemon (`darklord`) executes atomic profile swap + deep GMS/GSF/Vending/Keystore/AppOps/3rd-party wipe + clean reboot in ~20–30 seconds.
- **Transparent kernel proxy (no VPN)**: Kernel `TPROXY`/netfilter + local `hev-socks5-tproxy` routes app TCP/UDP/DNS through SOCKS5/HTTP with zero `tun0` interface and zero `TRANSPORT_VPN` flag.
- **ROM-native Play Integrity & Attestation**: Built-in Keystore2 attestation hook (`/cache/darklor/keybox.xml`) + GMS-scoped PIF property bridge (`/cache/darklor/pif.json`), hot-updatable from Windows host.
- **Clean Windows .NET 10 controller**: Multi-device UI, coherent profile generator (reusing MiChanger's `device.json` & `carriers` expanded with GPU/SoC/Sensor/Locale metadata), streaming `tar+zstd` Backup/Restore, Scrcpy remote control, backward-compatible local HTTP API superset of MiChanger, and a 5-layer **Self-Audit** dashboard.
- **Reproducible VPS build pipeline**: Local manifest, modular patchsets (`rom/patches/`), private key signing, and SM-G965N flash runbook.

### Non-Goals (MVP)
- Multi-device / non-`star2lte` portability (deferred to Future Phase: Hybrid KernelSU/SUSFS + native module).
- Legacy MiChangerPro backup archive import (`mi_info.json` / old tar format); DarkLor uses a clean greenfield `tar+zstd` + `ProfileV1` format exclusively.
- Cross-device Keystore2 hardware key migration between different physical SM-G965N units (backup/restore targets the **same physical handset**, retaining Trustonic TEE key wrapping).
- Cloud licensing, multi-tenant user auth, AWS Cognito/GraphQL backends.
- Virtual camera video injection or synthetic microphone audio streams.
- Bypassing server-side account behavioral/IP reputation scoring outside device/network telemetry.

### Anti-Goals (Failure Conditions)
- Any visible `su`, Magisk, Zygisk, LSPosed, `/data/adb`, `test-keys`, `ro.debuggable=1`, `adb_enabled=1`, `isFromMockProvider=true`, or `TRANSPORT_VPN` observable by an `untrusted_app`.
- Cross-layer identity mismatch (e.g., `Build.MODEL` = Pixel while `/proc/cpuinfo`, `GL_RENDERER`, Widevine ID, `CellInfo`, or `/proc/cmdline` leak `SM-G965N`/`exynos9810`/`lineage`/previous profile).
- Writing to `/mnt/vendor/efs` or `/mnt/vendor/cpefs` (risking permanent baseband/NV corruption) or remounting `/system`/`/vendor` read-write during runtime Change.
- Guessing unverified constants, offsets, or device tree URLs.

---

## 3. Verified Hardware, Platform & Source Constraints

All repository branches and partition facts below were verified directly against GitHub upstream before specification:

| Item | Verified Value / Fact |
|---|---|
| Target handset | Samsung Galaxy S9+ Korean `SM-G965N` (Exynos 9810, single-SIM, non-A/B static partitions) |
| LineageOS manifest | `https://github.com/LineageOS/android.git` branch `lineage-20.0` (Android 13, API 33) |
| Device tree | `LineageOS/android_device_samsung_star2lte` branch `lineage-20` |
| Common device tree | `LineageOS/android_device_samsung_exynos9810-common` branch `lineage-20` *(note: `universal9810-common` ends at `lineage-17.1`)* |
| Kernel tree | `LineageOS/android_kernel_samsung_exynos9810` branch `lineage-20`, **Linux 4.9.118** (non-GKI), defconfig `exynos9810-star2lte_defconfig`, Clang `r416183b` *(note: `android_kernel_samsung_universal9810` has no `lineage-20` branch)* |
| SEPolicy & Samsung HAL | `LineageOS/android_device_samsung_slsi_sepolicy` + `LineageOS/android_hardware_samsung` (`lineage-20`) |
| Vendor blobs | `TheMuppets/proprietary_vendor_samsung_star2lte` + `TheMuppets/proprietary_vendor_samsung_exynos9810-common` (`lineage-20`) |
| Local stock firmware | `D:/GeminiWorkspaceNew/ANDROIDVIP/SAMFW.COM_SM-G965N_KOO_G965NKSU5FVG2_fac` (Android 10 KOO BL/AP/CP/CSC + Odin3 v3.14.4) |
| Partition layout (`fstab.samsungexynos9810`) | `/system` (4.25 GB ext4 `ro,first_stage_mount`), `/vendor` (650 MB ext4 `ro,first_stage_mount`), `/cache` (200 MB ext4 `wait,check`, **unencrypted**), `/data` (ext4 `latemount,fileencryption=aes-256-xts`), `/mnt/vendor/efs` (**never touch**), `/mnt/vendor/cpefs` (**never touch**), `/boot` (55 MB), `/recovery` (65 MB), `/misc` |
| Wi-Fi / TEE | Broadcom `bcmdhd` (`WIFI_AVOID_IFACE_RESET_MAC_CHANGE := true`, NL80211), Trustonic `mobicore` TEE |
| Product launch API | `product_launched_with_o.mk` (first API level 26 natively; profile-spoofable) |
| Windows host runtime | Windows x64, `.NET 10` (`net10.0-windows`), `adb.exe`, `scrcpy.exe` + `scrcpy-server.jar` + `ffmpeg-x64` |

---

## 4. Approaches Considered & Selection

| Approach | Summary | Trade-offs | Decision |
|---|---|---|---|
| **1. Rootless ROM-Native Full-Stack** | Patch LineageOS 20.0 + Kernel 4.9.118 directly; hidden `darklord` daemon over authenticated ADB Unix socket; single profile in `/cache/darklor/`; zero Magisk/Zygisk/TWRP at runtime; .NET 10 host. | Deepest stealth (0 root/Zygisk/VPN trace), 20–30s Change, full kernel-to-Java coherence. Higher initial ROM patch effort (~20 modular patches); incremental VPS rebuilds take ~1–2 min with `ccache`. | **Selected for MVP** |
| **2. Hybrid ROM + KernelSU/SUSFS (4.9) + Custom Native/Zygisk Module** | Minimal ROM patches + KernelSU/SUSFS 4.9 backport; most spoofing in pushable `.so` module. | Fast `.so` iteration & easier multi-device porting; retains root/Zygote injection surface and ongoing anti-root cat-and-mouse. | **Deferred to Future Roadmap** (for multi-device expansion) |
| **3. MiChanger TWRP + Magisk Evolution** | Keep TWRP `build.prop` editing + `/system/etc/mi` + Magisk/Shamiko/TrickyStore/PIF. | Fast prototype, but slow (2–3 min), `/system` rw tampering, fails stealth/depth goals. | **Rejected** |

---

## 5. System Architecture

### 5.1 Monorepo Layout (`d:/GeminiWorkspaceNew/VPS_19_12/DarkLor-Changer`)

```text
DarkLor-Changer/
├── docs/
│   └── superpowers/specs/
│       └── 2026-12-11-darklor-changer-design.md
├── shared/
│   ├── schema/
│   │   ├── profile-v1.schema.json        # Canonical device profile schema
│   │   └── rpc-v1.md                     # darklord framing, auth & command spec
│   └── catalogs/
│       ├── device-profiles.json          # Enriched from MiChanger device.json + GPU/SoC/Sensor
│       └── carriers.json                 # Converted from MiChanger EmbeddedPayloads/carriers
├── rom/
│   ├── manifests/
│   │   └── darklor_star2lte.xml          # Local manifest for LineageOS 20.0 + TheMuppets
│   ├── patches/                          # Idempotent git patches applied per AOSP/Lineage repo
│   │   ├── kernel_samsung_exynos9810/
│   │   ├── device_samsung_exynos9810-common/
│   │   ├── device_samsung_star2lte/
│   │   ├── system_core/
│   │   ├── bionic/
│   │   ├── system_security_keystore2/
│   │   ├── frameworks_native/
│   │   ├── frameworks_av/
│   │   ├── frameworks_base/
│   │   └── frameworks_opt_telephony/
│   ├── vendor/darklor/                   # Overlay repo copied/linked into vendor/darklor/
│   │   ├── darklor.mk                    # Product inclusion (binaries, sepolicy, props, audit apk)
│   │   ├── daemon/                       # C++ darklord + hev-socks5-tproxy integration
│   │   ├── sepolicy/                     # Strict SELinux domains (darklord, darklor_data_file)
│   │   ├── init/                         # init.darklor.rc
│   │   └── audit-app/                    # Unprivileged DarkLorAudit.apk for 5-layer self-check
│   └── scripts/
│       ├── vps_bootstrap.sh              # Packages, repo tool, ccache, key generation
│       ├── apply_patches.sh              # Cleanly apply/verify rom/patches/*
│       └── build_vps.sh                  # Full & incremental signed release-keys build
└── host/
    ├── DarkLorChanger.sln
    ├── DarkLor.Core/                     # Profile generator, RPC client, JobCoordinator, ProxyGeo, Backup/Restore
    ├── DarkLor.Api/                      # Local Kestrel HTTP API (MiChanger-compatible superset)
    ├── DarkLor.Scrcpy/                   # Embedded H.264/FFmpeg Scrcpy viewer & input
    ├── DarkLor.UI/                       # .NET 10 WinForms UI (vi-VN + en-US)
    ├── DarkLor.Tests/                    # Unit & contract tests (profile coherence, RPC framing, API)
    └── Assets/                           # adb.exe, scrcpy, ffmpeg-x64, ADBKeyboard.apk
```

---

### 5.2 Active Profile Storage & Zero-Leak Propagation (`/cache/darklor/`)

Why `/cache/darklor/`?
- Verified in `fstab.samsungexynos9810`: `/cache` is a dedicated 200 MB ext4 partition mounted at `on fs` **before** `/data` FBE unlock and **before** `zygote`, survives `/data` factory wipe, never touches `/mnt/vendor/efs`, and keeps `/system` and `/vendor` strictly read-only.

On-device files (SELinux label `u:object_r:darklor_data_file:s0`, directory `0711 root:root`):
- `/cache/darklor/profile.json` (`0600 root:root`): Full structured ProfileV1 JSON.
- `/cache/darklor/profile.kv` (`0640 root:darklor_read`): Flat `KEY=VALUE\n` mirror generated atomically alongside `profile.json` (`write .tmp` -> `fsync` -> `rename`) with trailing `SHA256=<hex>` checksum. Max 64 KB. Avoids JSON parsing in Kernel 4.9 and early `init`.
- `/cache/darklor/keybox.xml` (`0600 keystore:keystore` or `0640 root:keystore`): Optional active hardware attestation keybox for `keystore2`.
- `/cache/darklor/pif.json` (`0640 root:system`): Active Play Integrity Fix fingerprint payload for `com.google.android.gms.unstable`.
- `/cache/darklor/proxy.conf` (`0600 root:root`): Persistent/active transparent TPROXY target config.

**Zero-Leak Read Model (Critical Constraint)**:
- **NEVER** create custom public system properties (no `ro.darklor.*`, `persist.darklor.*`, `sys.darklor.*`) because apps can enumerate all properties via `__system_property_foreach`.
- **Public properties**: `init` overwrites only standard Android properties (`ro.build.*`, `ro.product.*`, `ro.vendor.*`, `ro.odm.*`, `ro.boot.*`, `ro.serialno`, `ro.hardware`, `gsm.version.baseband`, etc.) directly inside `init`'s property memory with their authentic SELinux contexts.
- **Kernel state**: Early `init` pushes kernel-tier fields (`cmdline`, `cpuinfo`, `meminfo`, `uname`, `boot_id`, `wlan_mac`, `battery`) into `/dev/darklor_ctl` (`0600 root:root`) via `ioctl`.
- **App-process native libraries (EGL/GLES/Vulkan)**: Before Zygote's first `forkAndSpecialize` (while Zygote still holds privileged boot access), Zygote loads the static GPU strings (`gl_vendor`, `gl_renderer`, `gl_version`, `vk_vendor_id`, `vk_device_id`, `vk_device_name`) into process-internal read-only memory (`mprotect PROT_READ`) and closes the file descriptor. Every forked app inherits those values in RAM with zero file access, zero custom properties, and zero extra IPC.
- **Privileged services** (`system_server`, `keystore2`, `mediadrmserver`/`hal_drm_widevine`, `wificond`, `bluetooth`, `darklord`): granted explicit SELinux `read` on `darklor_data_file`; `untrusted_app`, `isolated_app`, `ephemeral_app`, and `priv_app` are denied via `neverallow`.

---

### 5.3 Canonical Profile Schema v1 (`shared/schema/profile-v1.schema.json`)

Every field group is validated by `DarkLor.Core` before push so no contradictory combination reaches the phone:

| Section | Fields | Coherence Rules |
|---|---|---|
| `meta` | `schema_version` (`1`), `profile_id` (UUID), `created_utc`, `preset_name`, `widevine_seed` (32B hex), `boot_id` (UUID), `verified_boot_hash` (32B hex) | Fresh random per Change; preserved across Backup/Restore |
| `build` | `brand`, `manufacturer`, `model`, `market_name`, `device` (code), `product`, `board`, `hardware`, `platform`, `soc_manufacturer`, `soc_model`, `bootloader`, `baseband`, `release`, `sdk`, `sdk_spoof_mode` (`strict_match` \| `downward_full` \| `upward_safe` \| `pin_a13`), `native_sdk_prop_packages` (optional allowlist), `first_api_level`, `security_patch`, `build_id`, `display_id`, `incremental`, `description`, `flavor`, `host`, `date`, `date_utc`, `fingerprint` | See **Section 5.3.1 SDK & Release Spoof Policy**: `strict_match` (`sdk=33`), `downward_full` (`sdk<33`, full native+Java SDK/Release spoof), `upward_safe` (`sdk>33`, Release/Fingerprint/UA spoofed + Java `SDK_INT=33` crash-safe + optional per-package native `ro.build.version.sdk`), or `pin_a13` fallback (`sdk=33`, `release=13`). |
| `hardware` | `serial_no`, `cpu_hardware`, `cpu_model_name`, `cpu_abi_features`, `soc_id`, `mem_total_mb` (optional), `kernel_release`, `kernel_version`, `gl_vendor`, `gl_renderer`, `gl_version`, `vk_vendor_id`, `vk_device_id`, `vk_device_name`, `sensor_vendor_map` | GPU/Vulkan/SoC/CPU coherent as a single hardware family (e.g., Qualcomm Adreno, MediaTek Mali, Tensor Mali/PowerVR) |
| `telephony` | `enabled`, `sim_count` (`1` default for SM-G965N, `2` optional), `imei0`, `imei1`, `meid`, `imsi`, `iccid`, `eid`, `phone_number`, `sim_country_iso`, `sim_operator_numeric` (MCC+MNC), `sim_operator_name`, `net_country_iso`, `net_operator_numeric`, `net_operator_name`, `network_type` (`LTE`/`NR`), `cell_tac`, `cell_ci`, `cell_pci`, `cell_earfcn` | IMEI passes Luhn & matches brand TAC table; IMSI/ICCID prefix matches MCC/MNC; phone number prefix matches country ISO |
| `network` | `wifi_mac`, `wifi_ssid`, `wifi_bssid`, `wifi_scan_synthetic` (list of 2–5 realistic nearby APs), `bt_mac`, `bt_name` | Valid unicast locally-administered or OUI-consistent MACs; `bt_name` matches `market_name` |
| `location` | `enabled`, `latitude`, `longitude`, `altitude`, `accuracy_m`, `jitter_m`, `gnss_satellites` (`8..14`), `timezone`, `locale` (`en-US`, `vi-VN`, etc.) | Timezone & locale coherent with lat/lon & carrier country (or proxy GeoIP when Auto-Geo is enabled) |
| `identifiers` | `android_id_mode` (`per_package_hmac` \| `global_fixed`), `android_id_seed`, `device_name`, `hide_adb`, `hide_dev_options`, `hide_packages` | Default `per_package_hmac` mirrors real Android 8+ SSAID semantics |
| `battery` | `spoof_enabled`, `hide_usb_charging`, `level_start` (`38..87`), `drain_pct_per_hour`, `temp_decidegc` (`285..345`), `voltage_mv` (`3850..4220`) | Simulates realistic unplugged discharging battery even on USB hub |
| `pif_override` | Optional GMS-only override (`use_global_pif`: bool, or inline certified PIF fields including `<1 year` `security_patch` & `os_version`) | Decouples target spoofed phone model from certified Play Integrity fingerprint & Keystore2 attestation patch date |

#### 5.3.1 SDK & Release Spoof Policy (Android 13 Base — Zero Root/Zygisk Required)

Adding Root/Zygisk cannot make non-existent Android 14/15/16 (`API 34–36`) Java/JNI classes exist inside an Android 13 (`API 33`) `framework.jar`; exposing `Build.VERSION.SDK_INT >= 34` globally on API 33 causes `NoSuchMethodError` crashes in apps, GMS, and WebView regardless of whether hooks live in Zygisk or ROM. Notably, MiChanger itself never alters `ro.build.version.sdk` (`BuildPropS913.cs` / `BuildPropS916.cs`).

DarkLor-Changer solves this **ROM-natively** (`bionic` + `frameworks/base` + `init`) with four explicit per-profile modes:
1. **`strict_match` (`target_sdk == 33`)**: `SDK=33`, `Release=13` everywhere — 100% authentic coherence.
2. **`downward_full` (`target_sdk < 33`, Android 9–12)**: For `UID >= 10000`, `bionic` (`__system_property_read_callback`) and `frameworks/base` (`Build.VERSION.SDK_INT`, `RELEASE`) both report the lower target SDK (28–32) and Release (9–12) while `system_server`/ART stay on 33 — **100% crash-safe and fully coherent**.
3. **`upward_safe` (default when selecting Android 14–16+ models on Android 13 base)**:
   - Spoofs `ro.build.version.release`, `release_or_codename`, `release_or_preview_display`, `fingerprint`, `build.id`, `security_patch`, `Build.VERSION.RELEASE`, and WebView `User-Agent` to the target Android 14–16 model values across all partitions.
   - Keeps Java `Build.VERSION.SDK_INT = 33` (and `system_server` `ro.build.version.sdk = 33`) so apps/GMS/WebView never crash calling non-existent API 34–36 methods.
   - Supports an optional per-package `native_sdk_prop_packages` allowlist inside `bionic` (`__system_property_read_callback`) returning the target higher `ro.build.version.sdk` to native-property fingerprint probes without triggering Java API-branch crashes.
4. **`pin_a13` (fallback mode — Option 1B)**: Pins both `SDK=33` and `Release=13` even when using a newer hardware model identity, selectable per profile whenever a target app rejects a `Release != SDK` pair.

*Future true upward SDK path*: When `star2lte` Android 15/16 (LineageOS 22/23) base trees mature, rebasing the modular `rom/vendor/darklor/` + `rom/patches/` stack onto an API 35/36 base enables native `SDK_INT = 35/36` without adding Root/Zygisk.

---

### 5.4 Five-Layer ROM & Kernel Spoofing Design

#### Layer 1: Kernel 4.9.118 (`kernel/samsung/exynos9810`)
- **`drivers/misc/darklor_kern.c`** (`CONFIG_DARKLOR_STEALTH=y`):
  - Holds `struct darklor_kstate` in kernel memory protected by RCU/rwlock.
  - Exposes `/dev/darklor_ctl` (`0600 root:root`, restricted by SELinux to `init` and `darklord`; misc device hidden from `/proc/misc` for UID >= 10000).
  - Helper `darklor_should_spoof_current()` returns `true` when `current_uid().val >= 10000` (all user/third-party/isolated apps) and active profile is loaded, ensuring system daemons and hardware drivers never break.
- **`/proc/cmdline` (`fs/proc/cmdline.c`)**:
  - For UID >= 10000 (and `init` cmdline import for verified-boot keys): rewrite `androidboot.verifiedbootstate=green`, `androidboot.flash.locked=1`, `androidboot.vbmeta.device_state=locked`, `androidboot.warranty_bit=0`, `androidboot.veritymode=enforcing`, `androidboot.serialno=<serial>`, `androidboot.bootloader=<bootloader>`, `androidboot.hardware=<hardware>`; remove debug/Knox flags.
- **`/proc/cpuinfo` (`arch/arm64/kernel/cpuinfo.c`) & `/sys/devices/soc0/*`**:
  - When `darklor_should_spoof_current()`, substitute `Hardware`, `model name`, and `soc0` attributes from `darklor_kstate`.
- **`/proc/version` & `uname()` (`fs/proc/version.c`, `kernel/sys.c`)**:
  - Replace kernel release/version string (removing `lineage`, `exynos`, build host) for UID >= 10000.
- **`boot_id` (`drivers/char/random.c`)**:
  - Return `darklor_kstate.boot_id` from `/proc/sys/kernel/random/boot_id` once configured by early `init`.
- **MAC & Netfilter/TPROXY**:
  - Enable `CONFIG_NETFILTER_XT_TARGET_TPROXY=y`, `CONFIG_NF_TPROXY_IPV4=y`, `CONFIG_NF_TPROXY_IPV6=y`, `CONFIG_IP_ADVANCED_ROUTER=y`, `CONFIG_IP_MULTIPLE_TABLES=y`, `CONFIG_NETFILTER_XT_MATCH_OWNER=y`, `CONFIG_NETFILTER_XT_MATCH_MARK=y` in `arch/arm64/configs/exynos9810-star2lte_defconfig`.
  - Apply `profile.wifi_mac` via NL80211 / `bcmdhd` (`WIFI_AVOID_IFACE_RESET_MAC_CHANGE` supported natively on `star2lte`) + sanitize `/sys/class/net/wlan0/address` read path for UID >= 10000.
- **Battery / USB charging mask (`drivers/battery_v2/sec_battery.c` or `drivers/power/supply/power_supply_sysfs.c`)**:
  - When `battery.hide_usb_charging` is active and `darklor_should_spoof_current()`, report `status=Discharging`, `usb/online=0`, and deterministic draining capacity/voltage/temp so apps inspecting sysfs or `BatteryManager` do not detect a USB farm rig.

#### Layer 2: Init & Property Service (`system/core/init` + `bionic` + `device/samsung/exynos9810-common`)
- **Pinned Physical USB Gadget Serial *(Engineering Call — Settled)***: Before overwriting `ro.serialno` / `ro.boot.serialno` / `androidboot.serialno`, early `init` captures the immutable raw bootloader serial and writes it exclusively to USB ConfigFS (`/config/usb_gadget/g1/strings/0x409/serialnumber` via `init.samsungexynos9810.usb.rc`). Result: `adb devices` (`adb -s <hw_serial>`) stays permanently stable across Changes/reboots with zero multi-device serial collisions, while userspace/apps see only `profile.hardware.serial_no`.
- **Early mount safety**: Keep `fstab.samsungexynos9810` lookup intact in `fs_mgr` (fallback to `fstab.samsungexynos9810` if `ro.boot.hardware` is spoofed) so `/vendor` never needs duplicate `fstab.<hw>` files.
- **Property synthesis (`system/core/init/property_service.cpp`)**:
  - After `/cache` mounts in `on fs` (via `darklor_early_init` trigger before `class_start core` / `zygote`), parse `/cache/darklor/profile.kv` and call internal `PropertySetNoSocket` directly on the read-only property area for all `ro.*` build/product/vendor/odm/system/system_ext/bootimage/boot/serial/hardware/bootloader/baseband/security_patch keys (never overwriting global `ro.build.version.sdk` above `33` in `init`).
  - Guarantee `ro.debuggable=0`, `ro.secure=1`, `ro.build.type=user`, `ro.build.tags=release-keys`, `ro.boot.verifiedbootstate=green`, `ro.boot.flash.locked=1`, `ro.boot.vbmeta.device_state=locked`, `ro.boot.warranty_bit=0`.
- **Bionic per-UID SDK hook (`bionic/libc/bionic/system_property_api.cpp`)**: Implements `downward_full` (`UID >= 10000` reads lower target SDK) and opt-in `native_sdk_prop_packages` for `upward_safe` without touching `system_server`.
- **Early-boot Fail-Closed Proxy Guard *(Engineering Call — Settled)***: In `init.darklor.rc` `on post-fs-data` (strictly BEFORE `zygote` starts), if `/cache/darklor/proxy.conf` exists with `fail_closed=true` (default ON), install an `iptables`/`ip6tables` DROP rule blocking all `UID >= 10000` and non-proxy DNS traffic until `darklord` starts `hev-socks5-tproxy` and atomically swaps in `TPROXY` rules. Prevents any real-IP beacon from GMS/apps during boot after Change.
- **SM-G965N `init_exynos9810.cpp`**: Ensure Korean single-SIM RIL/modem defaults remain intact for hardware bringup while allowing `/cache/darklor/profile.kv` to override externally visible identity properties.

#### Layer 3: Native Graphics, MediaDrm & Keystore2
- **EGL / GLES / Vulkan (`frameworks/native/opengl/libs`, `frameworks/native/vulkan/libvulkan`)**:
  - Zygote pre-fork reads `gl_vendor`, `gl_renderer`, `gl_version`, `vk_vendor_id`, `vk_device_id`, `vk_device_name` from `/cache/darklor/profile.kv` into static read-only buffers.
  - `glGetString(GL_VENDOR | GL_RENDERER | GL_VERSION)` and `vkGetPhysicalDeviceProperties()` return the spoofed GPU identity while preserving actual Mali-G72 rendering commands.
- **MediaDrm / Widevine (`frameworks/av/drm/libmediadrm`)**:
  - Intercept `getPropertyByteArray("deviceUniqueId")`; derive deterministic 32-byte ID via `HMAC-SHA256(profile.widevine_seed, "widevine_uid:" + calling_package)` so Widevine L3 ID rotates cleanly per profile and stays stable across app restarts & restores.
- **Keystore2 Attestation & Post-May-2025 Play Integrity Engine *(Engineering Call — Settled; User Confirmed Same-Device TEE)***:
  - **Key Storage**: Retain real Trustonic `mobicore` TEE for key wrapping (matching user decision: backup/restore is same-device, backing up `/data/misc/keystore/persistent.sqlite`).
  - **With valid `/cache/darklor/keybox.xml` (`MEETS_STRONG_INTEGRITY` target)**: Inside `system/security/keystore2` (`security_level.rs`), synthesize a virtual `STRONGBOX` security level (SM-G965N has no physical StrongBox HAL) alongside TEE attestation leaf-cert signing. Construct a standards-compliant ASN.1 `KeyDescription` extension (`rootOfTrust`: `verifiedBootState=Verified(0)`, `deviceLocked=true`, `verifiedBootKey=32B`, `verifiedBootHash=profile.verified_boot_hash`) sourcing **`osVersion` and `osPatchLevel` from `/cache/darklor/pif.json`** (always `<1 year` fresh, independent of the spoofed profile's build date), signed with the keybox EC/RSA key + certificate chain.
  - **Without `keybox.xml` (Keyboxless Fallback)**: NEVER pass through raw unlocked Trustonic TEE (`deviceLocked=false` fails A13+ checks). Instead, suppress hardware key-attestation responses for `com.google.android.gms.unstable` and apply legacy pre-A13 PIF properties in `frameworks/base` `ActivityThread` / `Build` init (so DroidGuard evaluates certified PIF properties for `MEETS_BASIC` / legacy `MEETS_DEVICE` where Google permits), while `AuditComparator` explicitly flags `KEYBOX_MISSING` in the UI.
  - **GMS PIF Bridge**: Inside `frameworks/base` `ActivityThread` / `Build` init, when process name is `com.google.android.gms.unstable`, apply `/cache/darklor/pif.json` fields to `android.os.Build` + `Build.VERSION` so Play Integrity evaluates a certified Pixel/OEM fingerprint regardless of the profile's target model.

#### Layer 4: AOSP Framework (`frameworks/base`, `frameworks/opt/telephony`)
- **Telephony & SIM**:
  - Hook `PhoneSubInfoController`, `TelephonyManager`, `SubscriptionController`, `ServiceStateTracker`/`CellInfo` delivery to return active profile IMEI0/IMEI1, MEID, IMSI, ICCID, EID, Line1Number, SimOperator/NetworkOperator (MCC/MNC/Name/ISO), `SIM_STATE_READY`, LTE/NR network type, and deterministic `CellInfoLte` matching carrier MCC/MNC and location.
  - Works seamlessly even with **no physical SIM inserted** (critical for SM-G965N device farms).
- **Identifiers & Settings (`SettingsProvider`)**:
  - `ANDROID_ID`: deterministic `HMAC-SHA256(profile.android_id_seed, package_name)[:16 hex]` (or fixed global 16-hex when configured).
  - For UID >= 10000: return `"0"` for `adb_enabled`, `adb_wifi_enabled`, `development_settings_enabled`, `mock_location`, and return `profile.device_name` for `device_name` / `bluetooth_name`.
- **Wi-Fi & Bluetooth**:
  - `WifiServiceImpl` / `WifiInfo`: return `profile.wifi_ssid`, `profile.wifi_bssid`, `profile.wifi_mac` for connected Wi-Fi; filter `getScanResults()` to return `profile.wifi_scan_synthetic` (hiding real office/farm AP BSSIDs that expose geolocation!).
  - `BluetoothAdapter` / `AdapterService`: return `profile.bt_mac` and `profile.bt_name`.
- **Location & GNSS (`LocationManagerService`)**:
  - Inject spoofed `Location` (`lat`, `lon`, `alt`, `accuracy`, realistic 1–3m Gaussian micro-drift) with `isMock() == false`, plus synthetic `GnssStatus` (8–14 satellites with plausible PRN/azimuth/elevation/CN0).
- **Sensors, Battery & Package Visibility**:
  - `SystemSensorManager` / `SensorService`: rewrite sensor vendor/name metadata to match target hardware profile + inject subtle natural noise when device is stationary.
  - `BatteryService`: reflect `profile.battery` unplug/drain simulation consistently with kernel sysfs.
  - `PackageManagerService`: filter `org.lineageos.*`, `com.android.adbkeyboard`, and `com.darklor.audit` from `getInstalledPackages` / `queryIntentActivities` for `untrusted_app`.

#### Layer 5: `darklord` Control Daemon, Fast Wipe, Streaming Backup & TPROXY
- **Process & Security**:
  - `/system/bin/darklord` (C++20 static/Soong binary), started by `/system/etc/init/init.darklor.rc` (`class main`, `user root`, `group root`, SELinux `u:r:darklord:s0`).
  - Unix socket `/dev/socket/darklord` (`0660 root:shell`). SELinux permits `unix_stream_socket connectto` **ONLY** from `u:r:adbd:s0`. `darklord` additionally checks `SO_PEERCRED` (`uid == AID_SHELL || uid == AID_ROOT`) and runs an **HMAC-SHA256 nonce challenge-response** with `DARKLOR_AUTH_SECRET` (`/system/etc/darklor_auth.key`, `0400 root:root`) before accepting any command.
  - Pre-authorized ADB on `user` build: bake host `~/.android/adbkey.pub` into `/adb_keys` (supported natively by `adbd` on Android 13 when `ro.adb.secure=1`), keeping USB debugging functional with zero interactive RSA popup and zero `ro.debuggable=1`.
- **RPC Protocol (`shared/schema/rpc-v1.md`)**:
  - Connected by Windows host via `adb -s <serial> forward tcp:0 localfilesystem:/dev/socket/darklord`.
  - Framing: `[4-byte big-endian length][JSON header + optional raw binary stream for backup/restore/keybox]`.
  - Commands: `AUTH_CHALLENGE`/`AUTH_VERIFY`, `STATUS`, `SET_PROFILE`, `WIPE_CLEAN`, `APPLY_AND_REBOOT`, `HOT_UPDATE_SIM`, `HOT_UPDATE_LOCATION`, `SET_PROXY`, `CLEAR_PROXY`, `SET_KEYBOX`, `SET_PIF`, `SET_BATTERY`, `BACKUP_STREAM`, `RESTORE_STREAM`, `RUN_SELF_AUDIT`.
- **Fast Change & Clean Wipe (No TWRP) *(Engineering Call — Settled Wipe & Proxy Scope)***:
  1. `APPLY_AND_REBOOT` accepts `profile`, `wipe_spec`, and `proxy_action` (`keep` | `clear` | `replace:<proxy_spec>` with `fail_closed` flag) atomically. `darklord` validates & atomically writes `/cache/darklor/profile.json`, `/cache/darklor/profile.kv`, and updates `/cache/darklor/proxy.conf` before reboot.
  2. **`WIPE_CLEAN` modes**:
     - `standard` *(default)*: keeps installed 3rd-party APKs, clears GMS/GSF/Vending/WebView + explicit `wipe_packages`, uninstalls explicit `uninstall_packages`, purges `/data/misc/keystore/persistent.sqlite*`, `/data/system/sync`, `/data/system/users/0/accounts_*.db`, `/data/system/dropbox/*`, `/data/system/batterystats*`, `/data/system/procstats/*`, `/data/system/netstats/*`, `/data/system/usagestats/*`, resets SSAID/settings, cleans hidden cross-app tracking dotfiles on `/sdcard` (`.utdid`, `.DataStorage`, `.facebook*`, etc.) & resets `com.android.providers.media` MediaStore DB, while strictly preserving `exempt_packages` (`com.android.adbkeyboard`, `com.darklor.audit`) and user media outside tracking dotfiles unless `wipe_sdcard_all=true`.
     - `factory_reset`: wipes all non-system 3rd-party apps (except `exempt_packages`) and clears `/sdcard` completely alongside full GMS/Keystore2/system state reset.
  3. Sets `persist.sys.timezone` + `persist.sys.locale`, runs `sync`, and triggers clean `sys.powerctl=reboot`.
  4. On boot (~20–30s), early `init` + kernel + Zygote load the new profile cleanly (with early-boot fail-closed proxy guard active before `zygote` if `proxy.conf` is set) and zero `/system` writes.
- **Transparent Proxy (`SET_PROXY` / `CLEAR_PROXY`)**:
  - `darklord` starts bundled `/system/bin/hev-socks5-tproxy` (or `redsocks` fallback) bound to `127.0.0.1:12345` (TCP + UDP DNS) pointing to upstream `SOCKS5` or `HTTP CONNECT` (`host:port[:user:pass]`).
  - Installs kernel `iptables`/`ip6tables` `mangle` table `TPROXY` rules + policy routing (`ip rule add fwmark 1 lookup 100`) capturing all `UID >= 10000` traffic (excluding LAN/loopback and `darklord` UID `0`), replacing the early-boot fail-closed DROP rule atomically.
  - Result: 100% of app TCP + UDP DNS traffic exits via proxy, IPv6 leak blocked, **zero `tun0` device, zero VPN icon, `NetworkCapabilities.hasTransport(TRANSPORT_VPN) == false`**.
- **Streaming Backup & Restore (`BACKUP_STREAM` / `RESTORE_STREAM`) — Greenfield DarkLor Format (Same-Device)**:
  - `darklord` stops target apps + GMS, streams `tar --zstd` directly over the ADB-forwarded socket to Windows host disk, packing: `profile.json`, selected 3rd-party app data + APKs, GMS/GSF/Vending/Accounts, `/data/misc/keystore/persistent.sqlite*` (Android 13 Keystore2 DB), `/data/system_ce`/`/data/system_de`/SSAID snapshot, preserving SELinux xattrs and UIDs.
  - Restore targets the same physical SM-G965N unit: validates archive manifest (`format: darklor-v1`), streams back, restores SELinux contexts (`restorecon -RF`), writes `/cache/darklor/profile.{json,kv}`, and reboots clean. Legacy MiChanger archives are out of scope.

---

### 5.5 Windows Host Controller (`DarkLor-Changer` — .NET 10)

- **Stack**: C# / `.NET 10` (`net10.0-windows`, `win-x64`), zero Cognito/AWS/GraphQL licensing bloat.
- **Core Modules (`DarkLor.Core`)**:
  - `ProfileCoherenceGenerator`: Extends MiChanger's [device.json](file:///D:/GeminiWorkspaceNew/REMAKE/Michanger_Test_Builder/MiChangerPro_Source/devices/device.json) and `carriers` with coherent hardware packs (CPU/SoC/GPU/Vulkan/Sensor/Display), Luhn-valid TAC IMEI generator, carrier-consistent ICCID/IMSI/phone numbers, and OUI-consistent MACs.
  - `ProxyGeoService`: Probes upstream SOCKS5/HTTP proxy to resolve exit IP, Country ISO, City, Lat/Lon, Timezone, and optionally auto-aligns Carrier + GPS + Timezone + Locale in one click.
  - `DarkLorRpcClient`: Manages per-device ADB port-forward lifecycle, HMAC-SHA256 auth handshake, automatic reconnect across reboots, and streaming `tar+zstd` transfers.
  - `DeviceJobCoordinator`: Concurrent per-device locking and batch orchestration across 1–50+ connected SM-G965N units.
  - `AuditComparator`: Evaluates JSON output from on-device `DarkLorAudit.apk` (an ordinary `untrusted_app` with zero privileges) against the active `ProfileV1`, producing a green/red pass-fail matrix for every single layer (Kernel cmdline/cpuinfo/uname/MAC/battery, `getprop`, Java Build/Telephony/Wifi/BT/Location/Sensors, EGL/Vulkan, Widevine ID rotation, ADB/Dev hidden, Root/Zygisk/VPN absence, Play Integrity verdict).
- **Local HTTP API (`DarkLor.Api`)**:
  - Kestrel localhost listener (configurable port, default `8899`) preserving **full backward compatibility** with MiChanger endpoints (`/test`, `/change`, `/changesimonly`, `/changelocationonly`, `/backuponly`, `/backup`, `/getlist`, `/restore`, `/setproxy`, `/clearproxy`, `/setsocks`, `/clearsocks`, `/getcarrier`, `/installapp`, `/updateintegrityfix`) plus DarkLor extensions (`/audit`, `/setkeybox`, `/setpif`, `/setbattery`, `/profile`).
- **Scrcpy & UI (`DarkLor.Scrcpy`, `DarkLor.UI`)**:
  - Reuses MiChanger's proven H.264/FFmpeg Scrcpy embedding (`Scrcpy/`).
  - Clean 5-tab UI: **Devices & Change**, **Backup & Restore**, **Integrity & Self-Audit**, **Apps & Scripts**, **API & Settings** (vi-VN & en-US).

---

### 5.6 VPS Ubuntu Build Pipeline & SM-G965N Flash Flow

1. **Repo Sync (`rom/scripts/vps_bootstrap.sh`)**:
   - Sync `LineageOS/android` (`lineage-20.0`, `--git-lfs`) into `~/android/lineage`.
   - Install `rom/manifests/darklor_star2lte.xml` into `.repo/local_manifests/` pulling `star2lte`, `exynos9810-common`, `kernel_samsung_exynos9810`, `slsi_sepolicy`, `hardware_samsung`, and `TheMuppets` vendor blobs (`star2lte` + `exynos9810-common`).
   - Run `repo sync -c -j16 --no-tags --no-clone-bundle`.
   - Configure 100 GB `ccache`.
2. **Patch & Build (`rom/scripts/apply_patches.sh` + `rom/scripts/build_vps.sh`)**:
   - Link `rom/vendor/darklor` into `~/android/lineage/vendor/darklor`.
   - Apply modular patches cleanly from `rom/patches/`.
   - Generate private `release-keys` (once) and `DARKLOR_AUTH_SECRET`, embed `DARKLOR_HOST_ADB_PUBKEY`.
   - Build `lineage_star2lte-user` (`mka target-files-package otatools`), sign via `sign_target_files_apks` with private `release-keys`, emit `darklor-20.0-star2lte-signed.zip` + `recovery.img` + `boot.img`.
   - Incremental rebuilds during development: `mka bootimage`, `mka framework-minus-apex`, `mka darklord`, `mka keystore2` (~30–120s on 32 cores).
3. **One-Time SM-G965N Bringup**:
   - Ensure SM-G965N bootloader is OEM-unlocked and on Android 10 bootloader/modem baseline (`G965NKSU5FVG2`, already present in `D:/GeminiWorkspaceNew/ANDROIDVIP/SAMFW.COM_SM-G965N_KOO_G965NKSU5FVG2_fac`).
   - Flash `recovery.img` via Odin/Heimdall, reboot to recovery, format `/data` once, `adb sideload darklor-20.0-star2lte-signed.zip` (+ GApps if not bundled), reboot to DarkLor OS.
   - All subsequent Changes, Wipes, Backups, Restores, Proxy updates, Keybox/PIF updates run live over `darklord` without ever entering recovery again.

---

## 6. Unknowns & Configuration Block (Gated — Never Guessed)

All environment-specific secrets and live-device constants stay isolated in `rom/config/darklor.env` (gitignored) and `host/appsettings.local.json` (gitignored), generated or derived before build/flash:

| Constant | Status | Derivation / Provisioning Step |
|---|---|---|
| `DARKLOR_AUTH_SECRET` | Unknown until bootstrap | Generate 256-bit hex via `openssl rand -hex 32` in `vps_bootstrap.sh`; copy into host `appsettings.local.json`. |
| `DARKLOR_HOST_ADB_PUBKEY` | Unknown until bootstrap | Read from Windows `%USERPROFILE%\.android\adbkey.pub` (create via `adb start-server` if absent) and supply to VPS build. |
| `SIGNING_KEYS_DIR` | Unknown until bootstrap | Generate private Android `release-keys` on VPS via `development/tools/make_key` (`~/.android-certs`). Never commit. |
| `KEYBOX_XML_PATH` | Optional / user-supplied | Supplied at runtime from Windows host via `SET_KEYBOX` for `MEETS_STRONG_INTEGRITY` (virtual StrongBox + TEE leaf-cert signing). Without it, Keystore2 suppresses DroidGuard attestation (never passing through unlocked TEE) and PIF runs in keyboxless fallback mode with `KEYBOX_MISSING` shown in Audit. |
| `VPS_SSH_TARGET` | Unknown until user provides | Optional SSH remote (`user@ip:~/android/lineage`) for triggering VPS builds from Windows; scripts run locally on VPS if unset. |
| `GAPPS_PACKAGE_PATH` | Pending choice / bootstrap | MindTheGapps 13.0 ARM64 zip (baked via `vendor/mindthegapps` or sideloaded once during initial flash). |
| `SM_G965N_BL_CP_VER` | Verify on live phone | Check `adb shell getprop ro.boot.bootloader` and `gsm.version.baseband` against `G965NKSU5FVG2` before first flash. |

---

## 7. Phased Delivery Milestones (High-Level)

- **Milestone 1 — Verified Base ROM + `darklord` + Core Identity (End-to-End Bootable MVP)**:
  - Monorepo scaffold, `rom/manifests/darklor_star2lte.xml`, clean signed `lineage_star2lte-user` boot on SM-G965N.
  - `darklord` daemon + authenticated ADB Unix socket + `/cache/darklor/profile.{json,kv}` + Layer 1 Kernel basics (`cmdline`, `cpuinfo`, `uname`, `boot_id`) + Layer 2 early-init RO properties + Layer 4 core Telephony/Settings/ADB-hide + Fast Wipe & Reboot.
- **Milestone 2 — Deep Native Stealth, Integrity & Transparent Proxy**:
  - Layer 1 Battery/USB mask + MAC + Kernel TPROXY (`hev-socks5-tproxy`).
  - Layer 3 EGL/GLES/Vulkan Zygote-preload spoof + MediaDrm Widevine ID + Keystore2 keybox attestation + GMS PIF bridge.
  - Layer 4 GNSS/Location/CellInfo/Wi-Fi ScanResults/Sensor/Package hiding + `DarkLorAudit.apk`.
- **Milestone 3 — Windows Host Controller (`DarkLor-Changer` .NET 10)**:
  - `DarkLor.Core` (Coherence Generator, RPC client, Streaming `tar+zstd` Backup/Restore, ProxyGeo, JobCoordinator), `DarkLor.Api` (MiChanger-compatible HTTP API + extensions), `DarkLor.Scrcpy`, `DarkLor.UI` (5 tabs + Self-Audit matrix), automated tests.
- **Future Roadmap (Post-MVP)**:
  - Hybrid KernelSU/SUSFS + native module architecture (Approach 2) for porting DarkLor-Changer to non-`star2lte` handsets.

---

## 8. What's Left to the Builder

The builder has full latitude on the following implementation details without coming back to the user:
- Exact git diff hunks per AOSP/LineageOS file once synced on VPS (anchored to the synced commit SHAs).
- Exact `hev-socks5-tproxy` vs `redsocks` build integration inside `rom/vendor/darklor/` (prefer `hev-socks5-tproxy` for native UDP/DNS TPROXY support).
- Exact GApps packaging method (bundled `vendor/mindthegapps` during ROM build vs one-time recovery sideload — prefer bundled so `/system` is self-contained out of the box).
- Exact WinForms visual styling, dark theme palette, and control layout in `DarkLor.UI`.
- Exact unit test and mock RPC harness design in `DarkLor.Tests`.
