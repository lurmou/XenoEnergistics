#!/usr/bin/env python3
"""
In-repo static quality gate for XenoEnergistics.
Checks:
  1. Content/Items/XeItems.xml contracts (attachable+isshootable, fabricate<=30s, texture paths)
  2. All 13 language XMLs (key parity vs English, %1..%9 placeholder parity, non-empty, no %%, balanced color tags)
  3. C# TextManager.Get* literal key existence in CN & EN
  4. Version sync between Directory.Build.props (XeModVersion/XeGameVersion) and filelist.xml
  5. Zero <Override> tags across Content/ and filelist.xml
  6. Centralized Harmony runner (only XeHarmonyPatchRegistry.cs may call .Patch(...) directly)
  7. SERVER_IL_CLEAN (no UI / Rendering / Graphics / GUI* references in XenoEnergistics.Server.dll)
"""
from __future__ import annotations

import os
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

MOD_DIR = Path(__file__).resolve().parent.parent
PLACEHOLDER_RE = re.compile(r"%[1-9]")


def fail(msg: str) -> None:
    print(f"[AUDIT FAIL] {msg}", file=sys.stderr)
    sys.exit(1)


def audit_items_xml() -> list[str]:
    xml_path = MOD_DIR / "Content" / "Items" / "XeItems.xml"
    if not xml_path.exists():
        fail(f"Missing {xml_path}")

    root = ET.parse(xml_path).getroot()
    top_items = [el for el in root if el.tag == "Item"]
    if len(top_items) < 10:
        fail(f"Unexpectedly few top-level <Item> entries: {len(top_items)}")

    attachable_checked = 0
    fabricate_checked = 0
    textures_checked = 0

    for item in top_items:
        ident = item.attrib.get("identifier", "<unknown>")

        for h in item.findall("Holdable"):
            if h.attrib.get("attachable", "").lower() == "true":
                attachable_checked += 1
                if item.attrib.get("isshootable", "").lower() != "true":
                    fail(f"Attachable item '{ident}' is missing isshootable=\"true\"")

        for fab in item.findall("Fabricate"):
            fabricate_checked += 1
            rt_raw = fab.attrib.get("requiredtime", "")
            try:
                rt = float(rt_raw)
            except ValueError:
                fail(f"Item '{ident}' has non-numeric Fabricate requiredtime='{rt_raw}'")
                return []
            if rt <= 0 or rt > 30.0:
                fail(f"Item '{ident}' Fabricate requiredtime={rt}s exceeds 30s ceiling or is <= 0")
            req_items = fab.findall("RequiredItem")
            if not req_items:
                fail(f"Item '{ident}' Fabricate block has zero <RequiredItem>")
            for req in req_items:
                req_id = req.attrib.get("identifier", "").strip() or req.attrib.get("tag", "").strip()
                if not req_id:
                    fail(f"Item '{ident}' Fabricate has empty RequiredItem identifier/tag")

        for el in item.iter():
            if el.tag in ("Sprite", "InventoryIcon", "BrokenSprite", "ContainedSprite"):
                tex = el.attrib.get("texture", "")
                if tex.startswith("%ModDir%/"):
                    rel = tex[len("%ModDir%/"):].replace("/", os.sep)
                    full = MOD_DIR / rel
                    textures_checked += 1
                    if not full.exists():
                        fail(f"Item '{ident}' <{el.tag}> references missing texture: {full}")

    return [
        f"XeItems.xml OK (items={len(top_items)}, attachable_isshootable={attachable_checked}, "
        f"fabricate={fabricate_checked}<=30s, textures={textures_checked})"
    ]


def check_rich_tags(lang: str, key: str, text: str) -> None:
    if "%%" in text:
        fail(f"{lang} key '{key}' contains forbidden literal '%%': {text!r}")

    tokens = re.findall(r"‖([^‖]+)‖", text)
    depth = 0
    for tok in tokens:
        if tok.startswith("color:"):
            if tok == "color:end":
                depth -= 1
                if depth < 0:
                    fail(f"{lang} key '{key}' has unmatched ‖color:end‖: {text!r}")
            else:
                depth += 1
    if depth != 0:
        fail(f"{lang} key '{key}' has unclosed ‖color:...‖ tag (depth={depth}): {text!r}")


