#!/usr/bin/env python3
"""
Safe in-place Samsung Galaxy S9+ (Exynos 9810 / SM-G965N / star2lte) `up_param` boot logo patcher.

Samsung's `up_param` partition is a POSIX ustar TAR archive containing sboot JPEG assets
(`logo.jpg`, `downloading.jpg`, `charging.jpg`, `warning.jpg`, `svb_orange.jpg`, `lpm_*.jpg`, ...).

NEVER flash a fabricated `up_param.bin` missing stock assets — Download Mode and offline charging
graphics live inside the same partition. This tool reads your device's stock `up_param.bin`
(or extracts `up_param.bin` from a stock Samsung `BL_*.tar[.md5]`), preserves EVERY stock member
untouched, replaces ONLY `logo.jpg` (and optionally `svb_orange.jpg` if present), verifies
baseline JPEG (SOF0) and partition size cap (<= 8 MiB), and outputs:
  - `up_param.bin`                       (raw partition image for Heimdall `--UP_PARAM` or Recovery `dd`)
  - `BL_DarkLor_BootLogo_star2lte.tar`   (Odin3 flashable ustar TAR — load in BL or AP slot)
"""
from __future__ import annotations

import argparse
import io
import pathlib
import tarfile

MAX_UP_PARAM_BYTES = 8 * 1024 * 1024  # Samsung Exynos 9810 star2lte up_param partition is 8 MiB


def validate_sboot_jpeg(jpeg_path: pathlib.Path) -> bytes:
    raw = jpeg_path.read_bytes()
    if not raw.startswith(b"\xff\xd8") or not raw.endswith(b"\xff\xd9"):
        raise ValueError(f"{jpeg_path} is not a valid JPEG (missing SOI/EOI markers)")
    if b"\xff\xc2" in raw:
        raise ValueError(f"{jpeg_path} is progressive JPEG (SOF2) — Exynos sboot requires baseline SOF0")
    if b"\xff\xc0" not in raw:
        raise ValueError(f"{jpeg_path} missing baseline SOF0 marker")
    if len(raw) > 1024 * 1024:
        raise ValueError(f"{jpeg_path} is {len(raw)} B (> 1 MiB); keep logo.jpg compact for sboot RAM")
    return raw


def extract_stock_up_param_bytes(src_path: pathlib.Path) -> bytes:
    """Accepts either a raw `up_param.bin` tar or a Samsung `BL_*.tar` / `BL_*.tar.md5` containing `up_param.bin`."""
    raw = src_path.read_bytes()
    # Check if src_path is an outer Samsung BL tar containing `up_param.bin` (or `up_param.bin.lz4`).
    try:
        with tarfile.open(fileobj=io.BytesIO(raw), mode="r:*") as tf:
            names = tf.getnames()
            if "up_param.bin" in names:
                m = tf.getmember("up_param.bin")
                f = tf.extractfile(m)
                if f is None:
                    raise ValueError("up_param.bin entry in BL tar is empty")
                return f.read()
            if any(n.endswith(".jpg") for n in names):
                return raw
            if "up_param.bin.lz4" in names:
                raise ValueError(
                    "Found up_param.bin.lz4 inside BL tar. Decompress first (`lz4 -d up_param.bin.lz4 up_param.bin`) "
                    "and pass the decompressed up_param.bin."
                )
    except tarfile.TarError as exc:
        raise ValueError(f"{src_path} is not a valid Samsung up_param ustar tar archive: {exc}") from exc
    raise ValueError(f"{src_path} does not contain up_param.bin or *.jpg splash entries")


