# Google One Offer Eligibility & Identity Unification Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Eliminate all remaining Java/Native/Settings/Telephony/GSF identity mismatches across `gms.unstable`, `vending`, `gms`, and `com.google.android.apps.subscriptions.red` so Google One's `GetSponsoredMembershipEligibility` and `GetInterventions` flows receive a 100% coherent device, carrier, GSF, and DroidGuard (`google_one_android_offer_redemption`) identity.

**Architecture:** Unify Bionic native property hooks, `DarkLorProfileCache` Java `Build.*` fields, `DarkLorSettingsHooks` (`device_name`/`bluetooth_name`), and `DarkLorTelephonyIdentity` (`getSimCarrierId`/`getGroupIdLevel1`) under a single `shouldUsePifSplit` contract (`profile.kv` in `unified` mode with Keybox; sanitized `pif.json` in `pif_split` fallback). Synchronize `TELEPHONY_CARRIER_ID` (`Lxnl.i`) with `TELEPHONY_OPERATOR_NUMERIC` (`Lxnr.b`/`Lxnr.c`) and clean stale `content://com.google.settings/partner` (`client_id` / `program_client_id`) on profile change.

**Tech Stack:** C++17 (`bionic`, `keystore2`, `darklord` daemon), Java 11 (`frameworks/base`, `SettingsProvider`, `frameworks/opt/telephony`), C# .NET 8 (`DarkLor.Core`, `DarkLor.UI`, `DarkLor.Tests`), Python (`pytest` ROM patch gates).

**Spec:** `C:\Users\tranm\.gemini\antigravity\brain\ca4180d1-96ca-4697-8d4d-4a3b276f4be3\implementation_plan.md`

## Global Constraints

- Patch files under `rom/patches/` MUST use pure LF (`\n`) line endings and exact unified-diff hunk line counts verified by `pytest rom/tests/test_mismatch_native_patches.py`.
- Untrusted app processes (`UID >= 10000`) MUST NOT perform direct file I/O on `/cache/darklor/*`; all profile/PIF state is preloaded in Zygote (`DarkLorProfileCache` and `bionic` `darklor_preload_*`).
- `Build.VERSION.SDK_INT` MUST remain clamped to `<= 33` for `system_server`, `com.google.android.gms`, and `com.android.vending` to prevent `NoSuchMethodError` on Android 13 `framework.jar`; only packages in `BUILD_JAVA_SDK_ALLOWLIST` may see `SDK_INT > 33` in Java.
- No synthetic/fabricated device fingerprints; all profiles come from audited OTA/device catalogs (`shared/catalogs/audited-profiles.json`).

## Review Focus

1. **`Build.SOC_MODEL` vs `ro.soc.model` in `pif_split` mode:** When `pif.json` omits `SOC_MODEL`, `DarkLorProfileCache.buildGmsUnstablePifMap` previously set `BUILD_SOC_MODEL = "unknown"` while Bionic `darklor_finalize_pif_derived_fields` set `ro.soc.model = pif->board` (`"bluejay"`). Both layers must derive the exact same non-empty SoC model string (`board`/`device`).
2. **`Settings.Global.device_name` & `bluetooth_name` in `pif_split` mode:** `DarkLorSettingsHooks` runs inside `system_server` (`UID 1000`), so calling `DarkLorProfileCache.deviceName("")` without the caller package returned `profile.kv`'s `"Xiaomi 17T"` even when `com.google.android.gms` or `com.android.vending` was running in `pif_split` mode as `"Pixel 6a"`. `DarkLorSettingsHooks` must resolve `device_name`/`bluetooth_name` per `callingPackage`.
3. **Contradictory `sim_carrier_id = -1` (`Lxnl.i`) vs `sim_operator = 45204` (`Lxnr`) in Google One `GetSponsoredMembershipEligibilityRequest`:** `Lmbt.a()` calls `TelephonyManager.getSimCarrierId()` while `Lmbt.b()` calls `TelephonyManager.getSimOperator()`. Without a physical SIM, `getSimCarrierId()` returned `-1` while `getSimOperator()` returned `"45204"`. `TelephonyManager.getSimCarrierId()` and `SubscriptionInfo.getCarrierId()` must return the deterministic AOSP carrier ID matching `TELEPHONY_OPERATOR_NUMERIC`.
4. **LineageOS `init.svc.adb_root` property leak:** `darklor_is_hidden_prop` hid `init.svc.adbd` but missed `init.svc.adb_root` and `init.svc_debug_pid.adb_root`.
5. **Stale `client_id=android-google` in GSF `googlesettings.db` (`content://com.google.settings/partner`):** Switching from a Pixel profile to Xiaomi without updating `partner` table `client_id` leaves `client_id=android-google` while `ro.com.google.clientidbase=android-xiaomi`.

