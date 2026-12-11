#!/usr/bin/env python3
"""Deterministically enrich MiChanger device/carrier catalogs for DarkLor."""

from __future__ import annotations

import argparse
import hashlib
import json
import re
from pathlib import Path
from typing import Any

VENDOR_IDS = {
    "qualcomm": "0x5143",
    "arm": "0x13B5",
    "samsung": "0x144D",
    "imagination": "0x1010",
    "google": "0x1AE0",
    "mediatek": "0x14C3",
    "unknown": "0xFFFF",
}


def _s(value: Any, default: str = "") -> str:
    if value is None:
        return default
    text = str(value).strip()
    return text if text else default


def _sdk(value: Any) -> int:
    try:
        return int(float(value))
    except (TypeError, ValueError):
        return 33


def _first(text: str, *needles: str) -> bool:
    lower = text.lower()
    return any(n in lower for n in needles)


def _soc_family(device: dict[str, Any]) -> tuple[str, str, str]:
    haystack = " ".join(
        _s(device.get(k)) for k in ("Brand", "Manufacturer", "Hardware", "Platform", "Board", "GLVendor", "GLRenderer")
    )
    renderer = _s(device.get("GLRenderer"), "Unknown GPU")
    if _first(haystack, "qcom", "qualcomm", "adreno", "snapdragon"):
        return "Qualcomm", "adreno", VENDOR_IDS["qualcomm"]
    if _first(haystack, "exynos", "xclipse", "samsung"):
        return "Samsung", "exynos", VENDOR_IDS["samsung"]
    if _first(haystack, "tensor", "google"):
        return "Google", "tensor", VENDOR_IDS["google"]
    if _first(haystack, "mediatek", "mtk", "dimensity", "helio", "mali"):
        return "MediaTek", "mali", VENDOR_IDS["mediatek"]
    if _first(renderer, "mali"):
        return "ARM", "mali", VENDOR_IDS["arm"]
    if _first(renderer, "powervr", "img"):
        return "Imagination", "powervr", VENDOR_IDS["imagination"]
    return _s(device.get("Manufacturer"), "Generic"), "generic", VENDOR_IDS["unknown"]


def _kernel_for_sdk(sdk: int) -> tuple[str, str]:
    if sdk >= 36:
        release = "6.6.0-android16-0-g0"
    elif sdk >= 34:
        release = "6.1.0-android14-0-g0"
    elif sdk == 33:
        release = "5.15.0-android13-0-g0"
    elif sdk == 32:
        release = "5.10.0-android12-0-g0"
    else:
        release = "5.4.0-android11-0-g0"
    return release, f"#1 SMP PREEMPT Android API {sdk} aarch64"


def _gl_version(renderer: str, sdk: int) -> str:
    version = "OpenGL ES 3.2"
    if _first(renderer, "adreno (tm) 8", "adreno 8", "xclipse"):
        version = "OpenGL ES 3.2"
    return f"{version} V@1.0"


def _sensor_map(manufacturer: str, family: str) -> dict[str, str]:
    if family == "adreno":
        base = "Qualcomm"
    elif family == "exynos":
        base = "Samsung"
    elif family == "tensor":
        base = "Google"
    elif family in {"mali", "generic"}:
        base = manufacturer or "Bosch"
    else:
        base = manufacturer or "Bosch"
    return {
        "accelerometer": base,
        "gyroscope": base,
        "magnetometer": "AKM" if family in {"adreno", "generic"} else base,
        "barometer": "Bosch",
        "proximity": base,
        "light": base,
    }


def _normalize_patch(value: Any) -> str:
    text = _s(value, "2025-01-05")
    match = re.search(r"(20\d{2})[-/.](\d{1,2})[-/.](\d{1,2})", text)
    if not match:
        return "2025-01-05"
    year, month, day = map(int, match.groups())
    return f"{year:04d}-{month:02d}-{day:02d}"


