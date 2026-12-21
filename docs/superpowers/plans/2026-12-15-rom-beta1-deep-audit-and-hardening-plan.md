# DarkLor-Changer ROM & Host Deep Audit + Beta Hardening Implementation Plan

Date: 2026-12-15
Target Hardware: Samsung Galaxy S9+ (`SM-G965N` / `star2lte`, Exynos 9810, LineageOS 20 / Android 13)
Full Artifact Mirror: `rom_beta1_deep_audit_and_plan.md`

## Execution Workstreams (Non-Overlapping File Ownership for `/swarm` or Staged Execution)

1. **WS1 (`host-algorithms-contract`)** — `host/DarkLor.Core/**`, `shared/catalogs/carriers.json`, `shared/schema/profile-v1.schema.json`:
   - ITU-T E.118 `CarrierIinTable` ICCID generator (`89 + E.164 CC + IIN` + 19/20-digit Luhn mod-10; strip `"262n/a"` carrier rows).
   - E.164 `MobileNumberPlan` per country/carrier (valid US vs CA NANP NPAs, VN 9-digit carrier NDCs for Viettel/Vina/Mobi/Wintel, 35+ countries + 217 dialing codes).
   - Authentic OEM `MakeHardwareSerial` (`[0-9a-f]{8}` Qualcomm / 12-16 factory MTK for Xiaomi/Redmi/POCO/Oplus/vivo; 16-char Huawei/HONOR; per-codename Foxconn/Compal SKU + `00xxxxx` for Pixel; region-matched Samsung plant code clamped `<= OTA DateUtc`).
   - Per-model/all-brand GSMA 8-digit TAC table (0 `"35123456"` fallbacks), Dual-SIM `Imei1` (`TELEPHONY_IMEI1`), `ImeiSv` (`01..18`), length-checked `ProfileValidator.LuhnValid`.
   - Real IEEE OUI tables (`WifiMac` UAA, paired `BtMac` UAA, router OUI `WifiBssid` + localized SSID pool replacing `"HomeWifi"`).
   - Inland-safe `GeoTable` + AOSP `CarrierId` table + regional LTE/NR `EARFCN` + emit all 17 missing `ProfileKvEncoder` keys + fix 10x `BATTERY_DRAIN_DECIPCT_HOUR` unit bug + default `CatalogRepository` to audited non-synthetic profiles.

2. **WS2 (`kernel-vfs-stealth`)** — `rom/patches/kernel_samsung_exynos9810/**`, `rom/vendor/darklor/daemon/src/early_init.cpp`, `rom/scripts/apply_patches.sh`:
   - `cpufreq` sysfs hooks (`cpuinfo_max_freq`, `scaling_cur_freq`, `scaling_max_freq`, `scaling_available_frequencies`, `scaling_driver`).
   - ARM64 `MIDR_EL1` / `REVIDR_EL1` trap emulation (`arch/arm64/kernel/cpufeature.c`) + `/proc/cpuinfo` `for_each_present_cpu`, 64-bit `model name` suppression, SoC-matched `BogoMIPS`.
   - `kernel/utsname_sysctl.c` (`/proc/sys/kernel/{osrelease,version}`), Clang GKI `/proc/version` banner, 65-byte NUL-safe `uname`, stack-local `boot_id` buffer, clean git commit / `LOCALVERSION=""` removing `-dirty`.
   - Proportional `MemFree`/`MemAvailable` in `fs/proc/meminfo.c` + bidirectional `do_sysinfo()` + `vfs_statfs` `/data` capacity scaling (`128/256/512 GB`) & `F2FS_SUPER_MAGIC`.
   - VFS `-ENOENT` stealth for `(uid % 100000) >= 10000` on `/cache/darklor`, `/dev/darklor_ctl`, `/dev/socket/darklord`, `/sys/class/misc/darklor_ctl`, `/sys/kernel/gpu/*`; hide `mali0`/`tzdev`/`umts_*` in `/proc/misc`, `KLUCG4J1ED` in `scsi_sysfs`, `sec_touchscreen` in `/proc/bus/input/devices`, `/efs` in `/proc/mounts`, `rndis0` in netdev/rtnetlink, and `:41935/:41936/:12345` in `/proc/net/{tcp,udp}*`.

3. **WS3 (`init-bionic-props`)** — `rom/patches/system_core/0001*`, `rom/patches/bionic/0001*`:
   - Return `ro.build.selinux="1"` and `ro.boot.selinux="enforcing"` (fixing DevInfo `SELinux: Permissive`).
   - Coherent `pif_split` identity in `com.google.android.gms.unstable` (align `ro.boot.serialno`, `ro.serialno`, `ro.hardware`, `ro.product.board`, `ro.board.platform`, `ro.soc.*` to `pif.json` Pixel hardware and keep `sys.usb.{config,state}="mtp"`).
   - Kernel snapshot fallback in Bionic when `g_darklor_prop_state.loaded == false` so `execve("getprop")` child processes remain 100% spoofed.
   - Multi-user `(uid % 100000) >= 10000 || uid == 1053` (`webview_zygote`) check, SHA-256 `profile.kv` check in Bionic, and full coverage of `ro.build.PDA`, `ro.boot.bootdevice`, `sys.usb.controller`, `ro.build.user`, `ro.product.marketname`, `ro.product.locale`, `gsm.network.type`, `ro.product.cpu.abilist*`, `ro.crypto.*`, `system_dlkm.`/`odm_dlkm.`.

