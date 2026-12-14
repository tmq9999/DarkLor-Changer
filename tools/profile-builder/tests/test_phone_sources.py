"""Offline source import and command-line regression tests."""
from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

BUILDER = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(BUILDER))

from phone_catalog.sources import read_sources, source_counts

HEADER = "Retail Branding,Marketing Name,Device,Model\r\n"
RECORDS = ['Samsung,,s1,ModelA', 'POCO,"Example, Pro",,']
SAMPLE = {"brand": "google", "manufacturer": "Google", "market_name": "Pixel",
          "device": "test", "model": "Example"}


class SourceTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name)
        self.root = self.folder / "raw"
        self.root.mkdir()
        self.lock = self.folder / "sources.lock.json"
        self.data = {"snapshot": "2026-12-14-r1", "cutoff_date": "2026-12-14", "sources": []}

    def save(self):
        self.lock.write_text(json.dumps(self.data), encoding="utf-8")

    def source(self, name, blob, kind="play_csv"):
        (self.root / name).write_bytes(blob)
        self.data["sources"].append({
            "id": name, "path": name, "kind": kind, "url": "local:" + name,
            "captured_on": "2026-12-14", "sha256": hashlib.sha256(blob).hexdigest(),
        })
        self.save()

    def google(self, records=RECORDS):
        self.source("play.csv", (HEADER + "\r\n".join(records) + "\r\n").encode("utf-16"))

    def run_cli(self, out):
        return subprocess.run(
            [sys.executable, "-B", str(BUILDER / "build_phone_catalog.py"), "inventory",
             "--lock", str(self.lock), "--root", str(self.root), "--out", str(out)],
            capture_output=True, text=True, encoding="utf-8", cwd=self.folder,
        )

    def test_utf16_and_blank_name(self):
        self.google()
        rows = read_sources(self.lock, self.root)
        self.assertEqual([r["raw"]["Marketing Name"] for r in rows], ["", "Example, Pro"])
        self.assertEqual(rows[1]["raw"]["Device"], "")
        self.assertEqual(rows[1]["raw"]["Model"], "")
        counts = source_counts(rows)["play.csv"]
        self.assertEqual((counts["primary"], counts["blank_samsung_names"]), (2, 1))

    def test_reject_changed_bytes(self):
        self.google()
        (self.root / "play.csv").write_bytes(b"not UTF-16")
        with self.assertRaisesRegex(ValueError, "sha256"):
            read_sources(self.lock, self.root)

    def test_row_id_survives_reorder(self):
        self.google()
        before = read_sources(self.lock, self.root)
        self.data["sources"].clear()
        self.google(reversed(RECORDS))
        after = read_sources(self.lock, self.root)
        self.assertEqual(sorted(r["row_id"] for r in before), sorted(r["row_id"] for r in after))
        raw = json.dumps(["play.csv", before[0]["raw"]], sort_keys=True, separators=(",", ":"))
        self.assertEqual(before[0]["row_id"], hashlib.sha256(raw.encode()).hexdigest())

    def test_duplicate_occurrences_and_allowlist(self):
        self.source("local.json", json.dumps([SAMPLE, {**SAMPLE, "serial": "private"}]).encode(),
                    "catalog_json")
        self.source("other.json", json.dumps([SAMPLE]).encode(), "catalog_json")
        rows = read_sources(self.lock, self.root)
        self.assertEqual(len(rows), 2)
        self.assertNotEqual(rows[0]["row_id"], rows[1]["row_id"])
        self.assertEqual(rows[0]["raw"], SAMPLE)
        self.assertEqual(rows[0]["occurrences"], 2)
        self.assertEqual(source_counts(rows)["local.json"]["rows"], 2)
        self.assertNotIn("private", json.dumps(rows))

    def test_aliases_outside_primary_are_not_counted_twice(self):
        self.google(["Xiaomi,POCO F1,b,M", "Redmi,POCO F5,c,N", "Mi,Mi 11,d,P",
                     "Haier,Galaxy TV,x,TV", "Other,Ｐｉｘｅｌ 8,y,Q", "Other,Another phone,z,Z"])
        counts = source_counts(read_sources(self.lock, self.root))["play.csv"]
        self.assertEqual((counts["rows"], counts["primary"], counts["name_review"],
                          counts["other"]), (6, 3, 2, 1))

    def test_reject_escaped_source_and_duplicate_id(self):
        self.google()
        for path in ("../play.csv", str(self.root / "play.csv"), r"..\play.csv"):
            with self.subTest(path=path):
                self.data["sources"][0]["path"] = path
                self.save()
                with self.assertRaisesRegex(ValueError, "path"):
                    read_sources(self.lock, self.root)
        self.data["sources"][0]["path"] = "play.csv"
        self.data["sources"].append(self.data["sources"][0])
        self.save()
        with self.assertRaisesRegex(ValueError, "duplicate"):
            read_sources(self.lock, self.root)

    def test_reject_broken_columns_or_record(self):
        for text in ("Brand,Device,Model\nS,a,b\n", HEADER + "Samsung,A,x\n",
                     HEADER + "Samsung,A,x,y,extra\n"):
            with self.subTest(text=text):
                self.data["sources"].clear()
                self.source("play.csv", text.encode("utf-16"))
                with self.assertRaisesRegex(ValueError, "columns"):
                    read_sources(self.lock, self.root)

    def test_reject_malformed_catalog_without_printing_values(self):
        for data in ({"model": "private"}, [{**SAMPLE, "brand": ["private"]}], [{}]):
            with self.subTest(data=data):
                self.data["sources"].clear()
                self.source("bad.json", json.dumps(data).encode(), "catalog_json")
                with self.assertRaises(ValueError) as exc:
                    read_sources(self.lock, self.root)
                self.assertNotIn("private", str(exc.exception))

    def test_cli_repeatable_and_refuses_overwrite(self):
        self.google(RECORDS + ["Other,Galaxy TV,r,T", "Other,Foo,z,T"])
        a, b = self.folder / "a", self.folder / "b"
        for out in (a, b):
            result = self.run_cli(out)
            self.assertEqual(result.returncode, 0, result.stderr)
        for name in ("candidates.json", "source-counts.json"):
            self.assertEqual((a / name).read_bytes(), (b / name).read_bytes())
        rows = json.loads((a / "candidates.json").read_bytes())
        self.assertEqual(len(rows), 3)
        self.assertEqual([r["row_id"] for r in rows], sorted(r["row_id"] for r in rows))
        summary = json.loads((a / "source-counts.json").read_bytes())
        self.assertEqual(summary["cutoff_date"], "2026-12-14")
        self.assertEqual(summary["sources"]["play.csv"]["rows"], 4)
        self.assertEqual(self.run_cli(a).returncode, 1)
        self.assertEqual((a / "candidates.json").read_bytes(), (b / "candidates.json").read_bytes())

    def test_cli_fails_closed_on_hash_or_baseline_mismatch(self):
        self.google()
        out = self.folder / "out"
        self.data["sources"][0]["expected"] = {"rows": 99}
        self.save()
        result = self.run_cli(out)
        self.assertEqual(result.returncode, 1)
        self.assertIn("expected 99", result.stderr)
        self.assertFalse(out.exists())
        (self.root / "play.csv").write_bytes(b"invalid")
        result = self.run_cli(out)
        self.assertIn("sha256", result.stderr)
        self.assertFalse(out.exists())

    @unittest.skipUnless(os.getenv("PHONE_CATALOG_ROOT"), "set PHONE_CATALOG_ROOT for pinned sources")
    def test_pinned_snapshot(self):
        lock = BUILDER.parents[1] / "shared/phone-catalog/sources.lock.json"
        root = Path(os.environ["PHONE_CATALOG_ROOT"])
        revision = root.name.rsplit("-",1)[-1]
        revised = revision in {"r3","r4"}
        if revised:
            lock = lock.with_name(f"sources.{revision}.lock.json")
        rows = read_sources(lock, root)
        counts = source_counts(rows)
        play = counts["google_play"]
        self.assertEqual((play["rows"], play["primary"], play["blank_samsung_names"]),
                         (55097, 4407, 47))
        self.assertEqual(play["name_review"], 13)
        self.assertEqual((counts["legacy"]["rows"], counts["audited"]["rows"]), (4122, 60) if revised else (4112, 41))


if __name__ == "__main__":
    unittest.main()
