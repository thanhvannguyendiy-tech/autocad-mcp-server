# Workflow Examples

Ready-to-use natural-language prompts for **Claude Code**, **Claude Desktop**, or **Cursor** connected to `autocad-mcp-server`.

## Workflow 1 — Safe Drawing Audit (Read-Only Inspection)
> Check if AutoCAD is connected, summarize the active drawing (entity counts, units, layers, named blocks, and layouts), list all layers with entity counts, and inspect every `BlockReference` on layer `DOORS`.

**Tool chain:** `acad_status` → `acad_get_drawing_summary` → `acad_list_layers` → `acad_list_blocks` → `acad_query_entities`.

## Workflow 2 — Preview & Batch Draft with Unit Guard
> Verify in `dryRun` mode first that the active drawing uses `Millimeters`, then draw a 6000×4000 closed rectangle on layer `A-WALL` and place an MText label `OFFICE 24m2` inside it.

**Tool chain:** `acad_draw_entities` (`dryRun: true`, `expectedUnits: "Millimeters"`) → `acad_draw_entities` (`dryRun: false`, `expectedUnits: "Millimeters"`).

## Workflow 3 — Bulk Cleanup & Text Update
> Find all `MText` entities containing `DRAFT` on layer `ANNO`, update their content to `ISSUED FOR REVIEW`, and move them up by `dy = 50`.

**Tool chain:** `acad_query_entities` (`textContains: "DRAFT"`) → `acad_modify_entities` (`textContent`, `move: { dx: 0, dy: 50, dz: 0 }`).

## Workflow 4 — Run AutoLISP & Capture Viewport QA
> Load `autolisp/PickToaDo.lsp`, evaluate `(getvar "CLAYER")`, zoom extents, and capture a 1280×720 PNG screenshot of the active AutoCAD viewport.

**Tool chain:** `acad_run_lisp` → `acad_zoom` (`mode: "extents"`) → `acad_export_view_image`.
