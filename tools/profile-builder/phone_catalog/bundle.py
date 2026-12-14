"""Reproducible offline QA packages. No device, application or network access."""
from __future__ import annotations

import csv
import hashlib
import io
import json
import os
from pathlib import Path
import re
import shutil
import tempfile

from .coverage import GAP_FIELDS, YEAR_FIELDS, measure
from .offline import load_snapshot
from .props import check_evidence, validate_builds
from .updates import check_pending_links, notice_gaps


DECISION_FIELDS = ("row_id", "source_id", "occurrences", "raw_brand", "raw_name", "model",
                   "device", "group", "phone_id", "variant_ids", "action", "reason", "evidence_ids")
MEMBERS = {"catalog.json", "coverage.json", "year-coverage.csv", "gaps.csv", "decisions.csv"}
TABLES = {"families": "family_id", "generations": "generation_id", "phones": "phone_id",
          "variants": "variant_id", "decisions": "row_id"}
API_FILE = Path(__file__).resolve().parents[3]/"shared/phone-catalog/android-apis.json"


def _sha(raw):
    return hashlib.sha256(raw).hexdigest()


def _json(data):
    return (json.dumps(data, sort_keys=True, ensure_ascii=False, allow_nan=False,
                       separators=(",", ":")) + "\n").encode()


def _read(path):
    return json.loads(path.read_bytes())


def _cell(value):
    if value is None:
        return ""
    if isinstance(value, list):
        value = " | ".join(sorted(map(str, value)))
    value = str(value)
    return "'" + value if value.lstrip().startswith(("=", "+", "-", "@")) else value


def _csv(fields, records):
    text = io.StringIO(newline="")
    writer = csv.writer(text, lineterminator="\n", quoting=csv.QUOTE_ALL)
    writer.writerow(fields)
    for record in records:
        writer.writerow([_cell(record.get(k)) for k in fields])
    return text.getvalue().encode()


def _counts(catalog, report):
    inv = catalog["inventory"]
    counts = {k:len(inv[k]) for k in (*TABLES, "years", "markets")}
    counts.update({k:len(catalog[k]) for k in ("stable", "beta", "evidence")})
    counts.update({k:len(report[k]) for k in ("partial", "conflicts", "gaps")})
    counts["occurrences"] = sum(inv["counts"].values())
    counts["inventory_evidence"] = len(inv["evidence"])
    for key in ("updates", "pending_links"):
        if key in inv:
            counts[key] = len(inv[key])
    return counts


def _csv_files(catalog, report):
    return {"year-coverage.csv": _csv(YEAR_FIELDS, report["years"]),
            "gaps.csv": _csv(GAP_FIELDS, report["gaps"]),
            "decisions.csv": _csv(DECISION_FIELDS, catalog["inventory"]["decisions"])}


def _report(inv, builds):
    partial = [*builds["partial"], *notice_gaps(inv)]
    report = measure(inv, {**builds, "partial":partial})
    report.update(partial=partial, conflicts=builds["conflicts"])
    return report


def _check_refs(inv):
    known = set(inv["source_ids"]) | set(inv["evidence"])
    provenance = set(inv["evidence"])
    for kind, flag in (("phones","variants_complete"),("generations","phones_complete"),
                       ("families","generations_complete")):
        for row in inv[kind]:
            if flag in row or "review_evidence_ids" in row:
                refs = row.get("review_evidence_ids")
                if type(row.get(flag)) is not bool or not isinstance(refs,list) or not refs or not set(refs) <= provenance:
                    raise ValueError("invalid closure evidence")
    allowed = {"phone_id","group","branch","generation_id","family_id","market_name","aliases",
               "scope","variant_ids","evidence_ids","related_phone_ids","sale_windows",
               "variants_complete","review_evidence_ids"}
    if any(p.keys() - allowed for p in inv["phones"]):
        raise ValueError("unknown phone field")
    phones = {p["phone_id"] for p in inv["phones"]}
    variants = {v["variant_id"]:v["phone_id"] for v in inv["variants"]}
    for item in inv["phones"] + inv["decisions"]:
        if not item["evidence_ids"] or not set(item["evidence_ids"]) <= known:
            raise ValueError("bad evidence link")
        if item["phone_id"] is not None and item["phone_id"] not in phones:
            raise ValueError("bad phone link")
        if any(v not in variants or variants[v] != item["phone_id"] for v in item["variant_ids"]):
            raise ValueError("bad variant link")
    for item in inv["phones"] + inv["variants"]:
        for sale in item["sale_windows"]:
            if not sale["evidence_ids"] or not set(sale["evidence_ids"]) <= known:
                raise ValueError("unknown sale evidence")
    for item in inv["years"] + inv["markets"]:
        if not set(item.get("evidence_ids", [])) <= known:
            raise ValueError("unknown review evidence")


