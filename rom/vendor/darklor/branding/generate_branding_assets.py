#!/usr/bin/env python3
"""
Deterministic branding asset generator for DarkLor LineageOS 20 (star2lte / SM-G965N).

Reads source artwork from repo-root `img/` and generates:
  1. Samsung Galaxy S9+ bootloader splash JPEGs (`up_param/logo.jpg`, `up_param/svb_orange.jpg`)
     — strict Exynos 9810 sboot format: 1440x2960, baseline SOF0 (non-progressive), RGB 4:2:0, no EXIF/ICC.
  2. LineageOS Android boot animation (`bootanimation.zip`)
     — ZIP_STORED (level 0), Unix LF `desc.txt`, 1440x2960 target @ 30fps (720x1480 crisp frames):
       part0: smooth intro ease-in (30 frames)
       part1: seamless breathing halo + cyan glint sweep + 3-node pulse loop (48 frames)
       part2: clean exit transition (10 frames)
  3. Default system wallpaper static RRO drawables (`wallpaper-overlay/res/drawable-*/default_wallpaper.png`)
     covering all LineageOS density buckets (`xxxhdpi`, `xxhdpi`, `xhdpi`, `hdpi`, `nodpi`, `sw600dp-nodpi`, `sw720dp-nodpi`).
"""
from __future__ import annotations

import argparse
import io
import math
import pathlib
import zipfile
from PIL import Image, ImageChops, ImageDraw, ImageEnhance, ImageFilter

BG_DEEP = (2, 9, 22)        # #020916 — matches Wallpage.png midnight navy
CYAN_GLOW = (0, 229, 255)   # #00E5FF — matches DarkLor emblem cyan
CYAN_CORE = (180, 248, 255)


def ease_out_cubic(t: float) -> float:
    t = max(0.0, min(1.0, t))
    return 1.0 - (1.0 - t) ** 3


def trim_alpha(im: Image.Image) -> Image.Image:
    bbox = im.getbbox()
    return im.crop(bbox) if bbox else im


def make_radial_glow(size: int, color: tuple[int, int, int], max_alpha: int) -> Image.Image:
    glow = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    px = glow.load()
    half = size / 2.0
    r, g, b = color
    for y in range(size):
        dy = (y + 0.5 - half) / half
        dy2 = dy * dy
        for x in range(size):
            dx = (x + 0.5 - half) / half
            d = math.sqrt(dx * dx + dy2)
            if d < 1.0:
                falloff = (1.0 - d) ** 2.4
                px[x, y] = (r, g, b, int(max_alpha * falloff))
    return glow