def _device_profile(raw: dict[str, Any]) -> dict[str, Any]:
    sdk = _sdk(raw.get("SDK"))
    manufacturer, family, vk_vendor = _soc_family(raw)
    model = _s(raw.get("Model"), _s(raw.get("Name"), "unknown"))
    code = _s(raw.get("Code"), _s(raw.get("Product"), model.lower().replace(" ", "_")))
    product = _s(raw.get("Product"), code)
    board = _s(raw.get("Board"), _s(raw.get("Platform"), code))
    renderer = _s(raw.get("GLRenderer"), "Mali-G78")
    digest = hashlib.sha256(json.dumps(raw, sort_keys=True).encode("utf-8")).hexdigest()
    soc_model = _s(raw.get("Platform"), board)
    kernel_release, kernel_version = _kernel_for_sdk(sdk)
    mode = "strict_match" if sdk == 33 else "downward_full" if sdk < 33 else "upward_safe"

    return {
        "brand": _s(raw.get("Brand"), manufacturer),
        "manufacturer": _s(raw.get("Manufacturer"), manufacturer),
        "model": model,
        "market_name": _s(raw.get("ShowModel"), _s(raw.get("Name"), model)),
        "name": _s(raw.get("Name"), model),
        "device": code,
        "product": product,
        "board": board,
        "hardware": _s(raw.get("Hardware"), "qcom" if family == "adreno" else family),
        "platform": _s(raw.get("Platform"), board),
        "soc_manufacturer": manufacturer,
        "soc_model": soc_model,
        "soc_id": f"0x{digest[:8]}",
        "bootloader": _s(raw.get("Bootloader")),
        "baseband": _s(raw.get("Baseband")),
        "release": _s(raw.get("Release"), str(sdk - 20)),
        "sdk": sdk,
        "first_api_level": sdk,
        "security_patch": _normalize_patch(raw.get("SecurityPath")),
        "build_id": _s(raw.get("BuildId")),
        "display_id": _s(raw.get("BuildDisplayId")),
        "incremental": _s(raw.get("BuildIncremental")),
        "description": _s(raw.get("BuildDescription")),
        "flavor": _s(raw.get("BuildFlavor")),
        "host": _s(raw.get("BuildHost"), "darklor-build"),
        "date": _s(raw.get("BuildDate")),
        "date_utc": _s(raw.get("BuildDateUtc")),
        "fingerprint": _s(raw.get("Fingerprint")),
        "cpu_hardware": f"{manufacturer} {soc_model}".strip(),
        "cpu_model_name": f"{manufacturer} {soc_model} ({board})".strip(),
        "cpu_abi_features": "arm64-v8a neon aes pmull sha1 sha2 crc32",
        "kernel_release": kernel_release,
        "kernel_version": kernel_version,
        "gl_vendor": _s(raw.get("GLVendor"), manufacturer),
        "gl_renderer": renderer,
        "gl_version": _gl_version(renderer, sdk),
        "vk_vendor_id": vk_vendor,
        "vk_device_id": f"0x{int(digest[8:14], 16):04x}",
        "vk_device_name": renderer,
        "sensor_vendor_map": _sensor_map(manufacturer, family),
        "default_sdk_spoof_mode": mode,
    }


def _carrier(raw: dict[str, Any]) -> dict[str, Any]:
    attr = raw.get("carrier_attribute") or {}
    mcc = _s(attr.get("mcc"))
    mnc = _s(attr.get("mnc"))
    return {
        "country_code": _s(raw.get("country_code")),
        "country_name": _s(raw.get("country_name")),
        "country_iso": _s(raw.get("country_iso")),
        "carrier_name": _s(raw.get("carrier_name")),
        "mcc": mcc,
        "mnc": mnc,
        "operator_numeric": f"{mcc}{mnc}" if mcc and mnc else "",
    }


def build_catalogs(michanger_device_json: Path, michanger_carriers: Path, out_dir: Path) -> None:
    devices_raw = json.loads(michanger_device_json.read_text(encoding="utf-8"))
    carriers_raw = json.loads(michanger_carriers.read_text(encoding="utf-8"))
    if not isinstance(devices_raw, list) or not isinstance(carriers_raw, list):
        raise TypeError("MiChanger catalogs must be JSON arrays")

    devices = [_device_profile(d) for d in devices_raw]
    carriers = [_carrier(c) for c in carriers_raw]
    out_dir.mkdir(parents=True, exist_ok=True)
    (out_dir / "device-profiles.json").write_text(
        json.dumps(devices, ensure_ascii=False, indent=2, sort_keys=True) + "\n", encoding="utf-8"
    )
    (out_dir / "carriers.json").write_text(
        json.dumps(carriers, ensure_ascii=False, indent=2, sort_keys=True) + "\n", encoding="utf-8"
    )


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("michanger_device_json", type=Path)
    parser.add_argument("michanger_carriers", type=Path)
    parser.add_argument("out_dir", type=Path)
    args = parser.parse_args()
    build_catalogs(args.michanger_device_json, args.michanger_carriers, args.out_dir)


if __name__ == "__main__":
    main()
