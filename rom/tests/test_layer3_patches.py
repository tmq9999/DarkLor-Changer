from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[1]
PATCHES = ROOT / "patches"


def _patch(*parts):
    return (PATCHES / Path(*parts)).read_text(encoding="utf-8")


def test_native_gfx_patch_uses_zygote_preload_zero_runtime_file_access():
    p = _patch("frameworks_native", "0001-zygote-preload-egl-gles-vulkan-spoof.patch")
    assert "darklor_zygote_preload_gpu_globals" in p
    assert "forkAndSpecialize" in p
    assert "glGetString" in p
    assert "vkGetPhysicalDeviceProperties" in p
    assert "mprotect" in p and "PROT_READ" in p
    assert "static" in p and "GL_VENDOR" in p and "GL_RENDERER" in p
    assert "zero runtime file access" in p
    assert 'open("/cache/darklor' not in p
    assert "untrusted_app" in p


def test_mediadrm_patch_uses_deterministic_widevine_id():
    p = _patch("frameworks_av", "0001-mediadrm-deterministic-widevine-uid.patch")
    assert "/cache/darklor/profile.kv" in p
    assert "META_WIDEVINE_SEED" in p
    assert "DeriveWidevineUniqueId" in p
    assert "getUniqueId" in p or "uniqueId" in p
    assert "package_name" in p
    assert "__attribute__((constructor))" in p
    assert "mprotect(" in p and "PROT_READ" in p
    assert '"systemId"' in p and '"provisioningUniqueId"' in p and '"securityLevel"' in p


def test_mediacodec_patch_enforces_soc_aware_vendor_aliasing_and_raw_exynos_rejection():
    p = _patch("frameworks_av", "0002-mediacodec-vendor-alias.patch")
    for needle in (
        '"c2.qti."',
        '"c2.google."',
        '"c2.mtk."',
        '"OMX.Exynos."',
        '"OMX.SEC."',
        '"c2.exynos."',
        "NAME_NOT_FOUND",
        "darklorDetectCodecVendor",
        "darklorUnaliasCodecName",
    ):
        assert needle in p, f"frameworks_av/0002 missing {needle}"


def test_keystore2_patch_enforces_virtual_strongbox_and_no_unlocked_tee_fallback():
    p = _patch("system_security_keystore2", "0001-keystore2-virtual-strongbox-and-keybox-attest.patch")
    assert "/cache/darklor/keybox.xml" in p
    assert "/cache/darklor/pif.json" in p
    assert "osVersion" in p and "osPatchLevel" in p
    assert "SecurityLevel::STRONGBOX" in p or "SecurityLevel.STRONGBOX" in p
    assert "Trustonic" in p
    assert "regular key ops" in p
    assert "com.google.android.gms.unstable" in p
    assert "keybox_missing" in p or "KEYBOX_MISSING" in p
    assert "deviceLocked=false" not in p
    # Regression guard: keystore must never read /proc/<pid>/cmdline (SELinux AVC denial).
    assert "/proc/" not in p
    assert "caller_process_name" not in p
    assert "ThreadState::get_calling_uid()" in p
    # Real BoringSSL keybox X.509 attestation signer in km_compat.
    assert "keystore2/src/km_compat/darklor_keybox.h" in p
    assert "keystore2/src/km_compat/km_compat.cpp" in p
    assert "1.3.6.1.4.1.11129.2.1.17" in p
    assert "tryDarklorKeyboxAttestation" in p
    assert "BuildSignedAttestationChain" in p
    assert "ParseKeyboxXml" in p
    assert "EncodeKeyDescriptionDer" in p
    assert "CBB_add_asn1_bool(&rot_seq, 1)" in p
    assert "X509_check_private_key" in p
    for alias in ('"release"', '"security_patch"', '"securityPatch"'):
        assert alias in p, f"keystore2/0001 darklor_keybox.h missing pif.json alias {alias}"
    # RKP KeyMint 3.0 auto-detection, O=TEE vs O=StrongBox matching, CN=fake replacement, validity clamping, and safe diagnostic log.
    for needle in (
        "1.3.6.1.4.1.11129.2.1.30",
        "DetectKeyboxCertProfile",
        "attestation_version = 300",
        "keymaster_version = 300",
        "IsFakeOrEmptySubjectDer",
        "Asn1TimeToEpochMs",
        "IsPatchStaleMonths",
        "first_cert_has_strongbox_org",
        "pub fn keybox_present()",
        "darklor_keybox: signed leaf rkp=",
        "rkp_vbh=",
        "signed_ec=",
        "vendor_patch=",
        "boot_patch=",
        "ParseRkpProvisioningInfo",
        "ParseRkpProvisioningInfoBytes",
        "ParseKeyboxXmlSingleAlgo",
        "NormalizePemBlock",
        "NID_title",
        "STRONG_BOX",
        "req_id_brand",
        "req_id_second_imei",
        "0x900002c6u",
        "0x900002d3u",
    ):
        assert needle in p, f"keystore2/0001 missing RKP KeyMint 3.0 feature: {needle}"
    # Verify strictly ascending DER tag emission in teeEnforced: 706 < 710..717 < 718 < 719 < 723.
    enc_start = p.index("EncodeKeyDescriptionDer(")
    enc_end = p.index("BuildDefaultSubjectDer(")
    enc_body = p[enc_start:enc_end]
    tag_positions = [
        enc_body.index("AddExplicitUint(&tee, 706"),
        enc_body.index("emit_id(710,"),
        enc_body.index("emit_id(717,"),
        enc_body.index("AddExplicitUint(&tee, 718"),
        enc_body.index("AddExplicitUint(&tee, 719"),
        enc_body.index("emit_id(723,"),
    ]
    assert tag_positions == sorted(tag_positions), "teeEnforced tags must be strictly ascending"


