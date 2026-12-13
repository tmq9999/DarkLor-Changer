# DarkLor-Changer implementation state

- Plan: `docs/superpowers/plans/2026-12-13-zero-adb-usb-lan-control.md`
- Branch: `feat/zero-adb-usb-lan-control` (off `main@4dbb72a`)
- Updated: 2026-12-13 UTC

| Milestone | Status | Verification |
|---|---|---|
| RKP KeyMint 3.0 + MiChanger-aligned UI + Recovery OTA Guard + VPS GDrive Backup | **MERGED TO `main@4dbb72a`** | Pushed to private `origin main`; `openssl verify` 5-cert RKP chain = OK; live Play Integrity parsed `osVersion` (`150000 -> 35`, `130000 -> 33`), proving `evokerrkey73.xml` is server-side shadow-banned |
| Zero-ADB Daemon (`darklord` TCP `:41935` + HMAC UDP `:41936` + USB-Direct `/30` Gateway-less DHCP + 12 Zero-ADB RPCs + Scrcpy raw splice) | **VERIFIED (CTEST + LOOPBACK)** | 6/6 C++20 CTest PASS (`-Wall -Wextra -Werror`) + live TCP/UDP loopback auth/silent-drop PASS |
| Zero-ADB Init / USB ConfigFS (`rndis`/`ncm` + `stop adbd`) / SELinux / `DarkLorSettingsHooks` `ID_HIDE_DEV_OPTIONS` | **MERGED & LIVE-VERIFIED** | 46/46 VPS `pytest` PASS; user-build `sepolicy_neverallows` + `plat_sepolicy.cil` PASS; `init` mirrors `ro.boot.serialno` -> `sys.darklor.hw_serial`; Scrcpy staged in `/cache/darklor` |
| Host `.NET 10` Dual-Transport (`USB-Direct` -> `LAN` Failover + Zero-ADB RPCs + Zero-ADB Scrcpy + UI `Ẩn Developer Options`) | **VERIFIED & PUBLISHED** | 88/88 xUnit PASS (`ZeroAdbTransportTests` incl. dead-USB -> live-LAN automatic failover); Release published to `host/dist/win-x64/DarkLorChanger.exe` |
| Signed ROM Build & Live SM-G965N Zero-ADB Hardware Test (`darklor.20261213.1025`) | **100% LIVE PASS** | Signed `AP_DarkLor.tar` (`SHA256 9ecda6d4...`) flashed via Odin3 (`succeed 1 / failed 0`). Live SM-G965N (`2173758730027ece`): `adbd_running=false` (absent from `adb devices`), Windows RNDIS `10.99.51.162/30` with 0 default gateway, Mutual-HMAC UDP discovery, USB-Direct (`10.99.51.161:41935`) `STATUS`/`LIST_PACKAGES`/`RUN_SELF_AUDIT`/`PUSH_FILE`/`SET_HIDE_DEV_OPTIONS`/Zero-ADB Scrcpy (`24129PN74G 352x720 control=True`), Wi-Fi LAN fallback (`192.168.1.121:41935`), and `SET_ADB_MODE` maintenance toggle all PASS |
