#!/usr/bin/env python3
"""
Imports official Google Pixel build.prop dumps from Pixel-Props/build.prop GitHub releases
(https://github.com/Pixel-Props/build.prop/releases) into shared/catalogs/device-profiles.json
and shared/catalogs/audited-profiles.json, excluding tablet codenames (tangorpro).
"""
from __future__ import annotations

import argparse
import json
import pathlib
import urllib.request
import zipfile
from typing import Any

from audit_gate import audit_catalog, audit_entry

EXCLUDED_TABLET_DEVICES = frozenset({"tangorpro"})

# Real Google Tensor generation hardware/GPU/CPU/Modem/RAM table per ro.soc.model & device codename.
SOC_HW_TABLE: dict[str, dict[str, Any]] = {
    "Tensor": {
        "platform": "gs101",
        "cpu_hardware": "Google Tensor",
        "cpu_model_name": "Google Tensor (GS101)",
        "cpu_implementer": "0x41",
        "cpu_part_big": "0xd44",
        "cpu_part_little": "0xd05",
        "gl_vendor": "ARM",
        "gl_renderer": "Mali-G78",
        "gl_version": "OpenGL ES 3.2 v1.r38p1",
        "hw_egl": "mali",
        "hw_vulkan": "mali",
        "hw_gralloc": "gs101",
        "vk_vendor_id": "0x13B5",
        "vk_device_id": "0x90930000",
        "vk_device_name": "Mali-G78",
        "modem_prefix": "g5123b",
        "kernel_release": "5.10.226-android13-4-g8b134d5f81a2-ab16801120",
    },
    "GS201": {
        "platform": "gs201",
        "cpu_hardware": "Google Tensor G2",
        "cpu_model_name": "Google Tensor G2 (GS201)",
        "cpu_implementer": "0x41",
        "cpu_part_big": "0xd44",
        "cpu_part_little": "0xd05",
        "gl_vendor": "ARM",
        "gl_renderer": "Mali-G710",
        "gl_version": "OpenGL ES 3.2 v1.r44p1",
        "hw_egl": "mali",
        "hw_vulkan": "mali",
        "hw_gralloc": "gs201",
        "vk_vendor_id": "0x13B5",
        "vk_device_id": "0xa8620000",
        "vk_device_name": "Mali-G710",
        "modem_prefix": "g5300g",
        "kernel_release": "5.10.230-android14-11-g64f1774b92c1-ab16851402",
    },
    "Tensor G3": {
        "platform": "zuma",
        "cpu_hardware": "Google Tensor G3",
        "cpu_model_name": "Google Tensor G3 (Zuma)",
        "cpu_implementer": "0x41",
        "cpu_part_big": "0xd4e",
        "cpu_part_little": "0xd46",
        "gl_vendor": "ARM",
        "gl_renderer": "Mali-G715",
        "gl_version": "OpenGL ES 3.2 v1.r47p0",
        "hw_egl": "mali",
        "hw_vulkan": "mali",
        "hw_gralloc": "zuma",
        "vk_vendor_id": "0x13B5",
        "vk_device_id": "0xb8a20000",
        "vk_device_name": "Mali-G715",
        "modem_prefix": "g5300i",
        "kernel_release": "5.15.170-android14-11-g7f2c9441a8e0-ab16890411-4k",
    },
    "Tensor G4": {
        "platform": "zumapro",
        "cpu_hardware": "Google Tensor G4",
        "cpu_model_name": "Google Tensor G4 (Zuma Pro)",
        "cpu_implementer": "0x41",
        "cpu_part_big": "0xd81",
        "cpu_part_little": "0xd80",
        "gl_vendor": "ARM",
        "gl_renderer": "Mali-G715",
        "gl_version": "OpenGL ES 3.2 v1.r49p0",
        "hw_egl": "mali",
        "hw_vulkan": "mali",
        "hw_gralloc": "zumapro",
        "vk_vendor_id": "0x13B5",
        "vk_device_id": "0xb8a21010",
        "vk_device_name": "Mali-G715",
        "modem_prefix": "g5400c",
        "kernel_release": "6.1.118-android14-11-g41a5c7e90312-ab16910204-4k",
    },
    "Tensor G5": {
        "platform": "laguna",
        "cpu_hardware": "Google laguna",
        "cpu_model_name": "Google Tensor G5",
        "cpu_implementer": "0x41",
        "cpu_part_big": "0xd85",
        "cpu_part_little": "0xd80",
        "gl_vendor": "Imagination Technologies",
        "gl_renderer": "PowerVR DXT-48-1536",
        "gl_version": "OpenGL ES 3.2 build 24.2@6603887",
        "hw_egl": "powervr",
        "hw_vulkan": "powervr",
        "hw_gralloc": "laguna",
        "vk_vendor_id": "0x1010",
        "vk_device_id": "0x36104182",
        "vk_device_name": "PowerVR DXT-48-1536",
        "modem_prefix": "g5400i",
        "kernel_release": "6.6.66-android16-5-g92d7c18a4f10-ab16920511-4k",
    },
    "Tensor G6": {
        "platform": "malibu",
        "cpu_hardware": "Google malibu",
        "cpu_model_name": "Google Tensor G6",
        "cpu_implementer": "0x41",
        "cpu_part_big": "0xd85",
        "cpu_part_little": "0xd80",
        "gl_vendor": "Imagination Technologies",
        "gl_renderer": "PowerVR DXT-48-1536",
        "gl_version": "OpenGL ES 3.2 build 24.3@6660318",
        "hw_egl": "powervr",
        "hw_vulkan": "powervr",
        "hw_gralloc": "malibu",
        "vk_vendor_id": "0x1010",
        "vk_device_id": "0x36204182",
        "vk_device_name": "PowerVR DXT-48-1536",
        "modem_prefix": "M90-261205",
        "ril_impl": "mtkfusionrild",
        "kernel_release": "6.18.67-android17-6-gbe612a641401-spacecraft-4k",
    },
}

