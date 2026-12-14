"""Additive public sales and software-support evidence for an offline snapshot."""
from __future__ import annotations

from collections import defaultdict
from datetime import date
import re
from urllib.parse import urlsplit

from .props import REQUIRED


def add_supplement(aliases, decisions, data, read):
    """Never replace an earlier snapshot's evidence, names or market records."""
    if set(data) - {"evidence", "phones", "windows", "variants", "decisions", "updates", "pending_links"}:
        raise ValueError("unknown regional supplement section")
    phones = aliases["phones"]
    known = aliases["evidence"]
    for key, record in data.get("evidence", {}).items():
        if key in known:
            raise ValueError("duplicate source")
        path = record["path"]
        url = urlsplit(record["url"])
        allowed = {"path", "url", "sha256", "captured_on", "locator", "notice_variants"}
        if (not re.fullmatch(r"evidence/[a-z0-9_]+\.(?:html|pdf)", path)
                or record.keys() - allowed or url.scheme != "https" or not url.hostname
                or url.username is not None or "\\" in record["url"]
                or any(c.isspace() for c in record["url"])
                or (url.query and not re.fullmatch(r"hl=[a-zA-Z-]+", url.query))):
            raise ValueError("invalid regional source")
        read(path, record["sha256"])
        known[key] = record
    for pid, phone in data.get("phones", {}).items():
        if pid in phones:
            raise ValueError("duplicate phone")
        phones[pid] = phone
    for pid, windows in data.get("windows", {}).items():
        if pid not in phones:
            raise ValueError("unrecognized market-window parent")
        sales = phones[pid].setdefault("sale_windows", [])
        for window in windows:
            old = next((w for w in sales if w["market"] == window["market"]), None)
            if old is None:
                sales.append(window)
                continue
            if any(old.get(key) != window.get(key)
                   for key in ("first", "last", "precision", "preorder_only")):
                raise ValueError("cannot change an existing sale window")
            old["evidence_ids"] = sorted(set(old["evidence_ids"]) | set(window["evidence_ids"]))
    for item in data.get("variants", []):
        pid = item.get("phone_id")
        if pid not in phones:
            raise ValueError("unrecognized model parent")
        variant = {k: v for k, v in item.items() if k != "phone_id"}
        phones[pid].setdefault("variants", []).append(variant)
    decisions.extend(data.get("decisions", []))
    return data.get("updates", []), data.get("pending_links", [])


def check_pending_links(inventory):
    """Keep cross-market evidence visible without treating it as a separate SKU."""
    links = inventory.get("pending_links", [])
    if not links:
        return
    variants = {v["variant_id"]: v for v in inventory["variants"]}
    phones = {p["phone_id"]: p for p in inventory["phones"]}
    seen = set()
    for row in links:
        if set(row) != {"variant_id", "market", "evidence_ids", "reason"}:
            raise ValueError("invalid pending link")
        vid, market, refs = row["variant_id"], row["market"], row["evidence_ids"]
        variant = variants.get(vid)
        if (not variant or (vid, market) in seen or market in variant["markets"]
                or row["reason"] != "shared_release_branch_unverified"
                or not isinstance(refs, list) or not refs or not set(refs) <= inventory["evidence"].keys()):
            raise ValueError("unresolved market link mismatch")
        sales = phones[variant["phone_id"]]["sale_windows"]
        if not any(w["market"] == market and w["action"] == "include"
                   and set(w["evidence_ids"]).intersection(refs) for w in sales):
            raise ValueError("pending link lacks a documented sale")
        seen.add((vid, market))


def notice_gaps(inventory):
    """A dated carrier notice establishes an OS release, never a complete build."""
    updates = inventory.get("updates", [])
    if not updates:
        return []
    variants = {v["variant_id"]: v for v in inventory["variants"]}
    seen, sources = set(), defaultdict(set)
    fields = {"variant_id", "market", "model", "carrier", "release", "released_on",
              "evidence_id", "kind"}
    for row in updates:
        if set(row) != fields or not all(isinstance(x, str) and x.strip() for x in row.values()):
            raise ValueError("invalid software notice")
        vid, model, market = row["variant_id"], row["model"], row["market"]
        variant = variants.get(vid)
        key = vid, market, row["release"], row["released_on"]
        source = inventory["evidence"].get(row["evidence_id"], {})
        if (not variant or variant["scope"] != "include" or variant["model"] != model
                or market not in variant["markets"] or row["carrier"] != variant["carrier_branch"]
                or key in seen or not isinstance(source.get("notice_variants"), list)
                or vid not in source["notice_variants"]
                or row["kind"] not in ("os_upgrade", "maintenance")
                or not re.fullmatch(r"[1-9][0-9]?(?:\.[0-9]+){0,2}", row["release"])):
            raise ValueError("unverified or duplicate software notice")
        day = date.fromisoformat(row["released_on"])
        window = next((w for w in variant["sale_windows"] if w["market"] == market
                       and w["action"] == "include"), None)
        if (not window or date.fromisoformat(source["captured_on"]) < day
                or day.isoformat() != row["released_on"]
                or not window["first"] <= row["released_on"] <= inventory["cutoff_date"]):
            raise ValueError("software notice outside sale period")
        seen.add(key)
        sources[vid].add(row["evidence_id"])
    missing = sorted(set(REQUIRED) - {"model", "release"})
    return [dict(variant_id=vid, reasons=["carrier_notice_only", "release_unverified"],
                 evidence_ids=sorted(sources[vid]), missing_fields=missing) for vid in sorted(sources)]
