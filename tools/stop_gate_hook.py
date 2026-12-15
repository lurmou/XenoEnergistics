#!/usr/bin/env python3
"""Stop hook: fast XML/localization gates only when relevant files are dirty.

Adapted from EmberRoutesV2 tools/stop_gate_hook.py. Light checks only
(seconds); full build/tests stay in ./build.ps1. Windows-compatible.
"""
import json
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path


def emit(payload: dict) -> None:
    sys.stdout.write(json.dumps(payload, ensure_ascii=False) + "\n")
    sys.stdout.flush()


def check_localization(root: Path) -> list:
    failures = []
    key_sets = {}
    for name in ("ChineseSimplified.xml", "English.xml"):
        path = root / "Content" / "Texts" / name
        if not path.exists():
            continue
        try:
            tree = ET.parse(path)
        except ET.ParseError as e:
            failures.append(f"[{name}] XML 解析失败: {e}")
            continue
        key_sets[name] = {child.tag for child in tree.getroot()}
    if len(key_sets) == 2:
        zh, en = key_sets["ChineseSimplified.xml"], key_sets["English.xml"]
        if zh != en:
            failures.append(
                "[localization parity] 键集不一致: "
                f"仅中文 {sorted(zh - en)[:10]}; 仅英文 {sorted(en - zh)[:10]}"
            )
    return failures


def check_xml_wellformed(root: Path, dirty: list) -> list:
    failures = []
    for rel in dirty:
        if rel.lower().endswith(".xml"):
            path = root / rel
            if path.exists():
                try:
                    ET.parse(path)
                except ET.ParseError as e:
                    failures.append(f"[{rel}] XML 解析失败: {e}")
    return failures


def check_no_override(root: Path) -> list:
    failures = []
    pattern = re.compile(r"<\s*Override\b", re.IGNORECASE)
    candidates = list((root / "Content").rglob("*.xml"))
    if (root / "filelist.xml").exists():
        candidates.append(root / "filelist.xml")
    for path in candidates:
        try:
            text = path.read_text(encoding="utf-8", errors="replace")
        except OSError:
            continue
        if pattern.search(text):
            failures.append(f"[zero Override] {path.relative_to(root)} 含禁止的 <Override> 标签")
    return failures


def main() -> None:
    raw = sys.stdin.read().strip()
    if raw:
        try:
            hook_input = json.loads(raw)
        except Exception:
            emit({"decision": "allow"})
            return
    else:
        hook_input = {}

    if hook_input.get("continuationActive"):
        emit({"decision": "allow"})
        return
    if hook_input.get("terminationReason", "NO_TOOL_CALL") != "NO_TOOL_CALL":
        emit({"decision": "allow"})
        return

    repo_root = Path(__file__).resolve().parent.parent
    st = subprocess.run(
        ["git", "-C", str(repo_root), "status", "--porcelain"],
        capture_output=True, text=True, encoding="utf-8", errors="replace",
    )
    if st.returncode != 0:
        emit({"decision": "allow"})
        return

    dirty = [
        line[3:].strip().strip('"').split(" -> ")[-1].replace("\\", "/")
        for line in st.stdout.splitlines()
        if len(line) > 3 and line.strip()
    ]
    failures = []
    if any("content/texts/" in p.lower() for p in dirty):
        failures += check_localization(repo_root)
    if any(p.lower().endswith(".xml") for p in dirty):
        failures += check_xml_wellformed(repo_root, dirty)
        failures += check_no_override(repo_root)

    if failures:
        emit({
            "decision": "continue",
            "reason": "检测到本次修改触发的快速门禁失败，请修复后再结束：\n" + "\n".join(failures),
        })
        return
    emit({"decision": "allow"})


if __name__ == "__main__":
    main()
