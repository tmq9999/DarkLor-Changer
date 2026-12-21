import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
PATCHES = ROOT / "patches"


def _patch(*parts):
    return (PATCHES / Path(*parts)).read_text(encoding="utf-8")


def _added_lines(patch_text: str) -> str:
    return "\n".join(
        line[1:]
        for line in patch_text.splitlines()
        if line.startswith("+") and not line.startswith("+++")
    )


def _assert_valid_unified_diff_hunks(patch_text: str, label: str) -> None:
    lines = patch_text.splitlines()
    i = 0
    hunk_count = 0
    while i < len(lines):
        if lines[i].startswith("@@ "):
            hunk_count += 1
            m = re.match(r"@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@", lines[i])
            assert m, f"{label} invalid hunk header at line {i + 1}: {lines[i]}"
            exp_old = int(m.group(2)) if m.group(2) is not None else 1
            exp_new = int(m.group(4)) if m.group(4) is not None else 1
            j = i + 1
            act_old = act_new = 0
            while j < len(lines) and not lines[j].startswith(
                ("diff --git ", "@@ ", "--- ", "+++ ", "index ", "new file ", "deleted file ")
            ):
                ch = lines[j][:1]
                assert ch in ("+", "-", " ", "\\"), f"{label} bad diff prefix at line {j + 1}: {lines[j]!r}"
                if ch == "+":
                    act_new += 1
                elif ch == "-":
                    act_old += 1
                elif ch == " ":
                    act_old += 1
                    act_new += 1
                j += 1
            assert (act_old, act_new) == (exp_old, exp_new), (
                f"{label} hunk at line {i + 1} header=({exp_old},{exp_new}) actual=({act_old},{act_new})"
            )
            i = j
            continue
        i += 1
    assert hunk_count > 0, f"{label} has no hunks"


def test_native_patches_have_exact_unified_diff_hunk_counts():
    for parts in (
        ("system_core", "0001-init-early-profile-props-and-fstab-fallback.patch"),
        ("bionic", "0001-bionic-per-uid-sdk-hook.patch"),
        ("system_security_keystore2", "0001-keystore2-virtual-strongbox-and-keybox-attest.patch"),
    ):
        raw = (PATCHES / Path(*parts)).read_bytes()
        assert b"\r\n" not in raw, f"{'/'.join(parts)} must use pure LF line endings"
        _assert_valid_unified_diff_hunks(
            _patch(*parts),
            "/".join(parts),
        )