---

### Task 1: Unify Bionic & Framework PIF-Split SoC Derivation and Hide `adb_root` Props

**Files:**
- Modify: `rom/patches/bionic/0001-bionic-per-uid-sdk-hook.patch`
- Modify: `rom/patches/frameworks_base/0001-darklor-profile-cache-and-build-pif-sdk.patch`
- Test: `rom/tests/test_mismatch_native_patches.py`
- Test: `rom/tests/test_mismatch_java_patches.py`

**Interfaces:**
- Consumes: `DarklorPifState` in `bionic`, `preloadedPif` map in `DarkLorProfileCache.java`
- Produces:
  - `darklor_is_hidden_prop(const char* name)` hiding `"init.svc.adb_root"` and `"init.svc_debug_pid.adb_root"`
  - Identical `BUILD_SOC_MANUFACTURER` / `BUILD_SOC_MODEL` derivation in `DarkLorProfileCache.buildGmsUnstablePifMap(Map<String, String>)` and `darklor_finalize_pif_derived_fields(DarklorPifState*)`
  - `DarkLorProfileCache.deviceNameForPackage(String packageName, String fallback)` and `DarkLorProfileCache.bluetoothNameForPackage(String packageName, String fallback)`

- [ ] **Step 1: Write failing tests in `rom/tests/test_mismatch_native_patches.py` and `rom/tests/test_mismatch_java_patches.py`**

```python
# In rom/tests/test_mismatch_native_patches.py::test_bionic_hides_adbd_usb_props_and_overrides_telephony_timezone_and_soc
for hidden in (
    '"init.svc.adbd"',
    '"init.svc_debug_pid.adbd"',
    '"init.svc.adb_root"',
    '"init.svc_debug_pid.adb_root"',
    '"persist.adb.tls_server.enable"',
    '"service.adb.tls.port"',
    '"persist.adb.wifi.guid"',
):
    assert hidden in hid_body, f"darklor_is_hidden_prop missing {hidden}"
```

```python
# In rom/tests/test_mismatch_java_patches.py::test_0001_pif_split_clears_soc_and_hardware_leaks_in_build_gms_unstable_pif_map
pif_idx = p.index("private static Map<String, String> buildGmsUnstablePifMap(")
pif_end = p.index("\n+    }", pif_idx)
pif_body = p[pif_idx:pif_end]
assert 'certified.put("BUILD_SOC_MODEL", resolvedBoard)' in pif_body
assert "public static String deviceNameForPackage(String packageName, String fallback)" in p
assert "public static String bluetoothNameForPackage(String packageName, String fallback)" in p
```

- [ ] **Step 2: Run pytest to verify the new assertions fail**

Run: `pytest rom/tests/test_mismatch_native_patches.py rom/tests/test_mismatch_java_patches.py -v`
Expected: FAIL on missing `"init.svc.adb_root"`, `certified.put("BUILD_SOC_MODEL", resolvedBoard)`, and `deviceNameForPackage`.

- [ ] **Step 3: Update `rom/patches/bionic/0001-bionic-per-uid-sdk-hook.patch` and `rom/patches/frameworks_base/0001-darklor-profile-cache-and-build-pif-sdk.patch`**

