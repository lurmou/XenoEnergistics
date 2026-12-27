#!/usr/bin/env python3
"""
Reusable Barotrauma vanilla integration & XenoEnergistics UI hygiene audit tool.
Requires decompiled Barotrauma source at D:/Project/BarotraumaSource/{Client,Server}.

Usage:
    python tools/audit-vanilla-hooks.py
    python tools/audit-vanilla-hooks.py --json out.json
"""
from __future__ import annotations

import argparse
import json
import os
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

MOD_DIR = Path(__file__).resolve().parent.parent
_VANILLA_ROOT = Path(os.environ.get("BAROTRAUMA_SOURCE_DIR", r"D:\Project\BarotraumaSource"))
VANILLA_CLIENT = _VANILLA_ROOT / "Client"
VANILLA_SERVER = _VANILLA_ROOT / "Server"

DOMAINS: dict[str, list[tuple[str, str]]] = {
    "Store & Economy": [
        ("Store", "UpdateOwnedItems"),
        ("Store", "RefreshItemsToSellFromSub"),
        ("Store", "RefreshItemsToSell"),
        ("Store", "BuyItems"),
        ("Store", "SellItems"),
        ("Store", "BuyBackSoldItems"),
        ("CargoManager", "PurchaseItems"),
        ("CargoManager", "DeliverItemsToCharacter"),
        ("CargoManager", "SellItems"),
        ("CargoManager", "BuyBackSoldItems"),
        ("CargoManager", "GetSellableItemsFromSub"),
        ("CargoManager", "GetSellableItems"),
        ("UpgradeResourceCost", "HasResources"),
        ("UpgradeResourceCost", "TryTakeResources"),
        ("UpgradeManager", "PurchaseUpgrade"),
        ("UpgradeManager", "TryPurchaseUpgrade"),
    ],
    "Container & Tags": [
        ("ItemContainer", "Select"),
        ("ItemContainer", "UpdateHUDComponentSpecific"),
        ("ItemContainer", "CreateGUI"),
        ("ItemContainer", "CreateTagSelectionPopup"),
        ("ItemContainer", "RefreshGUIIfOutdated"),
        ("ContainerTagPrefab", "SetTags"),
        ("ContainerTagPrefab", "GetSelectableTags"),
        ("ContainerTagPrefab", "GetDisplayedTags"),
        ("Item", "TagsVersion"),
    ],
    "Crafting & Machines": [
        ("Fabricator", "Select"),
        ("Fabricator", "UpdateHUDComponentSpecific"),
        ("Fabricator", "HasRequiredItems"),
        ("Fabricator", "StartFabricating"),
        ("Fabricator", "CreateRecipeGUI"),
        ("Deconstructor", "Deconstruct"),
        ("Deconstructor", "Update"),
        ("Deconstructor", "PutItemInOutput"),
        ("ResearchStation", "Combine"),
        ("ResearchStation", "Update"),
        ("Item", "Combine"),
    ],
    "AI Crew & Orders": [
        ("AIObjectiveGetItem", "HandlePotentialItems"),
        ("AIObjectiveGetItem", "CheckItem"),
        ("AIObjectiveGetItem", "FindItem"),
        ("AIObjectiveCleanupItem", "GetTargetContainer"),
        ("AIObjectiveCleanupItem", "Act"),
        ("AIObjectiveCleanupItems", "FindItemsToClean"),
        ("AIObjectiveLoadItems", "CheckItem"),
        ("AIObjectiveLoadItem", "Act"),
        ("AIObjectiveFindDivingGear", "ReportOxygenTankCount"),
        ("AIObjectiveFixLeak", "ReportWeldingFuelTankCount"),
        ("AIObjectiveTreatCharacter", "FindTreatment"),
        ("AIObjectiveRescueAll", "GetItem"),
        ("Order", "CreateOrder"),
    ],
    "Missions & Sub Switching": [
        ("MineralMission", "EnoughHaveBeenCollected"),
        ("MineralMission", "AnyAreUncollected"),
        ("MineralMission", "EndMissionSpecific"),
        ("CargoMission", "UpdateMissionSpecific"),
        ("CargoMission", "EndMissionSpecific"),
        ("SalvageMission", "UpdateMissionSpecific"),
        ("SalvageMission", "EndMissionSpecific"),
        ("CampaignMode", "SwitchSubmarine"),
        ("CampaignMode", "EndRound"),
        ("SubmarineInfo", "SaveAs"),
        ("Submarine", "SwitchSub"),
        ("Submarine", "GetItems"),
    ],
    "Ship Subsystems & Alerts": [
        ("Submarine", "CheckFuel"),
        ("ReactorBase", "ReportFuelRodCount"),
        ("Reactor", "Update"),
        ("Turret", "CheckRemainingAmmo"),
        ("MiniMap", "CreateGUI"),
        ("MiniMap", "SearchItems"),
        ("Powered", "UpdatePower"),
        ("Powered", "ValidPowerConnection"),
        ("Powered", "UpdateGrids"),
        ("CharacterHealth", "Update"),
        ("CharacterHealth", "OnItemClicked"),
    ],
    "Inventory & Interaction": [
        ("Inventory", "UpdateDragging"),
        ("CharacterInventory", "GetQuickUseAction"),
        ("Item", "TryInteract"),
        ("Item", "Remove"),
        ("Wire", "Connect"),
        ("Wire", "RemoveConnection"),
        ("Holdable", "GetAttachPosition"),
        ("Holdable", "CanBeAttached"),
        ("CharacterHUD", "Draw"),
        ("CharacterHUD", "Update"),
        ("CharacterHUD", "AddToGUIUpdateList"),
        ("Camera", "MoveCamera"),
        ("GUI", "Update"),
    ],
}

