import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const SERVER_PATH = path.resolve(__dirname, "server.js");
const SAMPLE_CSV = path.resolve(__dirname, "..", "examples", "sample_survey_penzd.csv");
const SCREENSHOT_PATH = path.join(os.tmpdir(), "autocad_mcp_live_verify.png");

function parseToolResult(res) {
  const txt = res?.content?.[0]?.text || "";
  let parsed = null;
  try {
    parsed = JSON.parse(txt);
  } catch {
    parsed = txt;
  }
  if (res?.isError) {
    throw new Error(`Tool returned isError=true: ${txt}`);
  }
  return parsed;
}

async function run() {
  const transport = new StdioClientTransport({
    command: process.execPath,
    args: [SERVER_PATH],
    env: { ...process.env, AUTOCAD_MCP_HOST: "127.0.0.1", AUTOCAD_MCP_PORT: "18766" },
    stderr: "pipe",
  });

  if (transport.stderr) {
    transport.stderr.on("data", (d) => process.stderr.write("[server stderr] " + d.toString()));
  }

  const client = new Client({ name: "autocad-e2e-verifier", version: "1.1.0" });
  await client.connect(transport);

  try {
    console.log("1) Listing MCP tools & resources...");
    const toolsRes = await client.listTools();
    const resourcesRes = await client.listResources();
    console.log(`   Tools: ${toolsRes.tools.length}, Resources: ${resourcesRes.resources.length}`);
    if (toolsRes.tools.length !== 20) {
      throw new Error(`Expected 20 tools, got ${toolsRes.tools.length}`);
    }

    console.log("2) Checking initial acad_status...");
    const st0 = parseToolResult(await client.callTool({ name: "acad_status", arguments: {} }));
    console.log(`   Initial connected=${st0.connected}, acadRunning=${st0.acadRunning}`);

    if (!st0.connected) {
      console.log("3) Launching AutoCAD via acad_launch (waiting up to 150s)...");
      const launchRes = parseToolResult(
        await client.callTool({
          name: "acad_launch",
          arguments: { waitForBridge: true, timeoutSec: 150 },
        })
      );
      console.log("   Launch result:", JSON.stringify(launchRes));
      if (!launchRes.bridgeConnected) {
        throw new Error("AutoCAD bridge did not connect after launch.");
      }
    }

    console.log("4) Creating fresh AutoCAD drawing via acad_new_drawing...");
    const newDoc = parseToolResult(await client.callTool({ name: "acad_new_drawing", arguments: {} }));
    console.log("   New drawing:", JSON.stringify(newDoc));

    console.log("5) Creating layers A-WALL & A-ANNO...");
    parseToolResult(
      await client.callTool({
        name: "acad_create_or_update_layer",
        arguments: { name: "A-WALL", colorIndex: 4, setCurrent: true },
      })
    );
    parseToolResult(
      await client.callTool({
        name: "acad_create_or_update_layer",
        arguments: { name: "A-ANNO", colorIndex: 2 },
      })
    );

    console.log("6) Testing dryRun preview on acad_draw_entities...");
    const dryRes = parseToolResult(
      await client.callTool({
        name: "acad_draw_entities",
        arguments: {
          dryRun: true,
          defaultLayer: "A-WALL",
          entities: [
            {
              type: "polyline",
              closed: true,
              points: [
                [0, 0],
                [120, 0],
                [120, 100],
                [0, 100],
              ],
            },
          ],
        },
      })
    );
    console.log("   Dry-run:", JSON.stringify(dryRes));
    if (!dryRes.dryRun || dryRes.estimatedItemCount !== 1) {
      throw new Error("Expected dryRun=true and estimatedItemCount=1");
    }

    console.log("7) Drawing synthetic site/floorplan geometry...");
    const drawn = parseToolResult(
      await client.callTool({
        name: "acad_draw_entities",
        arguments: {
          defaultLayer: "A-WALL",
          entities: [
            {
              type: "polyline",
              closed: true,
              width: 0.4,
              points: [
                [0, 0],
                [120, 0],
                [120, 100],
                [0, 100],
              ],
            },
            { type: "line", start: [55, 0, 0], end: [55, 70, 0] },
            { type: "line", start: [55, 55, 0], end: [120, 55, 0] },
            { type: "circle", center: [28, 52, 0], radius: 14, colorIndex: 5 },
            { type: "arc", center: [55, 70, 0], radius: 18, startAngleDeg: 0, endAngleDeg: 90, colorIndex: 1 },
            {
              type: "mtext",
              layer: "A-ANNO",
              position: [4, 110, 0],
              content: "AUTOCAD MCP v1.1 LIVE TEST",
              height: 4.5,
            },
          ],
        },
      })
    );
    console.log(`   Drawn=${drawn.createdCount} entities`);

    console.log("8) Importing 25 PENZD points via acad_import_points_csv...");
    const imp = parseToolResult(
      await client.callTool({
        name: "acad_import_points_csv",
        arguments: {
          csvPath: SAMPLE_CSV,
          format: "PENZD",
          pointsLayer: "SURV-PTS",
          labelsLayer: "SURV-LBL",
          createLabels: true,
          textHeight: 1.8,
        },
      })
    );
    console.log(`   Imported points=${imp.createdPoints}, labels=${imp.createdLabels}`);
    if (imp.createdPoints !== 25) {
      throw new Error(`Expected 25 points imported, got ${imp.createdPoints}`);
    }

    console.log("9) Running quantity takeoff via acad_measure_geometry...");
    const meas = parseToolResult(
      await client.callTool({ name: "acad_measure_geometry", arguments: { layer: "A-WALL" } })
    );
    console.log("   Takeoff A-WALL:", JSON.stringify(meas));
    if (meas.totalLength <= 0 || meas.totalArea <= 0) {
      throw new Error("Expected positive totalLength and totalArea on A-WALL");
    }

    console.log("10) Testing acad_list_blocks & acad_run_lisp...");
    const blks = parseToolResult(await client.callTool({ name: "acad_list_blocks", arguments: {} }));
    const lisp = parseToolResult(
      await client.callTool({ name: "acad_run_lisp", arguments: { expression: '(list (+ 2000 22) (getvar "CLAYER"))' } })
    );
    console.log(`   Blocks=${blks.blockCount}, Layouts=${blks.layoutCount}, LISP=${lisp.result}`);

    console.log("11) Zooming extents & capturing viewport PNG...");
    parseToolResult(await client.callTool({ name: "acad_zoom", arguments: { mode: "extents" } }));
    const img = parseToolResult(
      await client.callTool({
        name: "acad_export_view_image",
        arguments: { outputPath: SCREENSHOT_PATH, width: 1280, height: 720 },
      })
    );
    console.log("   Screenshot:", JSON.stringify(img));

    console.log("12) Reading MCP resource autocad://summary...");
    const summaryRes = await client.readResource({ uri: "autocad://summary" });
    console.log("   Summary:", summaryRes.contents[0].text.replace(/\s+/g, " ").slice(0, 180));

    console.log("\n=== ALL 12 LIVE AUTOCAD MCP v1.1 E2E TESTS PASSED! ===");
  } finally {
    await client.close();
  }
}

run().catch((err) => {
  console.error("\nE2E TEST FAILED:", err);
  process.exit(1);
});
