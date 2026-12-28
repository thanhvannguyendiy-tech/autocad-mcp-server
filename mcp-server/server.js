#!/usr/bin/env node
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import { z } from "zod";
import {
  BRIDGE_HOST,
  BRIDGE_PORT,
  BUNDLE_DLL,
  isAcadRunning,
  launchAutoCAD,
  pingBridge,
  sendBridgeRequest,
  tryAttachNetloadViaCom,
} from "./bridge-client.js";

const READ_ONLY_MODE = /^(1|true|yes)$/i.test(process.env.AUTOCAD_MCP_READ_ONLY || "");
const DEFAULT_EXPECTED_UNITS = (process.env.AUTOCAD_MCP_EXPECTED_UNITS || "").trim() || undefined;

const server = new McpServer({
  name: "autocad-mcp-server",
  version: "1.1.0",
});

function okJson(data) {
  return {
    content: [
      {
        type: "text",
        text: JSON.stringify(data, null, 2),
      },
    ],
  };
}

function errText(err) {
  const msg = err instanceof Error ? err.message : String(err);
  return {
    isError: true,
    content: [
      {
        type: "text",
        text: JSON.stringify({ ok: false, error: msg }, null, 2),
      },
    ],
  };
}

function buildAnnotations(access) {
  switch (access) {
    case "read":
      return {
        readOnlyHint: true,
        destructiveHint: false,
        idempotentHint: true,
        openWorldHint: false,
      };
    case "destructive":
      return {
        readOnlyHint: false,
        destructiveHint: true,
        idempotentHint: false,
        openWorldHint: false,
      };
    case "session":
    case "write":
    default:
      return {
        readOnlyHint: false,
        destructiveHint: false,
        idempotentHint: false,
        openWorldHint: false,
      };
  }
}

function applyDefaultSafetyParams(args) {
  const next = { ...(args || {}) };
  if (DEFAULT_EXPECTED_UNITS && next.expectedUnits === undefined) {
    next.expectedUnits = DEFAULT_EXPECTED_UNITS;
  }
  return next;
}

function registerAcadTool(name, description, inputSchema, access, handler) {
  const annotations = buildAnnotations(access);
  return server.registerTool(
    name,
    {
      description,
      inputSchema,
      annotations,
    },
    async (args) => {
      if (READ_ONLY_MODE && (access === "write" || access === "destructive")) {
        return errText(
          `Blocked by AUTOCAD_MCP_READ_ONLY=true: '${name}' is a write tool. Unset AUTOCAD_MCP_READ_ONLY to enable drawing modifications.`
        );
      }
      const preparedArgs =
        access === "write" || access === "destructive" ? applyDefaultSafetyParams(args) : args;
      return handler(preparedArgs);
    }
  );
}

async function runBridgeTool(action, params = {}, timeoutMs = 45000) {
  try {
    const data = await sendBridgeRequest(action, params, timeoutMs);
    return okJson(data);
  } catch (err) {
    return errText(err);
  }
}

const FiniteNumberSchema = z.number().finite();

const Point2dSchema = z.union([
  z.tuple([FiniteNumberSchema, FiniteNumberSchema]),
  z.object({
    x: FiniteNumberSchema,
    y: FiniteNumberSchema,
    bulge: FiniteNumberSchema.optional(),
    label: z.string().optional(),
  }),
]);

const Point3dSchema = z.union([
  z.tuple([FiniteNumberSchema, FiniteNumberSchema, FiniteNumberSchema]),
  z.tuple([FiniteNumberSchema, FiniteNumberSchema]),
  z.object({
    x: FiniteNumberSchema,
    y: FiniteNumberSchema,
    z: FiniteNumberSchema.optional(),
  }),
]);

const BoundsSchema = z.object({
  minX: FiniteNumberSchema,
  minY: FiniteNumberSchema,
  maxX: FiniteNumberSchema,
  maxY: FiniteNumberSchema,
});

const WriteSafetyFields = {
  dryRun: z
    .boolean()
    .optional()
    .default(false)
    .describe(
      "If true, validates units and returns a preview (estimated count and XY bounds) without modifying the active drawing."
    ),
  expectedUnits: z
    .enum(["Meters", "Centimeters", "Millimeters", "Feet", "Inches", "Unitless"])
    .optional()
    .describe("Optional safety guard: abort write if active drawing INSUNITS do not match."),
  coordinateOrder: z
    .enum(["EN", "NE"])
    .optional()
    .default("EN")
    .describe(
      "Axis order of input coordinates: 'EN' (standard CAD X=Easting, Y=Northing) or 'NE' (surveying X=Northing, Y=Easting, auto-swapped to CAD EN)."
    ),
};

