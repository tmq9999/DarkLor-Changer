#!/usr/bin/env python3
"""
DarkLor Phase 4 — Official Google Pixel Beta / Factory OTA PIF Fetcher.

Discovers official Android Beta OTA ZIP links from developer.android.com and reads
ONLY the first 4 KiB via HTTP Range request to parse META-INF/com/android/metadata
directly from dl.google.com (no multi-GB downloads). Emits a fresh, Google-certified
pif.json with SHA-256 digest, provenance='pixel_beta', fetched_utc, and expires_utc.
"""
from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import json
import re
import struct
import sys
import urllib.request
import zlib
from pathlib import Path
from typing import Any

USER_AGENT = "DarkLor-ProfileBuilder/1.0"

BETA_CHANNELS = (
    "https://developer.android.com/about/versions/17/qpr3/download-ota",
    "https://developer.android.com/about/versions/17/qpr2/download-ota",
    "https://developer.android.com/about/versions/17/qpr1/download-ota",
    "https://developer.android.com/about/versions/17/download-ota",
    "https://developer.android.com/about/versions/18/download-ota",
    "https://developer.android.com/about/versions/16/download-ota-qpr",
    "https://developer.android.com/about/versions/16/download-ota",
)

PIXEL_MODELS: dict[str, tuple[str, int]] = {
    "oriole": ("Pixel 6", 31),
    "raven": ("Pixel 6 Pro", 31),
    "bluejay": ("Pixel 6a", 32),
    "panther": ("Pixel 7", 33),
    "cheetah": ("Pixel 7 Pro", 33),
    "lynx": ("Pixel 7a", 33),
    "tangorpro": ("Pixel Tablet", 33),
    "felix": ("Pixel Fold", 33),
    "shiba": ("Pixel 8", 34),
    "husky": ("Pixel 8 Pro", 34),
    "akita": ("Pixel 8a", 34),
    "tokay": ("Pixel 9", 34),
    "caiman": ("Pixel 9 Pro", 34),
    "komodo": ("Pixel 9 Pro XL", 34),
    "comet": ("Pixel 9 Pro Fold", 34),
    "tegu": ("Pixel 9a", 35),
    "frankel": ("Pixel 10", 36),
    "blazer": ("Pixel 10 Pro", 36),
    "mustang": ("Pixel 10 Pro XL", 36),
    "rango": ("Pixel 10 Pro Fold", 36),
    "stallion": ("Pixel 10a", 36),
    "cubs": ("Pixel 11", 37),
    "grizzly": ("Pixel 11 Pro", 37),
    "kodiak": ("Pixel 11 Pro XL", 37),
    "yogi": ("Pixel 11 Pro Fold", 37),
}


def http_get_bytes(url: str, headers: dict[str, str] | None = None, timeout: int = 15) -> bytes:
    req_headers = {"User-Agent": USER_AGENT}
    if headers:
        req_headers.update(headers)
    req = urllib.request.Request(url, headers=req_headers)
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        return resp.read()


def read_ota_metadata_range(zip_url: str, timeout: int = 15) -> dict[str, str]:
    """Reads META-INF/com/android/metadata from offset 0 of an Android OTA ZIP via HTTP Range."""
    buf = http_get_bytes(zip_url, headers={"Range": "bytes=0-8191"}, timeout=timeout)
    if len(buf) < 30 or buf[:4] != b"PK\x03\x04":
        raise ValueError(f"Not a valid ZIP header at offset 0 for {zip_url}")
    comp_method = struct.unpack_from("<H", buf, 8)[0]
    comp_sz, _uncomp_sz, fn_len, ex_len = struct.unpack_from("<IIHH", buf, 18)
    fn = buf[30 : 30 + fn_len].decode("utf-8", errors="ignore")
    if fn != "META-INF/com/android/metadata":
        raise ValueError(f"First ZIP entry is {fn!r}, expected META-INF/com/android/metadata")
    start = 30 + fn_len + ex_len
    data = buf[start : start + comp_sz]
    if comp_method == 8:
        data = zlib.decompress(data, -15)
    meta: dict[str, str] = {}
    for line in data.decode("utf-8", errors="ignore").splitlines():
        if "=" in line:
            k, v = line.split("=", 1)
            meta[k.strip()] = v.strip()
    return meta


def parse_fingerprint(fp: str) -> dict[str, str]:
    # brand/product/device:release/id/incremental:type/tags
    m = re.match(r"^([^/]+)/([^/]+)/([^:]+):([^/]+)/([^/]+)/([^:]+):([^/]+)/(.+)$", fp.strip())
    if not m:
        raise ValueError(f"Invalid Android fingerprint format: {fp!r}")
    return {
        "BRAND": m.group(1),
        "PRODUCT": m.group(2),
        "DEVICE": m.group(3),
        "RELEASE": m.group(4),
        "ID": m.group(5),
        "INCREMENTAL": m.group(6),
        "TYPE": m.group(7),
        "TAGS": m.group(8),
    }