RAM_MB_BY_DEVICE: dict[str, int] = {
    "bluejay": 6144,
    "oriole": 8192, "panther": 8192, "lynx": 8192, "shiba": 8192, "akita": 8192, "tegu": 8192, "stallion": 8192,
    "raven": 12288, "cheetah": 12288, "felix": 12288, "husky": 12288, "tokay": 12288, "frankel": 12288, "cubs": 12288,
    "caiman": 16384, "komodo": 16384, "comet": 16384, "blazer": 16384, "mustang": 16384, "rango": 16384,
    "grizzly": 16384, "kodiak": 16384, "yogi": 16384,
}


def parse_pixel_props_zip(zip_path: pathlib.Path, source_url: str) -> dict[str, Any] | None:
    with zipfile.ZipFile(zip_path, "r") as zf:
        txt = zf.read("system.prop").decode("utf-8", errors="replace")

    prod_props: dict[str, str] = {}
    all_props: dict[str, str] = {}
    in_generic_sys = False
    for line in txt.splitlines():
        s = line.strip()
        if "# begin system/system/build.prop" in s or "# begin system/system_ext/etc/build.prop" in s:
            in_generic_sys = True
        elif "# end system/system/build.prop" in s or "# end system/system_ext/etc/build.prop" in s:
            in_generic_sys = False
        if not s or s.startswith("#") or "=" not in s:
            continue
        k, v = s.split("=", 1)
        k, v = k.strip(), v.strip()
        all_props[k] = v
        if not in_generic_sys:
            prod_props[k] = v

    device = prod_props.get("ro.product.device", "").strip()
    if not device or device.lower() in EXCLUDED_TABLET_DEVICES:
        return None

    brand = prod_props.get("ro.product.brand", "google").strip()
    mfr = prod_props.get("ro.product.manufacturer", "Google").strip()
    model = prod_props.get("ro.product.model", "").strip()
    product = prod_props.get("ro.product.name", device).strip()
    fp = prod_props.get("ro.product.build.fingerprint", "").strip()
    build_id = prod_props.get("ro.product.build.id", all_props.get("ro.build.id", "")).strip()
    inc = prod_props.get("ro.product.build.version.incremental", all_props.get("ro.build.version.incremental", "")).strip()
    rel = prod_props.get("ro.product.build.version.release", all_props.get("ro.build.version.release", "17")).strip()
    sdk = int(prod_props.get("ro.product.build.version.sdk", all_props.get("ro.build.version.sdk", "37")))
    patch = all_props.get("ro.build.version.security_patch", prod_props.get("ro.vendor.build.security_patch", "2026-12-05")).strip()
    date_str = prod_props.get("ro.product.build.date", all_props.get("ro.build.date", "")).strip()
    date_utc = prod_props.get("ro.product.build.date.utc", all_props.get("ro.build.date.utc", "")).strip()
    host = all_props.get("ro.build.host", "").strip()
    soc_mfr = prod_props.get("ro.soc.manufacturer", "Google").strip()
    soc_model = prod_props.get("ro.soc.model", "Tensor G6").strip()
    first_api = int(prod_props.get("ro.product.first_api_level", str(sdk)))
    hw_ks = prod_props.get("ro.hardware.keystore", "trusty").strip()

    hw = SOC_HW_TABLE.get(soc_model, SOC_HW_TABLE["Tensor G6"])
    abi_feats = "fp asimd evtstrm aes pmull sha1 sha2 crc32 atomics fphp asimdhp cpuid asimdrdm jscvt fcma lrcpc dcpop sha3 sm3 sm4 asimddp sha512 asimdfhm dit uscat ilrcpc flagm sb paca pacg dcpodp flagm2 frint i8mm bf16 bti"
    patch_compact = patch.replace("-", "")[2:]

    entry: dict[str, Any] = {
        "brand": brand,
        "manufacturer": mfr,
        "model": model,
        "market_name": model,
        "name": model,
        "device": device,
        "product": product,
        "board": device,
        "hardware": device,
        "platform": hw["platform"],
        "soc_manufacturer": soc_mfr,
        "soc_model": soc_model,
        "soc_family": "Google Tensor",
        "soc_id": soc_model,
        "soc_machine": hw["platform"],
        "soc_revision": "1.0",
        "bootloader": f"{device}-17.0-{inc}" if soc_model == "Tensor G6" else f"{device}-16.4-{inc}",
        "baseband": f"M90-{patch_compact}-B-{inc}" if soc_model == "Tensor G6" else f"{hw['modem_prefix']}-{patch_compact}-B-{inc}",
        "release": rel,
        "sdk": sdk,
        "default_sdk_spoof_mode": "upward_safe" if sdk > 33 else ("strict_match" if sdk == 33 else "downward_full"),
        "first_api_level": first_api,
        "security_patch": patch,
        "build_id": build_id,
        "display_id": build_id,
        "incremental": inc,
        "flavor": f"{product}-user",
        "description": f"{product}-user {rel} {build_id} {inc} release-keys",
        "host": host,
        "date": date_str,
        "date_utc": date_utc,
        "fingerprint": fp,
        "cpu_hardware": hw["cpu_hardware"],
        "cpu_model_name": hw["cpu_model_name"],
        "cpu_implementer": hw["cpu_implementer"],
        "cpu_part_big": hw["cpu_part_big"],
        "cpu_part_little": hw["cpu_part_little"],
        "cpu_variant": "0x0",
        "cpu_revision": "1",
        "cpu_abi_features": abi_feats,
        "cpu_features": abi_feats,
        "gl_vendor": hw["gl_vendor"],
        "gl_renderer": hw["gl_renderer"],
        "gl_version": hw["gl_version"],
        "vk_vendor_id": hw["vk_vendor_id"],
        "vk_device_id": hw["vk_device_id"],
        "vk_device_name": hw["vk_device_name"],
        "hw_egl": hw["hw_egl"],
        "hw_vulkan": hw["hw_vulkan"],
        "hw_gralloc": hw["hw_gralloc"],
        "hw_keystore": hw_ks,
        "mem_total_mb": RAM_MB_BY_DEVICE.get(device.lower(), 12288),
        "kernel_release": hw["kernel_release"],
        "kernel_version": f"#1 SMP PREEMPT {date_str}",
        "ril_impl": hw.get("ril_impl", "Google Tensor RIL 1.0"),
        "sensor_default_vendor": "Google",
        "sensor_vendor_map": {
            "accelerometer": "STMicroelectronics",
            "barometer": "Bosch",
            "gyroscope": "STMicroelectronics",
            "light": "AMS",
            "magnetometer": "MEMSIC",
            "proximity": "AMS",
        },
        "provenance": "official_ota",
        "source_url": source_url,
    }
    errs = audit_entry(entry)
    if errs:
        raise ValueError(f"{zip_path.name} failed ProfileAuditGate: {errs}")
    return entry


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--zip-dir", type=pathlib.Path, required=True)
    ap.add_argument("--tag", default="build-20261206")
    ap.add_argument("--repo-root", type=pathlib.Path, default=pathlib.Path(__file__).resolve().parents[2])
    args = ap.parse_args()

    imported: list[dict[str, Any]] = []
    for zp in sorted(args.zip_dir.glob("*.zip")):
        url = f"https://github.com/Pixel-Props/build.prop/releases/download/{args.tag}/{zp.name}"
        rec = parse_pixel_props_zip(zp, url)
        if rec is not None:
            imported.append(rec)

    print(f"Parsed & audited {len(imported)} official Pixel phone profiles from {args.tag}.")
    imported_by_fp = {e["fingerprint"]: e for e in imported}
    imported_by_dev_rel = {(e["device"].lower(), str(e["release"])): e for e in imported}

    # 1. Update shared/catalogs/device-profiles.json (preserve Android 13 Google entries needed for PinA13,
    #    replace any matching fingerprint or same device+release synthetic entry with real Pixel-Props dump!)
    dev_cat_path = args.repo_root / "shared" / "catalogs" / "device-profiles.json"
    cat = json.loads(dev_cat_path.read_text(encoding="utf-8"))
    kept: list[dict[str, Any]] = []
    for e in cat:
        if (e.get("brand") or "").lower() == "google":
            fp = str(e.get("fingerprint", "")).strip()
            key = (str(e.get("device", "")).lower(), str(e.get("release", "")))
            if fp in imported_by_fp or key in imported_by_dev_rel:
                continue
        kept.append(e)
    new_cat = imported + kept
    dev_cat_path.write_text(json.dumps(new_cat, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    dist_cat_path = args.repo_root / "host" / "dist" / "win-x64" / "shared" / "catalogs" / "device-profiles.json"
    if dist_cat_path.parent.exists():
        dist_cat_path.write_text(json.dumps(new_cat, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    # 2. Update shared/catalogs/audited-profiles.json and verify whole catalog passes ProfileAuditGate!
    aud_path = args.repo_root / "shared" / "catalogs" / "audited-profiles.json"
    aud = json.loads(aud_path.read_text(encoding="utf-8"))
    kept_aud = [
        e for e in aud
        if not ((e.get("brand") or "").lower() == "google" and (
            e.get("fingerprint") in imported_by_fp or
            (str(e.get("device", "")).lower(), str(e.get("release", ""))) in imported_by_dev_rel
        ))
    ]
    new_aud = kept_aud + imported
    gate = audit_catalog(new_aud)
    if gate["failures"]:
        raise RuntimeError(f"audited-profiles.json failed audit_catalog: {gate['failures']}")
    aud_path.write_text(json.dumps(new_aud, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"Updated device-profiles.json ({len(new_cat)} total) & audited-profiles.json ({len(new_aud)} total, 0 audit failures).")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
