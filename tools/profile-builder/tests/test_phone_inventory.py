"""Task 2, offline metadata classification and regional inventory."""
from __future__ import annotations

import copy
import csv
import json
import os
from pathlib import Path
import sys
import tempfile
import unittest

BUILDER = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(BUILDER))

from phone_catalog.inventory import resolve_inventory, sale_action
from build_phone_catalog import write_inventory


def row(key, brand, name, model="X1", count=1):
    return {"source_id": "play", "row_id": key, "occurrences": count, "bucket": "primary",
            "raw": {"Retail Branding": brand, "Marketing Name": name,
                    "Model": model, "Device": "shared"}}


def variant(code, markets, carrier="open", sale="2026-12-14"):
    return {"variant_id": code, "model": "X1", "hardware_revision": "rev1",
            "region_branch": "eu", "carrier_branch": carrier,
            "sale_windows": [{"market": m, "first": sale, "last": sale,
                              "evidence_ids": ["sale"]} for m in markets]}


def config():
    return {
        "cutoff_date": "2026-12-14",
        "evidence": {key: {"url": "https://example.com/" + key, "captured_on": "2026-12-14",
                           "sha256": "a" * 64} for key in ("sale", "device")},
        "phones": {
            "poco.f5": {"group": "poco", "branch": "poco", "family_id": "poco.f",
                        "generation_id": "poco.f5", "market_name": "POCO F5",
                        "brands": ["POCO", "Redmi"], "aliases": ["POCO Five"],
                        "evidence_ids": ["device"]}},
    }