def patch_up_param(
    stock_up_param: pathlib.Path,
    logo_jpg: pathlib.Path,
    out_dir: pathlib.Path,
    *,
    svb_orange_jpg: pathlib.Path | None = None,
) -> tuple[pathlib.Path, pathlib.Path, list[str]]:
    logo_bytes = validate_sboot_jpeg(logo_jpg)
    svb_bytes = validate_sboot_jpeg(svb_orange_jpg) if svb_orange_jpg and svb_orange_jpg.is_file() else None

    stock_bytes = extract_stock_up_param_bytes(stock_up_param)
    replacements: dict[str, bytes] = {"logo.jpg": logo_bytes}
    if svb_bytes is not None:
        replacements["svb_orange.jpg"] = svb_bytes

    out_buf = io.BytesIO()
    replaced: list[str] = []
    preserved_count = 0

    with tarfile.open(fileobj=io.BytesIO(stock_bytes), mode="r:") as src_tf:
        with tarfile.open(fileobj=out_buf, mode="w:", format=tarfile.USTAR_FORMAT) as dst_tf:
            for member in src_tf.getmembers():
                base = pathlib.PurePosixPath(member.name).name
                if member.isfile() and base in replacements:
                    payload = replacements[base]
                    new_info = tarfile.TarInfo(name=member.name)
                    new_info.size = len(payload)
                    new_info.mode = member.mode or 0o644
                    new_info.uid = member.uid
                    new_info.gid = member.gid
                    new_info.mtime = member.mtime
                    dst_tf.addfile(new_info, io.BytesIO(payload))
                    replaced.append(f"{member.name} ({len(payload)} B)")
                elif member.isfile():
                    f = src_tf.extractfile(member)
                    data = f.read() if f is not None else b""
                    new_info = tarfile.TarInfo(name=member.name)
                    new_info.size = len(data)
                    new_info.mode = member.mode
                    new_info.uid = member.uid
                    new_info.gid = member.gid
                    new_info.mtime = member.mtime
                    dst_tf.addfile(new_info, io.BytesIO(data))
                    preserved_count += 1
                else:
                    dst_tf.addfile(member)

    if not any("logo.jpg" in r for r in replaced):
        raise ValueError("Stock up_param did not contain logo.jpg — refusing to emit invalid up_param.bin")

    patched_bytes = out_buf.getvalue()
    if len(patched_bytes) > MAX_UP_PARAM_BYTES:
        raise ValueError(
            f"Patched up_param.bin ({len(patched_bytes)} B) exceeds 8 MiB Exynos 9810 partition limit!"
        )

    out_dir.mkdir(parents=True, exist_ok=True)
    bin_path = out_dir / "up_param.bin"
    bin_path.write_bytes(patched_bytes)

    odin_tar_path = out_dir / "BL_DarkLor_BootLogo_star2lte.tar"
    with tarfile.open(odin_tar_path, mode="w:", format=tarfile.USTAR_FORMAT) as otf:
        info = tarfile.TarInfo(name="up_param.bin")
        info.size = len(patched_bytes)
        info.mode = 0o644
        otf.addfile(info, io.BytesIO(patched_bytes))

    print(
        f"Patched up_param.bin ({len(patched_bytes)} B / {MAX_UP_PARAM_BYTES} B max): "
        f"replaced {', '.join(replaced)}, preserved {preserved_count} stock assets."
    )
    print(f"Odin3 archive ready: {odin_tar_path}")
    return bin_path, odin_tar_path, replaced


def main() -> int:
    repo_root = pathlib.Path(__file__).resolve().parents[2]
    default_logo = repo_root / "rom" / "vendor" / "darklor" / "branding" / "up_param" / "logo.jpg"
    default_svb = repo_root / "rom" / "vendor" / "darklor" / "branding" / "up_param" / "svb_orange.jpg"

    ap = argparse.ArgumentParser(description="Patch Samsung Galaxy S9+ stock up_param.bin with DarkLor boot logo.")
    ap.add_argument("--stock", type=pathlib.Path, required=True, help="Path to stock up_param.bin or BL_*.tar[.md5]")
    ap.add_argument("--logo", type=pathlib.Path, default=default_logo, help="Path to DarkLor baseline logo.jpg")
    ap.add_argument("--svb-orange", type=pathlib.Path, default=default_svb, help="Optional svb_orange.jpg replacement")
    ap.add_argument("--no-svb", action="store_true", help="Do not replace svb_orange.jpg even if present")
    ap.add_argument("--out-dir", type=pathlib.Path, default=repo_root / "out" / "bootlogo")
    args = ap.parse_args()

    patch_up_param(
        args.stock,
        args.logo,
        args.out_dir,
        svb_orange_jpg=None if args.no_svb else args.svb_orange,
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
