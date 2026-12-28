# Changelog

## [1.0.0] - 2026-12-28

### Added
- Initial open-source MIT release of `autocad-mcp-server` (pure AutoCAD — zero Civil 3D dependencies).
- In-process `.NET Framework 4.8 x64` bridge (`AutoCADMcpBridge.dll`) referencing only `accoremgd.dll`, `acdbmgd.dll`, and `acmgd.dll` on loopback port `18766` (`ACADMCPSTATUS`, `ACADMCPSTART`, `ACADMCPSTOP`).
- **18 native `acad_*` MCP tools** (including `acad_list_blocks` for named block definitions & layouts) and **2 live resources** (`autocad://status`, `autocad://summary`).
- Built-in **two-layer safety guardrails**: MCP `ToolAnnotations`, `AUTOCAD_MCP_READ_ONLY`, `dryRun` preview, finite-number `zod` schemas, live `INSUNITS` checks (`expectedUnits`), and surveying `coordinateOrder: "NE"` → CAD `"EN"` auto-swap.
- Guarded `build.ps1` targeting AutoCAD 2022–2024 (`.NET Framework 4.8`) with clear `.NET 8` notice for AutoCAD 2025+.
- Standalone AutoLISP helper `autolisp/PickToaDo.lsp` (`PKTD`), workflow examples (`docs/EXAMPLES.md`), vector architecture diagram (`docs/architecture.svg`), OpenGraph preview (`docs/social-preview.png`), `glama.json`, `Dockerfile`, and community templates.
- Offline MCP protocol test suite with **10/10 passing checks**.
