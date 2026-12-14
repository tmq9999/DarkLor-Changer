# Changelog

All notable changes to DarkLor-Changer are documented here, newest first.
Format follows [Keep a Changelog](https://keepachangelog.com/).

## [0.9.0-beta.1] — 2026-12-14 — First Beta Release (`darklor.20261214.0754`)

First end-to-end hardware-verified Beta release of **DarkLor-Changer** for Samsung Galaxy S9+ (`SM-G965N` / `star2lte`), combining the signed rootless LineageOS 20.0 ROM, Pure Zero-ADB dual-transport daemon, kernel SNI transparent proxy, RKP KeyMint 3.0 attestation, and Windows `.NET 10` Fleet Controller.

### Added
- **Pure Zero-ADB Dual-Transport (`USB-Direct` + `LAN` Fallback)**: control `darklord` over HMAC-SHA256 authenticated TCP (`:41935`) + UDP discovery (`:41936`) with `adbd` completely stopped (`adbd_running=false`, `usb_mode=rndis`), plus one-click toggle to maintenance ADB and hide Developer Options.
- **Zero-ADB Embedded Scrcpy H.264 Viewer**: 60fps FFmpeg `libavcodec` rendering over direct daemon TCP splice, full PC keyboard control (`ProcessCmdKey` + `OnKeyPress` Unicode + `Ctrl+A/C/V/X/Z`), 2-way clipboard sync, and **automatic wait-and-reconnect** across device reboots/Change cycles.
- **Kernel Transparent Proxy with Multi-Segment TLS 1.3 SNI & HTTP `Host:` Sniffing**: migrated netfilter rules to AOSP `/system/bin/ip{,6}tables-wrapper-1.0` (`u:r:netutils_wrapper:s0`, `oem_darklor_{nat,udp,v6,fc}` chains, fail-closed + IPv6/QUIC block); upgraded `hev-socks5-tproxy` to reassemble multi-segment post-quantum (`X25519MLKEM768`) TLS `ClientHello` records up to 8 KB and forward domain targets via `SOCKS5 ATYP=0x03` / `HTTP CONNECT <domain>:443` (eliminating `403 Forbidden: <ip>:443 is ban` and `ERR_SSL_PROTOCOL_ERROR` on residential proxies with zero VPN icon/`tun0`).
- **RKP KeyMint 3.0 `3/3 MEETS_STRONG_INTEGRITY` & Identity Unification**: synchronized `ro.boot.vbmeta.digest == RootOfTrust.verifiedBootHash`, added `com.google.android.gsf` spoofing (`GSF_PREFIX`), injected 27 official Pixel Experience system features (`PIXEL_EXPERIENCE`, `PIXEL_2017..2026_MIDYEAR_EXPERIENCE`) scoped to Google/audit callers, and added `SubscriptionManager` + `Settings` telephony spoofing so `Settings -> About phone` displays active `SIM status` and `Phone number` even without a physical SIM card.
- **Official Dec 2026 Pixel-Props & Tensor G6 Catalog + `DarkLor.ProfileServer`**: expanded catalog to `4,122` devices (`60` audited official OTA/Pixel-Props records including Pixel 11 `cubs`/`grizzly`/`kodiak`/`yogi` on `CP4A.261205.008.B2`, `6.18` `spacecraft` kernel, `PowerVR DXT-48-1536`, `M90`), plus local `DarkLor.ProfileServer` (Bearer auth + SHA-256 manifest) for server-managed Catalog/PIF/Keybox sync.
- **Responsive Light Desktop UI & Full `VI ↔ EN` Localization**: refactored to 3 focused tabs (`Change Info`, `Backup & Restore`, `Settings & API`) with an always-visible Fleet grid, removed raw Keybox/Profile Server/Token inputs from end-user UI, removed duplicate SIM/Location/Battery action buttons (kept in right-click context menu), added dedicated **`Change + Factory`** button, natural live Change lifecycle messages (`Booting (Xs)...` → `Device online, preparing...` → `Ready`), Telex-tolerant Vietnamese filter search, and authentic uppercase OEM factory serials.
- **Always-On Screen, No Lockscreen & Auto-Rotate OFF by Default**: baked `screen_off_timeout=2147483647`, lockscreen disabled, and `accelerometer_rotation=0` into ROM defaults.
- **Verified `DLBKV1` Streaming Backup/Restore**: atomic SHA-256 verified archive transfer over daemon RPC (`BACKUP_STREAM` / `RESTORE_STREAM`), POSIX-only daemon implementation (`-fno-exceptions` safe).

### Verified on Physical `SM-G965N` (`darklor.20261214.0754`)
- **Automated Test Gates**: `131/131` Host Release xUnit · `58/58` ROM pytest · `6/6` Daemon CTest (`-Wall -Wextra -Werror`) — **100% PASS**.
- **Hardware Gates**: Odin3 AP flash (`succeed 1 / failed 0`), Pure Zero-ADB (`adbd_running=false`), native `SET_PROXY` over US residential SOCKS5 (`ok=true, rules=36`, GSF Checkin `Succeeded`), Play Integrity API Checker **`3/3` ALL GREEN (`MEETS_BASIC_INTEGRITY`, `MEETS_DEVICE_INTEGRITY`, `MEETS_STRONG_INTEGRITY`)**, `Settings -> About phone` active `SIM status` & `Phone number`, `20` Pixel/Google Experience features active with `0` Lineage features and `0` S9+/DarkLor leaks.

### Known Beta Limitations
- **Full App+Data Backup (`appdata.tar.gz`)**: `darklord` SELinux policy (`packages_list_file` / `app_data_file`) currently restricts reading `/data/system/packages.list` in Enforcing mode, so `BACKUP_STREAM` backs up device identity + PIF + keybox archives cleanly; full `/data/user/0` app-data inclusion is scheduled for `v0.9.0-beta.2`.
- **`ActivityManager.getMemoryInfo()` RAM display**: `/proc/meminfo` and `do_sysinfo()` spoof target RAM for app UIDs, while `DevCheck` reads `ActivityManager.getMemoryInfo()` via `system_server` (UID 1000) and still shows physical `5.90 GB`; Framework-layer `ActivityManager` hook is scheduled for `v0.9.0-beta.2`.
- **Android 14–17 `SDK_INT` on Android 13 base**: `upward_safe` keeps `Build.VERSION.SDK_INT=33` globally to avoid `NoSuchMethodError` crashes on Android 13 `framework.jar` (use `strict_match` with Android 13 profiles for 1:1 `RELEASE`/`SDK_INT` parity, or per-package `BUILD_JAVA_SDK_ALLOWLIST`).

---

## [Unreleased] — Keyboxless `MEETS_BASIC_INTEGRITY` PASS, custom-ROM prop hiding & `CLEAR_KEYBOX` (`darklor.20261213.0513`)

### Added & Fixed (`a419866`, `60217bb`)
- **Keyboxless `spoofVendingSdk=32` (`a419866`, `60217bb`)**: pinned `com.android.vending` / `com.android.vending:*` strictly to `Build.VERSION.SDK_INT = 32` / `ro.build.version.sdk = "32"` (matching live `Phonesky 54.9.11-31`'s `minSdk=32`) in both `DarkLorProfileCache.java` and `bionic/0001` whenever `/cache/darklor/keybox.xml` is absent (or `spoofVendingSdk=true` in `pif.json`), routing Play Integrity to `<A13` legacy DroidGuard evaluation while automatically lifting back to `SDK_INT=33` + KeyMint 3.0 signer when a valid `keybox.xml` is installed; added optional `spoofVendingFinger` support.
- **Custom-ROM & DarkLor prop hiding (`60217bb`)**: hid `ro.lineage.*`, `persist.lineage.*`, `ro.lineagelegal.*`, `init.svc.darklor*`, `init.svc_debug_pid.darklor*`, and `ro.darklor.*` across `__system_property_{find,get,read,read_callback,foreach}` strictly for `uid >= 10000`, and added `vendor_dlkm.` to `kDarklorPartitions` in `bionic/0001`.
- **`CLEAR_KEYBOX` RPC (`60217bb`)**: idempotent unlink of `/cache/darklor/keybox.xml` + directory `fsync` in `darklord` (`rpc_protocol.cpp`) with unit test coverage.

### Verified on Physical SM-G965N (`<sm-g965n-serial>`, `darklor.20261213.0513`)
- **Play Integrity WITH ZERO KEYBOX (`keybox_present=false`, Xiaomi 15 `24129PN74G`, live Pixel Beta `pif.json`)**: **PASS** `deviceRecognitionVerdict=["MEETS_BASIC_INTEGRITY"]`, `appRecognitionVerdict="PLAY_RECOGNIZED"`, `playProtectVerdict="NO_ISSUES"`, `deviceActivityLevel="LEVEL_1"`, `deviceAttributes={"sdkVersion":32}`; `0` Play Store crashes, `0` `ErrorCode(-1000)`, `0` `keystore`/`darklord`/`cache_file` AVCs.
- **Automated suites**: `pytest` **60/60**, `dotnet test host/DarkLorChanger.sln` **72/72**, VPS daemon `CTest` (`-Werror`) **5/5**, `host/Assets/flash/SHA256SUMS.txt` **11/11** (`AP_DarkLor.tar` `8adb8309...c34f9`).

---

## [Unreleased] — Fail-open proxy fix, Xiaomi 15 live gate & Rootless RKP KeyMint 3.0 keybox signer (`darklor.20261213.0423`)

### Fixed (`33e91a0..15ba70f`)
- **Play Store / GMS internet unblock (`33e91a0`)**: changed `rom/vendor/darklor/init/darklor_failclosed.sh` default to `fail_closed=0` (only arms `DARKLOR_FAILCLOSED` when `/cache/darklor/proxy.conf` exists with a non-empty `host=` and `fail_closed=1`), defaulted `CLEAR_PROXY` to `keep_fail_closed=false`, and unlinked `proxy.conf` in `TproxyManager::Clear()`. Play Store & GMS Checkin now succeed immediately after clean reboot with 0 `ECONNREFUSED`.
- **Verified-boot props & DroidGuard PIF isolation (`616a334`, `57d5178`, `e1e734f`, `e1c8f95`)**: populated missing `ro.boot.flash.locked=1`, `ro.boot.vbmeta.device_state=locked`, `ro.boot.veritymode=enforcing`, `ro.boot.warranty_bit=0`, `ro.warranty_bit=0`, `ro.is_ever_orange=0` in `system_core/0001`; overrode all 8 verified-boot props (incl. `ro.boot.verifiedbootstate=green`) for `uid >= 10000` in `bionic/0001` and tightened constructor guard to `getuid() != 0` (0 shell `cache_file` AVCs); isolated both Java `DarkLorProfileCache` and native `bionic/0001` inside `com.google.android.gms.unstable` to `/cache/darklor/pif.json` (with full uppercase/lowercase/camelCase parity) or certified stock fallback (never synthetic profile fingerprints) + added `AndroidKeyStoreSpi.engineGetCertificateChain` PIF fallback hook when `keybox.xml` is absent.
- **Rootless RKP KeyMint 3.0 `keybox.xml` X.509 Attestation Signer (`57d5178`, `e1e734f`, `806c856`, `e1c8f95`, `15ba70f`)**: implemented BoringSSL + `libkeystore2_crypto` X.509 leaf signing in `keystore2/src/km_compat/km_compat.cpp` + `darklor_keybox.h` keeping real Trustonic TEE keypairs (`exportKey`) while signing canonical KeyMint 3.0 (`300/300` on RKP `1.3.6.1.4.1.11129.2.1.30`/`Droid CA*`, matching `O=TEE`/`O=StrongBox`, `CN=Android Keystore Key`, clamped `cert0` validity window, aligned fresh `osPatchLevel`/`vendorPatchLevel`/`bootPatchLevel`, and `attestationApplicationId`); removed `/proc/<pid>/cmdline` AVC path in `darklor_attest.rs`.

### Verified on Physical SM-G965N (`<sm-g965n-serial>`, `darklor.20261213.0423`)
- **Automated tests**: `pytest` **58/58**, `dotnet test host/DarkLorChanger.sln` **72/72**, `host/Assets/flash/SHA256SUMS.txt` **11/11** (`AP_DarkLor.tar` `353c992f...3213b`).
- **Live Xiaomi 15 Global (`24129PN74G`)**: 43s reboot (`OperationOutcome.Verified`), 5-layer `RUN_SELF_AUDIT` (`Qualcomm sun`, `Adreno (TM) 830` GL+Vulkan, `Android 15`), `Settings -> About phone` verified, `persist.sys.locale=en-US`, Play Store & Checkin live post-reboot, **0** `keystore`/`darklord`/`shell` AVCs, **0** `ErrorCode(-1000)`, **0** VINTF warnings.
- **Live RKP KeyMint 3.0 proof**: `Finsky` logged `Integrity key attestation record generated successfully.` (`rkp=1 attest_ver=300 km_ver=300 sec_lvl=1 aaid_len=69/101 chain_len=5`), and flipping `pif.json` `osVersion` `150000 -> 130000` flipped Google's signed Play Integrity JSON `deviceAttributes.sdkVersion` `35 -> 33` (confirming Google's backend verified & parsed our leaf cert chain; public Telegram `<public-rkp-keybox.xml>` returned `0/3`, consistent with server-side soft-revocation + `Accounts: 0` + no certified A13+ `pif.json`).

---

## [Unreleased] — Hardware-verified Change fix, BiTGApps v5.1, VINTF clean & 5-layer audit (`darklor.20261213.0201`)

### Fixed (Live Hardware Gate Remediation — `2f4200a..770a22a`)
- **5 P0 boot-killers eliminated (`2f4200a`, `5feb6c1`)**: moved `ro.product.board`, `ro.board.platform`, `ro.build.version.security_patch`, `ro.vendor.build.security_patch`, and 7-partition `ro.*build.version.release*` out of global `init` (`system_core/0001`) into per-UID `bionic/0001` (protecting Exynos 9810 `*.exynos9810.so` HALs and Trustonic MDFPP Keymaster 3.0 / `vold` FBE anti-rollback); added `ro.hardware.gralloc=exynos9810` (`device_samsung_exynos9810-common/0001`) for in-process `graphics.mapper@2.1`; exempted system/platform apps (`SystemUI`) from `ComputerEngine` `org.lineageos.*` filtering (`frameworks_base/0004`); prevented Zygote/`system_server`/system apps from lowering `Build.VERSION.SDK_INT` (`frameworks_base/0001`).
- **Silenced `"internal problem"` VINTF modal permanently (`e9f13ee`)**: enabled `CONFIG_NET_CLS_BPF=y` in `kernel_samsung_exynos9810/0003` -> `checkvintf --check-compat` returns `COMPATIBLE (rc=0)` and live `logcat` reports 0 `VintfObject` / `ActivityTaskManager` warnings.
- **Settings -> About phone spoofing (`f08926e`, `e9f13ee`)**: enabled `Build.*` (`RELEASE`, `RELEASE_OR_PREVIEW_DISPLAY`, `SECURITY_PATCH`, `MODEL`, `HARDWARE`, `BOARD`, `DISPLAY`, `FINGERPRINT`) and `bionic/0001` per-process props (with Zygote pre-init guard) for `com.android.settings` while keeping `SDK_INT=33` pinned inside Settings.
- **UI language preserved (`e9f13ee`)**: removed `persist.sys.locale` mutation from `rpc_protocol.cpp` so Changes keep the user's system UI language untouched.
- **BiTGApps v5.1 baked into `/system/priv-app/` (`ebd5c9d..770a22a`)**: out-of-git staging via `rom/scripts/stage_gapps.sh` + `darklor.mk` (`LOCAL_REPLACE_PREBUILT_APK_INSTALLED` + `PRESIGNED` preserving Google v3/v3.1 signatures; 0 forbidden/overlay files; Play Store + GMS + GSF running out of the box).
- **Hardened unprivileged 5-layer `AuditCollector` & reboot-safe `AdbProcessTransport` (`e9f13ee`, `9b1115d`)**: `AuditCollector` + JNI `nativeGetProp`/GLES/Vulkan/Widevine probes survive Android 13 permission boundaries cleanly; `AdbProcessTransport.WaitForRebootAsync` handles USB drop, verifies `boot_id` rotation, and waits for `sys.boot_completed=1` + `init.svc.darklord=running`.

### Verified on Physical SM-G965N (`<sm-g965n-serial>`, `darklor.20261213.0201`)
- **Automated tests**: `pytest` **55/55**, `dotnet test host/DarkLorChanger.sln` **72/72**, live `dotnet test host/DarkLor.DeviceTests` **1/1 PASSED [48s]**, VPS daemon `CTest` **5/5** (`-Werror`), VPS `secilc` `rc=0`, Release host republished to `host/dist/win-x64/`.
- **Live Changes (5/5 consecutive passes, 0 bootloops, 0 VINTF dialogs, 0 `darklord` AVCs)**: verified both `UpwardSafe` (OPPO CPH2519 A15, `SDK=33`, `release=15`) and `DownwardFull` (Samsung SM-A135M A12 DE, `SDK=31`, `release=12`, `persist.sys.locale=en-US` preserved); both `RUN_SELF_AUDIT` reports schema-validated with all 5 layers rotating cleanly (`cpuinfo`, `boot_id`, `Build.*`, `GL`/`Vulkan` without Mali-G72 leak, `Widevine`, `Telephony` `SIM_STATE_READY`, `35 sensors`, `can_read_darklor_cache=false`, `adb_enabled_visible=0`).
- **Settings -> About phone**: visually confirmed spoofed Model (`CPH2519`), Android version (`15`), Security update (`February 1, 2025`), Vendor security patch (`February 1, 2025`), Build number (`release-keys`), English UI, and 0 VINTF dialog.

---

## [Unreleased] — Change-bootloop remediation & signed 4-partition ROM (`darklor.20261212.1150`)

### Fixed (ROM — RC-1 through RC-5, RC-7)
- **RC-1 (`init` / `bionic` / `exynos9810-common`)**: Stopped overwriting global `ro.hardware` in `init` (which broke `init.${ro.hardware}.rc`, `fstab.${ro.hardware}`, and `libhardware`); moved `ro.hardware`, `ro.boot.hardware`, `ro.boot.serialno`, and downward/allowlisted `ro.build.version.sdk` spoofing strictly to per-UID `bionic` (`UID >= 10000`), expanded `init` overlay to all 7 partition scopes, and pinned `/vendor/etc/fstab.samsungexynos9810` + `${ro.boot.serialno}` in USB configfs.
- **RC-2 (`darklord` wipe engine & SELinux)**: Removed destructive `rm -rf /data/{user,user_de,data,app,vendor,property}/*` wildcard and `::system()` calls; implemented POSIX `wipe_engine` (`pm clear`/`pm uninstall` via `fork`/`execv` + `setpgid` timeout), `init` `do_darklor_pending_wipe` (`on post-fs-data`), race-free `keystore2` marker wipe (`/cache/darklor/ks/pending_wipe`), `/cache` DAC `0771` + `0644` readable files, `binder_call(system_server, darklord)`, and `system_server darklord:fifo_file { getattr write }` (`secilc rc=0`, 0 `neverallow` violations).
- **RC-4 (Zygote preload & GPU/Vulkan)**: Wired `ZygoteInit.preload()` to preload `DarkLorProfileCache` + `pif.json` before privilege drop (zero `untrusted_app` reads of `/cache/darklor/*`), preloaded `darklor_gpu` + `libvulkan` globals in Zygote with page-isolated `mprotect`, intercepted `vkGetPhysicalDeviceProperties`, `vkGetPhysicalDeviceProperties2`, and `vkGetPhysicalDeviceProperties2KHR` in `vulkan::api::GetInstanceProcAddr` (closing Mali-G72 leak), and added `cache_file:dir search` for coredomain privileged readers.
- **RC-5 (Layer 4 real hooks)**: Replaced no-op stubs with real hooks in Telephony (`PhoneSubInfoController`, `SubscriptionController`, `TelephonyManager`, `ServiceState`, `EuiccManager`), Location/GNSS (`LocationManagerService`, `LocationProviderManager`, `GnssStatusProvider`), Sensors (`Sensor`, `SystemSensorManager`), PackageManager (`ComputerEngine`, `PackageManagerService`), SettingsProvider (`0002` repaired with `Binder.getCallingUid()`), and added Android 13 APEX patches for `packages/modules/Wifi` and `packages/modules/Bluetooth`.
- **RC-7 (VPS build pipeline & packaging)**: Updated `rom/scripts/{apply_patches.sh,revert_patches.sh,build_vps.sh}` for all 19 patches across 13 repos + matching 4-partition Odin tars (`boot.tar`, `recovery.tar`, `system.tar`, `vendor.tar`, `AP_DarkLor.tar`) + `darklor-20.0-star2lte-signed.zip`; fixed `audit-app` NDK `sdk_version: "29"` / `libmediandk`, `keystore2` patch hunk count, and `ServiceState` `@hide` javadoc for `veridex`.

### Fixed (Daemon & Windows `.NET 10` Host — RC-6 & Stabilization T1/T2/T4)
- **Daemon operational handlers**: Wired real `SET_PROXY`/`CLEAR_PROXY` (`hev-socks5-tproxy` + `iptables`/`ip6tables` TPROXY via `fork`/`execv`), atomic `0644` `HOT_UPDATE_SIM`/`HOT_UPDATE_LOCATION`/`SET_BATTERY`, real `RUN_SELF_AUDIT` (`com.darklor.audit/.AuditReceiver`), and `STATUS` identity readback fields (`profile_id`, `model`, `brand`, `fingerprint`, `proxy_active`, `keybox_present`, `pif_present`).
- **T1 Fail-closed Backup/Restore**: `BACKUP_STREAM` and `RESTORE_STREAM` explicitly return `BACKUP_UNAVAILABLE`/`RESTORE_UNAVAILABLE`; host rejects 0-byte, truncated, or unverified streams, preserves existing archive hashes without `.part` leftovers, and aborts `/backup?then_change=true` with 0 change commands.
- **T2 Hardware Test Isolation**: Moved `LiveChangeTest` and `KvDumpTest` out of `host/DarkLor.Tests` into standalone `host/DarkLor.DeviceTests` outside `DarkLorChanger.sln`; default `dotnet test` touches zero ADB devices or secret files.
- **T4 Honest `OperationOutcome` & Real UI/API Change**: Added `OperationOutcome` (`Accepted`, `Unverified`, `Verified`, `Failed`) across `DeviceBackend`, `DarkLorApiServer`, and WinForms tabs (no auto-retry on write timeout; UI shows `Chưa xác minh` / `Unverified` until post-reboot readback matches); replaced hardcoded `ProfileV1.CreateSample()` in `DevicesChangeTab` with `ProfileCoherenceGenerator.Generate`, added `sdk_mode` propagation to `/change`, and added `LOCATION_TIMEZONE`/`LOCATION_LOCALE` + snake_case `BUILD_SDK_SPOOF_MODE` to `ProfileKvEncoder`.

### Verified
- Host `.NET 10`: `dotnet test host/DarkLorChanger.sln` **64/64 passed**; `DarkLor.UI` + `DarkLor.Api` Release build & `win-x64` publish 0 warnings, 0 errors.
- Python suite: `pytest` **49/49 passed**.
- Daemon C++ suite on VPS: `CTest` (`-Wall -Wextra -Werror`) **5/5 passed**; `m4` + `checkpolicy` + `secilc` `rc=0`.
- Signed 4-partition ROM build `darklor.20261212.1150` (`user`/`release-keys`, matching `SYSTEM`/`VENDOR` date `Sat Dec 12 11:50:21 UTC 2026`): 11/11 artifacts downloaded to `host/Assets/flash/` and verified SHA-256 byte-for-byte. **Pending: physical SM-G965N Odin flash + 3x consecutive Change hardware gate.**

---

## [Unreleased] — on-device validation (in progress)

### Build complete (2026-12-11)
- Full ROM build green: `#### build completed successfully ####` — boot.img, recovery.img, system.img (1.67 GB), vendor.img all production-signed with private release-keys.
- 16 build-blocking issues fixed: sepolicy types/attrs/neverallows (8), framework Java visibility/inner-class/super-first (4), daemon bionic compile (3), rust let-else (1), git-lfs webview prebuilts (1), key password re-encoding (1).
- Images downloaded to host; flashing SM-G965N via heimdall Download Mode is next.

### On-device validation progress (2026-12-12)
- SM-G965N flashed via Odin3 — boot+recovery+system+vendor all green
- LineageOS 20 boots on hardware; `darklord` daemon runs persistent with HMAC-auth RPC handshake verified end-to-end (AUTH_CHALLENGE/VERIFY/STATUS)
- `/change` end-to-end accepted: coherent profile generated host-side, APPLY_AND_REBOOT wipe plan accepted by daemon (planned_actions:19)
- `SET_PROFILE`/`APPLY_AND_REBOOT` write `/cache/darklor/profile.{json,kv}` confirmed (`profile_loaded: true`)
- Daemon triggers reboot via sys.powerctl (powerctl_prop sepolicy)
- Profile identity does NOT yet apply: init property overlay timing fixed via first_stage_mount for /cache; daemon `--early-init` kernel-state push implemented; wipe FBE-corruption fixed by gating keystore master-key deletion to deep wipe only

### On-device validation state (2026-12-12, end of session)

**Working on hardware (verified on SM-G965N):**
- Full ROM build green, release-keys signed (dev-keys tag, clean `darklor.20261211.1` incremental — no more test-keys "internal problem" dialog)
- Odin flash flow proven end-to-end (boot/recovery/system/vendor sparse tars)
- `darklord` daemon runs persistent, HMAC-authenticated RPC verified live: AUTH_CHALLENGE/VERIFY/STATUS/SET_PROFILE/APPLY_AND_REBOOT
- `/change` end-to-end accepted: coherent profile generated host-side, written to `/cache/darklor/profile.{json,kv}` (`profile_loaded: true`), daemon wipe plan executes, device auto-reboots
- Kernel driver `/dev/darklor_ctl` present (`CONFIG_DARKLOR_STEALTH=y`); daemon `--early-init` kernel-state push implemented
- `sys.powerctl` reboot works (powerctl_prop sepolicy); `EARLY_INIT` diagnostic RPC command exists

**NOT working / open issues (root causes identified):**
1. **Identity does not apply after change**: early-init kernel push reports `pushed: false`; init property overlay timing unproven. `/proc/cmdline`, cpuinfo, boot_id, wlan MAC stay stock.
2. **Profile does not survive format**: recovery `--wipe_data` formats `/cache` too, deleting `/cache/darklor/profile.kv`. In-place wipe alternative loses FBE master key (`/data/misc`) → "Can't load Android system" recovery loop. Correct flow (preserving `/data/misc` crypto context) implemented but NOT yet validated on-device.
3. **No GApps/GMS**: LineageOS base is bare; Play Integrity/PIF chain cannot function without GMS. BiTGApps zip extracted from MiChanger bundle at `host/Assets/flash/gapps_s9.zip` — needs recovery sideload (independent, untested).
4. Props overlay (`DarklorOverlayProfileProperties`) correctness unverified even with first_stage_mount cache.
5. RESOLVED: `pushed: false` root cause identified — ioctl number was 0x46b44401 (computed for a 1716-byte struct) but the kernel uapi struct is 1720 bytes, so the correct value is 0x46b84401. ENOTTY all along. Per-stage EARLY_INIT diagnostic (open_kv/read_kv/parse_kv/open_ctl/ioctl_e<N>) now reports `stage: ok, pushed: true` on-device.

**Build/test state**: host suite 44/44 green incl. live on-device tests; ROM boots clean; recovery format-data required after flashes due to crypto mismatch cycles.

---

## [0.2.0] — 2026-12-11 — host feature-complete, ROM compile-clean

### Added (host)
- **Live HTTP API** — all MiChanger-compat endpoints (`/test`, `/change`, `/changesimonly`, `/changelocationonly`, `/backuponly`, `/backup`, `/restore`, `/getlist`, `/setproxy`, `/clearproxy`, `/setsocks`, `/clearsocks`, `/getcarrier`, `/installapp`, `/updateintegrityfix`) plus DarkLor extensions (`/status`, `/wipe`, `/audit`, `/setkeybox`, `/setpif`, `/setbattery`) now drive the real daemon RPC wire instead of canned stubs.
- **`DeviceBackend`** — serial → adb transport → HMAC-authenticated `DarkLorRpcClient` resolution with a per-device write mutex (`DeviceJobCoordinator`).
- **`BackupManager` device integration** — `BACKUP_STREAM` pulled into atomic `.part → .tar.zst` archives with real `meta.json`; `RESTORE_STREAM` pushed back; legacy `mi_info.json` archives rejected.
- **UI wiring** — every tab button now invokes live services via the `HostServices` composition root: device scan grid, Change with sdk/wipe mode, Backup/Restore, APK/XAPK install, script runner, self-audit, keybox/PIF loader, API server start/stop. Graceful read-only mode without a configured secret.
- **Geo enrichment** — `/change?proxy=…` probes the proxy exit IP and rewrites profile location/timezone to match, so GPS doesn't contradict the network egress country.
- **`PickCarrierByName`** carrier catalog lookup; `filter_carrier`/`custom_carrier` MiChanger formats parsed.
- Wire-harness tests: mock daemon speaks the real flat wire protocol; API + backup + UI wiring proven end-to-end in tests (44/44 green).

### Changed (host)
- **API default port 8899** per spec (was 8080).
- `AdbProcessTransport` resolves `Assets/adb.exe` relative to the exe (published layout) with repo-walk + PATH fallback.
- Installer success detection now requires literal `Success` in adb output — ambiguous output no longer counts as success.

### Fixed (host) — final-review fix pass
- **Wire contract alignment**: daemon `ParseStringMap` only reads flat `"key":"value"` pairs — RPC payloads rewritten flat; `profile_kv` + `profile_json` now actually sent on `SET_PROFILE`/`APPLY_AND_REBOOT`; all 14 daemon commands implemented.
- **profile.kv encoder** rewritten to the exact key names ROM patches consume (`BUILD_*`, `HARDWARE_*`, `NETWORK_*`, `LOCATION_*`, `TELEPHONY_<UPPER>`, `BATTERY_*`, `IDENTIFIERS_*`, `META_*`) — previously emitted wrong `HW_`/`TEL_`/`LOC_`/`NET_` prefixes nothing read.
- Backup body streaming in bounded chunks (was full-buffer RAM copy with int overflow).
- `ApplyAndReboot` no longer swallows daemon `ERR_*` responses (only transport errors tolerated); socket forward properly torn down before the reboot wait and re-authenticated after.
- `DeviceManager.ScanDevicesAsync` actually parses `adb devices` (returned empty list).
- `ProfileValidator` now gates every write path.
- Proxy probe performs real SOCKS5/HTTP-CONNECT handshakes to resolve exit IP/geo.
- Profile generator: real per-brand TAC table, geo→lat/lon/timezone/locale table, ICCID = `89`+MCCMNC+Luhn.

### Fixed (ROM)
- **daemon compiles on bionic**: `-fexceptions` + `libbase` in Android.bp; dropped `std::filesystem` (missing from bionic libc++) for POSIX `dirname`/`access`; sign-compare fix for `std::span::size_type`.
- **audit-app jni_libs**: `libdarklor_audit_probe` now builds with an sdk variant (`sdk_version 29`, `c++_static`, `jni_headers`) and links `libmediandk` instead of platform-only `libmediadrm`.
- **frameworks_native patch**: `extern "C"` on `darklor_gl_string` / `darklor_vulkan_override_props` declarations + definitions — C callers in libGLESv2/libvulkan hit mangled symbols otherwise.
- **Widevine UUID** in `AuditCollector.java` corrected to the real scheme UUID (`edef8ba9-79d6-4ace-a3c8-27dcd51d21ed`) — was a 17-digit hex literal that didn't even compile.
- **flash script rewritten for heimdall** — SM-G965N has no fastboot mode; flash flow is Download Mode → `heimdall flash --RECOVERY/--BOOT` → recovery `adb sideload` of the signed zip, gated on `flash.locked=0` and G965N bootloader+baseband.

### Security
- `host/appsettings.local.json` (live daemon HMAC secret) gitignored; never commit secrets.

---

## [0.1.0] — 2026-12-10/11 — MVP implementation (spec complete)

### Added (ROM, 10/10 plan tasks)
- **Shared contracts** — `profile-v1.schema.json`, `rpc-v1.md`, device/carrier catalogs.
- **`darklord` daemon** — profile.kv SHA-256 codec + atomic writer; HMAC-SHA256 challenge/response RPC framing with peer-credential guard; wipe engine, TPROXY manager, tar+zstd backup stream.
- **Vendor overlay** — `init.darklor.rc`, fail-closed proxy script, strict SELinux policy (`darklord` domain, socket + data file labels, neverallow rules for app domains).
- **Layer 1/2 patchsets** — kernel 4.9.118 `/dev/darklor_ctl` driver (RCU-protected kstate, `/proc/misc` hidden from apps), cpuinfo/cmdline/uname/boot_id/wlan-mac/battery hooks; early-init property overlay, fstab fallback, bionic per-UID SDK callback, USB-configfs serial pinning.
- **Layer 3 patchsets** — zygote EGL/GLES/Vulkan preload spoofing, deterministic Widevine device-unique-id rotation, Keystore2 StrongBox keybox hook.
- **Layer 4 patchsets** — framework profile cache, telephony SIM/CellInfo synthesis, location micro-drift, wifi/BT names+MACs, SSAID per-package HMAC, sensor vendor strings, package hiding.
- **`DarkLorAudit`** — unprivileged verification app probing all 5 layers as `untrusted_app` and reporting the pass/fail matrix.
- **VPS pipeline** — verified LineageOS 20.0 star2lte local manifest, patch apply/revert scripts, signed build pipeline, flash runbook.
- Validation: `repo sync` + `git apply --check` for all patchsets; `mka bootimage` green; 26 pytest + 4 ctest green.

### Added (host, 8/8 plan tasks)
- .NET 10 solution: `DarkLor.Core` (models, coherent profile generator/validator/kv-encoder, RPC client, device manager/coordinator, proxy probe, backup manager, audit comparator, PIF catalog), `DarkLor.Api` (localhost HTTP API superset), `DarkLor.Scrcpy` (embedded viewer, v2+ wire, FFmpeg software decode), `DarkLor.UI` (5-tab vi-VN/en-US WinForms), `DarkLor.Tests` (xunit + mock daemon harness).
- MiChanger device/carrier catalogs imported and expanded with GPU/SoC/sensor/locale metadata.

---

### Notes on versioning
- **0.x** — pre-production: validated on-device flashing and auditing are the gates to 1.0.
- **1.0 target** — first SM-G965N flashed, Change/Wipe ≤ 30 s, 5-layer audit green, 48-hour stability soak.
