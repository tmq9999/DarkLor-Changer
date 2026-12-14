"""Audit explicitly attributed, public software-version observations offline."""
from __future__ import annotations

from collections import defaultdict
from datetime import date
import json
import re


REQUIRED = ("brand", "manufacturer", "model", "market_name", "device", "product",
            "release", "sdk", "build_id", "incremental")
OPTIONAL = ("security_patch", "first_api_level", "soc_model", "cpu_abis", "ram_mb", "gpu_renderer")
FIELDS = set(REQUIRED + OPTIONAL)
ROW_KEYS = {"variant_id", "channel", "props", "field_sources", "released_on",
            "release_evidence_ids", "build_key"}
SOURCE_KEYS = {"kind", "url", "sha256", "captured_on", "locator", "build_key",
               "fields", "released_on", "path"}


def _text(s):
    return isinstance(s, str) and bool(s.strip())


def _day(s):
    if not _text(s) or not re.fullmatch(r"[0-9]{4}-[0-9]{2}-[0-9]{2}", s):
        return False
    try:
        date.fromisoformat(s)
        return True
    except ValueError:
        return False


def check_evidence(evidence):
    for ref, source in evidence.items():
        if (not _text(ref) or not isinstance(source, dict) or source.keys() - SOURCE_KEYS
                or not _text(source.get("locator")) or not _day(source.get("captured_on"))
                or not _text(source.get("url")) or not source["url"].startswith("https://")
                or not re.fullmatch("[0-9a-f]{64}", str(source.get("sha256")))
                or source.get("kind") not in ("oem", "carrier", "archive", "test_capture")
                or not isinstance(source.get("build_key"), list) or len(source["build_key"]) != 4
                or not all(map(_text, source["build_key"]))
                or not isinstance(source.get("fields"), list)
                or not all(isinstance(k, str) and k in FIELDS for k in source["fields"])):
            raise ValueError("invalid build evidence")


def _valid_value(field, value):
    if field in ("sdk", "ram_mb", "first_api_level"):
        return type(value) is int and value > 0
    if field == "cpu_abis":
        return isinstance(value, list) and bool(value) and all(map(_text, value))
    return _text(value)


def _references(refs, evidence, key, field=None, day=None):
    if not isinstance(refs, list) or not refs:
        return False
    for ref in refs:
        if not _text(ref) or ref not in evidence:
            return False
        src = evidence[ref]
        try:
            check_evidence({ref: src})
        except ValueError:
            return False
        if src["build_key"] != list(key):
            return False
        if field:
            if field not in src["fields"]:
                return False
        elif (src["kind"] not in ("oem", "carrier", "archive")
              or src.get("released_on") != day or not _day(day) or src["captured_on"] < day):
            return False
    return True


def _issue(vid, reasons, missing=()):
    return {"variant_id": vid, "reasons": sorted(reasons), "missing_fields": sorted(missing)}


