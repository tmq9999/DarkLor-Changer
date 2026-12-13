# DarkLor-Changer implementation state

- Plan: `C:\Users\tranm\.gemini\antigravity\brain\a8eef6af-0a7f-4c7d-9c91-5ae04b94c0f5\implementation_plan.md`
- Branch: `feat/rom-leak-cleanup-and-props-server` (off `main@0e36348`)
- Updated: 2026-12-13 UTC

| Milestone | Status | Verification |
|---|---|---|
| RKP KeyMint 3.0 + MiChanger-aligned UI + Recovery OTA Guard + VPS GDrive Backup | **MERGED TO `main@4dbb72a`** | Pushed to private `origin main`; `openssl verify` 5-cert RKP chain = OK |
| Zero-ADB Dual-Transport (`USB-Direct` + `LAN` Fallback + Zero-ADB Scrcpy + Hide Dev Options) | **MERGED TO `main@0e36348`** | Signed ROM `darklor.20261213.1025` verified live on SM-G965N (`2173758730027ece`); 88/88 xUnit, 46/46 pytest, 6/6 ctest PASS |
| Phase 0: Adversarial Leak Scanner (10 surfaces) & Live RED Baseline | **COMPLETE** | `DarkLorAudit` upgraded + `live_adversarial_gate.py`; captured real 101-finding RED baseline on SM-G965N |
| Phase 1–2: 5-Layer ROM Leak Cleanup, KeyMint Trace, HAL Fallbacks, Always-On Screen & No Lockscreen | **COMPLETE** | Kernel v2 ioctl (`cpuinfo` 8/8 cores, `soc0`, `meminfo`, `uname`), Bionic hidden/spoofed props, `libhardware`/`EGL`/`Vulkan` physical HAL fallbacks, Framework packages/features/sensors, `frameworks/av` MediaCodec vendor alias, `SettingsProvider` always-on screen + disabled lockscreen (`stay_on_while_plugged_in` hidden to app UIDs), Golden Xiaomi 15 Global official OTA profiles |
| Phase 3 Hard Gate (`darklor.20261213.1212`, `AP_DarkLor.tar` SHA256 `a4a92232...bf9a2a5b`) | **100% LIVE HARDWARE PASS** | Flashed SM-G965N via Odin3 (`succeed 1 / failed 0`). Tier 1: 0 SELinux AVC on `darklord`/`keystore`/`zygote`/`vending`, 0 UI crashes, `screen_off_timeout=2147483647`, `lockscreen_disabled=true`, Zero-ADB (`adbd_running=false`). Tier 2: `live_adversarial_gate.py` **PASS (0 leaks, 4-layer consistent)** across all 10 surfaces (`props=478/479`, `cores=8` `0x51/0x001`, `ram=12.0GB`, `codecs=69`, `sensors=10`, `pkgs=64`, `first_api=35`, `uname=6.6.118-android15-8-ge56cf6b09cca-ab15511674-4k`, EC+RSA `openssl_ok=True`, `osVer=160000`, `osPatch=202608`, `vbh==ro.boot.vbmeta.digest`). Tier 3: Keyboxless on Xiaomi 15 profile **PASS `MEETS_BASIC_INTEGRITY`** (`PLAY_RECOGNIZED`, `LEVEL_1`, `NO_ISSUES`); Hardware Attest trace confirmed `has_in_attest_key=0`, `0` `keystore2::gc` errors, Google server parsed `sdkVersion=36` (confirming `evokerrkey73.xml` shadow-ban) |
| Phase 4: Local Profile & Props Builder Server (`tools/profile-builder/`, `ProfileAuditGate`, `host/DarkLor.ProfileServer`) | **IN PROGRESS** | Implementing real OTA/Pixel Beta/ADB extractors, `ProfileAuditGate`, no-mangle `PinA13`, and local HTTP server wired into `DarkLor.Core` + `DarkLor.UI` |