1. In `rom/patches/bionic/0001-bionic-per-uid-sdk-hook.patch`:
   - Add `strcmp(name, "init.svc.adb_root") == 0 || strcmp(name, "init.svc_debug_pid.adb_root") == 0` to `darklor_is_hidden_prop(const char* name)`.
   - Recalculate the unified diff hunk line count in `@@ -... +... @@` and keep LF line endings.
2. In `rom/patches/frameworks_base/0001-darklor-profile-cache-and-build-pif-sdk.patch`:
   - In `buildGmsUnstablePifMap(Map<String, String> preloadedPif)`: resolve `resolvedBoard = !TextUtils.isEmpty(preloadedPif.get("BUILD_BOARD")) ? preloadedPif.get("BUILD_BOARD") : resolvedDevice;` and set `certified.put("BUILD_SOC_MODEL", !TextUtils.isEmpty(resolvedBoard) ? resolvedBoard : Build.UNKNOWN);` and `certified.put("BUILD_SOC_MANUFACTURER", "google".equalsIgnoreCase(resolvedBrand) ? "Google" : (!TextUtils.isEmpty(resolvedBrand) ? resolvedBrand : Build.UNKNOWN));` so Java `Build.SOC_MODEL` and `Build.SOC_MANUFACTURER` match Bionic `darklor_finalize_pif_derived_fields` 1:1.
   - Add `deviceNameForPackage(String packageName, String fallback)` and `bluetoothNameForPackage(String packageName, String fallback)`: when `shouldUsePifSplitLocked()` is true and `packageName` is `"com.google.android.gms"` or `"com.android.vending"`, return `sPreloadedPif.get("BUILD_MODEL")` (if non-empty) before falling back to `deviceName(fallback)` / `bluetoothName(fallback)`.

- [ ] **Step 4: Run pytest to verify all patch tests and hunk counts pass**

Run: `pytest rom/tests/test_mismatch_native_patches.py rom/tests/test_mismatch_java_patches.py -v`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add rom/patches/bionic/0001-bionic-per-uid-sdk-hook.patch rom/patches/frameworks_base/0001-darklor-profile-cache-and-build-pif-sdk.patch rom/tests/test_mismatch_native_patches.py rom/tests/test_mismatch_java_patches.py
git commit -m "fix(rom): unify pif_split Build.SOC_MODEL with bionic and hide init.svc.adb_root"
```

---

### Task 2: Package-Aware `SettingsProvider` Device Name & Coherent Telephony `getSimCarrierId` / `getGroupIdLevel1`

**Files:**
- Modify: `rom/patches/frameworks_base/0002-darklor-settings-adb-hide-and-ssaid.patch`
- Modify: `rom/patches/frameworks_base/0001-darklor-profile-cache-and-build-pif-sdk.patch`
- Modify: `rom/patches/frameworks_opt_telephony/0001-darklor-telephony-sim-cellinfo.patch`
- Test: `rom/tests/test_mismatch_java_patches.py`
- Test: `rom/tests/test_layer3_patches.py`

**Interfaces:**
- Consumes: `DarkLorProfileCache.deviceNameForPackage(String, String)`, `DarkLorProfileCache.bluetoothNameForPackage(String, String)`, `DarkLorProfileCache.telephony(String, String)`
- Produces:
  - `DarkLorSettingsHooks.resolveSpoofedGlobalSetting(String name, String callingPackage)`
  - `DarkLorSettingsHooks.resolveSpoofedSecureSetting(String name, String callingPackage)`
  - `DarkLorProfileCache.simCarrierId(int fallback)` and `DarkLorTelephonyIdentity.carrierId()` returning deterministic positive AOSP carrier IDs matching `TELEPHONY_OPERATOR_NUMERIC` (or `TELEPHONY_CARRIER_ID`)
  - `PhoneSubInfoController.getGroupIdLevel1ForSubscriber(int, String, String)` hook preventing null-phone log spam on SIM-less devices

- [ ] **Step 1: Write failing tests in `rom/tests/test_mismatch_java_patches.py`**

```python
def test_0002_settings_provider_passes_calling_package_for_pif_split_coherence():
    p = _patch("frameworks_base", "0002-darklor-settings-adb-hide-and-ssaid.patch")
    assert "static String resolveSpoofedGlobalSetting(String name, String callingPackage)" in p
    assert "static String resolveSpoofedSecureSetting(String name, String callingPackage)" in p
    assert "DarkLorProfileCache.deviceNameForPackage(callingPackage," in p
    assert "DarkLorProfileCache.bluetoothNameForPackage(callingPackage," in p

