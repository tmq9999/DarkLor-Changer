#!/usr/bin/env python3
"""
Imports official Pixel Beta *.pif.prop files (e.g. Pixel-A17-QPR3-Beta5.1-Props)
into:
  - shared/pif/pixel_beta_pool.json   (full audited multi-device PIF pool)
  - shared/pif/pixel_beta_latest.json (default flagship PIF for legacy consumers)

Every entry is validated against tools/profile-builder/audit_gate.py before write.
"""
from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import json
import pathlib
from typing import Any

from audit_gate import audit_pif

DEFAULT_SOURCE_URL = "https://flash.android.com"
DEFAULT_FLAGSHIP_DEVICE = "bluejay"
DEFAULT_KEYBOXLESS_DEVICE = "bluejay"


def parse_pif_prop_file(
    prop_path: pathlib.Path,
    *,
    source_url: str = DEFAULT_SOURCE_URL,
    fetched_utc: str | None = None,
    expires_utc: str | None = None,
) -> dict[str, Any]:
    raw: dict[str, str] = {}
    for line in prop_path.read_text(encoding="utf-8").splitlines():
        s = line.strip()
        if not s or s.startswith("#") or "=" not in s:
            continue
        k, v = s.split("=", 1)
        raw[k.strip()] = v.strip()

    fp = raw.get("FINGERPRINT") or raw.get("ro.build.fingerprint", "")
    brand = raw.get("BRAND", "google")
    mfr = raw.get("MANUFACTURER", "Google")
    model = raw.get("MODEL", "")
    device = raw.get("DEVICE") or raw.get("ro.product.device", "")
    product = raw.get("PRODUCT") or raw.get("ro.product.name", "")
    release = raw.get("RELEASE", "17")
    build_id = raw.get("ID") or raw.get("ro.build.id", "")
    incremental = raw.get("INCREMENTAL", "")
    security_patch = raw.get("SECURITY_PATCH") or raw.get("ro.build.version.security_patch", "")
    initial_sdk = raw.get("DEVICE_INITIAL_SDK_INT") or raw.get("ro.product.first_api_level", "32")

    now = dt.datetime.now(dt.timezone.utc).replace(microsecond=0)
    fetched = fetched_utc or now.strftime("%Y-%m-%dT%H:%M:%SZ")
    expires = expires_utc or (now + dt.timedelta(days=37)).strftime("%Y-%m-%dT%H:%M:%SZ")

    record: dict[str, Any] = {
        "FINGERPRINT": fp,
        "BRAND": brand,
        "MANUFACTURER": mfr,
        "MODEL": model,
        "DEVICE": device,
        "PRODUCT": product,
        "RELEASE": release,
        "ID": build_id,
        "INCREMENTAL": incremental,
        "SECURITY_PATCH": security_patch,
        "DEVICE_INITIAL_SDK_INT": str(initial_sdk),
        "spoofVendingSdk": str(initial_sdk) == "32",
        "spoofVendingFinger": True,
        "provenance": "pixel_beta",
        "source_url": source_url,
        "source_file": prop_path.name,
        "fetched_utc": fetched,
        "expires_utc": expires,
    }
    canonical = json.dumps(record, sort_keys=True, separators=(",", ":")).encode("utf-8")
    record["sha256"] = hashlib.sha256(canonical).hexdigest()

    errs = audit_pif(record)
    if errs:
        raise ValueError(f"{prop_path.name} failed audit_pif: {errs}")
    return record


def build_pool_from_dir(
    prop_dir: pathlib.Path,
    *,
    train: str | None = None,
    source_url: str = DEFAULT_SOURCE_URL,
    default_device: str = DEFAULT_FLAGSHIP_DEVICE,
    keyboxless_device: str = DEFAULT_KEYBOXLESS_DEVICE,
) -> dict[str, Any]:
    prop_files = sorted(prop_dir.glob("*.pif.prop"))
    if not prop_files:
        raise FileNotFoundError(f"No *.pif.prop files found in {prop_dir}")

    now = dt.datetime.now(dt.timezone.utc).replace(microsecond=0)
    fetched = now.strftime("%Y-%m-%dT%H:%M:%SZ")
    expires = (now + dt.timedelta(days=37)).strftime("%Y-%m-%dT%H:%M:%SZ")

    devices: list[dict[str, Any]] = []
    seen_devices: set[str] = set()
    for pf in prop_files:
        rec = parse_pif_prop_file(
            pf,
            source_url=source_url,
            fetched_utc=fetched,
            expires_utc=expires,
        )
        dev_key = rec["DEVICE"].lower()
        if dev_key in seen_devices:
            raise ValueError(f"Duplicate DEVICE '{rec['DEVICE']}' in {pf.name}")
        seen_devices.add(dev_key)
        devices.append(rec)

    devices.sort(key=lambda r: r["DEVICE"].lower())
    if default_device.lower() not in seen_devices:
        default_device = devices[0]["DEVICE"]
    if keyboxless_device.lower() not in seen_devices:
        low_sdk = [d["DEVICE"] for d in devices if int(d["DEVICE_INITIAL_SDK_INT"]) <= 32]
        keyboxless_device = low_sdk[0] if low_sdk else default_device

    pool: dict[str, Any] = {
        "schema_version": 1,
        "train": train or prop_dir.name,
        "provenance": "pixel_beta",
        "source_url": source_url,
        "generated_utc": fetched,
        "expires_utc": expires,
        "default_device": default_device,
        "keyboxless_device": keyboxless_device,
        "count": len(devices),
        "devices": devices,
    }
    return pool


def main() -> int:
    ap = argparse.ArgumentParser(description="Import *.pif.prop dumps into shared/pif/pixel_beta_pool.json")
    ap.add_argument("--prop-dir", type=pathlib.Path, required=True)
    ap.add_argument("--train", default=None)
    ap.add_argument("--source-url", default=DEFAULT_SOURCE_URL)
    ap.add_argument("--default-device", default=DEFAULT_FLAGSHIP_DEVICE)
    ap.add_argument("--keyboxless-device", default=DEFAULT_KEYBOXLESS_DEVICE)
    ap.add_argument("--repo-root", type=pathlib.Path, default=pathlib.Path(__file__).resolve().parents[2])
    args = ap.parse_args()

    pool = build_pool_from_dir(
        args.prop_dir,
        train=args.train,
        source_url=args.source_url,
        default_device=args.default_device,
        keyboxless_device=args.keyboxless_device,
    )

    pif_dir = args.repo_root / "shared" / "pif"
    pif_dir.mkdir(parents=True, exist_ok=True)

    pool_path = pif_dir / "pixel_beta_pool.json"
    pool_json = json.dumps(pool, indent=2, ensure_ascii=False) + "\n"
    pool_path.write_text(pool_json, encoding="utf-8")

    # Update legacy single-entry pixel_beta_latest.json from default_device.
    default_rec = next(
        d for d in pool["devices"] if d["DEVICE"].lower() == pool["default_device"].lower()
    )
    latest_rec = {k: v for k, v in default_rec.items() if k != "source_file"}
    latest_path = pif_dir / "pixel_beta_latest.json"
    latest_path.write_text(json.dumps(latest_rec, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    print(
        f"Imported {pool['count']} audited Pixel Beta PIF profiles ({pool['train']}) -> "
        f"{pool_path} & {latest_path} (default={pool['default_device']}, keyboxless={pool['keyboxless_device']})."
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