def test_keystore2_patch_handles_pending_keystore_wipe_before_db_open():
    p = _patch("system_security_keystore2", "0001-keystore2-virtual-strongbox-and-keybox-attest.patch")
    assert "keystore2/src/keystore2_main.rs" in p
    assert "/cache/darklor/ks/pending_wipe" in p
    assert "std::fs::remove_file(DARKLOR_PENDING_KEYSTORE_WIPE)" in p
    for db_name in (
        "persistent.sqlite",
        "persistent.sqlite-wal",
        "persistent.sqlite-shm",
        "persistent.sqlite-journal",
    ):
        assert db_name in p
    assert p.index("/cache/darklor/ks/pending_wipe") < p.index("IdRotationState::new(db_path)")
    assert p.index("persistent.sqlite-journal") < p.index("std::fs::remove_file(DARKLOR_PENDING_KEYSTORE_WIPE)")
    assert "CAST(alias AS BLOB)" in p, "keyentry scan must cast TEXT alias column cleanly to BLOB"


def test_native_gfx_patch_preloads_gpu_and_vulkan_in_zygote_before_fork():
    p = _patch("frameworks_native", "0001-zygote-preload-egl-gles-vulkan-spoof.patch")
    assert "darklor_zygote_preload_gpu_globals" in p
    assert "darklor_zygote_preload_vulkan_globals" in p
    assert p.count("__attribute__((constructor))") >= 2
    assert "getuid() != 0" in p or "getuid() >= 10000" in p
    assert "alignas(4096)" in p
    assert "EGL/egl_platform_entries.cpp" in p
    assert "EGL/egl_object.cpp" in p
    assert "glGetStringImpl" in p
    assert "GLES_CM/gl.cpp" in p
    assert "GetPhysicalDeviceProperties2" in p
    assert "darklor_gpu_is_arm_extension_token" in p
    assert "kGlNumShaderBinaryFormats" in p
    assert "VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_DRIVER_PROPERTIES" in p
    assert "VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_ID_PROPERTIES" in p


def test_vulkan_get_instance_proc_addr_intercepts_all_properties_variants():
    p = _patch("frameworks_native", "0001-zygote-preload-egl-gles-vulkan-spoof.patch")
    api_start = p.index("diff --git a/vulkan/libvulkan/api_gen.cpp")
    api_end = p.index("diff --git a/vulkan/libvulkan/darklor_vulkan.cpp")
    api_diff = p[api_start:api_end]
    for needle in (
        '"vkGetPhysicalDeviceProperties"',
        '"vkGetPhysicalDeviceProperties2"',
        '"vkGetPhysicalDeviceProperties2KHR"',
        "reinterpret_cast<PFN_vkVoidFunction>(GetPhysicalDeviceProperties)",
        "reinterpret_cast<PFN_vkVoidFunction>(GetPhysicalDeviceProperties2)",
        "reinterpret_cast<PFN_vkVoidFunction>(GetPhysicalDeviceProperties2KHR)",
        "VKAPI_ATTR void GetPhysicalDeviceProperties2KHR(",
        "vulkan::driver::GetPhysicalDeviceProperties2(physicalDevice, pProperties)",
        "darklor_vulkan_override_props(&pProperties->properties)",
    ):
        assert needle in api_diff, f"missing Vulkan GetInstanceProcAddr hook: {needle}"
    # Must preserve Vulkan spec semantics: only return wrapper when underlying proc != nullptr.
    assert "if (proc && pName)" in api_diff


