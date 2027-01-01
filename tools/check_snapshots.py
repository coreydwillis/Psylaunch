#!/usr/bin/env python3
"""Gate 4 stdlib PNG and layout report validator plus cross-OS Markdown summary builder."""
from __future__ import annotations

import argparse
import hashlib
import json
import struct
import sys
import tempfile
import zlib
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parent.parent
LINUX_CORE_DIR = REPO_ROOT / "platforms" / "linux"
if str(LINUX_CORE_DIR) not in sys.path:
    sys.path.insert(0, str(LINUX_CORE_DIR))

from psylaunch_core import RuntimeSession, load_manifest  # noqa: E402
from psylaunch_core.manifest import DEFAULT_STD_PATH  # noqa: E402

PNG_SIG = b"\x89PNG\r\n\x1a\n"


def _paeth(a: int, b: int, c: int) -> int:
    p = a + b - c
    pa = abs(p - a)
    pb = abs(p - b)
    pc = abs(p - c)
    if pa <= pb and pa <= pc:
        return a
    if pb <= pc:
        return b
    return c


def _unfilter_distinct_pixels(raw: bytes, width: int, height: int, bit_depth: int, color_type: int, interlace: int) -> int:
    channels = {0: 1, 2: 3, 3: 1, 4: 2, 6: 4}.get(color_type, 0)
    if interlace != 0 or channels == 0 or bit_depth not in (8, 16):
        step = max(1, len(raw) // 20000)
        return len(set(raw[::step]))
    bpp = channels * (bit_depth // 8)
    stride = width * bpp
    row_len = 1 + stride
    if len(raw) < height * row_len:
        raise ValueError("PNG IDAT payload shorter than expected scanline size")
    prev = bytearray(stride)
    distinct: set[bytes] = set()
    sample_count = min(width, 64)
    col_indices = [((i * (width - 1)) // max(1, sample_count - 1)) * bpp for i in range(sample_count)] if sample_count > 1 else [0]
    for y in range(height):
        offset = y * row_len
        ftype = raw[offset]
        src = raw[offset + 1 : offset + row_len]
        cur = bytearray(stride)
        if ftype == 0:
            cur[:] = src
        elif ftype == 1:
            for i in range(stride):
                left = cur[i - bpp] if i >= bpp else 0
                cur[i] = (src[i] + left) & 0xFF
        elif ftype == 2:
            for i in range(stride):
                cur[i] = (src[i] + prev[i]) & 0xFF
        elif ftype == 3:
            for i in range(stride):
                left = cur[i - bpp] if i >= bpp else 0
                cur[i] = (src[i] + ((left + prev[i]) >> 1)) & 0xFF
        elif ftype == 4:
            for i in range(stride):
                left = cur[i - bpp] if i >= bpp else 0
                up = prev[i]
                ul = prev[i - bpp] if i >= bpp else 0
                cur[i] = (src[i] + _paeth(left, up, ul)) & 0xFF
        else:
            raise ValueError(f"Unsupported PNG filter type {ftype} at row {y}")
        for ci in col_indices:
            distinct.add(bytes(cur[ci : ci + bpp]))
            if len(distinct) >= 16:
                return len(distinct)
        prev = cur
    return len(distinct)


def _read_png_info(path: Path) -> tuple[int, int, str, int]:
    """Validate PNG signature/IHDR/IDAT and return (width, height, sha256, distinct_pixel_samples)."""
    data = path.read_bytes()
    if len(data) < 33 or data[:8] != PNG_SIG:
        raise ValueError(f"{path}: invalid PNG signature")
    pos = 8
    width = height = bit_depth = color_type = interlace = 0
    idat_chunks: list[bytes] = []
    saw_ihdr = False
    saw_iend = False
    while pos + 8 <= len(data):
        length, ctype = struct.unpack(">I4s", data[pos : pos + 8])
        pos += 8
        chunk = data[pos : pos + length]
        pos += length + 4  # skip CRC
        if ctype == b"IHDR":
            if length < 13:
                raise ValueError(f"{path}: truncated IHDR")
            width, height, bit_depth, color_type, _comp, _filt, interlace = struct.unpack(">IIBBBBB", chunk[:13])
            saw_ihdr = True
        elif ctype == b"IDAT":
            idat_chunks.append(chunk)
        elif ctype == b"IEND":
            saw_iend = True
            break
    if not saw_ihdr or not saw_iend or not idat_chunks:
        raise ValueError(f"{path}: incomplete PNG chunk structure")
    raw = zlib.decompress(b"".join(idat_chunks))
    if not raw:
        raise ValueError(f"{path}: empty decompressed PNG payload")
    samples = _unfilter_distinct_pixels(raw, width, height, bit_depth, color_type, interlace)
    digest = hashlib.sha256(data).hexdigest()
    return width, height, digest, samples


def expected_pages(
    manifest_dir: Path,
    platform: str = "linux",
    environment: str = "native",
    std_catalog_path: Path = DEFAULT_STD_PATH,
) -> list[str]:
    manifest = load_manifest(
        manifest_dir,
        platform=platform,
        environment=environment,
        std_catalog_path=std_catalog_path,
    )
    with tempfile.TemporaryDirectory(prefix="psylaunch-pages-") as td:
        data_dir = Path(td) / "data"
        game_dir = Path(td) / "game"
        data_dir.mkdir()
        game_dir.mkdir()
        inst_cap = manifest.capabilities.get("installer") or {}
        for marker in inst_cap.get("fileMarkers") or []:
            mp = game_dir / str(marker)
            mp.parent.mkdir(parents=True, exist_ok=True)
            mp.write_bytes(b"")
        session = RuntimeSession(manifest, data_dir=data_dir, game_dir=game_dir)
        return ["home"] + [tab.id for tab in manifest.tabs if session.is_visible(tab.visible_when)]


def validate_snapshot_dir(
    manifest_dir: Path,
    platform: str,
    snap_dir: Path,
    *,
    environment: str = "native",
    expected_scale: float | None = None,
    min_width: int = 800,
    min_height: int = 600,
) -> tuple[list[str], dict[str, Any]]:
    errors: list[str] = []
    pages = expected_pages(manifest_dir, platform=platform, environment=environment)
    info: dict[str, Any] = {"platform": platform, "dir": str(snap_dir), "pages": pages, "themes": {}}

    hashes_by_theme: dict[str, dict[str, str]] = {"light": {}, "dark": {}}
    for theme in ("light", "dark"):
        layout_path = snap_dir / f"{platform}-layout-{theme}.json"
        if not layout_path.is_file():
            errors.append(f"Missing layout report: {layout_path}")
        else:
            report = json.loads(layout_path.read_text(encoding="utf-8"))
            if not report.get("ok"):
                errors.append(f"{layout_path.name}: ok is false (problems: {report.get('problems')})")
            if report.get("problems"):
                errors.append(f"{layout_path.name}: layout problems detected: {report.get('problems')}")
            actual_scale = float(report.get("scale", 1.0))
            if expected_scale is not None and abs(actual_scale - expected_scale) > 0.02:
                errors.append(f"{layout_path.name}: expected scale {expected_scale}, got {actual_scale}")
            if "pages" in report and list(report.get("pages") or []) != pages:
                errors.append(f"{layout_path.name}: expected pages {pages}, got {report.get('pages')}")
            info["themes"][theme] = {"scale": actual_scale, "ok": bool(report.get("ok"))}

        seen_theme_hashes: dict[str, str] = {}
        for page in pages:
            png_path = snap_dir / f"{platform}-{page}-{theme}.png"
            if not png_path.is_file():
                errors.append(f"Missing snapshot PNG: {png_path}")
                continue
            try:
                w, h, digest, samples = _read_png_info(png_path)
            except Exception as exc:
                errors.append(str(exc))
                continue
            if w < min_width or h < min_height:
                errors.append(f"{png_path.name}: dimensions {w}x{h} below minimum {min_width}x{min_height}")
            if samples < 4:
                errors.append(f"{png_path.name}: image appears blank/uniform (only {samples} distinct byte samples)")
            if digest in seen_theme_hashes:
                errors.append(f"{png_path.name}: identical image content to {seen_theme_hashes[digest]}")
            seen_theme_hashes[digest] = png_path.name
            hashes_by_theme[theme][page] = digest

    dialog_pages = ("dialog-rebind", "dialog-choose-game", "dialog-prep", "dialog-whats-new")
    for theme in ("light", "dark"):
        for dpage in dialog_pages:
            png_path = snap_dir / f"{platform}-{dpage}-{theme}.png"
            if not png_path.is_file():
                errors.append(f"Missing dialog snapshot PNG: {png_path}")
                continue
            try:
                w, h, digest, samples = _read_png_info(png_path)
            except Exception as exc:
                errors.append(str(exc))
                continue
            if w < 240 or h < 90:
                errors.append(f"{png_path.name}: dialog dimensions {w}x{h} below minimum 240x90")
            if samples < 4:
                errors.append(f"{png_path.name}: dialog image appears blank/uniform (only {samples} distinct byte samples)")
            hashes_by_theme[theme][dpage] = digest

    for page in list(pages) + list(dialog_pages):
        l_hash = hashes_by_theme["light"].get(page)
        d_hash = hashes_by_theme["dark"].get(page)
        if l_hash and d_hash and l_hash == d_hash:
            errors.append(f"{platform} {page}: light and dark snapshots are byte-for-byte identical")

    return errors, info


def render_all_platforms_summary(manifest_dir: Path, root_dir: Path) -> tuple[list[str], str]:
    errors: list[str] = []
    lines = [
        "## Gate 4: 3-OS Visual Snapshots & DPI Layout Verification",
        "",
        "| Suite | Platform | Scale | Light | Dark | Layout Status |",
        "| :--- | :--- | :---: | :---: | :---: | :---: |",
    ]
    suites = [
        ("demo-game", "linux", root_dir / "linux" / "demo", 1.0),
        ("demo-game", "macos", root_dir / "macos" / "demo", 1.0),
        ("demo-game (100%)", "windows", root_dir / "windows" / "dpi-100", 1.0),
        ("demo-game (150%)", "windows", root_dir / "windows" / "dpi-150", 1.5),
        ("demo-game (200%)", "windows", root_dir / "windows" / "dpi-200", 2.0),
    ]
    for label, plat, path, exp_scale in suites:
        if not path.is_dir():
            errors.append(f"Missing snapshot directory for {label} ({plat}): {path}")
            lines.append(f"| {label} | {plat} | - | missing | missing | FAILED |")
            continue
        errs, info = validate_snapshot_dir(manifest_dir, plat, path, expected_scale=exp_scale)
        errors.extend(f"[{label}/{plat}] {e}" for e in errs)
        scale = info["themes"].get("light", {}).get("scale", 1.0)
        count = len(info["pages"])
        light_st = f"{count} PNGs" if not any("light" in e for e in errs) else "FAIL"
        dark_st = f"{count} PNGs" if not any("dark" in e for e in errs) else "FAIL"
        status = "PASSED" if not errs else f"FAILED ({len(errs)})"
        lines.append(f"| {label} | {plat} | {scale}x | {light_st} | {dark_st} | {status} |")
    lines.append("")
    return errors, "\n".join(lines) + "\n"


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--manifest", required=True, type=Path)
    parser.add_argument("--platform", choices=("linux", "macos", "windows"))
    parser.add_argument("--environment", choices=("native", "flatpak", "steam_deck"), default="native")
    parser.add_argument("--expected-scale", type=float, default=None)
    parser.add_argument("--dir", type=Path)
    parser.add_argument("--all-platforms", type=Path)
    parser.add_argument("--summary-out", type=Path)
    parser.add_argument("--min-width", type=int, default=800)
    parser.add_argument("--min-height", type=int, default=600)
    args = parser.parse_args(argv)

    if args.all_platforms:
        errors, md = render_all_platforms_summary(args.manifest, args.all_platforms)
        if args.summary_out:
            args.summary_out.parent.mkdir(parents=True, exist_ok=True)
            args.summary_out.write_text(md, encoding="utf-8")
        sys.stdout.write(md)
        return 1 if errors else 0

    if not args.platform or not args.dir:
        parser.error("--platform and --dir are required unless --all-platforms is provided")
    errors, info = validate_snapshot_dir(
        args.manifest,
        args.platform,
        args.dir,
        environment=args.environment,
        expected_scale=args.expected_scale,
        min_width=args.min_width,
        min_height=args.min_height,
    )
    if errors:
        for e in errors:
            sys.stderr.write(f"ERROR: {e}\n")
        return 1
    sys.stdout.write(f"Verified {len(info['pages']) * 2} snapshots and layout reports for {args.platform} in {args.dir}\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
