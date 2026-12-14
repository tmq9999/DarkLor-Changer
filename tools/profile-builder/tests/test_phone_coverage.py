"""Synthetic checks for distinct coverage counts and fail-closed publication."""
from __future__ import annotations

from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from phone_catalog.coverage import GAP_FIELDS, YEAR_FIELDS, measure


BRANCHES = {"samsung": ("samsung", 2009), "pixel": ("google_pixel", 2016),
            "xiaomi_mi": ("xiaomi", 2011), "redmi": ("xiaomi", 2013),
            "poco": ("poco", 2018)}
REGIONS = dict(north_america="US", latin_america="BR", europe="DE", middle_east="AE",
               africa="EG", south_asia="IN", mainland_china="CN", hong_kong_taiwan="HK",
               japan="JP", korea="KR", southeast_asia="VN", oceania="AU")
CUTOFF = "2026-12-14"


def sample():
    inv = {k: [] for k in ("families", "generations", "phones", "variants", "decisions",
                             "markets", "years")}
    inv.update(cutoff_date=CUTOFF, evidence={"fixture": {"kind": "test"}})
    builds = {k: [] for k in ("stable", "partial", "beta", "conflicts")}
    for branch, (group, start) in BRANCHES.items():
        fid, gid, vid = branch + ".f", branch + ".g", branch + ".v"
        inv["families"].append(dict(family_id=fid, group=group, branch=branch,
                                    generations_complete=True, expected_generation_ids=[gid]))
        inv["generations"].append(dict(generation_id=gid, family_id=fid, phones_complete=True))
        sale = dict(action="include", first=f"{start}-01-01", last=f"{start}-01-31",
                    market="US", evidence_ids=["fixture"])
        inv["phones"].append(dict(group=group, branch=branch, family_id=fid, generation_id=gid,
                                  phone_id=branch, market_name=branch, variant_ids=[vid],
                                  variants_complete=True, scope="include", sale_windows=[sale]))
        inv["variants"].append(dict(variant_id=vid, phone_id=branch, markets=["US", "DE"],
                                    scope="include", sale_windows=[sale, dict(sale, market="DE")]))
        inv["decisions"].append(dict(row_id=branch, group=group, action="include", reason="fixture",
                                     occurrences=2, phone_id=branch, variant_ids=[vid],
                                     evidence_ids=["fixture"]))
        builds["stable"].append(dict(variant_id=vid, build_key=[vid, "stable", "A", "01"]))
        for year in range(start, 2027):
            inv["years"].append(dict(group=group, branch=branch, year=year, evidence_ids=["fixture"],
                                     through_date=CUTOFF if year == 2026 else f"{year}-12-31",
                                     expected_models=[branch] if year == start else [],
                                     status="reviewed" if year == start else "no_release"))
    for group in sorted({v[0] for v in BRANCHES.values()}):
        for region, country in REGIONS.items():
            inv["markets"].append(dict(group=group, region=region, market=country,
                                       reviewed_through=CUTOFF, evidence_ids=["fixture"],
                                       status="reviewed" if country in {"US", "DE"} else "no_sales"))
    return inv, builds