def audit_texts_and_code_keys() -> list[str]:
    texts_dir = MOD_DIR / "Content" / "Texts"
    en_path = texts_dir / "English.xml"
    cn_path = texts_dir / "ChineseSimplified.xml"
    en = {el.tag: (el.text or "") for el in ET.parse(en_path).getroot()}
    cn = {el.tag: (el.text or "") for el in ET.parse(cn_path).getroot()}
    en_placeholders = {k: set(PLACEHOLDER_RE.findall(v)) for k, v in en.items()}

    all_text_files = sorted(texts_dir.glob("*.xml"))
    for lang_path in all_text_files:
        lang_dict = {el.tag: (el.text or "") for el in ET.parse(lang_path).getroot()}
        diff = set(en.keys()) ^ set(lang_dict.keys())
        if diff:
            fail(f"{lang_path.name} key mismatch vs English.xml: {sorted(diff)}")
        for k, v in lang_dict.items():
            check_rich_tags(lang_path.stem, k, v)
            if en[k].strip() and not v.strip():
                fail(f"{lang_path.name} key '{k}' is empty while English is non-empty")
            ph = set(PLACEHOLDER_RE.findall(v))
            if ph != en_placeholders[k]:
                fail(
                    f"{lang_path.name} key '{k}' placeholder mismatch: "
                    f"got {sorted(ph)} vs EN {sorted(en_placeholders[k])}"
                )

    pat = re.compile(
        r'TextManager\.(?:Get|GetWithVariable|GetWithVariables)\(\s*"(xe\.[a-zA-Z0-9_.]+)"'
    )
    missing: list[str] = []
    scanned_files = 0
    referenced_keys: set[str] = set()

    for sub in ("ClientSource", "SharedSource"):
        for cs_path in (MOD_DIR / sub).rglob("*.cs"):
            scanned_files += 1
            src = cs_path.read_text(encoding="utf-8", errors="replace")
            for m in pat.finditer(src):
                key = m.group(1)
                if key.endswith("."):
                    continue
                referenced_keys.add(key)
                if key not in cn or key not in en:
                    rel = cs_path.relative_to(MOD_DIR)
                    missing.append(f"{rel}: {key}")

    if missing:
        fail("Missing localization keys referenced in code:\n  " + "\n  ".join(sorted(set(missing))))

    return [
        f"Texts & Code Keys OK (Langs={len(all_text_files)}, CN={len(cn)}, EN={len(en)}, KEY_DIFF=0, "
        f"PLACEHOLDER_DIFF=0, DOUBLE_PCT=0, code_keys_checked={len(referenced_keys)} across {scanned_files} .cs files)"
    ]


def audit_version_sync() -> list[str]:
    props_path = MOD_DIR / "Directory.Build.props"
    filelist_path = MOD_DIR / "filelist.xml"
    if not props_path.exists():
        fail(f"Missing {props_path}")
    if not filelist_path.exists():
        fail(f"Missing {filelist_path}")

    props_root = ET.parse(props_path).getroot()
    mod_ver = None
    game_ver = None
    for pg in props_root.findall("PropertyGroup"):
        mv = pg.find("XeModVersion")
        gv = pg.find("XeGameVersion")
        if mv is not None and mv.text:
            mod_ver = mv.text.strip()
        if gv is not None and gv.text:
            game_ver = gv.text.strip()

    fl_attrib = ET.parse(filelist_path).getroot().attrib
    fl_mod_ver = fl_attrib.get("modversion", "").strip()
    fl_game_ver = fl_attrib.get("gameversion", "").strip()

    if not mod_ver or not game_ver:
        fail("Directory.Build.props is missing XeModVersion or XeGameVersion")
    if mod_ver != fl_mod_ver:
        fail(f"Version drift: Directory.Build.props XeModVersion={mod_ver} != filelist.xml modversion={fl_mod_ver}")
    if game_ver != fl_game_ver:
        fail(f"GameVersion drift: Directory.Build.props XeGameVersion={game_ver} != filelist.xml gameversion={fl_game_ver}")

    return [f"VERSION_SYNC OK (mod={mod_ver}, game={game_ver})"]


