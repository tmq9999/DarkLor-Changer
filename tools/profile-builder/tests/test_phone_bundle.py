"""End-to-end offline package contract."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

BUILDER = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(BUILDER))
from phone_catalog.bundle import build, verify_bundle

FIXTURE = Path(__file__).parent / "fixtures/phone-catalog"


def make(folder):
    return build(FIXTURE/"sources.lock.json", FIXTURE, folder)


class BundleTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.a = Path(temp.name)/"a"
        self.b = Path(temp.name)/"b"

    def test_deterministic_bytes(self):
        self.assertEqual(make(self.a).read_bytes(), make(self.b).read_bytes())
        self.assertEqual(verify_bundle(self.a), [])
        report = json.loads((self.a/"coverage.json").read_bytes())
        self.assertFalse(report["complete"])
        self.assertEqual(report["totals"]["verified_variants"], 1)
        self.assertEqual(report["totals"]["verified_phones"], 0)
        self.assertEqual(report["variants"]["demo.two"]["status"], "beta_only")
        self.assertEqual(report["totals"]["years"], 68)
        manifest = json.loads((self.a/"manifest.json").read_bytes())
        self.assertEqual((manifest["counts"]["stable"], manifest["counts"]["beta"]), (2,1))
        for path in self.a.glob("*.csv"):
            self.assertNotIn(b"\r\n", path.read_bytes())
        with self.assertRaises(FileExistsError):
            make(self.a)

    def test_corrupt_bundle(self):
        make(self.a)
        (self.a/"catalog.json").write_bytes(b"{}")
        self.assertIn("hash_mismatch:catalog.json", verify_bundle(self.a))
        make(self.b)
        path = self.b/"manifest.json"
        manifest = json.loads(path.read_bytes())
        manifest["counts"]["phones"] += 1
        path.write_text(json.dumps(manifest),encoding="utf-8")
        self.assertTrue(verify_bundle(self.b))

    def test_changed_coverage_with_new_hash_is_rejected(self):
        meta = make(self.a)
        path = self.a/"coverage.json"
        report = json.loads(path.read_bytes())
        report.update(complete=True, blockers=[])
        path.write_text(json.dumps(report),encoding="utf-8")
        manifest = json.loads(meta.read_bytes())
        manifest["files"][path.name] = hashlib.sha256(path.read_bytes()).hexdigest()
        meta.write_text(json.dumps(manifest),encoding="utf-8")
        self.assertTrue(verify_bundle(self.a))

    def test_cli_coverage_exit(self):
        make(self.a)
        for args, code in (([],0), (["--require-complete"],2)):
            result = subprocess.run([sys.executable,"-B",str(BUILDER/"build_phone_catalog.py"),
                                     "verify","--bundle",str(self.a),*args],capture_output=True)
            self.assertEqual(result.returncode,code,result.stderr)

    def test_unknown_sensitive_fields_fail_before_export(self):
        import shutil
        shutil.copytree(FIXTURE,self.a)
        path = self.a/"observations.json"
        rows = json.loads(path.read_bytes())
        rows[0]["props"]["private"] = "never-print-this"
        path.write_text(json.dumps(rows),encoding="utf-8")
        lock = self.a/"sources.lock.json"
        data = json.loads(lock.read_bytes())
        data["inputs"][path.name] = hashlib.sha256(path.read_bytes()).hexdigest()
        lock.write_text(json.dumps(data),encoding="utf-8")
        with self.assertRaises(ValueError) as caught:
            build(lock,self.a,self.b)
        self.assertNotIn("never-print-this",str(caught.exception))
        self.assertFalse(self.b.exists())

    def test_invalid_review_link_is_rejected(self):
        meta = make(self.a)
        path = self.a/"catalog.json"
        catalog = json.loads(path.read_bytes())
        catalog["inventory"]["phones"][0]["review_evidence_ids"] = ["unknown"]
        path.write_text(json.dumps(catalog),encoding="utf-8")
        manifest = json.loads(meta.read_bytes())
        manifest["files"][path.name] = hashlib.sha256(path.read_bytes()).hexdigest()
        meta.write_text(json.dumps(manifest),encoding="utf-8")
        self.assertTrue(verify_bundle(self.a))
