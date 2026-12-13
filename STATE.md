# DarkLor-Changer implementation state

- Plan: `docs/superpowers/plans/2026-12-13-rkp-keymint-attest-and-inspector.md` (prev: `2026-12-12-darklor-change-fix.md`)
- Branch: `fix/rkp-keymint-attest` (base `main@f7abd46`)
- Updated: 2026-12-13 UTC

| Task | Status | Verification |
|---|---|---|
| Task 1–6 & ROM `darklor.20261213.0513` | merged to `main@f7abd46` | Pushed to private `origin main`; 60/60 `pytest`, 72/72 `dotnet test`, 1/1 live device test, `MEETS_BASIC_INTEGRITY` PASS keyboxless |
| RKP KeyMint 3.0 CBOR `OID .2.1.30`, EC-only RSA fallback, `TITLE=`/StrongBox, Device-ID tags `710..717,723`, `bionic`/`init` `ro.boot.vbmeta.digest` sync, Host `KeyboxInspector` + `/inspectkeybox` + `/clearkeybox` | **LOCAL + BORINGSSL VERIFIED** | Commit `f14b32c`; 58/58 local Python tests, 78/78 `dotnet test`, live `.NET` `KeyboxInspector` verified against Google CRL (`ValidHardware \| RKP \| TEE \| Root=Google \| CRL=CLEAN`), VPS `/tmp` BoringSSL C++ harness (`libcrypto-host.so`) verified EC + RSA-fallback signing + RKP `verifiedBootHash` + `bionic` CBOR scanner, VPS `/tmp` `git apply --check` clean on all 3 ROM patches |
| Desktop App Overhaul (`DarkLor.UI` -> `DarkLorChanger.exe`) | **VERIFIED & PUBLISHED** | Fixed `DARKLOR_AUTH_SECRET` config loader + parent `appsettings.local.json` auto-discovery + `Assets/flash` publish exclusion; dark engineering UI with 4,091-device Brand/OS/Model + 217-country/1,521-carrier filters, live auto-scan USB + `darklord STATUS`, multi-device batch selection, Kernel TPROXY + Proxy Geo, hot SIM/Location/Battery, Scrcpy, 5-layer Self-Audit JSON parser, Keybox Inspector, Package Manager + Quick Keys/Text + Script Runner, 16-endpoint Local HTTP API directory; 80/80 `dotnet test` PASS, published to `host/dist/win-x64/DarkLorChanger.exe`, visually verified live on USB SM-G965N |

## Next Milestone (Waiting for VPS GDrive Backup `task-995`)
- Waiting for running VPS -> Google Drive `full-source` backup (`gdrive:DarkLor-Backups/20261213-062244Z/lineage-source-no-out.tar.zst`) to finish before modifying `/root/android/lineage`.
- Immediately on backup completion: sync the 3 patches to VPS, incremental build `keystore2` + `libc` + `init` + signed `AP_DarkLor.tar`, flash live SM-G965N, and re-test Play Integrity with the RKP keybox.
