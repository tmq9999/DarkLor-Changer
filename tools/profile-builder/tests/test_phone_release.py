"""Exercise release comparisons and rollback in isolated folders only."""
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import hashlib

from test_phone_coverage import sample as coverage_sample
from test_phone_props import sample as version_sample
from phone_catalog.props import validate_builds
from phone_catalog.bundle import write_bundle, _report

from test_phone_bundle import make
from phone_catalog.bundle import compare_releases, promote_bundle, restore_pointer, verify_bundle



def publishable(folder, name):
    """A complete, entirely synthetic period for testing the release transaction."""
    inv, _ = coverage_sample()
    inv.update(snapshot=name, counts={"include":10, "review":0, "exclude":0},source_ids=["demo"])
    for row in inv["families"] + inv["generations"] + inv["phones"]:
        row["review_evidence_ids"] = ["fixture"]
    for phone in inv["phones"]:
        phone.update(evidence_ids=["fixture"],aliases=["Demo"],related_phone_ids=[])
    for row in inv["variants"]:
        row.update(model="Test")
    cases = [version_sample(vid=v["variant_id"]) for v in inv["variants"]]
    ev = {k:v for _,refs in cases for k,v in refs.items()}
    builds = validate_builds(inv,[row for row,_ in cases],ev,{"12":[31,32]})
    report = _report(inv,builds)
    assert report["complete"], report["blockers"]
    catalog = dict(schema_version=1,snapshot=name,inventory=inv,stable=builds["stable"],
                   beta=[],evidence=ev)
    manifest = write_bundle(folder,catalog,report,dict(snapshot=name,cutoff_date=inv["cutoff_date"]))
    stamp = dict(manifest_sha256=hashlib.sha256(manifest.read_bytes()).hexdigest(),passed=True)
    folder.with_name(folder.name+".dotnet.json").write_text(json.dumps(stamp),encoding="utf-8")


class ReleaseTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.a, self.b = self.root/"a", self.root/"b"
        self.pointer = self.root/"current.json"
        make(self.a)
        make(self.b)

    def test_no_silent_loss(self):
        self.assertEqual(compare_releases(self.a,self.b)["unexplained"], [])
        def snapshot(path):
            if path == self.a:
                return {"v": {"status":"verified"}, "gone": {"status":"verified"}}
            return {"v": {"status":"missing"}, "new": {"status":"missing"}}
        with patch("phone_catalog.bundle._entities", side_effect=snapshot):
            result = compare_releases(self.a,self.b)
        self.assertEqual(result["added"], ["new"])
        self.assertEqual(result["removed"], ["gone"])
        self.assertEqual(result["lost_verified"], ["gone","v"])
        self.assertEqual(result["unexplained"], ["gone","v"])

    def test_incomplete_release_cannot_promote(self):
        with self.assertRaises(ValueError):
            promote_bundle(self.a,self.pointer,None,None)
        self.assertFalse(self.pointer.exists())

    def test_same_inputs_same_hash(self):
        self.assertEqual((self.a/"manifest.json").read_bytes(),(self.b/"manifest.json").read_bytes())

    def test_restore_previous_pointer(self):
        # Isolate the pointer transaction. The real incomplete-package gate is tested above.
        import hashlib
        expected = hashlib.sha256((self.a/"manifest.json").read_bytes()).hexdigest()
        with patch("phone_catalog.bundle._approval",return_value=expected), patch(
                "phone_catalog.bundle._published",return_value=True):
            promote_bundle(self.a,self.pointer,None,None)
            first = self.pointer.read_bytes()
            with self.assertRaises((ValueError,FileExistsError)):
                promote_bundle(self.b,self.pointer,self.a,None)
            self.assertEqual(first,self.pointer.read_bytes())
            restore_pointer(self.pointer)
            self.assertFalse(self.pointer.exists())
        self.assertEqual(verify_bundle(self.a), [])

    def test_invalid_prior_hash_cannot_restore(self):
        self.pointer.write_bytes(b"unchanged")
        before = self.pointer.read_bytes()
        self.pointer.with_suffix(".previous.json").write_text(
            json.dumps({"snapshot":"missing","manifest_sha256":"x"*64}),encoding="utf-8")
        with self.assertRaises((ValueError,OSError)):
            restore_pointer(self.pointer)
        self.assertEqual(before,self.pointer.read_bytes())

    def test_builds_are_part_of_the_delta(self):
        from phone_catalog.bundle import _entities
        self.assertEqual(sum(k.startswith("builds/") for k in _entities(self.a)), 3)

    def test_changed_snapshot_is_not_published(self):
        with patch("phone_catalog.bundle._approval",return_value="0"*64), patch(
                "phone_catalog.bundle._published",return_value=True):
            with self.assertRaises(ValueError):
                promote_bundle(self.a,self.pointer,None,None)
        self.assertFalse(self.pointer.exists())

    def test_two_period_restore_validates_bytes(self):
        old, new = self.root/"old", self.root/"new"
        publishable(old,"sample-old")
        publishable(new,"sample-new")
        promote_bundle(old,self.pointer,None,None)
        original = self.pointer.read_bytes()
        promote_bundle(new,self.pointer,old,None)
        current = self.pointer.read_bytes()
        self.assertNotEqual(original,current)
        restore_pointer(self.pointer)
        self.assertEqual(original,self.pointer.read_bytes())
        previous = self.root/"releases/sample-old/catalog.json"
        previous.write_bytes(b"invalid")
        with self.assertRaises(ValueError):
            restore_pointer(self.pointer)
        self.assertEqual(original,self.pointer.read_bytes())
