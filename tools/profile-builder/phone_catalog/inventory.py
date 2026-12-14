"""Resolve approved phone names and documented markets without guessing a SKU."""
from __future__ import annotations

import csv
from datetime import date
import hashlib
import json
from pathlib import Path
import re

from .sources import _normalized

GROUPS = {"samsung": {"samsung"}, "google_pixel": {"pixel"},
          "xiaomi": {"xiaomi_mi", "redmi"}, "poco": {"poco"}}
RAW_GROUPS = {"samsung": "samsung", "google": "google_pixel", "mi": "xiaomi",
              "xiaomi": "xiaomi", "redmi": "xiaomi", "poco": "poco"}

# Scope these patterns to the source brand. In particular, "TV" can also be
# a suffix on an actual phone such as Galaxy S2 Duos TV.
NON_PHONE = {
    "samsung": re.compile(
        r"^(?:galaxy (?:tab|tap pro |note (?:10\.1|8\.0|pro\b)|watch|camera|nx\b|player|view|xr\b)"
        r"|gear live\b|chromebook|samsung (?:interactive display|waf\b)|waf(?:-s|x-ps?)$"
        r"|nexus 10$|gizmo tablet$|smartthings home tablet$|homesync$|proxpress m4580$"
        r"|intelligent eyewear$)"),
    "google_pixel": re.compile(
        r"(?:\b(?:chromebook|chromebase|chromebox|chromecast|emulator|emualtor|tablet|pixelbook)\b"
        r"|^pixel (?:watch\b|slate$|c$)|^google (?:tv streamer|play games on pc)$)"),
    "xiaomi": re.compile(
        r"^(?:(?:xiaomi |redmi (?:k )?|poco |mi ?)(?:pad|tv|box|watch|(?:smart |laser )?projector)"
        r"|mi laser projector|formovie laser tv|smart tv$|小米手表$)"),
    "poco": re.compile(r"^poco pad\b"),
}


def _date(value: str) -> date:
    if not isinstance(value, str) or not re.fullmatch(r"\d{4}-\d{2}-\d{2}", value):
        raise ValueError("expected ISO calendar date")
    return date.fromisoformat(value)


def sale_action(first: str | None, last: str | None, cutoff: str, preorder_only: bool) -> str:
    end = _date(cutoff)
    earliest = _date(first) if first is not None else None
    latest = _date(last) if last is not None else None
    if earliest is None or latest is None:
        return "review"
    if latest < earliest:
        raise ValueError("inverted sale window")
    if preorder_only:
        return "review"
    if earliest > end:
        return "exclude"
    return "include" if latest <= end else "review"


def _required(record: dict, *keys: str) -> None:
    if not isinstance(record, dict) or any(
        not isinstance(record.get(k), str) or not record[k].strip() for k in keys
    ):
        raise ValueError(f"missing required fields: {', '.join(keys)}")


def _evidence(item: dict, sources: dict) -> list[str]:
    ids = item.get("evidence_ids")
    if not isinstance(ids, list) or not ids or any(
        not isinstance(k, str) or not sources.get(k) for k in ids
    ):
        raise ValueError("missing or unknown evidence id")
    return sorted(set(ids))


def _market_grid(markets: list[dict]) -> list[dict]:
    regions, countries, grid = set(), set(), []
    for entry in markets:
        _required(entry, "region")
        region = entry["region"]
        codes = entry.get("countries")
        if region in regions or not isinstance(codes, list):
            raise ValueError("invalid market region")
        regions.add(region)
        for code in codes:
            if not isinstance(code, str) or not re.fullmatch("[A-Z]{2}", code) or code in countries:
                raise ValueError("invalid or duplicate market code")
            countries.add(code)
        for group in sorted(GROUPS):
            for code in sorted(codes) or [None]:
                grid.append({"group": group, "region": region, "market": code, "status": "pending"})
    return grid


def _windows(items: list, known: set, evidence: dict, cutoff: str) -> list[dict]:
    seen, result = set(), []
    for item in items:
        _required(item, "market")
        market = item["market"]
        if market not in known or market in seen:
            raise ValueError("unlisted or duplicate market in sale windows")
        seen.add(market)
        first, last = item.get("first"), item.get("last")
        preorder = item.get("preorder_only", False)
        if not isinstance(preorder, bool):
            raise ValueError("invalid preorder_only")
        precision = item.get("precision", "day" if first and first == last else "range")
        if precision not in ("day", "month", "year", "range") or (
            precision == "day" and (not first or first != last)
        ):
            raise ValueError("invalid sale window precision")
        result.append({"market": market, "first": first, "last": last,
                       "preorder_only": preorder, "evidence_ids": _evidence(item, evidence),
                       "precision": precision,
                       "action": sale_action(first, last, cutoff, preorder)})
    return sorted(result, key=lambda w: w["market"])


def _scope(actions: list[str]) -> str:
    if "include" in actions:
        return "include"
    return "exclude" if actions and all(a == "exclude" for a in actions) else "review"


