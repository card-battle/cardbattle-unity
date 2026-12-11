#!/usr/bin/env python3
"""Rebuild the subset CJK/fallback fonts in Assets/Fonts/ from the full fonts in this folder.

Why: the full ChironGoRoundTC TTFs are ~27 MB each, and their SDF assets are Dynamic, so the
whole source TTF ships in the APK (twice — built-in scenes via the fallback chain + the Fonts
Addressables group). Shipping only the characters the game actually uses cuts ~61 MB to ~3 MB.

Re-run this after adding/changing localized strings (Assets/Languages) or any hardcoded
non-ASCII text, then rebuild Addressables content. A character missing from the subset renders
as a box (dynamic TMP can't rasterize a glyph the TTF no longer has).

--retain-gids keeps glyph indices identical to the full font, so glyphs already baked into
the SDF atlases stay valid without a rebake.

Usage (from repo root):  pip install fonttools && python3 FontSources/subset_fonts.py
"""
import pathlib
import re

from fontTools import subset

FONTS = ["ChironGoRoundTC-Bold", "ChironGoRoundTC-Regular", "PottaOne-Regular", "BagelFatOne-Regular"]
SRC = pathlib.Path(__file__).resolve().parent
ROOT = SRC.parent
ASSETS = ROOT / "Assets"

# Always keep these ranges even if no current string uses them.
BASE_RANGES = [
    (0x20, 0x7F),      # ASCII
    (0xA0, 0x180),     # Latin-1 + Latin Extended-A
    (0x2000, 0x2070),  # general punctuation
    (0x3000, 0x3100),  # CJK punctuation, hiragana, katakana
    # Hangul compatibility jamo (ㄱ…ㅣ): what a Korean IME shows for a half-composed syllable while
    # the player is still typing (chat, display name). No stored string contains them, so without
    # this range they only survived while a dynamic SDF atlas happened to have one baked in.
    (0x3130, 0x3190),
    (0xFF00, 0xFFF0),  # fullwidth forms
]


def collect_chars():
    chars = {chr(c) for lo, hi in BASE_RANGES for c in range(lo, hi)}
    escaped = re.compile(r"\\u([0-9a-fA-F]{4})")
    baked = re.compile(r"m_Unicode: (\d+)")
    for p in ASSETS.rglob("*"):
        if p.suffix not in (".asset", ".prefab", ".unity", ".cs", ".json", ".txt"):
            continue
        text = p.read_text("utf-8", errors="ignore")
        chars |= set(text)
        chars |= {chr(int(h, 16)) for h in escaped.findall(text)}
        if p.parent.name == "Fonts" and p.name.endswith("SDF.asset"):
            chars |= {chr(int(u)) for u in baked.findall(text) if int(u) < 0x110000}
    return {c for c in chars if ord(c) >= 0x20 and not 0xD800 <= ord(c) <= 0xDFFF}


def main():
    chars = collect_chars()
    print(f"{len(chars)} characters ({sum(ord(c) >= 0x2E80 for c in chars)} CJK)")
    opts = subset.Options()
    opts.retain_gids = True
    opts.layout_features = ["*"]
    opts.name_IDs = ["*"]
    opts.notdef_outline = True
    for name in FONTS:
        src, dst = SRC / f"{name}.ttf", ASSETS / "Fonts" / f"{name}.ttf"
        font = subset.load_font(str(src), opts)
        sub = subset.Subsetter(opts)
        sub.populate(text="".join(chars))
        sub.subset(font)
        subset.save_font(font, str(dst), opts)
        print(f"{name}: {src.stat().st_size:,} -> {dst.stat().st_size:,} bytes")


if __name__ == "__main__":
    main()
