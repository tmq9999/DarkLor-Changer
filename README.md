# DarkLor-Changer

**Rootless ROM-native Android identity changer & fleet controller** for the Samsung Galaxy S9+ (`SM-G965N`, LineageOS codename `star2lte`, Exynos 9810), driven by a Windows .NET 10 host over authenticated ADB.

DarkLor rebuilds the MiChanger workflow from the ground up: no Magisk, no Zygisk, no TWRP reboot loops, no `/system` re-mounts. Both sides of the wire — the **LineageOS 20.0 + kernel 4.9.118 source build** on the phone and the **Windows controller** on the host — are owned end-to-end, so all 5 spoofing layers are driven from one coherent profile with zero cross-layer contradiction.

---

## What it does

One button ("**ĐỔI DANH TÍNH**" / **CHANGE IDENTITY**) on the Windows host atomically:

1. Generates a coherent **ProfileV1** — Build/Hardware/Telephony/Network/Location/Identifiers/Battery fields that all agree with each other (brand TAC-matched IMEI, MCC/MNC-matched IMSI/ICCID, GPU/Vulkan/SoC family-matched GL strings, timezone-matched geo).
2. Pushes it to the phone over an **HMAC-SHA256 authenticated Unix socket** (`/dev/socket/darklord`) as `profile.json` + a SHA-256-verified flat `profile.kv`.
3. Deep-wipes GMS/GSF/Vending/Keystore/AppOps/3rd-party packages per the wipe spec.
4. Reboots — in **~20–30 seconds** the phone comes back as a completely different device.

Every layer reads the **same** profile:

| Layer | What is spoofed |
|---|---|
| **Kernel 4.9** | `/proc/cmdline` (locked-bootloader flags), `/proc/cpuinfo` (Hardware/model/SoC), `/proc/version`, `boot_id`, `wlan0` MAC, battery sysfs (USB-charging hidden, draining telemetry) |
| **Early init** | All read-only `ro.*` properties — brand/model/device/product/board/hardware/bootloader/baseband/release/security_patch/fingerprint/serial — with authentic SELinux contexts, zero custom `*.darklor.*` properties |
| **Native** | EGL/GLES `GL_VENDOR`/`GL_RENDERER`/`GL_VERSION`, Vulkan vendor/device id+name, Widevine `DEVICE_UNIQUE_ID` (HMAC-rotated per profile), Keystore2 attestation keybox (`keybox.xml`), zygote-preloaded into every app process with zero file access |
| **AOSP Framework** | Telephony IMEI/IMSI/ICCID/operator, Location/GNSS micro-drifting coordinates, Wi-Fi/BT MAC+name, SSAID per-package HMAC, sensor vendor strings, battery levels, package hiding |
| **Stealth audit** | The unprivileged `DarkLorAudit` app re-reads everything as a normal `untrusted_app` and reports a 5-layer pass/fail matrix — no leaks, no `su`, no VPN transport, no test-keys |

### Extras

- **Transparent kernel proxy** — kernel `TPROXY`/netfilter + `hev-socks5-tproxy` routes app TCP/UDP/DNS through SOCKS5/HTTP with **zero `tun0`, zero VPN icon, zero `TRANSPORT_VPN` flag**. Profile geo is enriched to match the proxy exit IP so the spoofed GPS matches where traffic actually leaves.
- **Streaming backup/restore** — `tar+zstd` archives streamed over the daemon socket; same-device restore (keeps Trustonic TEE key wrapping valid).
- **Hot updates without reboot** — SIM identity, location, proxy, keybox, PIF payload, battery profile.
- **Play Integrity** — ROM-native keybox attestation hook + GMS-scoped PIF bridge (`pif.json`), hot-loadable from the host.
- **SDK spoof policy** — `strict_match` / `downward_full` / `upward_safe` / `pin_a13`, crash-safe on the Android 13 base.

---

## Repository layout