def test_bionic_unified_vs_pif_split_contract_and_explicit_only_pif_props():
    added = _added_lines(_patch("bionic", "0001-bionic-per-uid-sdk-hook.patch"))

    # Contract keys preloaded from profile.kv and pif.json.
    for key in (
        '"INTEGRITY_IDENTITY_MODE"',
        '"unified_strict"',
        '"forcePifWithKeybox"',
        '"force_pif_with_keybox"',
        '"BUILD_SOC_MANUFACTURER"',
        '"BUILD_SOC_MODEL"',
        '"TELEPHONY_OPERATOR_NUMERIC"',
        '"TELEPHONY_OPERATOR_NAME"',
        '"TELEPHONY_COUNTRY_ISO"',
        '"LOCATION_TIMEZONE"',
        '"SOC_MANUFACTURER"',
        '"SOC_MODEL"',
        '"PLATFORM"',
        '"CLIENTIDBASE"',
    ):
        assert key in added, f"bionic/0001 missing preloaded key {key}"

    # Shared darklor_use_pif_split() predicate: auto pif_split when SDK != 33 unless unified_strict.
    fn_start = added.index("bool darklor_use_pif_split()")
    fn_end = added.index("\n}", fn_start)
    fn_body = added[fn_start:fn_end]
    for guard in (
        "!g_darklor_prop_state.has_keybox",
        "g_darklor_prop_state.integrity_pif_split",
        "g_darklor_prop_state.force_pif_with_keybox == 1",
        "!darklor_profile_has_valid_release_fp()",
        "g_darklor_prop_state.integrity_unified_strict",
        "g_darklor_prop_state.sdk > 0 && g_darklor_prop_state.sdk != 33",
    ):
        assert guard in fn_body, f"darklor_use_pif_split missing guard {guard}"
    assert fn_body.index("integrity_unified_strict") < fn_body.index("sdk != 33")
    assert '":user/release-keys"' in added

    # Never fabricate hardware/board/platform/soc/clientidbase from device/brand in PIF mode.
    assert "darklor_finalize_pif_derived_fields" not in added

    # darklor_match_pif_prop only overrides hardware/board/platform/soc when explicit in pif.json,
    # while falling back for ro.com.google.clientidbase* ("android-google" on google PIF, "" otherwise)
    # and mapping *marketname -> darklor_pif_field(pif.model, kStockPifModel) against early-boot props.
    pif_start = added.index("const char* darklor_match_pif_prop(")
    pif_end = added.index("\n}", pif_start)
    pif_body = added[pif_start:pif_end]
    for explicit_guard in (
        "pif.loaded && pif.hardware[0] != '\\0'",
        "pif.loaded && pif.board[0] != '\\0'",
        "pif.loaded && pif.platform[0] != '\\0'",
        "pif.loaded && pif.soc_manufacturer[0] != '\\0'",
        "pif.loaded && pif.soc_model[0] != '\\0'",
        "pif.loaded && pif.clientidbase[0] != '\\0'",
        'darklor_starts_with(name, "ro.com.google.clientidbase.")',
        '"android-google"',
        'strcmp(suffix, "marketname") == 0',
    ):
        assert explicit_guard in pif_body, f"darklor_match_pif_prop must contain {explicit_guard}"

    # darklor_override_prop_value gates gms.unstable and vending PIF behind use_pif_split,
    # does NOT call darklor_match_env_prop inside gms.unstable pif_split, and isolates vending
    # spoof_vending_fp so unmapped props return value instead of falling through to profile.kv.
    ov_start = added.index("darklor_override_prop_value(")
    ov_end = added.index("\n}", ov_start)
    ov_body = added[ov_start:ov_end]
    assert "const bool use_pif_split = darklor_use_pif_split();" in ov_body
    assert "if (use_pif_split)" in ov_body
    assert "(use_pif_split && darklor_should_spoof_vending_sdk())" in ov_body
    gms_idx = ov_body.index("if (darklor_is_gms_unstable_process())")
    vending_idx = ov_body.index("if (darklor_is_vending_process())")
    gms_block = ov_body[gms_idx:vending_idx]
    assert "darklor_match_env_prop(" not in gms_block
    vending_fp_idx = ov_body.index("if (spoof_vending_fp)", vending_idx)
    vending_else_idx = ov_body.index("} else if (g_darklor_prop_state.has_keybox", vending_fp_idx)
    vending_fp_block = ov_body[vending_fp_idx:vending_else_idx]
    assert "return pif_val;" in vending_fp_block
    assert "return value;" in vending_fp_block