def draw_lineage_3node_bar(
    canvas: Image.Image,
    cx: int,
    cy: int,
    bar_half_w: int,
    scale: float,
    alpha: float,
    pulse: float = 0.5,
) -> None:
    if alpha <= 0.01:
        return
    overlay = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
    draw = ImageDraw.Draw(overlay)

    a_line = int(210 * alpha)
    a_glow = int((110 + 95 * pulse) * alpha)
    node_gap = int(42 * scale)
    r_center = max(4, int(14 * scale))
    r_side = max(3, int(9 * scale))
    stroke = max(2, int(3.5 * scale))

    # Left and right fading horizontal energy beams
    beam_start = node_gap + r_side + int(18 * scale)
    beam_end = max(beam_start + 10, bar_half_w)
    steps = 16
    for i in range(steps):
        t0 = i / steps
        t1 = (i + 1) / steps
        seg_a = int(a_line * (1.0 - t0) ** 1.6)
        if seg_a <= 2:
            continue
        x0 = int(beam_start + (beam_end - beam_start) * t0)
        x1 = int(beam_start + (beam_end - beam_start) * t1)
        draw.line([(cx - x0, cy), (cx - x1, cy)], fill=(0, 229, 255, seg_a), width=max(1, int(2.5 * scale)))
        draw.line([(cx + x0, cy), (cx + x1, cy)], fill=(0, 229, 255, seg_a), width=max(1, int(2.5 * scale)))

    # Connecting stems between center node and side nodes
    draw.line([(cx - node_gap + r_side, cy), (cx - r_center, cy)], fill=(0, 229, 255, a_line), width=stroke)
    draw.line([(cx + r_center, cy), (cx + node_gap - r_side, cy)], fill=(0, 229, 255, a_line), width=stroke)

    # Outer cyan aura on center node
    glow_r = int(r_center * (2.2 + 0.5 * pulse))
    draw.ellipse([cx - glow_r, cy - glow_r, cx + glow_r, cy + glow_r], fill=(0, 229, 255, a_glow // 3))

    # Side circles
    for sx in (cx - node_gap, cx + node_gap):
        draw.ellipse([sx - r_side, cy - r_side, sx + r_side, cy + r_side], fill=(2, 16, 36, int(240 * alpha)), outline=(0, 229, 255, a_line), width=stroke)

    # Center circle + bright core
    draw.ellipse([cx - r_center, cy - r_center, cx + r_center, cy + r_center], fill=(2, 16, 36, int(245 * alpha)), outline=(0, 229, 255, int(255 * alpha)), width=stroke)
    core_r = max(2, int(r_center * (0.42 + 0.14 * pulse)))
    draw.ellipse([cx - core_r, cy - core_r, cx + core_r, cy + core_r], fill=(215, 252, 255, int(255 * alpha)))

    blurred = overlay.filter(ImageFilter.GaussianBlur(radius=max(1.5, 4.0 * scale)))
    canvas.alpha_composite(blurred)
    canvas.alpha_composite(overlay)


def apply_shimmer_to_wordmark(wordmark: Image.Image, sweep_t: float, strength: float = 0.65) -> Image.Image:
    """Applies a clean diagonal cyan light glint sweeping left-to-right across the RGBA wordmark."""
    w, h = wordmark.size
    alpha = wordmark.getchannel("A")
    band = Image.new("L", (w, h), 0)
    draw = ImageDraw.Draw(band)
    band_w = max(24, int(w * 0.16))
    center_x = int(-band_w + (w + 2 * band_w) * sweep_t)
    skew = int(h * 0.55)
    poly = [
        (center_x - band_w // 2 + skew, 0),
        (center_x + band_w // 2 + skew, 0),
        (center_x + band_w // 2 - skew, h),
        (center_x - band_w // 2 - skew, h),
    ]
    draw.polygon(poly, fill=int(255 * strength))
    band = band.filter(ImageFilter.GaussianBlur(radius=max(4, band_w // 4)))
    masked_alpha = ImageChops.multiply(alpha, band)
    highlight = Image.new("RGBA", (w, h), (160, 248, 255, 0))
    highlight.putalpha(masked_alpha)
    out = wordmark.copy()
    out.alpha_composite(highlight)
    return out


def render_sboot_splash_jpeg(
    logo_rgba: Image.Image,
    wordmark_rgba: Image.Image,
    wallpaper_rgb: Image.Image,
    out_path: pathlib.Path,
    *,
    width: int = 1440,
    height: int = 2960,
    quality: int = 88,
) -> dict[str, int]:
    """
    Renders Samsung Galaxy S9+ (Exynos 9810) `up_param/logo.jpg`.
    Uses pure baseline SOF0 RGB JPEG (non-progressive, 4:2:0 subsampling, no EXIF/ICC)
    for 100% compatibility with Samsung sboot JPEG hardware/SW decoder.
    """
    # Use Wallpage.png (already 1440x2960 dark navy + cyan wave + DarkLor 13 + wordmark) as base
    # and gently deepen top/bottom edges to pure OLED black so bootloader->bootanim transition is seamless.
    base = wallpaper_rgb.resize((width, height), Image.Resampling.LANCZOS).convert("RGBA")

    # Add subtle dark vignette at very top/bottom edges for clean OLED framing
    vig = Image.new("RGBA", (width, height), (0, 0, 0, 0))
    draw = ImageDraw.Draw(vig)
    edge_h = int(height * 0.14)
    for y in range(edge_h):
        a = int(170 * (1.0 - y / edge_h) ** 1.8)
        draw.line([(0, y), (width, y)], fill=(0, 0, 0, a))
        draw.line([(0, height - 1 - y), (width, height - 1 - y)], fill=(0, 0, 0, a))
    base.alpha_composite(vig)

    out_rgb = base.convert("RGB")
    buf = io.BytesIO()
    out_rgb.save(
        buf,
        format="JPEG",
        quality=quality,
        progressive=False,
        optimize=True,
        subsampling="4:2:0",
    )
    raw = buf.getvalue()
    # Hard safety verification: must contain SOF0 (0xFF 0xC0) and NEVER SOF2 progressive (0xFF 0xC2)
    if b"\xff\xc2" in raw:
        raise RuntimeError(f"Progressive JPEG marker SOF2 detected in {out_path.name} — sboot would reject it")
    if b"\xff\xc0" not in raw:
        raise RuntimeError(f"Baseline JPEG marker SOF0 missing in {out_path.name}")

    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_bytes(raw)
    return {"width": width, "height": height, "bytes": len(raw)}


def render_bootanimation_zip(
    logo_rgba: Image.Image,
    wordmark_rgba: Image.Image,
    wallpaper_rgb: Image.Image,
    out_zip: pathlib.Path,
    *,
    target_w: int = 1440,
    target_h: int = 2960,
    frame_w: int = 720,
    frame_h: int = 1480,
    fps: int = 30,
) -> dict[str, int]:
    """
    Builds a crisp, uncompressed (ZIP_STORED) Android bootanimation.zip from DarkLor artwork.
    Canvas frames are rendered at 720x1480 and scaled cleanly by SurfaceFlinger to 1440x2960.
    """
    scale = frame_w / 720.0
    cx = frame_w // 2
    logo_cy = int(frame_h * 0.415)
    wm_cy = int(frame_h * 0.565)
    bar_cy = int(frame_h * 0.615)

    # Prepare subtle dark midnight background derived from Wallpage.png (stripped of center logo)
    # by taking the deep midnight gradient + subtle horizontal cyan aurora band.
    bg_base = Image.new("RGBA", (frame_w, frame_h), (*BG_DEEP, 255))
    bg_draw = ImageDraw.Draw(bg_base)
    for y in range(frame_h):
        # Soft vertical glow peaking behind the logo
        dist = abs(y - int(frame_h * 0.45)) / (frame_h * 0.45)
        v = max(0.0, 1.0 - dist) ** 2.2
        r = int(2 + 8 * v)
        g = int(8 + 26 * v)
        b = int(20 + 54 * v)
        bg_draw.line([(0, y), (frame_w, y)], fill=(r, g, b, 255))

    logo_trimmed = trim_alpha(logo_rgba)
    wm_trimmed = trim_alpha(wordmark_rgba)

    logo_base_size = int(frame_w * 0.48)
    wm_target_w = int(frame_w * 0.80)
    wm_target_h = max(1, int(wm_trimmed.height * (wm_target_w / wm_trimmed.width)))
    wm_scaled = wm_trimmed.resize((wm_target_w, wm_target_h), Image.Resampling.LANCZOS)

    halo_big = make_radial_glow(int(frame_w * 0.88), CYAN_GLOW, max_alpha=125)
    halo_small = make_radial_glow(int(frame_w * 0.56), CYAN_CORE, max_alpha=75)

    def compose_frame(
        logo_scale: float,
        logo_alpha: float,
        halo_strength: float,
        wm_alpha: float,
        wm_y_offset: int,
        shimmer_t: float | None,
        bar_alpha: float,
        bar_pulse: float,
        wave_phase: float,
        fade_bright: float = 0.0,
    ) -> bytes:
        frame = bg_base.copy()

        # Subtle glowing cyan energy wave across middle
        if halo_strength > 0.02:
            wave = Image.new("RGBA", (frame_w, frame_h), (0, 0, 0, 0))
            wdraw = ImageDraw.Draw(wave)
            pts1 = []
            pts2 = []
            wave_y0 = int(frame_h * 0.465)
            for x in range(0, frame_w + 16, 16):
                nx = x / frame_w
                y1 = wave_y0 + int(math.sin(nx * math.tau * 1.15 + wave_phase) * 26 * scale)
                y2 = wave_y0 + int(math.cos(nx * math.tau * 0.9 - wave_phase * 0.8) * 18 * scale)
                pts1.append((x, y1))
                pts2.append((x, y2))
            wdraw.line(pts1, fill=(0, 215, 255, int(115 * halo_strength)), width=max(2, int(4 * scale)))
            wdraw.line(pts2, fill=(0, 150, 255, int(80 * halo_strength)), width=max(2, int(3 * scale)))
            wave = wave.filter(ImageFilter.GaussianBlur(radius=max(3, int(6 * scale))))
            frame.alpha_composite(wave)

            # Radial aura behind mascot
            h1 = halo_big.copy()
            h1.putalpha(h1.getchannel("A").point(lambda a: int(a * halo_strength)))
            frame.alpha_composite(h1, (cx - h1.width // 2, logo_cy - h1.height // 2))

            h2 = halo_small.copy()
            h2.putalpha(h2.getchannel("A").point(lambda a: int(a * halo_strength * 0.8)))
            frame.alpha_composite(h2, (cx - h2.width // 2, logo_cy - h2.height // 2))

        # Mascot emblem
        if logo_alpha > 0.01:
            sz = max(32, int(logo_base_size * logo_scale))
            lg = logo_trimmed.resize((sz, sz), Image.Resampling.LANCZOS)
            if logo_alpha < 0.999:
                lg.putalpha(lg.getchannel("A").point(lambda a: int(a * logo_alpha)))
            frame.alpha_composite(lg, (cx - sz // 2, logo_cy - sz // 2))

        # Wordmark + optional cyan light sweep
        if wm_alpha > 0.01:
            wm = apply_shimmer_to_wordmark(wm_scaled, shimmer_t) if shimmer_t is not None else wm_scaled.copy()
            if wm_alpha < 0.999:
                wm.putalpha(wm.getchannel("A").point(lambda a: int(a * wm_alpha)))
            frame.alpha_composite(wm, (cx - wm.width // 2, wm_cy - wm.height // 2 + wm_y_offset))

        # 3-node cyan energy bar under wordmark
        draw_lineage_3node_bar(
            frame,
            cx=cx,
            cy=bar_cy + wm_y_offset // 2,
            bar_half_w=int(frame_w * 0.34),
            scale=scale,
            alpha=bar_alpha,
            pulse=bar_pulse,
        )

        rgb = frame.convert("RGB")
        if fade_bright > 0.001:
            rgb = ImageEnhance.Brightness(rgb).enhance(1.0 + fade_bright * 0.14)
        out = io.BytesIO()
        rgb.save(out, format="PNG", optimize=True)
        return out.getvalue()

    out_zip.parent.mkdir(parents=True, exist_ok=True)
    part0_frames = 30
    part1_frames = 48
    part2_frames = 10

    desc_txt = (
        f"{target_w} {target_h} {fps}\n"
        f"p 1 0 part0\n"
        f"p 0 0 part1\n"
        f"p 1 0 part2\n"
    )

    with zipfile.ZipFile(out_zip, "w", compression=zipfile.ZIP_STORED) as zf:
        zf.writestr("desc.txt", desc_txt.encode("ascii"))

        # part0: Intro ease-in (1.0s @ 30fps)
        for i in range(part0_frames):
            t = i / (part0_frames - 1)
            e = ease_out_cubic(t)
            wm_t = ease_out_cubic((t - 0.25) / 0.75)
            bar_t = ease_out_cubic((t - 0.45) / 0.55)
            png = compose_frame(
                logo_scale=0.76 + 0.24 * e,
                logo_alpha=e,
                halo_strength=0.15 + 0.70 * e,
                wm_alpha=wm_t,
                wm_y_offset=int((1.0 - wm_t) * 28 * scale),
                shimmer_t=None,
                bar_alpha=bar_t,
                bar_pulse=0.5 * bar_t,
                wave_phase=t * 0.8,
            )
            zf.writestr(f"part0/{i:03d}.png", png)

        # part1: Seamless periodic loop (1.6s @ 30fps)
        for i in range(part1_frames):
            t = i / part1_frames
            theta = t * math.tau
            breath = 0.5 + 0.5 * math.sin(theta)
            shimmer = (t / 0.72) if t < 0.72 else None
            png = compose_frame(
                logo_scale=1.0 + 0.022 * math.sin(theta),
                logo_alpha=1.0,
                halo_strength=0.72 + 0.28 * breath,
                wm_alpha=1.0,
                wm_y_offset=0,
                shimmer_t=shimmer,
                bar_alpha=1.0,
                bar_pulse=breath,
                wave_phase=0.8 + theta,
            )
            zf.writestr(f"part1/{i:03d}.png", png)

        # part2: Clean finish transition (0.33s @ 30fps)
        for i in range(part2_frames):
            t = i / (part2_frames - 1)
            e = ease_out_cubic(t)
            png = compose_frame(
                logo_scale=1.0 + 0.04 * e,
                logo_alpha=1.0,
                halo_strength=0.85 + 0.15 * e,
                wm_alpha=1.0,
                wm_y_offset=0,
                shimmer_t=None,
                bar_alpha=1.0 - 0.35 * e,
                bar_pulse=0.5 + 0.5 * e,
                wave_phase=0.8 + e * 0.5,
                fade_bright=e,
            )
            zf.writestr(f"part2/{i:03d}.png", png)

    return {
        "total_frames": part0_frames + part1_frames + part2_frames,
        "bytes": out_zip.stat().st_size,
    }


def render_wallpaper_overlay_drawables(wallpaper_rgb: Image.Image, overlay_res_dir: pathlib.Path) -> list[str]:
    """
    Populates every density bucket that LineageOS `vendor/lineage/overlay/common` ships
    so our static system_ext RRO overrides default_wallpaper on star2lte (560dpi/xxxhdpi) and all DPIs.
    """
    buckets: dict[str, tuple[int, int]] = {
        "drawable-nodpi": (1440, 2960),
        "drawable-xxxhdpi": (1440, 2960),
        "drawable-xxhdpi": (1080, 2220),
        "drawable-xhdpi": (720, 1480),
        "drawable-hdpi": (540, 1110),
        "drawable-sw600dp-nodpi": (1440, 2960),
        "drawable-sw720dp-nodpi": (1440, 2960),
    }
    written: list[str] = []
    for bucket, (w, h) in buckets.items():
        dst = overlay_res_dir / bucket / "default_wallpaper.png"
        dst.parent.mkdir(parents=True, exist_ok=True)
        resized = wallpaper_rgb if wallpaper_rgb.size == (w, h) else wallpaper_rgb.resize((w, h), Image.Resampling.LANCZOS)
        resized.save(dst, format="PNG", optimize=True)
        written.append(f"{bucket}/default_wallpaper.png ({w}x{h}, {dst.stat().st_size} B)")
    return written


def main() -> int:
    ap = argparse.ArgumentParser(description="Generate DarkLor S9+ splash, bootanimation.zip, and wallpaper RRO assets.")
    ap.add_argument("--img-dir", type=pathlib.Path, default=None)
    ap.add_argument("--out-dir", type=pathlib.Path, default=pathlib.Path(__file__).resolve().parent)
    args = ap.parse_args()

    out_dir: pathlib.Path = args.out_dir.resolve()
    repo_root = out_dir.parents[3]  # rom/vendor/darklor/branding -> repo root
    img_dir = (args.img_dir or (repo_root / "img")).resolve()

    logo_path = img_dir / "Logo.png"
    wm_path = img_dir / "DarkLor_Changer_Beta_wordmark.png"
    wall_path = img_dir / "Wallpage.png"
    for p in (logo_path, wm_path, wall_path):
        if not p.is_file():
            raise FileNotFoundError(f"Missing required artwork: {p}")

    with Image.open(logo_path) as lg, Image.open(wm_path) as wm, Image.open(wall_path) as wp:
        logo_rgba = lg.convert("RGBA")
        wm_rgba = wm.convert("RGBA")
        wall_rgb = wp.convert("RGB")

    # 1. Samsung Galaxy S9+ up_param splash JPEGs
    logo_meta = render_sboot_splash_jpeg(logo_rgba, wm_rgba, wall_rgb, out_dir / "up_param" / "logo.jpg")
    svb_meta = render_sboot_splash_jpeg(logo_rgba, wm_rgba, wall_rgb, out_dir / "up_param" / "svb_orange.jpg")
    print(f"[up_param] logo.jpg: {logo_meta['width']}x{logo_meta['height']} ({logo_meta['bytes']} B, baseline SOF0)")
    print(f"[up_param] svb_orange.jpg: {svb_meta['width']}x{svb_meta['height']} ({svb_meta['bytes']} B, baseline SOF0)")

    # 2. LineageOS bootanimation.zip
    ba_meta = render_bootanimation_zip(logo_rgba, wm_rgba, wall_rgb, out_dir / "bootanimation.zip")
    print(f"[bootanimation] bootanimation.zip: {ba_meta['total_frames']} frames ({ba_meta['bytes'] / (1024*1024):.2f} MB, ZIP_STORED)")

    # 3. Default wallpaper static RRO drawables
    wp_list = render_wallpaper_overlay_drawables(wall_rgb, out_dir / "wallpaper-overlay" / "res")
    print(f"[wallpaper] generated {len(wp_list)} density buckets:")
    for item in wp_list:
        print(f"  - {item}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
