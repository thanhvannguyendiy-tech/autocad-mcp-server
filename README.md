# AutoCAD MCP Server

[![Release](https://img.shields.io/badge/Release-v1.1.0-e11d48)](https://github.com/thanhvannguyendiy-tech/autocad-mcp-server/releases/tag/v1.1.0)
[![MCP Tools](https://img.shields.io/badge/MCP%20Tools-20%20native-14b8a6)](#capabilities-20-mcp-tools--2-resources)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![CI](https://github.com/thanhvannguyendiy-tech/autocad-mcp-server/actions/workflows/ci.yml/badge.svg)](https://github.com/thanhvannguyendiy-tech/autocad-mcp-server/actions/workflows/ci.yml)
[![Glama MCP Server](https://glama.ai/mcp/servers/thanhvannguyendiy-tech/autocad-mcp-server/badges/score.svg)](https://glama.ai/mcp/servers/thanhvannguyendiy-tech/autocad-mcp-server)
[![Node.js](https://img.shields.io/badge/Node.js-20%2B-339933?logo=node.js&logoColor=white)](https://nodejs.org/)
[![.NET Framework](https://img.shields.io/badge/.NET%20Framework-4.8%20x64-512BD4)](https://dotnet.microsoft.com/)
[![Protocol](https://img.shields.io/badge/Protocol-MCP-black)](https://modelcontextprotocol.io/)

An open-source **Model Context Protocol (MCP)** server and pure AutoCAD **.NET Framework 4.8 Bridge** that connects **Claude Code**, **Claude Desktop**, **Cursor**, and any MCP-compatible AI client directly to **Autodesk AutoCAD** on Windows — with **zero Civil 3D dependencies**.

References strictly the 3 core AutoCAD managed assemblies (`accoremgd.dll`, `acdbmgd.dll`, `acmgd.dll`), so it runs on plain **AutoCAD**, **Map 3D**, **Architecture**, **Mechanical**, and **Civil 3D** (`2022–2024`, `.NET Framework 4.8`).

> **Using Autodesk Civil 3D?** See the companion project **[`civil3d-mcp-server`](https://github.com/thanhvannguyendiy-tech/civil3d-mcp-server)** (36 tools including COGO points, TIN/volume surfaces, alignments, profiles, corridors, pipe networks, and feature lines). Both bridges use separate loopback ports (`18766` vs `18765`) and separate CAD commands (`ACADMCP*` vs `MCP*`), so they can coexist safely on the same machine.

---

## Architecture

![AutoCAD MCP Server Architecture](docs/architecture.svg)

- **Pure AutoCAD API:** No `AeccDbMgd.dll` or `AecBaseMgd.dll` required (`AutoCADMcpBridge.dll` is ~54 KB).
- **Local-first & private:** Strictly bound to `127.0.0.1:18766` loopback — zero external relays or telemetry.
- **Thread-safe:** All mutations run on the AutoCAD UI thread inside a `DocumentLock` + atomic `Transaction`.

---

## Live Demo Verification

![AutoCAD MCP Live Demo](docs/autocad-live-demo.gif)

Captured directly from **Autodesk AutoCAD 2022** via `acad_export_view_image` — step-by-step live execution showing AI creating 5 layers, drawing a `120 m × 70 m` parcel boundary, running `dryRun: true` safety preview before importing **12 `PENZD` surveying points & labels**, adding benchmark `BM-01`, and measuring exact perimeter (`380.00 m`) and area (`8,400.00 m²`) via `acad_measure_geometry` — **all using pure AutoCAD (zero Civil 3D dependencies)**.

For the automated full E2E verification screenshot (`npm run test:e2e`, 25 `PENZD` points from [`examples/sample_survey_penzd.csv`](examples/sample_survey_penzd.csv)), see [`docs/autocad-live-demo.png`](docs/autocad-live-demo.png).

---

## Capabilities (20 MCP Tools + 2 Resources)

### 1. Connection, Lifecycle & Drawing Management (7 tools)
| Tool | Access | Description |
|---|---|---|
| `acad_status` | Read | Check live connection, PIDs, active drawing, `INSUNITS`, `LUNITS`, `CLAYER`, `CMDACTIVE`, and active safety guard settings. |
| `acad_launch` | Session | Launch plain `acad.exe` (or attach via COM `NETLOAD` if already running) and wait for the bridge. |
| `acad_attach_bridge` | Session | Attempt to load `AutoCADMcpBridge.dll` into a running AutoCAD session via COM. |
| `acad_open_drawing` | Session | Open an existing `.dwg` file (forced read-only when `AUTOCAD_MCP_READ_ONLY=true`). |
| `acad_new_drawing` | Session | Create a new drawing using `acadiso.dwt` or a custom `.dwt` template. |
| `acad_save_drawing` | Destructive | Save the active drawing (or Save As to a specified path). Supports `dryRun` & `expectedUnits`. |
| `acad_zoom` | Read | Zoom viewport (`extents`, `window`, `center`, or entity handle). |

### 2. Inspection & Quantity Takeoff (6 tools)
| Tool | Access | Description |
|---|---|---|
| `acad_get_drawing_summary` | Read | Entity counts by class, layers, named block definitions, layouts, active units, and read-only state. |
| `acad_list_layers` | Read | List all layers with color, on/off, freeze/lock state, and optional entity counts. |
| `acad_list_blocks` | Read | List named block definitions (`isDynamic`, entity count, ModelSpace insertion count, comments) and layouts. |
| `acad_query_entities` | Read | Filter ModelSpace entities by type/DXF name, layer, text content, or XY bounds with pagination. |
| `acad_get_selection` | Read | Read entities currently selected by the user inside AutoCAD. |
| `acad_measure_geometry` | Read | Pure AutoCAD quantity takeoff: total length, total area (closed polylines, circles, hatches, regions), counts by type, and XY bounds. |

### 3. Drafting, Survey Import & Editing (4 tools)
| Tool | Access | Description |
|---|---|---|
| `acad_create_or_update_layer` | Write | Create or update a layer (color, on/off, freeze, lock, set current). Supports `dryRun` & `expectedUnits`. |
| `acad_draw_entities` | Write | Batch-create `line`, `polyline`, `polyline3d`, `circle`, `arc`, `point`, `text`, `mtext`, and `block_insert` in one atomic transaction. |
| `acad_import_points_csv` | Write | Import `PENZD`/`PNEZD`/`ENZD`/`NEZD`/`ENZ`/`NEZ`/`XYZD`/`XYZ` CSV or inline JSON points as pure AutoCAD `DBPoint` + optional `DBText` labels. |
| `acad_modify_entities` | Destructive | Batch-modify or delete entities by hex handle (move, layer, color, text content, erase). |

### 4. Power Tools: AutoLISP, Commands & Viewport Capture (3 tools)
| Tool | Access | Description |
|---|---|---|
| `acad_run_lisp` | Destructive | Evaluate AutoLISP/Visual LISP expressions and/or load `.lsp` files with captured output. |
| `acad_send_command` | Destructive | Send raw AutoCAD commands asynchronously to the active command line. |
| `acad_export_view_image` | Read | Capture the active AutoCAD viewport directly as a PNG image for visual QA. |

### MCP Resources
- `autocad://status` — Live JSON bridge, drawing, and safety guard status.
- `autocad://summary` — Live JSON drawing summary.

---

## Safety & Guardrails

1. **Read/Write Separation & Dry-Run Preview:**
   - Every tool declares standard MCP `ToolAnnotations` (`readOnlyHint`, `destructiveHint`, `idempotentHint`, `openWorldHint`) via `server.registerTool()`.
   - Set `AUTOCAD_MCP_READ_ONLY=true` to lock a session into inspection mode (rejects writes before reaching TCP bridge and opens drawings read-only).
   - Write/execution tools accept optional `dryRun: true` to validate guards, count items, and compute XY bounds without touching the drawing.
2. **Units & Axis-Order Guards:**
   - `zod` schemas reject `NaN`/`Infinity` coordinates and invalid `expectedUnits` values.
   - `bridge-dotnet/SafetyGuards.cs` blocks writes on read-only drawings (except Save As), compares `expectedUnits` against live `INSUNITS`, and supports `coordinateOrder: "NE"` → CAD `"EN"` auto-swap for surveying data.

---

## Quick Start

### Prerequisites
- **Windows 10/11 (x64)** with **Autodesk AutoCAD 2022–2024** (`.NET Framework 4.8`). *(AutoCAD 2025+ targets `.NET 8` and is planned for `v2.0`.)*
- **Node.js 20+** and `npm`. *(Option B also uses `.NET Framework 4.8` `csc.exe`, preinstalled on Windows.)*

### Option A: 2-Minute Prebuilt Install (Recommended — No Compilation Needed)
1. Download **`AutoCADMcpBridge-v1.1.0-win64.zip`** from the [v1.1.0 Release page](https://github.com/thanhvannguyendiy-tech/autocad-mcp-server/releases/tag/v1.1.0) and extract it to a permanent folder (e.g., `C:\Tools\AutoCAD-MCP\`).
2. Close AutoCAD completely, then **double-click `INSTALL.bat`** (it installs the Autoloader bundle, runs `npm ci --omit=dev`, and writes a ready-to-paste `READY_TO_PASTE_MCP_CONFIG.json`).
3. Open AutoCAD and type `ACADMCPSTATUS` to confirm the bridge is listening on `127.0.0.1:18766`, then add the generated config to Claude Code, Claude Desktop, or Cursor.

### Option B: Clone, Build & Install from Source
Close AutoCAD if open, then run:

```powershell
git clone https://github.com/thanhvannguyendiy-tech/autocad-mcp-server.git
cd autocad-mcp-server
powershell -ExecutionPolicy Bypass -File .\build-and-install.ps1
```

For AutoCAD 2023/2024 or a custom install path:

```powershell
powershell -ExecutionPolicy Bypass -File .\build-and-install.ps1 -AutoCADVersion 2024
# or
powershell -ExecutionPolicy Bypass -File .\build-and-install.ps1 -AcadDir "D:\Autodesk\AutoCAD 2023"
```

This compiles `AutoCADMcpBridge.dll`, installs the Autoloader bundle to `%APPDATA%\Autodesk\ApplicationPlugins\AutoCADMcpBridge.bundle\`, and installs Node.js dependencies in `mcp-server/`.

### 2. Configure Your MCP Client
- **Claude Code:**
  ```bash
  claude mcp add autocad -- node /path/to/autocad-mcp-server/mcp-server/server.js
  ```
- **Claude Desktop:** Copy [`examples/claude_desktop_config.json`](examples/claude_desktop_config.json).
- **Cursor / generic MCP clients:** Copy [`examples/cursor_mcp.json`](examples/cursor_mcp.json).

---

## In-CAD Commands & AutoLISP Utilities

- `ACADMCPSTATUS` — Display bridge status, TCP port (`18766`), HUD state, and request count.
- `ACADMCPSTART` — Start or restart the loopback TCP listener.
- `ACADMCPSTOP` — Pause the loopback TCP listener.
- `ACADMCPHUD` — Toggle the floating **In-CAD Activity HUD** banner over ModelSpace (auto-shown while AI/MCP works, with `4s` cooldown + emerald done flash -> auto-hide; set `AUTOCAD_MCP_HUD=false` to disable).
- `autolisp/PickToaDo.lsp` (`PKTD`) — Geodesic coordinate leader labeling helper. See [`autolisp/README.md`](autolisp/README.md).

---

## Environment Variables

| Variable | Default | Description |
|---|---|---|
| `AUTOCAD_MCP_HOST` | `127.0.0.1` | Host address of the local TCP bridge. |
| `AUTOCAD_MCP_PORT` | `18766` | TCP port used by both the .NET bridge and MCP server. |
| `AUTOCAD_MCP_HUD` | `true` | Set `false` to disable the floating In-CAD Activity HUD banner over ModelSpace. |
| `AUTOCAD_MCP_READ_ONLY` | `false` | When `true`, blocks all write/destructive tools and forces `acad_open_drawing` read-only. |
| `AUTOCAD_MCP_EXPECTED_UNITS` | *(unset)* | Optional default `INSUNITS` guard (`Meters`, `Centimeters`, `Millimeters`, `Feet`, `Inches`, `Unitless`). |
| `AUTOCAD_EXE` | `C:\Program Files\Autodesk\AutoCAD 2022\acad.exe` | Path to `acad.exe` used by `acad_launch`. |

---

## Testing

### Offline MCP Protocol Suite (10/10 checks, no AutoCAD required)
```bash
cd mcp-server
npm install
npm test
```

### Live End-to-End Suite (12/12 checks, requires Windows + Autodesk AutoCAD)
```bash
cd mcp-server
npm run test:e2e
```

---

## Glama MCP Directory

This server is listed on [Glama](https://glama.ai/mcp/servers/thanhvannguyendiy-tech/autocad-mcp-server), where you can browse all 20 MCP tools and 2 resources, check the quality score, and test the server interactively with [MCP Inspector](https://glama.ai/mcp/inspector).

---

## Related Projects

- **[`civil3d-mcp-server`](https://github.com/thanhvannguyendiy-tech/civil3d-mcp-server)** — Companion Civil 3D MCP server adding COGO points, point groups, TIN/volume surfaces, alignments, EG/FG profiles, corridors, pipe networks, and feature lines (36 tools on port `18765`).

---

## License

Released under the [MIT License](LICENSE).