def test_bionic_adbd_value_overrides_adb_root_hiding_usb_ordering_and_env_props():
    added = _added_lines(_patch("bionic", "0001-bionic-per-uid-sdk-hook.patch"))

    # LineageOS-only adb_root stays hidden (nullptr); stock adbd/TLS props MUST NOT be hidden
    # in darklor_is_hidden_prop so __system_property_find("init.svc.adbd") != nullptr.
    hid_start = added.index("bool darklor_is_hidden_prop(")
    hid_end = added.index("\n}", hid_start)
    hid_body = added[hid_start:hid_end]
    for hidden in ('"init.svc.adb_root"', '"init.svc_debug_pid.adb_root"'):
        assert hidden in hid_body, f"darklor_is_hidden_prop missing {hidden}"
    for must_not_hide in (
        '"init.svc.adbd"',
        '"init.svc_debug_pid.adbd"',
        '"persist.adb.tls_server.enable"',
        '"service.adb.tls.port"',
        '"persist.adb.wifi.guid"',
    ):
        assert must_not_hide not in hid_body, f"darklor_is_hidden_prop must NOT hide {must_not_hide}"

    # Stock adbd/TLS props are overridden by value in darklor_override_prop_value, and
    # sys.usb.* -> "mtp" runs BEFORE darklor_is_gms_unstable_process() so gms.unstable also sees "mtp".
    ov_start = added.index("darklor_override_prop_value(")
    ov_end = added.index("\n}", ov_start)
    ov_body = added[ov_start:ov_end]
    for value_override in (
        'if (strcmp(name, "init.svc.adbd") == 0) return "stopped";',
        'if (strcmp(name, "init.svc_debug_pid.adbd") == 0) return "";',
        'if (strcmp(name, "persist.adb.tls_server.enable") == 0) return "0";',
        'if (strcmp(name, "service.adb.tls.port") == 0) return "";',
        'if (strcmp(name, "persist.adb.wifi.guid") == 0) return "";',
    ):
        assert value_override in ov_body, f"darklor_override_prop_value missing {value_override}"

    assert "bool darklor_is_adbd_probe_prop(" in added
    assert "darklor_is_hidden_prop(name) || darklor_is_adbd_probe_prop(name)" in added
    assert "if (name != nullptr && darklor_is_app_uid(getuid()) && darklor_is_adbd_probe_prop(name))" in added

    for usb_prop in ('"sys.usb.config"', '"persist.sys.usb.config"', '"sys.usb.state"'):
        assert usb_prop in ov_body, f"darklor_override_prop_value missing USB prop {usb_prop}"
    assert 'return "mtp";' in ov_body
    assert "!darklor_is_gms_unstable_process()" not in ov_body
    assert ov_body.index('"sys.usb.config"') < ov_body.index("if (darklor_is_gms_unstable_process())")
    assert ov_body.index("darklor_is_vending_process()") < ov_body.index("darklor_should_override_sdk()")

    # 86bf036 3/3 parity: LineageOS custom-ROM ro.build.selinux & ro.boot.selinux props MUST be
    # hidden in darklor_is_hidden_prop (__system_property_find == nullptr) and absent from init defaults.
    sc_added = _added_lines(_patch("system_core", "0001-init-early-profile-props-and-fstab-fallback.patch"))
    assert '"ro.build.selinux"' not in sc_added
    assert '"ro.boot.selinux"' not in sc_added
    assert 'strcmp(name, "ro.build.selinux") == 0' in hid_body
    assert 'strcmp(name, "ro.boot.selinux") == 0' in hid_body
    vb_start = added.index("const char* darklor_match_verified_boot_prop(")
    vb_end = added.index("\n}", vb_start)
    vb_body = added[vb_start:vb_end]
    assert '"ro.build.selinux"' not in vb_body
    assert '"ro.boot.selinux"' not in vb_body

    # Modern Samsung (SM-S911B S23/S24/S25) warranty_bit fix: hide warranty_bit unless S9/Note9 target.
    s9_start = added.index("bool darklor_target_is_s9_hardware()")
    s9_end = added.index("\n}", s9_start)
    s9_body = added[s9_start:s9_end]
    for s9_tok in ('"star2lte"', '"crownlte"', '"SM-G96"', '"SC-02K"', '"SC-03K"', '"SCV38"', '"SCV39"'):
        assert s9_tok in s9_body, f"darklor_target_is_s9_hardware missing {s9_tok}"
    assert "!darklor_target_is_s9_hardware()" in hid_body
    assert (
        hid_body.index("!darklor_target_is_s9_hardware()")
        < hid_body.index('"ro.boot.warranty_bit"')
        < hid_body.index("!darklor_target_is_samsung()")
    )

    # WS3 exec("getprop") fallback, SHA-256 profile.kv check, multi-user UID gate;
    # PIF mode MUST NOT fabricate hardware/board/platform/soc/serialno when absent from pif.json.
    for ws3_needle in (
        "bool darklor_is_app_uid(uid_t uid)",
        "(uid % 100000U) >= 10000U || uid == 1053U",
        "bool darklor_verify_profile_kv_sha256(",
        "void darklor_ensure_exec_fallback_loaded()",
        '"ro.boot.bootdevice"',
        '"sys.usb.controller"',
        '"ro.product.marketname"',
        '"ro.crypto.state"',
    ):
        assert ws3_needle in added, f"bionic/0001 missing WS3 hardening {ws3_needle}"
    assert "darklor_fill_pif_hardware_profile(" not in added, (
        "bionic/0001 must not fabricate PIF hardware/SoC/serialno causing gms <-> gms.unstable mismatch"
    )

    # Telephony, timezone, and SoC props overridden for regular app UIDs.
    env_start = added.index("const char* darklor_match_env_prop(")
    env_end = added.index("\n}", env_start)
    env_body = added[env_start:env_end]
    for env_prop in (
        '"gsm.operator.numeric"',
        '"gsm.sim.operator.numeric"',
        '"gsm.operator.alpha"',
        '"gsm.sim.operator.alpha"',
        '"gsm.operator.iso-country"',
        '"gsm.sim.operator.iso-country"',
        '"gsm.sim.state"',
        '"READY"',
        '"persist.sys.timezone"',
    ):
        assert env_prop in env_body, f"darklor_match_env_prop missing {env_prop}"

    id_start = added.index("const char* darklor_match_identity_prop(")
    id_end = added.index("\n}", id_start)
    id_body = added[id_start:id_end]
    assert '"ro.soc.manufacturer"' in id_body
    assert '"ro.soc.model"' in id_body
    assert "darklor_match_env_prop(name)" in id_body