def _check_contents(manifest, catalog, report):
    if (set(catalog) != {"schema_version", "snapshot", "inventory", "stable", "beta", "evidence"}
            or manifest["schema_version"] != 1 or catalog["schema_version"] != 1):
        raise ValueError("wrong schema")
    inv = catalog["inventory"]
    if (manifest["snapshot"] != catalog["snapshot"] or inv["snapshot"] != catalog["snapshot"]
            or manifest["cutoff_date"] != inv["cutoff_date"]
            or not re.fullmatch("[0-9a-f]{64}", manifest["lock_sha256"])
            or manifest["counts"] != _counts(catalog, report)):
        raise ValueError("invalid metadata or counts")
    _check_refs(inv)
    check_pending_links(inv)
    levels = _read(API_FILE)["levels"]
    if any(row["release"] not in levels for row in inv.get("updates", [])):
        raise ValueError("unrecognized OS version")
    check_evidence(catalog["evidence"])
    builds = validate_builds(inv, catalog["stable"] + catalog["beta"], catalog["evidence"],
                             levels)
    if (builds["conflicts"] or builds["partial"] or builds["stable"] != catalog["stable"]
            or builds["beta"] != catalog["beta"]):
        raise ValueError("unvalidated build")
    other = [item for item in report["partial"] if "carrier_notice_only" not in item["reasons"]]
    builds.update(partial=other, conflicts=report["conflicts"])
    if _report(inv, builds) != report:
        raise ValueError("coverage does not reconcile")


def verify_bundle(folder: Path) -> list[str]:
    try:
        if {p.name for p in folder.iterdir()} != MEMBERS | {"manifest.json"}:
            return ["unexpected_members"]
        if any(p.is_symlink() or not p.is_file() for p in folder.iterdir()):
            return ["invalid_member"]
        manifest = _read(folder/"manifest.json")
        if set(manifest["files"]) != MEMBERS:
            return ["wrong_file_set"]
        raw = {name:(folder/name).read_bytes() for name in sorted(MEMBERS)}
        errors = [f"hash_mismatch:{name}" for name, blob in raw.items()
                  if _sha(blob) != manifest["files"][name]]
        if errors:
            return errors
        catalog, report = json.loads(raw["catalog.json"]), json.loads(raw["coverage.json"])
        _check_contents(manifest, catalog, report)
        return [f"invalid_export:{name}" for name, blob in _csv_files(catalog, report).items()
                if blob != raw[name]]
    except (OSError, KeyError, ValueError, TypeError, AttributeError, IndexError, OverflowError):
        return ["invalid_bundle"]


def write_bundle(out: Path, catalog: dict, report: dict, lock: dict) -> Path:
    if os.path.lexists(out):
        raise FileExistsError("output already exists")
    inv = catalog["inventory"]
    if lock["snapshot"] != inv["snapshot"] or lock["cutoff_date"] != inv["cutoff_date"]:
        raise ValueError("wrong lock")
    digest = lock.get("_sha256") or _sha(_json(lock))
    blobs = {"catalog.json": _json(catalog), "coverage.json": _json(report), **_csv_files(catalog,report)}
    manifest = dict(schema_version=1, snapshot=inv["snapshot"], cutoff_date=inv["cutoff_date"],
                    lock_sha256=digest, counts=_counts(catalog, report),
                    files={name:_sha(raw) for name,raw in blobs.items()})
    out.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=out.parent, prefix=".bundle-") as tmp:
        stage = Path(tmp)/"package"
        stage.mkdir()
        for name, raw in {**blobs, "manifest.json": _json(manifest)}.items():
            (stage/name).write_bytes(raw)
        errors = verify_bundle(stage)
        if errors:
            raise ValueError(", ".join(errors))
        if os.path.lexists(out):
            raise FileExistsError("output already exists")
        stage.rename(out)
    return out/"manifest.json"


def build(lock: Path, root: Path, out: Path) -> Path:
    if os.path.lexists(out):
        raise FileExistsError("output already exists")
    if out.resolve().is_relative_to(root.resolve()):
        raise ValueError("output must be outside source directory")
    raw = lock.read_bytes()
    config = json.loads(raw)
    inv, observations, evidence, levels = load_snapshot(lock,root)
    if lock.read_bytes() != raw or _sha(API_FILE.read_bytes()) != config["inputs"]["android-apis.json"]:
        raise ValueError("lock or API table changed")
    for table, key in TABLES.items():
        inv[table].sort(key=lambda r:r[key])
    inv["markets"].sort(key=lambda r:(r["group"], r["region"], r["market"] or ""))
    builds = validate_builds(inv, observations, evidence, levels)
    if any(set(row["reasons"]) & {"unknown_field", "unknown_variant", "unknown_channel"}
           for row in builds["partial"]):
        raise ValueError("invalid or unlisted observation fields")
    report = _report(inv, builds)
    catalog = dict(schema_version=1, snapshot=inv["snapshot"], inventory=inv,
                   stable=builds["stable"], beta=builds["beta"], evidence=evidence)
    return write_bundle(out, catalog, report, {**config, "_sha256":_sha(raw)})


