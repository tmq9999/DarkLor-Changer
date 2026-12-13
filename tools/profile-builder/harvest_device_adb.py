#!/usr/bin/env python3
"""
DarkLor Phase 4 — Real Connected Android Device Harvester CLI.

Connects to any physical Android device over ADB and harvests 100% genuine device
identity & hardware surfaces:
  - getprop (build, product, board, platform, bootloader, baseband, first_api_level, ril, hw_*)
  - /proc/cpuinfo (all cores: implementer, part little/big, variant, revision, features, Hardware)
  - /proc/meminfo (MemTotal -> rounded GB in MB)
  - uname -r / uname -v
  - /sys/devices/soc0/{family,machine,revision,soc_id}
  - dumpsys SurfaceFlinger (GLES vendor/renderer/version)
  - dumpsys sensorservice (sensor vendor map)

Emits a provenance='real_device_dump' JSON record ready for POST /v1/ingest/dump.
"""
from __future__ import annotations

import argparse
import json
import re
import subprocess
import sys
import urllib.request
from pathlib import Path
from typing import Any


def adb_shell(serial: str | None, cmd: str, timeout: int = 15) -> str:
    base = ["adb"]
    if serial:
        base += ["-s", serial]
    base += ["shell", cmd]
    proc = subprocess.run(base, capture_output=True, text=True, timeout=timeout)
    if proc.returncode != 0 and not proc.stdout:
        raise RuntimeError(f"adb shell failed ({proc.returncode}): {proc.stderr.strip()}")
    return proc.stdout


def parse_getprop(raw: str) -> dict[str, str]:
    props: dict[str, str] = {}
    for line in raw.splitlines():
        m = re.match(r"^\[([^\]]+)\]: \[(.*)\]$", line.strip())
        if m:
            props[m.group(1)] = m.group(2)
    return props


def parse_cpuinfo(raw: str) -> dict[str, str]:
    cores: list[dict[str, str]] = []
    cur: dict[str, str] = {}
    hardware = ""
    for line in raw.splitlines():
        if ":" not in line:
            continue
        k, v = [x.strip() for x in line.split(":", 1)]
        kl = k.lower()
        if kl == "processor":
            if cur:
                cores.append(cur)
            cur = {"processor": v}
        elif kl == "hardware":
            hardware = v
        elif kl in ("cpu implementer", "cpu part", "cpu variant", "cpu revision", "features", "model name"):
            cur[kl] = v
    if cur:
        cores.append(cur)

    impl = cores[-1].get("cpu implementer", "") if cores else ""
    part_little = cores[0].get("cpu part", "") if cores else ""
    part_big = cores[-1].get("cpu part", part_little) if cores else ""
    variant = cores[-1].get("cpu variant", "0x0") if cores else "0x0"
    revision = cores[-1].get("cpu revision", "0") if cores else "0"
    features = cores[0].get("features", "") if cores else ""
    model_name = cores[0].get("model name", "") if cores else ""
    return {
        "cpu_hardware": hardware,
        "cpu_model_name": model_name or hardware,
        "cpu_implementer": impl,
        "cpu_part_little": part_little,
        "cpu_part_big": part_big,
        "cpu_variant": variant,
        "cpu_revision": revision,
        "cpu_features": features[:250].rsplit(" ", 1)[0] if len(features) > 250 else features,
    }


def parse_mem_total_mb(raw: str) -> int:
    m = re.search(r"MemTotal:\s+(\d+)\s+kB", raw)
    if not m:
        return 8192
    kb = int(m.group(1))
    gb = max(4, round(kb / (1024 * 1024)))
    # Snap to common physical RAM tiers (4, 6, 8, 12, 16, 24 GB)
    for tier in (4, 6, 8, 12, 16, 24):
        if gb <= tier:
            return tier * 1024
    return gb * 1024


def parse_gles(sf_raw: str) -> tuple[str, str, str]:
    for line in sf_raw.splitlines():
        if line.strip().startswith("GLES:"):
            parts = [p.strip() for p in line.split(":", 1)[1].split(",", 2)]
            if len(parts) == 3:
                return parts[0], parts[1], parts[2]
    return "", "", ""


def parse_sensor_vendors(raw: str) -> dict[str, str]:
    mapping: dict[str, str] = {}
    patterns = {
        "accelerometer": r"accelerometer",
        "gyroscope": r"gyroscope",
        "magnetometer": r"magnetic|magnetometer",
        "barometer": r"pressure|barometer",
        "light": r"\blight\b",
        "proximity": r"proximity",
    }
    for line in raw.splitlines():
        if "|" not in line:
            continue
        segs = [s.strip() for s in line.split("|")]
        if len(segs) < 3:
            continue
        name, vendor = segs[1], segs[2]
        for key, pat in patterns.items():
            if key not in mapping and re.search(pat, name, re.IGNORECASE) and vendor:
                mapping[key] = vendor
    return mapping


