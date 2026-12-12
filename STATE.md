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
| Task 4 — `rom/scripts/` update, VPS sync, full signed 4-partition LineageOS 20.0 build (`darklor.20261212.1150`) & Odin artifact download | build + download complete; awaiting SM-G965N hardware gate | Commits `b60e438..5222e07`; all 19 patches across 13 repos applied `rc=0`; `pytest` 49/49; matching `SYSTEM`/`VENDOR` timestamps (`Sat Dec 12 11:50:21 UTC 2026`, `release-keys`); 11/11 downloaded files in `host/Assets/flash/` SHA-256 verified |

## Next Milestone (User Hardware Gate)
1. Flash `host/Assets/flash/AP_DarkLor.tar` (or all 4 matched Odin tars: `boot.tar`, `recovery.tar`, `system.tar`, `vendor.tar`) to SM-G965N via Odin3 Download Mode.
2. Boot once, confirm ADB serial pinned, run 3 consecutive Changes (`APPLY_AND_REBOOT`) via `host/dist/win-x64/DarkLorChanger.exe` with 0 RescueParty / Recovery bootloops.
3. Verify `STATUS` (`profile_loaded=true` + new `profile_id`/`model`/`fingerprint`), `EARLY_INIT` (`stage=ok, pushed=true`), and `DarkLorAudit` 5-layer pass (`can_read_darklor_cache == false`).
4. After hardware gate passes, merge `fix/change-bootloop` into `master`.
