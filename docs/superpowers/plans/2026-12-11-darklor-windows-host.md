# DarkLor-Changer Windows Host Controller (.NET 10) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build the clean, self-owned Windows `.NET 10` controller (`DarkLor-Changer`) with coherent profile generation, authenticated `darklord` USB/ADB RPC client, concurrent multi-device job coordination, streaming `tar+zstd` same-device Backup/Restore, transparent TPROXY proxy/GeoIP resolver, embedded Scrcpy viewer, MiChanger-compatible local HTTP API superset, and a 5-tab WinForms UI with 5-layer Self-Audit verification.

**Architecture:** Clean layered `.NET 10` solution (`DarkLor.Core`, `DarkLor.Api`, `DarkLor.Scrcpy`, `DarkLor.UI`, `DarkLor.Tests`) consuming the canonical contracts in `shared/schema/` and enriched catalogs in `shared/catalogs/` (produced by Plan 1 Task 1). All device mutations flow through `DarkLorRpcClient` over `adb -s <hw_serial> forward` + HMAC-SHA256 challenge-response (zero `su`, zero TWRP, zero AWS Cognito/GraphQL licensing bloat). Every host subsystem is fully testable locally on Windows against an in-process `MockDarkLordServer`.

**Tech Stack:** C# / `.NET 10` (`net10.0-windows`, SDK `10.0.405`), `xUnit` + `Microsoft.AspNetCore.Mvc.Testing`, ASP.NET Core Kestrel Minimal API, `System.Text.Json`, `FFmpeg.AutoGen` (reusing MiChanger's `ffmpeg-x64` & `scrcpy-server.jar`), WinForms (`vi-VN` + `en-US` localization).