def harvest(serial: str | None) -> dict[str, Any]:
    props = parse_getprop(adb_shell(serial, "getprop"))
    cpu = parse_cpuinfo(adb_shell(serial, "cat /proc/cpuinfo"))
    mem_mb = parse_mem_total_mb(adb_shell(serial, "cat /proc/meminfo"))
    uname_r = adb_shell(serial, "uname -r").strip()
    uname_v = adb_shell(serial, "uname -v").strip()
    soc_family = adb_shell(serial, "cat /sys/devices/soc0/family 2>/dev/null || true").strip()
    soc_machine = adb_shell(serial, "cat /sys/devices/soc0/machine 2>/dev/null || true").strip()
    soc_rev = adb_shell(serial, "cat /sys/devices/soc0/revision 2>/dev/null || true").strip()
    soc_id = adb_shell(serial, "cat /sys/devices/soc0/soc_id 2>/dev/null || true").strip()
    gl_vendor, gl_renderer, gl_version = parse_gles(adb_shell(serial, "dumpsys SurfaceFlinger | grep -m 1 '^GLES:' || true"))
    sensor_map = parse_sensor_vendors(adb_shell(serial, "dumpsys sensorservice | head -n 80 || true"))

    sdk = int(props.get("ro.build.version.sdk", "33") or "33")
    first_api = int(props.get("ro.product.first_api_level", str(sdk)) or str(sdk))
    brand = props.get("ro.product.brand", "")
    model = props.get("ro.product.model", "")
    market_name = props.get("ro.product.marketname") or model
    default_mode = "downward_full" if sdk < 33 else ("strict_match" if sdk == 33 else "upward_safe")

    return {
        "baseband": props.get("gsm.version.baseband", ""),
        "board": props.get("ro.product.board", ""),
        "bootloader": props.get("ro.bootloader", "unknown"),
        "brand": brand,
        "build_id": props.get("ro.build.id", ""),
        "cpu_abi_features": cpu["cpu_features"],
        "cpu_features": cpu["cpu_features"],
        "cpu_hardware": cpu["cpu_hardware"] or props.get("ro.hardware", ""),
        "cpu_implementer": cpu["cpu_implementer"],
        "cpu_model_name": cpu["cpu_model_name"],
        "cpu_part_big": cpu["cpu_part_big"],
        "cpu_part_little": cpu["cpu_part_little"],
        "cpu_revision": cpu["cpu_revision"],
        "cpu_variant": cpu["cpu_variant"],
        "date": props.get("ro.build.date", ""),
        "date_utc": props.get("ro.build.date.utc", ""),
        "default_sdk_spoof_mode": default_mode,
        "description": props.get("ro.build.description", ""),
        "device": props.get("ro.product.device", ""),
        "display_id": props.get("ro.build.display.id", ""),
        "fingerprint": props.get("ro.build.fingerprint", ""),
        "first_api_level": first_api,
        "flavor": props.get("ro.build.flavor", ""),
        "gl_renderer": gl_renderer,
        "gl_vendor": gl_vendor,
        "gl_version": gl_version,
        "hardware": props.get("ro.hardware", ""),
        "host": props.get("ro.build.host", ""),
        "hw_egl": props.get("ro.hardware.egl", ""),
        "hw_gralloc": props.get("ro.hardware.gralloc", ""),
        "hw_keystore": props.get("ro.hardware.keystore", "default"),
        "hw_vulkan": props.get("ro.hardware.vulkan", ""),
        "incremental": props.get("ro.build.version.incremental", ""),
        "kernel_release": uname_r,
        "kernel_version": uname_v,
        "manufacturer": props.get("ro.product.manufacturer", brand),
        "market_name": market_name,
        "mem_total_mb": mem_mb,
        "model": model,
        "name": market_name,
        "platform": props.get("ro.board.platform", ""),
        "product": props.get("ro.product.name", ""),
        "provenance": "real_device_dump",
        "release": props.get("ro.build.version.release", ""),
        "ril_impl": props.get("gsm.version.ril-impl", ""),
        "sdk": sdk,
        "security_patch": props.get("ro.build.version.security_patch", ""),
        "sensor_default_vendor": props.get("ro.soc.manufacturer", brand),
        "sensor_vendor_map": sensor_map,
        "soc_family": soc_family,
        "soc_id": soc_id,
        "soc_machine": soc_machine,
        "soc_manufacturer": props.get("ro.soc.manufacturer", ""),
        "soc_model": props.get("ro.soc.model", soc_machine),
        "soc_revision": soc_rev,
        "vk_device_id": "",
        "vk_device_name": gl_renderer,
        "vk_vendor_id": "0x5143" if "qualcomm" in gl_vendor.lower() else ("0x13b5" if "arm" in gl_vendor.lower() else ""),
    }


def ingest_to_server(server_url: str, token: str, record: dict[str, Any]) -> str:
    url = server_url.rstrip("/") + "/v1/ingest/dump"
    body = json.dumps(record).encode("utf-8")
    req = urllib.request.Request(
        url,
        data=body,
        method="POST",
        headers={
            "Content-Type": "application/json",
            "Authorization": f"Bearer {token}",
        },
    )
    with urllib.request.urlopen(req, timeout=15) as resp:
        return resp.read().decode("utf-8", errors="ignore")


def main() -> int:
    ap = argparse.ArgumentParser(description="Harvest a real Android device via ADB into a DarkLor profile record")
    ap.add_argument("-s", "--serial", help="ADB device serial")
    ap.add_argument("--out", help="Write harvested JSON record to this path")
    ap.add_argument("--ingest-url", help="POST harvested record directly to DarkLor.ProfileServer base URL")
    ap.add_argument("--token", default="", help="Bearer token for --ingest-url")
    args = ap.parse_args()

    rec = harvest(args.serial)
    text = json.dumps(rec, indent=2) + "\n"
    if args.out:
        out_p = Path(args.out)
        out_p.parent.mkdir(parents=True, exist_ok=True)
        out_p.write_text(text, encoding="utf-8")
        print(f"Harvested {rec['market_name']} ({rec['fingerprint']}) -> {out_p}")
    if args.ingest_url:
        resp = ingest_to_server(args.ingest_url, args.token, rec)
        print("Ingest response:", resp)
    if not args.out and not args.ingest_url:
        print(text, end="")
    return 0


if __name__ == "__main__":
    sys.exit(main())