def audit_zero_override() -> list[str]:
    pattern = re.compile(r"<\s*Override\b", re.IGNORECASE)
    candidates = list((MOD_DIR / "Content").rglob("*.xml"))
    filelist = MOD_DIR / "filelist.xml"
    if filelist.exists():
        candidates.append(filelist)
    for path in candidates:
        text = path.read_text(encoding="utf-8", errors="replace")
        if pattern.search(text):
            fail(f"Forbidden <Override> tag found in {path.relative_to(MOD_DIR)}")
    return [f"ZERO_OVERRIDE OK (checked={len(candidates)} xml files)"]


def audit_centralized_harmony_runner() -> list[str]:
    patch_call = re.compile(r"\bharmony\s*\.\s*Patch\s*\(")
    allowed = (MOD_DIR / "SharedSource" / "Core" / "XeHarmonyPatchRegistry.cs").resolve()
    violations: list[str] = []
    for sub in ("SharedSource", "ClientSource", "ServerSource"):
        for cs_path in (MOD_DIR / sub).rglob("*.cs"):
            if cs_path.resolve() == allowed:
                continue
            src = cs_path.read_text(encoding="utf-8", errors="replace")
            if patch_call.search(src):
                violations.append(str(cs_path.relative_to(MOD_DIR)))
    if violations:
        fail("Direct harmony.Patch(...) outside XeHarmonyPatchRegistry.cs: " + ", ".join(violations))
    return ["HARMONY_RUNNER_ONLY OK"]


def audit_server_il() -> list[str]:
    server_dll = MOD_DIR / "bin" / "Server" / "XenoEnergistics.Server.dll"
    if not server_dll.exists():
        fail(f"Missing {server_dll}; build mod first")

    fsx = r'''
open System
open System.IO
open System.Reflection.Metadata
open System.Reflection.PortableExecutable
let fs = File.OpenRead(@"''' + str(server_dll) + r'''")
let pe = new PEReader(fs)
let md = pe.GetMetadataReader()
let bad = ResizeArray<string>()
for h in md.TypeReferences do
    let tr = md.GetTypeReference(h)
    let ns = md.GetString(tr.Namespace)
    let name = md.GetString(tr.Name)
    if ns.StartsWith("XenoEnergistics.UI") || ns.StartsWith("XenoEnergistics.Rendering") || ns.StartsWith("Microsoft.Xna.Framework.Graphics") || name.StartsWith("GUI") then
        bad.Add(sprintf "%s.%s" ns name)
if bad.Count > 0 then
    eprintfn "BAD_SERVER_REFS=%A" (bad |> Seq.toList)
    pe.Dispose()
    fs.Dispose()
    exit 1
printfn "SERVER_IL_CLEAN refs=%d" md.TypeReferences.Count
pe.Dispose()
fs.Dispose()
exit 0
'''
    proc = subprocess.run(
        ["dotnet", "fsi", "--quiet"],
        input=fsx,
        text=True,
        capture_output=True,
        encoding="utf-8",
    )
    if proc.returncode != 0:
        fail(f"Server IL audit failed:\n{proc.stdout}\n{proc.stderr}")
    line = next((l.strip() for l in proc.stdout.splitlines() if "SERVER_IL_CLEAN" in l), "SERVER_IL_CLEAN")
    return [line]


def main() -> None:
    lines: list[str] = []
    lines.extend(audit_items_xml())
    lines.extend(audit_texts_and_code_keys())
    lines.extend(audit_version_sync())
    lines.extend(audit_zero_override())
    lines.extend(audit_centralized_harmony_runner())
    lines.extend(audit_server_il())
    for l in lines:
        print(f"[PASS] {l}")


if __name__ == "__main__":
    main()
