# DarkLor-Changer implementation state

- Plan: `docs/superpowers/plans/2026-12-13-zero-adb-usb-lan-control.md` (prev: `2026-12-13-rkp-keymint-attest-and-inspector.md`)
- Branch: `fix/rkp-keymint-attest` -> merging to `main`, then branching `feat/zero-adb-usb-lan-control`
- Updated: 2026-12-13 UTC

| Milestone | Status | Verification |
|---|---|---|
| Task 1–6 & ROM `darklor.20261213.0513` | merged to `main@f7abd46` | Private `origin main`; keyboxless `MEETS_BASIC_INTEGRITY` PASS |
| VPS -> Google Drive Full Source + Keys Backup | **DONE** | `gdrive:DarkLor-Backups/20261213-062234Z/lineage-source-no-out.tar.zst` (97.85 GiB) + AES-256 encrypted `lineage-keys.tar.gz.enc` + `vendor-samsung.tar.zst` + `SHA256SUMS` verified |
| RKP KeyMint 3.0 Attestation + `bionic` VBH sync + Recovery OTA guard (`darklor.20261213.0750`) | **VERIFIED ON LIVE SM-G965N** | Signed `AP_DarkLor.tar` flashed via Odin3 (`succeed 1 / failed 0`); `openssl verify` full 5-cert RKP chain = `OK`; live `keystore2` log `rkp=1 rkp_vbh=1 attest_ver=300 km_ver=300 chain_len=5`; Google Play Integrity parsed `osVersion` (`150000 -> sdkVersion 35`, `130000 -> sdkVersion 33`) proving cert acceptance (public Telegram `evokerrkey73.xml` is server-side shadow-banned despite clean public CRL); Recovery guard added to `system_core/0001` so OTA sideload keeps `star2lte` |
| Desktop App Overhaul (`DarkLor.UI` -> `DarkLorChanger.exe`) | **VERIFIED & PUBLISHED** | MiChanger-aligned 3-tab UI + top fleet grid + inline proxy + right-click context menu + 3-column `PackageManagerForm` + editable live-search ComboBoxes + 4,091-device catalog + admin auto-Keybox/PIF; 83/83 `dotnet test` PASS |
| Zero-ADB Dual-Transport (`USB-NCM/RNDIS + LAN Fallback`) & `Hide Developer Options` UI | **NEXT** | Approved by user; executing Phases 1–4 on `feat/zero-adb-usb-lan-control` |