const ExecutionSafetyFields = {
  dryRun: z
    .boolean()
    .optional()
    .default(false)
    .describe(
      "If true, validates units and returns a preview without executing inside the active drawing."
    ),
  expectedUnits: z
    .enum(["Meters", "Centimeters", "Millimeters", "Feet", "Inches", "Unitless"])
    .optional()
    .describe("Optional safety guard: abort execution if active drawing INSUNITS do not match."),
};

// ============================================================================
// 1. CONNECTION, LIFECYCLE & DRAWING MANAGEMENT (7 tools)
// ============================================================================

registerAcadTool(
  "acad_status",
  "Check live connection status to Autodesk AutoCAD (process PIDs, .NET Bridge health, active drawing, open drawings, INSUNITS, LUNITS, CLAYER, CMDACTIVE, and active safety guard settings).",
  {},
  "read",
  async () => {
    try {
      const safetyMeta = {
        readOnlyMode: READ_ONLY_MODE,
        defaultExpectedUnits: DEFAULT_EXPECTED_UNITS || null,
      };
      const proc = await isAcadRunning();
      const ping = await pingBridge(2500);
      if (!ping.reachable) {
        return okJson({
          connected: false,
          acadRunning: proc.running,
          acadPids: proc.pids,
          endpoint: `${BRIDGE_HOST}:${BRIDGE_PORT}`,
          bridgeDllPath: BUNDLE_DLL,
          ...safetyMeta,
          reason: ping.error,
          nextStep: proc.running
            ? "AutoCAD is running but bridge is not yet responding. Call acad_attach_bridge or type ACADMCPSTART inside AutoCAD."
            : "AutoCAD is not running. Call acad_launch to open Autodesk AutoCAD.",
        });
      }
      const status = await sendBridgeRequest("status", {}, 15000);
      return okJson({
        ...status,
        acadRunning: proc.running,
        acadPids: proc.pids,
        endpoint: `${BRIDGE_HOST}:${BRIDGE_PORT}`,
        ...safetyMeta,
      });
    } catch (err) {
      return errText(err);
    }
  }
);

registerAcadTool(
  "acad_launch",
  "Launch Autodesk AutoCAD (or attach via COM NETLOAD if AutoCAD is already running) and wait for the in-process .NET Bridge to respond.",
  {
    drawingPath: z
      .string()
      .optional()
      .describe("Optional absolute path to a .dwg file to open automatically."),
    profile: z
      .string()
      .optional()
      .describe("Optional AutoCAD profile name."),
    waitForBridge: z
      .boolean()
      .optional()
      .default(true)
      .describe("Wait until the in-process .NET Bridge responds to ping."),
    timeoutSec: z
      .number()
      .int()
      .min(10)
      .max(240)
      .optional()
      .default(90)
      .describe("Maximum seconds to wait for AutoCAD startup."),
  },
  "session",
  async (args) => {
    try {
      const res = await launchAutoCAD(args);
      return okJson(res);
    } catch (err) {
      return errText(err);
    }
  }
);

registerAcadTool(
  "acad_attach_bridge",
  "If AutoCAD is already open without AutoCADMcpBridge.dll loaded, attempt to load it automatically via AutoCAD COM NETLOAD.",
  {},
  "session",
  async () => {
    try {
      const ping = await pingBridge(2000);
      if (ping.reachable) {
        return okJson({ alreadyConnected: true, bridge: ping.data });
      }
      const res = await tryAttachNetloadViaCom();
      return okJson(res);
    } catch (err) {
      return errText(err);
    }
  }
);

registerAcadTool(
  "acad_open_drawing",
  "Open an existing .dwg file in AutoCAD (or switch focus to it if already open). Opens read-only automatically when AUTOCAD_MCP_READ_ONLY=true.",
  {
    filePath: z.string().describe("Absolute path to the .dwg file."),
    readOnly: z.boolean().optional().default(false),
  },
  "session",
  async (args) =>
    runBridgeTool(
      "open_drawing",
      READ_ONLY_MODE ? { ...args, readOnly: true } : args,
      60000
    )
);

registerAcadTool(
  "acad_new_drawing",
  "Create a new drawing in AutoCAD using acadiso.dwt (or a custom .dwt template path).",
  {
    templatePath: z
      .string()
      .optional()
      .describe("Optional path to a .dwt template file. Defaults to acadiso.dwt."),
  },
  "session",
  async (args) => runBridgeTool("new_drawing", args, 60000)
);

