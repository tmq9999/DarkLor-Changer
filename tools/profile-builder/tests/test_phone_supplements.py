"""Check additional regional sources and keep update notices separate from complete builds."""
import copy
import csv
import tempfile
import json
import os
from pathlib import Path
import sys
import unittest

BUILDER = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(BUILDER))
from phone_catalog.offline import load_snapshot
from phone_catalog.updates import notice_gaps, add_supplement
from phone_catalog.props import REQUIRED
from phone_catalog.bundle import _report, build, verify_bundle, _sha, _json
from phone_catalog.summary import write_summary


class SupplementTests(unittest.TestCase):
    def setUp(self):
        self.inv = dict(cutoff_date="2026-12-14",
                        evidence={"ref":{"url":"https://example.org/one", "captured_on":"2026-12-14",
                                         "notice_variants":["sample.v"]}},
                        variants=[dict(variant_id="sample.v",model="Demo",markets=["JP"],
                                       scope="include",carrier_branch="Carrier",
                                       sale_windows=[dict(market="JP",action="include",
                                                          first="2020-01-01",last="2020-01-01")])],
                        updates=[dict(variant_id="sample.v",market="JP",model="Demo",
                                      carrier="Carrier",release="15",released_on="2025-02-11",
                                      evidence_id="ref",kind="os_upgrade")])

    def test_notice_is_partial_and_cannot_fill_software_fields(self):
        issues = notice_gaps(self.inv)
        self.assertEqual(len(issues),1)
        self.assertEqual(set(issues[0]["missing_fields"]),set(REQUIRED)-{"release","model"})
        self.assertIn("release_unverified",issues[0]["reasons"])
        self.assertEqual(notice_gaps({}),[])

    def test_notice_requires_correct_region_date_carrier_and_evidence(self):
        for field, value in (("market","US"),("model","other"),("carrier","wrong"),("release",""),
                             ("variant_id","missing"),("evidence_id","missing"),("kind","beta"),
                             ("released_on","2026-02-29"),("released_on","2019-01-01"),
                             ("released_on","2026-12-15"),("unlisted","value")):
            with self.subTest(field=field), self.assertRaises(ValueError):
                inv = copy.deepcopy(self.inv)
                inv["updates"][0][field]=value
                notice_gaps(inv)
        self.inv["updates"] *= 2
        with self.assertRaises(ValueError):
            notice_gaps(self.inv)

    def test_source_scope_and_capture_date(self):
        for changes in (dict(captured_on="2024-12-31"),dict(notice_variants=["sample.other"])):
            inv = copy.deepcopy(self.inv)
            inv["evidence"]["ref"].update(changes)
            with self.assertRaises(ValueError):
                notice_gaps(inv)

    def test_supplement_rejects_unexpected_fields_and_private_urls(self):
        for changes in (dict(url="https://"), dict(url="https://a:b@example.org/"),
                        dict(url="https://example.org/?token=private"),dict(extra="unexpected")):
            src = dict(url="https://example.org/doc", path="evidence/ref.html",
                       captured_on="2026-12-14", sha256="a"*64)
            src.update(changes)
            with self.subTest(changes=changes),self.assertRaises(ValueError):
                add_supplement(dict(phones={},evidence={}), [], {"evidence":{"s":src}},
                               lambda path,sha: None)

    def test_no_replacement_or_unlinked_variant(self):
        for data in (dict(phones={"existing":{}}),dict(variants=[dict(phone_id="unknown")]),
                     dict(windows={"missing":[]}),dict(evidence={"old":{}})):
            with self.subTest(data=data),self.assertRaises(ValueError):
                add_supplement(dict(phones={"existing":{}},evidence={"old":{}}),
                               [],data,lambda path,sha:None)

    @unittest.skipUnless(os.getenv("PHONE_CATALOG_ROOT","").rstrip("/\\").endswith("-r4"),
                         "requires pinned R4 inputs")
    def test_market_links_and_accounting(self):
        lock=BUILDER.parents[1]/"shared/phone-catalog/sources.r4.lock.json"
        inv,observations,_,_=load_snapshot(lock,Path(os.environ["PHONE_CATALOG_ROOT"]))
        self.assertEqual(len(inv["decisions"]),5095)
        self.assertEqual(sum(inv["counts"].values()),6490)
        self.assertLess(inv["counts"]["review"],5303)
        self.assertFalse(observations)
        self.assertGreater(len(inv["updates"]),80)
        variants={v["variant_id"]:v for v in inv["variants"]}
        groups={p["phone_id"]:p["group"] for p in inv["phones"]}
        self.assertEqual({groups[v["phone_id"]] for v in variants.values()},
                         {"samsung","google_pixel","xiaomi","poco"})
        for model,name in (("SC-02F","samsung.galaxy-j"),("SC-03E","samsung.galaxy-s3-alpha"),
                           ("SCV49","samsung.galaxy-a21-simple"),("XIG04","xiaomi_mi.xiaomi-13t")):
            rows=[r for r in inv["decisions"] if r["model"]==model and r["source_id"]=="google_play"]
            self.assertTrue(rows)
            for r in rows:
                self.assertEqual(r["phone_id"],name)
                self.assertEqual(len(r["variant_ids"]),1)
                self.assertEqual(variants[r["variant_ids"][0]]["model"],model)
        # The legacy import alone does not establish Japanese carrier provenance.
        self.assertFalse(any(r["variant_ids"] for r in inv["decisions"]
                             if r["source_id"]=="legacy" and r["model"]=="XIG04"))
        self.assertEqual(sum(r["reason"]=="carrier_model_and_sale" for r in inv["decisions"]),136)
        self.assertFalse(any(r["variant_ids"] for r in inv["decisions"] if r["model"]=="23127PN0CG"))
        self.assertEqual(sum(v["model"]=="25113PN0EG" for v in variants.values()),1)
        self.assertEqual(len({(v["phone_id"],v["model"],v["carrier_branch"]) for v in variants.values()}),
                         len(variants))
        report=_report(inv,dict(stable=[],beta=[],partial=[],conflicts=[]))
        self.assertFalse(report["complete"])
        self.assertGreater(len(report["partial"]),20)
        self.assertEqual(report["totals"]["verified_variants"],0)

    @unittest.skipUnless(os.getenv("PHONE_CATALOG_ROOT","").rstrip("/\\").endswith("-r4"),
                         "requires pinned R4 inputs")
    def test_report_and_rehashed_notice_validation(self):
        lock = BUILDER.parents[1]/"shared/phone-catalog/sources.r4.lock.json"
        root = Path(os.environ["PHONE_CATALOG_ROOT"])
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)/"bundle"
            out = Path(tmp)/"report"
            meta = build(lock,root,folder)
            page = write_summary(folder,lock,root,out).read_text(encoding="utf8")
            for term in ('placeholder="Ví dụ Pixel', 'id="brand"', 'id="order"', 'data-date="2009-06-25"',
                         "SC-51E", "os-updates.csv", "pending-market-links.csv"):
                self.assertIn(term,page)
            catalog = json.loads((folder/"catalog.json").read_bytes())
            inv = catalog["inventory"]
            summary = json.loads((out/"summary.json").read_bytes())
            self.assertEqual(summary["software_notices"],len(inv["updates"]))
            self.assertEqual(summary["notice_variants"],len({r["variant_id"] for r in inv["updates"]}))
            for filename,n in (("os-updates.csv",len(inv["updates"])),("pending-market-links.csv",5)):
                with (out/filename).open(encoding="utf-8-sig",newline="") as f:
                    rows = list(csv.DictReader(f))
                self.assertEqual(len(rows),n)
                self.assertTrue(all(row["source_url"].startswith("https://") for row in rows))
            manifest = json.loads(meta.read_bytes())
            for group,field,value in (("updates","release","98"),("updates","carrier","wrong"),
                                      ("updates","evidence_id","play_list"),
                                      ("pending_links","market","ZZ")):
                changed = copy.deepcopy(catalog)
                changed["inventory"][group][0][field] = value
                blob = _json(changed)
                (folder/"catalog.json").write_bytes(blob)
                manifest["files"]["catalog.json"] = _sha(blob)
                meta.write_bytes(_json(manifest))
                self.assertTrue(verify_bundle(folder),field)