```
rom/                        LineageOS 20.0 device-side source
  vendor/darklor/           Vendor overlay baked into the ROM build
    daemon/                 darklord — rootless control daemon (C++20)
    init/                   init.darklor.rc + fail-closed proxy script
    sepolicy/               SELinux policy: darklord domain, socket, file labels
    audit-app/              DarkLorAudit — unprivileged 5-layer verification app
    tproxy/                 hev-socks5-tproxy transparent proxy binary
  patches/                  Layer 1–4 patchsets applied onto LineageOS trees
    kernel_samsung_exynos9810/   kernel driver /dev/darklor_ctl + procfs hooks
    system_core/                 early-init property overlay + fstab fallback
    bionic/                      per-UID SDK spoofing in property callbacks
    frameworks_base/             profile cache, telephony, location, wifi/bt, SSAID
    frameworks_native/           zygote EGL/GLES/Vulkan preload spoof
    frameworks_av/               Widevine deterministic device-unique-id
    system_security_keystore2/   keybox attestation hook
    device_samsung_*/            device-tree integration
  manifests/                local manifest (LineageOS 20 + star2lte trees)
  scripts/                  VPS bootstrap/build/patch/flash pipeline
host/                       Windows .NET 10 host
  DarkLor.Core/             models, profile generator+validator+kv encoder,
                            authenticated RPC client, device manager, backup,
                            proxy probe/GeoIP, audit comparator, HostServices
  DarkLor.Api/              localhost HTTP API (MiChanger-compatible superset)
  DarkLor.Scrcpy/           embedded scrcpy viewer + touch/key injection
  DarkLor.UI/               5-tab WinForms controller (vi-VN / en-US)
  DarkLor.Tests/            xUnit suite incl. mock daemon wire harness
shared/                     Canonical contracts shared by both sides
  schema/profile-v1.schema.json   the profile schema (validated before push)
  schema/rpc-v1.md                daemon RPC wire protocol
  catalogs/                       device + carrier catalogs feeding the generator
docs/superpowers/           design spec + implementation plans + state
```

---

## Building

### ROM (Ubuntu VPS)

Prereqs: ~32 cores / 128 GB RAM / 1 TB disk, Ubuntu 22.04+, LineageOS 20.0 tree.

```bash
# one-time environment + repo sync
rom/scripts/vps_bootstrap.sh

# required secrets/env
export DARKLOR_AUTH_SECRET=<64 hex chars>           # daemon HMAC secret — also used by the host
export DARKLOR_HOST_ADB_PUBKEY=~/.android/adbkey.pub
export SIGNING_KEYS_DIR=~/lineage-keys             # generated with development/tools/make_key

# apply patches + vendor overlay into the tree, then full build
rom/scripts/apply_patches.sh
rom/scripts/build_vps.sh              # mka bacon + sign target-files + dist zip
```

Outputs: `out/target/product/star2lte/boot.img`, `recovery.img`, and `out/darklor/darklor-20.0-star2lte-signed.zip`.

### Host (Windows)

Prereqs: .NET 10 SDK, Windows x64.

```powershell
dotnet test host/DarkLorChanger.sln -c Release          # 44/44 green
dotnet publish host/DarkLor.UI/DarkLor.UI.csproj -c Release -r win-x64 -o host/dist/win-x64
```

`host/dist/win-x64/DarkLorChanger.exe` ships with `Assets/` (adb, scrcpy, ffmpeg) and `shared/catalogs/`.

Create `appsettings.local.json` next to the exe:

```json
{
  "DARKLOR_AUTH_SECRET": "<same 64 hex as VPS build>",
  "BackupRoot": "backups",
  "Api": { "Enabled": true, "Port": 8899 }
}
```

---

## Flashing SM-G965N

Samsung has **no fastboot mode** — flashing is Download Mode + heimdall.

1. OEM-unlock the bootloader (trips Knox warranty bit once) — verify `adb shell getprop ro.boot.flash.locked` → `0`.
2. Install heimdall (Windows: `winget install BenjaminDobell.Heimdall`).
3. Flash:

   ```bash
   rom/scripts/flash_sm_g965n.sh boot.img recovery.img darklor-20.0-star2lte-signed.zip
   ```

   which does: `adb reboot download` → `heimdall flash --RECOVERY` → `heimdall flash --BOOT` → recovery boot → `adb sideload <zip>` → factory reset → reboot.
4. First boot: the daemon comes up on `/dev/socket/darklord`; the host's adbkey.pub is baked into `/adb_keys`, so USB debugging works with no RSA popup and `ro.debuggable=0`.

## Using

Connect the phone, start `DarkLorChanger.exe`:

- **Thiết bị & Đổi danh tính** — scan devices, pick SDK/wipe mode, **ĐỔI DANH TÍNH**, clear proxy.
- **Sao lưu & Khôi phục** — streaming backup/restore archives.
- **Kiểm tra toàn vẹn** — 5-layer self-audit matrix + keybox/PIF loader.
- **Ứng dụng & Kịch bản** — install APK/XAPK, run tap/swipe/text scripts.
- **API & Cài đặt** — host the MiChanger-compatible HTTP API on 127.0.0.1:8899.

