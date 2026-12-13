#!/usr/bin/env python3
"""
DarkLor Phase 4 — ProfileAuditGate CLI (Python mirror of ProfileAuditGate.cs).

Enforces real-provenance rules on device profile catalogs and pif.json payloads:
  - provenance must be one of: official_ota | pixel_beta | real_device_dump
  - 0 duplicate fingerprints
  - no -0-g0 placeholder kernel_release
  - no synthetic baseband == <platform>-<incremental> or bootloader == incremental
  - build_id prefix consistent with Android SDK
  - CPU implementer/part consistent with SoC/GPU
  - security_patch <= 11 months old for PIF files
"""
from __future__ import annotations

import argparse
import datetime as dt
import json
import re
import sys
from pathlib import Path
from typing import Any

ALLOWED_PROVENANCE = frozenset({"official_ota", "pixel_beta", "real_device_dump"})

SDK_AOSP_PREFIXES: dict[int, tuple[str, ...]] = {
    31: ("SP", "SQ", "SD"),
    32: ("SP", "SQ", "SD"),
    33: ("TP", "TQ", "TD"),
    34: ("UP", "UQ", "UD"),
    35: ("AP", "AQ", "AD"),
    36: ("BP", "BQ", "BD"),
    37: ("CP", "CQ", "CD", "DP"),
    38: ("DP", "DQ", "DD"),
}


def audit_entry(entry: dict[str, Any]) -> list[str]:
    errs: list[str] = []
    prov = str(entry.get("provenance", "")).strip().lower()
    if prov not in ALLOWED_PROVENANCE:
        errs.append(f"provenance={prov!r} not in {sorted(ALLOWED_PROVENANCE)}")

    fp = str(entry.get("fingerprint", "")).strip()
    m = re.match(r"^([^/]+)/([^/]+)/([^:]+):([^/]+)/([^/]+)/([^:]+):([^/]+)/(.+)$", fp)
    if not m:
        errs.append(f"invalid fingerprint format: {fp!r}")
    else:
        fp_brand, fp_prod, fp_dev, fp_rel, fp_id, fp_inc, fp_type, fp_tags = m.groups()
        if fp_type != "user" or fp_tags != "release-keys":
            errs.append(f"fingerprint must end with :user/release-keys, got :{fp_type}/{fp_tags}")
        if str(entry.get("brand", "")).lower() != fp_brand.lower():
            errs.append(f"brand {entry.get('brand')!r} != fingerprint brand {fp_brand!r}")
        if str(entry.get("device", "")) != fp_dev:
            errs.append(f"device {entry.get('device')!r} != fingerprint device {fp_dev!r}")
        if str(entry.get("release", "")) != fp_rel:
            errs.append(f"release {entry.get('release')!r} != fingerprint release {fp_rel!r}")
        if str(entry.get("build_id", "")) != fp_id:
            errs.append(f"build_id {entry.get('build_id')!r} != fingerprint id {fp_id!r}")
        if str(entry.get("incremental", "")) != fp_inc:
            errs.append(f"incremental {entry.get('incremental')!r} != fingerprint incremental {fp_inc!r}")

    kern = str(entry.get("kernel_release", "")).strip()
    if not kern or "-0-g0" in kern:
        errs.append(f"invalid or placeholder kernel_release: {kern!r}")

    plat = str(entry.get("platform", "")).strip()
    inc = str(entry.get("incremental", "")).strip()
    bb = str(entry.get("baseband", "")).strip()
    bl = str(entry.get("bootloader", "")).strip()
    if plat and inc and bb.lower() == f"{plat}-{inc}".lower():
        errs.append(f"synthetic baseband == <platform>-<incremental>: {bb!r}")
    if inc and bl and bl.lower() != "unknown" and bl.lower() == inc.lower():
        errs.append(f"synthetic bootloader == incremental: {bl!r}")

    sdk = int(entry.get("sdk", 0) or 0)
    build_id = str(entry.get("build_id", "")).strip()
    if sdk in SDK_AOSP_PREFIXES and re.match(r"^[A-Z]{2}\d[A-Z]\.", build_id):
        if not build_id.startswith(SDK_AOSP_PREFIXES[sdk]):
            errs.append(f"build_id {build_id!r} prefix conflicts with sdk={sdk} (expected {SDK_AOSP_PREFIXES[sdk]})")

    soc_mfr = str(entry.get("soc_manufacturer", "")).lower()
    gl_ren = str(entry.get("gl_renderer", "")).lower()
    impl = str(entry.get("cpu_implementer", "")).lower()
    part_big = str(entry.get("cpu_part_big", "")).lower()
    if "qualcomm" in soc_mfr or "adreno" in gl_ren:
        if impl == "0x53" or part_big == "0x002":
            errs.append(f"Qualcomm/Adreno profile carries Samsung Mongoose CPU ({impl}/{part_big})")
        if "mali" in gl_ren:
            errs.append(f"Qualcomm SoC paired with Mali GPU ({gl_ren})")

    patch = str(entry.get("security_patch", "")).strip()
    if not re.match(r"^\d{4}-\d{2}-\d{2}$", patch):
        errs.append(f"invalid security_patch format: {patch!r}")

    return errs