4. **WS4 (`native-gpu-media`)** — `rom/patches/frameworks_native/**`, `rom/patches/frameworks_av/**`:
   - Zygote constructor preload for Widevine `META_WIDEVINE_SEED` in `libmediadrm.so` (eliminating runtime `open("/cache/darklor/profile.kv")` SELinux `EACCES` fail-open!) + `getPropertyStringInternal` hooks for `systemId`, `securityLevel` (`L1`), `version`, `provisioningUniqueId`.
   - `GL_EXTENSIONS` / `glGetStringi` / `glGetIntegerv` / `GL_SHADING_LANGUAGE_VERSION` filtering (`GL_ARM_mali_*` stripped on Adreno/PowerVR; PowerVR `build 24.x@...` GLSL match).
   - Vulkan `pProperties->pNext` traversal (`VkPhysicalDeviceDriverProperties`, `VkPhysicalDeviceIDProperties` `deviceUUID`/`driverUUID`, `pipelineCacheUUID`, `apiVersion`).
   - SoC-aware `MediaCodec` aliasing (`c2.qti.*` vs `c2.google.*`/`c2.exynos.*` vs `c2.mtk.*`) + block direct `OMX.Exynos.*` instantiation on non-Samsung targets.

5. **WS5 (`framework-telephony-privacy`)** — `rom/patches/frameworks_base/**`, `rom/patches/frameworks_opt_telephony/**`, `rom/patches/packages_modules_Wifi/**`, `rom/patches/packages_modules_Bluetooth/**`:
   - Deduplicate `TelephonyManager.java` hunks from `frameworks_base/0003` into `0001`; fix `EuiccManager.isEnabled()`/`getEid()`.
   - Hook `ActivityManagerService.getMemoryInfo()` (`5.90 GB` fix) and `StorageStatsService`; move `System.setProperty("os.version", krel)` to top of `DarkLorProfileCache.configureProcess()`; clamp `DEVICE_INITIAL_SDK_INT <= SDK_INT`; spoof `MEDIA_PERFORMANCE_CLASS`.
   - Enforce stock Android `"02:00:00:00:00:00"` MAC redaction for unprivileged callers in `WifiInfo.getMacAddress()` & `BluetoothAdapter.getAddress()`, permission checks on `SSID`/`BSSID` & `SubscriptionManager.getPhoneNumber()`, `WifiInfo` PHY/frequency sync, `NetworkInterface` `rndis0` filter, and `LinkProperties` DNS spoof under TPROXY.
   - Hook `getPhoneCount()`/`getActiveModemCount()`, `getDeviceSoftwareVersion()`, `SubscriptionController` (override physical SIM + default subIds), `ServiceState.getNetworkRegistrationInfoList()`, `CellInfoNr`, `gservices` `android_id` (GSF ID), hide `SCREEN_OFF_TIMEOUT=2147483647`, hide `com.android.adbkeyboard` in `InputMethodManagerService`, spoof `InputDevice.getName()`, fix `Sensor` `TMD4906` Light/Proximity preservation & `MAX86915` HRM hiding across all targets, and wire uptime-based battery drain.

6. **WS6 (`keystore2-tproxy-backup`)** — `rom/patches/system_security_keystore2/**`, `rom/patches/system_core/0002*`, `rom/patches/device_samsung_exynos9810-common/0001*`, `rom/vendor/darklor/**`:
   - Keystore2 fail-closed on invalid/expired `keybox.xml`; RKP/`pif.json`-consistent ID attestation tag `717` (`MODEL`); OS-matched `attestationVersion` (`200` vs `300`); `FEATURE_STRONGBOX_KEYSTORE` + per-key `TEE`/`StrongBox` level; remove silent stale-patch rollforward desync; push kernel state on `darklord` startup & `SET_PROFILE`.
   - Intercept `netd` (`UID 0` / `AID_DNS 1051`) `UDP:53` & `TCP:53` in `oem_darklor_nat` (exempting `hev-socks5-tproxy` via dedicated GID/mark), block `DoT TCP:853`, support DoH/TCP-443 DNS fallback for HTTP proxies, firewall `uid 10000-99999` from `127.0.0.1:{41935,41936,12345}` & `10.99.0.0/16`, randomize per-boot USB `/30` subnet, deduplicate `init.darklor.rc` import, label `init.darklor.rc` & `darklor_*.sh` in `file_contexts`, `0600` `keybox.xml`.
   - Grant `darklord` `mlstrustedsubject` + `packages_list_file` + `app_data_file` SELinux rules; harden `backup_stream.cpp` (`am force-stop`, preserve `lib` symlink, `uid:(uid+10000)` cache GIDs, `uid:1078` external data, `restorecon -RDF /data/data/<pkg>`, strict exit-code check); fix `WIPE_CLEAN` execution, `adservices` GAID & `app_webview` wipe, and `pm list packages -3` auto-discovery on `factory_reset`.

7. **WS7 (`audit-v2-live-gate`)** — `rom/vendor/darklor/audit-app/**`, `rom/tests/**`, `host/DarkLor.Tests/**`:
   - Expand `DarkLorAudit` & `live_adversarial_gate.py` to test unprivileged 3P view across all 25 newly hardened surfaces, run full `pytest` + `ctest` + `dotnet test`, clean VPS ROM build (`0` `-dirty`), Odin3 flash, and live E2E verification on `SM-G965N`.
