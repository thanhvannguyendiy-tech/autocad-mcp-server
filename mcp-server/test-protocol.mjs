import assert from "node:assert/strict";
import fs from "node:fs";
import net from "node:net";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const SERVER_PATH = path.resolve(__dirname, "server.js");
const EXAMPLES_DIR = path.resolve(__dirname, "..", "examples");

const EXPECTED_CORE_TOOLS = [
  "acad_status",
  "acad_list_layers",
  "acad_list_blocks",
  "acad_draw_entities",
  "acad_modify_entities",
  "acad_import_points_csv",
  "acad_measure_geometry",
  "acad_run_lisp",
  "acad_export_view_image",
];

function createMockBridgeServer() {
  const requests = [];

  const handlers = {
    ping: () => ({ pong: true, bridgeVersion: "1.0.0-mock" }),
    status: () => ({
      connected: true,
      product: "Autodesk AutoCAD (Mock)",
      bridgeVersion: "1.0.0-mock",
      openDocumentsCount: 1,
      activeDocument: { fileName: "Mock_Plan.dwg", insUnits: 4, insUnitsName: "Millimeters" },
    }),
    list_layers: () => ({
      count: 2,
      layers: [{ name: "0", colorIndex: 7 }, { name: "WALLS", colorIndex: 3 }],
    }),
    list_blocks: () => ({
      blockCount: 1,
      blocks: [{ name: "DOOR_900", isDynamic: true, entityCount: 4, modelSpaceInsertions: 3 }],
      layoutCount: 2,
      layouts: ["Model", "Layout1"],
    }),
    draw_entities: (params) => ({
      createdCount: Array.isArray(params.entities) ? params.entities.length : 0,
      echoDryRun: Boolean(params.dryRun),
      echoUnits: params.expectedUnits || null,
      echoOrder: params.coordinateOrder || "EN",
    }),
    import_points_csv: (params) => ({
      createdPoints: Array.isArray(params.points) ? params.points.length : 25,
      createdLabels: params.createLabels === false ? 0 : (Array.isArray(params.points) ? params.points.length : 25),
      echoDryRun: Boolean(params.dryRun),
      echoUnits: params.expectedUnits || null,
      echoOrder: params.coordinateOrder || "EN",
    }),
    measure_geometry: () => ({
      matchedCount: 3,
      totalLength: 440.0,
      totalArea: 12000.0,
      countByType: { Polyline: 1, Line: 2 },
    }),
    run_lisp: (params) => ({
      expression: params.expression,
      result: '(2022 "0")',
      completed: true,
    }),
    get_drawing_summary: () => ({
      drawingName: "Mock_Plan.dwg",
      activeUnits: "Millimeters",
      totalModelSpaceEntities: 42,
      layerCount: 2,
      blockDefinitionCount: 1,
      layoutCount: 2,
    }),
  };

  const tcpServer = net.createServer((socket) => {
    let buffer = "";
    socket.on("data", (chunk) => {
      buffer += chunk.toString("utf8");
      let idx = buffer.indexOf("\n");
      while (idx >= 0) {
        const line = buffer.slice(0, idx).trim();
        buffer = buffer.slice(idx + 1);
        idx = buffer.indexOf("\n");
        if (!line) continue;

        const req = JSON.parse(line);
        requests.push(req);

        const response = Object.prototype.hasOwnProperty.call(handlers, req.action)
          ? { id: req.id, ok: true, data: handlers[req.action](req.params || {}) }
          : {
              id: req.id,
              ok: false,
              errorType: "UnknownAction",
              error: `Unsupported mock action: ${req.action}`,
            };
        socket.write(JSON.stringify(response) + "\n");
      }
    });
  });

  return new Promise((resolve, reject) => {
    tcpServer.on("error", reject);
    tcpServer.listen(0, "127.0.0.1", () => {
      resolve({ tcpServer, port: tcpServer.address().port, requests });
    });
  });
}

function closeServer(server) {
  return new Promise((resolve) => server.close(() => resolve()));
}

function parseJsonToolText(result) {
  assert.ok(result?.content?.length > 0, "Expected non-empty tool content");
  return JSON.parse(result.content[0].text);
}