def audit_catalog(entries: list[dict[str, Any]]) -> dict[str, Any]:
    seen_fp: set[str] = set()
    failures: list[dict[str, Any]] = []
    for idx, entry in enumerate(entries):
        errs = audit_entry(entry)
        fp = str(entry.get("fingerprint", "")).strip()
        if fp:
            if fp in seen_fp:
                errs.append(f"duplicate fingerprint: {fp}")
            seen_fp.add(fp)
        if errs:
            failures.append({"index": idx, "model": entry.get("model"), "fingerprint": fp, "errors": errs})
    return {"ok": len(failures) == 0 and len(entries) > 0, "total": len(entries), "failed": len(failures), "failures": failures}


def audit_pif(pif: dict[str, Any], today: dt.date | None = None) -> list[str]:
    errs: list[str] = []
    today = today or dt.datetime.now(dt.timezone.utc).date()
    patch = str(pif.get("SECURITY_PATCH") or pif.get("security_patch") or "").strip()
    try:
        pdate = dt.date.fromisoformat(patch)
        if (today - pdate).days > 335:
            errs.append(f"stale PIF security_patch {patch} (> 11 months old relative to {today})")
    except ValueError:
        errs.append(f"invalid PIF security_patch: {patch!r}")
    fp = str(pif.get("FINGERPRINT") or pif.get("fingerprint") or "").strip()
    if not fp or ":user/release-keys" not in fp:
        errs.append(f"invalid PIF fingerprint: {fp!r}")
    return errs


def main() -> int:
    ap = argparse.ArgumentParser(description="Run DarkLor ProfileAuditGate against a catalog or PIF JSON")
    ap.add_argument("path", help="Path to catalog JSON (list or object) or pif.json")
    ap.add_argument("--pif", action="store_true", help="Validate as a pif.json payload")
    args = ap.parse_args()

    data = json.loads(Path(args.path).read_text(encoding="utf-8"))
    if args.pif:
        errs = audit_pif(data)
        if errs:
            print("PIF_AUDIT_GATE: FAIL", errs)
            return 1
        print(f"PIF_AUDIT_GATE: PASS ({data.get('FINGERPRINT')}, patch={data.get('SECURITY_PATCH')})")
        return 0

    entries = data if isinstance(data, list) else [data]
    res = audit_catalog(entries)
    if not res["ok"]:
        print(f"PROFILE_AUDIT_GATE: FAIL ({res['failed']}/{res['total']} failed)")
        for f in res["failures"][:20]:
            print(f"  [{f['index']}] {f['model']} {f['fingerprint']}: {f['errors']}")
        return 1
    print(f"PROFILE_AUDIT_GATE: PASS ({res['total']} real audited records, 0 duplicates, 0 synthetic)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