def test_privileged_readers_grants_cache_traversal_and_keeps_untrusted_neverallow():
    sepolicy = ROOT / "vendor" / "darklor" / "sepolicy" / "private"
    pr = (sepolicy / "privileged_readers.te").read_text(encoding="utf-8")
    ua = (sepolicy / "untrusted_app.te").read_text(encoding="utf-8")

    for domain in ("zygote", "system_server", "keystore", "mediadrmserver", "wificond", "bluetooth"):
        assert re.search(
            rf"allow\s+(?:\{{[^}}]*\b{domain}\b[^}}]*\}}|{domain})\s+cache_file:dir\s+search;",
            pr,
        ), f"missing cache_file:dir search for {domain} in privileged_readers.te"

    # Task 2 keystore rules must remain intact.
    assert "allow keystore cache_file:dir search;" in pr
    assert "allow keystore darklor_data_file:file { r_file_perms unlink };" in pr
    assert "allow keystore darklor_data_file:dir { search read open getattr write remove_name };" in pr

    ks = _patch("system_security_keystore2", "0001-keystore2-virtual-strongbox-and-keybox-attest.patch")
    assert "pub mod darklor_attest;" in ks
    assert "purge_stale_attested_keys_on_boot" in ks
    assert "/cache/darklor/ks/pending_attest_purge" in ks
    assert ".darklor_kb_sha256" in ks
    assert "stype == 2" in ks
    assert "-1879047484" in ks
    assert "sanitize_alias_for_log" in ks
    assert "parse_explicit_purge_ids" in ks
    for domain in ("mediadrmserver", "wificond", "bluetooth"):
        assert re.search(
            rf"allow\s+(?:\{{[^}}]*\b{domain}\b[^}}]*\}}|{domain})\s+darklor_data_file:dir\s+r_dir_perms;",
            pr,
        ), f"missing darklor_data_file:dir r_dir_perms for {domain}"

    for expected_neverallow in (
        "neverallow { untrusted_app_all isolated_app ephemeral_app priv_app platform_app } darklor_data_file:file *;",
        "neverallow { untrusted_app_all isolated_app ephemeral_app priv_app platform_app } darklor_data_file:dir *;",
        "neverallow { untrusted_app_all isolated_app ephemeral_app priv_app platform_app } darklord_socket:sock_file *;",
        "neverallow { untrusted_app_all isolated_app ephemeral_app priv_app platform_app } darklord:unix_stream_socket connectto;",
        "neverallow { untrusted_app_all isolated_app ephemeral_app priv_app platform_app } darklor_ctl_device:chr_file *;",
    ):
        assert expected_neverallow in ua


def test_keystore2_patch_runs_attested_key_purge_in_globals_before_db_open():
    p = _patch("system_security_keystore2", "0001-keystore2-virtual-strongbox-and-keybox-attest.patch")
    assert "keystore2/src/globals.rs" in p
    assert "static DARKLOR_PURGE_INIT: Once = Once::new();" in p
    globals_idx = p.index("diff --git a/keystore2/src/globals.rs")
    globals_body = p[globals_idx:]
    assert "crate::darklor_attest::purge_stale_attested_keys_on_boot(&db_path);" in globals_body
    assert "KeystoreDB::new(&db_path" in globals_body
    assert globals_body.index("purge_stale_attested_keys_on_boot") < globals_body.index("KeystoreDB::new")
    main_idx = p.index("diff --git a/keystore2/src/keystore2_main.rs")
    main_body = p[main_idx:globals_idx]
    assert "if pending_wipe && db_path.is_dir()" in main_body
    assert "purge_stale_attested_keys_on_boot" not in main_body