def test_telephony_patches_spoof_sim_carrier_id_and_gid1():
    p_base = _patch("frameworks_base", "0001-darklor-profile-cache-and-build-pif-sdk.patch")
    p_tel = _patch("frameworks_opt_telephony", "0001-darklor-telephony-sim-cellinfo.patch")
    assert "public static int simCarrierId(int fallback)" in p_base
    assert "static int carrierId()" in p_tel
    assert "getGroupIdLevel1ForSubscriber" in p_tel
```

- [ ] **Step 2: Run pytest to verify the new tests fail**

Run: `pytest rom/tests/test_mismatch_java_patches.py -v`
Expected: FAIL on missing `callingPackage` signature and `simCarrierId` / `carrierId` hooks.

- [ ] **Step 3: Implement package-aware Settings hooks and Telephony `simCarrierId` + `gid1` hooks**

1. In `rom/patches/frameworks_base/0002-darklor-settings-adb-hide-and-ssaid.patch`:
   - Update `resolveSpoofedGlobalSetting(String name, String callingPackage)` and `resolveSpoofedSecureSetting(String name, String callingPackage)` to call `DarkLorProfileCache.deviceNameForPackage(callingPackage, "")` and `DarkLorProfileCache.bluetoothNameForPackage(callingPackage, devName)`.
   - Pass `getCallingPackage()` at all 4 call sites in `SettingsProvider.java`.
2. In `rom/patches/frameworks_base/0001-darklor-profile-cache-and-build-pif-sdk.patch` & `rom/patches/frameworks_opt_telephony/0001-darklor-telephony-sim-cellinfo.patch`:
   - Add `DarkLorProfileCache.simCarrierId(int fallback)` reading `TELEPHONY_CARRIER_ID` (with MCC/MNC lookup table fallback: `45204` -> `1989`, `45202` -> `1990`, `45201` -> `1991`, `311480`/`311284` -> `1839`, `310260` -> `1187`, `310410` -> `1`, `23415` -> `29`, `26201` -> `3`, `44010` -> `1506`, `45005` -> `1892`, or `1839` default when `TELEPHONY_OPERATOR_NUMERIC` is non-empty).
   - In `DarkLorTelephonyIdentity.buildSyntheticSubscriptionInfo(int slotIndex)`: pass `carrierId()` to the `SubscriptionInfo` constructor (or `setCarrierId(carrierId())`).
   - In `PhoneSubInfoController.java`: hook `getGroupIdLevel1ForSubscriber(int subId, String callingPackage, String callingFeatureId)` to return `DarkLorTelephonyIdentity.gid1(null)` when `DarkLorTelephonyIdentity.isCallerAppUid() && DarkLorTelephonyIdentity.isEnabled()`.
   - Hook `SubscriptionController.getSubscriptionProperty` / `TelephonyManager.getSimCarrierId()` via `DarkLorProfileCache.simCarrierId(fallback)` so `Lmbt.a()` (`Lxnl.i`) in Google One always matches `Lmbt.b()` (`Lxnr`).

- [ ] **Step 4: Run all ROM Python patch tests**

Run: `pytest rom/tests/ -v`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add rom/patches/frameworks_base/0001-darklor-profile-cache-and-build-pif-sdk.patch rom/patches/frameworks_base/0002-darklor-settings-adb-hide-and-ssaid.patch rom/patches/frameworks_opt_telephony/0001-darklor-telephony-sim-cellinfo.patch rom/tests/test_mismatch_java_patches.py
git commit -m "fix(rom): make Settings device_name package-aware and spoof Telephony simCarrierId/gid1"
```

