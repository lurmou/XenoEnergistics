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
  8. ZERO_WINDOW_RMB (no in-window right-click action shortcuts in ClientSource/UI/*.cs or UI texts)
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

    for sub in ("ClientSource", "SharedSource", "ServerSource"):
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

    widget_reg = MOD_DIR / "SharedSource" / "Display" / "XeDisplayWidgetRegistry.cs"
    if widget_reg.exists():
        wsrc = widget_reg.read_text(encoding="utf-8", errors="replace")
        for m in re.finditer(r'"(xe\.display\.w\.[a-zA-Z0-9_.]+)"', wsrc):
            key = m.group(1)
            referenced_keys.add(key)
            if key not in cn or key not in en:
                missing.append(f"SharedSource/Display/XeDisplayWidgetRegistry.cs: {key}")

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
    if ns.StartsWith("XenoEnergistics.UI") || ns.StartsWith("XenoEnergistics.Rendering") || ns.StartsWith("XenoEnergistics.HudOverlay") || ns.StartsWith("Microsoft.Xna.Framework.Graphics") || ns.StartsWith("Microsoft.Xna.Framework.Input") || name.StartsWith("GUI") || name = "PlayerInput" || name = "SoundPlayer" then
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


def audit_zero_window_rmb() -> list[str]:
    rmb_re = re.compile(r"\b(SecondaryMouseButton\w*|OnSecondaryClicked)\b")
    violations: list[str] = []
    ui_dir = MOD_DIR / "ClientSource" / "UI"
    checked = 0
    for cs_path in sorted(ui_dir.rglob("*.cs")):
        checked += 1
        for idx, line in enumerate(cs_path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
            stripped = line.strip()
            if stripped.startswith("//"):
                continue
            if rmb_re.search(line):
                # Allow only outside-click popover dismissal paired with primary click
                if "PrimaryMouseButtonClicked() || PlayerInput.SecondaryMouseButtonClicked()" in line:
                    continue
                rel = cs_path.relative_to(MOD_DIR).as_posix()
                violations.append(f"{rel}:{idx} -> {stripped}")

    # Also enforce zero in-window RMB shortcut prose in CN & EN localization files
    text_rmb_re = re.compile(r"右键|右-1|\bRMB\b|\bRClick\b|Right-Click|Right Click", re.IGNORECASE)
    allowed_prefixes = (
        "xe.display.msg.",
        "xe.display.hint.",
        "xe.vanilladisplay.hint.",
        "xe.wpower.hint.",
        "entitydescription.xe_packed_fixture",
    )
    texts_checked = 0
    texts_dir = MOD_DIR / "Content" / "Texts"
    for xml_name in ("ChineseSimplified.xml", "English.xml"):
        xml_path = texts_dir / xml_name
        texts_checked += 1
        for el in ET.parse(xml_path).getroot():
            if any(el.tag.startswith(p) for p in allowed_prefixes):
                continue
            txt = el.text or ""
            if text_rmb_re.search(txt):
                violations.append(f"Content/Texts/{xml_name}:{el.tag} -> {txt!r}")

    if violations:
        fail("Forbidden in-window RMB shortcut(s) found:\n  " + "\n  ".join(violations))
    return [f"ZERO_WINDOW_RMB OK (checked={checked} UI files, {texts_checked} text files)"]


def audit_safe_slot_tryput() -> list[str]:
    tryput_slot_re = re.compile(
        r"\.TryPutItem\([^;\n]*,\s*(?:\d+|info\.SlotIndex|liveSlot\.PhysicalSlotIndex|slotIndex)[^;\n]*createNetworkEvent:\s*true"
    )
    violations: list[str] = []
    checked = 0
    for cs_path in sorted((MOD_DIR / "SharedSource").rglob("*.cs")):
        lines = cs_path.read_text(encoding="utf-8", errors="replace").splitlines()
        for idx, line in enumerate(lines, 1):
            stripped = line.strip()
            if stripped.startswith("//"):
                continue
            if tryput_slot_re.search(line):
                checked += 1
                window_start = max(0, idx - 4)
                window = "\n".join(lines[window_start:idx])
                if "CanBePutInSlot" not in window:
                    rel = cs_path.relative_to(MOD_DIR).as_posix()
                    violations.append(f"{rel}:{idx} -> {stripped}")
    if violations:
        fail("Unsafe slot-indexed TryPutItem without CanBePutInSlot guard:\n  " + "\n  ".join(violations))
    return [f"SAFE_SLOT_TRYPUT OK (guarded_calls={checked})"]


def _iter_csharp_methods(src: str) -> list[tuple[str, int, str]]:
    sig_re = re.compile(
        r"^[ \t]*(?:public|private|internal|protected)\s+(?:static\s+|override\s+|virtual\s+|async\s+)*"
        r"[\w<>\[\]?.,\s()]+\s+([A-Za-z_]\w*)\s*\([^;{}]*\)\s*\{",
        re.MULTILINE,
    )
    methods: list[tuple[str, int, str]] = []
    for m in sig_re.finditer(src):
        brace_idx = m.end() - 1
        depth = 0
        pos = brace_idx
        n = len(src)
        while pos < n:
            ch = src[pos]
            if ch == "{":
                depth += 1
            elif ch == "}":
                depth -= 1
                if depth == 0:
                    line_no = src.count("\n", 0, m.start()) + 1
                    methods.append((m.group(1), line_no, src[brace_idx : pos + 1]))
                    break
            pos += 1
    return methods


def audit_external_storage_coverage() -> list[str]:
    storage_dir = MOD_DIR / "SharedSource" / "Storage"
    targets = sorted(storage_dir.glob("XeStorageService.BufferDrain.cs")) + \
        sorted(storage_dir.glob("XeStorageService.PickupRestock.cs")) + \
        sorted(storage_dir.glob("XeStorageService.RefillStations.cs")) + \
        sorted(storage_dir.glob("XeStorageService.Sorting.cs")) + \
        sorted(storage_dir.glob("XeStorageService.Machine*.cs")) + \
        sorted(storage_dir.glob("XeStorageService.ExternalAndSpawn.cs")) + \
        sorted(storage_dir.glob("XeStorageService.ColdStart.cs")) + \
        [storage_dir / "XeTagFilter.cs"]
    raw_scan_re = re.compile(r"\.AllItems\b|\bGetItemsAt\s*\(|\bSnapshotInventoryItems\s*\(|\bXeInventorySnapshot\.Snapshot(?:Slot|All)\s*\(")
    violations: list[str] = []
    methods_checked = 0
    for path in targets:
        if not path.exists():
            fail(f"Missing coverage audit target: {path}")
        src = path.read_text(encoding="utf-8", errors="replace")
        for name, line_no, body in _iter_csharp_methods(src):
            if not raw_scan_re.search(body):
                continue
            methods_checked += 1
            if (
                "XeExternalStorageRegistry" in body
                or "XeContainerLogicalStock" in body
                or "xe-physical-only:" in body
            ):
                continue
            rel = path.relative_to(MOD_DIR).as_posix()
            violations.append(f"{rel}:{line_no} {name}()")
    if violations:
        fail(
            "Container scan method(s) missing XeExternalStorageRegistry/XeContainerLogicalStock "
            "or '// xe-physical-only:' justification:\n  " + "\n  ".join(violations)
        )
    return [f"EXTERNAL_STORAGE_COVERAGE OK (methods_checked={methods_checked}, files={len(targets)})"]


def audit_server_handler_guards() -> list[str]:
    sm_files = sorted((MOD_DIR / "ServerSource" / "Net").glob("ServerMessenger*.cs"))
    if not sm_files:
        fail("Missing ServerMessenger*.cs")
    src = "\n".join(p.read_text(encoding="utf-8", errors="replace") for p in sm_files)
    reg_re = re.compile(r"RegisterHandler<[^>]+>\s*\([^,]+,\s*(\w+)\s*\)")
    handlers = sorted(set(reg_re.findall(src)))
    if not handlers:
        fail("No RegisterHandler handlers found in ServerMessenger*.cs")

    methods = {name: (line_no, body) for name, line_no, body in _iter_csharp_methods(src)}
    unified_guards = (
        "TryBeginTerminalCommand",
        "TryBeginBusOrDriveCommand",
        "TryBeginCharacterCommand",
    )
    for helper in unified_guards:
        if helper not in methods:
            fail(f"Unified guard helper '{helper}' missing from ServerMessenger.cs")
        _, h_body = methods[helper]
        if "IsActiveServerGameplay()" not in h_body:
            fail(f"Unified guard helper '{helper}' missing IsActiveServerGameplay()")
        if "AllowClientRequest(" not in h_body:
            fail(f"Unified guard helper '{helper}' missing AllowClientRequest(")
        if "TryValidateActor(" not in h_body and "TryRequireEligibleCharacter(" not in h_body:
            fail(f"Unified guard helper '{helper}' missing actor guard")

    raw_exec_re = re.compile(r"\bExecute\w*\s*\([^;]*\bclient\.Character\b")
    unified_tokens = tuple(f"{h}(" for h in unified_guards)
    guard_tokens = (
        "TryValidateActor(",
        "TryValidateDisplayClusterActor(",
        "TryRequireEligibleCharacter(",
        "// no-actor-guard:",
    ) + unified_tokens
    violations: list[str] = []
    for h in handlers:
        if h not in methods:
            violations.append(f"Handler '{h}' registered but method body not found")
            continue
        line_no, body = methods[h]
        has_unified = any(tok in body for tok in unified_tokens)
        if not any(tok in body for tok in guard_tokens):
            violations.append(f"ServerMessenger.cs:{line_no} {h}() missing actor guard")
        if not has_unified and "AllowClientRequest(" not in body and "// no-ratelimit:" not in body:
            violations.append(f"ServerMessenger.cs:{line_no} {h}() missing AllowClientRequest or '// no-ratelimit:'")
        if raw_exec_re.search(body):
            violations.append(f"ServerMessenger.cs:{line_no} {h}() passes raw client.Character into Execute*()")
    if violations:
        fail("ServerMessenger handler guard violations:\n  " + "\n  ".join(violations))
    return [f"SERVER_HANDLER_GUARD OK (handlers={len(handlers)})"]


def audit_bounded_decompress() -> list[str]:
    shared_dir = MOD_DIR / "SharedSource"
    stream_re = re.compile(r"\b(?:GZipStream|DeflateStream)\b")
    copyto_re = re.compile(r"\b(?:gzip|deflate)\s*\.\s*CopyTo\s*\(")
    violations: list[str] = []
    files_checked = 0
    for path in sorted(shared_dir.rglob("*.cs")):
        src = path.read_text(encoding="utf-8", errors="replace")
        if not stream_re.search(src):
            continue
        files_checked += 1
        for m in copyto_re.finditer(src):
            line_no = src.count("\n", 0, m.start()) + 1
            rel = path.relative_to(MOD_DIR).as_posix()
            violations.append(f"{rel}:{line_no} unbounded stream CopyTo(); use XeVaultSerializer.CopyBounded()")
    if violations:
        fail("Unbounded decompression detected:\n  " + "\n  ".join(violations))
    return [f"BOUNDED_DECOMPRESS OK (files_checked={files_checked})"]


def audit_safe_sprite_slice() -> list[str]:
    new_sprite_re = re.compile(r"\bnew\s+Sprite\s*\(")
    violations: list[str] = []
    hits = 0
    for root in (MOD_DIR / "ClientSource", MOD_DIR / "SharedSource"):
        if not root.exists():
            continue
        for path in sorted(root.rglob("*.cs")):
            src = path.read_text(encoding="utf-8", errors="replace")
            for m in new_sprite_re.finditer(src):
                hits += 1
                stmt_end = src.find(";", m.start())
                snippet = src[m.start() : (stmt_end if stmt_end != -1 else len(src))]
                if "path:" not in snippet:
                    line_no = src.count("\n", 0, m.start()) + 1
                    rel = path.relative_to(MOD_DIR).as_posix()
                    violations.append(f"{rel}:{line_no} new Sprite() missing 'path:' (breaks Barotrauma textureRefCounts)")
    if violations:
        fail("Unsafe Sprite wrapper(s) detected:\n  " + "\n  ".join(violations))
    return [f"SAFE_SPRITE_SLICE OK (calls={hits})"]


def audit_no_raw_subtype_player() -> list[str]:
    raw_re = re.compile(r"SubmarineType\.Player")
    violations: list[str] = []
    for root in (MOD_DIR / "SharedSource", MOD_DIR / "ClientSource", MOD_DIR / "ServerSource"):
        if not root.exists():
            continue
        for path in sorted(root.rglob("*.cs")):
            rel = path.relative_to(MOD_DIR).as_posix()
            if rel.endswith(("SubmarineBoundaryGuard.cs", "XeConsoleCommands.cs", "XeConsoleCommands.SelfTest.cs", "XePowerSimHarness.cs")):
                continue
            src = path.read_text(encoding="utf-8", errors="replace")
            for m in raw_re.finditer(src):
                line_no = src.count("\n", 0, m.start()) + 1
                violations.append(f"{rel}:{line_no} raw SubmarineType.Player; use SubmarineBoundaryGuard.IsPlayerManagedSubmarine()")
    if violations:
        fail("Raw SubmarineType.Player checks found (blocks player-owned outposts):\n  " + "\n  ".join(violations))
    return ["NO_RAW_SUBTYPE_PLAYER OK"]


def audit_allow_different_type() -> list[str]:
    violations: list[str] = []
    for root in (MOD_DIR / "SharedSource", MOD_DIR / "ClientSource", MOD_DIR / "ServerSource"):
        if not root.exists():
            continue
        for path in sorted(root.rglob("*.cs")):
            rel = path.relative_to(MOD_DIR).as_posix()
            if "/Diagnostics/" in rel:
                continue
            lines = path.read_text(encoding="utf-8", errors="replace").splitlines()
            for idx, raw in enumerate(lines, 1):
                code = raw.split("//", 1)[0]
                if "IsEntityFoundOnThisSub(" in code:
                    window = " ".join(lines[idx - 1 : min(len(lines), idx + 2)])
                    if "includingConnectedSubs: true" in window and "allowDifferentType" not in window:
                        violations.append(f"{rel}:{idx} missing allowDifferentType: true on connected-sub check")
    if violations:
        fail("IsEntityFoundOnThisSub missing allowDifferentType: true:\n  " + "\n  ".join(violations))
    return ["ALLOW_DIFFERENT_TYPE OK"]


def audit_world_entity_interactable() -> list[str]:
    violations: list[str] = []
    raw_re = re.compile(r"\.\s*(?:HiddenInGame|NonInteractable)\b")
    for root in (MOD_DIR / "SharedSource", MOD_DIR / "ClientSource", MOD_DIR / "ServerSource"):
        if not root.exists():
            continue
        for path in sorted(root.rglob("*.cs")):
            rel = path.relative_to(MOD_DIR).as_posix()
            if "/Diagnostics/" in rel or rel.endswith("XeItemPolicy.cs"):
                continue
            for idx, raw in enumerate(path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
                code = raw.split("//", 1)[0]
                if raw_re.search(code):
                    violations.append(f"{rel}:{idx} direct HiddenInGame/NonInteractable check; use XeItemPolicy.IsWorldEntityInteractable()")
    if violations:
        fail("Bypassed XeItemPolicy.IsWorldEntityInteractable():\n  " + "\n  ".join(violations))
    return ["WORLD_ENTITY_INTERACTABLE OK"]


def audit_no_persistent_noninteractable() -> list[str]:
    shared_dir = MOD_DIR / "SharedSource"
    assign_re = re.compile(r"\.NonInteractable\s*=(?!=)")
    violations: list[str] = []
    for path in sorted(shared_dir.rglob("*.cs")):
        rel = path.relative_to(MOD_DIR).as_posix()
        src = path.read_text(encoding="utf-8", errors="replace")
        for line_no, raw_line in enumerate(src.splitlines(), 1):
            code = raw_line.split("//", 1)[0]
            if assign_re.search(code):
                violations.append(f"{rel}:{line_no} mutates save-persistent NonInteractable flag")
    if violations:
        fail("Save-persistent NonInteractable mutation(s) found:\n  " + "\n  ".join(violations))
    return ["NO_PERSISTENT_NONINTERACTABLE OK"]


def audit_no_raw_deconstructor_qualify() -> list[str]:
    # Only explicit component/exclusion reads are allowed; machine qualification must go through
    # XeLinkerComponent.IsVanillaDeconstructor() so research stations are never misclassified.
    allowlist = {
        "SharedSource/Components/XeLinkerComponent.cs",
        "SharedSource/Automation/XeAutomationService.cs",
        "SharedSource/Automation/XeAutomationService.Workers.cs",
        "SharedSource/Automation/XeAutomationService.AutoRules.cs",
        "SharedSource/Display/XeDisplayTelemetryService.cs",
        "SharedSource/Core/XeFixtureRelocatorService.cs",
        "SharedSource/Power/XeWirelessPowerGridService.cs",
        "SharedSource/Storage/XeFloorCollectorService.cs",
        "SharedSource/Network/XeNetworkService.cs",
        "SharedSource/Network/XeNetworkService.LinksAndCommands.cs",
        "SharedSource/Network/XeNetworkService.PowerAndQueries.cs",
        "SharedSource/Network/XeNetworkService.TopologyBuild.cs",
        "SharedSource/AI/XeCleanupOrder.cs",
    }
    raw_re = re.compile(r"GetComponent<Deconstructor>\s*\(")
    violations: list[str] = []
    for root in (MOD_DIR / "SharedSource", MOD_DIR / "ClientSource", MOD_DIR / "ServerSource"):
        if not root.exists():
            continue
        for path in sorted(root.rglob("*.cs")):
            rel = path.relative_to(MOD_DIR).as_posix()
            if "/Diagnostics/" in rel or rel in allowlist:
                continue
            src = path.read_text(encoding="utf-8", errors="replace")
            for m in raw_re.finditer(src):
                line_no = src.count("\n", 0, m.start()) + 1
                violations.append(f"{rel}:{line_no} raw GetComponent<Deconstructor>(); use XeLinkerComponent.IsVanillaDeconstructor()")
    if violations:
        fail("Unchecked GetComponent<Deconstructor>() call(s):\n  " + "\n  ".join(violations))
    return ["NO_RAW_DECONSTRUCTOR_QUALIFY OK"]


def audit_no_raw_ratelimit_and_feedback() -> list[str]:
    sm_files = sorted((MOD_DIR / "ServerSource" / "Net").glob("ServerMessenger*.cs"))
    src = "\n".join(p.read_text(encoding="utf-8", errors="replace") for p in sm_files)
    raw_bucket = re.search(r"AllowClientRequest\([^,]+,\s*(?:bucket:\s*)?\d+", src)
    if raw_bucket:
        fail(f"Raw numeric rate-limit bucket in ServerMessenger*.cs: {raw_bucket.group(0)}")
    if re.search(r"private static void SendFeedback\s*\(\s*Client\s+\w+,\s*ushort\s+\w+,\s*XeCommandResult", src):
        fail("Forbidden 3-arg SendFeedback overload restored in ServerMessenger*.cs (must require sourceTerminalId)")
    return ["NO_RAW_RATELIMIT_AND_FEEDBACK OK"]


def audit_no_silent_cell_clear() -> list[str]:
    path = MOD_DIR / "SharedSource" / "Storage" / "XeVirtualCellStore.cs"
    src = path.read_text(encoding="utf-8", errors="replace")
    methods = {name: body for name, _, body in _iter_csharp_methods(src)}
    body = methods.get("DeserializeV3", "")
    if not body:
        fail("DeserializeV3 method not found in XeVirtualCellStore.cs")
    if re.search(r"\bClear\s*\(", body):
        fail("DeserializeV3 must not call Clear() on corrupt/oversized v3 payload; preserve raw read-only instead")
    return ["NO_SILENT_CELL_CLEAR OK"]


def audit_no_middle_dot_ui() -> list[str]:
    violations: list[str] = []
    for xml_path in sorted((MOD_DIR / "Content" / "Texts").glob("*.xml")):
        for idx, line in enumerate(xml_path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
            if "·" in line:
                violations.append(f"{xml_path.relative_to(MOD_DIR).as_posix()}:{idx}")
    for sub in ("ClientSource", "SharedSource", "ServerSource"):
        root = MOD_DIR / sub
        if not root.exists():
            continue
        for cs_path in sorted(root.rglob("*.cs")):
            rel = cs_path.relative_to(MOD_DIR).as_posix()
            if rel.endswith("XeSearchAndMath.cs"):
                continue
            for idx, line in enumerate(cs_path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
                if line.strip().startswith("//"):
                    continue
                if "·" in line:
                    violations.append(f"{rel}:{idx}")
    if violations:
        fail("Stray middle-dot '·' found in player-facing text/code:\n  " + "\n  ".join(violations[:20]))
    return ["NO_MIDDLE_DOT_UI OK"]


def audit_no_stale_refill_zero_pct() -> list[str]:
    for xml_path in sorted((MOD_DIR / "Content" / "Texts").glob("*.xml")):
        root = ET.parse(xml_path).getroot()
        el = root.find("xe.craft.autorule.refillline")
        txt = (el.text or "") if el is not None else ""
        if "0%" in txt or "%0" in txt:
            fail(f"Stale hardcoded 0% in {xml_path.name} xe.craft.autorule.refillline: {txt!r}")
    return ["NO_STALE_REFILL_ZERO_PCT OK"]


def audit_active_gameplay_postupdate() -> list[str]:
    path = MOD_DIR / "SharedSource" / "Core" / "XeRuntime.cs"
    src = path.read_text(encoding="utf-8", errors="replace")
    methods = {name: body for name, _, body in _iter_csharp_methods(src)}
    guard = methods.get("IsActiveGameplayContext", "")
    post = methods.get("OnPostUpdate", "")
    if not guard or not post:
        fail("Missing IsActiveGameplayContext() or OnPostUpdate() in SharedSource/Core/XeRuntime.cs")
    required_guard_tokens = (
        "Submarine.Unloading",
        "IsRunning",
        "RoundEnding",
        "Screen.Selected != GameMain.GameScreen",
    )
    missing = [tok for tok in required_guard_tokens if tok not in guard]
    if missing:
        fail(f"IsActiveGameplayContext() missing guard token(s): {', '.join(missing)}")
    if "if (!IsActiveGameplayContext())" not in post:
        fail("OnPostUpdate() must return early when !IsActiveGameplayContext()")
    return ["ACTIVE_GAMEPLAY_POSTUPDATE OK"]


def audit_safe_inventory_snapshots() -> list[str]:
    storage_files = sorted((MOD_DIR / "SharedSource" / "Storage").glob("XeStorageService*.cs"))
    src = "\n".join(p.read_text(encoding="utf-8", errors="replace") for p in storage_files)
    methods = {name: body for name, _, body in _iter_csharp_methods(src)}
    body = methods.get("UpdateAccountingForContainer", "")
    if not body:
        fail("Missing UpdateAccountingForContainer() in XeStorageService*.cs")
    if "XeInventorySnapshot.SnapshotSlot(" not in body or "XeInventorySnapshot.SnapshotExternalSlots(" not in body:
        fail("UpdateAccountingForContainer() must use XeInventorySnapshot.SnapshotSlot() and SnapshotExternalSlots()")

    raw_foreach_re = re.compile(r"\bforeach\s*\([^)]+\bin\s+[^)\n]*(?:\.AllItems\b|\.GetItemsAt\s*\()")
    violations: list[str] = []
    for cs_path in sorted((MOD_DIR / "SharedSource" / "Storage").glob("*.cs")):
        if cs_path.name == "XeInventorySnapshot.cs":
            continue
        for idx, line in enumerate(cs_path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
            if line.strip().startswith("//"):
                continue
            if raw_foreach_re.search(line):
                rel = cs_path.relative_to(MOD_DIR).as_posix()
                violations.append(f"{rel}:{idx} -> {line.strip()}")
    if violations:
        fail("Raw foreach over mutable Inventory.AllItems/GetItemsAt found in SharedSource/Storage/:\n  " + "\n  ".join(violations))
    return ["SAFE_INVENTORY_SNAPSHOTS OK"]


def audit_saveable_instance_values() -> list[str]:
    whitelist = {
        ("XeEnergyCellComponent.cs", "CapacityWMin"),
        ("XeEnergyCellComponent.cs", "MaxTransferWatts"),
        ("XeEnergyCellComponent.cs", "MaxChargeWatts"),
    }
    attr_re = re.compile(r"\[Serialize\([^\n]*IsPropertySaveable\.Yes[^\n]*\]")
    prop_re = re.compile(r"^\s*(?:public|internal|protected)\s+[\w<>\[\]?.,]+\s+(\w+)\b")
    violations: list[str] = []
    checked = 0
    for cs_path in sorted((MOD_DIR / "SharedSource" / "Components").glob("*.cs")):
        lines = cs_path.read_text(encoding="utf-8", errors="replace").splitlines()
        for idx, line in enumerate(lines):
            if not attr_re.search(line):
                continue
            if "alwaysUseInstanceValues: true" in line:
                checked += 1
                continue
            prop_name = "?"
            for nxt in range(idx + 1, min(len(lines), idx + 4)):
                m = prop_re.match(lines[nxt])
                if m:
                    prop_name = m.group(1)
                    break
            if (cs_path.name, prop_name) in whitelist:
                checked += 1
                continue
            rel = cs_path.relative_to(MOD_DIR).as_posix()
            violations.append(f"{rel}:{idx + 1} {prop_name} missing alwaysUseInstanceValues: true")
    if violations:
        fail("Saveable component property missing alwaysUseInstanceValues: true:\n  " + "\n  ".join(violations))
    return [f"SAVEABLE_INSTANCE_VALUES OK (checked={checked})"]


def audit_bounded_net_arrays() -> list[str]:
    path = MOD_DIR / "SharedSource" / "Protocol" / "XeNetMessages.cs"
    lines = path.read_text(encoding="utf-8", errors="replace").splitlines()
    violations: list[str] = []
    in_struct = False
    brace_depth = 0
    arr_field_re = re.compile(r"^\s*public\s+[\w.<>]+\[\]\s+(\w+)\s*;")
    for idx, line in enumerate(lines, 1):
        stripped = line.strip()
        if "INetSerializableStruct" in stripped and "struct " in stripped:
            in_struct = True
            brace_depth = 0
        if in_struct:
            brace_depth += line.count("{") - line.count("}")
            m = arr_field_re.match(line)
            if m:
                prev = lines[idx - 2].strip() if idx >= 2 else ""
                if "ArrayMaxSize" not in prev:
                    violations.append(f"XeNetMessages.cs:{idx} {m.group(1)} missing explicit ArrayMaxSize")
            if brace_depth <= 0 and "}" in line:
                in_struct = False
    if violations:
        fail("Unbounded [NetworkSerialize] array field(s):\n  " + "\n  ".join(violations))
    return ["BOUNDED_NET_ARRAYS OK"]


def audit_safe_clamp_bounds() -> list[str]:
    clamp_re = re.compile(r"Math\.Clamp\([^;]*Math\.Min\([^;\n]*(?:sw|sh|GraphicsWidth|GraphicsHeight)\s*-")
    violations: list[str] = []
    for root in (MOD_DIR / "ClientSource" / "UI", MOD_DIR / "ClientSource" / "HudOverlay"):
        if not root.exists():
            continue
        for path in sorted(root.rglob("*.cs")):
            rel = path.relative_to(MOD_DIR).as_posix()
            for idx, line in enumerate(path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
                if clamp_re.search(line) and "Math.Max(" not in line and "MathF.Max(" not in line:
                    violations.append(f"{rel}:{idx} -> {line.strip()}")
    if violations:
        fail("Unguarded Math.Clamp upper bound(s) found:\n  " + "\n  ".join(violations))
    return ["SAFE_CLAMP_BOUNDS OK"]


def audit_safe_item_removed_guards() -> list[str]:
    violations: list[str] = []
    sig_re = re.compile(r"public static void OnItemRemoved\s*\(\s*Item")
    for path in sorted((MOD_DIR / "SharedSource").rglob("*.cs")):
        src = path.read_text(encoding="utf-8", errors="replace")
        if not sig_re.search(src):
            continue
        methods = {name: (line_no, body) for name, line_no, body in _iter_csharp_methods(src)}
        if "OnItemRemoved" not in methods:
            continue
        line_no, body = methods["OnItemRemoved"]
        has_block_helper = (
            "XeRuntime.IsItemRemovalBlocked()" in body
            or "IsItemRemovalBlocked()" in body
            or "XeSessionLifecycle.CanTouchWorldEntities" in body
        )
        if not has_block_helper and ("Submarine.Unloading" not in body or "IsMainThread" not in body):
            rel = path.relative_to(MOD_DIR).as_posix()
            violations.append(f"{rel}:{line_no} OnItemRemoved missing IsMainThread/Submarine.Unloading guard")
    if violations:
        fail("Unguarded OnItemRemoved handler(s):\n  " + "\n  ".join(violations))
    return ["SAFE_ITEM_REMOVED_GUARDS OK"]


def audit_no_raw_main_thread_capture() -> list[str]:
    violations: list[str] = []
    for root_name in ("SharedSource", "ClientSource", "ServerSource"):
        root = MOD_DIR / root_name
        if not root.exists():
            continue
        for path in sorted(root.rglob("*.cs")):
            rel = path.relative_to(MOD_DIR).as_posix()
            src = path.read_text(encoding="utf-8", errors="replace")
            if "CurrentManagedThreadId" not in src:
                continue
            if rel != "SharedSource/Core/XeRuntime.cs":
                violations.append(f"{rel} references CurrentManagedThreadId outside XeRuntime.IsMainThread fallback")
                continue
            if re.search(r"mainThreadId\s*=\s*Environment\.CurrentManagedThreadId", src):
                violations.append(f"{rel} assigns mainThreadId = Environment.CurrentManagedThreadId (Client loader thread trap!)")
    if violations:
        fail("Raw main-thread capture detected:\n  " + "\n  ".join(violations))
    return ["NO_RAW_MAIN_THREAD_CAPTURE OK"]


def audit_no_raw_chevron_glyphs() -> list[str]:
    glyph_re = re.compile(r"[▸▾▶▼]")
    violations: list[str] = []
    for cs_path in sorted((MOD_DIR / "ClientSource" / "UI").rglob("*.cs")):
        for idx, line in enumerate(cs_path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
            stripped = line.strip()
            if stripped.startswith("//"):
                continue
            if glyph_re.search(line):
                violations.append(f"{cs_path.relative_to(MOD_DIR).as_posix()}:{idx} -> {stripped}")
    if violations:
        fail("Raw chevron glyph(s) found in ClientSource/UI (use XeCollapsibleSection / XeUiIcon.ChevronDown):\n  " + "\n  ".join(violations))
    return ["NO_RAW_CHEVRON_GLYPHS OK"]


def audit_no_dropdown_direct_tooltip() -> list[str]:
    direct_re = re.compile(r"DropDown\s*\.\s*ToolTip\s*=")
    ctor_re = re.compile(r"\bnew\s+GUIDropDown\s*\(")
    violations: list[str] = []
    for cs_path in sorted((MOD_DIR / "ClientSource").rglob("*.cs")):
        rel = cs_path.relative_to(MOD_DIR).as_posix()
        lines = cs_path.read_text(encoding="utf-8", errors="replace").splitlines()
        for idx, line in enumerate(lines, 1):
            stripped = line.strip()
            if stripped.startswith("//"):
                continue
            if direct_re.search(line):
                violations.append(f"{rel}:{idx} -> {stripped}")
            if ctor_re.search(line) and rel != "ClientSource/UI/XeUiKit.cs":
                violations.append(f"{rel}:{idx} raw new GUIDropDown (use XeUiKit.CreateDropDown)")
    if violations:
        fail("Direct GUIDropDown tooltip or raw ctor detected:\n  " + "\n  ".join(violations))
    return ["NO_DROPDOWN_DIRECT_TOOLTIP OK"]


def audit_no_ui_raw_power_consumption() -> list[str]:
    pat = re.compile(r"\.PowerConsumption\b")
    violations: list[str] = []
    for cs_path in sorted((MOD_DIR / "ClientSource" / "UI").rglob("*.cs")):
        for idx, line in enumerate(cs_path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
            stripped = line.strip()
            if stripped.startswith("//"):
                continue
            if pat.search(line):
                violations.append(f"{cs_path.relative_to(MOD_DIR).as_posix()}:{idx} -> {stripped}")
    if violations:
        fail("Raw .PowerConsumption read in ClientSource/UI (use XePowerTelemetry):\n  " + "\n  ".join(violations))
    return ["NO_UI_RAW_POWER_CONSUMPTION OK"]


def audit_no_world_overlay_worldrect() -> list[str]:
    targets = (
        MOD_DIR / "SharedSource" / "Components" / "XeRelocatorComponent.Client.cs",
        MOD_DIR / "ClientSource" / "Rendering" / "XeLinkerOverlay.cs",
        MOD_DIR / "ClientSource" / "Rendering" / "XeCabinetLocatorOverlay.cs",
    )
    pat = re.compile(r"\.WorldRect\b")
    violations: list[str] = []
    for path in targets:
        if not path.exists():
            continue
        for idx, line in enumerate(path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
            stripped = line.strip()
            if stripped.startswith("//"):
                continue
            if pat.search(line):
                violations.append(f"{path.relative_to(MOD_DIR).as_posix()}:{idx} -> {stripped}")
    if violations:
        fail("Unrotated .WorldRect in world overlay (use XeWorldOverlayHelper):\n  " + "\n  ".join(violations))
    return ["NO_WORLD_OVERLAY_WORLDRECT OK"]


def audit_no_friendly_team_check() -> list[str]:
    pat = re.compile(r"\bCharacter\.IsOnFriendlyTeam\b")
    violations: list[str] = []
    for root_name in ("SharedSource", "ClientSource", "ServerSource"):
        root = MOD_DIR / root_name
        if not root.exists():
            continue
        for cs_path in sorted(root.rglob("*.cs")):
            for idx, line in enumerate(cs_path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
                stripped = line.strip()
                if stripped.startswith("//"):
                    continue
                if pat.search(line):
                    violations.append(f"{cs_path.relative_to(MOD_DIR).as_posix()}:{idx} -> {stripped}")
    if violations:
        fail("Loose Character.IsOnFriendlyTeam check (use XePermissionGuard):\n  " + "\n  ".join(violations))
    return ["NO_FRIENDLY_TEAM_CHECK OK"]


def audit_no_raw_authority_checks() -> list[str]:
    pat = re.compile(r"\bGameMain\.(?:NetworkMember|IsSingleplayer)\b|\bGameMain\.(?:Server|Client)\s*[!=]=\s*null\b")
    violations: list[str] = []
    for root_name in ("SharedSource", "ClientSource", "ServerSource"):
        root = MOD_DIR / root_name
        if not root.exists():
            continue
        for cs_path in sorted(root.rglob("*.cs")):
            rel = cs_path.relative_to(MOD_DIR).as_posix()
            if rel == "SharedSource/Authority.cs":
                continue
            for idx, line in enumerate(cs_path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
                stripped = line.strip()
                if stripped.startswith("//"):
                    continue
                if pat.search(line):
                    violations.append(f"{rel}:{idx} -> {stripped}")
    if violations:
        fail("Raw GameMain.NetworkMember / IsSingleplayer / Server!=null / Client!=null check outside Authority.cs:\n  " + "\n  ".join(violations))
    return ["NO_RAW_AUTHORITY_CHECKS OK"]


def audit_no_raw_dont_take_literal() -> list[str]:
    pat = re.compile(r'(?:new\s*\(\s*"donttakeitems"\s*\)|"donttakeitems"\s*\.\s*ToIdentifier\s*\(\s*\))', re.IGNORECASE)
    violations: list[str] = []
    for root_name in ("SharedSource", "ClientSource", "ServerSource"):
        root = MOD_DIR / root_name
        if not root.exists():
            continue
        for cs_path in sorted(root.rglob("*.cs")):
            rel = cs_path.relative_to(MOD_DIR).as_posix()
            for idx, line in enumerate(cs_path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
                stripped = line.strip()
                if stripped.startswith("//"):
                    continue
                if pat.search(line):
                    violations.append(f"{rel}:{idx} -> {stripped}")
    if violations:
        fail("Raw 'donttakeitems' Identifier literal (use XeTags.DontTakeItems / Tags.DontTakeItems):\n  " + "\n  ".join(violations))
    return ["NO_RAW_DONT_TAKE_LITERAL OK"]


def audit_no_render_hot_localization() -> list[str]:
    targets = [
        p for p in sorted((MOD_DIR / "ClientSource" / "Rendering").glob("*.cs"))
        if p.name != "XeRenderLabels.cs"
    ]
    hud_renderer = MOD_DIR / "ClientSource" / "HudOverlay" / "XeHudOverlayRenderer.cs"
    if hud_renderer.exists():
        targets.append(hud_renderer)
    pat = re.compile(r"\bTextManager\.Get\w*\s*\(")
    violations: list[str] = []
    for path in targets:
        rel = path.relative_to(MOD_DIR).as_posix()
        for idx, line in enumerate(path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
            stripped = line.strip()
            if stripped.startswith("//"):
                continue
            if pat.search(line):
                violations.append(f"{rel}:{idx} -> {stripped}")
    if violations:
        fail("Per-frame TextManager.Get* in hot renderer (use XeRenderLabels):\n  " + "\n  ".join(violations))
    return [f"NO_RENDER_HOT_LOCALIZATION OK (files={len(targets)})"]


def audit_no_raw_stolen_guard() -> list[str]:
    pat = re.compile(r"\b(?:if\s*\([^)]*\.StolenDuringRound\b|\|\|\s*\w+\.StolenDuringRound\b|\w+\.StolenDuringRound\s*\|\|)")
    violations: list[str] = []
    for root_name in ("SharedSource", "ClientSource", "ServerSource"):
        root = MOD_DIR / root_name
        if not root.exists():
            continue
        for cs_path in sorted(root.rglob("*.cs")):
            rel = cs_path.relative_to(MOD_DIR).as_posix()
            if rel in ("SharedSource/Storage/XeVaultSerializer.cs", "SharedSource/Storage/XeItemPolicy.cs"):
                continue
            for idx, line in enumerate(cs_path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
                stripped = line.strip()
                if stripped.startswith("//") or "xe-stolen-ok:" in line:
                    continue
                if pat.search(line):
                    violations.append(f"{rel}:{idx} -> {stripped}")
    if violations:
        fail("Direct StolenDuringRound guard (use XeVaultSerializer.HasRestrictedOriginOrStealingFlags):\n  " + "\n  ".join(violations))
    return ["NO_RAW_STOLEN_GUARD OK"]


def audit_no_bare_invalid_data_throwerror() -> list[str]:
    pat = re.compile(r"\.ThrowError\s*\(")
    violations: list[str] = []
    for root_name in ("SharedSource", "ClientSource", "ServerSource"):
        root = MOD_DIR / root_name
        if not root.exists():
            continue
        for cs_path in sorted(root.rglob("*.cs")):
            rel = cs_path.relative_to(MOD_DIR).as_posix()
            if rel == "SharedSource/Core/XeLog.cs":
                continue
            for idx, line in enumerate(cs_path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
                if line.strip().startswith("//"):
                    continue
                if pat.search(line):
                    violations.append(f"{rel}:{idx} -> {line.strip()}")
    if violations:
        fail("Direct IDebugConsole.ThrowError outside XeLog.cs (use XeLog.Error / XeLog.InvalidData):\n  " + "\n  ".join(violations))
    return ["NO_RAW_THROWERROR OK"]


def audit_no_raw_unloading_check() -> list[str]:
    pat = re.compile(r"\b(?:Submarine\.Unloading|RoundEnding)\b")
    allowlist = {
        "SharedSource/Core/XeSessionLifecycle.cs",
        "SharedSource/Core/XeRuntime.cs",
    }
    violations: list[str] = []
    for root_name in ("SharedSource", "ClientSource", "ServerSource"):
        root = MOD_DIR / root_name
        if not root.exists():
            continue
        for cs_path in sorted(root.rglob("*.cs")):
            rel = cs_path.relative_to(MOD_DIR).as_posix()
            if rel in allowlist or "/Diagnostics/" in rel:
                continue
            for idx, line in enumerate(cs_path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
                code = line.split("//", 1)[0]
                if pat.search(code):
                    violations.append(f"{rel}:{idx} -> {line.strip()}")
    if violations:
        fail("Raw Submarine.Unloading/RoundEnding check (use XeSessionLifecycle.IsUnloading / IsUnloadingOrRoundEnding):\n  " + "\n  ".join(violations))
    return ["NO_RAW_UNLOADING_CHECK OK"]


def audit_client_s2c_drop_guard() -> list[str]:
    path = MOD_DIR / "ClientSource" / "Net" / "ClientMessenger.cs"
    src = path.read_text(encoding="utf-8", errors="replace")
    reg_re = re.compile(r"RegisterHandler<[^>]+>\s*\([^,]+,\s*(\w+)\s*\)")
    handlers = sorted(set(reg_re.findall(src)))
    methods = {name: (line_no, body) for name, line_no, body in _iter_csharp_methods(src)}
    violations: list[str] = []
    for h in handlers:
        if h not in methods:
            violations.append(f"ClientMessenger.cs: registered handler '{h}' not found")
            continue
        line_no, body = methods[h]
        if "ShouldDropIncomingPacket()" not in body and "XeSessionLifecycle.IsUnloading" not in body:
            violations.append(f"ClientMessenger.cs:{line_no} {h}() missing ShouldDropIncomingPacket() guard")
    if violations:
        fail("ClientMessenger S2C handler(s) missing unload/round-end drop guard:\n  " + "\n  ".join(violations))
    return [f"CLIENT_S2C_DROP_GUARD OK (handlers={len(handlers)})"]


def audit_no_raw_json_options() -> list[str]:
    pat = re.compile(r"\bnew\s+(?:System\.Text\.Json\.)?JsonSerializerOptions\b")
    violations: list[str] = []
    for root_name in ("SharedSource", "ClientSource", "ServerSource"):
        root = MOD_DIR / root_name
        if not root.exists():
            continue
        for cs_path in sorted(root.rglob("*.cs")):
            rel = cs_path.relative_to(MOD_DIR).as_posix()
            if rel == "SharedSource/Core/XeEntityAnchor.cs":
                continue
            for idx, line in enumerate(cs_path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
                code = line.split("//", 1)[0]
                if pat.search(code):
                    violations.append(f"{rel}:{idx} -> {line.strip()}")
    if violations:
        fail("Raw new JsonSerializerOptions outside XeEntityAnchor.cs (use XePersistentJson.DefaultOptions):\n  " + "\n  ".join(violations))
    return ["NO_RAW_JSON_OPTIONS OK"]


def audit_no_raw_ui_color() -> list[str]:
    pat = re.compile(r"\bnew\s+(?:Microsoft\.Xna\.Framework\.)?Color\s*\(|\bColor\s+\w+\s*=\s*new\s*\(")
    violations: list[str] = []
    for cs_path in sorted((MOD_DIR / "ClientSource").rglob("*.cs")):
        rel = cs_path.relative_to(MOD_DIR).as_posix()
        if cs_path.name == "XeUiPalette.cs":
            continue
        for idx, line in enumerate(cs_path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
            stripped = line.strip()
            if stripped.startswith("//") or "xe-color-ok:" in line:
                continue
            if pat.search(line):
                violations.append(f"{rel}:{idx} -> {stripped}")
    if violations:
        fail("Raw Color constructor in ClientSource/ (use XeUiPalette or '// xe-color-ok:'):\n  " + "\n  ".join(violations[:25]))
    return ["NO_RAW_UI_COLOR OK"]


def audit_no_raw_ui_widget_ctor() -> list[str]:
    pat = re.compile(r"\bnew\s+GUI(?:Button|TickBox|TextBox|ListBox)\s*\(")
    violations: list[str] = []
    for cs_path in sorted((MOD_DIR / "ClientSource" / "UI").rglob("*.cs")):
        rel = cs_path.relative_to(MOD_DIR).as_posix()
        if cs_path.name == "XeUiKit.cs":
            continue
        for idx, line in enumerate(cs_path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
            stripped = line.strip()
            if stripped.startswith("//") or "xe-widget-ok:" in line:
                continue
            if pat.search(line):
                violations.append(f"{rel}:{idx} -> {stripped}")
    if violations:
        fail("Raw GUI widget constructor in ClientSource/UI/ (use XeUiKit.Create* or '// xe-widget-ok:'):\n  " + "\n  ".join(violations[:25]))
    return ["NO_RAW_UI_WIDGET_CTOR OK"]


def audit_ssot_primitives_present() -> list[str]:
    required = (
        "SharedSource/Core/XeIds.cs",
        "SharedSource/Core/XeLog.cs",
        "SharedSource/Core/XeTickCadence.cs",
        "SharedSource/Core/XeModuleCatalog.cs",
        "SharedSource/Core/XeControllerBlobStore.cs",
        "SharedSource/Network/SubmarineEntityIndex.cs",
        "SharedSource/Display/XeDisplayWidgetRegistry.cs",
        "ClientSource/Rendering/XeRenderLabels.cs",
    )
    missing = [r for r in required if not (MOD_DIR / r).exists()]
    if missing:
        fail("Missing required SSOT foundation files:\n  " + "\n  ".join(missing))
    return [f"SSOT_PRIMITIVES_PRESENT OK ({len(required)}/{len(required)})"]


_DEFAULT_FILE_LINE_CAP = 650

# Legacy ratchet baseline (current lines + 25 headroom). Lower when files shrink; never raise without splitting.
_LEGACY_FILE_LINE_RATCHET: dict[str, int] = {
    "SharedSource/Core/XeContracts.cs": 2287,
    "SharedSource/Power/XeWirelessPowerGridService.cs": 2030,
    "SharedSource/Storage/XeVirtualCellStore.cs": 1875,
    "SharedSource/Automation/XeAutomationService.Workers.cs": 1859,
    "SharedSource/Protocol/XeNetMessages.cs": 1814,
    "SharedSource/Diagnostics/XeConsoleCommands.SelfTest.cs": 1781,
    "ClientSource/UI/XeTerminalUiBuilder.cs": 1734,
    "SharedSource/Components/XeControllerComponent.cs": 1652,
    "ClientSource/UI/XeStorageGridView.cs": 1549,
    "SharedSource/Core/XeFixtureRelocatorService.cs": 1384,
    "SharedSource/Diagnostics/XePowerSimHarness.cs": 1336,
    "SharedSource/Core/XeConsoleCommands.cs": 1324,
    "ClientSource/Net/ClientMessenger.cs": 1300,
    "SharedSource/Automation/XeAutomationService.AutoRules.cs": 1294,
    "ClientSource/Rendering/XeDisplayWorldRenderer.cs": 1222,
    "ClientSource/HudOverlay/XeHudCanvasEditor.cs": 1141,
    "ClientSource/UI/TerminalViewModel.cs": 1134,
    "ClientSource/UI/XeUiKit.cs": 1105,
    "SharedSource/Storage/XeVaultSerializer.cs": 1087,
    "SharedSource/Storage/XeStorageService.Sorting.cs": 1078,
    "SharedSource/Automation/XeAutomationService.cs": 1057,
    "SharedSource/Automation/XeCraftingPlanner.cs": 1051,
    "SharedSource/Diagnostics/XeStressFloodService.cs": 1042,
    "SharedSource/Storage/XeItemVariantHelper.cs": 1009,
    "ClientSource/UI/XeCraftingTab.Catalog.cs": 976,
    "ClientSource/UI/XeNetworkManagerTab.NodeList.cs": 960,
    "SharedSource/Storage/XeStorageService.ValidationAndHelpers.cs": 953,
    "ClientSource/UI/XeCraftingTab.cs": 945,
    "ClientSource/UI/XeNetworkManagerTab.Editors.cs": 944,
    "SharedSource/Storage/XeTagFilter.cs": 933,
    "ClientSource/UI/XeNetworkManagerTab.ContentsTree.cs": 932,
    "ClientSource/UI/XeCraftingTab.LayoutAndQty.cs": 928,
    "SharedSource/Storage/XeStorageService.PlayerTransfer.cs": 905,
    "ClientSource/UI/XePowerCoreTab.cs": 899,
    "SharedSource/Power/XeEnergyPoolService.cs": 895,
    "ClientSource/UI/XeSubmarineMinimapWidget.cs": 880,
    "ServerSource/Net/ServerMessenger.StorageAndLinks.cs": 872,
    "ClientSource/UI/XeCraftingTab.RecipeDetail.cs": 868,
    "SharedSource/Network/XeGrid.cs": 864,
    "ClientSource/UI/XeDisplayEditorUiBuilder.cs": 862,
    "SharedSource/Storage/XeStorageService.Mounts.cs": 860,
    "SharedSource/Display/XeDisplayModels.cs": 853,
    "ClientSource/UI/XeCabinetQuickRuleOverlay.cs": 850,
    "SharedSource/Compat/IoStorageSlotStackAdapter.cs": 848,
    "SharedSource/Storage/XeStorageService.MachinePull.cs": 845,
    "ClientSource/UI/XeNetworkManagerTab.cs": 835,
    "SharedSource/Storage/XeStorageService.PickupRestock.cs": 822,
    "SharedSource/Core/XeVanillaIntegrationBridge.Store.cs": 816,
    "ServerSource/Net/ServerMessenger.cs": 801,
    "SharedSource/Storage/XeStorageService.VanillaQueries.cs": 789,
    "SharedSource/Display/XeDisplayTelemetryService.cs": 777,
    "ClientSource/UI/XeNetworkManagerTab.RuleEditor.cs": 775,
    "ClientSource/UI/XePowerCoreTab.Popovers.cs": 775,
    "ClientSource/UI/XeCraftingTab.JobMonitor.cs": 772,
    "SharedSource/Storage/XeStorageService.BufferDrain.cs": 768,
    "SharedSource/Network/XeNetworkService.LinksAndCommands.cs": 766,
    "ClientSource/UI/XeDisplayEditorUiBuilder.Inspector.cs": 758,
    "SharedSource/Storage/XeStorageService.AiAndLocate.cs": 756,
    "SharedSource/Storage/XeConditionStorageBridge.cs": 739,
    "SharedSource/Storage/XeStorageService.cs": 738,
    "SharedSource/Display/XeHudLayoutCore.cs": 737,
    "SharedSource/Core/XeHarmonyPatches.cs": 725,
    "SharedSource/Storage/XeStorageService.VirtualCells.cs": 699,
    "ClientSource/UI/XeNetworkManagerTab.RefreshAndSelection.cs": 681,
}


def audit_file_line_ratchet() -> list[str]:
    violations: list[str] = []
    checked = 0
    for root_name in ("ClientSource", "SharedSource", "ServerSource"):
        root = MOD_DIR / root_name
        if not root.exists():
            continue
        for cs_path in sorted(root.rglob("*.cs")):
            rel = cs_path.relative_to(MOD_DIR).as_posix()
            n_lines = len(cs_path.read_text(encoding="utf-8", errors="replace").splitlines())
            cap = _LEGACY_FILE_LINE_RATCHET.get(rel, _DEFAULT_FILE_LINE_CAP)
            checked += 1
            if n_lines > cap:
                violations.append(f"{rel}: {n_lines} lines > cap {cap} (split into cohesive partial files)")
    if violations:
        fail("FILE_LINE_RATCHET violated:\n  " + "\n  ".join(violations))
    return [f"FILE_LINE_RATCHET OK (checked={checked}, legacy={len(_LEGACY_FILE_LINE_RATCHET)}, default_cap={_DEFAULT_FILE_LINE_CAP})"]


def audit_no_duplicate_machine_bridge_resolver() -> list[str]:
    ui_dir = MOD_DIR / "ClientSource" / "UI"
    violations: list[str] = []
    for cs_path in sorted(ui_dir.glob("*.cs")):
        if cs_path.name == "XeVanillaMachineUiHelper.cs":
            continue
        src = cs_path.read_text(encoding="utf-8", errors="replace")
        rel = cs_path.relative_to(MOD_DIR).as_posix()
        if re.search(r"\bFindHeaderRow\s*\(", src):
            violations.append(f"{rel}: defines FindHeaderRow() (use XeVanillaMachineUiHelper.FindSectionHeaderRow)")
        if "XeNodeRegistry.GetControllers(" in src and "ResolveGridForTerminal(" in src:
            violations.append(f"{rel}: duplicates controller/grid resolution (use XeVanillaMachineUiHelper.TryResolveManagedMachineGrid)")
    if violations:
        fail("Duplicate vanilla machine bridge helper detected:\n  " + "\n  ".join(violations))
    return ["NO_DUPLICATE_MACHINE_BRIDGE_RESOLVER OK"]


def audit_feature_matrix_anchors() -> list[str]:
    matrix_path = MOD_DIR / "docs" / "FEATURE_MATRIX.md"
    if not matrix_path.exists():
        fail("Missing docs/FEATURE_MATRIX.md")
    text = matrix_path.read_text(encoding="utf-8", errors="replace")
    tokens = re.findall(r"`([^`]+)`", text)

    test_files: set[str] = set()
    test_classes: set[str] = set()
    for tdir in ("Tests", "Tests.Client"):
        root = MOD_DIR / tdir
        if not root.exists():
            continue
        for p in root.rglob("*.cs"):
            test_files.add(p.stem)
            content = p.read_text(encoding="utf-8", errors="replace")
            for m in re.finditer(r"\bclass\s+(\w+Tests)\b", content):
                test_classes.add(m.group(1))

    missing: list[str] = []
    checked_paths = 0
    checked_tests = 0
    for tok in tokens:
        if tok.startswith(("ClientSource/", "SharedSource/", "ServerSource/", "docs/", "tools/")) and (tok.endswith(".cs") or tok.endswith("/")):
            checked_paths += 1
            target = MOD_DIR / tok.rstrip("/")
            if not target.exists():
                missing.append(f"path '{tok}' does not exist")
        elif re.fullmatch(r"[A-Z]\w*Tests", tok):
            checked_tests += 1
            if tok not in test_files and tok not in test_classes:
                missing.append(f"test class/file '{tok}' not found under Tests/ or Tests.Client/")
    if missing:
        fail("FEATURE_MATRIX_ANCHORS broken references:\n  " + "\n  ".join(missing))
    return [f"FEATURE_MATRIX_ANCHORS OK (paths={checked_paths}, tests={checked_tests})"]


def audit_no_scattered_interact_distance() -> list[str]:
    hardcoded_re = re.compile(r"\bMaxFallbackInteractDistance\s*=\s*\d")
    raw_can_interact_re = re.compile(r"\.CanInteractWith\([^)]*checkLinked:\s*false\)")
    violations: list[str] = []
    for root_name in ("SharedSource", "ServerSource"):
        root = MOD_DIR / root_name
        if not root.exists():
            continue
        for cs_path in sorted(root.rglob("*.cs")):
            rel = cs_path.relative_to(MOD_DIR).as_posix()
            if rel.endswith("SubmarineBoundaryGuard.cs") or "/AI/" in rel or "/Diagnostics/" in rel:
                continue
            for idx, line in enumerate(cs_path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
                code = line.split("//", 1)[0]
                if hardcoded_re.search(code):
                    violations.append(f"{rel}:{idx} -> hardcoded MaxFallbackInteractDistance (reference SubmarineBoundaryGuard.MaxInteractionDistance)")
                if raw_can_interact_re.search(code):
                    violations.append(f"{rel}:{idx} -> raw CanInteractWith(..., checkLinked: false) (use SubmarineBoundaryGuard.CanInteract)")
    if violations:
        fail("NO_SCATTERED_INTERACT_DISTANCE violated:\n  " + "\n  ".join(violations))
    return ["NO_SCATTERED_INTERACT_DISTANCE OK"]


def audit_no_raw_container_has_required() -> list[str]:
    pat = re.compile(r"\.HasRequiredItems\s*\(")
    violations: list[str] = []
    for root_name in ("SharedSource", "ClientSource", "ServerSource"):
        root = MOD_DIR / root_name
        if not root.exists():
            continue
        for cs_path in sorted(root.rglob("*.cs")):
            rel = cs_path.relative_to(MOD_DIR).as_posix()
            if rel == "SharedSource/Core/XePermissionGuard.cs":
                continue
            for idx, line in enumerate(cs_path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
                code = line.split("//", 1)[0]
                if not pat.search(code):
                    continue
                if "_hookedHoldable.HasRequiredItems(" in code:
                    continue
                violations.append(f"{rel}:{idx} -> {code.strip()}")
    if violations:
        fail("NO_RAW_CONTAINER_HAS_REQUIRED violated (use XePermissionGuard.CanAccessContainer):\n  " + "\n  ".join(violations))
    return ["NO_RAW_CONTAINER_HAS_REQUIRED OK"]


def main() -> None:
    lines: list[str] = []
    lines.extend(audit_items_xml())
    lines.extend(audit_texts_and_code_keys())
    lines.extend(audit_version_sync())
    lines.extend(audit_zero_override())
    lines.extend(audit_centralized_harmony_runner())
    lines.extend(audit_server_il())
    lines.extend(audit_zero_window_rmb())
    lines.extend(audit_safe_slot_tryput())
    lines.extend(audit_external_storage_coverage())
    lines.extend(audit_server_handler_guards())
    lines.extend(audit_bounded_decompress())
    lines.extend(audit_safe_sprite_slice())
    lines.extend(audit_no_raw_subtype_player())
    lines.extend(audit_allow_different_type())
    lines.extend(audit_world_entity_interactable())
    lines.extend(audit_no_persistent_noninteractable())
    lines.extend(audit_no_raw_deconstructor_qualify())
    lines.extend(audit_no_raw_ratelimit_and_feedback())
    lines.extend(audit_no_silent_cell_clear())
    lines.extend(audit_no_middle_dot_ui())
    lines.extend(audit_no_stale_refill_zero_pct())
    lines.extend(audit_active_gameplay_postupdate())
    lines.extend(audit_safe_inventory_snapshots())
    lines.extend(audit_saveable_instance_values())
    lines.extend(audit_bounded_net_arrays())
    lines.extend(audit_safe_clamp_bounds())
    lines.extend(audit_safe_item_removed_guards())
    lines.extend(audit_no_raw_main_thread_capture())
    lines.extend(audit_no_raw_chevron_glyphs())
    lines.extend(audit_no_dropdown_direct_tooltip())
    lines.extend(audit_no_ui_raw_power_consumption())
    lines.extend(audit_no_world_overlay_worldrect())
    lines.extend(audit_no_friendly_team_check())
    lines.extend(audit_no_raw_authority_checks())
    lines.extend(audit_no_raw_dont_take_literal())
    lines.extend(audit_no_render_hot_localization())
    lines.extend(audit_no_raw_stolen_guard())
    lines.extend(audit_no_bare_invalid_data_throwerror())
    lines.extend(audit_no_raw_unloading_check())
    lines.extend(audit_client_s2c_drop_guard())
    lines.extend(audit_no_raw_json_options())
    lines.extend(audit_no_raw_ui_color())
    lines.extend(audit_no_raw_ui_widget_ctor())
    lines.extend(audit_ssot_primitives_present())
    lines.extend(audit_file_line_ratchet())
    lines.extend(audit_no_duplicate_machine_bridge_resolver())
    lines.extend(audit_feature_matrix_anchors())
    lines.extend(audit_no_scattered_interact_distance())
    lines.extend(audit_no_raw_container_has_required())
    for l in lines:
        print(f"[PASS] {l}")


if __name__ == "__main__":
    main()