async function runTests() {
  // Test 1: Start mock loopback TCP bridge
  const { tcpServer, port, requests } = await createMockBridgeServer();
  console.log(`[PASS] Test 1: Mock AutoCAD TCP bridge listening on 127.0.0.1:${port}`);

  const transport = new StdioClientTransport({
    command: process.execPath,
    args: [SERVER_PATH],
    env: {
      ...process.env,
      AUTOCAD_MCP_HOST: "127.0.0.1",
      AUTOCAD_MCP_PORT: String(port),
    },
    stderr: "pipe",
  });

  const client = new Client({ name: "autocad-mcp-protocol-test", version: "1.0.0" });
  let mockClosed = false;

  try {
    // Test 2: Connect over stdio
    await client.connect(transport);
    console.log("[PASS] Test 2: Connected to server.js via StdioClientTransport");

    // Test 3: Verify exact 20 acad_* tools inventory
    const toolsRes = await client.listTools();
    const toolNames = new Set(toolsRes.tools.map((t) => t.name));
    assert.equal(toolsRes.tools.length, 20, `Expected 20 MCP tools, got ${toolsRes.tools.length}`);
    for (const expected of EXPECTED_CORE_TOOLS) {
      assert.ok(toolNames.has(expected), `Missing expected core tool: ${expected}`);
    }
    console.log(`[PASS] Test 3: Verified ${toolsRes.tools.length} native AutoCAD tools`);

    // Test 4: Verify 2 MCP resources
    const resourcesRes = await client.listResources();
    const resourceUris = new Set(resourcesRes.resources.map((r) => r.uri));
    assert.ok(resourceUris.has("autocad://status"), "Missing resource autocad://status");
    assert.ok(resourceUris.has("autocad://summary"), "Missing resource autocad://summary");
    console.log(`[PASS] Test 4: Verified resources (${[...resourceUris].join(", ")})`);

    // Test 5: Round-trip calls, resource read & error propagation
    const statusData = parseJsonToolText(await client.callTool({ name: "acad_status", arguments: {} }));
    assert.equal(statusData.connected, true);
    assert.equal(statusData.endpoint, `127.0.0.1:${port}`);

    const layersData = parseJsonToolText(await client.callTool({ name: "acad_list_layers", arguments: {} }));
    assert.equal(layersData.count, 2);

    const blocksData = parseJsonToolText(await client.callTool({ name: "acad_list_blocks", arguments: {} }));
    assert.equal(blocksData.blockCount, 1);
    assert.equal(blocksData.blocks[0].name, "DOOR_900");

    const lispData = parseJsonToolText(
      await client.callTool({ name: "acad_run_lisp", arguments: { expression: '(list (+ 2000 22) (getvar "CLAYER"))' } })
    );
    assert.equal(lispData.completed, true);
    assert.equal(lispData.result, '(2022 "0")');

    const summaryRes = await client.readResource({ uri: "autocad://summary" });
    assert.equal(JSON.parse(summaryRes.contents[0].text).drawingName, "Mock_Plan.dwg");

    const errRes = await client.callTool({ name: "acad_send_command", arguments: { command: "_REGENALL" } });
    assert.equal(errRes.isError, true, "Bridge ok=false must map to MCP isError=true");
    assert.match(parseJsonToolText(errRes).error, /UnknownAction/);
    console.log(`[PASS] Test 5: Verified JSON round-trips, resource read & error propagation (${requests.length} calls)`);

    // Test 6: Validate all 18 tool schemas
    for (const tool of toolsRes.tools) {
      assert.ok(typeof tool.description === "string" && tool.description.trim().length > 10);
      assert.equal(tool.inputSchema?.type, "object");
    }
    const drawRes = await client.callTool({
      name: "acad_draw_entities",
      arguments: { entities: [{ type: "line", start: [0, 0, 0], end: [100, 0, 0] }] },
    });
    assert.ok(!drawRes.isError);
    assert.equal(parseJsonToolText(drawRes).createdCount, 1);

    const impRes = await client.callTool({
      name: "acad_import_points_csv",
      arguments: {
        points: [{ x: 10, y: 20, z: 10.5, pointNumber: 1, rawDescription: "TN" }],
        dryRun: true,
        expectedUnits: "Meters",
        coordinateOrder: "NE",
      },
    });
    assert.ok(!impRes.isError);
    const impData = parseJsonToolText(impRes);
    assert.equal(impData.echoDryRun, true);
    assert.equal(impData.echoUnits, "Meters");
    assert.equal(impData.echoOrder, "NE");

    const measRes = await client.callTool({ name: "acad_measure_geometry", arguments: { layer: "A-WALL" } });
    assert.ok(!measRes.isError);
    assert.equal(parseJsonToolText(measRes).totalArea, 12000.0);
    console.log("[PASS] Test 6: Validated all 20 tool schemas & draw/import/measure round-trips");

    // Test 7: Verify MCP ToolAnnotations across all 18 tools
    const byName = new Map(toolsRes.tools.map((t) => [t.name, t]));
    for (const tool of toolsRes.tools) {
      assert.ok(tool.annotations, `Tool ${tool.name} must define annotations`);
      assert.equal(typeof tool.annotations.readOnlyHint, "boolean");
      assert.equal(typeof tool.annotations.destructiveHint, "boolean");
    }
    for (const ro of ["acad_status", "acad_list_layers", "acad_list_blocks", "acad_query_entities", "acad_measure_geometry"]) {
      assert.equal(byName.get(ro).annotations.readOnlyHint, true);
      assert.equal(byName.get(ro).annotations.destructiveHint, false);
    }
    for (const dest of ["acad_modify_entities", "acad_run_lisp", "acad_send_command"]) {
      assert.equal(byName.get(dest).annotations.destructiveHint, true);
    }
    console.log("[PASS] Test 7: Verified MCP ToolAnnotations across all 20 tools");

    // Test 8: Verify dryRun/expectedUnits/NE forwarding & Zod rejections
    const guarded = parseJsonToolText(
      await client.callTool({
        name: "acad_draw_entities",
        arguments: {
          entities: [{ type: "polyline", points: [[0, 0], [10, 0], [10, 5]], closed: true }],
          dryRun: true,
          expectedUnits: "Millimeters",
          coordinateOrder: "NE",
        },
      })
    );
    assert.equal(guarded.echoDryRun, true);
    assert.equal(guarded.echoUnits, "Millimeters");
    assert.equal(guarded.echoOrder, "NE");

    const badUnits = await client.callTool({
      name: "acad_draw_entities",
      arguments: {
        entities: [{ type: "point", position: [0, 0, 0] }],
        expectedUnits: "Parsecs",
      },
    });
    assert.equal(badUnits.isError, true, "Invalid expectedUnits must be rejected");

    const badCoord = await client.callTool({
      name: "acad_draw_entities",
      arguments: {
        entities: [{ type: "point", position: [1e309, 0, 0] }],
      },
    });
    assert.equal(badCoord.isError, true, "Non-finite coordinate must be rejected");
    console.log("[PASS] Test 8: Verified dryRun/units/NE forwarding & invalid-param rejection");

    // Test 9: Verify AUTOCAD_MCP_READ_ONLY=true isolates reads and blocks writes
    const roTransport = new StdioClientTransport({
      command: process.execPath,
      args: [SERVER_PATH],
      env: {
        ...process.env,
        AUTOCAD_MCP_HOST: "127.0.0.1",
        AUTOCAD_MCP_PORT: String(port),
        AUTOCAD_MCP_READ_ONLY: "true",
        AUTOCAD_MCP_EXPECTED_UNITS: "Millimeters",
      },
      stderr: "pipe",
    });
    const roClient = new Client({ name: "autocad-mcp-readonly-test", version: "1.0.0" });
    await roClient.connect(roTransport);
    try {
      const roStatus = parseJsonToolText(await roClient.callTool({ name: "acad_status", arguments: {} }));
      assert.equal(roStatus.readOnlyMode, true);
      assert.equal(roStatus.defaultExpectedUnits, "Millimeters");

      const roRead = await roClient.callTool({ name: "acad_list_blocks", arguments: {} });
      assert.ok(!roRead.isError);

      const before = requests.length;
      for (const blocked of [
        { name: "acad_draw_entities", arguments: { entities: [{ type: "point", position: [0, 0, 0] }] } },
        { name: "acad_modify_entities", arguments: { handles: ["1A"], delete: true } },
        { name: "acad_run_lisp", arguments: { expression: "(+ 1 1)" } },
      ]) {
        const res = await roClient.callTool(blocked);
        assert.equal(res.isError, true);
        assert.match(res.content[0].text, /AUTOCAD_MCP_READ_ONLY/);
      }
      assert.equal(requests.length, before, "Blocked writes must NOT hit TCP bridge");
      console.log("[PASS] Test 9: Verified AUTOCAD_MCP_READ_ONLY=true blocks writes before bridge");
    } finally {
      await roClient.close();
    }

    // Test 10: Graceful offline status + client config JSON examples validation
    await closeServer(tcpServer);
    mockClosed = true;
    const offline = parseJsonToolText(await client.callTool({ name: "acad_status", arguments: {} }));
    assert.equal(offline.connected, false);
    for (const cfgFile of ["claude_desktop_config.json", "cursor_mcp.json"]) {
      const cfg = JSON.parse(fs.readFileSync(path.join(EXAMPLES_DIR, cfgFile), "utf8"));
      assert.ok(cfg?.mcpServers?.autocad, `${cfgFile} must define mcpServers.autocad`);
      assert.equal(cfg.mcpServers.autocad.command, "node");
    }
    const csvLines = fs
      .readFileSync(path.join(EXAMPLES_DIR, "sample_survey_penzd.csv"), "utf8")
      .trim()
      .split(/\r?\n/);
    assert.equal(csvLines.length, 25, `Expected 25 PENZD rows, got ${csvLines.length}`);
    console.log("[PASS] Test 10: Verified offline acad_status, JSON configs & sample_survey_penzd.csv (25 rows)");

    console.log("\nALL 10 PROTOCOL TESTS PASSED!");
  } finally {
    await client.close();
    if (!mockClosed) await closeServer(tcpServer);
  }
}

runTests().catch((err) => {
  console.error("\n[FAIL] Protocol test suite failed:", err);
  process.exit(1);
});