# Non-window handheld world tools allowed to mention RMB in localization
WORLD_TOOL_KEY_PREFIXES = (
    "xe.display.msg.",
    "xe.display.hint.",
    "xe.vanilladisplay.hint.",
    "xe.wpower.hint.",
    "entitydescription.xe_packed_fixture",
)


def parse_registered_hooks() -> list[dict]:
    reg_path = MOD_DIR / "SharedSource" / "Core" / "XeHarmonyPatchRegistry.cs"
    src = reg_path.read_text(encoding="utf-8", errors="replace")
    pat = re.compile(
        r'new\(\s*"(?P<owner>[^"]+)"\s*,\s*"(?P<patch>[^"]+)"\s*,\s*XeHarmonyPatchKind\.(?P<kind>\w+)\s*,'
        r'\s*"(?P<target_type>[^"]+)"\s*,\s*"(?P<target_method>[^"]+)"\s*,\s*(?P<param_count>\w+)\s*,'
        r'\s*XeHarmonyPatchScope\.(?P<scope>\w+)'
    )
    hooks = []
    for m in pat.finditer(src):
        full_type = m.group("target_type")
        short_type = full_type.split(".")[-1]
        hooks.append({
            "owner": m.group("owner"),
            "patch": m.group("patch"),
            "kind": m.group("kind"),
            "target_type": full_type,
            "short_type": short_type,
            "target_method": m.group("target_method"),
            "scope": m.group("scope"),
        })
    return hooks


def find_vanilla_symbol(type_name: str, member_name: str) -> list[str]:
    hits: list[str] = []
    for root in (VANILLA_CLIENT, VANILLA_SERVER):
        if not root.exists():
            continue
        label = root.name
        candidates = list(root.rglob(f"{type_name}.cs"))
        for c in candidates:
            text = c.read_text(encoding="utf-8", errors="replace")
            if re.search(rf"\b{re.escape(member_name)}\b", text):
                rel = c.relative_to(root)
                hits.append(f"{label}/{rel}")
                break
    return hits


def scan_vanilla_coverage(hooks: list[dict]) -> dict:
    hook_index: dict[tuple[str, str], list[dict]] = {}
    for h in hooks:
        hook_index.setdefault((h["short_type"], h["target_method"]), []).append(h)

    report: dict[str, list[dict]] = {}
    for domain, pairs in DOMAINS.items():
        rows = []
        for tname, mname in pairs:
            matched = hook_index.get((tname, mname), [])
            # Also match contains-style lambda hooks
            if not matched:
                for (st, tm), hs in hook_index.items():
                    if st == tname and mname in tm:
                        matched = hs
                        break
            sources = find_vanilla_symbol(tname, mname)
            rows.append({
                "type": tname,
                "method": mname,
                "hooked": bool(matched),
                "hooks": [f"{h['kind']}:{h['patch']} ({h['scope']})" for h in matched],
                "vanilla_files": sources,
            })
        report[domain] = rows
    return report


