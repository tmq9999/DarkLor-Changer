#!/usr/bin/env python3
"""Offline unit tests for DarkLor Phase 4 tools/profile-builder scripts."""
from __future__ import annotations

import datetime as dt
import json
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT))

import audit_gate
import extract_ota_props
import fetch_pixel_beta_pif
import harvest_device_adb


class ProfileBuilderTests(unittest.TestCase):
    def test_audit_gate_accepts_seeded_official_catalog_and_pif(self) -> None:
        repo = ROOT.parents[1]
        cat = json.loads((repo / "shared" / "catalogs" / "audited-profiles.json").read_text(encoding="utf-8"))
        res = audit_gate.audit_catalog(cat)
        self.assertTrue(res["ok"], f"Audit failed: {res['failures']}")
        self.assertGreaterEqual(res["total"], 5)

        pif = json.loads((repo / "shared" / "pif" / "pixel_beta_latest.json").read_text(encoding="utf-8"))
        self.assertEqual([], audit_gate.audit_pif(pif))

    def test_audit_gate_rejects_synthetic_and_placeholders(self) -> None:
        repo = ROOT.parents[1]
        base = json.loads((repo / "shared" / "catalogs" / "audited-profiles.json").read_text(encoding="utf-8"))[0]
        self.assertEqual([], audit_gate.audit_entry(base))

        bad_synth = {**base, "provenance": "synthetic"}
        self.assertTrue(any("provenance" in e for e in audit_gate.audit_entry(bad_synth)))

        bad_kern = {**base, "kernel_release": "6.1.0-android14-0-g0"}
        self.assertTrue(any("kernel_release" in e for e in audit_gate.audit_entry(bad_kern)))

        bad_bb = {**base, "baseband": f"{base['platform']}-{base['incremental']}"}
        self.assertTrue(any("baseband" in e for e in audit_gate.audit_entry(bad_bb)))

        bad_bl = {**base, "bootloader": base["incremental"]}
        self.assertTrue(any("bootloader" in e for e in audit_gate.audit_entry(bad_bl)))

        bad_cpu = {**base, "cpu_implementer": "0x53", "cpu_part_big": "0x002"}
        self.assertTrue(any("Samsung Mongoose" in e for e in audit_gate.audit_entry(bad_cpu)))

        dup = audit_gate.audit_catalog([base, base])
        self.assertFalse(dup["ok"])

        stale = audit_gate.audit_pif(
            {"FINGERPRINT": "google/panther/panther:15/AP3A.241005.015/1:user/release-keys", "SECURITY_PATCH": "2024-01-05"},
            today=dt.date(2026, 12, 13),
        )
        self.assertTrue(any("stale" in e for e in stale))

    def test_extract_ota_props_from_local_zip_and_dir(self) -> None:
        meta = (
            "post-build=Xiaomi/dada_global/dada:16/BP2A.250605.031.A3/16OS3.1.260818.163014618.QCPEGL.S:user/release-keys\n"
            "post-build-incremental=16OS3.1.260818.163014618.QCPEGL.S\n"
            "post-sdk-level=36\n"
            "post-security-patch-level=2026-08-01\n"
            "post-timestamp=1787053803\n"
            "pre-device=dada\n"
        )
        build_prop = (
            "ro.product.model=24129PN74G\n"
            "ro.product.brand=Xiaomi\n"
            "ro.product.first_api_level=35\n"
            "ro.bootloader=unknown\n"
        )
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            (root / "META-INF/com/android").mkdir(parents=True)
            (root / "META-INF/com/android/metadata").write_text(meta, encoding="utf-8")
            (root / "build.prop").write_text(build_prop, encoding="utf-8")

            rec_dir = extract_ota_props.extract_from_directory(root)
            self.assertEqual([], audit_gate.audit_entry(rec_dir))
            self.assertEqual(rec_dir["provenance"], "official_ota")
            self.assertEqual(rec_dir["mem_total_mb"], 12288)

            zp = root / "ota.zip"
            with zipfile.ZipFile(zp, "w") as zf:
                zf.writestr("META-INF/com/android/metadata", meta)
                zf.writestr("system/build.prop", build_prop)
            rec_zip = extract_ota_props.extract_from_local_zip(zp)
            self.assertEqual([], audit_gate.audit_entry(rec_zip))

    def test_harvest_parsers(self) -> None:
        props = harvest_device_adb.parse_getprop("[ro.product.model]: [24129PN74G]\n[ro.build.version.sdk]: [36]\n")
        self.assertEqual(props["ro.product.model"], "24129PN74G")
        cpu = harvest_device_adb.parse_cpuinfo(
            "processor : 0\nCPU implementer : 0x51\nCPU part : 0x001\nFeatures : fp asimd\n"
            "processor : 7\nCPU implementer : 0x51\nCPU part : 0x001\nHardware : Qualcomm SM8750\n"
        )
        self.assertEqual(cpu["cpu_implementer"], "0x51")
        self.assertEqual(cpu["cpu_part_big"], "0x001")
        self.assertEqual(harvest_device_adb.parse_mem_total_mb("MemTotal:       11800000 kB\n"), 12288)
        gv, gr, gver = harvest_device_adb.parse_gles("GLES: Qualcomm, Adreno (TM) 830, OpenGL ES 3.2 V@0800.11\n")
        self.assertEqual((gv, gr), ("Qualcomm", "Adreno (TM) 830"))

    def test_fetch_pixel_beta_record_builder(self) -> None:
        meta = {
            "post-build": "google/panther_beta/panther:DEV/DP21.261120.006/17058340:user/release-keys",
            "post-security-patch-level": "2026-11-05",
            "post-timestamp": "1795923737",
        }
        pif = fetch_pixel_beta_pif.build_pif_record("https://dl.google.com/example.zip", meta)
        self.assertEqual(pif["provenance"], "pixel_beta")
        self.assertEqual(pif["MODEL"], "Pixel 7")
        self.assertEqual(len(pif["sha256"]), 64)
        self.assertEqual([], audit_gate.audit_pif(pif, today=dt.date(2026, 12, 13)))


if __name__ == "__main__":
    unittest.main()
