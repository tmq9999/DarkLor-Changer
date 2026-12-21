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
import import_pixel_pif_props


class ProfileBuilderTests(unittest.TestCase):
    def test_audit_gate_accepts_seeded_official_catalog_and_pif(self) -> None:
        repo = ROOT.parents[1]
        cat = json.loads((repo / "shared" / "catalogs" / "audited-profiles.json").read_text(encoding="utf-8"))
        res = audit_gate.audit_catalog(cat)
        self.assertTrue(res["ok"], f"Audit failed: {res['failures']}")
        self.assertGreaterEqual(res["total"], 5)

        pif = json.loads((repo / "shared" / "pif" / "pixel_beta_latest.json").read_text(encoding="utf-8"))
        self.assertEqual([], audit_gate.audit_pif(pif))

        pool = json.loads((repo / "shared" / "pif" / "pixel_beta_pool.json").read_text(encoding="utf-8"))
        self.assertEqual(pool["count"], len(pool["devices"]))
        self.assertGreaterEqual(pool["count"], 23)
        by_dev = {d["DEVICE"]: d for d in pool["devices"]}
        for required in ("grizzly", "kodiak", "cubs", "yogi", "blazer", "bluejay"):
            self.assertIn(required, by_dev)
            self.assertEqual([], audit_gate.audit_pif(by_dev[required]))
        self.assertEqual("32", by_dev["bluejay"]["DEVICE_INITIAL_SDK_INT"])

    def test_import_pixel_pif_props_parser(self) -> None:
        sample = (
            "MANUFACTURER=Google\n"
            "MODEL=Pixel 11 Pro XL\n"
            "FINGERPRINT=google/kodiak_beta/kodiak:17/DP11.261109.008.A1/17161117:user/release-keys\n"
            "BRAND=google\n"
            "PRODUCT=kodiak_beta\n"
            "DEVICE=kodiak\n"
            "RELEASE=17\n"
            "ID=DP11.261109.008.A1\n"
            "INCREMENTAL=17161117\n"
            "SECURITY_PATCH=2026-11-05\n"
            "DEVICE_INITIAL_SDK_INT=37\n"
        )
        with tempfile.TemporaryDirectory() as td:
            p = Path(td) / "A17-QPR3-Beta5.1-kodiak-Pixel_11_Pro_XL-custom.pif.prop"
            p.write_text(sample, encoding="utf-8")
            rec = import_pixel_pif_props.parse_pif_prop_file(p)
            self.assertEqual(rec["DEVICE"], "kodiak")
            self.assertEqual(rec["MODEL"], "Pixel 11 Pro XL")
            self.assertEqual(rec["DEVICE_INITIAL_SDK_INT"], "37")
            self.assertEqual([], audit_gate.audit_pif(rec))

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

    def test_multi_brand_ota_coverage_numeric_releases_and_pin_a13(self) -> None:
        repo = ROOT.parents[1]
        cat = json.loads((repo / "shared" / "catalogs" / "audited-profiles.json").read_text(encoding="utf-8"))
        res = audit_gate.audit_catalog(cat)
        self.assertTrue(res["ok"], f"Audit failed: {res['failures']}")
        self.assertGreaterEqual(res["total"], 100)

        for idx, rec in enumerate(cat):
            self.assertTrue(
                str(rec.get("release", "")).isdigit(),
                f"Entry [{idx}] {rec.get('model')} has non-numeric release {rec.get('release')!r}",
            )
            self.assertTrue(rec.get("cpu_implementer"), f"Missing cpu_implementer on {rec.get('model')}")
            self.assertTrue(rec.get("gl_renderer"), f"Missing gl_renderer on {rec.get('model')}")
            self.assertGreater(int(rec.get("mem_total_mb", 0)), 0, f"Missing mem_total_mb on {rec.get('model')}")

        models = {str(r.get("model")) for r in cat}
        devices = {str(r.get("device")) for r in cat}
        required_models = {
            # Samsung S23 / S24 / S25 / Fold6 / A54 / A55
            "SM-S911B", "SM-S918B",
            "SM-S921B", "SM-S921U1", "SM-S926B", "SM-S926U1", "SM-S928B",
            "SM-S931B", "SM-S936B", "SM-S938B",
            "SM-F956B", "SM-A546B", "SM-A556E",
            # OnePlus 11 / 12 / 13
            "CPH2449", "CPH2581", "CPH2653",
            # OPPO Find X7 Ultra / Find X8 Pro / Reno12 Pro 5G
            "PHY110", "CPH2659", "CPH2629",
            # Xiaomi 15 / 15 Ultra / 15T / 15T Pro / 17 / 17T
            "24129PN74G", "25010PN30G", "25069PTEBG", "2506BPN68G", "25113PN0EG", "2602DPT53G",
            # Google Pixel 7 / 7 Pro
            "Pixel 7", "Pixel 7 Pro",
        }
        self.assertEqual(set(), required_models - models)
        required_devices = {
            "dm1q", "dm3q", "e1s", "e1q", "e2s", "e2q", "e3q",
            "pa1q", "pa2q", "pa3q", "q6q", "a54x", "a55x",
            "panther", "cheetah",
        }
        self.assertEqual(set(), required_devices - devices)

        # PinA13 / StrictMatch (sdk == 33) must cover Google + Samsung (>=2) + OnePlus + Xiaomi
        a13_by_brand: dict[str, list[dict]] = {}
        for r in cat:
            if r.get("sdk") == 33 and r.get("release") == "13":
                b = str(r.get("brand", "")).lower()
                a13_by_brand.setdefault(b, []).append(r)
        for req_brand in ("google", "samsung", "oneplus", "xiaomi"):
            self.assertIn(req_brand, a13_by_brand, f"Missing Android 13 SDK 33 record for {req_brand}")
        self.assertGreaterEqual(len(a13_by_brand["samsung"]), 2)
        self.assertGreaterEqual(len(a13_by_brand["google"]), 2)

        # DownwardFull (sdk < 33, release == '12') coverage
        a12_records = [r for r in cat if r.get("release") == "12" and int(r.get("sdk", 0)) < 33]
        self.assertGreaterEqual(len(a12_records), 1)

    def test_carriers_catalog_has_zero_non_digit_mcc_mnc_entries(self) -> None:
        repo = ROOT.parents[1]
        carriers = json.loads((repo / "shared" / "catalogs" / "carriers.json").read_text(encoding="utf-8"))
        self.assertGreater(len(carriers), 1400)
        for idx, c in enumerate(carriers):
            mcc = str(c.get("mcc", ""))
            mnc = str(c.get("mnc", ""))
            op = str(c.get("operator_numeric", ""))
            self.assertTrue(mcc.isdigit() and len(mcc) == 3, f"Invalid MCC at [{idx}]: {c}")
            self.assertTrue(mnc.isdigit() and len(mnc) in (2, 3), f"Invalid MNC at [{idx}]: {c}")
            self.assertEqual(mcc + mnc, op, f"Mismatched operator_numeric at [{idx}]: {c}")

    def test_profile_v1_schema_aligns_with_extended_contract(self) -> None:
        repo = ROOT.parents[1]
        schema = json.loads((repo / "shared" / "schema" / "profile-v1.schema.json").read_text(encoding="utf-8"))
        props = schema["properties"]
        self.assertIn("verified_boot_key", props["meta"]["properties"])
        for k in ("market_name", "user", "java_sdk_allowlist", "native_sdk_prop_packages"):
            self.assertIn(k, props["build"]["properties"])
        for k in (
            "storage_total_gb", "cpu_max_freq_little_khz", "cpu_max_freq_big_khz",
            "cpu_max_freq_prime_khz", "sensor_name_map", "cpu_implementer",
            "cpu_part_little", "cpu_part_big", "hw_egl", "hw_vulkan", "hw_gralloc",
        ):
            self.assertIn(k, props["hardware"]["properties"])
        for k in (
            "imei1", "imei_sv", "meid", "eid", "gid1", "ril_impl",
            "carrier_id", "cell_ci", "cell_pci", "cell_tac", "cell_earfcn",
        ):
            self.assertIn(k, props["telephony"]["properties"])
        for k in ("android_id_fixed", "gsf_id", "integrity_identity_mode"):
            self.assertIn(k, props["identifiers"]["properties"])
        self.assertIn("integer", props["battery"]["properties"]["drain_pct_per_hour"]["type"])
        self.assertIn("number", props["battery"]["properties"]["drain_pct_per_hour"]["type"])


if __name__ == "__main__":
    unittest.main()