**Spec:** [docs/superpowers/specs/2026-12-11-darklor-changer-design.md](file:///d:/GeminiWorkspaceNew/VPS_19_12/DarkLor-Changer/docs/superpowers/specs/2026-12-11-darklor-changer-design.md)  
**Prerequisite:** Plan 1 Task 1 (`shared/schema/` and `shared/catalogs/`) must exist before executing Task 1 of this plan.

## Global Constraints

- Target runtime: Windows x64, `.NET 10` (`net10.0-windows`), zero AWS Cognito / GraphQL / third-party license or obfuscation dependencies.
- Physical ADB USB serials (`adb -s <hw_serial>`) remain immutable across Changes and reboots; never re-key device slots by spoofed `ro.serialno`.
- Support all 4 `sdk_spoof_mode` values (`strict_match`, `downward_full`, `upward_safe`, `pin_a13`) with strict coherence validation before any device write.
- Backup/Restore uses greenfield `darklor-v1` `tar+zstd` archives exclusively (same-device restore; no legacy MiChanger backup importer).
- Local HTTP API (`DarkLor.Api`) maintains 100% backward compatibility with MiChanger endpoints (`/test`, `/change`, `/changesimonly`, `/changelocationonly`, `/backuponly`, `/backup`, `/getlist`, `/restore`, `/setproxy`, `/clearproxy`, `/setsocks`, `/clearsocks`, `/getcarrier`, `/installapp`, `/updateintegrityfix`) plus DarkLor endpoints (`/audit`, `/setkeybox`, `/setpif`, `/setbattery`, `/profile`).
- `DARKLOR_AUTH_SECRET` lives in gitignored `host/appsettings.local.json`, never committed.

## Review Focus

1. **Concurrent UI/API write operations targeting the same physical SM-G965N serial**: `DeviceJobCoordinator` rejects overlapping writes on the same serial with explicit `DEVICE_BUSY` while executing independent serials in parallel. *(Pinned in Task 4)*
2. **Device disconnect/reboot mid-`APPLY_AND_REBOOT` or aborted `BACKUP_STREAM`**: `DarkLorRpcClient` removes stale `adb forward` bindings, waits for `adb` online within deadline, re-authenticates via fresh HMAC handshake, and deletes `.tar.zst.part` on failure so no corrupt backup folder remains. *(Pinned in Task 3 & Task 5)*
3. **Malformed or contradictory profile parameters from API or UI**: `ProfileValidator` rejects invalid Luhn IMEIs, brand/fingerprint mismatches, malformed MAC/lat/lon, or invalid `sdk_spoof_mode` transitions before touching the device. *(Pinned in Task 2)*
4. **Dead proxy, protocol mismatch (HTTP vs SOCKS5), or fail-closed lockout**: `ProxyGeoService` auto-detects SOCKS5 vs HTTP CONNECT with timeout, rejects dead proxies prior to enabling `fail_closed=true` (unless `force=true`), and `CLEAR_PROXY` remains reachable over USB ADB even while internet is blocked. *(Pinned in Task 4)*
5. **URL-encoded MiChanger API parameters (`AT%26T`, `Pixel%208`, `custom_carrier=T-Mobile|310160`) or missing `serial`**: `DarkLor.Api` decodes and validates exact MiChanger query semantics, returning structured `ApiResultDto` (`Name`, `Success`, `Message`, `ProcessTime`). *(Pinned in Task 6)*

---

## File Structure

- `host/DarkLorChanger.sln` — Root .NET 10 solution linking all 5 projects.
- `host/scripts/sync_assets.ps1` — Deterministic asset importer copying non-privileged tools (`adb.exe`, `AdbWinApi.dll`, `AdbWinUsbApi.dll`, `scrcpy.exe`, `scrcpy-server.jar`, `SDL2.dll`, `libusb-1.0.dll`, `ffmpeg-x64/`, `ADBKeyboard.apk`) from `D:/GeminiWorkspaceNew/REMAKE/Michanger_Test_Builder/MiChangerPro/Resources/` into `host/Assets/`.
- `host/DarkLor.Core/` — Models (`ProfileV1`, `AuditReportV1`, `WipeSpec`, `ProxySpec`, `BackupManifestV1`), `ProfileCoherenceGenerator`, `ProfileValidator`, `ProfileKvEncoder`, `DarkLorRpcClient`, `DeviceManager`, `DeviceJobCoordinator`, `ProxyGeoService`, `BackupManager`, `AuditComparator`, `PifCatalogService`, `AppScriptRunner`.
- `host/DarkLor.Api/` — Kestrel Minimal API host (`DarkLorApiServer`), MiChanger-compatible & DarkLor extension route handlers, DTOs.
- `host/DarkLor.Scrcpy/` — Clean H.264/FFmpeg Scrcpy session, wire reader, input serializer, and WinForms video control.
- `host/DarkLor.UI/` — 5-tab `.NET 10` WinForms desktop app (`Devices & Change`, `Backup & Restore`, `Integrity & Self-Audit`, `Apps & Scripts`, `API & Settings`) with `vi-VN` & `en-US` resource tables.
- `host/DarkLor.Tests/` — Full xUnit TDD suite + `MockDarkLordServer` simulating `darklord` protocol v1 end-to-end.

---

### Task 1: `.NET 10` Solution Scaffold, Runtime Assets Import & Shared Models

**Files:**
- Create: `host/DarkLorChanger.sln`
- Create: `host/Directory.Build.props`
- Create: `host/appsettings.example.json`
- Create: `host/scripts/sync_assets.ps1`
- Create: `host/DarkLor.Core/DarkLor.Core.csproj`
- Create: `host/DarkLor.Core/Models/ProfileV1.cs`
- Create: `host/DarkLor.Core/Models/RpcModels.cs`
- Create: `host/DarkLor.Core/Models/AuditReportV1.cs`
- Create: `host/DarkLor.Core/Models/HostConfig.cs`
- Create: `host/DarkLor.Api/DarkLor.Api.csproj`
- Create: `host/DarkLor.Scrcpy/DarkLor.Scrcpy.csproj`
- Create: `host/DarkLor.UI/DarkLor.UI.csproj`
- Create: `host/DarkLor.Tests/DarkLor.Tests.csproj`
- Test: `host/DarkLor.Tests/ModelsSerializationTests.cs`

**Interfaces:**
- Consumes: `shared/schema/profile-v1.schema.json`, `shared/schema/audit-report-v1.schema.json`, `shared/schema/rpc-v1.md`
- Produces: Strongly-typed `ProfileV1`, `SdkSpoofMode` (`StrictMatch`, `DownwardFull`, `UpwardSafe`, `PinA13`), `WipeSpec`, `ProxySpec`, `ProxyAction`, `BackupManifestV1`, `AuditReportV1`, `HostConfig` serialized with snake_case JSON matching `shared/schema/`.

- [ ] **Step 1: Scaffold solution, 5 projects, `Directory.Build.props`, and `sync_assets.ps1`**

Pin `DarkLor.Core` and `DarkLor.Api` to `net10.0` (zero WinForms coupling), and `DarkLor.Scrcpy`, `DarkLor.UI`, and `DarkLor.Tests` to `net10.0-windows` with `UseWindowsForms=true` (so `DarkLor.Tests` covers core, API, Scrcpy, and STA WinForms smoke tests in one `dotnet test` run). Run `host/scripts/sync_assets.ps1` to populate `host/Assets/` cleanly (excluding all Magisk/Zygisk/Shamiko/TrickyStore zips!).

- [ ] **Step 2: Write failing serialization test in `host/DarkLor.Tests/ModelsSerializationTests.cs`**

```csharp
[Fact]
public void ProfileV1_RoundTrips_SnakeCase_MatchingSharedSchema()
{
    var profile = ProfileV1.CreateSample();
    var json = ProfileJson.Serialize(profile);
    Assert.Contains("\"sdk_spoof_mode\":\"strict_match\"", json);
    Assert.Contains("\"widevine_seed\":", json);
    var parsed = ProfileJson.Deserialize(json);
    Assert.Equal(profile.Meta.ProfileId, parsed.Meta.ProfileId);
    Assert.Equal(profile.Build.SdkSpoofMode, parsed.Build.SdkSpoofMode);
}
```

- [ ] **Step 3: Run test to verify failure**

Run: `dotnet test host/DarkLorChanger.sln --filter ModelsSerializationTests`
Expected: FAIL (compile error / missing models).

- [ ] **Step 4: Implement `ProfileV1.cs`, `RpcModels.cs`, `AuditReportV1.cs`, `HostConfig.cs`, and `appsettings.example.json`**

Ensure `HostConfig.Load()` fails cleanly with actionable message if `DARKLOR_AUTH_SECRET` is missing when connecting to a live phone (never falling back to a hardcoded secret).

- [ ] **Step 5: Run test to verify pass**

Run: `dotnet test host/DarkLorChanger.sln --filter ModelsSerializationTests`
Expected: PASS.

- [ ] **Step 6: Commit**

```bash
git add host/
git commit -m "feat(host): scaffold .NET 10 solution, sync runtime assets, and define ProfileV1/RPC/Audit models"
```

---

### Task 2: `ProfileCoherenceGenerator`, `ProfileValidator` & `ProfileKvEncoder`

**Files:**
- Create: `host/DarkLor.Core/Catalog/CatalogRepository.cs`
- Create: `host/DarkLor.Core/Catalog/BrandTacTable.cs`
- Create: `host/DarkLor.Core/Profiles/ProfileCoherenceGenerator.cs`
- Create: `host/DarkLor.Core/Profiles/ProfileValidator.cs`
- Create: `host/DarkLor.Core/Profiles/ProfileKvEncoder.cs`
- Test: `host/DarkLor.Tests/ProfileCoherenceTests.cs`

**Interfaces:**
- Consumes: `shared/catalogs/device-profiles.json`, `shared/catalogs/carriers.json`, `BrandIMEIData.cs` TAC prefixes
- Produces:
  - `ProfileV1 ProfileCoherenceGenerator.Generate(ProfileFilter filter, Random? rng = null)` (filters by `Brand`, `Model`, `Os`, `SdkSpoofMode?`, `CountryIso`, `CarrierFilter`, `CustomCarrier`, `Lat`, `Lon`, `Timezone`, `BatteryConfig`)
  - `ValidationResult ProfileValidator.Validate(ProfileV1 profile)` (returns `IsValid` + `IReadOnlyList<string> Errors`)
  - `string ProfileKvEncoder.Encode(ProfileV1 profile)` (byte-for-byte identical format & SHA-256 checksum to C++ `darklor::SerializeProfileKv` in Plan 1 Task 2!)

- [ ] **Step 1: Write failing tests in `host/DarkLor.Tests/ProfileCoherenceTests.cs`**

Tests to include:
- `Generate_ProducesLuhnValidImei_MatchingBrandTac_AndCoherentSimCarrier`: checks Luhn checksum, MCC/MNC prefix inside IMSI & ICCID, country calling code in phone number, valid unicast MACs, matching `gl_vendor`/`gl_renderer`/`vk_device_name`.
- `Generate_SelectsCorrectSdkSpoofMode_ForA12_A13_A15_AndHonorsPinA13Override`: verifies `sdk=31 -> DownwardFull`, `sdk=33 -> StrictMatch`, `sdk=35 -> UpwardSafe`, and explicit `PinA13` forces `Release="13"` + `Sdk=33`.
- `Validate_RejectsInvalidImei_FingerprintMismatch_AndNewlineInjection` *(Review Focus #3)*: asserts errors returned for bad Luhn digit, mismatched brand/device in fingerprint, out-of-range lat/lon (`lat=95`), malformed MAC, and `\n` in SSID/model.
- `KvEncoder_MatchesCanonicalSortedSha256Format`: encodes `ProfileV1`, checks sorted keys, <= 65536 bytes, and verifies trailing `SHA256=<hex>` matches `SHA256.HashData` over preceding lines.

- [ ] **Step 2: Run test to verify failure**

Run: `dotnet test host/DarkLorChanger.sln --filter ProfileCoherenceTests`
Expected: FAIL.

- [ ] **Step 3: Implement `CatalogRepository`, `BrandTacTable`, `ProfileCoherenceGenerator`, `ProfileValidator`, and `ProfileKvEncoder`**

- [ ] **Step 4: Run test to verify pass**

Run: `dotnet test host/DarkLorChanger.sln --filter ProfileCoherenceTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add host/DarkLor.Core/ host/DarkLor.Tests/ProfileCoherenceTests.cs
git commit -m "feat(host): add coherent profile generator, validator, and SHA-256 profile.kv encoder"
```

---

### Task 3: `DarkLorRpcClient`, ADB Forward Manager & In-Process `MockDarkLordServer`

**Files:**
- Create: `host/DarkLor.Core/Adb/IAdbTransport.cs`
- Create: `host/DarkLor.Core/Adb/AdbProcessTransport.cs`
- Create: `host/DarkLor.Core/Rpc/DarkLorRpcClient.cs`
- Create: `host/DarkLor.Core/Rpc/RpcFraming.cs`
- Create: `host/DarkLor.Tests/Harness/MockDarkLordServer.cs`
- Test: `host/DarkLor.Tests/DarkLorRpcClientTests.cs`

**Interfaces:**
- Consumes: `shared/schema/rpc-v1.md`, `ProfileV1`, `WipeSpec`, `ProxySpec`
- Produces:
  - `class DarkLorRpcClient : IAsyncDisposable`: `ConnectAndAuthenticateAsync(string hwSerial, string secretHex, CancellationToken ct)`, `GetStatusAsync(...)`, `SetProfileAsync(...)`, `ApplyAndRebootAsync(ProfileV1, WipeSpec, ProxyAction, ProxySpec?, TimeSpan bootTimeout, CancellationToken ct)`, `HotUpdateSimAsync(...)`, `HotUpdateLocationAsync(...)`, `SetProxyAsync(...)`, `ClearProxyAsync(...)`, `SetKeyboxAsync(byte[] xml, ...)`, `SetPifAsync(string pifJson, ...)`, `SetBatteryAsync(...)`, `BackupStreamAsync(BackupRequest, Stream dest, ...)`, `RestoreStreamAsync(Stream src, long bytes, ...)`, `RunSelfAuditAsync(...)`
  - `class MockDarkLordServer : IAsyncDisposable` (listens on loopback ephemeral TCP port, speaks exact RPC v1 framing + HMAC-SHA256 nonce auth + simulates reboot delay & stream transfer/abort for tests!)

- [ ] **Step 1: Write failing tests in `host/DarkLor.Tests/DarkLorRpcClientTests.cs`**

Tests to include:
- `Authenticate_SucceedsWithValidSecret_AndFailsWithWrongSecret`: verifies HMAC-SHA256 challenge-response handshake against `MockDarkLordServer`.
- `ApplyAndReboot_TearsDownStaleForward_WaitsOnline_AndReauthenticates` *(Review Focus #2)*: simulates server closing connection on `APPLY_AND_REBOOT`, transport reporting `offline` then `device`, and asserts `RemoveForwardAsync` + fresh `ForwardAsync` + new `AUTH_CHALLENGE` succeeds within timeout.
- `ApplyAndReboot_ThrowsTimeout_WhenDeviceNeverReturnsOnline` *(Review Focus #2)*: verifies clean `TimeoutException` and forward cleanup.
- `BackupAndRestoreStream_RoundTripsBinaryPayload_ExactBytes`: transfers 256 KB binary stream over `BACKUP_STREAM` / `RESTORE_STREAM` and asserts SHA-256 identity.

- [ ] **Step 2: Run test to verify failure**

Run: `dotnet test host/DarkLorChanger.sln --filter DarkLorRpcClientTests`
Expected: FAIL.

- [ ] **Step 3: Implement `AdbProcessTransport`, `RpcFraming`, `DarkLorRpcClient`, and `MockDarkLordServer`**

Ensure every `adb -s <hwSerial>` call enforces explicit hardware serial targeting, releases `adb forward --remove` in `finally`, and uses constant-time HMAC generation via `HMACSHA256`.

- [ ] **Step 4: Run test to verify pass**

Run: `dotnet test host/DarkLorChanger.sln --filter DarkLorRpcClientTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add host/DarkLor.Core/Adb/ host/DarkLor.Core/Rpc/ host/DarkLor.Tests/
git commit -m "feat(host): implement authenticated DarkLorRpcClient, ADB forwarder, and MockDarkLordServer"
```

---

### Task 4: `DeviceManager`, `DeviceJobCoordinator` & `ProxyGeoService`

**Files:**
- Create: `host/DarkLor.Core/Devices/DeviceManager.cs`
- Create: `host/DarkLor.Core/Devices/DeviceJobCoordinator.cs`
- Create: `host/DarkLor.Core/Proxy/ProxyGeoService.cs`
- Test: `host/DarkLor.Tests/CoordinatorAndProxyTests.cs`

**Interfaces:**
- Consumes: `IAdbTransport`, `DarkLorRpcClient`
- Produces:
  - `DeviceManager.ScanDevicesAsync()` returning connected devices keyed strictly by immutable hardware ADB serial
  - `DeviceJobCoordinator.TryRunWriteAsync(string hwSerial, string opName, Func<CancellationToken, Task> work, CancellationToken ct)` returning `(bool Accepted, string ErrorCode, string Message)` (`DEVICE_BUSY` on overlap!)
  - `ProxyGeoService.ProbeAndResolveAsync(string rawProxySpec, TimeSpan timeout, CancellationToken ct)` returning `ProxyProbeResult` (`Reachable`, `DetectedScheme` `socks5|http`, `ExitIp`, `CountryIso`, `City`, `Latitude`, `Longitude`, `Timezone`)

- [ ] **Step 1: Write failing tests in `host/DarkLor.Tests/CoordinatorAndProxyTests.cs`**

Tests to include:
- `JobCoordinator_RejectsConcurrentWriteOnSameSerial_WithDeviceBusy_AllowsDistinctSerials` *(Review Focus #1)*: starts two writes on `R28M100001A` -> second returns `(false, "DEVICE_BUSY", ...)`; concurrent write on `R28M100002B` executes in parallel and succeeds.
- `ProxyGeoService_AutoDetectsSocks5AndHttp_AndBlocksDeadProxyBeforeFailClosed` *(Review Focus #4)*: local test listener validates SOCKS5 greeting (`0x05 0x01 0x00`) vs HTTP `CONNECT`; unreachable port returns `Reachable == false` and `ApplyProxyWithGuardAsync` refuses to push `fail_closed=true` unless `force=true`.
- `ClearProxy_SucceedsOverUsbRpc_EvenWhenFailClosedActive` *(Review Focus #4)*: verifies `CLEAR_PROXY` sends directly over `DarkLorRpcClient` without requiring phone network connectivity.

- [ ] **Step 2: Run test to verify failure**

Run: `dotnet test host/DarkLorChanger.sln --filter CoordinatorAndProxyTests`
Expected: FAIL.

- [ ] **Step 3: Implement `DeviceManager`, `DeviceJobCoordinator`, and `ProxyGeoService`**

- [ ] **Step 4: Run test to verify pass**

Run: `dotnet test host/DarkLorChanger.sln --filter CoordinatorAndProxyTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add host/DarkLor.Core/Devices/ host/DarkLor.Core/Proxy/ host/DarkLor.Tests/CoordinatorAndProxyTests.cs
git commit -m "feat(host): add multi-device job coordinator and proxy probe/GeoIP service"
```

---

### Task 5: Streaming Backup/Restore Manager, `AuditComparator` & Live PIF Service

**Files:**
- Create: `host/DarkLor.Core/Backup/BackupManager.cs`
- Create: `host/DarkLor.Core/Audit/AuditComparator.cs`
- Create: `host/DarkLor.Core/Integrity/PifCatalogService.cs`
- Test: `host/DarkLor.Tests/BackupAndAuditTests.cs`

**Interfaces:**
- Consumes: `DarkLorRpcClient`, `ProfileV1`, `AuditReportV1`, `BackupManifestV1`
- Produces:
  - `BackupManager.BackupAsync(string hwSerial, BackupOptions opts, CancellationToken ct)` (writes `<name>.tar.zst.part` + atomic rename to `<name>.tar.zst` + `<name>.meta.json`; deletes `.part` on error/cancel)
  - `BackupManager.ListBackups(string rootDir)` / `RestoreAsync(string hwSerial, string backupPath, CancellationToken ct)` (rejects non-`darklor-v1` archives)
  - `AuditSummary AuditComparator.Compare(ProfileV1 expected, AuditReportV1 observed)` returning per-layer pass/fail checks (`Kernel`, `Properties`, `NativeGfxDrm`, `Framework`, `StealthIntegrity`, plus `KEYBOX_MISSING` warning and `sdk_spoof_mode`-aware SDK/Release assertions)
  - `PifCatalogService.ParseAndValidatePifJson(string json)` (checks `<1 year` `SECURITY_PATCH` freshness)

- [ ] **Step 1: Write failing tests in `host/DarkLor.Tests/BackupAndAuditTests.cs`**

Tests to include:
- `Backup_DeletesPartialFile_WhenStreamAbortsMidTransfer` *(Review Focus #2)*: `MockDarkLordServer` drops TCP mid-stream -> asserts `BackupAsync` throws AND zero `.tar.zst.part` / `.tar.zst` files remain on disk.
- `Restore_RejectsLegacyMiChangerFolder_RequiringDarklorV1Format`: passing folder containing `mi_info.json` without `darklor-v1` manifest fails cleanly with `UNSUPPORTED_BACKUP_FORMAT`.
- `AuditComparator_PassesClean5LayerReport_AndFlagsLeaksAndMissingKeybox`: verifies clean report passes; flags `exynos9810` leak in `cpuinfo`, `transport_vpn=true`, `adb_enabled_visible="1"`, `widevine_uid` unchanged from previous profile, and `KEYBOX_MISSING` when `keybox_loaded == false`; honors `upward_safe` (`observed.sdk == 33 && observed.release == expected.release`).

- [ ] **Step 2: Run test to verify failure**

Run: `dotnet test host/DarkLorChanger.sln --filter BackupAndAuditTests`
Expected: FAIL.

- [ ] **Step 3: Implement `BackupManager`, `AuditComparator`, and `PifCatalogService`**

- [ ] **Step 4: Run test to verify pass**

Run: `dotnet test host/DarkLorChanger.sln --filter BackupAndAuditTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add host/DarkLor.Core/Backup/ host/DarkLor.Core/Audit/ host/DarkLor.Core/Integrity/ host/DarkLor.Tests/BackupAndAuditTests.cs
git commit -m "feat(host): add atomic streaming BackupManager, 5-layer AuditComparator, and PIF validator"
```

---

### Task 6: Local HTTP REST API (`DarkLor.Api` — MiChanger-Compatible Superset)

**Files:**
- Create: `host/DarkLor.Api/DarkLorApiServer.cs`
- Create: `host/DarkLor.Api/Models/ApiResultDto.cs`
- Create: `host/DarkLor.Api/Routes/MiChangerCompatRoutes.cs`
- Create: `host/DarkLor.Api/Routes/DarkLorExtensionRoutes.cs`
- Test: `host/DarkLor.Tests/DarkLorApiTests.cs`

**Interfaces:**
- Consumes: `ProfileCoherenceGenerator`, `ProfileValidator`, `DeviceJobCoordinator`, `DarkLorRpcClient`, `ProxyGeoService`, `BackupManager`, `AuditComparator`, `PifCatalogService`
- Produces:
  - Local Kestrel server (`http://127.0.0.1:<port>`) exposing:
    - MiChanger-compatible GET routes: `/test`, `/change`, `/changesimonly`, `/changelocationonly`, `/backuponly`, `/backup`, `/getlist`, `/restore`, `/setproxy`, `/clearproxy`, `/setsocks`, `/clearsocks`, `/getcarrier`, `/installapp`, `/updateintegrityfix` (returning `{Name, Success, Message, ProcessTime}` matching MiChanger's `api_doc_vi.txt`)
    - DarkLor extension routes: `GET /audit?serial=...`, `GET /profile?serial=...`, `POST /setkeybox?serial=...`, `POST /setpif?serial=...`, `POST /setbattery?serial=...`

- [ ] **Step 1: Write failing integration tests in `host/DarkLor.Tests/DarkLorApiTests.cs`**

Tests to include (using Kestrel test server wired to `MockDarkLordServer`):
- `TestEndpoint_ReturnsMiChangerResultSchema`: `GET /test` -> `{Name:"TEST", Success:true, ...}`.
- `Change_DecodesSpecialChars_CustomCarrier_AndRejectsMissingSerial` *(Review Focus #5)*: tests `filter_model=Pixel%208`, `filter_carrier=AT%26T%20Wireless%20Inc.-680`, `custom_carrier=T-Mobile|310160&filter_country=us`, and missing `serial` -> `Success:false, Message:"MISSING_SERIAL"`.
- `Change_HonorsFactoryResetAndSdkModeParameters`: verifies `factory_reset=true&sdk_mode=pin_a13` sends `WipeSpec.Mode="factory_reset"` and `SdkSpoofMode.PinA13` to `MockDarkLordServer`.
- `SetSocks_ClearSocks_Audit_AndSetKeybox_EndToEnd`: verifies full JSON responses and audit matrix returned by `GET /audit`.

- [ ] **Step 2: Run test to verify failure**

Run: `dotnet test host/DarkLorChanger.sln --filter DarkLorApiTests`
Expected: FAIL.

- [ ] **Step 3: Implement `DarkLorApiServer`, `ApiResultDto`, `MiChangerCompatRoutes`, and `DarkLorExtensionRoutes`**

- [ ] **Step 4: Run test to verify pass**

Run: `dotnet test host/DarkLorChanger.sln --filter DarkLorApiTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add host/DarkLor.Api/ host/DarkLor.Tests/DarkLorApiTests.cs
git commit -m "feat(host): implement MiChanger-compatible local HTTP API superset and DarkLor extensions"
```

---

### Task 7: Embedded Scrcpy Viewer & App/Script Runner (`DarkLor.Scrcpy` + `DarkLor.Core`)

**Files:**
- Create: `host/DarkLor.Scrcpy/FFmpegInit.cs`
- Create: `host/DarkLor.Scrcpy/H264Decoder.cs`
- Create: `host/DarkLor.Scrcpy/Protocol/ControlMessageSerializer.cs`
- Create: `host/DarkLor.Scrcpy/Wire/VideoStreamReader.cs`
- Create: `host/DarkLor.Scrcpy/ScrcpyDeviceSession.cs`
- Create: `host/DarkLor.Scrcpy/ScrcpyVideoControl.cs`
- Create: `host/DarkLor.Core/Automation/AppInstallerService.cs`
- Create: `host/DarkLor.Core/Automation/ScriptRunnerService.cs`
- Test: `host/DarkLor.Tests/ScrcpyAndAutomationTests.cs`

**Interfaces:**
- Consumes: `host/Assets/scrcpy-server.jar`, `host/Assets/ffmpeg-x64/`, `IAdbTransport`
- Produces:
  - `ScrcpyVideoControl` (WinForms `Control` binding to a `ScrcpyDeviceSession` for live low-latency video + touch/key/clipboard injection)
  - `AppInstallerService.InstallAsync(string hwSerial, string apkOrXapkPath, CancellationToken ct)` (supports `.apk` and split `.xapk` extraction with `base.apk` first)
  - `ScriptRunnerService.ExecuteAsync(string hwSerial, string scriptText, CancellationToken ct)` (supports `tap`, `swipe`, `text`, `key`, `open`, `sleep`, `shell` actions cleanly without blocking UI thread)

- [ ] **Step 1: Write failing tests in `host/DarkLor.Tests/ScrcpyAndAutomationTests.cs`**

Tests to include:
- `ControlMessageSerializer_EncodesTouchAndKeyPackets_ExactScrcpyWireFormat`: verifies touch down/move/up and keycode byte frames.
- `AppInstaller_OrdersBaseApkFirst_ForXapkArchive`: creates temporary `.xapk` zip containing `config.arm64_v8a.apk` + `base.apk` -> asserts `install-multiple` receives `base.apk` first.
- `ScriptRunner_ParsesAndExecutesOrderedCommands_RespectsCancellation`: runs multi-line script against fake `IAdbTransport`, asserts exact command sequence and cancellation stop.

- [ ] **Step 2: Run test to verify failure**

Run: `dotnet test host/DarkLorChanger.sln --filter ScrcpyAndAutomationTests`
Expected: FAIL.

- [ ] **Step 3: Port clean Scrcpy pipeline from MiChanger (stripped of licensing/telemetry) and implement `AppInstallerService` + `ScriptRunnerService`**

- [ ] **Step 4: Run test to verify pass**

Run: `dotnet test host/DarkLorChanger.sln --filter ScrcpyAndAutomationTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add host/DarkLor.Scrcpy/ host/DarkLor.Core/Automation/ host/DarkLor.Tests/ScrcpyAndAutomationTests.cs
git commit -m "feat(host): add embedded Scrcpy viewer, APK/XAPK installer, and script runner"
```

---

### Task 8: Windows `.NET 10` WinForms UI (`DarkLor.UI`, vi-VN + en-US) & Release Publish Verification

**Files:**
- Create: `host/DarkLor.UI/Program.cs`
- Create: `host/DarkLor.UI/MainForm.cs`
- Create: `host/DarkLor.UI/Tabs/DevicesChangeTab.cs`
- Create: `host/DarkLor.UI/Tabs/BackupRestoreTab.cs`
- Create: `host/DarkLor.UI/Tabs/IntegrityAuditTab.cs`
- Create: `host/DarkLor.UI/Tabs/AppsScriptsTab.cs`
- Create: `host/DarkLor.UI/Tabs/ApiSettingsTab.cs`
- Create: `host/DarkLor.UI/Dialogs/RemoteScreenForm.cs`
- Create: `host/DarkLor.UI/Localization/Strings.cs`
- Test: `host/DarkLor.Tests/UiSmokeTests.cs`

**Interfaces:**
- Consumes: All services from `DarkLor.Core`, `DarkLor.Api`, `DarkLor.Scrcpy`
- Produces: Self-contained Windows x64 executable `DarkLorChanger.exe` with 5 modular tabs, live multi-device table, SDK spoof mode selector (`strict_match | downward_full | upward_safe | pin_a13`), Proxy Auto-Geo + Fail-Closed status badge, 1-click `CLEAR_PROXY`, Keybox/PIF loader, 5-layer visual Self-Audit pass/fail grid, and live HTTP API toggle.

- [ ] **Step 1: Write failing UI construction & localization smoke test in `host/DarkLor.Tests/UiSmokeTests.cs`**

Verify `Strings.Get("Tab_Devices", "vi-VN")` and `"en-US"` return non-empty localized labels for every tab/button key, and `MainForm` instantiates cleanly on an STA thread with mock services (all 5 tabs created, zero unhandled exceptions, clean `Dispose()`).

- [ ] **Step 2: Run test to verify failure**

Run: `dotnet test host/DarkLorChanger.sln --filter UiSmokeTests`
Expected: FAIL.

- [ ] **Step 3: Implement `Program.cs`, `MainForm.cs`, all 5 modular tab UserControls, `RemoteScreenForm.cs`, and `Strings.cs`**

Keep each tab as its own focused `UserControl` (avoiding MiChanger's 530 KB monolithic `MainForm.cs`!). Bind async operations through `DeviceJobCoordinator` with per-row progress & cancellation.

- [ ] **Step 4: Run full test suite and release build/publish verification**

Run:
```powershell
dotnet test host/DarkLorChanger.sln -c Release --verbosity normal
dotnet publish host/DarkLor.UI/DarkLor.UI.csproj -c Release -r win-x64 --self-contained false -o host/dist/win-x64
```
Expected: 100% tests PASS, zero build warnings treated as errors, `host/dist/win-x64/DarkLorChanger.exe` emitted alongside `Assets/` and `shared/catalogs/`.

- [ ] **Step 5: Commit**

```bash
git add host/DarkLor.UI/ host/DarkLor.Tests/UiSmokeTests.cs
git commit -m "feat(host): build modular 5-tab .NET 10 WinForms UI with vi-VN/en-US localization"
```
