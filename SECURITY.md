# Security Policy

## Local-Only Design

`autocad-mcp-server` is designed strictly for local workstation use:
- `AutoCADMcpBridge.dll` binds only to `IPAddress.Loopback` (`127.0.0.1:18766`).
- Communication between `mcp-server/server.js` and your AI assistant uses local stdio JSON-RPC.
- No telemetry, API keys, or cloud relays are included.

## Production Drawing Guardrails

- **MCP `ToolAnnotations`:** All 18 tools declare `readOnlyHint` and `destructiveHint`.
- **Read-Only Mode:** Set `AUTOCAD_MCP_READ_ONLY=true` to reject write/destructive calls before touching the TCP bridge and force `acad_open_drawing` read-only.
- **Dry-Run & Read-Only Drawing Guard:** Pass `dryRun: true` to preview item count and XY bounds without mutating the drawing. `SafetyGuards.cs` refuses non-Save-As writes on read-only drawings.
- **Units & Axis-Order Validation:** Use `expectedUnits` (or `AUTOCAD_MCP_EXPECTED_UNITS`) and `coordinateOrder: "EN" | "NE"` to guard against unit mismatches and swapped axes.

## Trust Boundary Notice

Tools like `acad_run_lisp` and `acad_send_command` execute code/commands inside the active AutoCAD session under the current Windows user's permissions. Only connect trusted MCP clients and inspect third-party `.lsp` scripts before loading them.

## Reporting a Vulnerability

Please open a private GitHub Security Advisory via the repository's **Security** tab with reproduction steps and version details.
