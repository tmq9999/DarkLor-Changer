"""Whole-source and vendor regressions. A release can be incomplete and still count every row."""
from collections import Counter
import json
import os
from pathlib import Path
import sys
import unittest

BUILDER=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(BUILDER))
from phone_catalog.offline import load_snapshot

RULES=BUILDER.parents[1]/"shared/phone-catalog"


class VendorTests(unittest.TestCase):
    def test_vendor_regressions(self):
        data = json.loads((RULES/"sources.r3.lock.json").read_bytes())
        self.assertEqual(set(data["vendors"]),{"samsung","google_pixel","poco","xiaomi"})
        for group in data["vendors"]:
            self.assertTrue(all((RULES/"vendors"/group/(name+".json")).is_file()
                                for name in ("phones","variants","evidence","decisions","observations")))

    @unittest.skipUnless(os.getenv("PHONE_CATALOG_ROOT"),"set PHONE_CATALOG_ROOT")
    def test_snapshot_accounting(self):
        root = Path(os.environ["PHONE_CATALOG_ROOT"])
        rev = root.name.rsplit("-",1)[-1]
        name = f"sources.{rev}.lock.json" if rev in {"r3","r4"} else "sources.lock.json"
        inv, _, _, _ = load_snapshot(RULES/name,root)
        self.assertEqual(len(inv["years"]),68)
        self.assertEqual(len({(r["branch"],r["year"]) for r in inv["years"]}),68)
        self.assertEqual(Counter(r["branch"] for r in inv["years"]),
                         {"samsung":18,"pixel":11,"xiaomi_mi":16,"redmi":14,"poco":9})
        self.assertEqual(sum(int(y["us_pixel_reference_count"] or 0) for y in inv["years"]),38)
        rows=inv["decisions"]
        self.assertEqual(sum(r["occurrences"] for r in rows),sum(inv["counts"].values()))
        self.assertEqual(len({d["row_id"] for d in rows}),len(rows))
        self.assertEqual(sum(d["raw_brand"]=="Samsung" and not d["raw_name"] for d in rows),47)
        self.assertTrue(all(d["reason"] and d["evidence_ids"] for d in rows))
        self.assertTrue(all(r["group"]=="poco" for r in rows if r["raw_name"] in ("POCO F5","POCO M5s","POCO F1")))
        pixel={p["phone_id"] for p in inv["phones"] if p["group"]=="google_pixel"}
        self.assertEqual(len(pixel),38)
        if name=="sources.lock.json":
            matched={d["phone_id"] for d in rows if d["source_id"]=="legacy"}
            self.assertEqual(len(pixel-matched),9)
        else:
            self.assertEqual(sum(inv["counts"].values()),6490)
            self.assertGreater(sum(p["scope"]=="include" for p in inv["phones"]),48)