class InventoryTests(unittest.TestCase):
    def setUp(self):
        self.rules = config()
        self.phone = self.rules["phones"]["poco.f5"]
        self.physical = row("f5", "Redmi", "POCO F5")
        self.markets = [{"region": "europe", "countries": ["DE", "FR"]},
                        {"region": "oceania", "countries": []}]

    def resolve(self, rows, decisions=None):
        return resolve_inventory(rows, self.rules, self.markets, decisions or [])

    def test_rebrand_and_non_phone(self):
        data = self.resolve([self.physical, row("pad", "POCO", "POCO Pad C1"),
                             row("tablet", "Google", "Pixel Tablet"), row("blank", "Samsung", "")])
        by_id = {d["row_id"]: d for d in data["decisions"]}
        f5, pad, tablet, blank = [by_id[k] for k in ("f5", "pad", "tablet", "blank")]
        self.assertEqual((f5["group"], f5["raw_brand"]), ("poco", "Redmi"))
        self.assertEqual([d["action"] for d in (pad, tablet, blank)], ["exclude", "exclude", "review"])
        self.assertEqual(f5["action"], "review")
        self.assertEqual(f5["variant_ids"], [])
        self.assertTrue(any(m["region"] == "oceania" and m["status"] == "pending"
                            for m in data["markets"]))

    def test_missing_name_and_oem_only(self):
        self.phone["variants"] = [variant("oem", ["DE"])]
        data = self.resolve([row("blank", "Samsung", "", count=5)])
        self.assertIn("poco.f5", [p["phone_id"] for p in data["phones"]])
        self.assertEqual(data["decisions"][0]["reason"], "missing_name")
        self.assertEqual(data["counts"]["review"], 5)
        self.assertEqual(data["variants"][0]["markets"], ["DE"])

    def test_shared_market_and_carrier_split(self):
        self.phone["variants"] = [variant("shared", ["FR", "DE"]), variant("carrier", ["DE"], "mobile")]
        data = self.resolve([self.physical])
        variants = {v["variant_id"]: v for v in data["variants"]}
        self.assertEqual((len(variants), variants["shared"]["markets"]), (2, ["DE", "FR"]))
        self.assertEqual(data["decisions"][0]["variant_ids"], [])
        self.assertEqual(data["decisions"][0]["reason"], "ambiguous_variant")
        link = {"row_id": "f5", "action": "include", "reason": "carrier_confirmed",
                "evidence_ids": ["sale"], "phone_id": "poco.f5", "variant_ids": ["carrier"]}
        decided = self.resolve([self.physical], [link])["decisions"][0]
        self.assertEqual(decided["variant_ids"], ["carrier"])
        self.assertEqual(decided["action"], "include")
        self.assertEqual(decided["evidence_ids"], ["device", "play", "sale"])

    def test_alias_does_not_rename_variant(self):
        self.phone["variants"] = [variant("eu-001", ["FR"])]
        before = self.resolve([self.physical])
        self.phone.update(market_name="POCO Five", aliases=["POCO F5"])
        after = self.resolve([row("same", "POCO", "  ＰＯＣＯ   f5 ")])
        self.assertEqual(before["variants"], after["variants"])
        self.assertEqual(after["decisions"][0]["phone_id"], "poco.f5")
        self.assertEqual(after["decisions"][0]["variant_ids"], [])
        self.assertEqual(after["decisions"][0]["reason"], "unresolved_market")

    def test_unconfirmed_country_and_future_phone(self):
        self.phone["variants"] = [variant("only-known-country", ["DE"])]
        item = self.resolve([self.physical])["decisions"][0]
        self.assertEqual((item["action"], item["variant_ids"]), ("review", []))
        self.phone["variants"] = []
        self.phone["sale_windows"] = variant("future", ["DE"], sale="2026-12-15")["sale_windows"]
        self.assertEqual(self.resolve([self.physical])["decisions"][0]["reason"], "after_cutoff")
        with self.assertRaises(ValueError):
            sale_action("2026-02-29", None, "2026-12-14", False)

    def test_no_unpinned_evidence_or_unreviewed_assignment(self):
        self.rules["evidence"]["device"] = "https://example.com/not-pinned"
        with self.assertRaises(ValueError):
            self.resolve([self.physical])

    def test_model_scope_is_independent_of_variant_assignment(self):
        self.assertEqual(self.resolve([])["phones"][0]["scope"], "review")
        self.phone["variants"] = [variant("eu", ["DE"], sale="2026-12-15")]
        after = self.resolve([self.physical])
        self.assertEqual(after["phones"][0]["scope"], "exclude")
        self.assertEqual(after["variants"][0]["scope"], "exclude")
        self.phone["variants"].append(variant("fr", ["FR"]))
        mixed = self.resolve([self.physical])
        self.assertEqual(mixed["phones"][0]["scope"], "include")
        self.assertEqual(mixed["decisions"][0]["action"], "review")

    def test_malformed_configuration_is_rejected(self):
        self.phone["brands"] = "POCO"
        with self.assertRaises(ValueError):
            self.resolve([self.physical])
        self.phone["brands"] = ["POCO"]
        self.phone["variants"] = [variant("eu", ["DE"])]
        self.phone["variants"][0]["sale_windows"][0]["precision"] = "invented"
        with self.assertRaises(ValueError):
            self.resolve([self.physical])

    def test_sale_cutoff_by_market(self):
        windows = [("2026-12-14", "2026-12-14", False), ("2026-12-15", "2026-12-15", False),
                   ("2026-12-12", "2026-12-12", True), ("2026-12-01", "2026-12-31", False),
                   ("2011-01-01", "2011-12-31", False)]
        self.assertEqual([sale_action(a, b, "2026-12-14", p) for a, b, p in windows],
                         ["include", "exclude", "review", "review", "include"])
        self.assertEqual(sale_action(None, None, "2026-12-14", False), "review")
        for invalid in ("2026-02-29", "20261201", "2026-12-31"):
            with self.assertRaises(ValueError):
                sale_action(invalid, "2026-12-14", "2026-12-14", False)

    def test_out_of_period_market_does_not_leak_into_variant(self):
        item = variant("eu", ["DE"])
        item["sale_windows"].extend(variant("eu", ["FR"], sale="2026-12-15")["sale_windows"])
        self.phone["variants"] = [item]
        data = self.resolve([self.physical])
        self.assertEqual(data["variants"][0]["markets"], ["DE"])
        self.assertEqual({s["action"] for s in data["variants"][0]["sale_windows"]},
                         {"include", "exclude"})
        self.phone["variants"] = [variant("eu", ["FR"], sale="2026-12-15")]
        self.assertEqual(self.resolve([self.physical])["decisions"][0]["action"], "exclude")

    def test_reject_dangling_links_and_collisions(self):
        override = {"row_id": "f5", "action": "include", "reason": "verified",
                    "evidence_ids": ["device"], "phone_id": "poco.f5", "variant_ids": ["absent"]}
        for change in ({}, {"phone_id": "missing"}, {"row_id": "missing"},
                       {"evidence_ids": ["unknown"]}, {"evidence_ids": []}):
            with self.subTest(change=change), self.assertRaises(ValueError):
                self.resolve([self.physical], [{**override, **change}])
        self.phone["variants"] = [variant("dup", ["DE"]), variant("dup", ["FR"])]
        with self.assertRaises(ValueError):
            self.resolve([self.physical])
        self.phone["variants"] = []
        self.rules["phones"]["poco.other"] = copy.deepcopy(self.phone)
        with self.assertRaises(ValueError):
            self.resolve([self.physical])

    def test_no_cross_brand_or_codename_merges(self):
        rows = [row("other", "Lava", "POCO F5"), row("x", "POCO", "POCO F5 Pro"),
                row("unknown", "Samsung", "Galaxy S2 Duos TV"), row("y", "Samsung", "Galaxy Note8"),
                row("z", "Redmi", "K30 PRO"), row("pad", "Samsung", "Galaxy Note 8.0")]
        data = self.resolve(rows)
        self.assertEqual(data["counts"], {"include": 0, "exclude": 1, "review": 5})
        self.assertTrue(all(d["phone_id"] is None for d in data["decisions"]))
        self.assertEqual(data, self.resolve(list(reversed(rows))))

    def test_explicit_decision_precedes_alias(self):
        choice = {"row_id": "f5", "action": "exclude", "reason": "documented_exception",
                  "evidence_ids": ["device"], "phone_id": None, "variant_ids": []}
        self.assertEqual(self.resolve([self.physical], [choice])["counts"]["exclude"], 1)
        with self.assertRaises(ValueError):
            self.resolve([self.physical], [choice, choice])

    def test_independent_markets_and_invalid_codes(self):
        self.phone["variants"] = [variant("unknown", ["XX"])]
        with self.assertRaises(ValueError):
            self.resolve([self.physical])
        self.phone["variants"] = [variant("same", ["DE", "DE"])]
        with self.assertRaises(ValueError):
            self.resolve([self.physical])

    @unittest.skipUnless(os.getenv("PHONE_CATALOG_ROOT"), "requires pinned sources")
    def test_cli_real_data_and_locked_rules(self):
        lock = BUILDER.parents[1] / "shared/phone-catalog/sources.lock.json"
        root = Path(os.environ["PHONE_CATALOG_ROOT"])
        revision = root.name.rsplit("-",1)[-1]
        revised = revision in {"r3","r4"}
        if revised:
            lock = lock.with_name(f"sources.{revision}.lock.json")
        with tempfile.TemporaryDirectory() as folder:
            out = Path(folder) / "inventory"
            write_inventory(lock, root, out)
            report = json.loads((out / "inventory.json").read_bytes())
            self.assertEqual(sum(report["counts"].values()), 6490 if revised else 6461)
            self.assertEqual(len(report["decisions"]), 5095 if revised else 5076)
            self.assertTrue(all(not d["variant_ids"] for d in report["decisions"]
                                if d["model"] == "23127PN0CG"))
            included = sum(p["scope"] == "include" for p in report["phones"])
            if revised:
                self.assertGreaterEqual(included, 167)
            else:
                self.assertEqual(included, 48)
            self.assertEqual(len([p for p in report["phones"] if p["group"] == "google_pixel"]), 38)
            by_id = {p["phone_id"] for p in report["phones"]}
            self.assertTrue(all(not d["phone_id"] or d["phone_id"] in by_id for d in report["decisions"]))
            with (out / "review.csv").open(encoding="utf-8-sig", newline="") as stream:
                pending = list(csv.DictReader(stream))
            self.assertEqual(sum(int(d["occurrences"]) for d in pending), report["counts"]["review"])
            self.assertEqual(sum(d["reason"] == "missing_name" for d in pending), 39 if revised else 47)
            self.assertTrue(all(d["action"] == "review" for d in report["decisions"]
                                if d["raw_brand"] in {"Haier", "Lava", "Meitu", "Radger"}))
            self.assertEqual({p["group"] for p in report["phones"]},
                             {"samsung", "xiaomi", "poco", "google_pixel"})
            for name in ("aliases.json", "markets.json", lock.name):
                (out / name).write_bytes((lock.parent / name).read_bytes())
            (out / "aliases.json").write_text("{}", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "sha256"):
                write_inventory(out / lock.name, root, Path(folder) / "bad")


if __name__ == "__main__":
    unittest.main()
