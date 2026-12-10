# DarkLor-Changer Shared Contracts & LineageOS 20.0 ROM Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build the shared contract schemas/catalogs (`shared/`), rootless `darklord` C++20 daemon + SELinux/TPROXY overlay (`rom/vendor/darklor/`), 5-layer LineageOS 20.0 + Linux 4.9.118 patchsets (`rom/patches/`), unprivileged `DarkLorAudit.apk`, and reproducible Ubuntu VPS build/flash pipeline for Samsung Galaxy S9+ Korean (`SM-G965N` / `star2lte`).

**Architecture:** One canonical `ProfileV1` JSON + flat `profile.kv` (SHA-256 verified) lives in unencrypted `/cache/darklor/` (`darklor_data_file`, denied to all app domains). Early `init` populates read-only properties and pushes kernel state to `/dev/darklor_ctl` while keeping the raw hardware serial pinned exclusively to USB ConfigFS (`adb -s <hw_serial>`). Privileged control runs rootlessly through `/dev/socket/darklord` (SELinux-restricted to `adbd` + HMAC-SHA256 challenge-response), enabling 20–30s Change/Wipe, fail-closed `hev-socks5-tproxy`, streaming `tar+zstd` same-device backups, and ROM-native Keystore2/PIF/EGL/Vulkan/Widevine/Framework spoofing.

**Tech Stack:** JSON Schema Draft 2020-12, Python 3.13 (`pytest`), C++20 / CMake / Soong (`Android.bp`), Linux Kernel 4.9.118 C (`android_kernel_samsung_exynos9810`), Rust (`system/security/keystore2`), Android 13 AOSP Java (`frameworks/base`, `frameworks/opt/telephony`), SELinux TE policy, Bash (`repo`, `ccache`, `sign_target_files_apks`).

