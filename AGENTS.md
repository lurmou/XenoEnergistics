# XenoEnergistics Contributor & AI Agent Guide

Before designing, modifying, or reviewing any code in this repository:

1. **Read [docs/ROADMAP.md](docs/ROADMAP.md) first** to understand completed stages (`v0.1.0`), active milestones (`Gate 1`, `Stage E`, `Stage F`, `Stage G`), and **Explicitly Rejected / Deferred Decisions** (do not re-introduce rejected features like `stock_sense` or custom emergency-only batteries).
2. **Zero `<Override>` Rule**: Never add `<Override>` tags to `Content/` XML files; all mod content is additive.
3. **Zero Leaks / Strictly Safe .NET Plugin Rules**:
   - Never add external network calls, host disk/filesystem reads/writes, `DllImport` / `unsafe`, `Process.Start`, registry access, or personal identifiers (`SteamID`, `IPAddress`, local machine paths).
   - Never commit `bin/`, `obj/`, `.dll`, or `.pdb` build artifacts to Git.
4. **Mandatory Verification Before Finishing Any Change**:
   - Confirm `Barotrauma.exe` is not running, then run `./build.ps1` (builds Client + Server and executes all `XenoEnergistics.Tests` xUnit tests).
   - Verify 100% key parity between `Content/Texts/ChineseSimplified.xml` and `Content/Texts/English.xml` (`KEY_DIFF = 0`).
   - Verify `Content/` contains zero `<Override` tags (`OVERRIDE_COUNT = 0`).
   - Verify `bin/Server/XenoEnergistics.Server.dll` TypeRefs contain zero Client-only UI/Graphics/Input types (only `Barotrauma.Camera` from `ItemComponent.Update`).

## Code Intelligence Workflow (Serena + rg/ast-grep + Stop Gate)

The efficiency discipline for this repository is three tracked pieces working
together; use them instead of reading files wholesale or guessing engine APIs:

1. **Own code, symbol-level (Serena MCP):** activate the `XenoEnergistics`
   project first. For files over ~300 lines, get the symbol overview, then
   extract the target method — do not read whole files in slices. After
   editing C#, run diagnostics for that file immediately; `SharedSource`
   changes must be clean in both Client and Server assembly contexts, and
   `partial` / `*.Client.cs` declarations must be checked for merged
   references. C# symbol-path forms are verified by real use and recorded
   here when proven; do not import Java-specific rules.
2. **Vanilla Barotrauma tree, text + structure (`rg` + `ast-grep`):** search
   decompiled sources and vanilla Content XML with `rg`; audit method calls,
   Harmony patch targets, and subclass relationships with `ast-grep` YAML
   `kind:` rules (bare inline patterns miss attribute-decorated, multi-line
   C# signatures; patch targets appear both as attributes and as
   `TargetMethod` returns — cover both forms). Never point Serena at the
   decompiled vanilla tree, and summarise large JSON output in the shell
   instead of pasting it into context.
3. **Stop gate (`tools/stop_gate_hook.py`):** on dirty files it runs the
   second-scale checks — localisation key parity, XML well-formedness, zero
   `<Override>` — before an agent may stop. It complements, never replaces,
   `./build.ps1`. The `.agents/` directory is local tooling configuration and
   intentionally untracked in this repository; the tracked contract is this
   file plus the gate script, so do not cite `.agents/` paths as if cloners
   receive them.

For client UI changes, prefer the offline preview loop when a sibling
`BaroUiPreview` checkout is available: render the panel in English and
Chinese (plus 1280x720 for dense panels), inspect the PNGs directly for
clipping, unlit indicator lamps, and raw localisation keys, and keep preview
harnesses and images outside the shipped mod folder.
