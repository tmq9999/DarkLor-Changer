# DarkLor-Changer implementation state

- Plan: `docs/superpowers/plans/2026-12-13-zero-adb-usb-lan-control.md`
- Branch: `feat/zero-adb-usb-lan-control` (off `main@4dbb72a`)
- Updated: 2026-12-13 UTC

| Milestone | Status | Verification |
|---|---|---|
| RKP KeyMint 3.0 + MiChanger-aligned UI + Recovery OTA Guard + VPS GDrive Backup | **MERGED TO `main@4dbb72a`** | Pushed to private `origin main`; `openssl verify` 5-cert RKP chain = OK; live Play Integrity parsed `osVersion` (`150000 -> 35`, `130000 -> 33`), proving `evokerrkey73.xml` is server-side shadow-banned |
| Zero-ADB Daemon (`darklord` TCP `:41935` + HMAC UDP `:41936` + USB-Direct `/30` Gateway-less DHCP + 12 Zero-ADB RPCs + Scrcpy raw splice) | **VERIFIED (CTEST + LOOPBACK)** | 6/6 C++20 CTest PASS (`-Wall -Wextra -Werror`) + live TCP/UDP loopback auth/silent-drop PASS |
| Zero-ADB Init / USB ConfigFS (`rndis`/`ncm` + `stop adbd`) / SELinux / `DarkLorSettingsHooks` `ID_HIDE_DEV_OPTIONS` | **PATCHED & CONTRACT-VERIFIED** | 62/62 VPS `pytest` PASS; clean `git apply` on `exynos9810-common` & `frameworks/base` |
| Host `.NET 10` Dual-Transport (`USB-Direct` -> `LAN` Failover + Zero-ADB RPCs + Zero-ADB Scrcpy + UI `Ẩn Developer Options`) | **VERIFIED & PUBLISHED** | 88/88 xUnit PASS (`ZeroAdbTransportTests` incl. dead-USB -> live-LAN automatic failover); Release published to `host/dist/win-x64/DarkLorChanger.exe` |
| Signed ROM Build & Live SM-G965N Zero-ADB Hardware Test | **IN PROGRESS** | Running VPS pre-check `mka darklord selinux_policy SettingsProvider`, then signed `AP_DarkLor.tar` build + Odin3 flash + live USB-Direct & LAN failover test |
