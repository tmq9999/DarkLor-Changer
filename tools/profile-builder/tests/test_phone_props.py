"""Audit the evidence on synthetic, non-device fixtures."""
import copy
import json
from pathlib import Path
import sys
import unittest

BUILDER = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(BUILDER))
from phone_catalog.props import REQUIRED, OPTIONAL, validate_builds


def sample(vid="demo.one", version="demo.1", channel="stable"):
    key = [vid, channel, version, "sample"]
    props = dict(brand="Fixture", manufacturer="Fixture", model="Test", market_name="Demo",
                 device="test", product="sample", release="12", sdk=32, build_id=version,
                 incremental="sample")
    ref = "-".join(key)
    row = dict(variant_id=vid, channel=channel, released_on="2026-12-14", props=props,
               field_sources={k: [ref] for k in props}, release_evidence_ids=[ref])
    source = dict(kind="oem", url="https://example.org/fixture", sha256="f"*64,
                  captured_on="2026-12-14", locator="test fixture", build_key=key,
                  fields=sorted(props), released_on=row["released_on"])
    return row, {ref: source}


class PropsTests(unittest.TestCase):
    def setUp(self):
        self.inv = dict(cutoff_date="2026-12-14",
                        variants=[dict(variant_id="demo."+x, scope="include") for x in ("one","two")])
        self.apis = {"12": [31, 32]}

    def check(self, *pairs):
        return validate_builds(self.inv, [r for r, _ in pairs],
                               {k:v for _, ev in pairs for k,v in ev.items()}, self.apis)

    def test_beta_and_unproven_stable(self):
        row, ev = sample()
        row["release_evidence_ids"] = []
        result = self.check(sample(channel="beta"), (row, ev))
        self.assertEqual((len(result["stable"]), len(result["beta"])), (0, 1))
        self.assertIn("release_unverified", result["partial"][0]["reasons"])
        row, ev = sample()
        next(iter(ev.values()))["kind"] = "test_capture"
        self.assertFalse(self.check((row, ev))["stable"])

    def test_distinct_builds_and_conflict(self):
        a, b = sample(), sample(version="demo.2")
        self.assertEqual(len(self.check(a, b)["stable"]), 2)
        copy_a = copy.deepcopy(a)
        self.assertEqual(len(self.check(a, copy_a)["stable"]), 1)
        copy_a[0]["props"]["model"] = "Disputed"
        result = self.check(a, b, copy_a)
        self.assertEqual((len(result["stable"]), len(result["conflicts"])), (1, 1))
        self.assertEqual(result, self.check(copy_a, b, a))

    def test_reject_invalid_fields(self):
        row, ev = sample()
        row["props"].update(sdk=30, first_api_level=33, security_patch="2026-02-29",
                            private="never-echo-this")
        result = self.check((row, ev))
        self.assertTrue({"api_mismatch", "invalid_date", "unknown_field", "first_api_level"}
                        <= set(result["partial"][0]["reasons"]))
        self.assertNotIn("never-echo-this", json.dumps(result))
        row, ev = sample()
        row["props"]["sdk"] = True
        self.assertFalse(self.check((row, ev))["stable"])

    def test_no_cross_variant_merge(self):
        a, b = sample(), sample(vid="demo.two")
        del a[0]["props"]["product"]
        del b[0]["props"]["model"]
        self.assertFalse(self.check(a, b)["stable"])
        a, b = sample(), sample()
        del a[0]["props"]["product"]
        del b[0]["props"]["model"]
        self.assertEqual(len(self.check(a,b)["stable"]), 1)
        a, b = sample(), sample(vid="demo.two")
        self.assertFalse(self.check((a[0], b[1]))["stable"])

    def test_dates_and_evidence(self):
        for day in ("2026-02-29", "2026-12-15", None, "20261214"):
            row, ev = sample()
            row["released_on"] = next(iter(ev.values()))["released_on"] = day
            self.assertFalse(self.check((row, ev))["stable"])
        for k, v in (("build_key",["wrong"]*4),("fields",[]),("sha256","x"),("locator","")):
            row, ev = sample()
            next(iter(ev.values()))[k] = v
            self.assertFalse(self.check((row, ev))["stable"])

    def test_schema_keys(self):
        schema = BUILDER.parents[1]/"shared/schema/phone-props-catalog-v1.schema.json"
        fields = json.loads(schema.read_bytes())["$defs"]["props"]
        self.assertEqual(set(fields["required"]), set(REQUIRED))
        self.assertEqual(set(fields["properties"]), set(REQUIRED) | set(OPTIONAL))
        self.assertEqual(fields["properties"]["sdk"]["type"], "integer")
        self.assertFalse(fields["additionalProperties"])

    def test_partial_does_not_hide_a_sourced_disagreement(self):
        other, refs = sample()
        other["props"]["model"] = "Another model"
        other["release_evidence_ids"] = []
        result = self.check(sample(),(other,refs))
        self.assertEqual((len(result["stable"]),len(result["conflicts"])),(0,1))

    def test_wrong_retail_label(self):
        self.inv["phones"] = [dict(phone_id="pid", market_name="Demo", aliases=[])]
        self.inv["variants"][0].update(phone_id="pid",model="Test")
        row, ev = sample()
        row["props"]["model"] = "Other"
        self.assertFalse(self.check((row,ev))["stable"])
