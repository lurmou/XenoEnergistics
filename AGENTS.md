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
