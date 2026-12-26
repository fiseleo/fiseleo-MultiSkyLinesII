const fs = require("fs");
const path = require("path");

function fail(message) {
  console.error(`FAIL: ${message}`);
  process.exit(1);
}

function assert(condition, message) {
  if (!condition) {
    fail(message);
  }
}

const sourcePath = path.resolve(__dirname, "../../UI/src/index.js");
const source = fs.readFileSync(sourcePath, "utf8");

// Regression guard: this exact signature previously caused runtime crash
// when components expected props object but received positional args.
const legacyTabSignature = /function\s+(OverviewTab|ContractsTab|DebugTab)\s*\(\s*data\s*,\s*t\s*\)/m;
assert(!legacyTabSignature.test(source), "Legacy tab signature `function X(data, t)` detected.");

// Ensure tabs are instantiated with object props.
assert(
  source.includes('React.createElement(OverviewTab, { data, ui })'),
  "OverviewTab must be created with object props `{ data, ui }`."
);
assert(
  source.includes('React.createElement(ContractsTab, { data, ui })'),
  "ContractsTab must be created with object props `{ data, ui }`."
);
assert(
  source.includes('React.createElement(DebugTab, { data, ui })'),
  "DebugTab must be created with object props `{ data, ui }`."
);

// Ensure helper translator is used instead of passing runtime function prop.
assert(
  source.includes("function tr(ui, key, fallback)"),
  "Translator helper `tr(ui, key, fallback)` is missing."
);
assert(
  !source.includes("const t = React.useCallback"),
  "Unexpected callback translator detected; risk of `t is not a function` regression."
);

// Ensure CS2 UI module exports hasCSS and completed contracts UI.
assert(
  source.includes("export const hasCSS"),
  "UI module must export `hasCSS` for CS2 1.7."
);
assert(
  source.includes("effectiveUnitsPerTick"),
  "ContractsTab must display `effectiveUnitsPerTick` delivery status."
);
assert(
  !source.includes("not functional yet"),
  "Obsolete 'not functional yet' warning should be removed."
);
assert(
  source.includes("function ChatTab"),
  "ChatTab must exist in UI module."
);
assert(
  source.includes('safeTrigger("requestSnapshot"'),
  "OverviewTab must trigger `requestSnapshot` for View City."
);
assert(
  source.includes('safeTrigger("requestVisit"'),
  "OverviewTab must trigger `requestVisit` for Visit 3D City."
);
assert(
  source.includes("(resource + 1) % 4"),
  "ContractsTab must cycle across all 4 resources including Garbage/Waste."
);
assert(
  source.includes('safeTrigger("toggleRoadBridge"'),
  "OverviewTab must trigger `toggleRoadBridge` for cross-city road link."
);
assert(
  source.includes('safeTrigger("sendRoadConvoy"'),
  "OverviewTab must trigger `sendRoadConvoy` for testing cross-city traffic."
);
assert(
  source.includes('safeTrigger("toggleLiveStream"'),
  "OverviewTab must trigger `toggleLiveStream` for real-time viewport streaming."
);
assert(
  source.includes('safeTrigger("returnToOwnCity"'),
  "OverviewTab must trigger `returnToOwnCity` during live 3D visit."
);
assert(
  source.includes("borderRoad"),
  "OverviewTab must display road border indicator pill."
);
assert(
  source.includes("function ModsTab"),
  "ModsTab must exist in UI module."
);
assert(
  source.includes('safeTrigger("syncHostMods")'),
  "ModsTab must trigger `syncHostMods`."
);
assert(
  source.includes('safeTrigger("sendMapPing")'),
  "OverviewTab must trigger `sendMapPing`."
);
assert(
  source.includes('safeTrigger("toggleCoopBuild")'),
  "OverviewTab must trigger `toggleCoopBuild`."
);
assert(
  source.includes('safeTrigger("copyPublicEndpoint")'),
  "OverviewTab must trigger `copyPublicEndpoint` when UPnP is mapped."
);
assert(
  source.includes("borderTrain"),
  "OverviewTab must support multi-modal transit border pills."
);

assert(
  source.includes("MultiSkyLinesII_launcher_pos_v1"),
  "LauncherButton must persist custom position in localStorage."
);
assert(
  source.includes("resetLauncherPos"),
  "UI module must provide `resetLauncherPos` for resetting launcher button position."
);
assert(
  source.includes("onMouseDown: handleMouseDown"),
  "LauncherButton must support mouse dragging."
);
assert(
  source.includes('"reset_button_pos"'),
  "MultiplayerPanel header must include localized reset button control."
);

console.log("UI regression checks passed.");