def discover_beta_ota_urls(preferred_device: str = "panther", timeout: int = 15) -> list[str]:
    found: list[str] = []
    for page_url in BETA_CHANNELS:
        try:
            html = http_get_bytes(page_url, timeout=timeout).decode("utf-8", errors="ignore")
        except Exception:
            continue
        zips = re.findall(r"https://dl\.google\.com/developers/android/[a-zA-Z0-9_./-]+?-ota-[a-zA-Z0-9_./-]+?\.zip", html)
        if not zips:
            continue
        pref = [u for u in zips if f"/{preferred_device}_beta-" in u]
        others = [u for u in zips if u not in pref]
        found.extend(pref + others[:3])
        if found:
            break
    return list(dict.fromkeys(found))


def build_pif_record(zip_url: str, meta: dict[str, str], validity_days: int = 42) -> dict[str, Any]:
    fp = meta.get("post-build", "")
    if not fp:
        raise ValueError(f"post-build missing in OTA metadata from {zip_url}")
    parts = parse_fingerprint(fp)
    device = parts["DEVICE"]
    model, _launch_api = PIXEL_MODELS.get(device, (f"Pixel ({device})", 33))
    sec_patch = meta.get("post-security-patch-level", "")
    ts_raw = meta.get("post-timestamp", "")
    now_utc = dt.datetime.now(dt.timezone.utc)
    fetched_iso = now_utc.strftime("%Y-%m-%dT%H:%M:%SZ")
    if ts_raw.isdigit():
        release_dt = dt.datetime.fromtimestamp(int(ts_raw), dt.timezone.utc)
        expires_dt = release_dt + dt.timedelta(days=validity_days)
    else:
        expires_dt = now_utc + dt.timedelta(days=30)

    pif: dict[str, Any] = {
        "FINGERPRINT": fp,
        "BRAND": parts["BRAND"],
        "MANUFACTURER": "Google",
        "MODEL": model,
        "DEVICE": device,
        "PRODUCT": parts["PRODUCT"],
        "RELEASE": parts["RELEASE"],
        "ID": parts["ID"],
        "INCREMENTAL": parts["INCREMENTAL"],
        "SECURITY_PATCH": sec_patch,
        "DEVICE_INITIAL_SDK_INT": "32",
        "spoofVendingSdk": True,
        "spoofVendingFinger": True,
        "provenance": "pixel_beta",
        "source_url": zip_url,
        "fetched_utc": fetched_iso,
        "expires_utc": expires_dt.strftime("%Y-%m-%dT%H:%M:%SZ"),
    }
    canonical = json.dumps(pif, sort_keys=True, separators=(",", ":")).encode("utf-8")
    pif["sha256"] = hashlib.sha256(canonical).hexdigest()
    return pif


def fetch_latest_pixel_beta_pif(preferred_device: str = "panther", timeout: int = 15) -> dict[str, Any]:
    urls = discover_beta_ota_urls(preferred_device=preferred_device, timeout=timeout)
    if not urls:
        raise RuntimeError("Could not discover any official Pixel Beta OTA URLs from developer.android.com")
    last_err: Exception | None = None
    for url in urls:
        try:
            meta = read_ota_metadata_range(url, timeout=timeout)
            return build_pif_record(url, meta)
        except Exception as exc:
            last_err = exc
    raise RuntimeError(f"Failed to read Pixel Beta OTA metadata: {last_err}")


def main() -> int:
    ap = argparse.ArgumentParser(description="Fetch fresh official Google Pixel Beta PIF from dl.google.com")
    ap.add_argument("--device", default="panther", help="Preferred Pixel codename (default: panther)")
    ap.add_argument("--url", help="Explicit official dl.google.com OTA ZIP URL")
    ap.add_argument("--out", help="Write resulting pif.json to this path")
    args = ap.parse_args()

    if args.url:
        meta = read_ota_metadata_range(args.url)
        pif = build_pif_record(args.url, meta)
    else:
        pif = fetch_latest_pixel_beta_pif(preferred_device=args.device)

    text = json.dumps(pif, indent=2) + "\n"
    if args.out:
        out_path = Path(args.out)
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(text, encoding="utf-8")
        print(f"Wrote Pixel Beta PIF -> {out_path} ({pif['FINGERPRINT']}, patch={pif['SECURITY_PATCH']}, sha256={pif['sha256'][:16]}...)")
    else:
        print(text, end="")
    return 0


if __name__ == "__main__":
    sys.exit(main())