registerAcadTool(
  "acad_save_drawing",
  "Save the currently active AutoCAD drawing (or Save As to a specified .dwg path).",
  {
    filePath: z
      .string()
      .optional()
      .describe("Optional destination .dwg path for Save As (required if drawing is unsaved)."),
    ...ExecutionSafetyFields,
  },
  "destructive",
  async (args) => runBridgeTool("save_drawing", args, 60000)
);

registerAcadTool(
  "acad_zoom",
  "Zoom the active AutoCAD viewport to drawing extents, a coordinate window, a center point, or a specific entity handle.",
  {
    mode: z
      .enum(["extents", "window", "center", "entity"])
      .optional()
      .default("extents"),
    minX: FiniteNumberSchema.optional(),
    minY: FiniteNumberSchema.optional(),
    maxX: FiniteNumberSchema.optional(),
    maxY: FiniteNumberSchema.optional(),
    x: FiniteNumberSchema.optional(),
    y: FiniteNumberSchema.optional(),
    height: FiniteNumberSchema.optional(),
    handle: z.string().optional().describe("Entity hex handle when mode='entity'."),
    marginFactor: z.number().finite().min(1).max(3).optional().default(1.15),
  },
  "read",
  async (args) => runBridgeTool("zoom", args, 20000)
);

// ============================================================================
// 2. INSPECTION (5 tools)
// ============================================================================

registerAcadTool(
  "acad_get_drawing_summary",
  "Get a complete summary of the active AutoCAD drawing: ModelSpace entity counts by class, layers, named block definitions, layouts, units, and read-only status.",
  {},
  "read",
  async () => runBridgeTool("get_drawing_summary", {}, 30000)
);

registerAcadTool(
  "acad_list_layers",
  "List all layers in the active drawing with color, visibility, freeze/lock state, and optional entity counts.",
  {
    includeCounts: z
      .boolean()
      .optional()
      .default(false)
      .describe("If true, counts ModelSpace entities on each layer."),
  },
  "read",
  async (args) => runBridgeTool("list_layers", args, 25000)
);

registerAcadTool(
  "acad_list_blocks",
  "List named block definitions (dynamic flag, entity count, ModelSpace insertion count, comments) and drawing layouts.",
  {
    includeAnonymous: z.boolean().optional().default(false),
    includeCounts: z.boolean().optional().default(true),
    nameContains: z.string().optional().describe("Optional case-insensitive substring filter for block names."),
  },
  "read",
  async (args) => runBridgeTool("list_blocks", args, 25000)
);

registerAcadTool(
  "acad_query_entities",
  "Query ModelSpace entities with optional filters (entity types, layer, text content, XY bounding box) and pagination. Returns handles, geometry, coordinates, length/area, text, and block attributes.",
  {
    entityTypes: z
      .array(z.string())
      .optional()
      .describe("Filter by class or DXF name, e.g. ['Polyline', 'Line', 'DBText', 'MText', 'BlockReference']."),
    layer: z.string().optional().describe("Exact layer name filter (case-insensitive)."),
    textContains: z
      .string()
      .optional()
      .describe("Filter DBText/MText entities whose content contains this substring."),
    bounds: BoundsSchema.optional().describe("Filter entities overlapping this XY bounding box."),
    offset: z.number().int().min(0).optional().default(0),
    limit: z.number().int().min(1).max(2000).optional().default(200),
  },
  "read",
  async (args) => runBridgeTool("query_entities", args, 45000)
);

registerAcadTool(
  "acad_get_selection",
  "Read entities currently selected (pickfirst / implied selection) by the user inside AutoCAD.",
  {
    limit: z.number().int().min(1).max(1000).optional().default(200),
  },
  "read",
  async (args) => runBridgeTool("get_selection", args, 20000)
);

// ============================================================================
// 3. DRAFTING & EDITING (3 tools)
// ============================================================================

registerAcadTool(
  "acad_create_or_update_layer",
  "Create a new AutoCAD layer or update an existing layer's color, on/off, frozen, locked, or current status.",
  {
    name: z.string().describe("Layer name."),
    colorIndex: z
      .number()
      .int()
      .min(1)
      .max(255)
      .optional()
      .describe("AutoCAD Color Index (1=Red, 2=Yellow, 3=Green, 4=Cyan, 5=Blue, 6=Magenta, 7=White)."),
    isOff: z.boolean().optional(),
    isFrozen: z.boolean().optional(),
    isLocked: z.boolean().optional(),
    setCurrent: z.boolean().optional().default(false),
    ...WriteSafetyFields,
  },
  "write",
  async (args) => runBridgeTool("create_or_update_layer", args, 20000)
);