def validate_builds(inventory: dict, observations: list[dict], evidence: dict, api_levels: dict) -> dict:
    """Only combine independently sourced values within the same four-part key."""
    cutoff = inventory["cutoff_date"]
    valid = {v["variant_id"] for v in inventory["variants"] if v.get("scope") == "include"}
    result = {name: [] for name in ("stable", "beta", "partial", "conflicts")}
    groups = defaultdict(list)
    phones = {p["phone_id"]:p for p in inventory.get("phones", [])}
    by_variant = {v["variant_id"]:v for v in inventory["variants"]}
    documented = defaultdict(dict)
    disputes = defaultdict(set)
    for item in observations:
        if not isinstance(item, dict):
            raise ValueError("invalid observation")
        vid, channel = item.get("variant_id"), item.get("channel")
        props, sources = item.get("props"), item.get("field_sources")
        if not isinstance(props, dict) or not isinstance(sources, dict):
            raise ValueError("invalid observation fields")
        issues = set()
        if item.keys() - ROW_KEYS or (props.keys() | sources.keys()) - FIELDS:
            issues.add("unknown_field")
        if not _text(vid) or vid not in valid:
            issues.add("unknown_variant")
            vid = None
        if channel not in ("stable", "beta"):
            issues.add("unknown_channel")
        key = (vid, channel, props.get("build_id"), props.get("incremental"))
        if not all(map(_text, key)) or ("build_key" in item and item["build_key"] != list(key)):
            issues.add("invalid_key")
        day = item.get("released_on")
        if not _day(day):
            issues.add("invalid_date")
        elif day > cutoff:
            issues.add("after_cutoff")
        if not _references(item.get("release_evidence_ids"), evidence, key, day=day):
            issues.add("release_unverified")
        for field in FIELDS & props.keys():
            value = props[field]
            if field in OPTIONAL and value is None:
                continue
            if not _valid_value(field, value):
                issues.add("invalid_type")
            if not _references(sources.get(field), evidence, key, field=field):
                issues.add("field_unverified")
        patch = props.get("security_patch")
        if patch is not None and not _day(patch):
            issues.add("invalid_date")
        sdk, first, release = (props.get(k) for k in ("sdk", "first_api_level", "release"))
        if sdk is not None and release is not None and (
                not _text(release) or sdk not in api_levels.get(release, ())):
            issues.add("api_mismatch")
        if type(first) is int and type(sdk) is int and first > sdk:
            issues.add("first_api_level")
        # Even a partial observation may dispute a field on an otherwise proven build.
        if all(map(_text, key)) and "invalid_key" not in issues:
            for field in FIELDS & props.keys():
                value = props[field]
                if (value is not None and _valid_value(field,value)
                        and _references(sources.get(field),evidence,key,field=field)
                        and documented[key].setdefault(field,value) != value):
                    disputes[key].add(field)
        if issues:
            result["partial"].append(_issue(vid, issues, set(REQUIRED)-props.keys()))
        else:
            groups[key].append(item)

    for key in sorted(groups.keys() | disputes.keys()):
        rows = groups[key]
        vid, channel, _, _ = key
        values, refs, releases = {}, defaultdict(set), set()
        conflicts = disputes[key]
        dates = {r["released_on"] for r in rows}
        if len(dates) > 1:
            conflicts.add("released_on")
        for item in rows:
            releases.update(item["release_evidence_ids"])
            for name, value in item["props"].items():
                if value is None:
                    continue
                if values.setdefault(name, value) != value:
                    conflicts.add(name)
                refs[name].update(item["field_sources"][name])
        missing = set(REQUIRED)-values.keys()
        if conflicts:
            result["conflicts"].append(dict(_issue(vid, ["conflicting_values"]),
                                            build_key=list(key), fields=sorted(conflicts)))
            continue
        if missing:
            result["partial"].append(_issue(vid, ["missing_fields"], missing))
            continue
        variant = by_variant[vid]
        phone = phones.get(variant.get("phone_id"))
        if phone:
            names = {s.casefold() for s in [phone["market_name"], *phone.get("aliases",[])]}
            permitted = names | {variant["model"].casefold()}
            if (values["market_name"].casefold() not in names or
                    values["model"].casefold() not in permitted):
                result["partial"].append(_issue(vid, ["retail_label_mismatch"]))
                continue
        if values["sdk"] not in api_levels.get(values["release"], []):
            result["partial"].append(_issue(vid, ["api_mismatch"]))
            continue
        if (values.get("first_api_level") or 0) > values["sdk"]:
            result["partial"].append(_issue(vid, ["first_api_level"]))
            continue
        result[channel].append(dict(variant_id=vid, channel=channel, build_key=list(key),
                                    props={k: values.get(k) for k in REQUIRED + OPTIONAL},
                                    field_sources={k: sorted(v) for k, v in refs.items()},
                                    released_on=next(iter(dates)), release_evidence_ids=sorted(releases)))
    result["partial"].sort(key=lambda x: json.dumps(x, sort_keys=True))
    return result