def test_keystore2_sdk33_pif_split_contract_and_multicert_chain_detection():
    p = _patch("system_security_keystore2", "0001-keystore2-virtual-strongbox-and-keybox-attest.patch")
    assert "/proc/" not in p
    assert "deviceLocked=false" not in p

    # Rust darklor_attest.rs unified vs pif_split logic (auto pif_split for BUILD_SDK != 33, unified_strict override).
    rs_start = p.index("diff --git a/keystore2/src/darklor_attest.rs")
    rs_end = p.index("diff --git a/keystore2/src/km_compat/darklor_keybox.h")
    rs_diff = _added_lines(p[rs_start:rs_end])
    for needle in (
        'const DARKLOR_PROFILE_KV_PATH: &str = "/cache/darklor/profile.kv";',
        "fn should_use_pif_split(",
        '"forcePifWithKeybox"',
        '"force_pif_with_keybox"',
        '"INTEGRITY_IDENTITY_MODE"',
        '"pif_split"',
        '"unified_strict"',
        '"BUILD_SDK"',
        "!= 33",
        '":user/release-keys"',
        '"BUILD_RELEASE"',
        '"BUILD_SECURITY_PATCH"',
        "parse_release_to_os_version",
        "parse_patch_yyyymm",
        "(kv_os_ver.or(pif_os_ver), kv_os_patch.or(pif_os_patch))",
        "(pif_os_ver.or(kv_os_ver), pif_os_patch.or(kv_os_patch))",
    ):
        assert needle in rs_diff, f"darklor_attest.rs missing {needle}"

    # C++ darklor_keybox.h unified precedence, SDK != 33 auto pif_split, stale clamp, and multi-cert chain scan.
    hdr_start = p.index("diff --git a/keystore2/src/km_compat/darklor_keybox.h")
    hdr_end = p.index("diff --git a/keystore2/src/km_compat/km_compat.cpp")
    hdr_diff = _added_lines(p[hdr_start:hdr_end])
    for needle in (
        "ExtractJsonBoolField(",
        "HasValidReleaseFingerprint(",
        "ShouldUsePifSplit(",
        '"INTEGRITY_IDENTITY_MODE"',
        '"unified_strict"',
        '"BUILD_SDK"',
        "*sdk != 33",
        '"forcePifWithKeybox"',
        '"force_pif_with_keybox"',
        '":user/release-keys"',
        "if (use_pif_split) {",
        "apply_pif_meta();",
        "apply_profile_meta();",
        "IsPatchStaleMonths(",
        "DetectKeyboxCertProfile(const std::vector<bssl::UniquePtr<X509>>& chain,",
        "DetectKeyboxCertProfile(keybox.chain, &effective);",
    ):
        assert needle in hdr_diff, f"darklor_keybox.h missing {needle}"

    branch_idx = hdr_diff.index("if (use_pif_split) {")
    branch_snippet = hdr_diff[branch_idx : branch_idx + 220]
    else_idx = branch_snippet.index("} else {")
    else_part = branch_snippet[else_idx:]
    assert else_part.index("apply_profile_meta();") < else_part.index("apply_pif_meta();")

    # km_compat.cpp calls multi-cert DetectKeyboxCertProfile, preserves configured patch dates
    # without wall-clock IsPatchStaleMonths rollforward, and fails closed on keybox/GMS errors.
    km_start = p.index("diff --git a/keystore2/src/km_compat/km_compat.cpp")
    km_end = p.index("diff --git a/keystore2/src/lib.rs")
    km_diff = _added_lines(p[km_start:km_end])
    assert "darklor_keybox::DetectKeyboxCertProfile(keybox.chain, &ap);" in km_diff
    assert "IsPatchStaleMonths" not in km_diff
    assert "if (kbPresent || isGmsCaller)" in km_diff
    assert "return KMV1::ErrorCode::UNKNOWN_ERROR;" in km_diff

    # RKP chains always emit KeyMint 3.0 (300/300) and stamp the signing keybox cert's exact security_level.
    assert "ap->os_version < 140000" not in hdr_diff
    assert "ap->attestation_version = 300;" in hdr_diff
    assert "ap->keymaster_version = 300;" in hdr_diff
    assert "ResolveKnownModelForDevice(" in hdr_diff
    assert "emit_id(717, p.req_id_model, p.rkp_model, p.id_model)" in hdr_diff
    assert "caller_requested_strongbox ? 2 : 1" not in hdr_diff
    # Runtime SDK 33 osVersion clamp (never emit 140000..170000 on Android 13) + partial RKP manufacturer guard.
    assert ".min(130000)" in rs_diff
    assert "std::min<int32_t>(parts[0] * 10000 + parts[1] * 100 + parts[2], 130000)" in hdr_diff
    assert "(!rkp.device.empty() || !rkp.model.empty())" in hdr_diff

    # Coherent patch levels: darklor_attest.rs falls back to SECURITY_PATCH, darklor_keybox.h
    # keeps os_patch == vendor_patch / 100 across pif_split/unified, and km_compat.cpp reads
    # caller keyParams BEFORE LoadAttestMetadata so stale TAG_OS_PATCHLEVEL cannot re-split it.
    assert 'json_str("SECURITY_PATCH", s)' in rs_diff
    assert "use_pif_split && got_pif_vendor_patch && out->vendor_patch_level >= 19000101" in hdr_diff
    assert km_diff.index("KMV1::TAG_OS_PATCHLEVEL") < km_diff.index("darklor_keybox::LoadAttestMetadata(")

    # bionics vending svf=0 path keeps crypto props without mixing pif.security_patch or pif.first_api_level.
    bi_added = _added_lines(_patch("bionic", "0001-bionic-per-uid-sdk-hook.patch"))
    v_start = bi_added.index("if (darklor_is_vending_process())")
    v_else = bi_added.index("} else if (g_darklor_prop_state.has_keybox", v_start)
    v_end = bi_added.index("\n    }", v_else)
    v_else_body = bi_added[v_else:v_end]
    assert "g_darklor_prop_state.pif.security_patch" not in v_else_body
    assert "g_darklor_prop_state.pif.first_api_level" not in v_else_body


