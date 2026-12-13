# DarkLor-Changer — Change Bootloop & Identity Remediation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Eliminate the post-Change Recovery bootloop (`"Can't load Android system. Your data may be corrupt"`), make `APPLY_AND_REBOOT` boot cleanly with verified multi-layer identity changes on SM-G965N (`star2lte`), and replace remaining Layer 3/4/Host stubs with working implementations.

**Architecture:** Never mutate global `ro.hardware` in `init` (which breaks `system/core/rootdir/init.rc:10`, `init.samsungexynos9810.rc:852`, and `libhardware/hardware.c:60`); instead keep `ro.hardware=samsungexynos9810` for `init`/HALs and spoof `ro.hardware`/`ro.boot.hardware`/`ro.build.version.sdk` strictly for `UID >= 10000` in `bionic` + `Build.HARDWARE`. Rip out the destructive live-OS `rm -rf /data/{user,user_de,data,vendor,property,app}/*` wipe in `rpc_protocol.cpp` and replace it with safe targeted package/state cleanup + `sync()`. Wire Zygote pre-fork preloading for `DarkLorProfileCache` and `darklor_gpu` before dropping privileges, expand `DarklorOverlayProfileProperties` across all partition props, complete Layer 4 hooks, and fix Host UI/API profile generation + post-reboot verification.

**Tech Stack:** C++20 (`darklord`, `init`, `bionic`, `libGLESv2`/`libvulkan`), Linux 4.9.118 C (`exynos9810`), Android 13 Java (`frameworks/base`, `frameworks/opt/telephony`), SELinux TE, `.NET 10` (`DarkLor.Core`, `DarkLor.Api`, `DarkLor.UI`, `DarkLor.Tests`), Python `pytest` + CMake `ctest`, Odin/Heimdall + ADB.

