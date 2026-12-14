import csv
import json
from pathlib import Path
import tempfile
import unittest

from test_phone_bundle import FIXTURE, make
from phone_catalog.summary import write_summary


class SummaryTests(unittest.TestCase):
    def test_readable_index_and_audit(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)/"package"
            make(folder)
            output = Path(tmp)/"index"
            write_summary(folder,FIXTURE/"sources.lock.json",FIXTURE,output)
            with (output/"phones.csv").open("r",encoding="utf-8-sig",newline="") as f:
                self.assertEqual(len(list(csv.DictReader(f))),2)
            summary = json.loads((output/"summary.json").read_bytes())
            self.assertEqual(summary["phones"],2)
            self.assertEqual(summary["candidate_occurrences"],1)
            self.assertIn("Demo",(output/"index.html").read_text(encoding="utf8"))
            with self.assertRaises(FileExistsError):
                write_summary(folder,FIXTURE/"sources.lock.json",FIXTURE,output)
            with self.assertRaises(ValueError):
                write_summary(folder,FIXTURE/"devices.json",FIXTURE,Path(tmp)/"invalid")