def _entities(folder):
    errors = verify_bundle(folder)
    if errors:
        raise ValueError("cannot compare invalid package")
    report = _read(folder/"coverage.json")
    entities = {}
    for table in ("families", "generations", "phones", "variants"):
        for key, item in report[table].items():
            entities[table+"/"+key] = item
    catalog = _read(folder/"catalog.json")
    for row in catalog["inventory"].get("updates", []):
        key = (row["variant_id"], row["market"], row["release"], row["released_on"])
        entities["updates/"+"/".join(key)] = row
    for row in catalog["stable"] + catalog["beta"]:
        entities["builds/"+_json(row["build_key"]).decode().strip()] = row
    for row in catalog["inventory"]["decisions"]:
        entities["decisions/"+row["row_id"]] = row
    return entities


def compare_releases(previous: Path, current: Path) -> dict:
    old, new = _entities(previous), _entities(current)
    removed = old.keys() - new.keys()
    def verified(x):
        return x.get("status") == "verified" or x.get("complete") is True
    lost = {k for k,v in old.items() if verified(v) and not verified(new.get(k,{}))}
    return dict(added=sorted(new.keys()-old.keys()), removed=sorted(removed),
                changed=sorted(k for k in old.keys() & new.keys() if old[k] != new[k]),
                lost_verified=sorted(lost), unexplained=sorted(removed | lost))


def reviewed_delta(previous, current, changes=None):
    delta = compare_releases(previous,current)
    if changes is None:
        return delta
    known = set(_read(current/"catalog.json")["inventory"]["evidence"])
    known.update(_read(current/"catalog.json")["evidence"])
    accepted = set()
    rows = _read(changes)
    if not isinstance(rows, list):
        raise ValueError("expected a list of change records")
    for row in rows:
        if (row["id"] not in delta["unexplained"] or row["id"] in accepted
                or not isinstance(row["reason"], str) or not row["reason"].strip()
                or not isinstance(row["evidence_ids"], list) or not row["evidence_ids"]
                or not set(row["evidence_ids"]) <= known):
            raise ValueError("invalid change record")
        accepted.add(row["id"])
    delta["unexplained"] = sorted(set(delta["unexplained"]) - accepted)
    return delta


def _approval(folder, previous, changes):
    approved = _sha((folder/"manifest.json").read_bytes())
    if verify_bundle(folder) or not _read(folder/"coverage.json")["complete"]:
        raise ValueError("incomplete or invalid bundle")
    if previous and reviewed_delta(previous,folder,changes)["unexplained"]:
        raise ValueError("unexplained regression")
    check = _read(folder.with_name(folder.name+".dotnet.json"))
    if check != {"manifest_sha256":approved, "passed":True}:
        raise ValueError("missing .NET verification")
    return approved


def _atomic(path, raw):
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=path.parent) as work:
        p = Path(work)/"pointer"
        p.write_bytes(raw)
        p.replace(path)


def _release_path(pointer, snapshot):
    if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]*", snapshot):
        raise ValueError("invalid snapshot")
    directory = pointer.parent/"releases"/snapshot
    if not directory.resolve().is_relative_to(pointer.parent.resolve()):
        raise ValueError("invalid release directory")
    return directory


def _published(folder):
    return not verify_bundle(folder) and _read(folder/"coverage.json")["complete"] is True


def _validate_pointer(pointer, entry):
    folder = _release_path(pointer,entry["snapshot"])
    if (not _published(folder) or _read(folder/"manifest.json")["snapshot"] != entry["snapshot"]
            or _sha((folder/"manifest.json").read_bytes()) != entry["manifest_sha256"]):
        raise ValueError("invalid stored package")
    return folder


def promote_bundle(folder: Path, pointer: Path, previous: Path | None, changes: Path | None) -> None:
    digest = _approval(folder,previous,changes)
    old = pointer.read_bytes() if pointer.exists() else b"null\n"
    if pointer.exists():
        _validate_pointer(pointer, json.loads(old))
        if previous is None or _sha((previous/"manifest.json").read_bytes()) != json.loads(old)["manifest_sha256"]:
            raise ValueError("previous bundle mismatch")
    elif previous is not None:
        raise ValueError("unexpected previous bundle")
    snapshot = _read(folder/"manifest.json")["snapshot"]
    dest = _release_path(pointer,snapshot)
    if os.path.lexists(dest):
        raise FileExistsError("snapshot already exists")
    dest.parent.mkdir(parents=True,exist_ok=True)
    entry = dict(snapshot=snapshot,manifest_sha256=digest)
    with tempfile.TemporaryDirectory(dir=dest.parent) as tmp:
        copied = Path(tmp)/"package"
        shutil.copytree(folder,copied)
        if not _published(copied) or _sha((copied/"manifest.json").read_bytes()) != entry["manifest_sha256"]:
            raise ValueError("copied package mismatch")
        copied.rename(dest)
    _atomic(pointer.with_suffix(".previous.json"), old)
    _atomic(pointer, _json(entry))


def restore_pointer(pointer: Path) -> None:
    backup = pointer.with_suffix(".previous.json")
    raw = backup.read_bytes()
    entry = json.loads(raw)
    if entry is None:
        _validate_pointer(pointer, _read(pointer))
        pointer.unlink()
    else:
        _validate_pointer(pointer, entry)
        _atomic(pointer,raw)