class PhoneCoverageTests(unittest.TestCase):
    def setUp(self):
        self.inv, self.builds = sample()

    def report(self):
        return measure(self.inv, self.builds)

    def test_complete_fixture_and_order_independence(self):
        report = self.report()
        self.assertEqual(report["blockers"], [])
        self.assertTrue(report["complete"])
        self.assertEqual(len(report["years"]), 68)
        self.assertEqual(len(report["branches"]), 5)
        self.assertEqual(report["totals"]["verified_phones"], 5)
        self.assertEqual(report["totals"]["verified_variants"], 5)
        self.assertEqual(report["sources"]["total"], 10)
        self.assertTrue(all(set(y) == set(YEAR_FIELDS) for y in report["years"]))
        for rows in [*self.inv.values(), *self.builds.values()]:
            if isinstance(rows, list):
                rows.reverse()
        self.assertEqual(report, self.report())

    def test_multiple_builds_count_once(self):
        self.builds["stable"].append(dict(variant_id="samsung.v",
                                          build_key=["samsung.v", "stable", "B", "02"]))
        self.inv["variants"].append(dict(self.inv["variants"][0], variant_id="second"))
        self.inv["phones"][0]["variant_ids"].append("second")
        self.builds["beta"].append(dict(variant_id="second"))
        self.inv["phones"].append(dict(self.inv["phones"][0], phone_id="other", variant_ids=[]))
        report = self.report()
        group = report["groups"]["samsung"]
        self.assertEqual((group["verified_phones"], group["phones"]), (0, 2))
        self.assertEqual((group["verified_variants"], group["variants"]), (1, 2))
        self.assertEqual(group["variant_ratio"], 0.5)
        self.assertEqual(report["variants"]["second"]["status"], "beta_only")
        self.assertEqual(report["phones"]["other"]["status"], "missing")
        self.assertFalse(report["complete"])
        self.assertTrue(all(set(g) == set(GAP_FIELDS) for g in report["gaps"]))

    def test_unknown_variant_and_empty_brand_block_completion(self):
        self.inv["phones"][0]["scope"] = "review"
        self.inv["variants"][0]["scope"] = "review"
        self.builds["stable"].pop(0)
        report = self.report()
        self.assertIsNone(report["groups"]["samsung"]["variant_ratio"])
        self.assertEqual(report["groups"]["samsung"]["candidate_phones"], 1)
        self.assertFalse(report["complete"])
        self.assertIn("empty_group", report["blockers"])

    def test_missing_middle_generation(self):
        self.inv["families"][0]["expected_generation_ids"].append("not-present")
        report = self.report()
        self.assertIn("missing_generation", report["blockers"])
        self.assertEqual(report["groups"]["samsung"]["verified_families"], 0)
        self.assertTrue(any(g["generation_id"] == "not-present" for g in report["gaps"]))

    def test_missing_year(self):
        self.inv["years"][9] = dict(self.inv["years"][8])
        report = self.report()
        self.assertIn("missing_year", report["blockers"])
        self.assertIn("duplicate_year", report["blockers"])
        self.assertFalse(report["complete"])

    def test_last_day_not_reviewed(self):
        self.inv["markets"][0]["reviewed_through"] = "2026-12-13"
        self.assertIn("cutoff_pending", self.report()["blockers"])
        self.inv["markets"][0]["reviewed_through"] = CUTOFF
        self.inv["years"][-1]["through_date"] = "2026-12-13"
        self.assertIn("cutoff_pending", self.report()["blockers"])

    def test_no_assumed_closure_and_unverified_evidence(self):
        self.inv["years"][0]["evidence_ids"] = ["unknown"]
        self.inv["markets"][0].pop("evidence_ids")
        self.inv["phones"][0].pop("variants_complete")
        self.inv["generations"][1].pop("phones_complete")
        self.inv["families"][2].pop("generations_complete")
        report = self.report()
        self.assertEqual(report["totals"]["verified_phones"], 4)
        self.assertEqual(report["totals"]["verified_generations"], 3)
        self.assertEqual(report["totals"]["verified_families"], 2)
        self.assertIn("year_pending", report["blockers"])
        self.assertIn("market_pending", report["blockers"])
        self.assertFalse(report["complete"])

    def test_conflicts_remain_blockers_even_with_other_stable(self):
        self.builds["conflicts"] = [dict(variant_id="samsung.v")]
        self.builds["partial"] = [dict(variant_id="samsung.v", reasons=["missing_field"])]
        self.builds["beta"] = [dict(variant_id="samsung.v")]
        report = self.report()
        self.assertEqual(report["variants"]["samsung.v"]["status"], "verified")
        self.assertIn("conflict", report["blockers"])
        self.assertTrue(any(g["status"] == "conflict" for g in report["gaps"]))
        self.builds["stable"].pop(0)
        self.assertEqual(self.report()["variants"]["samsung.v"]["status"], "conflict")
        self.builds["conflicts"].clear()
        self.assertEqual(self.report()["variants"]["samsung.v"]["status"], "beta_only")
        self.builds["beta"].clear()
        self.assertEqual(self.report()["variants"]["samsung.v"]["status"], "partial")

    def test_review_rows_and_unassigned_year(self):
        self.inv["decisions"].append(dict(row_id="unknown", group=None, action="review",
                                          occurrences=7, reason="outside_brand", phone_id=None))
        self.inv["variants"][0]["sale_windows"] = []
        self.inv["phones"][0]["sale_windows"] = []
        report = self.report()
        self.assertEqual(report["sources"]["total"], 17)
        self.assertEqual(report["sources"]["review"], 7)
        self.assertIn("unknown_sale_year", report["blockers"])
        self.assertTrue(any(g["row_id"] == "unknown" for g in report["gaps"]))
        self.assertFalse(report["complete"])

    def test_no_release_is_not_inferred_from_empty_list(self):
        self.inv["years"][0]["status"] = "no_release"
        self.assertIn("year_pending", self.report()["blockers"])
        self.inv["years"][0]["status"] = "reviewed"
        self.inv["years"][0]["expected_models"] = ["absent"]
        self.assertIn("year_pending", self.report()["blockers"])

    def test_invalid_references_cannot_silently_count(self):
        self.builds["stable"].append(dict(variant_id="absent"))
        with self.assertRaises(ValueError):
            self.report()
        self.builds["stable"].pop()
        self.inv["variants"].append(self.inv["variants"][0])
        with self.assertRaises(ValueError):
            self.report()

    def test_pending_market_on_an_otherwise_confirmed_phone(self):
        self.inv["phones"][0]["sale_windows"].append(
            dict(market="FR", action="review", first=None, last=None))
        report = self.report()
        self.assertIn("sale_window_pending", report["blockers"])
        self.assertEqual(report["groups"]["samsung"]["verified_phones"], 0)
        self.assertTrue(any(g["market"] == "FR" for g in report["gaps"]))

    def test_missing_source_evidence_and_omitted_phone(self):
        self.inv["decisions"][0]["evidence_ids"] = []
        self.inv["generations"][0]["expected_phone_ids"] = ["samsung", "absent"]
        report = self.report()
        self.assertFalse(report["complete"])
        self.assertIn("source_pending", report["blockers"])
        self.assertIn("missing_phone", report["blockers"])

    def test_one_branch_with_no_markets_cannot_close(self):
        self.inv["markets"] = [m for m in self.inv["markets"] if m["group"] != "xiaomi"]
        report = self.report()
        self.assertIn("missing_region", report["blockers"])
        self.assertIn("missing_market", report["blockers"])


if __name__ == "__main__":
    unittest.main()