registerAcadTool(
  "acad_draw_entities",
  "Batch-create AutoCAD entities in ModelSpace inside a single atomic transaction. Supports line, polyline (2D with optional bulge/elevation), polyline3d, circle, arc, point, text, mtext, and block_insert.",
  {
    defaultLayer: z.string().optional().describe("Default layer applied to entities that do not specify one."),
    autoCreateLayers: z.boolean().optional().default(true).describe("Automatically create missing layers."),
    entities: z
      .array(
        z.object({
          type: z.enum([
            "line",
            "polyline",
            "polyline3d",
            "circle",
            "arc",
            "point",
            "text",
            "mtext",
            "block_insert",
          ]),
          layer: z.string().optional(),
          colorIndex: z.number().int().min(0).max(256).optional(),
          start: Point3dSchema.optional(),
          end: Point3dSchema.optional(),
          points: z.array(z.union([Point3dSchema, Point2dSchema])).optional(),
          closed: z.boolean().optional(),
          elevation: FiniteNumberSchema.optional(),
          width: FiniteNumberSchema.optional(),
          center: Point3dSchema.optional(),
          radius: FiniteNumberSchema.optional(),
          startAngleDeg: FiniteNumberSchema.optional(),
          endAngleDeg: FiniteNumberSchema.optional(),
          position: Point3dSchema.optional(),
          content: z.string().optional(),
          height: FiniteNumberSchema.optional(),
          rotationDeg: FiniteNumberSchema.optional(),
          blockName: z.string().optional(),
          scale: FiniteNumberSchema.optional(),
          scaleX: FiniteNumberSchema.optional(),
          scaleY: FiniteNumberSchema.optional(),
          scaleZ: FiniteNumberSchema.optional(),
        })
      )
      .min(1)
      .describe("Array of entity specifications to draw."),
    ...WriteSafetyFields,
  },
  "write",
  async (args) => runBridgeTool("draw_entities", args, 45000)
);

registerAcadTool(
  "acad_modify_entities",
  "Batch-modify or delete AutoCAD entities by hex handle (move by dx/dy/dz, change layer, change color, update text content, or delete) inside an atomic transaction.",
  {
    handles: z.array(z.string()).min(1).describe("Array of hex entity handles."),
    delete: z.boolean().optional().default(false),
    layer: z.string().optional(),
    colorIndex: z.number().int().min(0).max(256).optional(),
    textContent: z.string().optional(),
    move: z
      .object({
        dx: FiniteNumberSchema.default(0),
        dy: FiniteNumberSchema.default(0),
        dz: FiniteNumberSchema.default(0),
      })
      .optional(),
    ...WriteSafetyFields,
  },
  "destructive",
  async (args) => runBridgeTool("modify_entities", args, 30000)
);

registerAcadTool(
  "acad_import_points_csv",
  "Import surveying/coordinate points as pure AutoCAD DBPoint entities (with optional DBText labels) from inline JSON points or a CSV/TXT file (PENZD, PNEZD, ENZD, NEZD, ENZ, NEZ, XYZD, XYZ) — zero Civil 3D required.",
  {
    points: z
      .array(
        z.object({
          x: FiniteNumberSchema.describe("Easting (X) when coordinateOrder='EN', or Northing when 'NE'."),
          y: FiniteNumberSchema.describe("Northing (Y) when coordinateOrder='EN', or Easting when 'NE'."),
          z: FiniteNumberSchema.optional().default(0).describe("Elevation (Z)"),
          pointNumber: z.number().int().positive().optional(),
          rawDescription: z.string().optional(),
        })
      )
      .optional()
      .describe("Inline array of point objects (alternative to csvPath)."),
    csvPath: z
      .string()
      .optional()
      .describe("Absolute path to CSV/TXT survey file (alternative to inline points)."),
    format: z
      .enum(["PENZD", "PNEZD", "ENZD", "NEZD", "ENZ", "NEZ", "XYZD", "XYZ"])
      .optional()
      .default("PENZD"),
    delimiter: z.string().optional().default(","),
    skipHeader: z.boolean().optional().default(false),
    pointsLayer: z.string().optional().default("SURV-PTS"),
    labelsLayer: z.string().optional().default("SURV-LBL"),
    createLabels: z.boolean().optional().default(true),
    textHeight: z.number().finite().positive().optional().default(1.5),
    pointColorIndex: z.number().int().min(1).max(255).optional().default(1),
    labelColorIndex: z.number().int().min(1).max(255).optional().default(7),
    ...WriteSafetyFields,
  },
  "write",
  async (args) => runBridgeTool("import_points_csv", args, 90000)
);