---

### Task 3: Host `TELEPHONY_CARRIER_ID` Emission & Daemon GSF Partner `client_id` Synchronization

**Files:**
- Modify: `host/DarkLor.Core/Models/ProfileV1.cs`
- Modify: `host/DarkLor.Core/Profiles/ProfileCoherenceGenerator.cs`
- Modify: `host/DarkLor.Core/Profiles/ProfileKvEncoder.cs`
- Modify: `host/DarkLor.Tests/MismatchUnificationTests.cs`
- Modify: `rom/vendor/darklor/daemon/src/rpc_protocol.cpp`
- Modify: `rom/vendor/darklor/daemon/tests/test_daemon_ops.cpp`
- Modify: `rom/vendor/darklor/init/darklor_boot_screen.sh`

**Interfaces:**
- Consumes: `ProfileV1.Telephony`, `ProfileKvEncoder.Encode(ProfileV1)`, `ApplyRuntimeProfileSettings` in `rpc_protocol.cpp`
- Produces:
  - `TELEPHONY_CARRIER_ID=<int>` in `profile.kv`
  - `com.google.android.apps.subscriptions.red` included in standard GSF/GMS identity reset package list
  - `darklor_boot_screen.sh` & `ApplyRuntimeProfileSettings` syncing `client_id` (`android-<brand>`) into `content://com.google.settings/partner`

- [ ] **Step 1: Write failing tests in `host/DarkLor.Tests/MismatchUnificationTests.cs` and `rom/vendor/darklor/daemon/tests/test_daemon_ops.cpp`**

```csharp
// In host/DarkLor.Tests/MismatchUnificationTests.cs
[Fact]
public void ProfileCoherenceGenerator_EmitsConsistentTelephonyCarrierId_ForOperatorNumeric()
{
    var generator = new ProfileCoherenceGenerator();
    var vnProfile = generator.Generate(new ProfileFilter { Brand = "Xiaomi", Model = "2602DPT53G", CountryIso = "vn" }, new Random(42));
    Assert.True(vnProfile.Telephony.CarrierId > 0);
    var kv = ProfileKvEncoder.Encode(vnProfile);
    Assert.Contains($"TELEPHONY_CARRIER_ID={vnProfile.Telephony.CarrierId}\n", kv);
}
```

- [ ] **Step 2: Run `dotnet test` to verify the new test fails**

Run: `dotnet test host/DarkLor.Tests/DarkLor.Tests.csproj --filter MismatchUnificationTests`
Expected: FAIL (`TelephonySection` does not yet contain `CarrierId` / `TELEPHONY_CARRIER_ID`).

- [ ] **Step 3: Implement `CarrierId` in `ProfileV1.cs`, `ProfileCoherenceGenerator.cs`, `ProfileKvEncoder.cs`, and GSF `partner` sync in `rpc_protocol.cpp` & `darklor_boot_screen.sh`**

1. Add `public int CarrierId { get; init; }` to `TelephonySection` in `host/DarkLor.Core/Models/ProfileV1.cs`.
2. In `ProfileCoherenceGenerator.cs`: populate `CarrierId` from `OperatorNumeric` (`45204` -> `1989`, `45202` -> `1990`, `45201` -> `1991`, `311480`/`311284` -> `1839`, `310260` -> `1187`, `310410` -> `1`, etc.).
3. In `ProfileKvEncoder.cs`: emit `TELEPHONY_CARRIER_ID` when `profile.Telephony.CarrierId > 0`.
4. In `rom/vendor/darklor/init/darklor_boot_screen.sh` and `rom/vendor/darklor/daemon/src/rpc_protocol.cpp`:
   - Derive `client_id` from `PROP_RO_COM_GOOGLE_CLIENTIDBASE` (fallback `android-$(echo "$BUILD_BRAND" | tr '[:upper:]' '[:lower:]')`) and update `content://com.google.settings/partner` (`name='client_id'`) so GSF Partner DB matches `ro.com.google.clientidbase`.

