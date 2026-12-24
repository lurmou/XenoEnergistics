#!/usr/bin/env python3
"""
Fast vanilla + installed DLC XML cross-audit for Barotrauma asset traps that repeatedly
cause mod bugs (e.g., research stations reusing <Deconstructor>, variantof= fabricators
and lockers, multi-<ItemContainer> cabinets, non-interactable/hidden placeholders).
Run whenever Barotrauma or any DLC updates (~1s).
"""
from __future__ import annotations

import os
import re
import sys
from pathlib import Path

GAME_DIR = Path(os.environ.get("BAROTRAUMA_DIR", r"E:\SteamLibrary\steamapps\common\Barotrauma"))
XML_ROOTS = [GAME_DIR / "Content" / "Items"]
DLC_DIR = GAME_DIR / "DLC"
if DLC_DIR.exists():
    for d in sorted(DLC_DIR.iterdir()):
        items = d / "Content" / "Items"
        if items.exists():
            XML_ROOTS.append(items)

ITEM_RE = re.compile(r"<Item\b[^>]*>.*?</Item>", re.S)
ID_RE = re.compile(r'identifier="([^"]+)"')
VAR_RE = re.compile(r'variantof="([^"]+)"')
TAG_RE = re.compile(r'[Tt]ags="([^"]+)"')


def main() -> None:
    non_std_decons = []
    tagged_fabs = []
    variant_machines = []
    variant_containers = []
    multi_ic_containers = []

    for root in XML_ROOTS:
        label = "vanilla" if "DLC" not in str(root) else root.parts[-3]
        for path in sorted(root.rglob("*.xml")):
            txt = path.read_text(encoding="utf-8", errors="replace")
            for m in ITEM_RE.finditer(txt):
                blk = m.group(0)
                hdr = blk.split(">", 1)[0]
                idm = ID_RE.search(hdr)
                varm = VAR_RE.search(hdr)
                tagm = TAG_RE.search(hdr)
                iid = idm.group(1) if idm else "?"
                var = varm.group(1) if varm else ""
                tags = tagm.group(1) if tagm else ""

                if "<Deconstructor" in blk:
                    if "showoutput=\"false\"" in blk.lower() or "deconstructitemssimultaneously=\"true\"" in blk.lower() or "research" in iid.lower() or "research" in var.lower():
                        non_std_decons.append(f"[{label}] {path.name}: {iid} (var={var or '-'}, tags={tags or '-'})")
                if "<Fabricator" in blk:
                    if var or ("fabricator" not in iid.lower() and "fabricator" in tags.lower()) or "powerconsumption=\"0" in blk.lower():
                        tagged_fabs.append(f"[{label}] {path.name}: {iid} (var={var or '-'}, tags={tags or '-'})")
                if var and any(k in var.lower() for k in ("fabricator", "deconstructor", "research", "oxygenerator", "statusmonitor", "navterminal", "reactor", "pump")):
                    variant_machines.append(f"[{label}] {path.name}: {iid} -> {var}")
                if var and any(k in var.lower() for k in ("cabinet", "locker", "rack", "crate", "shelf")):
                    variant_containers.append(f"[{label}] {path.name}: {iid} -> {var}")
                if not any(k in blk for k in ("<Fabricator", "<Deconstructor", "<Holdable", "<RangedWeapon", "<MeleeWeapon", "<WeldingTool")):
                    if len(re.findall(r"<ItemContainer\b", blk)) >= 2:
                        multi_ic_containers.append(f"[{label}] {path.name}: {iid}")

    def dump(title: str, items: list[str]) -> None:
        print(f"=== {title} ({len(items)}) ===")
        for line in items:
            print(" ", line)

    dump("Non-standard <Deconstructor> (MUST be excluded from regular deconstruction)", non_std_decons)
    dump("Tagged/variant/0W <Fabricator> (MUST match Identifier + VariantOf + Tags)", tagged_fabs)
    dump("Variant machines (variantof=...)", variant_machines)
    dump("Variant containers (variantof=...)", variant_containers)
    dump("Multi-<ItemContainer> non-weapon/non-machine items", multi_ic_containers)
    sys.exit(0)


if __name__ == "__main__":
    main()