def test_bionic_pif_split_crypto_state_board_first_api_and_canary_exec_fallback():
    added = _added_lines(_patch("bionic", "0001-bionic-per-uid-sdk-hook.patch"))
    pif_start = added.index("const char* darklor_match_pif_prop(")
    pif_end = added.index("\n}", pif_start)
    pif_body = added[pif_start:pif_end]
    assert "darklor_match_crypto_prop(name)" in pif_body
    assert '"ro.board.first_api_level"' in pif_body
    assert '"ro.board.api_level"' in pif_body
    assert '"32"' not in pif_body
    assert "darklor_pif_field(pif.first_api_level, kStockPifFirstApiLevel)" in pif_body

    vb_start = added.index("const char* darklor_match_verified_boot_prop(")
    vb_end = added.index("\n}", vb_start)
    vb_body = added[vb_start:vb_end]
    for vb_prop in (
        '"vendor.boot.verifiedbootstate"',
        '"vendor.boot.vbmeta.device_state"',
        '"ro.secureboot.lockstate"',
        '"vendor.boot.veritymode"',
        '"ro.boot.vbmeta.invalidate_on_error"',
    ):
        assert vb_prop in vb_body, f"missing verified-boot prop {vb_prop}"

    fb_start = added.index("void darklor_ensure_exec_fallback_loaded() {")
    fb_end = added.index("\n}", fb_start)
    fb_body = added[fb_start:fb_end]
    assert '"bluejay"' in fb_body and "fb_api = 32;" in fb_body
    assert '"MT6899"' in fb_body and "(st.sdk >= 36) ? st.sdk : 35;" in fb_body
    assert 'system_properties.Get("ro.product.first_api_level", st.first_api_level);' in fb_body
    assert "if (st.first_api_level[0] == '\\0')" in fb_body

    # Xiaomi SM8850 (pudding) maps to canoe (not pineapple) and partition SDK props track ro.build.version.sdk.
    soc_start = added.index("void darklor_derive_soc_hardware_defaults(")
    soc_end = added.index("\n}", soc_start)
    soc_body = added[soc_start:soc_end]
    assert '"8850"' in soc_body and 'qplat = "canoe";' in soc_body
    assert "bool darklor_is_sdk_prop(const char* name)" in added
    assert '"vendor_dlkm.build.version.sdk"' in added
    ov_start = added.index("darklor_override_prop_value(")
    ov_end = added.index("\n}", ov_start)
    assert "if (darklor_is_sdk_prop(name))" in added[ov_start:ov_end]