**Spec:** [docs/superpowers/specs/2026-12-11-darklor-changer-design.md](file:///d:/GeminiWorkspaceNew/VPS_19_12/DarkLor-Changer/docs/superpowers/specs/2026-12-11-darklor-changer-design.md)

## Global Constraints

- Target handset is Samsung Galaxy S9+ Korean (`SM-G965N`, `star2lte`, Exynos 9810, single-SIM, non-A/B static partitions).
- Verified upstream repos only: `LineageOS/android` (`lineage-20.0`), `LineageOS/android_device_samsung_star2lte` (`lineage-20`), `LineageOS/android_device_samsung_exynos9810-common` (`lineage-20`), `LineageOS/android_kernel_samsung_exynos9810` (`lineage-20`, Linux 4.9.118, `exynos9810-star2lte_defconfig`, Clang `r416183b`), `LineageOS/android_device_samsung_slsi_sepolicy` (`lineage-20`), `LineageOS/android_hardware_samsung` (`lineage-20`), `TheMuppets/proprietary_vendor_samsung_star2lte` (`lineage-20`), `TheMuppets/proprietary_vendor_samsung_exynos9810-common` (`lineage-20`).
- Zero Root/Magisk/Zygisk/LSPosed/`su`/`/data/adb` binaries or custom public `ro.darklor.*` system properties on the ROM.
- Build variant is `user` signed with private `release-keys`, `ro.debuggable=0`, `ro.secure=1`, SELinux `Enforcing`.
- Active profile storage is `/cache/darklor/` (`profile.json`, `profile.kv`, `keybox.xml`, `pif.json`, `proxy.conf`); NEVER write to `/mnt/vendor/efs`, `/mnt/vendor/cpefs`, `/system`, or `/vendor` at runtime.
- Backup/Restore uses greenfield `darklor-v1` `tar+zstd` format for same-device restore, backing up Android 13 Keystore2 DB `/data/misc/keystore/persistent.sqlite*` (not legacy `user_0/*`) and retaining Trustonic `mobicore` TEE key wrapping.
- Unknown secrets/host values (`DARKLOR_AUTH_SECRET`, `DARKLOR_HOST_ADB_PUBKEY`, `SIGNING_KEYS_DIR`, `KEYBOX_XML_PATH`, `VPS_SSH_TARGET`, `GAPPS_PACKAGE_PATH`, `SM_G965N_BL_CP_VER`) stay gated in gitignored `rom/config/darklor.env`, never hardcoded.

## Review Focus

1. **Corrupted, truncated, or newline-injected `/cache/darklor/profile.kv`**: `profile_kv` rejects invalid SHA-256 or embedded `\n`/`\r` characters, and `init`/kernel fall back cleanly to safe defaults without bootloop or kernel panic. *(Pinned in Task 2 & Task 6)*
2. **Unauthorized or replayed connection to `/dev/socket/darklord`**: `darklord` enforces `SO_PEERCRED` (`AID_SHELL`/`AID_ROOT`), constant-time HMAC-SHA256 verification, single-use nonce invalidation, and SELinux `neverallow` blocking all app domains. *(Pinned in Task 3 & Task 5)*
3. **Spoofed `ro.boot.hardware` breaking `fstab.samsungexynos9810` or spoofed `ro.serialno` breaking `adb -s` targeting**: `fs_mgr` falls back to `fstab.samsungexynos9810`, and USB ConfigFS `serialnumber` remains pinned to the raw bootloader serial. *(Pinned in Task 6)*
4. **Upward Android 14–16 profiles crashing API 33 apps or `system_server`**: `init` never writes global `ro.build.version.sdk > 33`; `bionic` only overrides `ro.build.version.sdk` downward (`downward_full`) or for explicit `native_sdk_prop_packages`; `upward_safe` keeps Java `Build.VERSION.SDK_INT=33`. *(Pinned in Task 6 & Task 8)*
5. **Real-IP leak on reboot or missing `keybox.xml` exposing unlocked Trustonic TEE**: `init.darklor.rc` `on post-fs-data` blocks `UID >= 10000` internet/DNS before `zygote` starts when `proxy.conf` has `fail_closed=true`; `keystore2` suppresses DroidGuard attestation instead of falling through to unlocked TEE when `keybox.xml` is absent. *(Pinned in Task 5 & Task 7)*

---

## File Structure

- `shared/schema/` — Language-neutral contracts (`profile-v1.schema.json`, `rpc-v1.md`, `audit-report-v1.schema.json`) consumed identically by Plan 1 (`darklord` / `DarkLorAudit`) and Plan 2 (`DarkLor.Core` / `DarkLor.Api`).
- `shared/catalogs/` — Deterministic converter (`build_catalogs.py`) turning MiChanger's `device.json` & `carriers` into enriched `device-profiles.json` (adding SoC/CPU/GPU/Vulkan/sensor packs and default `sdk_spoof_mode`) and `carriers.json`.
- `rom/vendor/darklor/daemon/` — C++20 `darklord` split into testable host-compilable libraries (`profile_kv`, `atomic_io`, `auth_hmac`, `rpc_protocol`, `wipe_engine`, `tproxy_manager`, `backup_stream`) plus thin Linux entrypoint (`main.cpp`) and `Android.bp`.
- `rom/vendor/darklor/{init,sepolicy,tproxy,audit-app}/` — Android product overlay, strict SELinux policy, fail-closed early-boot init script, `hev-socks5-tproxy` integration, and unprivileged `DarkLorAudit.apk`.
- `rom/patches/<repo>/` — Clean, independently applicable git patch files per upstream LineageOS/AOSP repo across Layers 1–4.
- `rom/manifests/`, `rom/config/`, `rom/scripts/` — Exact verified `star2lte` local manifest, gated env template, VPS bootstrap/patch/signed-build scripts, and SM-G965N bringup script.

---

### Task 1: Monorepo Git Init & Canonical Shared Contracts (`shared/`)

**Files:**
- Create: `.gitignore`
- Create: `shared/schema/profile-v1.schema.json`
- Create: `shared/schema/rpc-v1.md`
- Create: `shared/schema/audit-report-v1.schema.json`
- Create: `shared/catalogs/build_catalogs.py`
- Create: `shared/catalogs/device-profiles.json`
- Create: `shared/catalogs/carriers.json`
- Test: `shared/tests/test_contracts.py`

**Interfaces:**
- Consumes: `D:/GeminiWorkspaceNew/REMAKE/Michanger_Test_Builder/MiChangerPro_Source/devices/device.json`, `D:/GeminiWorkspaceNew/REMAKE/Michanger_Test_Builder/MiChangerPro_Source/EmbeddedPayloads/carriers`
- Produces:
  - `shared/schema/profile-v1.schema.json` (JSON Schema Draft 2020-12 for `ProfileV1`: `meta`, `build`, `hardware`, `telephony`, `network`, `location`, `identifiers`, `battery`, `pif_override`)
  - `shared/schema/rpc-v1.md` (exact 4-byte BE frame header + JSON envelope + 16 command request/response payloads: `AUTH_CHALLENGE`, `AUTH_VERIFY`, `STATUS`, `SET_PROFILE`, `WIPE_CLEAN`, `APPLY_AND_REBOOT`, `HOT_UPDATE_SIM`, `HOT_UPDATE_LOCATION`, `SET_PROXY`, `CLEAR_PROXY`, `SET_KEYBOX`, `SET_PIF`, `SET_BATTERY`, `BACKUP_STREAM`, `RESTORE_STREAM`, `RUN_SELF_AUDIT`)
  - `shared/schema/audit-report-v1.schema.json` (5-layer `AuditReportV1` emitted by `DarkLorAudit.apk` and checked by Plan 2's `AuditComparator`)
  - `shared/catalogs/device-profiles.json` and `shared/catalogs/carriers.json`

- [ ] **Step 1: Initialize git repo and write `.gitignore`**

Run: `git init` in `d:\GeminiWorkspaceNew\VPS_19_12\DarkLor-Changer`. Create `.gitignore` ignoring `rom/config/darklor.env`, `host/appsettings.local.json`, `*.key`, `*.pk8`, `*.pem`, `keybox.xml`, `bin/`, `obj/`, `build/`, `.vs/`, `__pycache__/`, `*.tar.zst*`.

- [ ] **Step 2: Write the failing contract & catalog test in `shared/tests/test_contracts.py`**

```python
import json, pathlib, pytest

ROOT = pathlib.Path(__file__).resolve().parents[2]

def test_profile_schema_covers_all_9_sections_and_4_sdk_modes():
    schema = json.loads((ROOT / "shared/schema/profile-v1.schema.json").read_text(encoding="utf-8"))
    required = set(schema["required"])
    assert required == {"meta", "build", "hardware", "telephony", "network", "location", "identifiers", "battery"}
    modes = set(schema["properties"]["build"]["properties"]["sdk_spoof_mode"]["enum"])
    assert modes == {"strict_match", "downward_full", "upward_safe", "pin_a13"}

def test_audit_schema_covers_all_5_layers():
    schema = json.loads((ROOT / "shared/schema/audit-report-v1.schema.json").read_text(encoding="utf-8"))
    assert set(schema["required"]) >= {"kernel", "properties", "native_gfx_drm", "framework", "stealth_integrity"}

def test_enriched_catalogs_exist_and_classify_sdk_modes():
    devices = json.loads((ROOT / "shared/catalogs/device-profiles.json").read_text(encoding="utf-8"))
    carriers = json.loads((ROOT / "shared/catalogs/carriers.json").read_text(encoding="utf-8"))
    assert len(devices) >= 3000
    assert len(carriers) >= 500
    for d in devices[:200]:
        assert d["gl_vendor"] and d["gl_renderer"] and d["vk_device_name"] and d["cpu_hardware"]
        assert d["default_sdk_spoof_mode"] in {"strict_match", "downward_full", "upward_safe"}
```

- [ ] **Step 3: Run test to verify it fails**

Run: `python -m pytest shared/tests/test_contracts.py -v`
Expected: FAIL (`FileNotFoundError` for schema/catalog files).

- [ ] **Step 4: Author `profile-v1.schema.json`, `audit-report-v1.schema.json`, `rpc-v1.md`, and `shared/catalogs/build_catalogs.py`**

- `profile-v1.schema.json`: encode exact field names, regex patterns (16-hex `android_id_seed`, 64-hex `widevine_seed` / `verified_boot_hash`, MAC `^([0-9a-fA-F]{2}:){5}[0-9a-fA-F]{2}$`, `YYYY-MM-DD` `security_patch`), and `sdk_spoof_mode` enum (`strict_match | downward_full | upward_safe | pin_a13`) + optional `native_sdk_prop_packages` string array.
- `rpc-v1.md`: pin wire format (`uint32_be header_len`, UTF-8 JSON header `{id, cmd, payload, stream_bytes}`, optional `stream_bytes` raw binary body; response `{id, ok, error_code, data, stream_bytes}`), exact `AUTH_CHALLENGE` (32-byte random nonce hex) -> `AUTH_VERIFY` (`HMAC-SHA256(secret, nonce)` hex), and exact JSON fields for `WIPE_CLEAN` (`mode: standard|factory_reset`, `wipe_packages`, `uninstall_packages`, `exempt_packages`, `wipe_sdcard_dotfiles`, `wipe_sdcard_all`) and `APPLY_AND_REBOOT` (`profile`, `wipe_spec`, `proxy_action: keep|clear|replace`, `proxy_spec`).
- `build_catalogs.py`: CLI `build_catalogs(michanger_device_json: Path, michanger_carriers: Path, out_dir: Path) -> None` converting MiChanger's catalogs deterministically, mapping SoC/GPU families (`Qualcomm Adreno`, `MediaTek Mali`, `Google Tensor Mali/PowerVR`, `Samsung Exynos/Xclipse`) to coherent `cpu_hardware`, `cpu_model_name`, `soc_id`, `vk_vendor_id`, `vk_device_id`, `vk_device_name`, `sensor_vendor_map`, and classifying `default_sdk_spoof_mode` (`sdk == 33 -> strict_match`, `sdk < 33 -> downward_full`, `sdk > 33 -> upward_safe`). Run it to emit `shared/catalogs/device-profiles.json` and `shared/catalogs/carriers.json`.

- [ ] **Step 5: Run contract tests to verify pass**

Run: `python -m pytest shared/tests/test_contracts.py -v`
Expected: PASS (3 passed).

- [ ] **Step 6: Commit**

```bash
git add .gitignore shared/ docs/superpowers/specs/2026-12-11-darklor-changer-design.md
git commit -m "feat(shared): initialize repo, ProfileV1/RPC/Audit schemas, and enriched catalogs"
```

---

### Task 2: `darklord` Core Library — `profile.kv` Serializer, SHA-256 Verifier & Atomic I/O

**Files:**
- Create: `rom/vendor/darklor/daemon/include/darklor/profile_kv.h`
- Create: `rom/vendor/darklor/daemon/src/profile_kv.cpp`
- Create: `rom/vendor/darklor/daemon/src/atomic_io.cpp`
- Create: `rom/vendor/darklor/daemon/CMakeLists.txt`
- Test: `rom/vendor/darklor/daemon/tests/test_profile_kv.cpp`

**Interfaces:**
- Consumes: `shared/schema/profile-v1.schema.json` key mapping
- Produces:
  - `namespace darklor`:
    - `std::string SerializeProfileKv(const std::map<std::string, std::string>& kv)` (sorted ASCII `KEY=VALUE\n`, trailing `SHA256=<64-hex>\n`; throws `std::invalid_argument` if any key/value contains `\n`, `\r`, or `=` in key, or total size > 65536 bytes)
    - `std::optional<std::map<std::string, std::string>> ParseAndVerifyProfileKv(std::string_view raw)` (verifies trailing `SHA256`, returns `std::nullopt` on corruption/truncation/tampering)
    - `bool AtomicWriteFile(const std::string& path, std::string_view data, mode_t mode)` (`write path.tmp` -> `fsync` -> `chmod` -> `rename` -> `fsync(parent_dir)`)

- [ ] **Step 1: Write failing unit tests in `rom/vendor/darklor/daemon/tests/test_profile_kv.cpp`**

Tests to include:
- `TestRoundTripValidKv`: serialize 10 keys -> verify size <= 65536 -> parse back exact map.
- `TestRejectCorruptedOrTruncatedKv` *(Review Focus #1)*: flip 1 byte in body and truncate last 10 bytes -> `ParseAndVerifyProfileKv` returns `std::nullopt`.
- `TestRejectNewlineInjection` *(Review Focus #1)*: value `"Pixel\nPROP_RO_DEBUGGABLE=1"` -> `SerializeProfileKv` rejects with `std::invalid_argument`.
- `TestRejectOversizedKv`: payload > 65536 bytes -> rejected.
- `TestAtomicWritePreservesPreviousOnError`: `AtomicWriteFile` writes `.tmp` and atomically replaces destination; no stale `.tmp` left behind.

- [ ] **Step 2: Configure CMake and run tests to verify failure**

Run: `cmake -S rom/vendor/darklor/daemon -B rom/vendor/darklor/daemon/build && cmake --build rom/vendor/darklor/daemon/build`
Expected: FAIL (missing `profile_kv.cpp` / undefined symbols). *(If host C++ compiler is absent on Windows, verify via `wsl` or Ubuntu VPS; record toolchain check in test output.)*

- [ ] **Step 3: Implement `profile_kv.cpp` and `atomic_io.cpp`**

Use standalone RFC 6234 SHA-256 (zero external OpenSSL link requirement for early-init compatibility — also reusable by `init` patch in Task 6). Enforce strict key regex `[A-Z0-9_.\-]+`, reject `\r`/`\n`/`\0` in values, compute SHA-256 over all lines preceding `SHA256=`, cap at `65536` bytes.

- [ ] **Step 4: Build and run CTest to verify pass**

Run: `cmake --build rom/vendor/darklor/daemon/build && ctest --test-dir rom/vendor/darklor/daemon/build --output-on-failure`
Expected: PASS (5/5 tests passed).

- [ ] **Step 5: Commit**

```bash
git add rom/vendor/darklor/daemon/
git commit -m "feat(rom): add profile.kv SHA-256 codec and atomic file writer"
```

---

### Task 3: `darklord` Authenticated RPC Server & Framing Protocol

**Files:**
- Create: `rom/vendor/darklor/daemon/include/darklor/rpc_protocol.h`
- Create: `rom/vendor/darklor/daemon/src/auth_hmac.cpp`
- Create: `rom/vendor/darklor/daemon/src/rpc_protocol.cpp`
- Create: `rom/vendor/darklor/daemon/src/main.cpp`
- Create: `rom/vendor/darklor/daemon/Android.bp`
- Modify: `rom/vendor/darklor/daemon/CMakeLists.txt`
- Test: `rom/vendor/darklor/daemon/tests/test_rpc_auth.cpp`

**Interfaces:**
- Consumes: `shared/schema/rpc-v1.md`, `darklor::SerializeProfileKv`, `darklor::AtomicWriteFile`
- Produces:
  - `std::string ComputeHmacSha256Hex(std::string_view key_hex, std::string_view message)`
  - `bool ConstantTimeHexEquals(std::string_view a, std::string_view b)`
  - `class RpcSession`: `bool VerifyPeerUid(uint32_t uid)` (allows only `0` or `2000`), `std::string IssueChallenge()`, `bool VerifyChallenge(std::string_view hmac_hex)` (single-use nonce), `RpcResponse Dispatch(const RpcRequest& req)`
  - `cc_binary { name: "darklord" }` in `Android.bp` listening on `/dev/socket/darklord` (`0660 root:shell`), loading secret from `/system/etc/darklor_auth.key` (`0400 root:root`).

- [ ] **Step 1: Write failing tests in `rom/vendor/darklor/daemon/tests/test_rpc_auth.cpp`**

Tests to include:
- `TestFrameEncodeDecodeRoundTrip`: 4-byte big-endian length header + JSON + optional binary stream; reject header > 1 MiB.
- `TestAuthRejectsWrongHmacAndReplayedNonce` *(Review Focus #2)*: valid HMAC succeeds once; re-submitting same HMAC returns `ERR_AUTH_REPLAY`; wrong HMAC returns `ERR_AUTH_FAILED`.
- `TestPeerCredRejectsAppUid` *(Review Focus #2)*: `VerifyPeerUid(10123)` returns `false`; `VerifyPeerUid(2000)` (`AID_SHELL`) and `VerifyPeerUid(0)` (`AID_ROOT`) return `true`.
- `TestUnauthenticatedCommandBlocked` *(Review Focus #2)*: calling `STATUS` or `SET_PROFILE` before `AUTH_VERIFY` returns `ERR_UNAUTHORIZED`.

- [ ] **Step 2: Build and run test to verify failure**

Run: `cmake --build rom/vendor/darklor/daemon/build && ctest --test-dir rom/vendor/darklor/daemon/build -R test_rpc_auth`
Expected: FAIL.

- [ ] **Step 3: Implement `auth_hmac.cpp`, `rpc_protocol.cpp`, `main.cpp`, and `Android.bp`**

Use `/dev/urandom` (`getrandom`) for 32-byte per-connection challenge nonces, constant-time byte XOR loop for HMAC comparison, and command routing stubs wired to Task 4 handlers (`WipeEngine`, `TproxyManager`, `BackupStream`).

- [ ] **Step 4: Build and run tests to verify pass**

Run: `cmake --build rom/vendor/darklor/daemon/build && ctest --test-dir rom/vendor/darklor/daemon/build --output-on-failure`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add rom/vendor/darklor/daemon/
git commit -m "feat(rom): implement darklord authenticated RPC framing and peer-cred guard"
```

---

### Task 4: `darklord` Wipe Engine, Transparent TPROXY Manager & Streaming Backup/Restore

**Files:**
- Create: `rom/vendor/darklor/daemon/include/darklor/wipe_engine.h`
- Create: `rom/vendor/darklor/daemon/src/wipe_engine.cpp`
- Create: `rom/vendor/darklor/daemon/include/darklor/tproxy_manager.h`
- Create: `rom/vendor/darklor/daemon/src/tproxy_manager.cpp`
- Create: `rom/vendor/darklor/daemon/include/darklor/backup_stream.h`
- Create: `rom/vendor/darklor/daemon/src/backup_stream.cpp`
- Modify: `rom/vendor/darklor/daemon/src/rpc_protocol.cpp`
- Modify: `rom/vendor/darklor/daemon/CMakeLists.txt`
- Test: `rom/vendor/darklor/daemon/tests/test_wipe_and_tproxy.cpp`

**Interfaces:**
- Consumes: `darklor::AtomicWriteFile`, `darklor::SerializeProfileKv`, `RpcSession`
- Produces:
  - `struct WipeSpec { std::string mode; std::vector<std::string> wipe_packages, uninstall_packages, exempt_packages; bool wipe_sdcard_dotfiles; bool wipe_sdcard_all; };`
  - `std::vector<std::string> BuildWipePlan(const WipeSpec& spec, const std::vector<std::string>& installed_3p)` (pure planner tested without root!)
  - `struct ProxySpec { std::string scheme; std::string host; uint16_t port; std::string user; std::string pass; bool fail_closed; };`
  - `std::vector<std::string> BuildTproxyRules(const ProxySpec& spec, uint16_t local_port)` (generates atomic `iptables`/`ip6tables`/`ip rule` sequence replacing early-boot DROP)
  - `BackupStream::PackToFd(int out_fd, const BackupRequest& req)` / `RestoreFromFd(int in_fd)` validating `format == "darklor-v1"` manifest and packing/restoring `/data/misc/keystore/persistent.sqlite*`, GMS/GSF/Vending/Accounts, selected 3rd-party apps, and `/cache/darklor/profile.json`.

- [ ] **Step 1: Write failing tests in `rom/vendor/darklor/daemon/tests/test_wipe_and_tproxy.cpp`**

Tests to include:
- `TestStandardWipeClearsKeystore2SqliteAndTrackingDotfilesPreservingExempt`: asserts `/data/misc/keystore/persistent.sqlite*` (NOT only `user_0`), GMS/GSF/Vending, MediaStore DB, `.utdid`/`.DataStorage` are included; `com.android.adbkeyboard` & `com.darklor.audit` stay untouched; `/mnt/vendor/efs`, `/mnt/vendor/cpefs`, `/system` NEVER appear in any delete target.
- `TestFactoryResetWipesAll3pExceptExempt`: asserts non-exempt 3p apps and `/sdcard` are targeted while exempt helpers survive.
- `TestTproxyRulesBlockIpv6AndSwapFailClosedAtomic`: asserts `TPROXY --on-port 12345 --tproxy-mark 0x1/0x1`, `ip rule add fwmark 1 lookup 100`, UID `>= 10000` scoping, loopback/LAN bypass, IPv6 DROP (anti-leak), and flushing early-boot `DARKLOR_FAILCLOSED` chain ONLY after TPROXY rules are active.
- `TestBackupManifestRejectsNonDarklorFormat`: manifest without `"format":"darklor-v1"` fails fast before modifying `/data`.

- [ ] **Step 2: Build and run test to verify failure**

Run: `cmake --build rom/vendor/darklor/daemon/build && ctest --test-dir rom/vendor/darklor/daemon/build -R test_wipe_and_tproxy`
Expected: FAIL.

- [ ] **Step 3: Implement `wipe_engine.cpp`, `tproxy_manager.cpp`, `backup_stream.cpp`, and wire into `rpc_protocol.cpp`**

Ensure `APPLY_AND_REBOOT` executes in strict order: validate profile -> write `/cache/darklor/profile.{json,kv}` -> apply `proxy_action` (`keep` | `clear` | `replace` writing `/cache/darklor/proxy.conf`) -> execute `WipeEngine` -> set `persist.sys.timezone` & `persist.sys.locale` -> `sync()` -> trigger clean reboot via `android::base::SetProperty("sys.powerctl", "reboot")`.

- [ ] **Step 4: Build and run tests to verify pass**

Run: `cmake --build rom/vendor/darklor/daemon/build && ctest --test-dir rom/vendor/darklor/daemon/build --output-on-failure`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add rom/vendor/darklor/daemon/
git commit -m "feat(rom): implement darklord wipe engine, TPROXY manager, and tar+zstd backup stream"
```

---

### Task 5: `vendor/darklor` Product Overlay, Strict SELinux Policy, Early-Boot `init.darklor.rc` & `hev-socks5-tproxy`

**Files:**
- Create: `rom/vendor/darklor/darklor.mk`
- Create: `rom/vendor/darklor/init/init.darklor.rc`
- Create: `rom/vendor/darklor/init/darklor_failclosed.sh`
- Create: `rom/vendor/darklor/sepolicy/private/darklord.te`
- Create: `rom/vendor/darklor/sepolicy/private/file.te`
- Create: `rom/vendor/darklor/sepolicy/private/file_contexts`
- Create: `rom/vendor/darklor/sepolicy/private/adbd.te`
- Create: `rom/vendor/darklor/sepolicy/private/init.te`
- Create: `rom/vendor/darklor/sepolicy/private/untrusted_app.te`
- Create: `rom/vendor/darklor/sepolicy/private/privileged_readers.te`
- Create: `rom/vendor/darklor/tproxy/Android.bp`
- Test: `rom/vendor/darklor/tests/test_sepolicy_and_init.py`

**Interfaces:**
- Consumes: `darklord` (`Android.bp`), `rom/config/darklor.env` (`DARKLOR_AUTH_SECRET`, `DARKLOR_HOST_ADB_PUBKEY`)
- Produces:
  - `vendor/darklor/darklor.mk` included from `device/samsung/star2lte/lineage_star2lte.mk`
  - `/system/etc/init/init.darklor.rc` triggers: `on fs` (`darklor_early_init`), `on post-fs-data` (early fail-closed proxy guard BEFORE `zygote`), `service darklord` (`class main`)
  - SELinux types: `darklord`, `darklord_exec`, `darklord_socket`, `darklor_data_file`, `darklor_auth_file`, `darklor_ctl_device`

- [ ] **Step 1: Write failing policy & init invariant tests in `rom/vendor/darklor/tests/test_sepolicy_and_init.py`**

```python
import pathlib, re

BASE = pathlib.Path(__file__).resolve().parents[1]

def test_neverallow_blocks_apps_from_darklor_data_and_socket():
    te = (BASE / "sepolicy/private/untrusted_app.te").read_text(encoding="utf-8")
    assert "neverallow" in te and "darklor_data_file" in te and "darklord_socket" in te
    assert "isolated_app" in te and "untrusted_app_all" in te

def test_no_custom_darklor_public_system_properties():
    for p in (BASE / "sepolicy").rglob("*"):
        if p.is_file():
            txt = p.read_text(encoding="utf-8")
            assert not re.search(r"(ro|persist|sys)\.darklor\.", txt)

def test_failclosed_proxy_guard_runs_in_post_fs_data_before_zygote():
    rc = (BASE / "init/init.darklor.rc").read_text(encoding="utf-8")
    assert "on post-fs-data" in rc and "darklor_failclosed" in rc
    assert "service darklord /system/bin/darklord" in rc
    assert "socket darklord stream 0660 root shell" in rc
```

- [ ] **Step 2: Run test to verify it fails**

Run: `python -m pytest rom/vendor/darklor/tests/test_sepolicy_and_init.py -v`
Expected: FAIL (`FileNotFoundError`).

- [ ] **Step 3: Implement `darklor.mk`, `init.darklor.rc`, `darklor_failclosed.sh`, SELinux `.te`/`file_contexts`, and `tproxy/Android.bp`**

- `darklor.mk`: adds `PRODUCT_PACKAGES += darklord hev-socks5-tproxy DarkLorAudit`, copies build-generated `darklor_auth.key` (`0400`) and host `adb_keys` into `/adb_keys` (gated on env vars — fails build if unset!), adds `SYSTEM_EXT_PRIVATE_SEPOLICY_DIRS += vendor/darklor/sepolicy/private`.
- `init.darklor.rc`: runs `exec_start darklor_failclosed` inside `on post-fs-data` (installs `DARKLOR_FAILCLOSED` DROP rules for `UID >= 10000` + IPv6 when `/cache/darklor/proxy.conf` contains `fail_closed=1`, strictly prior to `zygote` launch — Review Focus #5).
- `adbd.te`: grants `adbd` sole `unix_stream_socket connectto` on `darklord` / `darklord_socket`.
- `privileged_readers.te`: grants read-only access to `darklor_data_file` strictly to `init`, `zygote`, `system_server`, `keystore`, `mediadrmserver`, `hal_drm_widevine`, `wificond`, `bluetooth`, `darklord`.

- [ ] **Step 4: Run test to verify pass**

Run: `python -m pytest rom/vendor/darklor/tests/test_sepolicy_and_init.py -v`
Expected: PASS (3 passed).

- [ ] **Step 5: Commit**

```bash
git add rom/vendor/darklor/
git commit -m "feat(rom): add vendor/darklor overlay, strict SELinux policy, and fail-closed early init"
```

---

### Task 6: Layer 1 (Kernel 4.9.118 `exynos9810`) & Layer 2 (`init`, `bionic`, `star2lte` / `exynos9810-common`) Patchsets

**Files:**
- Create: `rom/patches/kernel_samsung_exynos9810/0001-darklor-kern-driver.patch`
- Create: `rom/patches/kernel_samsung_exynos9810/0002-darklor-procfs-sysfs-battery-hooks.patch`
- Create: `rom/patches/kernel_samsung_exynos9810/0003-star2lte-defconfig-tproxy-stealth.patch`
- Create: `rom/patches/device_samsung_exynos9810-common/0001-darklor-usb-pinned-serial-and-init.patch`
- Create: `rom/patches/device_samsung_star2lte/0001-include-vendor-darklor.patch`
- Create: `rom/patches/system_core/0001-init-early-profile-props-and-fstab-fallback.patch`
- Create: `rom/patches/bionic/0001-bionic-per-uid-sdk-hook.patch`
- Test: `rom/tests/test_layer1_layer2_patches.py`

**Interfaces:**
- Consumes: `/cache/darklor/profile.kv` (`darklor::ParseAndVerifyProfileKv`), `shared/schema/profile-v1.schema.json`
- Produces:
  - Kernel ioctl ABI `include/uapi/linux/darklor_ctl.h` (`DARKLOR_IOC_SET_STATE`, `struct darklor_kstate_uapi`)
  - Kernel helper `bool darklor_should_spoof_current(void)` (checks `current_uid().val >= 10000` and state valid)
  - `init` early profile property loader + `fs_mgr` fallback to `fstab.samsungexynos9810` + raw bootloader serial capture for USB gadget ConfigFS
  - `bionic` `__system_property_read_callback` per-UID SDK override (`downward_full` + `native_sdk_prop_packages`)

- [ ] **Step 1: Write failing patch-invariant tests in `rom/tests/test_layer1_layer2_patches.py`**

Verify:
- `0001-darklor-kern-driver.patch` defines `DARKLOR_IOC_SET_STATE`, uses `rcu_read_lock` / `spinlock`, gates `darklor_should_spoof_current()` on `10000`, and hides `/dev/darklor_ctl` from `/proc/misc` for non-root UIDs.
- `0002-darklor-procfs-sysfs-battery-hooks.patch` patches `fs/proc/cmdline.c`, `arch/arm64/kernel/cpuinfo.c`, `fs/proc/meminfo.c`, `fs/proc/version.c`, `kernel/sys.c`, `drivers/char/random.c`, `/sys/devices/soc0` attributes, `net/core/dev.c` (or `bcmdhd` sysfs MAC), and `sec_battery`/`power_supply_sysfs.c` (USB charging mask).
- `0003-star2lte-defconfig-tproxy-stealth.patch` enables `CONFIG_DARKLOR_STEALTH=y`, `CONFIG_NETFILTER_XT_TARGET_TPROXY=y`, `CONFIG_NF_TPROXY_IPV4=y`, `CONFIG_NF_TPROXY_IPV6=y`, `CONFIG_IP_ADVANCED_ROUTER=y`, `CONFIG_IP_MULTIPLE_TABLES=y`, `CONFIG_NETFILTER_XT_MATCH_OWNER=y`, `CONFIG_NETFILTER_XT_MATCH_MARK=y`.
- `system_core` patch *(Review Focus #1, #3, #4)*: verifies SHA-256 of `/cache/darklor/profile.kv` before applying props, explicitly skips setting global `ro.build.version.sdk` > `33`, adds `fstab.samsungexynos9810` fallback in `fs_mgr`, and captures immutable raw serial for USB gadget before overwriting `ro.serialno`.
- `bionic` patch *(Review Focus #4)*: gates `ro.build.version.sdk` override strictly on `getuid() >= 10000` and mode `downward_full` or explicit allowlist `native_sdk_prop_packages`.

- [ ] **Step 2: Run test to verify failure**

Run: `python -m pytest rom/tests/test_layer1_layer2_patches.py -v`
Expected: FAIL.

- [ ] **Step 3: Author clean unified-diff patches for Kernel 4.9.118, `exynos9810-common`, `star2lte`, `system_core`, and `bionic`**

Anchor patch hunks against the verified `lineage-20` upstream files (when first synced on VPS in Task 10, `apply_patches.sh` runs `git apply --3way --check` and reports exact line reconciliation if upstream moved).

- [ ] **Step 4: Run tests to verify pass**

Run: `python -m pytest rom/tests/test_layer1_layer2_patches.py -v`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add rom/patches/kernel_samsung_exynos9810/ rom/patches/device_samsung_exynos9810-common/ rom/patches/device_samsung_star2lte/ rom/patches/system_core/ rom/patches/bionic/ rom/tests/test_layer1_layer2_patches.py
git commit -m "feat(rom): add Layer 1 kernel 4.9.118 and Layer 2 init/bionic/USB-serial patchsets"
```

---

### Task 7: Layer 3 Native Graphics (EGL/GLES/Vulkan), MediaDrm Widevine & Keystore2 Attestation Patchsets

**Files:**
- Create: `rom/patches/frameworks_native/0001-zygote-preload-egl-gles-vulkan-spoof.patch`
- Create: `rom/patches/frameworks_av/0001-mediadrm-deterministic-widevine-uid.patch`
- Create: `rom/patches/system_security_keystore2/0001-keystore2-virtual-strongbox-and-keybox-attest.patch`
- Create: `rom/vendor/darklor/daemon/include/darklor/widevine_id.h`
- Create: `rom/vendor/darklor/daemon/src/widevine_id.cpp`
- Test: `rom/vendor/darklor/daemon/tests/test_widevine_hmac.cpp`
- Test: `rom/tests/test_layer3_patches.py`

**Interfaces:**
- Consumes: `/cache/darklor/profile.kv`, `/cache/darklor/keybox.xml`, `/cache/darklor/pif.json`, `darklor::ComputeHmacSha256Hex`
- Produces:
  - `std::array<uint8_t, 32> DeriveWidevineUniqueId(std::string_view seed_hex, std::string_view package_name)`
  - `void darklor_zygote_preload_gpu_globals(void)` called before first `forkAndSpecialize`, `mprotect(PROT_READ)` static GPU strings consumed by `glGetString()` and `vkGetPhysicalDeviceProperties()`
  - `keystore2` Rust module `darklor_attest.rs` providing virtual `STRONGBOX` + TEE leaf-cert re-signing from `/cache/darklor/keybox.xml` using `osVersion`/`osPatchLevel` from `/cache/darklor/pif.json`, and suppressing DroidGuard attestation when `keybox.xml` is missing (never passing through unlocked Trustonic TEE)

- [ ] **Step 1: Write failing tests in `test_widevine_hmac.cpp` and `rom/tests/test_layer3_patches.py`**

Tests to include:
- `TestWidevineIdDeterministicPerSeedAndPackage`: same seed+pkg yields identical 32 bytes; different seed or different pkg yields distinct 32 bytes.
- `TestKeystore2PatchEnforcesVirtualStrongBoxAndNoUnlockedTeeFallback` *(Review Focus #5)*: checks `0001-keystore2-virtual-strongbox-and-keybox-attest.patch` references `/cache/darklor/keybox.xml`, reads `osVersion`/`osPatchLevel` from `/cache/darklor/pif.json`, synthesizes `SecurityLevel::STRONGBOX`, retains Trustonic TEE for regular key ops (same-device restore), and returns suppressed/error path for `com.google.android.gms.unstable` when `keybox.xml` is absent rather than exposing `deviceLocked=false`.
- `TestNativeGfxPatchUsesZygotePreloadZeroRuntimeFileAccess`: confirms `glGetString` and `vkGetPhysicalDeviceProperties` read static preloaded memory and never open `/cache/darklor/*` inside `untrusted_app`.

- [ ] **Step 2: Run tests to verify failure**

Run: `python -m pytest rom/tests/test_layer3_patches.py -v`
Expected: FAIL.

- [ ] **Step 3: Implement `widevine_id.cpp` and Layer 3 patches (`frameworks_native`, `frameworks_av`, `system_security_keystore2`)**

- [ ] **Step 4: Run C++ and Python tests to verify pass**

Run: `python -m pytest rom/tests/test_layer3_patches.py -v` and `cmake --build rom/vendor/darklor/daemon/build && ctest --test-dir rom/vendor/darklor/daemon/build --output-on-failure`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add rom/patches/frameworks_native/ rom/patches/frameworks_av/ rom/patches/system_security_keystore2/ rom/vendor/darklor/daemon/ rom/tests/test_layer3_patches.py
git commit -m "feat(rom): add Layer 3 EGL/Vulkan, Widevine MediaDrm, and Keystore2 StrongBox patchsets"
```

---

### Task 8: Layer 4 AOSP Framework (`frameworks_base`, `frameworks_opt_telephony`) Spoofing Patchsets

**Files:**
- Create: `rom/patches/frameworks_base/0001-darklor-profile-cache-and-build-pif-sdk.patch`
- Create: `rom/patches/frameworks_base/0002-darklor-settings-adb-hide-and-ssaid.patch`
- Create: `rom/patches/frameworks_base/0003-darklor-location-gnss-wifi-bt.patch`
- Create: `rom/patches/frameworks_base/0004-darklor-sensors-battery-pm-hide.patch`
- Create: `rom/patches/frameworks_opt_telephony/0001-darklor-telephony-sim-cellinfo.patch`
- Test: `rom/tests/test_layer4_patches.py`

**Interfaces:**
- Consumes: `/cache/darklor/profile.kv`, `/cache/darklor/pif.json`
- Produces:
  - Package-private `com.android.internal.os.DarkLorProfileCache` (never registered in `ServiceManager`!)
  - GMS-scoped PIF override inside `ActivityThread` for `com.google.android.gms.unstable`
  - 4-mode Java `Build.VERSION` handler (`strict_match`, `downward_full`, `upward_safe` keeping `SDK_INT=33` while spoofing `RELEASE` + WebView UA, `pin_a13`)
  - `SettingsProvider` per-package HMAC SSAID + `adb_enabled=0` / `development_settings_enabled=0` / `mock_location=0` for `UID >= 10000`
  - `LocationManagerService` (`isMock()==false`, Gaussian micro-drift, synthetic `GnssStatus` 8–14 satellites), `WifiServiceImpl` (SSID/BSSID/MAC + synthetic `ScanResults`), `BluetoothAdapter`, `SensorService` vendor rewrite + micro-noise, `BatteryService` mirror, `PackageManagerService` package hiding (`org.lineageos.*`, `com.android.adbkeyboard`, `com.darklor.audit`), and `TelephonyManager`/`CellInfoLte` synthesizer working with no physical SIM

- [ ] **Step 1: Write failing invariant tests in `rom/tests/test_layer4_patches.py`**

Verify:
- Zero `ServiceManager.addService("darklor` registrations exist anywhere in patches.
- `0001` enforces `SDK_INT` is NEVER elevated > 33 in `upward_safe` *(Review Focus #4)* and applies `/cache/darklor/pif.json` strictly when process is `com.google.android.gms.unstable`.
- `0002` hides `adb_enabled`, `adb_wifi_enabled`, `development_settings_enabled`, `mock_location` for `Binder.getCallingUid() >= Process.FIRST_APPLICATION_UID` and implements both `per_package_hmac` and `global_fixed` SSAID modes.
- `0003` clears mock flag (`setMock(false)`) and filters `getScanResults()` to synthetic AP list.
- `0004` hides `org.lineageos.`, `com.android.adbkeyboard`, and `com.darklor.audit` from `untrusted_app`.
- `frameworks_opt_telephony/0001` returns `SIM_STATE_READY`, IMEI0/IMEI1/MEID/IMSI/ICCID/EID/Line1Number/MCC-MNC/CountryIso, and synthetic `CellInfoLte` even without physical SIM.

- [ ] **Step 2: Run test to verify failure**

Run: `python -m pytest rom/tests/test_layer4_patches.py -v`
Expected: FAIL.

- [ ] **Step 3: Author all 5 Layer 4 patches cleanly**

- [ ] **Step 4: Run test to verify pass**

Run: `python -m pytest rom/tests/test_layer4_patches.py -v`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add rom/patches/frameworks_base/ rom/patches/frameworks_opt_telephony/ rom/tests/test_layer4_patches.py
git commit -m "feat(rom): add Layer 4 AOSP Framework and Telephony spoofing patchsets"
```

---

### Task 9: Unprivileged On-Device Verification App (`DarkLorAudit.apk`)

**Files:**
- Create: `rom/vendor/darklor/audit-app/Android.bp`
- Create: `rom/vendor/darklor/audit-app/AndroidManifest.xml`
- Create: `rom/vendor/darklor/audit-app/src/com/darklor/audit/AuditCollector.java`
- Create: `rom/vendor/darklor/audit-app/src/com/darklor/audit/AuditReceiver.java`
- Create: `rom/vendor/darklor/audit-app/jni/native_probe.cpp`
- Test: `rom/vendor/darklor/audit-app/tests/test_audit_schema_contract.py`

**Interfaces:**
- Consumes: Standard public Android 13 SDK APIs + JNI (`/proc/cmdline`, `/proc/cpuinfo`, `/proc/version`, `/proc/sys/kernel/random/boot_id`, `/sys/class/net/wlan0/address`, `/sys/class/power_supply/battery/*`, `glGetString`, `vkGetPhysicalDeviceProperties`, `MediaDrm(WIDEVINE_UUID).getPropertyByteArray("deviceUniqueId")`, `NetworkCapabilities.hasTransport(TRANSPORT_VPN)`, root/Zygisk/darklor file-access negative probes)
- Produces:
  - `DarkLorAudit.apk` (installed as ordinary `untrusted_app` with ZERO elevated permissions; invoked via `am broadcast -n com.darklor.audit/.AuditReceiver` or `darklord` `RUN_SELF_AUDIT` returning JSON conforming to `shared/schema/audit-report-v1.schema.json`).

- [ ] **Step 1: Write failing contract test in `rom/vendor/darklor/audit-app/tests/test_audit_schema_contract.py`**

Verify `AndroidManifest.xml` does NOT declare `android:sharedUserId="android.uid.system"` or any privileged/signature permission, and verify every required key in `shared/schema/audit-report-v1.schema.json` is populated in `AuditCollector.java` / `native_probe.cpp`, including negative stealth probes (`can_read_darklor_cache == false`, `can_connect_darklord_socket == false`, `su_found == false`, `tun0_present == false`, `transport_vpn == false`, `adb_enabled_visible == "0"`).

- [ ] **Step 2: Run test to verify failure**

Run: `python -m pytest rom/vendor/darklor/audit-app/tests/test_audit_schema_contract.py -v`
Expected: FAIL.

- [ ] **Step 3: Implement `Android.bp`, `AndroidManifest.xml`, `AuditCollector.java`, `AuditReceiver.java`, and `jni/native_probe.cpp`**

- [ ] **Step 4: Run test to verify pass**

Run: `python -m pytest rom/vendor/darklor/audit-app/tests/test_audit_schema_contract.py -v`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add rom/vendor/darklor/audit-app/
git commit -m "feat(rom): add unprivileged DarkLorAudit 5-layer verification app"
```

---

### Task 10: VPS Ubuntu LineageOS 20.0 Manifest, Build Pipeline & SM-G965N Flash Runbook

**Files:**
- Create: `rom/manifests/darklor_star2lte.xml`
- Create: `rom/config/darklor.env.example`
- Create: `rom/scripts/vps_bootstrap.sh`
- Create: `rom/scripts/apply_patches.sh`
- Create: `rom/scripts/revert_patches.sh`
- Create: `rom/scripts/build_vps.sh`
- Create: `rom/scripts/flash_sm_g965n.sh`
- Create: `rom/README-BUILD.md`
- Test: `rom/tests/test_vps_scripts.py`

**Interfaces:**
- Consumes: `rom/vendor/darklor/`, `rom/patches/*`, gitignored `rom/config/darklor.env`
- Produces:
  - Exact `.repo/local_manifests/darklor_star2lte.xml` pinning all 7 verified `lineage-20` repos
  - End-to-end signed build producing `out/darklor/darklor-20.0-star2lte-signed.zip`, `boot.img`, `recovery.img`
  - Incremental target mode (`./build_vps.sh --target bootimage|framework|darklord|keystore2`)

- [ ] **Step 1: Write failing manifest & script gate tests in `rom/tests/test_vps_scripts.py`**

Verify:
- `darklor_star2lte.xml` parses as valid XML and contains exact verified repo names (`android_device_samsung_star2lte`, `android_device_samsung_exynos9810-common`, `android_kernel_samsung_exynos9810`, `android_device_samsung_slsi_sepolicy`, `android_hardware_samsung`, `proprietary_vendor_samsung_star2lte`, `proprietary_vendor_samsung_exynos9810-common`) all on `revision="lineage-20"` and does NOT reference the non-existent `android_kernel_samsung_universal9810`.
- `build_vps.sh` builds `lineage_star2lte-user`, runs `sign_target_files_apks` with `SIGNING_KEYS_DIR`, and fails immediately if `DARKLOR_AUTH_SECRET`, `DARKLOR_HOST_ADB_PUBKEY`, or `SIGNING_KEYS_DIR` is empty/unset.
- `flash_sm_g965n.sh` verifies `ro.boot.bootloader` / `gsm.version.baseband` against `G965N` before flashing.

- [ ] **Step 2: Run test to verify failure**

Run: `python -m pytest rom/tests/test_vps_scripts.py -v`
Expected: FAIL.

- [ ] **Step 3: Author `darklor_star2lte.xml`, `darklor.env.example`, all 5 scripts, and `rom/README-BUILD.md`**

- [ ] **Step 4: Run full Plan 1 test suite to verify pass**

Run: `python -m pytest shared/tests rom/tests rom/vendor/darklor/tests rom/vendor/darklor/audit-app/tests -v`
Expected: PASS (all tests green).

- [ ] **Step 5: Commit**

```bash
git add rom/manifests/ rom/config/ rom/scripts/ rom/README-BUILD.md rom/tests/test_vps_scripts.py
git commit -m "feat(rom): add verified LineageOS 20.0 star2lte manifest, VPS build pipeline, and SM-G965N flash scripts"
```
