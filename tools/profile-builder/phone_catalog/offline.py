"""Load the locked inventory, review ledgers and public evidence without network access."""
from __future__ import annotations

import csv
import hashlib
import io
import json
from pathlib import Path

from .inventory import GROUPS, load_rules, resolve_inventory
from .props import check_evidence
from .sources import inventory
from .updates import add_supplement, check_pending_links, notice_gaps


def _read(folder, name, digest):
    path = (folder/name).resolve(strict=True)
    if Path(name).is_absolute() or not path.is_relative_to(folder.resolve()):
        raise ValueError("invalid input path")
    raw = path.read_bytes()
    if hashlib.sha256(raw).hexdigest() != digest:
        raise ValueError(f"input hash mismatch: {path.name}")
    return raw


def _year_rows(blob):
    rows = list(csv.DictReader(io.StringIO(blob.decode("utf-8-sig"), newline=""), strict=True))
    for r in rows:
        r["year"] = int(r["year"])
        for k in ("evidence_ids", "expected_models"):
            r[k] = [x.strip() for x in r[k].split("|") if x.strip()]
        if r["us_pixel_reference_count"]:
            r["us_pixel_reference_count"] = int(r["us_pixel_reference_count"])
    return sorted(rows, key=lambda r: (r["branch"], r["year"]))


def _add_vendor(group, load, root, aliases, decisions, evidence, observations):
    folder = "vendors/" + group + "/"
    records = {k: load(folder+k+".json") for k in
               ("phones", "variants", "decisions", "observations", "evidence")}
    for ref, source in records["evidence"].items():
        if ref in aliases["evidence"] or ref in evidence:
            raise ValueError("duplicate vendor evidence")
        _read(root, source["path"], source["sha256"])
        target = evidence if "build_key" in source else aliases["evidence"]
        target[ref] = source
    for pid, phone in records["phones"].items():
        if phone["group"] != group or aliases["phones"].get(pid, phone)["group"] != group:
            raise ValueError("cross-group phone override")
        aliases["phones"][pid] = phone
    for variant in records["variants"]:
        pid = variant.pop("phone_id")
        if pid not in records["phones"]:
            raise ValueError("missing vendor phone")
        aliases["phones"][pid].setdefault("variants", []).append(variant)
    decisions.extend(records["decisions"])
    observations.extend(records["observations"])


def _review(inv, aliases, markets):
    """An explicit, sourced assertion closes each level independently."""
    known = set(inv["evidence"])
    for kind, key, flag, expected in (("families","family_id","generations_complete","expected_generation_ids"),
                                      ("generations","generation_id","phones_complete","expected_phone_ids"),
                                      ("phones","phone_id","variants_complete",None)):
        reviews = dict(aliases.get("reviews", {}).get(kind, {}))
        for item in inv[kind]:
            review = reviews.pop(item[key], None)
            if review:
                if not review.get("evidence_ids") or not set(review["evidence_ids"]) <= known:
                    raise ValueError("missing classification evidence")
                item[flag] = review[flag] is True
                item["review_evidence_ids"] = sorted(review["evidence_ids"])
                if expected:
                    item[expected] = sorted(review[expected])
        if reviews:
            raise ValueError("unknown reviewed entity")
    reviews = {}
    for region in markets:
        for review in region.get("reviews", []):
            key = review["group"], review["market"]
            if key in reviews or review["market"] not in region["countries"]:
                raise ValueError("invalid market review")
            reviews[key] = review
    for entry in inv["markets"]:
        review = reviews.pop((entry["group"], entry["market"]), {})
        entry.update(status=review.get("status", "pending"), reviewed_through=review.get("reviewed_through"),
                     evidence_ids=sorted(review.get("evidence_ids", [])))
    if reviews:
        raise ValueError("unknown market review")


def load_snapshot(lock: Path, root: Path, imported=None):
    config = json.loads(lock.read_bytes())
    files = config["inputs"]

    def read(name):
        return _read(lock.parent, name, files[name])

    def load(name):
        return json.loads(read(name))

    summary, candidates = imported or inventory(lock, root)
    aliases, markets, decisions = load_rules(lock, root, summary["cutoff_date"])
    evidence, observations = {}, []
    vendors = config.get("vendors", [])
    if vendors and (set(vendors) != set(GROUPS) or len(vendors) != len(GROUPS)):
        raise ValueError("incomplete vendor set")
    for group in sorted(vendors):
        _add_vendor(group, load, root, aliases, decisions, evidence, observations)
    supplement = config.get("supplement")
    updates, pending = [], []
    if supplement:
        updates, pending = add_supplement(
            aliases, decisions, load(supplement), lambda name, sha: _read(root, name, sha))
    if "observations.json" in files:
        observations.extend(load("observations.json"))
        for key, info in load("evidence.json").items():
            if key in evidence:
                raise ValueError("duplicate evidence id")
            _read(root, info["path"], info["sha256"])
            evidence[key] = info
    if aliases["evidence"].keys() & evidence.keys():
        raise ValueError("overlapping release and inventory evidence")
    check_evidence(evidence)
    inv = resolve_inventory(candidates, aliases, markets, decisions)
    inv.update(snapshot=summary["snapshot"], source_ids=sorted(summary["sources"]),
               years=_year_rows(read("year-review.csv")))
    if pending:
        inv["pending_links"] = sorted(pending, key=lambda x: (x["variant_id"], x["market"]))
        check_pending_links(inv)
    if updates:
        inv["updates"] = sorted(updates, key=lambda x: (x["variant_id"], x["released_on"],
                                                       x["market"], x["release"]))
        notice_gaps(inv)
    _review(inv, aliases, markets)
    if (sum(inv["counts"].values()) != summary["candidate_occurrences"] or
            len(inv["decisions"]) != summary["candidate_records"]):
        raise ValueError("unreconciled input")
    levels = load("android-apis.json")["levels"]
    if any(not isinstance(v,list) or not v or any(type(i) is not int or i <= 0 for i in v)
           for v in levels.values()):
        raise ValueError("invalid API mapping")
    if any(item["release"] not in levels for item in updates):
        raise ValueError("unrecognized OS version")
    return inv, observations, evidence, levels