def _index(aliases: dict, market_grid: list[dict]):
    evidence = aliases.get("evidence", {})
    for source in evidence.values():
        _required(source, "url", "sha256", "captured_on")
        _date(source["captured_on"])
        if not re.fullmatch("[0-9a-f]{64}", source["sha256"]):
            raise ValueError("invalid evidence sha256")
    cutoff = aliases["cutoff_date"]
    _date(cutoff)
    known = {item["market"] for item in market_grid if item["market"]}
    families, generations, phones, variants, by_name = {}, {}, {}, {}, {}
    for pid, spec in sorted(aliases.get("phones", {}).items()):
        _required(spec, "group", "branch", "family_id", "generation_id", "market_name")
        group, branch = spec["group"], spec["branch"]
        fid, gid = spec["family_id"], spec["generation_id"]
        if not pid or branch not in GROUPS.get(group, set()):
            raise ValueError("invalid phone group or branch")
        family = {"family_id": fid, "group": group, "branch": branch}
        generation = {"generation_id": gid, "family_id": fid}
        if families.setdefault(fid, family) != family or generations.setdefault(gid, generation) != generation:
            raise ValueError("ambiguous family or generation id")
        if not isinstance(spec.get("brands"), list) or not spec["brands"]:
            raise ValueError("phone has no approved brands")
        if not isinstance(spec.get("aliases", []), list):
            raise ValueError("aliases must be an array")
        names = [spec["market_name"], *spec.get("aliases", [])]
        for brand in spec["brands"]:
            for name in names:
                if not isinstance(brand, str) or not isinstance(name, str):
                    raise ValueError("invalid phone alias")
                key = (_normalized(brand), _normalized(name))
                if not all(key) or by_name.setdefault(key, pid) != pid:
                    raise ValueError("ambiguous or blank phone alias")
        phone = {k: spec[k] for k in ("group", "branch", "family_id", "generation_id", "market_name")}
        phone.update(phone_id=pid, aliases=sorted(names[1:]), evidence_ids=_evidence(spec, evidence),
                     variant_ids=[], related_phone_ids=sorted(spec.get("related_phone_ids", [])),
                     sale_windows=_windows(spec.get("sale_windows", []), known, evidence, cutoff))
        phones[pid] = phone
        for variant in spec.get("variants", []):
            _required(variant, "variant_id", "model")
            vid = variant["variant_id"]
            if vid in variants:
                raise ValueError("duplicate variant id")
            windows = _windows(variant.get("sale_windows", []), known, evidence, cutoff)
            variants[vid] = {
                "variant_id": vid, "phone_id": pid, "model": variant["model"],
                "hardware_revision": variant.get("hardware_revision"),
                "region_branch": variant.get("region_branch"),
                "carrier_branch": variant.get("carrier_branch"),
                "markets": [w["market"] for w in windows if w["action"] == "include"],
                "sale_windows": windows,
                "scope": _scope([w["action"] for w in windows]),
            }
            phone["variant_ids"].append(vid)
        phone["variant_ids"].sort()
        phone["scope"] = _scope([w["action"] for w in phone["sale_windows"]] +
                                [variants[v]["scope"] for v in phone["variant_ids"]])
    for pid, phone in phones.items():
        if any(other not in phones or other == pid for other in phone["related_phone_ids"]):
            raise ValueError("invalid related phone")
    return families, generations, phones, variants, by_name


