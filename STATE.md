# DarkLor-Changer implementation state

- Plan: `docs/superpowers/plans/2026-12-12-darklor-change-fix.md` (+ `docs/superpowers/plans/2026-12-12-darklor-stabilization.md` T1–T4)
- Branch: `fix/change-bootloop` (base `master@b215c01`)
- Updated: 2026-12-12 UTC

| Task | Status | Verification |
|---|---|---|
| Task 1 — Global `ro.hardware` safety + 7-partition `init` overlay + per-UID `bionic` + pinned `fstab`/USB serial | completed | Commits `8362e42..17dce35`; `dotnet test` + `pytest` + VPS `git apply --check` clean |
| Task 2 — Safe POSIX `wipe_engine`, `init` + race-free `keystore2` boot wipe, `/cache` DAC `0771`/`0644`, SELinux | completed | Commits `60faea6..4148aa2`; CTest + `pytest` + VPS `secilc rc=0` (0 neverallow) |
| Task 3 — Zygote preload (`DarkLorProfileCache` + PIF + GPU/Vulkan) + `cache_file` traversal | completed | Commit `39e2086`; Reviewer approved (0 Critical, 0 Important); VPS `clang++` + `secilc rc=0` |
| Task 5 — Real Layer 4 hooks (Telephony, Location/GNSS, Sensors, PM, Android 13 Wifi/BT APEX, `0002` repair) + Vulkan `GetInstanceProcAddr` fix | completed | Commit `31036fc` (merged); 8 AOSP modules `javac` + `clang++` 0 errors; `pytest` 48/48 |
| Task 6 (Daemon + SELinux) — Real `SET_PROXY`/`CLEAR_PROXY`, atomic `HOT_UPDATE_*`/`SET_BATTERY`, `RUN_SELF_AUDIT`, T1 `BACKUP_UNAVAILABLE`/`RESTORE_UNAVAILABLE` | completed | Commit `9ed7f5d` (merged); VPS CTest 5/5 `-Werror`; VPS `secilc rc=0` (`system_server darklord:fifo_file`) |
| Task 6 (Host `.NET 10` + T1/T2/T4) — Real `ProfileCoherenceGenerator` in UI, `sdk_mode` API, `LOCATION_TIMEZONE`/`LOCALE`, `OperationOutcome`, fail-closed backup, `DarkLor.DeviceTests` isolation | completed | Commit `1df1968` (merged); `dotnet test host/DarkLorChanger.sln` 64/64; Release UI/API published to `host/dist/win-x64/` (0 warnings/0 errors) |
| Task 4 — `rom/scripts/` update, VPS sync, full signed 4-partition LineageOS 20.0 build (`darklor.20261213.0423`) & live SM-G965N hardware gate | **VERIFIED ON HARDWARE** | Commits `b60e438..15ba70f`; 58/58 `pytest`, 72/72 `dotnet test`, 1/1 `DarkLor.DeviceTests` live pass, 5/5 CTest `-Werror`, `secilc rc=0`; `CONFIG_NET_CLS_BPF=y` (`checkvintf COMPATIBLE rc=0`, 0 VINTF dialog); BiTGApps v5.1 `PRESIGNED` baked into `/system/priv-app/` + fail-open `darklor_failclosed.sh` (Play Store & Checkin work immediately post-reboot); rootless RKP KeyMint 3.0 (`300/300`, `O=TEE`/`O=StrongBox`) X.509 attestation signer verified live against Google Play Integrity server (`osVersion 150000->130000` flipped server `deviceAttributes.sdkVersion 35->33`, 0 `-1000`, 0 AVCs); `com.android.settings` About Phone spoof verified on-screen; `persist.sys.locale=en-US` preserved; Xiaomi 15 (`24129PN74G`) live Change + 5-layer `RUN_SELF_AUDIT` schema-validated; 11/11 artifacts in `host/Assets/flash/` SHA-256 verified |

## Next Milestone (Merge Approval)
- Hardware gate passed on physical SM-G965N (`2173758730027ece`). Ready to merge `fix/change-bootloop` into `master` upon user approval.
