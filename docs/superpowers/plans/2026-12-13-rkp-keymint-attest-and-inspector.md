# Plan: Rootless RKP KeyMint 3.0 Attestation Fixes & Host Keybox Inspector

Date: 2026-12-13
Branch: `fix/rkp-keymint-attest` (off `main@f7abd46`)

## Goal
Fix the 5 root-cause RKP / KeyMint 3.0 attestation gaps identified against AOSP KeyMint 3.0 / Google RKP X.509 specifications while keeping DarkLor-Changer 100% rootless and ROM-native (zero Magisk/KSU/Zygisk/ptrace):

1. **RKP CBOR `OID 1.3.6.1.4.1.11129.2.1.30` (`provisioningInfo`) parser in `darklor_keybox.h`**:
   - Decode CBOR map keys: `3` (`manufacturer`), `4` (`validated_entity`), `5.2` (`verifiedBootHash`, 64 hex chars, non-zero -> 32 bytes), `5.4` (`build_fingerprint` -> `brand`/`product`/`device`).
   - Prioritize RKP `Cert[0]`'s `5.2` `verifiedBootHash` over `META_VERIFIED_BOOT_HASH` and synthetic fallback in `RootOfTrust` so the leaf certificate never contradicts the Google-signed RKP batch certificate.
2. **EC-only RKP keybox fallback for RSA attestation in `ParseKeyboxXml`**:
   - Prefer the matching algorithm (`ecdsa` for EC, `rsa` for RSA); fall back to the other algorithm when absent (EC-only RKP keyboxes sign RSA leaves with their EC P-256 batch key).
3. **Full TEE vs StrongBox detection in `darklor_keybox.h` & `darklor_attest.rs`**:
   - Detect `StrongBox` vs `TEE` from `O=` (`2.5.4.10`), `TITLE=` (`2.5.4.12`), and RKP `provisioningInfo[4]` (`STRONG_BOX`/`TEE`).
4. **KeyMint Device-ID attestation tags (`710..717, 723`) + `ro.boot.vbmeta.digest` & `ro.product.*_for_attestation` sync**:
   - Emit caller-requested `TAG_ATTESTATION_ID_*` (`710..717, 723`) in strictly ascending DER tag order inside `teeEnforced` (`706 < 710..717 < 718, 719 < 723`), preferring RKP `provisioningInfo` for `brand`/`device`/`product`/`manufacturer` when present, else `profile.kv` / caller params.
   - Sync `ro.boot.vbmeta.digest` in `bionic/0001` (zero-dependency pure-C++ PEM->DER->OID `.2.1.30`->CBOR `5.2` parser preloaded once in Zygote `uid == 0`, fallback to `profile.kv` `META_VERIFIED_BOOT_HASH`, hidden when empty) + populate empty `ro.boot.vbmeta.digest` placeholder in `system_core/0001` when absent so Java `SystemProperties.get` resolves it.
   - Mirror `ro.product.<field>_for_attestation` in `bionic/0001`.
5. **Host `.NET 10` Keybox Inspector + `CLEAR_KEYBOX` API & UI**:
   - `host/DarkLor.Core/Integrity/KeyboxInspector.cs`: safe XML parsing, private-key-to-leaf cryptographic proof (never leaks private key bytes), full chain signature verification, pinned root classification (Google RSA-4096, Google EC P-384 `Key Attestation CA1`, AOSP, Samsung Knox), cache-busted live Google CRL lookup (`https://android.googleapis.com/attestation/status?ts=<ms>`), and CBOR `OID 1.3.6.1.4.1.11129.2.1.30` decoding.
   - `DarkLorRpcClient.ClearKeyboxAsync`, `GET /inspectkeybox`, `GET /clearkeybox`, and Inspect/Clear controls in `IntegrityAuditTab`.

## Verification Plan
- **Local**: `pytest` (updated patch contract tests), `dotnet test host/DarkLorChanger.sln` (including new `KeyboxInspectorTests.cs` + API/UI wiring tests).
- **VPS Standalone C++ (safe while `task-995` backup runs)**: compile & run BoringSSL C++ harness in `/tmp/darklor_kb_test` (outside `/root/android/lineage`) verifying `darklor_keybox.h` + `bionic` CBOR scanner against synthetic StrongBox/`TITLE=`/Device-ID fixtures and live `evokerrkey73.xml`.
- **VPS ROM Build & Live SM-G965N Hardware Test (strictly after `task-995` completes)**: sync patches to `/root/android/lineage`, incremental build `keystore2` + `libc` + `init` + signed `AP_DarkLor.tar`, flash SM-G965N, verify `logcat` (`rkp_vbh=1`), verify `ro.boot.vbmeta.digest` inside untrusted app, and run Play Integrity check with `evokerrkey73.xml`.