def _decision(row, override, phones, variants, by_name, evidence):
    raw = row["raw"]
    brand = raw.get("brand", raw.get("Retail Branding", ""))
    name = raw.get("market_name", raw.get("Marketing Name", ""))
    model = raw.get("model", raw.get("Model", ""))
    device = raw.get("device", raw.get("Device", ""))
    b, n = _normalized(brand), _normalized(name)
    group = RAW_GROUPS.get(b)
    decision = {"row_id": row["row_id"], "source_id": row["source_id"],
                "occurrences": row["occurrences"], "raw_brand": brand, "raw_name": name,
                "model": model, "device": device, "group": group, "phone_id": None,
                "variant_ids": [], "action": "review", "reason": "unconfirmed_name",
                "evidence_ids": [row["source_id"]]}
    if override is not None:
        _required(override, "action", "reason")
        pid, ids = override.get("phone_id"), override.get("variant_ids", [])
        action = override["action"]
        if action not in {"include", "exclude", "review"} or (pid is not None and pid not in phones):
            raise ValueError("invalid action or phone id")
        if not isinstance(ids, list) or len(ids) != len(set(ids)) or any(
            v not in variants or variants[v]["phone_id"] != pid for v in ids
        ):
            raise ValueError("invalid variant link")
        if action == "include" and (not ids or any(not variants[v]["markets"] for v in ids)):
            raise ValueError("inclusion requires an in-period variant")
        refs = {row["source_id"], *_evidence(override, evidence)}
        if pid:
            refs.update(phones[pid]["evidence_ids"])
        for vid in ids:
            for win in variants[vid]["sale_windows"]:
                if win["action"] == "include":
                    refs.update(win["evidence_ids"])
        decision.update(action=action, reason=override["reason"], phone_id=pid, variant_ids=sorted(ids),
                        group=phones[pid]["group"] if pid else group, evidence_ids=sorted(refs))
        return decision
    pid = by_name.get((b, n))
    if not n:
        decision["reason"] = "missing_name"
    elif not group:
        decision["reason"] = "outside_brand"
    elif pid:
        phone = phones[pid]
        decision.update(group=phone["group"], phone_id=pid,
                        evidence_ids=sorted({row["source_id"], *phone["evidence_ids"]}))
        matches = [variants[v] for v in phone["variant_ids"] if variants[v]["model"] == model]
        windows = [w for v in matches for w in v["sale_windows"]] if matches else phone["sale_windows"]
        decision["evidence_ids"] = sorted(set(decision["evidence_ids"]).union(
            *(w["evidence_ids"] for w in windows)))
        if not model.strip() or not device.strip():
            decision["reason"] = "missing_model_or_device"
        elif windows and all(w["action"] == "exclude" for w in windows):
            decision.update(action="exclude", reason="after_cutoff")
        elif matches:
            # Even a single known market does not prove the origin of an unscoped row.
            decision["reason"] = "ambiguous_variant" if len(matches) > 1 else "unresolved_market"
        elif not matches and _normalized(model) in {
            _normalized(x) for x in [phone["market_name"], *phone["aliases"]]
        } and any(w["action"] == "include" for w in phone["sale_windows"]):
            # The retail model is established. Its public label does not identify a regional SKU.
            decision.update(action="include", reason="confirmed_phone_only")
        else:
            decision["reason"] = "unresolved_variant"
    elif NON_PHONE[group].search(n):
        decision.update(action="exclude", reason="non_phone")
    return decision


def resolve_inventory(rows: list[dict], aliases: dict, markets: list[dict], decisions: list[dict]) -> dict:
    grid = _market_grid(markets)
    families, generations, phones, variants, by_name = _index(aliases, grid)
    overrides = {}
    for item in decisions:
        _required(item, "row_id")
        if item["row_id"] in overrides:
            raise ValueError("duplicate decision")
        overrides[item["row_id"]] = item
    seen, result = set(), []
    counts = dict.fromkeys(("include", "exclude", "review"), 0)
    for row in sorted(rows, key=lambda r: r["row_id"]):
        rid = row["row_id"]
        if rid in seen or type(row["occurrences"]) is not int or row["occurrences"] <= 0:
            raise ValueError("invalid row id or occurrence count")
        seen.add(rid)
        item = _decision(row, overrides.pop(rid, None), phones, variants, by_name,
                         aliases.get("evidence", {}))
        counts[item["action"]] += item["occurrences"]
        result.append(item)
    if overrides or sum(counts.values()) != sum(r["occurrences"] for r in rows):
        raise ValueError("unmatched decisions or incorrect occurrence total")
    return {"cutoff_date": aliases["cutoff_date"], "counts": counts,
            "families": list(families.values()), "generations": list(generations.values()),
            "phones": list(phones.values()), "variants": list(variants.values()),
            "decisions": result, "markets": grid, "evidence": aliases.get("evidence", {})}


def load_rules(lock: Path, root: Path, cutoff: str) -> tuple[dict, list, list]:
    config = json.loads(lock.read_text(encoding="utf-8-sig")).get("classification")
    if config is None:
        return {"cutoff_date": cutoff}, [], []
    values = []
    for name in ("aliases.json", "markets.json"):
        raw = (lock.parent / name).read_bytes()
        if hashlib.sha256(raw).hexdigest() != config.get(name):
            raise ValueError(f"{name}: sha256 mismatch")
        values.append(json.loads(raw))
    aliases, markets = values
    if aliases.get("cutoff_date") != cutoff:
        raise ValueError("inconsistent classification cutoff")
    for key, info in aliases["evidence"].items():
        _required(info, "path", "sha256")
        if not re.fullmatch(r"(?:evidence/[a-z0-9_]+\.html|supported_devices\.csv)", info["path"]):
            raise ValueError("invalid evidence path")
        path = (root / info["path"]).resolve()
        if not path.is_relative_to(root.resolve()):
            raise ValueError("evidence path escapes root")
        if hashlib.sha256(path.read_bytes()).hexdigest() != info["sha256"]:
            raise ValueError(f"{key}: evidence sha256 mismatch")
    return aliases, markets, aliases.get("decisions", [])


def write_review(path: Path, decisions: list[dict]) -> None:
    fields = ["row_id", "source_id", "occurrences", "raw_brand", "raw_name", "model",
              "device", "group", "phone_id", "reason"]
    with path.open("w", encoding="utf-8-sig", newline="") as stream:
        writer = csv.writer(stream, lineterminator="\r\n")
        writer.writerow(fields)
        for item in decisions:
            if item["action"] == "review":
                values = [str(item[k]) if item[k] is not None else "" for k in fields]
                writer.writerow(["'" + s if s.lstrip().startswith(("=", "+", "-", "@")) else s
                                 for s in values])