### HTTP API

MiChanger-compatible (same response shape `{Name, Success, Message, ProcessTime}`) plus DarkLor extensions:

```
GET /test
GET /change?serial=…&filter_brand=…&filter_country=us&proxy=socks5://h:p
GET /changesimonly /changelocationonly
GET /backuponly /backup /restore /getlist
GET /setproxy /clearproxy /setsocks /clearsocks
GET /getcarrier?country=vn
GET /installapp?serial=…&file=…
GET /updateintegrityfix
--- DarkLor extensions ---
GET /status?serial=…         GET /wipe?serial=…&mode=…
GET /audit?serial=…          GET /setkeybox?serial=…&file=…
GET /setpif?serial=…&json=…  GET /setbattery?serial=…
```

## Security model

- Daemon auth is HMAC-SHA256 challenge/response over an SELinux-restricted Unix socket (`adbd` and `darklord` only) — the secret never travels in plaintext and never exists as a system property.
- Zero custom public properties — apps enumerating `__system_property_foreach` see nothing.
- Production image: `user` build, private release-keys signing, `ro.debuggable=0`, `ro.secure=1`, SELinux Enforcing, no `su`/Magisk/Zygisk artifacts anywhere.
- Fail-closed proxy: if the tunnel drops, traffic stops instead of leaking the real IP.

## Status

### Implementation state (2026-12-12)

**Proven working on SM-G965N hardware:**
- ROM LineageOS 20 + kernel 4.9.118 builds green end-to-end (`mka bacon` ~11 min on 32-core VPS), production-signed with private release-keys
- Flash flow via Odin3 on Windows (sparse tar per-partition, ~2 GB total)
- Device boots to LineageOS 20 cleanly after factory reset
- `darklord` daemon: persistent root control service, HMAC-SHA256 challenge/response over `/dev/socket/darklord`, verified end-to-end over adb forward
- RPC commands live: STATUS, SET_PROFILE, APPLY_AND_REBOOT, BACKUP/RESTORE stream scaffold, SET_PROXY/CLEAR_PROXY, SET_PIF, SET_KEYBOX, SET_BATTERY, RUN_SELF_AUDIT, EARLY_INIT (diagnostic)
- Host .NET 10 controller: full API surface drives the daemon wire for real (44/44 tests green), coherent profile generation with brand-TAC IMEI/MCCMNC-IMSI/ICCID, geo-enriched location, MiChanger-compatible localhost API on 8899
- Profile write to `/cache/darklor/profile.{json,kv}` confirmed on-device
- Device auto-reboots after `/change` (sys.powerctl)

**Open/incomplete (honest list):**
- **Identity spoofing does not apply yet** — early-init kernel state push reports failure (`pushed: false`); init property overlay timing unproven; `/proc/cmdline`, `/proc/cpuinfo`, boot_id, wlan MAC, build props all stay stock after change
- **Wipe/crypto flow conflict**: recovery `--wipe_data` formats `/cache` (loses profile.kv); in-place wipe loses FBE master key context → recovery "Can't load Android system" loop. Fix implemented (preserve `/data/misc`) but not yet validated
- **No GMS/GApps** — bare LineageOS has no Google Play Services, so Play Integrity/attestation can't function. BiTGApps package ready at `host/Assets/flash/gapps_s9.zip` for recovery sideload, untested
- Per-layer spoofing verification (EGL/Vulkan/Widevine/telephony/location runtime hooks) not yet exercised on-device
- Host UI tabs wired but not yet used against live device beyond CLI tests

**Next concrete steps (ordered):**
1. Break `EARLY_INIT` diagnostic into per-stage reporting (kv-parse vs ctl-open vs ioctl) and fix the actual failing stage
2. Validate in-place wipe preserving crypto context boots cleanly with identity applied
3. Sideload BiTGApps, verify GMS boots, then wire keybox/PIF
4. Run DarkLorAudit on-device and reconcile against AuditComparator expectations

## Status

MVP: ROM layers 1–4 + daemon + audit app + full host are implemented and unit/integration-tested. On-device validation (flash → change → audit) is the current milestone. See [CHANGELOG.md](CHANGELOG.md) for version history.

## License

Research/interoperability project — use only on hardware you own and are authorized to modify.