- [ ] **Step 4: Run `.NET` and Python test suites**

Run: `dotnet test host/DarkLor.Tests/DarkLor.Tests.csproj && pytest rom/tests/ -v`
Expected: PASS (100% pass across all host and ROM tests)

- [ ] **Step 5: Commit**

```bash
git add host/DarkLor.Core/Models/ProfileV1.cs host/DarkLor.Core/Profiles/ProfileCoherenceGenerator.cs host/DarkLor.Core/Profiles/ProfileKvEncoder.cs host/DarkLor.Tests/MismatchUnificationTests.cs rom/vendor/darklor/daemon/src/rpc_protocol.cpp rom/vendor/darklor/daemon/tests/test_daemon_ops.cpp rom/vendor/darklor/init/darklor_boot_screen.sh
git commit -m "feat(identity): emit TELEPHONY_CARRIER_ID and sync GSF partner client_id with active profile"
```

---

### Task 4: VPS ROM Build, Odin Flash, & Live SM-G965N Verification Gate

**Files:**
- Modify: `STATE.md` (record live verification results after gate passes)

**Interfaces:**
- Consumes: All patches from Tasks 1–3, `tools/audit/live_adversarial_gate.py`, `scratch/check_g1_x17t.py`
- Produces: Built `AP_DarkLor.tar` flashed on `SM-G965N` (`2173***7ece`) passing 10-surface adversarial gate, Play Integrity check, and Google One `PartnerOnboardingActivity` verification in Zero-ADB mode (`adbd_running=False`).

- [ ] **Step 1: Sync patches & daemon sources to VPS and run `ctest` + patch application gate**

Run on VPS (`<VPS_HOST>`):
```bash
cd /root/darklor-rom-repo && bash rom/scripts/revert_patches.sh && bash rom/scripts/apply_patches.sh
ctest --test-dir /root/darklor-rom-repo/build-daemon --output-on-failure
```
Expected: All patches apply cleanly (`0` rejects) and all daemon C++ tests pass.

- [ ] **Step 2: Build incremental LineageOS 20.0 (`star2lte`) & package `AP_DarkLor.tar`**

Run on VPS:
```bash
cd /root/darklor-rom-repo && bash rom/scripts/build_vps.sh
```
Expected: `system.img`, `vendor.img`, `boot.img` built and packed into `AP_DarkLor.tar`.

- [ ] **Step 3: Flash `AP_DarkLor.tar` to `SM-G965N` (`2173***7ece`) and verify 10-surface adversarial gate in Zero-ADB**

Run:
```powershell
python tools/audit/live_adversarial_gate.py
```
Expected:
- `0` leaks across all 10 surfaces (`SM-G965*`, `star2lte`, `exynos9810`, `bluejay`, `Pixel 6a`, `android-samsung`, `LSM6DSL`, `AK09916`, `LPS22HD`, `TMD4906`, `init.svc.adb_root`).
- `gms.unstable`, `com.android.vending`, `com.google.android.apps.subscriptions.red` see identical `Build.*`, `ro.soc.*`, `Settings.Global.device_name`, and `TelephonyManager.getSimCarrierId() > 0`.

- [ ] **Step 4: Run Play Integrity & Google One (`Check for offers`) A/B verification**

1. With valid unrevoked Keybox + `INTEGRITY_IDENTITY_MODE=unified` (`Xiaomi 17T / 2602DPT53G / chagall`), wipe `com.google.android.gsf`, `com.google.android.gms`, `com.android.vending`, `com.google.android.apps.subscriptions.red` so GSF re-checkins cleanly with `client_id=android-xiaomi` and a fresh `android_id`.
2. Verify Play Integrity verdict (`MEETS_BASIC_INTEGRITY`, `MEETS_DEVICE_INTEGRITY`, `MEETS_STRONG_INTEGRITY`) in Zero-ADB (`adbd_running=False`).
3. Launch Google One (`PartnerOnboardingActivity`) and verify `GetSponsoredMembershipEligibility` response.
