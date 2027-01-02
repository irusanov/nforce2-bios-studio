"""Builds Assets/Icons/StudioIcons.ttf: the icons of the app for Windows 7, 8 and 8.1, which have neither Segoe Fluent Icons nor Segoe MDL2 Assets.
The shapes come from Microsoft's Fluent UI System Icons (MIT); they get the character codes the Segoe fonts use, so only the font differs.
Needs fontTools, and FluentSystemIcons-Regular.ttf and .json from https://github.com/microsoft/fluentui-system-icons/tree/main/fonts:
python GenerateIconFont.py <folder with the two files>
A new icon in the app needs a line here. The script says which codes of the sources are missing."""
import json
import os
import re
import sys

from fontTools import subset
from fontTools.ttLib import TTFont

HERE = os.path.dirname(os.path.abspath(__file__))
APP = os.path.join(HERE, "..")
ICONS = {
    0xE700: "navigation", 0xE706: "weather_sunny", 0xE708: "weather_moon", 0xE70D: "chevron_down", 0xE70F: "edit", 0xE710: "add",
    0xE712: "more_horizontal", 0xE721: "search", 0xE72C: "arrow_clockwise", 0xE736: "book_open", 0xE73E: "checkmark", 0xE73F: "arrow_minimize",
    0xE740: "arrow_maximize", 0xE74A: "arrow_up", 0xE74B: "arrow_down", 0xE74D: "delete", 0xE74E: "save", 0xE756: "window_console",
    0xE768: "play", 0xE76C: "chevron_right", 0xE77F: "clipboard_paste", 0xE792: "save_edit", 0xE7A6: "arrow_redo", 0xE7A7: "arrow_undo",
    0xE7B3: "eye", 0xE7B8: "box", 0xE7BA: "warning", 0xE7E8: "power", 0xE80F: "home", 0xE81E: "layer", 0xE838: "folder_open",
    0xE8B5: "arrow_import", 0xE8B7: "folder", 0xE8BB: "dismiss", 0xE8C8: "copy", 0xE90F: "wrench", 0xE921: "subtract", 0xE922: "maximize",
    0xE923: "square_multiple", 0xE946: "info", 0xE950: "developer_board", 0xE9E9: "options", 0xEA86: "puzzle_piece", 0xEDA2: "storage",
    0xEDE1: "arrow_export",
}


def used():
    found = set()
    for folder, _, names in os.walk(APP):
        if re.search(r"[\\/](bin|obj|Tests|Core)([\\/]|$)", folder):
            continue
        for name in names:
            if name.endswith((".cs", ".xaml")):
                with open(os.path.join(folder, name), encoding="utf-8-sig") as f:
                    found.update(int(c, 16) for c in re.findall(r"(?:&#x|\\u)([EeFf][0-9A-Fa-f]{3})", f.read()))
    return found


def main(folder):
    missing = used() - set(ICONS)
    assert not missing, "no icon for " + ", ".join("%04X" % c for c in sorted(missing))
    with open(os.path.join(folder, "FluentSystemIcons-Regular.json")) as f:
        codes = json.load(f)
    font = TTFont(os.path.join(folder, "FluentSystemIcons-Regular.ttf"))
    wanted = {code: codes["ic_fluent_%s_20_regular" % name] for code, name in ICONS.items()}
    cut = subset.Subsetter(subset.Options(layout_features=[], name_IDs=[], notdef_outline=True, hinting=False))
    cut.populate(unicodes=wanted.values())
    cut.subset(font)
    cmap = font.getBestCmap()
    moved = {code: cmap[old] for code, old in wanted.items()}
    for table in font["cmap"].tables:
        table.cmap = dict(moved)
    font["cmap"].tables = [t for t in font["cmap"].tables if t.format == 4]
    # one em high, as the Segoe icon fonts: then a line of icons has the same height
    em = font["head"].unitsPerEm
    boxes = [font["glyf"][g] for g in moved.values()]
    low, high = min(b.yMin for b in boxes), max(b.yMax for b in boxes)
    down = (em - (high - low)) // 2 - low if high - low < em else -low
    descent = max(0, down)
    hhea, os2 = font["hhea"], font["OS/2"]
    hhea.ascent, hhea.descent, hhea.lineGap = em - descent, -descent, 0
    os2.sTypoAscender, os2.sTypoDescender, os2.sTypoLineGap = em - descent, -descent, 0
    os2.usWinAscent, os2.usWinDescent = em - descent, descent
    name = font["name"]
    name.names = []
    for number, text in ((0, "Copyright (c) 2020 Microsoft Corporation. MIT License"), (1, "Studio Icons"), (2, "Regular"), (3, "Studio Icons Regular"),
                         (4, "Studio Icons"), (5, "Version 1.0"), (6, "StudioIcons-Regular")):
        name.setName(text, number, 3, 1, 0x409)
    font["head"].created = font["head"].modified = 0
    font.recalcTimestamp = False
    target = os.path.join(APP, "Assets", "Icons", "StudioIcons.ttf")
    font.save(target)
    print(len(moved), "icons,", os.path.getsize(target), "bytes, em", em, "glyph box", low, high)


if __name__ == "__main__":
    main(sys.argv[1])
