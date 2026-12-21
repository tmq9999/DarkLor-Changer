from __future__ import annotations

import io
import pathlib
import sys
import tarfile
import tempfile
import zipfile
from PIL import Image

ROM_ROOT = pathlib.Path(__file__).resolve().parents[1]
BRANDING_DIR = ROM_ROOT / "vendor" / "darklor" / "branding"
SCRIPTS_DIR = ROM_ROOT / "scripts"
sys.path.insert(0, str(SCRIPTS_DIR))

import patch_up_param


def test_up_param_jpegs_are_exynos9810_sboot_safe():
    for name in ("logo.jpg", "svb_orange.jpg"):
        p = BRANDING_DIR / "up_param" / name
        assert p.is_file(), f"Missing {p}"
        raw = p.read_bytes()
        assert raw.startswith(b"\xff\xd8") and raw.endswith(b"\xff\xd9")
        assert b"\xff\xc0" in raw, f"{name} missing baseline SOF0 marker"
        assert b"\xff\xc2" not in raw, f"{name} must not be progressive (SOF2)"
        assert len(raw) < 1024 * 1024, f"{name} too large for sboot: {len(raw)}"
        with Image.open(io.BytesIO(raw)) as im:
            assert im.size == (1440, 2960)
            assert im.mode == "RGB"


def test_bootanimation_zip_is_uncompressed_and_valid():
    zp = BRANDING_DIR / "bootanimation.zip"
    assert zp.is_file(), f"Missing {zp}"
    with zipfile.ZipFile(zp, "r") as zf:
        infos = zf.infolist()
        assert len(infos) >= 50
        for info in infos:
            assert info.compress_type == zipfile.ZIP_STORED, f"{info.filename} must be ZIP_STORED"
        desc_raw = zf.read("desc.txt")
        assert b"\r" not in desc_raw, "desc.txt must use Unix LF line endings"
        lines = desc_raw.decode("ascii").strip().splitlines()
        assert lines[0] == "1440 2960 30"
        assert "p 1 0 part0" in lines
        assert "p 0 0 part1" in lines
        names = set(zf.namelist())
        assert "part0/000.png" in names
        assert "part1/000.png" in names


def test_wallpaper_overlay_covers_all_lineage_density_buckets():
    ov = BRANDING_DIR / "wallpaper-overlay"
    bp = (ov / "Android.bp").read_text(encoding="utf-8")
    assert 'name: "DarkLorWallpaperOverlay"' in bp
    assert "system_ext_specific: true" in bp

    manifest = (ov / "AndroidManifest.xml").read_text(encoding="utf-8")
    assert 'android:targetPackage="android"' in manifest
    assert 'android:isStatic="true"' in manifest
    assert 'android:priority="999"' in manifest

    for bucket in (
        "drawable-nodpi",
        "drawable-xxxhdpi",
        "drawable-xxhdpi",
        "drawable-xhdpi",
        "drawable-hdpi",
        "drawable-sw600dp-nodpi",
        "drawable-sw720dp-nodpi",
    ):
        wp = ov / "res" / bucket / "default_wallpaper.png"
        assert wp.is_file(), f"Missing wallpaper bucket {bucket}"
        with Image.open(wp) as im:
            assert im.width >= 540 and im.height >= 1110


def test_darklor_mk_wires_bootanimation_and_wallpaper_overlay():
    mk = (ROM_ROOT / "vendor" / "darklor" / "darklor.mk").read_text(encoding="utf-8")
    assert "TARGET_BOOTANIMATION := vendor/darklor/branding/bootanimation.zip" in mk
    assert "DarkLorWallpaperOverlay" in mk


def test_patch_up_param_preserves_stock_assets_and_emits_odin_tar():
    with tempfile.TemporaryDirectory() as td:
        tmp = pathlib.Path(td)
        stock_bin = tmp / "up_param.bin"
        dummy_downloading = b"\xff\xd8DOWNLOADING_STOCK\xff\xd9"
        dummy_charging = b"\xff\xd8CHARGING_STOCK\xff\xd9"
        dummy_old_logo = b"\xff\xd8OLD_SAMSUNG_LOGO\xff\xd9"
        dummy_old_svb = b"\xff\xd8OLD_SVB_ORANGE\xff\xd9"

        with tarfile.open(stock_bin, "w:", format=tarfile.USTAR_FORMAT) as tf:
            for fname, data in (
                ("logo.jpg", dummy_old_logo),
                ("svb_orange.jpg", dummy_old_svb),
                ("downloading.jpg", dummy_downloading),
                ("charging.jpg", dummy_charging),
            ):
                ti = tarfile.TarInfo(name=fname)
                ti.size = len(data)
                ti.mode = 0o644
                tf.addfile(ti, io.BytesIO(data))

        out_dir = tmp / "out"
        bin_path, odin_tar, replaced = patch_up_param.patch_up_param(
            stock_bin,
            BRANDING_DIR / "up_param" / "logo.jpg",
            out_dir,
            svb_orange_jpg=BRANDING_DIR / "up_param" / "svb_orange.jpg",
        )
        assert bin_path.is_file()
        assert odin_tar.is_file()
        assert len(replaced) == 2

        with tarfile.open(bin_path, "r:") as tf:
            members = {m.name: tf.extractfile(m).read() for m in tf.getmembers() if m.isfile()}
            assert members["downloading.jpg"] == dummy_downloading
            assert members["charging.jpg"] == dummy_charging
            assert members["logo.jpg"] == (BRANDING_DIR / "up_param" / "logo.jpg").read_bytes()
            assert members["svb_orange.jpg"] == (BRANDING_DIR / "up_param" / "svb_orange.jpg").read_bytes()

        with tarfile.open(odin_tar, "r:") as otf:
            assert otf.getnames() == ["up_param.bin"]
            assert otf.extractfile("up_param.bin").read() == bin_path.read_bytes()