def audit_ui_hygiene() -> dict:
    ui_dir = MOD_DIR / "ClientSource" / "UI"
    rmb_hits: list[str] = []
    fixed_size_warnings: list[str] = []
    hidden_layout_warnings: list[str] = []
    stale_control_hits: list[str] = []

    rmb_re = re.compile(r"\b(SecondaryMouseButton\w*|OnSecondaryClicked)\b")
    rt_point_re = re.compile(r"new\s+RectTransform\s*\(\s*new\s+Point\s*\([^)]*\)[^;]{0,160}\)")
    visible_assign_re = re.compile(r"^\s*(?P<var>[a-zA-Z_]\w*)\s*=\s*new\s+GUI(?:LayoutGroup|Frame)\b")
    evict_re = re.compile(r"(busEvictEmptyTick|0%\s*换充|0%\s*Swap)")

    for cs in sorted(ui_dir.rglob("*.cs")):
        rel = cs.relative_to(MOD_DIR).as_posix()
        lines = cs.read_text(encoding="utf-8", errors="replace").splitlines()
        full = "\n".join(lines)
        for idx, line in enumerate(lines, 1):
            stripped = line.strip()
            if stripped.startswith("//"):
                continue
            if rmb_re.search(line):
                is_dismiss = "PrimaryMouseButtonClicked() || PlayerInput.SecondaryMouseButtonClicked()" in line
                rmb_hits.append(f"{rel}:{idx} [{'dismiss' if is_dismiss else 'ACTION'}] {stripped}")
            if evict_re.search(line):
                stale_control_hits.append(f"{rel}:{idx} {stripped}")
            if "new RectTransform(new Point(" in line:
                window = " ".join(lines[idx - 1 : min(len(lines), idx + 4)])
                if "isFixedSize: true" not in window and "GUI.Canvas" not in window and "root.RectTransform" not in window and "parent.RectTransform" not in window:
                    fixed_size_warnings.append(f"{rel}:{idx} {stripped}")

        # Check Visible = <var/false> blocks that don't also set IgnoreLayoutGroups in the full initializer block
        for m in re.finditer(r"(\w+)\s*=\s*new\s+GUI(?:LayoutGroup|Frame)\s*\((?:[^;]|[\r\n]){0,300}?\{([^}]*)\}", full):
            var_name = m.group(1)
            init_body = m.group(2)
            vm = re.search(r"Visible\s*=\s*(false|rawExprExpanded)", init_body)
            if not vm:
                continue
            vis_expr = vm.group(1)
            if "IgnoreLayoutGroups" not in init_body:
                line_no = full[: m.start()].count("\n") + 1
                after = full[m.end() : m.end() + 250]
                if f"{var_name}.IgnoreLayoutGroups" not in after:
                    hidden_layout_warnings.append(f"{rel}:{line_no} {var_name} (Visible={vis_expr}) missing IgnoreLayoutGroups")

    # Scan CN & EN texts for remaining RMB prose outside world tools
    text_rmb_hits: list[str] = []
    rmb_text_re = re.compile(r"(右键|右-1|右\s*[-+]|RMB|RClick|Right-Click)", re.IGNORECASE)
    for fname in ("ChineseSimplified.xml", "English.xml"):
        path = MOD_DIR / "Content" / "Texts" / fname
        if not path.exists():
            continue
        root = ET.parse(path).getroot()
        for el in root:
            key = el.tag
            val = el.text or ""
            if any(key.startswith(p) for p in WORLD_TOOL_KEY_PREFIXES):
                continue
            if rmb_text_re.search(val):
                text_rmb_hits.append(f"{fname}: <{key}> {val}")

    return {
        "rmb_code_hits": rmb_hits,
        "rmb_text_hits": text_rmb_hits,
        "fixed_size_warnings": fixed_size_warnings,
        "hidden_layout_warnings": hidden_layout_warnings,
        "stale_control_hits": stale_control_hits,
    }


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--json", type=Path, help="Optional JSON output path")
    args = parser.parse_args()

    hooks = parse_registered_hooks()
    coverage = scan_vanilla_coverage(hooks)
    ui = audit_ui_hygiene()

    data = {
        "vanilla_client_present": VANILLA_CLIENT.exists(),
        "vanilla_server_present": VANILLA_SERVER.exists(),
        "registered_hook_count": len(hooks),
        "coverage": coverage,
        "ui_hygiene": ui,
    }

    if args.json:
        args.json.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")

    print(f"Registered Harmony hooks: {len(hooks)}")
    print(f"Vanilla Client decomp: {'OK' if VANILLA_CLIENT.exists() else 'MISSING'} | Server decomp: {'OK' if VANILLA_SERVER.exists() else 'MISSING'}")
    print()
    for domain, rows in coverage.items():
        hooked = sum(1 for r in rows if r["hooked"])
        print(f"=== {domain} ({hooked}/{len(rows)} hooked) ===")
        for r in rows:
            mark = "[HOOKED]" if r["hooked"] else "[      ]"
            src = r["vanilla_files"][0] if r["vanilla_files"] else "(not found)"
            extra = f" -> {', '.join(r['hooks'])}" if r["hooked"] else ""
            print(f"  {mark} {r['type']}.{r['method']} [{src}]{extra}")
    print()
    print(f"=== UI Hygiene ===")
    print(f"  RMB code hits: {len(ui['rmb_code_hits'])}")
    for x in ui["rmb_code_hits"]:
        print(f"    - {x}")
    print(f"  RMB text hits (non-world-tool): {len(ui['rmb_text_hits'])}")
    for x in ui["rmb_text_hits"]:
        print(f"    - {x}")
    print(f"  Hidden layout rows missing IgnoreLayoutGroups: {len(ui['hidden_layout_warnings'])}")
    for x in ui["hidden_layout_warnings"]:
        print(f"    - {x}")
    print(f"  Stale controls (0% swap / evict): {len(ui['stale_control_hits'])}")
    for x in ui["stale_control_hits"]:
        print(f"    - {x}")
    print(f"  RectTransform(new Point(...)) without isFixedSize: {len(ui['fixed_size_warnings'])}")
    for x in ui["fixed_size_warnings"][:30]:
        print(f"    - {x}")
    if len(ui["fixed_size_warnings"]) > 30:
        print(f"    ... +{len(ui['fixed_size_warnings']) - 30} more")


if __name__ == "__main__":
    main()
