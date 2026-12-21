#!/usr/bin/env python3
"""Stop hook: fast XML/localization gates only when relevant files are dirty.

Validates ALL 13 official language XMLs for key parity and %1..%9 placeholder
parity against English.xml, XML well-formedness, and zero <Override> tags.
"""
import json
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

PLACEHOLDER_RE = re.compile(r"%[1-9]")


def emit(payload: dict) -> None:
    sys.stdout.write(json.dumps(payload, ensure_ascii=False) + "\n")
    sys.stdout.flush()


def check_localization(root: Path) -> list:
    failures = []
    texts_dir = root / "Content" / "Texts"
    en_path = texts_dir / "English.xml"
    if not en_path.exists():
        return failures

    try:
        en_dict = {child.tag: (child.text or "") for child in ET.parse(en_path).getroot()}
    except ET.ParseError as e:
        return [f"[English.xml] XML 解析失败: {e}"]

    en_keys = set(en_dict.keys())
    en_placeholders = {k: set(PLACEHOLDER_RE.findall(v)) for k, v in en_dict.items()}

    for path in sorted(texts_dir.glob("*.xml")):
        if path.name == "English.xml":
            continue
        try:
            lang_dict = {child.tag: (child.text or "") for child in ET.parse(path).getroot()}
        except ET.ParseError as e:
            failures.append(f"[{path.name}] XML 解析失败: {e}")
            continue

        lang_keys = set(lang_dict.keys())
        if lang_keys != en_keys:
            failures.append(
                f"[{path.name}] 键集不一致: "
                f"缺少 {sorted(en_keys - lang_keys)[:8]}; 多余 {sorted(lang_keys - en_keys)[:8]}"
            )
            continue

        bad_ph = []
        for k, v in lang_dict.items():
            if set(PLACEHOLDER_RE.findall(v)) != en_placeholders[k]:
                bad_ph.append(k)
        if bad_ph:
            failures.append(f"[{path.name}] %1..%9 占位符与 English.xml 不一致: {sorted(bad_ph)[:8]}")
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
