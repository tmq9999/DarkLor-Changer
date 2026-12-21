"""Contract tests for the SUW partner provider (G1 PartnerConfigHelper / scf).

G1 side (classes2.dex.dump, smali2/scf.smali):
  - authority content://com.google.android.setupwizard.partner
  - ApplicationInfo.flags & 0x81 gate (FLAG_SYSTEM | FLAG_UPDATED_SYSTEM_APP)
  - resolver.call(uri, method, null, null) with methods:
      getOverlayConfig, isEmbeddedActivityOnePaneEnabled,
      isGlifExpressiveEnabled, isSuwDayNightEnabled, isSuwUseDesktopLayoutEnabled
  - each Bundle read back via getBoolean(<method name>, false)

ROM side (vendor/darklor/setupwizardpartner):
  - privileged android_app, platform cert, package == authority
"""
from __future__ import annotations

import re
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / "vendor" / "darklor" / "setupwizardpartner"
MK = ROOT / "vendor" / "darklor" / "darklor.mk"

METHODS = [
    "getOverlayConfig",
    "isEmbeddedActivityOnePaneEnabled",
    "isGlifExpressiveEnabled",
    "isSuwDayNightEnabled",
    "isSuwUseDesktopLayoutEnabled",
]
AUTHORITY = "com.google.android.setupwizard.partner"


def _smali() -> Path | None:
    for cand in (
        ROOT.parent / "scratch" / "g1_installed" / "smali2" / "scf.smali",
        Path("/root/DarkLor-Changer/scratch/g1_installed/smali2/scf.smali"),
    ):
        if cand.exists():
            return cand
    return None


def test_app_files_exist():
    assert (APP / "Android.bp").is_file()
    assert (APP / "AndroidManifest.xml").is_file()
    java = APP / "src" / "com" / "google" / "android" / "setupwizard" / "partner" / "PartnerProvider.java"
    assert java.is_file()


def test_android_bp_is_privileged_platform_app():
    bp = (APP / "Android.bp").read_text()
    assert 'name: "SetupWizardPartnerProvider"' in bp
    assert "privileged: true" in bp
    assert 'certificate: "platform"' in bp
    assert 'srcs: ["src/**/*.java"]' in bp


def test_manifest_package_and_authority():
    manifest = (APP / "AndroidManifest.xml").read_text()
    assert f'package="{AUTHORITY}"' in manifest
    assert f'android:authorities="{AUTHORITY}"' in manifest
    assert "android:exported=\"true\"" in manifest


def test_java_covers_all_call_methods():
    java = (APP / "src" / "com" / "google" / "android" / "setupwizard" / "partner" / "PartnerProvider.java").read_text()
    assert "extends ContentProvider" in java
    assert "public Bundle call(String method, String arg, Bundle extras)" in java
    for method in METHODS:
        assert method in java, f"missing call method {method}"
    # every method name doubles as its Bundle key
    for key in METHODS[1:]:
        assert f'out.putBoolean("{key}"' in java or f"KEY_" in java


def test_darklor_mk_wires_module():
    mk = MK.read_text()
    assert "SetupWizardPartnerProvider" in mk


@pytest.mark.skipif(_smali() is None, reason="scf.smali dump not present")
def test_contract_matches_g1_smali():
    text = _smali().read_text(errors="replace")
    assert AUTHORITY in text
    assert "getOverlayConfig" in text
    for method in METHODS[1:]:
        assert method in text, f"scf.smali missing method {method}"
    # system-app gate
    assert "0x81" in text or "Partner provider is not a system app" in text


if __name__ == "__main__":
    raise SystemExit(pytest.main([__file__, "-v"]))
