from pathlib import Path
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]


def test_manifest_pins_exact_verified_repositories():
    xml = ROOT/'manifests/darklor_star2lte.xml'
    root = ET.parse(xml).getroot()
    projects = {p.get('name'): p.get('revision') for p in root.findall('project')}
    expected = {
        'android_device_samsung_star2lte', 'android_device_samsung_exynos9810-common',
        'android_kernel_samsung_exynos9810', 'android_device_samsung_slsi_sepolicy',
        'android_hardware_samsung', 'proprietary_vendor_samsung_star2lte',
        'proprietary_vendor_samsung_exynos9810-common'}
    assert set(projects) == expected
    assert all(v == 'lineage-20' for v in projects.values())
    assert 'android_kernel_samsung_universal9810' not in xml.read_text()


def test_build_requires_secrets_and_builds_signed_star2lte():
    s = (ROOT/'scripts/build_vps.sh').read_text()
    for needle in [
        'lineage_star2lte-user', 'sign_target_files_apks', 'SIGNING_KEYS_DIR',
        'DARKLOR_AUTH_SECRET', 'DARKLOR_HOST_ADB_PUBKEY', 'bootimage', 'framework',
        'darklord', 'keystore2']:
        assert needle in s
    for var in ['DARKLOR_AUTH_SECRET', 'DARKLOR_HOST_ADB_PUBKEY', 'SIGNING_KEYS_DIR']:
        assert f':-${{{var}:?}}' in s or f'${{{var}:?}}' in s


def test_flash_verifies_sm_g965n_before_flashing():
    s = (ROOT/'scripts/flash_sm_g965n.sh').read_text()
    for needle in ['ro.boot.bootloader', 'gsm.version.baseband', 'G965N', 'fastboot', 'boot.img', 'recovery.img']:
        assert needle in s