**Spec:** [docs/superpowers/specs/2026-12-11-darklor-changer-design.md](file:///d:/GeminiWorkspaceNew/VPS_19_12/DarkLor-Changer/docs/superpowers/specs/2026-12-11-darklor-changer-design.md)

## Verified Root Causes (2026-12-12 Forensic Audit)

| ID | Severity | Exact Location | Proven Mechanism |
|---|---|---|---|
| **RC-1** | **P0 Boot-Killer** | `rom/patches/system_core/0001-init-early-profile-props-and-fstab-fallback.patch:255,265` + `system/core/rootdir/init.rc:10` + `init.samsungexynos9810.rc:852` | Once `/cache` mounted in first stage, `DarklorOverlayProfileProperties()` overwrote global `ro.hardware` to `BUILD_HARDWARE` then `HARDWARE_CPU_HARDWARE` (e.g. `"Qualcomm Technologies, Inc. SM8750"`). Immediately after, `init.rc:10` runs `import /vendor/etc/init/hw/init.${ro.hardware}.rc` and `init.samsungexynos9810.rc:852` runs `mount_all /vendor/etc/fstab.${ro.hardware}` -> file not found -> `/data` never mounts & HALs never load -> Recovery `"Can't load Android system. Your data may be corrupt"`. |
| **RC-2** | **P0 Boot-Killer** | `rom/vendor/darklor/daemon/src/rpc_protocol.cpp:513-531` | `APPLY_AND_REBOOT` runs live `rm -rf /data/user/* /data/user_de/* /data/data/* /data/app/* /data/vendor/* /data/property/*` with no `sync()`. Deleting `/data/user/0` and `/data/user_de/0` destroys FBE `fscrypt` user-0 directories and system provider state (`SettingsProvider`, `SystemUI`, `Phone`) while `/data/system/packages.xml` & `users/0.xml` remain -> `vold`/Framework crashloop -> RescueParty Recovery. Deleting `/data/vendor/*` breaks MobiCore TEE/RIL; deleting `/data/property/*` wipes persistent USB/ADB config. |
| **RC-3** | **P1 Props Incomplete** | `rom/patches/system_core/0001-init-early-profile-props-and-fstab-fallback.patch:248-282` | Only 17 top-level properties mapped; all partition-scoped props (`ro.product.{system,vendor,odm,product,system_ext,bootimage}.*`, `ro.{system,vendor,odm,product,system_ext,bootimage}.build.*`, `ro.build.id`, `ro.build.version.release_or_codename`, `ro.build.tags`, `ro.build.type`, `ro.build.flavor`, `ro.build.host`, `ro.build.date`, `ro.build.date.utc`, `gsm.version.baseband`, `ro.board.platform`, `ro.soc.*`) remain stock `samsung`/`star2lte`. |
| **RC-4** | **P1 Zygote & SELinux EACCES** | `frameworks/base/core/java/com/android/internal/os/ZygoteInit.java`, `DarkLorProfileCache.java:247-296`, `darklor_gpu.cpp:134`, `privileged_readers.te` | Neither `DarkLorProfileCache` nor `darklor_zygote_preload_gpu_globals()` is ever called in Zygote before `forkAndSpecialize`. Inside `untrusted_app`, `DarkLorProfileCache.readAll("/cache/darklor/profile.kv")` hits SELinux `neverallow` (`EACCES`) and silently returns `{}`. `privileged_readers.te` also lacks `cache_file:dir search` for `zygote`/`system_server`/`keystore`/`mediadrmserver`/`wificond`/`bluetooth` and `darklor_data_file:dir r_dir_perms` for `mediadrmserver`. |
| **RC-5** | **P1 Layer 4 Stubs** | `frameworks_opt_telephony/0001`, `frameworks_base/0003`, `frameworks_base/0004`, `bionic/0001` | Telephony (`PhoneSubInfoController`), Wi-Fi/BT (`SupplicantManager`), and Sensors (`DarkLorSensorHooks`) only declare unused class references; `PackageManagerService` only hooks `getModuleInfo`; `LocationManagerService` returns `null` when no real GPS fix exists; `bionic/0001` clamps `sdk > 33` even for explicit `native_sdk_prop_packages`. |
| **RC-6** | **P1 Host UI/API & Daemon Stubs** | `host/DarkLor.UI/Tabs/DevicesChangeTab.cs:92`, `host/DarkLor.Api/DarkLorApiServer.cs:130`, `rpc_protocol.cpp:533-577`, `darklord.te` | UI Change button sends hardcoded `ProfileV1.CreateSample()` ignoring `ProfileCoherenceGenerator` & `_sdkCombo`; API ignores `sdk_mode` in `ProfileFilter` and does not verify post-reboot props/kernel state; daemon lacks SELinux rules for wipe/TPROXY exec and leaves `SET_PROXY` exec, `HOT_UPDATE_*`, `RUN_SELF_AUDIT`, and `BACKUP/RESTORE` as stubs. |
| **RC-7** | **P1 Build & Repo Drift** | Local `master@b215c01` vs VPS `/root/DarkLor-Changer@073f3e1` & stale `vendor.img` / `out/darklor/` | Local git is 20 commits ahead of VPS repo; VPS `vendor.img` (`Dec 11 22:17`) and `out/darklor/` (`Dec 11 10:05`) lag behind `boot.img` (`Dec 12 05:49`) and `system.img` (`Dec 12 07:48`). |

## Global Constraints

- Stay 100% rootless ROM-native (no Magisk/Zygisk/`su`/TWRP runtime dependency).
- Global `ro.hardware` and `ro.boot.hardware` inside `init` MUST remain `samsungexynos9810`; spoof hardware strings ONLY for `UID >= 10000` (in `bionic`, `Build.HARDWARE`, and kernel `/proc/cpuinfo` & `/proc/cmdline`).
- Physical USB gadget `serialnumber` (`ro.boot.serialno`) remains immutable for `adb -s <hw_serial>` stability.
- Never delete `/data/user/0`, `/data/user_de/0`, `/data/data/*` (system apps), `/data/vendor/*`, `/data/property/*`, `/data/app/*`, `/data/misc/keystore/persistent.sqlite*` (on standard wipe), `/mnt/vendor/efs`, or `/mnt/vendor/cpefs`.
- Every fix rebuilds ALL affected partitions (`boot.img`, `system.img`, `vendor.img`, `recovery.img` + signed OTA zip) together from one synced git SHA so no stale partition mismatch occurs.

## Review Focus

1. **First Change on clean flashed phone must boot directly to Android home (0 RescueParty trips) with ADB online**: verified on hardware after Task 1–3 build & flash before proceeding to Layer 4/Host polish. *(Pinned in Task 1, Task 2, Task 4)*
2. **Repeated Change x3 back-to-back without factory reset**: consecutive `APPLY_AND_REBOOT` calls must each rotate `ro.product.model`, `ro.build.fingerprint`, `ro.serialno`, `boot_id`, `/proc/cmdline`, `/proc/cpuinfo`, and `ANDROID_ID` while keeping ADB pre-authorized and `/data` cleanly encrypted. *(Pinned in Task 2 & Task 4)*
3. **Profile containing spaces/commas in `HARDWARE_CPU_HARDWARE` (e.g. `"Qualcomm Technologies, Inc. SM8750"`)**: must NEVER break `init.rc` import, `mount_all`, or `hw_get_module`. *(Pinned in Task 1)*
4. **Unprivileged `DarkLorAudit.apk` (`untrusted_app`) reads spoofed Build/GL/Vulkan/Kernel/Telephony/Settings while still receiving `EACCES` on `/cache/darklor/profile.kv`**: proves Zygote preload works with SELinux `neverallow` intact. *(Pinned in Task 3 & Task 5)*
5. **UI Change button & `/change` API verify actual post-reboot identity instead of reporting false green on ACK**: post-reboot readback confirms `profile_id` / `model` / `EARLY_INIT pushed=true` before marking `Verified`. *(Pinned in Task 6)*

---

## Execution Phases

### Phase A — Unblock Change & Boot Cleanly (P0, Fix Recovery Loop First)

#### Task 1: Fix `ro.hardware` Boot-Killer & Complete `init` / `bionic` Property Spoofing (RC-1, RC-3)

**Files:**
- Modify: `rom/patches/system_core/0001-init-early-profile-props-and-fstab-fallback.patch`
- Modify: `rom/patches/bionic/0001-bionic-per-uid-sdk-hook.patch`
- Modify: `rom/patches/device_samsung_exynos9810-common/0001-darklor-usb-pinned-serial-and-init.patch`
- Modify: `rom/tests/test_layer1_layer2_patches.py`

**Interfaces:**
- Consumes: `/cache/darklor/profile.kv` (`BUILD_*`, `HARDWARE_*`)
- Produces:
  - `DarklorOverlayProfileProperties()` populates ALL partition-scoped build/product properties (`ro.product.{,system.,vendor.,odm.,product.,system_ext.,bootimage.}{brand,manufacturer,model,device,name}`, `ro.{,system.,vendor.,odm.,product.,system_ext.,bootimage.}build.{fingerprint,id,display.id,tags,type,version.incremental,version.release,version.release_or_codename,date,date.utc}`, `ro.build.{description,flavor,host,version.security_patch}`, `ro.vendor.build.security_patch`, `ro.bootloader`, `ro.baseband`, `gsm.version.baseband`, `ro.product.board`, `ro.board.platform`, `ro.soc.manufacturer`, `ro.soc.model`, `ro.serialno`, `ro.build.tags=release-keys`, `ro.build.type=user`, `ro.debuggable=0`) while **explicitly forbidding** overwriting `ro.hardware`, `ro.boot.hardware`, `ro.boot.serialno`, or `ro.build.version.sdk > 33` in `init`.
  - `init.samsungexynos9810.rc:852-853` hardened to `mount_all /vendor/etc/fstab.samsungexynos9810` and `swapon_all /vendor/etc/fstab.samsungexynos9810` (belt-and-suspenders defense).
  - `bionic/libc/bionic/system_property_api.cpp`: Zygote constructor preloads `BUILD_HARDWARE`, `BUILD_SDK`, `BUILD_SDK_SPOOF_MODE`, `BUILD_NATIVE_SDK_PROP_PACKAGES`, `HARDWARE_SERIAL_NO` into `g_darklor_prop_state`. For `getuid() >= 10000`, `__system_property_get` & `__system_property_read_callback` override:
    - `ro.hardware` & `ro.boot.hardware` -> `BUILD_HARDWARE` (never `HARDWARE_CPU_HARDWARE`!)
    - `ro.boot.serialno` -> `HARDWARE_SERIAL_NO`
    - `ro.build.version.sdk` -> target SDK when `downward_full` (`sdk < 33`) OR when process is in `native_sdk_prop_packages` (removing the incorrect `if (sdk > 33) sdk = 33;` clamp for explicit native allowlist while keeping non-allowlisted upward apps at `33`).

- [ ] **Step 1: Write failing invariant tests in `rom/tests/test_layer1_layer2_patches.py`**

Add tests asserting:
- `system_core/0001` does NOT map ANY profile key to `"ro.hardware"` or `"ro.boot.hardware"` or `"ro.boot.serialno"` *(Review Focus #3)*.
- `system_core/0001` maps `ro.product.system.model`, `ro.product.vendor.model`, `ro.product.odm.model`, `ro.product.product.model`, `ro.system.build.fingerprint`, `ro.vendor.build.fingerprint`, `ro.build.id`, `ro.build.version.release_or_codename`, `gsm.version.baseband`.
- `bionic/0001` overrides `ro.hardware`, `ro.boot.hardware`, and `ro.boot.serialno` strictly for `getuid() >= 10000`, and allows `sdk > 33` strictly for `native_sdk_prop_packages`.
- `device_samsung_exynos9810-common/0001` pins `fstab.samsungexynos9810` directly in `init.samsungexynos9810.rc`.

- [ ] **Step 2: Run pytest to verify new tests fail**

Run: `uv run --no-project --with pytest python -B -m pytest rom/tests/test_layer1_layer2_patches.py -v`
Expected: FAIL on the 4 new assertions.

- [ ] **Step 3: Update `system_core/0001`, `bionic/0001`, and `device_samsung_exynos9810-common/0001` (plus `ProfileKvEncoder.cs` emitting `BUILD_ID`, `BUILD_FLAVOR`, `BUILD_HOST`, `BUILD_DATE`, `BUILD_DATE_UTC`, `BUILD_PLATFORM`, `BUILD_SOC_MANUFACTURER`, `BUILD_SOC_MODEL`, `BUILD_NATIVE_SDK_PROP_PACKAGES`)**

- [ ] **Step 4: Run pytest + host `dotnet test` to verify pass**

Run:
```powershell
uv run --no-project --with pytest python -B -m pytest rom/tests/test_layer1_layer2_patches.py -v
dotnet test host/DarkLor.Tests --filter ProfileCoherenceTests
```
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add rom/patches/system_core/ rom/patches/bionic/ rom/patches/device_samsung_exynos9810-common/ rom/tests/test_layer1_layer2_patches.py host/DarkLor.Core/Profiles/ProfileKvEncoder.cs
git commit -m "fix(rom): stop init from overwriting ro.hardware, spoof hardware per-UID in bionic, expand partition props"
```

---

#### Task 2: Replace Destructive In-Place Wipe with Safe FBE-Preserving Selective Wipe & Proper SELinux (RC-2)

**Files:**
- Modify: `rom/vendor/darklor/daemon/src/rpc_protocol.cpp`
- Modify: `rom/vendor/darklor/daemon/src/wipe_engine.cpp`
- Modify: `rom/vendor/darklor/daemon/include/darklor/wipe_engine.h`
- Modify: `rom/vendor/darklor/daemon/tests/test_wipe_and_tproxy.cpp`
- Modify: `rom/vendor/darklor/sepolicy/private/darklord.te`
- Modify: `rom/vendor/darklor/tests/test_sepolicy_and_init.py`

**Interfaces:**
- Consumes: `WipeSpec` (`mode: lite | standard | factory_reset`, `wipe_packages`, `uninstall_packages`, `exempt_packages`, `wipe_sdcard_dotfiles`, `wipe_sdcard_all`)
- Produces:
  - `ExecuteWipePlan(const WipeSpec& spec, const std::vector<std::string>& installed_3p)`: executes ONLY safe operations — ZERO `kDataWipePrefixes` wildcard wipes on `/data/user/*`, `/data/user_de/*`, `/data/data/*`, `/data/app/*`, `/data/vendor/*`, `/data/property/*`!
  - Uses native POSIX recursive unlink (`RemoveTreeContentsOnly`, preserving mount/FBE root dirs) for safe telemetry paths (`/data/system/dropbox`, `/data/system/procstats`, `/data/system/netstats`, `/data/system/usagestats`, `/data/system/batterystats*`, `/data/system/sync`, `/data/system/users/0/accounts_*.db*`, `/sdcard/.utdid`, `/sdcard/.DataStorage`, `/sdcard/.facebook*`) and `pm clear <pkg>` / `pm uninstall <pkg>` ONLY for GMS/GSF/Vending/WebView/MediaProvider and non-exempt 3rd-party packages.
  - Persists `profile.json` + `profile.kv` + `proxy_action`, applies `persist.sys.timezone` + `persist.sys.locale`, calls `::sync()`, sleeps 250 ms for block flush, then sets `sys.powerctl=reboot`.
  - Updates `darklord.te` with minimal required rules (`system_file` / `toolbox_exec` / `shell_exec` or `pm` binder + explicit write/unlink on `system_data_file`/`media_rw_data_file` + `set_prop(darklord, system_prop)` for timezone/locale), and updates `test_sepolicy_and_init.py` to match `stream+listen` contract (incorporating stabilization T3).

- [ ] **Step 1: Write failing tests in `test_wipe_and_tproxy.cpp` and `test_sepolicy_and_init.py`**

Tests to add:
- `TestRpcApplyAndRebootNeverWipesFbeOrSystemRoots` *(Review Focus #1 & #2)*: verifies `rpc_protocol.cpp` contains NO `rm -rf /data/user/*`, `/data/user_de/*`, `/data/data/*`, `/data/vendor/*`, `/data/property/*`, or `/data/app/*`, AND calls `sync()` before `TriggerReboot()`.
- `TestWipeForbiddenGuardsProtectUserRootsAndVendor`: `IsForbiddenTarget("/data/user/0")`, `IsForbiddenTarget("/data/user_de/0")`, `IsForbiddenTarget("/data/vendor/mcRegistry")`, `IsForbiddenTarget("/data/property/persistent_properties")`, `IsForbiddenTarget("/data/data/")` all return `true`!
- `TestInitSocketContractMatchesStreamListen`: checks `socket darklord stream+listen 0660 root shell u:object_r:darklord_socket:s0` and rejects `0666`/unlabeled mutations.

- [ ] **Step 2: Run tests to verify failure**

Run: `uv run --no-project --with pytest python -B -m pytest rom/vendor/darklor/tests/test_sepolicy_and_init.py -v` (and CTest on VPS).
Expected: FAIL.

- [ ] **Step 3: Implement safe wipe in `wipe_engine.cpp` & `rpc_protocol.cpp`, remove `kDataWipePrefixes`, add `::sync()`, set timezone/locale, update `darklord.te`**

- [ ] **Step 4: Run daemon unit tests + sepolicy tests to verify pass**

Expected: PASS (100% green).

- [ ] **Step 5: Commit**

```bash
git add rom/vendor/darklor/daemon/ rom/vendor/darklor/sepolicy/ rom/vendor/darklor/tests/
git commit -m "fix(rom): remove destructive /data wildcard wipe, preserve FBE user_0 and vendor state, sync before reboot"
```

---

#### Task 3: Wire Zygote Preload (`DarkLorProfileCache` + `darklor_gpu` + `libvulkan`) & SELinux Traversal (RC-4)

**Files:**
- Modify: `rom/patches/frameworks_base/0001-darklor-profile-cache-and-build-pif-sdk.patch`
- Modify: `rom/patches/frameworks_native/0001-zygote-preload-egl-gles-vulkan-spoof.patch`
- Modify: `rom/vendor/darklor/sepolicy/private/privileged_readers.te`
- Modify: `rom/tests/test_layer3_patches.py`
- Modify: `rom/tests/test_layer4_patches.py`

**Interfaces:**
- Consumes: `/cache/darklor/profile.kv`, `/cache/darklor/pif.json`
- Produces:
  - `ZygoteInit.preload()` invokes `DarkLorProfileCache.preloadInZygote()` (loading BOTH `profile.kv` AND `pif.json` into immutable in-memory maps while still in `zygote` SELinux domain, BEFORE `forkAndSpecialize` drops privileges!).
  - `DarkLorProfileCache.configureProcess(processName)`: applies preloaded PIF map strictly if `com.google.android.gms.unstable`, and drops/discards PIF map in all other app processes — **zero file opens in `untrusted_app`!**
  - `Build.java`: hooks ALL top-level `Build.*` fields (`BRAND`, `MANUFACTURER`, `MODEL`, `DEVICE`, `PRODUCT`, `BOARD`, `HARDWARE`, `BOOTLOADER`, `FINGERPRINT`, `ID`, `DISPLAY`, `TAGS`, `TYPE`, `HOST`, `USER`, `VERSION.RELEASE`, `VERSION.INCREMENTAL`, `VERSION.SECURITY_PATCH`, `VERSION.SDK_INT`, `getSerial()`, `getRadioVersion()`) through `DarkLorProfileCache`.
  - `frameworks_native/0001`: adds `__attribute__((constructor))` (or explicit JNI call from `ZygoteInit.preload()`) invoking `darklor_zygote_preload_gpu_globals()` AND `darklor_zygote_preload_vulkan_globals()` while in `zygote` before fork.
  - `privileged_readers.te`: adds `allow { zygote system_server keystore mediadrmserver hal_drm_widevine wificond bluetooth } cache_file:dir search;` and `allow { mediadrmserver hal_drm_widevine } darklor_data_file:dir r_dir_perms;` (while keeping `untrusted_app.te` `neverallow` 100% intact!).

- [ ] **Step 1: Write failing tests in `rom/tests/test_layer3_patches.py` and `rom/tests/test_layer4_patches.py`**

Assert:
- `frameworks_base/0001` patches `ZygoteInit.java` calling `DarkLorProfileCache.preloadInZygote()`, and `DarkLorProfileCache.configureProcess` uses preloaded PIF without reading `/cache/darklor/pif.json` from `untrusted_app`.
- `frameworks_base/0001` hooks `Build.HARDWARE`, `Build.MODEL`, `Build.BRAND`, `Build.FINGERPRINT`, `Build.getSerial()`.
- `frameworks_native/0001` triggers GPU + Vulkan preload during Zygote initialization.
- `privileged_readers.te` grants `cache_file:dir search` to privileged readers while `untrusted_app.te` retains all `neverallow` rules *(Review Focus #4)*.

- [ ] **Step 2: Run pytest to verify failure**

Run: `uv run --no-project --with pytest python -B -m pytest rom/tests/test_layer3_patches.py rom/tests/test_layer4_patches.py -v`
Expected: FAIL.

- [ ] **Step 3: Implement Zygote preload hooks in `frameworks_base/0001`, `frameworks_native/0001`, and update `privileged_readers.te`**

- [ ] **Step 4: Run pytest to verify pass**

Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add rom/patches/frameworks_base/0001-darklor-profile-cache-and-build-pif-sdk.patch rom/patches/frameworks_native/0001-zygote-preload-egl-gles-vulkan-spoof.patch rom/vendor/darklor/sepolicy/private/privileged_readers.te rom/tests/
git commit -m "fix(rom): preload DarkLorProfileCache and GPU globals in Zygote before fork and add cache_file traversal"
```

---

#### Task 4: Sync Local -> VPS, Full Clean Rebuild (`boot+system+vendor+recovery`), & Hardware Boot/Change Gate (RC-7)

**Files:**
- Modify: `rom/scripts/apply_patches.sh` (ensure `system/sepolicy/private/darklor_*.te` and `vendor/darklor/` sync cleanly every build)
- Modify: `rom/scripts/build_vps.sh` (emit fresh Odin tars for ALL 4 images `boot.img`, `recovery.img`, `system.img`, `vendor.img` together with matching build timestamp!)

**Interfaces:**
- Consumes: Tasks 1–3 commits pushed to VPS `/root/DarkLor-Changer`
- Produces: Synchronized `boot.img`, `recovery.img`, `system.img`, `vendor.img` + `darklor-20.0-star2lte-signed.zip` verified on physical SM-G965N.

- [ ] **Step 1: Sync local git commits to VPS `/root/DarkLor-Changer` and sync `/root/android/lineage/vendor/darklor` + `system/sepolicy/private/darklor_*`**

- [ ] **Step 2: Run `revert_patches.sh && apply_patches.sh` on VPS and confirm `git apply --check` passes cleanly on all repos**

- [ ] **Step 3: Build ALL 4 partitions cleanly on VPS (`mka bootimage vendorimage systemimage recoveryimage` + signed OTA zip) and verify matching timestamps**

- [ ] **Step 4: Hardware Gate — Flash SM-G965N via Odin3/Heimdall, boot once, then run 3 consecutive Changes (`APPLY_AND_REBOOT`)**

Gate assertions *(Review Focus #1 & #2)*:
- 0 RescueParty / `"Can't load Android system"` screens across all 3 consecutive Changes!
- After each Change, `adb devices` shows the SAME pinned hardware serial; `STATUS` returns `profile_loaded=true`; `EARLY_INIT` returns `stage=ok, pushed=true`; `getprop ro.product.model`, `ro.build.fingerprint`, `ro.serialno` match the new profile; `getprop ro.hardware` stays `samsungexynos9810` for shell while `DarkLorAudit` (`untrusted_app`) sees spoofed `Build.HARDWARE`, `Build.MODEL`, `/proc/cmdline`, `/proc/cpuinfo`, `boot_id`, `GL_VENDOR`, `GL_RENDERER`, AND `can_read_darklor_cache == false`!

- [ ] **Step 5: Commit script updates & record verified hardware gate in `STATE.md` / `CHANGELOG.md`**

---

### Phase B — Replace Layer 4 & Daemon Stubs for Complete Deep Spoofing (P1)

#### Task 5: Replace Layer 4 Stubs with Real Hooks (Telephony, Wi-Fi/BT, Location/GNSS, Sensors, PackageManager) (RC-5)

**Files:**
- Modify: `rom/patches/frameworks_opt_telephony/0001-darklor-telephony-sim-cellinfo.patch`
- Modify: `rom/patches/frameworks_base/0003-darklor-location-gnss-wifi-bt.patch`
- Modify: `rom/patches/frameworks_base/0004-darklor-sensors-battery-pm-hide.patch`
- Modify: `rom/tests/test_layer4_patches.py`

**Interfaces:**
- Consumes: `DarkLorProfileCache` (preloaded in Zygote & readable in `system_server` / `com.android.phone`)
- Produces:
  - `PhoneSubInfoController.java` + `TelephonyManager.java` + `SubscriptionController.java`: real overrides returning `TELEPHONY_IMEI0`/`IMEI1`/`MEID`/`IMSI`/`ICCID`/`EID`/`LINE1NUMBER`/`OPERATOR_NAME`/`OPERATOR_NUMERIC`/`COUNTRY_ISO`/`NETWORK_TYPE`, `SIM_STATE_READY`, and synthetic `CellInfoLte` even with no physical SIM.
  - `WifiInfo.java` / `WifiManager.java` / `BluetoothAdapter.java`: real overrides returning `NETWORK_WIFI_SSID`/`BSSID`/`MAC`, synthetic `ScanResults` hiding real nearby APs, and `NETWORK_BLUETOOTH_MAC`/`NAME`.
  - `LocationManagerService.java`: synthesizes a fresh `Location` when `location == null` (no physical GPS fix yet) with `setMock(false)` + Gaussian micro-drift, and injects active listener updates + `GnssStatus` (8–14 satellites).
  - `SystemSensorManager.java` / `Sensor.java`: rewrites `mVendor`/`mName` from `HARDWARE_SENSOR_VENDOR_MAP` for `UID >= 10000`.
  - `PackageManagerService` / `ComputerEngine.java`: filters `org.lineageos.*`, `com.android.adbkeyboard`, `com.darklor.audit` out of `getInstalledPackages`, `getPackageInfo`, and `queryIntentActivities` for `untrusted_app`.

- [ ] **Step 1: Write failing tests in `rom/tests/test_layer4_patches.py` asserting actual method bodies (not unused `Class<?>` fields!) are hooked in each file**
- [ ] **Step 2: Run pytest to verify failure**
- [ ] **Step 3: Implement all 5 real hooks cleanly, rebuild `framework-minus-apex` + `services` + `telephony-common` on VPS**
- [ ] **Step 4: Run pytest + on-device `DarkLorAudit` check confirming Telephony, Wi-Fi, BT, Location, Sensors, and Package hiding all pass**
- [ ] **Step 5: Commit**

---

#### Task 6: Fix Host UI/API Change Bugs, Post-Reboot Verification & Daemon Operational Handlers (RC-6)

**Files:**
- Modify: `host/DarkLor.UI/Tabs/DevicesChangeTab.cs`
- Modify: `host/DarkLor.Api/DarkLorApiServer.cs`
- Modify: `host/DarkLor.Core/Rpc/DarkLorRpcClient.cs`
- Modify: `host/DarkLor.Core/Devices/DeviceBackend.cs`
- Modify: `rom/vendor/darklor/daemon/src/rpc_protocol.cpp`
- Modify: `rom/vendor/darklor/sepolicy/private/darklord.te`
- Modify: `host/DarkLor.Tests/DarkLorApiWiringTests.cs`
- Modify: `host/DarkLor.Tests/UiWiringTests.cs`
- Modify: `host/DarkLor.Tests/BackupDeviceTests.cs`

**Interfaces:**
- Consumes: `ProfileCoherenceGenerator`, `AuditComparator`, `DarkLorRpcClient`
- Produces:
  - `DevicesChangeTab.ChangeAsync()` generates a fresh random coherent profile via `ProfileCoherenceGenerator.Generate(filter)` honoring `_sdkCombo` and `_wipeCombo` (replacing hardcoded `ProfileV1.CreateSample()`), displays per-step progress, and verifies post-reboot `STATUS` + `profile_loaded=true` + `EARLY_INIT pushed=true` before reporting `Verified` *(Review Focus #5)*.
  - `DarkLorApiServer.ChangeEndpoint()` passes `sdk_mode` (`strict_match | downward_full | upward_safe | pin_a13`) into `ProfileFilter`, performs post-reboot readback verification, and distinguishes `Verified` vs `Unverified` vs `Failed`.
  - `rpc_protocol.cpp`: wires real `SET_PROXY`/`CLEAR_PROXY` (`hev-socks5-tproxy` + `iptables` TPROXY rules), real `HOT_UPDATE_SIM`/`HOT_UPDATE_LOCATION`/`SET_BATTERY` (updating `profile.kv` + kernel ioctl), real `RUN_SELF_AUDIT` (invoking `com.darklor.audit` and returning JSON), and explicitly returns `BACKUP_UNAVAILABLE`/`RESTORE_UNAVAILABLE` until real `tar --zstd` streaming is verified on-device (aligning with `2026-12-12-darklor-stabilization.md` T1).
  - Isolates hardware-touching `LiveChangeTest`/`KvDumpTest` out of default `dotnet test` (stabilization T2).

- [ ] **Step 1: Write failing host tests verifying `DevicesChangeTab` generates distinct random profiles honoring `_sdkCombo`, `/change?sdk_mode=upward_safe` propagates into generated profile, post-reboot readback catches failed profile apply, and unverified backup/restore fail closed (`BACKUP_UNAVAILABLE`)**
- [ ] **Step 2: Run `dotnet test host/DarkLorChanger.sln` to verify failure**
- [ ] **Step 3: Implement Host UI/API/RPC fixes and daemon `SET_PROXY`/`HOT_UPDATE_*`/`RUN_SELF_AUDIT`/backup guard**
- [ ] **Step 4: Run full host `dotnet test` + Python `pytest` + CTest + live SM-G965N 5-layer `DarkLorAudit` pass**
- [ ] **Step 5: Commit & update `CHANGELOG.md` / `STATE.md`**