registerAcadTool(
  "acad_measure_geometry",
  "Pure AutoCAD quantity takeoff: measure total length, total area (closed polylines, circles, hatches, regions), entity counts by type, and XY bounds across filtered ModelSpace entities.",
  {
    handles: z.array(z.string()).optional().describe("Optional array of hex handles to measure."),
    layer: z.string().optional().describe("Exact layer name filter (case-insensitive)."),
    entityTypes: z
      .array(z.string())
      .optional()
      .describe("Optional filter by class/DXF name (e.g. ['Line', 'Polyline', 'Circle', 'Arc', 'Hatch'])."),
    bounds: BoundsSchema.optional().describe("Optional XY bounding box filter."),
  },
  "read",
  async (args) => runBridgeTool("measure_geometry", args, 30000)
);

// ============================================================================
// 4. POWER TOOLS: AUTOLISP, COMMANDS & VIEWPORT CAPTURE (3 tools)
// ============================================================================

registerAcadTool(
  "acad_run_lisp",
  "Evaluate an AutoLISP/Visual LISP expression and/or load an external .lsp file inside the active AutoCAD drawing, capturing its return value or error safely.",
  {
    expression: z
      .string()
      .optional()
      .describe("AutoLISP expression to evaluate, e.g. '(getvar \"CLAYER\")' or '(+ 10 20)'."),
    filePath: z
      .string()
      .optional()
      .describe("Optional absolute path to a .lsp file to load before evaluating expression."),
    waitForResult: z.boolean().optional().default(true),
    timeoutMs: z.number().int().min(1000).max(120000).optional().default(20000),
    ...ExecutionSafetyFields,
  },
  "destructive",
  async (args) => runBridgeTool("run_lisp", args, (args.timeoutMs || 20000) + 5000)
);

registerAcadTool(
  "acad_send_command",
  "Send a raw AutoCAD command string asynchronously to the active drawing command line.",
  {
    command: z.string().describe("Command string to execute (e.g. '_REGENALL' or '_AUDIT Y')."),
    echo: z.boolean().optional().default(true),
    appendNewline: z.boolean().optional().default(true),
    ...ExecutionSafetyFields,
  },
  "destructive",
  async (args) => runBridgeTool("send_command", args, 15000)
);

registerAcadTool(
  "acad_export_view_image",
  "Capture the current AutoCAD viewport directly as a PNG image so it can be visually inspected.",
  {
    outputPath: z
      .string()
      .optional()
      .describe("Optional absolute output .png path (defaults to a file in Windows temp folder)."),
    width: z.number().int().min(320).max(3840).optional().default(1280),
    height: z.number().int().min(240).max(2160).optional().default(720),
  },
  "read",
  async (args) => runBridgeTool("export_view_image", args, 30000)
);

// ============================================================================
// MCP RESOURCES (2 resources)
// ============================================================================

server.resource("autocad-status", "autocad://status", async (uri) => {
  try {
    const data = await sendBridgeRequest("status", {}, 15000);
    return {
      contents: [
        {
          uri: uri.href,
          mimeType: "application/json",
          text: JSON.stringify(
            {
              ...data,
              readOnlyMode: READ_ONLY_MODE,
              defaultExpectedUnits: DEFAULT_EXPECTED_UNITS || null,
            },
            null,
            2
          ),
        },
      ],
    };
  } catch (err) {
    return {
      contents: [
        {
          uri: uri.href,
          mimeType: "application/json",
          text: JSON.stringify(
            {
              connected: false,
              readOnlyMode: READ_ONLY_MODE,
              error: err.message,
            },
            null,
            2
          ),
        },
      ],
    };
  }
});

server.resource("autocad-summary", "autocad://summary", async (uri) => {
  try {
    const data = await sendBridgeRequest("get_drawing_summary", {}, 30000);
    return {
      contents: [
        {
          uri: uri.href,
          mimeType: "application/json",
          text: JSON.stringify(data, null, 2),
        },
      ],
    };
  } catch (err) {
    return {
      contents: [
        {
          uri: uri.href,
          mimeType: "application/json",
          text: JSON.stringify({ connected: false, error: err.message }, null, 2),
        },
      ],
    };
  }
});

async function main() {
  const transport = new StdioServerTransport();
  await server.connect(transport);
  console.error(
    `[autocad-mcp-server] MCP stdio server v1.1.0 started (target bridge: ${BRIDGE_HOST}:${BRIDGE_PORT}, readOnly=${READ_ONLY_MODE})`
  );
}

main().catch((err) => {
  console.error("[autocad-mcp-server] Fatal startup error:", err);
  process.exit(1);
});
