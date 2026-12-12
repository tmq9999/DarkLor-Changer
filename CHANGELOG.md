# Changelog

All notable changes to DarkLor-Changer are documented here, newest first.
Format loosely follows [Keep a Changelog](https://keepachangelog.com/); versions track host/ROM milestones, not marketing releases.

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
