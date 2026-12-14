"""Read the public device list and allowlisted local catalog metadata offline."""
from __future__ import annotations

from collections import Counter
import csv
from datetime import date
import hashlib
import io
import json
from pathlib import Path, PureWindowsPath
import re
import unicodedata

PLAY_FIELDS = ("Retail Branding", "Marketing Name", "Device", "Model")
CATALOG_FIELDS = ("brand", "manufacturer", "market_name", "device", "model")
BRANDS = {"samsung", "google", "xiaomi", "mi", "redmi", "poco"}
ALIAS = re.compile(r"^(?:samsung|galaxy|(?:google )?pixel|xiaomi|redmi|hongmi|mi|poco|pocophone)\b")


def _normalized(value: str) -> str:
    return " ".join(unicodedata.normalize("NFKC", value).casefold().split())


def _bucket(brand: str, name: str) -> str:
    if _normalized(brand) in BRANDS:
        return "primary"
    if ALIAS.match(_normalized(name)):
        return "name_review"
    return "other"


def _read_file(root: Path, entry: dict) -> bytes:
    name = entry["path"]
    # Reject Windows drive-relative names even when replaying on Linux.
    if not name or PureWindowsPath(name).anchor or ".." in PureWindowsPath(name).parts:
        raise ValueError(f"{entry['id']}: invalid source path")
    path = (root / name).resolve()
    if not path.is_relative_to(root):
        raise ValueError(f"{entry['id']}: source path escapes root")
    blob = path.read_bytes()
    if hashlib.sha256(blob).hexdigest() != entry["sha256"]:
        raise ValueError(f"{entry['id']}: sha256 mismatch")
    return blob


def _play_rows(blob: bytes):
    if not blob.startswith((b"\xff\xfe", b"\xfe\xff")):
        raise ValueError("play_csv: expected UTF-16 with BOM")
    reader = csv.DictReader(io.StringIO(blob.decode("utf-16"), newline=""), strict=True)
    if tuple(reader.fieldnames or ()) != PLAY_FIELDS:
        raise ValueError("play_csv: unexpected columns")
    for record in reader:
        if None in record or None in record.values():
            raise ValueError(f"play_csv: wrong number of columns at line {reader.line_num}")
        yield record


def _catalog_rows(blob: bytes):
    records = json.loads(blob.decode("utf-8-sig"))
    if not isinstance(records, list):
        raise ValueError("catalog_json: expected a list")
    for index, record in enumerate(records):
        if not isinstance(record, dict) or not all(isinstance(record.get(k), str) for k in CATALOG_FIELDS):
            raise ValueError(f"catalog_json: invalid metadata at row {index + 1}")
        yield {key: record[key] for key in CATALOG_FIELDS}


def _check_date(value: object, label: str) -> None:
    if not isinstance(value, str) or not re.fullmatch(r"\d{4}-\d{2}-\d{2}", value):
        raise ValueError(f"invalid {label}")
    date.fromisoformat(value)


def _read_inventory(lock: Path, root: Path) -> tuple[dict, list[dict]]:
    manifest = json.loads(lock.read_text(encoding="utf-8-sig"))
    if not isinstance(manifest, dict) or not isinstance(manifest.get("snapshot"), str) or not manifest["snapshot"]:
        raise ValueError("missing snapshot")
    _check_date(manifest.get("cutoff_date"), "cutoff_date")
    sources = manifest.get("sources")
    if not isinstance(sources, list) or not sources:
        raise ValueError("expected non-empty sources list")
    root = root.resolve(strict=True)
    seen = set()
    rows = []
    for entry in sources:
        keys = ("id", "path", "kind", "url", "captured_on", "sha256")
        if not isinstance(entry, dict) or not all(
            isinstance(entry.get(k), str) and entry[k].strip() for k in keys
        ):
            raise ValueError("source is missing required metadata")
        source_id = entry["id"]
        if source_id in seen:
            raise ValueError(f"duplicate source id: {source_id}")
        seen.add(source_id)
        _check_date(entry["captured_on"], "captured_on")
        kind = entry["kind"]
        if kind not in {"play_csv", "catalog_json"}:
            raise ValueError(f"{source_id}: unsupported source kind")
        blob = _read_file(root, entry)
        raw_rows = _play_rows(blob) if kind == "play_csv" else _catalog_rows(blob)
        unique = {}
        for raw in raw_rows:
            canonical = json.dumps([source_id, raw], ensure_ascii=False, sort_keys=True,
                                   separators=(",", ":")).encode("utf-8")
            row_id = hashlib.sha256(canonical).hexdigest()
            if row_id in unique:
                unique[row_id]["occurrences"] += 1
                continue
            if kind == "play_csv":
                brand, name = raw["Retail Branding"], raw["Marketing Name"]
            else:
                brand, name = raw["brand"], raw["market_name"]
            unique[row_id] = {"source_id": source_id, "row_id": row_id, "raw": raw,
                              "occurrences": 1, "bucket": _bucket(brand, name)}
        if not unique:
            raise ValueError(f"{source_id}: empty source")
        rows.extend(unique.values())
    return manifest, rows


def read_sources(lock: Path, root: Path) -> list[dict]:
    return _read_inventory(lock, root)[1]


def source_counts(rows: list[dict]) -> dict:
    result = {}
    for row in rows:
        key = row["source_id"]
        if key not in result:
            result[key] = {"rows": 0, "distinct_metadata": 0, "primary": 0, "name_review": 0,
                           "other": 0, "blank_samsung_names": 0, "primary_by_brand": Counter()}
        counts = result[key]
        n = row["occurrences"]
        counts["rows"] += n
        counts["distinct_metadata"] += 1
        counts[row["bucket"]] += n
        if row["bucket"] == "primary":
            raw = row["raw"]
            brand = raw.get("Retail Branding", raw.get("brand"))
            name = raw.get("Marketing Name", raw.get("market_name"))
            counts["primary_by_brand"][brand] += n
            if _normalized(brand) == "samsung" and not name.strip():
                counts["blank_samsung_names"] += n
    return result


def inventory(lock: Path, root: Path) -> tuple[dict, list[dict]]:
    manifest, rows = _read_inventory(lock, root)
    counts = source_counts(rows)
    for entry in manifest["sources"]:
        expected = entry.get("expected", {})
        if not isinstance(expected, dict):
            raise ValueError(f"{entry['id']}: invalid expected counts")
        for key, value in expected.items():
            actual = counts[entry["id"]].get(key)
            if actual is None or actual != value:
                raise ValueError(f"{entry['id']}.{key}: expected {value}, got {actual}")
    candidates = [row for row in rows if row["bucket"] != "other"]
    candidates.sort(key=lambda row: row["row_id"])
    summary = {"snapshot": manifest["snapshot"], "cutoff_date": manifest["cutoff_date"],
               "sources": counts, "candidate_records": len(candidates),
               "candidate_occurrences": sum(r["occurrences"] for r in candidates)}
    return summary, candidates
