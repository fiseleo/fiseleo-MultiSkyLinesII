import React from "react";
import { bindValue, trigger, useValue } from "cs2/api";
import { Portal } from "cs2/ui";
const GROUP = "multisky";
const payload$ = bindValue(GROUP, "payload", "{}");
const visible$ = bindValue(GROUP, "visible", false);
const EMPTY_DATA = Object.freeze({ ui: {}, states: [], contracts: [], proposals: [], logs: [] });

function tr(ui, key, fallback) {
  const v = ui && ui[key];
  return typeof v === "string" && v.length > 0 ? v : fallback;
}

function safeTrigger(name, ...args) {
  try {
    const normalized = [];
    for (let i = 0; i < args.length; i++) {
      if (args[i] !== undefined) {
        normalized.push(args[i]);
      }
    }
    trigger(GROUP, name, ...normalized);
    return true;
  } catch (e) {
    bridgeHeartbeat(`trigger error ${name}: ${e && e.message ? e.message : String(e)}`);
    return false;
  }
}

function packRespond(id, accept) {
  if (id == null) return "";
  return `${id}|${accept ? "1" : "0"}`;
}

function bridgeHeartbeat(message) {
  try {
    safeTrigger("uiPing", message);
  } catch (_e) {
  }
  try {
    if (typeof engine !== "undefined" && engine && typeof engine.trigger === "function") {
      engine.trigger(GROUP, "uiPing", message);
    }
  } catch (_e) {
  }
}

bridgeHeartbeat("module bootstrap");
setInterval(() => bridgeHeartbeat("module heartbeat"), 2000);

function safeParsePayload(payloadText) {
  try {
    if (!payloadText || typeof payloadText !== "string") {
      return {};
    }
    return JSON.parse(payloadText);
  } catch (_e) {
    return {};
  }
}

function resourceLabel(resource, ui) {
  switch (resource) {
    case 0:
      return tr(ui, "resource_electricity", "Electricity");
    case 1:
      return tr(ui, "resource_water", "Water");
    case 2:
      return tr(ui, "resource_sewage", "Sewage");
    case 3:
      return tr(ui, "resource_waste", "Waste");
    default:
      return tr(ui, "resource_unknown", "Unknown");
  }
}

function resourceName(resource, ui) {
  return resourceLabel(Number(resource), ui);
}

function formatNumber(value, fractionDigits = 0) {
  const n = Number(value);
  const safe = Number.isFinite(n) ? n : 0;
  const fixed = safe.toFixed(Math.max(0, fractionDigits));
  const parts = fixed.split(".");
  const sign = parts[0].startsWith("-") ? "-" : "";
  const intRaw = sign ? parts[0].slice(1) : parts[0];
  const intGrouped = intRaw.replace(/\B(?=(\d{3})+(?!\d))/g, " ");
  if (parts.length === 1 || fractionDigits <= 0) {
    return `${sign}${intGrouped}`;
  }
  return `${sign}${intGrouped}.${parts[1]}`;
}

function formatMoney(value) {
  return `$${formatNumber(value, 0)}`;
}

function rate(resource, units) {
  const n = Number(units) || 0;
  if (resource === 0) {
    const kw = n / 10;
    const mw = kw / 1000;
    if (Math.abs(mw) >= 1000) return `${formatNumber(mw / 1000, 2)} GW/tick`;
    if (Math.abs(mw) >= 1) return `${formatNumber(mw, 2)} MW/tick`;
    return `${formatNumber(kw, 2)} kW/tick`;
  }
  if (resource === 3) {
    return `${formatNumber(n, 0)} t/mo`;
  }
  return `${formatNumber(n, 0)} m3/tick`;
}

function getResourceMaxAvailable(state, resource) {
  if (!state) return 0;
  if (resource === 0) return Math.max(0, Number(state.elecProd || 0) - Number(state.elecCons || 0));
  if (resource === 1) return Math.max(0, Number(state.waterCap || 0) - Number(state.waterCons || 0));
  if (resource === 3) return Math.max(0, Number(state.garbageProcCap || 0) - Number(state.garbageProd || 0));
  return Math.max(0, Number(state.sewCap || 0) - Number(state.sewCons || 0));
}

function panelStyle() {
  return {
    position: "absolute",
    top: "50%",
    left: "50%",
    transform: "translate(-50%, -50%)",
    width: "640rem",
    height: "530rem",
    background: "linear-gradient(170deg, rgba(20,33,47,0.96), rgba(12,19,30,0.96))",
    border: "1rem solid rgba(127,173,214,0.55)",
    borderRadius: "14rem",
    boxShadow: "0 16rem 42rem rgba(0,0,0,0.55)",
    color: "#e6f1ff",
    pointerEvents: "auto",
    overflow: "hidden"
  };
}

const styles = {
  shell: panelStyle(),
  header: {
    display: "flex",
    alignItems: "center",
    justifyContent: "space-between",
    padding: "14rem 16rem 10rem 16rem",
    borderBottom: "1rem solid rgba(126,170,209,0.3)"
  },
  title: { fontSize: "17rem", fontWeight: 700, letterSpacing: "0.2rem" },
  meta: { fontSize: "11rem", color: "#9ab5d1" },
  tabs: { display: "flex", gap: "8rem", padding: "10rem 12rem" },
  tab: {
    border: "1rem solid rgba(120,160,196,0.5)",
    borderRadius: "9rem",
    background: "rgba(44,72,100,0.52)",
    color: "#dbe9f8",
    padding: "6rem 12rem",
    fontSize: "12rem",
    cursor: "pointer"
  },
  tabActive: {
    border: "1rem solid rgba(143,188,227,0.9)",
    background: "rgba(72,122,172,0.66)",
    color: "#f2f8ff"
  },
  content: {
    height: "430rem",
    overflowY: "auto",
    padding: "8rem 12rem 12rem 12rem"
  },
  card: {
    background: "rgba(32,51,73,0.66)",
    border: "1rem solid rgba(110,150,188,0.38)",
    borderRadius: "10rem",
    padding: "10rem 12rem",
    marginBottom: "10rem"
  },
  warningCard: {
    background: "rgba(209, 117, 0, 0.18)",
    border: "1rem solid rgba(235, 154, 45, 0.75)",
    borderRadius: "10rem",
    padding: "10rem 12rem",
    marginBottom: "10rem",
    color: "#ffe7c6"
  },
  row: { display: "flex", justifyContent: "space-between", gap: "12rem", fontSize: "12rem", marginBottom: "4rem" },
  muted: { color: "#9eb7d3", fontSize: "11rem" },
  iconLine: { display: "flex", alignItems: "center", gap: "6rem" },
  iconChip: {
    width: "22rem",
    height: "22rem",
    borderRadius: "999rem",
    display: "flex",
    alignItems: "center",
    justifyContent: "center",
    boxShadow: "inset 0 0 0 1rem rgba(255,255,255,0.35), 0 2rem 8rem rgba(0,0,0,0.25)"
  },
  iconSm: { width: "14rem", height: "14rem", display: "block" },
  iconElecChip: { background: "rgba(238, 178, 35, 0.95)" },
  iconWaterChip: { background: "rgba(52, 163, 230, 0.95)" },
  iconSewageChip: { background: "rgba(137, 89, 57, 0.95)" },
  iconWasteChip: { background: "rgba(103, 122, 138, 0.95)" },
  resourceList: { marginTop: "8rem", display: "flex", flexDirection: "column", gap: "6rem" },
  resourceRow: {
    display: "flex",
    alignItems: "center",
    justifyContent: "space-between",
    gap: "6rem",
    border: "1rem solid rgba(126,170,209,0.22)",
    borderRadius: "9rem",
    background: "rgba(24,40,58,0.55)",
    padding: "5rem 8rem"
  },
  resourceLeft: { display: "flex", alignItems: "center", gap: "12rem", minWidth: "138rem" },
  resourceRight: { display: "flex", alignItems: "center", gap: "12rem", marginLeft: "auto" },
  statBadge: {
    width: "170rem",
    flex: "0 0 170rem",
    borderRadius: "7rem",
    background: "rgba(66,101,134,0.45)",
    border: "1rem solid rgba(130,173,210,0.38)",
    padding: "3rem 5rem",
    color: "#e1eefb",
    fontSize: "10rem",
    fontVariantNumeric: "tabular-nums",
    display: "flex",
    alignItems: "center",
    justifyContent: "space-between",
    gap: "6rem",
    textAlign: "left",
    whiteSpace: "nowrap",
    overflow: "hidden",
    textOverflow: "ellipsis"
  },
  statLabel: { color: "#9eb7d3", flex: "0 0 auto" },
  statValue: { marginLeft: "auto", textAlign: "right", minWidth: 0 },
  resourceTypeCell: {
    display: "flex",
    alignItems: "center",
    gap: "7rem"
  },
  infoCard: {
    background: "rgba(38, 92, 130, 0.34)",
    border: "1rem solid rgba(102, 178, 224, 0.65)",
    borderRadius: "10rem",
    padding: "10rem 12rem",
    marginBottom: "10rem",
    color: "#e6f5ff"
  },
  statusPill: {
    borderRadius: "999rem",
    padding: "2rem 7rem",
    fontSize: "10rem",
    border: "1rem solid rgba(130,173,210,0.45)",
    background: "rgba(44,72,100,0.65)",
    color: "#dbe9f8"
  },
  statusPillOk: {
    border: "1rem solid rgba(86, 204, 140, 0.7)",
    background: "rgba(38, 112, 74, 0.55)",
    color: "#d9ffea"
  },
  statusPillDim: {
    border: "1rem solid rgba(150, 165, 180, 0.35)",
    background: "rgba(30, 42, 54, 0.5)",
    color: "#7f94a8"
  },
  btnRow: { display: "flex", gap: "8rem", marginTop: "8rem", flexWrap: "wrap" },
  actionBtn: {
    border: "1rem solid rgba(133,178,217,0.7)",
    borderRadius: "8rem",
    background: "rgba(75,123,172,0.64)",
    color: "#eff7ff",
    fontSize: "11rem",
    padding: "5rem 9rem",
    cursor: "pointer"
  }
};

function TabButton(props) {
  const merged = props.active ? { ...styles.tab, ...styles.tabActive } : styles.tab;
  return React.createElement("button", { type: "button", onClick: props.onClick, style: merged }, props.label);
}

function iconSvg(path, viewBox = "0 0 24 24") {
  return React.createElement(
    "svg",
    { viewBox, style: styles.iconSm, "aria-hidden": true },
    React.createElement("path", { d: path, fill: "#0f1a24" })
  );
}

const energyGlyph = () => iconSvg("M13.2 2 4 14h6l-1 8L20 10h-6.2L13.2 2z");
const waterGlyph = () => iconSvg("M12 2c-.3 0-.6.2-.8.5L6.5 9.1A7 7 0 1 0 17.5 9l-4.7-6.5A1 1 0 0 0 12 2z");
const trashGlyph = () => iconSvg("M9 3h6l1 2h4v2h-1l-1 13a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2L5 7H4V5h4l1-2zm0 5v11h2V8H9zm4 0v11h2V8h-2zM10.2 5h3.6l-.5-1h-2.6l-.5 1z");

function OverviewTab({ data, ui }) {
  const states = Array.isArray(data.states) ? data.states : [];
  const formatWaste = (v) => `${formatNumber(v || 0, 0)} t/mo`;
  const wasteProduction = (s) => Number(s.garbageProd || 0);
  const wasteSurplusValue = (s) => {
    const cap = Number(s.garbageProcCap || 0);
    const prod = Number(s.garbageProd || 0);
    return cap > 0 ? formatWaste(cap - prod) : "N/A";
  };
  const metricBadge = (label, value, extraStyle) =>
    React.createElement(
      "div",
      { style: { ...styles.statBadge, ...(extraStyle || null) } },
      React.createElement("span", { style: styles.statLabel }, `${label}`),
      React.createElement("span", { style: styles.statValue }, value)
    );
  const localName = data.localName || "";
  const snapshot = data.snapshot || {};
  const visit = data.visit || {};
  const roadBridge = data.roadBridge || {};
  const liveVisit = data.liveVisit || {};
  const upnp = data.upnp || {};
  const modSync = data.modSync || {};
  const statusBannerText = !data.networkEnabled
    ? tr(ui, "status_disabled", "Network disabled (enable in Options -> MS2)")
    : data.mode === "Host"
      ? `${tr(ui, "status_host_listening", "Hosting")} (${data.lanEndpoint || data.destination || "?"}) · ${tr(ui, "peers_count", "Peers")}: ${Number(data.connectedPeers || 0)}`
      : data.clientConnected
        ? `${tr(ui, "status_client_connected", "Connected")} (${data.destination || "?"})`
        : `${tr(ui, "status_client_connecting", "Connecting...")} (${data.destination || "?"})`;
  const borderPill = (label, ok) =>
    React.createElement(
      "span",
      { style: { ...styles.statusPill, ...(ok ? styles.statusPillOk : styles.statusPillDim) } },
      label
    );
  return React.createElement(
    React.Fragment,
    null,
    React.createElement(
      "div",
      { style: { ...styles.card, padding: "7rem 10rem", borderColor: data.networkEnabled ? "rgba(102,178,224,0.55)" : "rgba(235,154,45,0.65)" } },
      React.createElement(
        "div",
        { style: { ...styles.row, marginBottom: 0, alignItems: "center" } },
        React.createElement("span", { style: { fontSize: "11rem" } }, statusBannerText),
        React.createElement(
          "div",
          { style: { display: "flex", alignItems: "center", gap: "6rem" } },
          data.passwordProtected ? React.createElement("span", { style: { ...styles.statusPill, borderColor: "rgba(235,180,65,0.7)", color: "#ffe3a8" } }, tr(ui, "password_protected", "PWD")) : null,
          React.createElement(
            "span",
            { style: { ...styles.statusPill, ...(modSync.synced !== false ? styles.statusPillOk : { borderColor: "rgba(235,165,55,0.8)", background: "rgba(150,95,25,0.5)", color: "#ffe8b6" }) } },
            modSync.synced !== false ? tr(ui, "mods_ok", "Mods OK") : `${Number(modSync.missingCount || 0)} ${tr(ui, "mods_missing", "missing")}`
          ),
          data.networkEnabled && data.mode === "Host" && upnp.publicEndpoint
            ? React.createElement("button", { type: "button", style: { ...styles.actionBtn, padding: "2rem 7rem", fontSize: "10rem", borderColor: "rgba(86,204,140,0.8)" }, onClick: () => safeTrigger("copyPublicEndpoint") }, `${tr(ui, "copy_public_ip", "Copy WAN")}`)
            : null,
          data.networkEnabled && data.mode === "Host" && data.lanEndpoint
            ? React.createElement("button", { type: "button", style: { ...styles.actionBtn, padding: "2rem 7rem", fontSize: "10rem" }, onClick: () => safeTrigger("copyLanEndpoint") }, tr(ui, "copy_ip", "Copy IP"))
            : null,
          React.createElement("span", { style: styles.muted }, `v${data.version || "?"}`)
        )
      ),
      data.networkEnabled && data.mode === "Host" && upnp.status && upnp.status !== "Idle"
        ? React.createElement("div", { style: { ...styles.muted, marginTop: "3rem", fontSize: "10rem" } }, `${tr(ui, "upnp_label", "UPnP")}: ${upnp.status}${upnp.publicEndpoint ? ` (${upnp.publicEndpoint})` : ""}`)
        : null
    ),
    liveVisit.active || liveVisit.hasVisitors
      ? React.createElement(
          "div",
          { style: { ...styles.infoCard, borderColor: "rgba(66,224,196,0.85)", background: "rgba(24,96,104,0.42)" } },
          React.createElement(
            "div",
            { style: { ...styles.row, alignItems: "center" } },
            React.createElement("strong", null, liveVisit.active ? `${tr(ui, "live_visit_title", "LIVE 3D VISIT")} — ${liveVisit.hostPlayer || "?"}` : `${tr(ui, "live_visit_title", "LIVE 3D VISIT")} (Hosting)`),
            React.createElement("span", { style: { ...styles.statusPill, ...styles.statusPillOk } }, `${tr(ui, "live_visit_synced", "Live Sync")}: +${Number(liveVisit.objAdded || 0)}B / +${Number(liveVisit.netAdded || 0)}R / +${Number(liveVisit.zonesUpdated || 0)}Z / -${Number(liveVisit.deleted || 0)}`)
          ),
          React.createElement(
            "div",
            { style: styles.btnRow },
            liveVisit.active
              ? React.createElement("button", { type: "button", style: styles.actionBtn, onClick: () => safeTrigger("toggleFollowHost") }, liveVisit.followHost ? tr(ui, "follow_host_on", "Follow Host: ON") : tr(ui, "follow_host_off", "Follow Host: OFF"))
              : null,
            liveVisit.active
              ? React.createElement("button", { type: "button", style: styles.actionBtn, onClick: () => safeTrigger("jumpToHostCamera"), disabled: !liveVisit.hasHostCamera }, tr(ui, "jump_host", "Jump to Host"))
              : null,
            React.createElement("button", { type: "button", style: { ...styles.actionBtn, borderColor: "rgba(255,95,180,0.8)" }, onClick: () => safeTrigger("sendMapPing") }, tr(ui, "send_ping", "3D Ping")),
            liveVisit.hasActivePing
              ? React.createElement("button", { type: "button", style: { ...styles.actionBtn, borderColor: "rgba(255,210,80,0.8)" }, onClick: () => safeTrigger("jumpToMapPing") }, tr(ui, "jump_ping", "Go to Ping"))
              : null,
            data.mode === "Host"
              ? React.createElement("button", { type: "button", style: { ...styles.actionBtn, ...(liveVisit.coopEnabled ? { borderColor: "rgba(86,204,140,0.8)", background: "rgba(38,112,74,0.65)" } : null) }, onClick: () => safeTrigger("toggleCoopBuild") }, liveVisit.coopEnabled ? tr(ui, "coop_build_on", "Co-op Build: ON") : tr(ui, "coop_build_off", "Co-op Build: OFF"))
              : React.createElement("span", { style: { ...styles.statusPill, ...(liveVisit.coopEnabled ? styles.statusPillOk : styles.statusPillDim) } }, liveVisit.coopEnabled ? tr(ui, "coop_build_on", "Co-op Build: ON") : tr(ui, "coop_build_off", "Co-op Build: OFF")),
            liveVisit.active
              ? React.createElement("button", { type: "button", style: { ...styles.actionBtn, borderColor: "rgba(255,190,90,0.8)", background: "rgba(150,95,28,0.65)" }, onClick: () => safeTrigger("returnToOwnCity") }, tr(ui, "return_own_city", "Return to My City"))
              : null
          )
        )
      : null,
    data.networkEnabled
      ? React.createElement(
          "div",
          { style: { ...styles.card, padding: "8rem 10rem", borderColor: roadBridge.enabled && roadBridge.partners ? "rgba(66,220,170,0.65)" : "rgba(110,150,188,0.38)" } },
          React.createElement(
            "div",
            { style: { ...styles.row, alignItems: "center", marginBottom: "4rem" } },
            React.createElement("strong", null, `${tr(ui, "road_bridge_title", "Cross-City Road Link")} (${Number(roadBridge.borderCount || 0)})`),
            React.createElement(
              "span",
              { style: { ...styles.statusPill, ...(roadBridge.enabled && roadBridge.partners ? styles.statusPillOk : styles.statusPillDim) } },
              roadBridge.partners ? roadBridge.partners : tr(ui, "road_no_partner", "Waiting for partner city with highway border...")
            )
          ),
          React.createElement(
            "div",
            { style: { ...styles.row, alignItems: "center", marginBottom: "4rem" } },
            React.createElement("span", { style: styles.muted }, `${tr(ui, "road_sent", "Sent")}: ${Number(roadBridge.carsSent || 0)}/${Number(roadBridge.trucksSent || 0)} · ${tr(ui, "road_received", "Arrived")}: ${Number(roadBridge.carsReceived || 0)}/${Number(roadBridge.trucksReceived || 0)} · ${tr(ui, "border_train", "Train")}: ${Number(roadBridge.trainsExchanged || 0)} · ${tr(ui, "border_ship", "Ship")}: ${Number(roadBridge.shipsExchanged || 0)} · ${tr(ui, "border_air", "Air")}: ${Number(roadBridge.planesExchanged || 0)} · ${tr(ui, "trade_income", "Trade")}: +${formatMoney(roadBridge.tradeIncome || 0)}`),
            React.createElement(
              "div",
              { style: { display: "flex", gap: "6rem", flexShrink: 0 } },
              React.createElement("button", { type: "button", style: { ...styles.actionBtn, padding: "2rem 7rem", fontSize: "10rem" }, onClick: () => safeTrigger("toggleRoadBridge") }, roadBridge.enabled ? tr(ui, "road_bridge_on", "Road Bridge: ON") : tr(ui, "road_bridge_off", "Road Bridge: OFF")),
              React.createElement("button", { type: "button", style: { ...styles.actionBtn, padding: "2rem 7rem", fontSize: "10rem" }, onClick: () => safeTrigger("sendRoadConvoy"), disabled: !roadBridge.enabled || !roadBridge.hasBorder || !roadBridge.partners }, tr(ui, "road_convoy", "Send Test Convoy"))
            )
          )
        )
      : null,
    visit.status || visit.readySaveName
      ? React.createElement(
          "div",
          { style: styles.infoCard },
          React.createElement("div", { style: styles.row }, React.createElement("strong", null, visit.readySaveName ? `${tr(ui, "visit_ready", "City ready to visit:")} ${visit.readyPlayer || ""}` : visit.status), React.createElement("span", { style: styles.muted }, `${Number(visit.progress || 0)}%`)),
          visit.readySaveName
            ? React.createElement(
                React.Fragment,
                null,
                React.createElement("div", { style: { fontSize: "10rem", color: "#cfe9fb", marginBottom: "6rem" } }, tr(ui, "visit_backup_info", "Auto-backs up your city and enables real-time live building, road, and camera sync.")),
                React.createElement("button", { type: "button", style: styles.actionBtn, onClick: () => safeTrigger("loadVisitedCity") }, tr(ui, "enter_live_visit", "Enter Live 3D Visit"))
              )
            : null
        )
      : null,
    snapshot.dataUrl
      ? React.createElement(
          "div",
          { style: styles.card },
          React.createElement(
            "div",
            { style: { ...styles.row, alignItems: "center" } },
            React.createElement("strong", null, `${tr(ui, "snapshot_title", "Live City View")} — ${snapshot.player || "?"}`),
            React.createElement(
              "div",
              { style: { display: "flex", gap: "6rem", alignItems: "center" } },
              snapshot.time ? React.createElement("span", { style: styles.muted }, snapshot.time) : null,
              React.createElement("button", { type: "button", style: { ...styles.actionBtn, padding: "2rem 7rem", fontSize: "10rem", ...(snapshot.liveStreaming ? { borderColor: "rgba(86,204,140,0.8)", background: "rgba(38,112,74,0.65)" } : null) }, onClick: () => safeTrigger("toggleLiveStream", snapshot.player) }, snapshot.liveStreaming ? tr(ui, "live_stream_on", "Live Stream: ON") : tr(ui, "live_stream_off", "Live Stream: OFF")),
              React.createElement("button", { type: "button", style: { ...styles.actionBtn, padding: "2rem 7rem", fontSize: "10rem" }, onClick: () => safeTrigger("requestSnapshot", snapshot.player) }, tr(ui, "refresh_snapshot", "Refresh")),
              React.createElement("button", { type: "button", style: { ...styles.actionBtn, padding: "2rem 7rem", fontSize: "10rem" }, onClick: () => safeTrigger("clearSnapshot") }, tr(ui, "close", "Close"))
            )
          ),
          React.createElement("img", { src: snapshot.dataUrl, alt: snapshot.player || "city", style: { width: "100%", borderRadius: "8rem", border: "1rem solid rgba(127,173,214,0.35)" } })
        )
      : null,
    states.map((s, i) =>
      React.createElement(
        "div",
        { key: `st-${i}`, style: styles.card },
        React.createElement(
          "div",
          { style: { ...styles.row, alignItems: "center" } },
          React.createElement("strong", null, s.name || "Unknown"),
          React.createElement(
            "div",
            { style: { display: "flex", alignItems: "center", gap: "6rem" } },
            s.simDate ? React.createElement("span", { style: styles.muted }, s.simDate) : null,
            React.createElement(
              "span",
              { style: { ...styles.statusPill, ...(s.isPaused ? styles.statusPillDim : styles.statusPillOk) } },
              s.isPaused ? tr(ui, "paused", "Paused") : `${Number(s.simSpeed || 1)}x`
            ),
            React.createElement("span", { style: styles.muted }, `${tr(ui, "ping", "Ping")} ${s.pingMs != null ? s.pingMs : "n/a"} ms`)
          )
        ),
        React.createElement(
          "div",
          { style: { ...styles.row, alignItems: "center" } },
          React.createElement("span", null, `${tr(ui, "population", "Population")} ${formatNumber(s.population || 0)}`),
          React.createElement("span", null, formatMoney(s.money || 0))
        ),
        React.createElement(
          "div",
          { style: { display: "flex", alignItems: "center", gap: "6rem", marginBottom: "6rem", flexWrap: "wrap" } },
          React.createElement("span", { style: styles.muted }, `${tr(ui, "border_connections", "Borders")}:`),
          borderPill(tr(ui, "resource_electricity", "Electricity"), !!s.borderElec),
          borderPill(tr(ui, "resource_water", "Water"), !!s.borderWater),
          borderPill(tr(ui, "resource_sewage", "Sewage"), !!s.borderSew),
          borderPill(`${tr(ui, "border_road", "Road")} (${Number(s.borderRoadCount || 0)})`, !!s.borderRoad),
          s.borderTrain ? borderPill(tr(ui, "border_train", "Train"), true) : null,
          s.borderShip ? borderPill(tr(ui, "border_ship", "Ship"), true) : null,
          s.borderAir ? borderPill(tr(ui, "border_air", "Air"), true) : null,
          s.name && s.name !== localName
            ? React.createElement(
                "div",
                { style: { display: "flex", gap: "6rem", marginLeft: "auto" } },
                React.createElement("button", { type: "button", style: { ...styles.actionBtn, padding: "2rem 8rem", fontSize: "10rem" }, onClick: () => safeTrigger("requestSnapshot", s.name) }, tr(ui, "view_city", "View City")),
                React.createElement("button", { type: "button", style: { ...styles.actionBtn, padding: "2rem 8rem", fontSize: "10rem" }, onClick: () => safeTrigger("requestVisit", s.name) }, tr(ui, "visit_city", "Visit 3D City"))
              )
            : null
        ),
        React.createElement(
          "div",
          { style: styles.resourceList },
          React.createElement(
            "div",
            { style: styles.resourceRow },
            React.createElement(
              "div",
              { style: styles.resourceLeft },
                React.createElement("span", { style: { ...styles.iconChip, ...styles.iconElecChip, marginRight: "8rem" } }, energyGlyph()),
                React.createElement("span", { style: { marginLeft: "4rem" } }, tr(ui, "resource_electricity", "Electricity"))
            ),
            React.createElement(
              "div",
              { style: styles.resourceRight },
              metricBadge(tr(ui, "col_production", "Production"), rate(0, s.elecProd || 0)),
              metricBadge(tr(ui, "col_surplus", "Surplus"), rate(0, (s.elecProd || 0) - (s.elecCons || 0)), { marginLeft: "12rem" })
            )
          ),
          React.createElement(
            "div",
            { style: styles.resourceRow },
            React.createElement(
              "div",
              { style: styles.resourceLeft },
                React.createElement("span", { style: { ...styles.iconChip, ...styles.iconWaterChip, marginRight: "8rem" } }, waterGlyph()),
                React.createElement("span", { style: { marginLeft: "4rem" } }, tr(ui, "resource_water", "Water"))
            ),
            React.createElement(
              "div",
              { style: styles.resourceRight },
              metricBadge(tr(ui, "col_production", "Production"), rate(1, s.waterCap || 0)),
              metricBadge(tr(ui, "col_surplus", "Surplus"), rate(1, (s.waterCap || 0) - (s.waterCons || 0)), { marginLeft: "12rem" })
            )
          ),
          React.createElement(
            "div",
            { style: styles.resourceRow },
            React.createElement(
              "div",
              { style: styles.resourceLeft },
                React.createElement("span", { style: { ...styles.iconChip, ...styles.iconSewageChip, marginRight: "8rem" } }, waterGlyph()),
                React.createElement("span", { style: { marginLeft: "4rem" } }, tr(ui, "resource_sewage", "Sewage"))
            ),
            React.createElement(
              "div",
              { style: styles.resourceRight },
              metricBadge(tr(ui, "col_production", "Production"), rate(2, s.sewCap || 0)),
              metricBadge(tr(ui, "col_surplus", "Surplus"), rate(2, (s.sewCap || 0) - (s.sewCons || 0)), { marginLeft: "12rem" })
            )
          ),
          React.createElement(
            "div",
            { style: styles.resourceRow },
            React.createElement(
              "div",
              { style: styles.resourceLeft },
                React.createElement("span", { style: { ...styles.iconChip, ...styles.iconWasteChip, marginRight: "8rem" } }, trashGlyph()),
                React.createElement("span", { style: { marginLeft: "4rem" } }, tr(ui, "resource_waste", "Waste"))
            ),
            React.createElement(
              "div",
              { style: styles.resourceRight },
              metricBadge(tr(ui, "col_production", "Production"), formatWaste(wasteProduction(s))),
              metricBadge(tr(ui, "col_surplus", "Surplus"), wasteSurplusValue(s), { marginLeft: "12rem" })
            )
          )
        )
      )
    )
  );
}

function ContractsTab({ data, ui }) {
  const contracts = Array.isArray(data.contracts) ? data.contracts : [];
  const proposals = Array.isArray(data.proposals) ? data.proposals : [];
  const states = Array.isArray(data.states) ? data.states : [];
  const localName = data.localName || "";
  const localState = React.useMemo(() => states.find((s) => s && s.name === localName) || null, [states, localName]);
  const remotePlayers = React.useMemo(
    () => states.filter((s) => s && s.name && s.name !== localName).map((s) => s.name),
    [states, localName]
  );
  const [resource, setResource] = React.useState(0);
  const [targetBuyer, setTargetBuyer] = React.useState("");
  const [units, setUnits] = React.useState(0);
  const [price, setPrice] = React.useState(1000);
  const appliedElec = Number(data.appliedElec || 0);
  const appliedWater = Number(data.appliedWater || 0);
  const appliedSewage = Number(data.appliedSewage || 0);
  const appliedGarbage = Number(data.appliedGarbage || 0);
  const exchangeHubCount = Number(data.exchangeHubCount || 0);

  React.useEffect(() => {
    if (targetBuyer && !remotePlayers.includes(targetBuyer)) {
      setTargetBuyer("");
    }
  }, [remotePlayers, targetBuyer]);

  const cycleTargetBuyer = React.useCallback(() => {
    const options = [""].concat(remotePlayers);
    const idx = options.indexOf(targetBuyer);
    setTargetBuyer(options[(idx + 1) % options.length]);
  }, [remotePlayers, targetBuyer]);

  const committedOutgoing = React.useMemo(() => {
    return contracts
      .filter((c) => c && c.seller === localName && Number(c.resource) === Number(resource))
      .reduce((acc, c) => acc + Math.max(0, Number(c.unitsPerTick || 0)), 0);
  }, [contracts, localName, resource]);
  const localAppliedForResource = resource === 0 ? appliedElec : resource === 1 ? appliedWater : resource === 3 ? appliedGarbage : appliedSewage;
  const alreadyAppliedOutgoing = Math.max(0, -localAppliedForResource);
  const unappliedOutgoing = Math.max(0, committedOutgoing - alreadyAppliedOutgoing);
  const maxAvailableRaw = getResourceMaxAvailable(localState, resource);
  const maxOffer = Math.max(0, maxAvailableRaw - unappliedOutgoing);
  const unitStep = resource === 0 ? 100 : 10;

  React.useEffect(() => {
    if (maxOffer <= 0) {
      setUnits(0);
      return;
    }
    if (units <= 0) {
      setUnits(Math.min(Math.max(unitStep, 1000), maxOffer));
      return;
    }
    if (units > maxOffer) {
      setUnits(maxOffer);
    }
  }, [maxOffer, units, unitStep]);

  const sendProposal = React.useCallback(() => {
    if (!localName) return;
    const safeUnits = Math.max(1, Math.min(maxOffer, Number(units) || 0));
    const safePrice = Math.max(1, Number(price) || 1);
    if (safeUnits <= 0) return;
    const packed = `${localName}|${targetBuyer}|${resource}|${safeUnits}|${safePrice}`;
    safeTrigger("propose", packed);
  }, [localName, targetBuyer, resource, units, price, maxOffer]);

  const signedRate = (res, delta) => {
    const n = Number(delta || 0);
    return `${n > 0 ? "+" : ""}${rate(res, n)}`;
  };

  return React.createElement(
    React.Fragment,
    null,
    React.createElement(
      "div",
      { style: styles.infoCard },
      React.createElement(
        "div",
        { style: styles.row },
        React.createElement("strong", null, tr(ui, "transfer_status_title", "Active ECS Transfers")),
        React.createElement("span", { style: styles.muted }, `${tr(ui, "exchange_hubs", "Exchange Hubs")}: ${exchangeHubCount}`)
      ),
      React.createElement("div", { style: { fontSize: "11rem", color: "#cfe9fb", marginBottom: "6rem" } }, tr(ui, "contracts_info", "Contracts adjust power plants / exchange hubs, water pumps, and sewage outlets every simulation tick.")),
      React.createElement(
        "div",
        { style: { display: "flex", gap: "8rem", flexWrap: "wrap", fontSize: "10rem" } },
        React.createElement("span", { style: styles.statusPill }, `${tr(ui, "resource_electricity", "Electricity")}: ${signedRate(0, appliedElec)}`),
        React.createElement("span", { style: styles.statusPill }, `${tr(ui, "resource_water", "Water")}: ${signedRate(1, appliedWater)}`),
        React.createElement("span", { style: styles.statusPill }, `${tr(ui, "resource_sewage", "Sewage")}: ${signedRate(2, appliedSewage)}`),
        React.createElement("span", { style: styles.statusPill }, `${tr(ui, "resource_waste", "Waste")}: ${signedRate(3, appliedGarbage)}`)
      )
    ),
    React.createElement(
      "div",
      { style: styles.card },
      React.createElement("div", { style: styles.row }, React.createElement("strong", null, `${tr(ui, "active_contracts", "Active contracts")} (${contracts.length})`)),
      contracts.length === 0
        ? React.createElement("div", { style: styles.muted }, tr(ui, "none_active_contracts", "No active contracts."))
        : contracts.map((c) => {
            const eff = Number(c.effectiveUnitsPerTick || 0);
            const deliveryText = eff > 0
              ? `${tr(ui, "delivering", "Delivering")}: ${rate(c.resource, eff)}`
              : tr(ui, "waiting_settlement", "Waiting for settlement");
            return React.createElement(
              "div",
              { key: `c-${c.id}`, style: { ...styles.card, marginBottom: "8rem" } },
              React.createElement("div", { style: styles.row }, React.createElement("span", null, `${c.seller} -> ${c.buyer}`), React.createElement("span", { style: styles.muted }, `${formatMoney(c.pricePerTick)}/tick`)),
              React.createElement("div", { style: styles.row }, React.createElement("span", { style: styles.muted }, `${resourceName(c.resource, ui)} ${rate(c.resource, c.unitsPerTick)}`), React.createElement("span", { style: { ...styles.muted, color: eff > 0 ? "#8ef0b8" : "#ffe3a8" } }, deliveryText)),
              React.createElement(
                "div",
                { style: styles.btnRow },
                React.createElement("button", {
                  type: "button",
                  style: styles.actionBtn,
                  onClick: () => {
                    if (c.id == null) return;
                    safeTrigger("cancel", c.id);
                  }
                }, tr(ui, "cancel", "Cancel"))
              )
            );
          })
    ),
    React.createElement(
      "div",
      { style: styles.card },
      React.createElement("div", { style: styles.row }, React.createElement("strong", null, `${tr(ui, "pending_proposals", "Pending proposals")} (${proposals.length})`)),
      proposals.length === 0
        ? React.createElement("div", { style: styles.muted }, tr(ui, "none_pending_proposals", "No pending proposals."))
        : proposals.map((p) => {
            const isSeller = p.seller === localName;
            const isPublic = !p.buyer;
            const isRecipient = !isSeller && (isPublic || p.buyer === localName);
            return React.createElement(
              "div",
              { key: `p-${p.id}`, style: { ...styles.card, marginBottom: "8rem" } },
              React.createElement("div", { style: styles.row }, React.createElement("span", null, `${p.seller} -> ${p.buyer || tr(ui, "target_public", "PUBLIC (Any player)")}`), React.createElement("span", { style: styles.muted }, `${formatNumber(Math.max(0, 120 - Number(p.ageSeconds || 0)))}s`)),
              React.createElement("div", { style: styles.muted }, `${resourceName(p.resource, ui)} ${rate(p.resource, p.unitsPerTick)} | ${formatMoney(p.pricePerTick)}/tick`),
              React.createElement(
                "div",
                { style: styles.btnRow },
                isSeller
                  ? React.createElement("button", {
                      type: "button",
                      style: styles.actionBtn,
                      onClick: () => {
                        if (p.id == null) return;
                        safeTrigger("respond", packRespond(p.id, false));
                      }
                    }, tr(ui, "withdraw", "Withdraw"))
                  : isRecipient
                    ? React.createElement(
                        React.Fragment,
                        null,
                        React.createElement("button", {
                          type: "button",
                          style: styles.actionBtn,
                          onClick: () => {
                            if (p.id == null) return;
                            safeTrigger("respond", packRespond(p.id, true));
                          }
                        }, tr(ui, "accept", "Accept")),
                        React.createElement("button", {
                          type: "button",
                          style: styles.actionBtn,
                          onClick: () => {
                            if (p.id == null) return;
                            safeTrigger("respond", packRespond(p.id, false));
                          }
                        }, tr(ui, "reject", "Reject"))
                      )
                    : null
              )
            );
          })
    ),
    React.createElement(
      "div",
      { style: styles.card },
      React.createElement("div", { style: styles.row }, React.createElement("strong", null, tr(ui, "public_offer_title", "Create service offer"))),
      React.createElement("div", { style: styles.muted }, tr(ui, "public_offer_desc", "Send to all players (public) or a specific player.")),
      React.createElement("div", { style: styles.muted }, `${tr(ui, "target_buyer", "Target")}: ${targetBuyer || tr(ui, "target_public", "PUBLIC (Any player)")}`),
      React.createElement("div", { style: styles.muted }, `${tr(ui, "resource_label", "Resource")}: ${resourceName(resource, ui)} | ${tr(ui, "max_sellable", "Max sellable")}: ${rate(resource, maxOffer)}`),
      React.createElement("div", { style: styles.muted }, `${tr(ui, "quantity_label", "Quantity")}: ${rate(resource, units)} | ${tr(ui, "price_label", "Price")}: ${formatMoney(price)}/tick`),
      React.createElement(
        "div",
        { style: { ...styles.btnRow, flexDirection: "column", alignItems: "stretch" } },
        React.createElement(
          "div",
          { style: { display: "flex", gap: "8rem" } },
          React.createElement("button", { type: "button", style: styles.actionBtn, onClick: () => setResource((resource + 1) % 4) }, tr(ui, "change_resource", "Change resource")),
          React.createElement("button", { type: "button", style: styles.actionBtn, onClick: cycleTargetBuyer, disabled: remotePlayers.length === 0 }, tr(ui, "change_target", "Change target"))
        ),
        React.createElement("input", {
          type: "range",
          min: 0,
          max: Math.max(0, maxOffer),
          step: unitStep,
          value: Math.min(units, Math.max(0, maxOffer)),
          onChange: (e) => setUnits(Number(e.target.value || 0))
        }),
        React.createElement("input", {
          type: "range",
          min: 1,
          max: 20000,
          step: 50,
          value: Math.max(1, price),
          onChange: (e) => setPrice(Number(e.target.value || 1))
        }),
        React.createElement("button", {
          type: "button",
          style: styles.actionBtn,
          onClick: sendProposal,
          disabled: maxOffer <= 0 || units <= 0
        }, tr(ui, "send_offer", "Send offer"))
      )
    )
  );
}

function humanizeDebugLine(line, locale) {
  if (!line) return "";
  let out = String(line);
  if (locale === "fr-FR") {
    out = out.replace(/\bTX\b/g, "Sortant");
    out = out.replace(/\bRX\b/g, "Entrant");
    out = out.replace(/\bSTATE\b/g, "Etat");
    out = out.replace(/\bCONTRACTREQ\b/g, "DemandeContrat");
    out = out.replace(/\bCONTRACTDECISION\b/g, "DecisionContrat");
    out = out.replace(/\bCONTRACTCANCEL\b/g, "AnnulationContrat");
    out = out.replace(/\bCONTRACTS\b/g, "Contrats");
    out = out.replace(/\bPROPOSALS\b/g, "Propositions");
    out = out.replace(/\bSETTLES\b/g, "Reglements");
    out = out.replace(/\bPINGREQ\b/g, "PingReq");
    out = out.replace(/\bPINGRSP\b/g, "PingRsp");
    out = out.replace("LIST/CONTRACTS/PROPOSALS/SETTLES", "Snapshot complet");
  }
  return out;
}

function DebugTab({ data, ui }) {
  const logs = Array.isArray(data.logs) ? data.logs : [];
  const message = data.message || "";
  const contractsFlag = data && Object.prototype.hasOwnProperty.call(data, "contractsEnabledDebug")
    ? String(data.contractsEnabledDebug)
    : "n/a";
  return React.createElement(
    React.Fragment,
    null,
    React.createElement(
      "div",
      { style: styles.card },
      React.createElement("div", { style: styles.row }, React.createElement("strong", null, tr(ui, "session", "Session")), React.createElement("span", { style: styles.muted }, `v${data.version || "?"}`)),
      React.createElement("div", { style: styles.row }, React.createElement("span", null, `Mode: ${data.mode || "?"}`), React.createElement("span", { style: styles.muted }, data.destination || "?")),
      React.createElement("div", { style: { ...styles.muted, marginBottom: "8rem" } }, `${tr(ui, "local", "Local")}: ${data.localName || "Unknown"}`),
      React.createElement("div", { style: styles.row }, React.createElement("strong", null, tr(ui, "tab_debug", "Debug")), React.createElement("span", { style: styles.muted }, `${logs.length} ${tr(ui, "log_lines", "lines")}`)),
      React.createElement("div", { style: styles.muted }, `contractsEnabled=${contractsFlag} | hubs=${Number(data.exchangeHubCount || 0)} | peers=${Number(data.connectedPeers || 0)}`),
      message ? React.createElement("div", { style: { ...styles.muted, marginBottom: "8rem", color: "#ffe3a8" } }, message) : null,
      React.createElement(
        "div",
        { style: styles.btnRow },
        React.createElement("button", { type: "button", style: styles.actionBtn, onClick: () => safeTrigger("clearLogs") }, tr(ui, "clear_logs", "Clear logs")),
        React.createElement("button", { type: "button", style: styles.actionBtn, onClick: () => safeTrigger("uiPing", "manual ping from UI") }, tr(ui, "ping_bridge", "Ping bridge"))
      )
    ),
    React.createElement(
      "div",
      { style: styles.card },
      logs.length === 0
        ? React.createElement("div", { style: styles.muted }, tr(ui, "no_network_logs", "No network logs."))
        : logs.map((line, i) => React.createElement("div", { key: `l-${i}`, style: { ...styles.muted, marginBottom: "4rem", color: "#cfe3f8" } }, humanizeDebugLine(line, data.uiLocale)))
    )
  );
}

function ChatTab({ data, ui }) {
  const messages = Array.isArray(data.chat) ? data.chat : [];
  const [draft, setDraft] = React.useState("");
  const send = React.useCallback(() => {
    const trimmed = String(draft || "").trim();
    if (!trimmed) return;
    safeTrigger("sendChat", trimmed);
    setDraft("");
  }, [draft]);

  return React.createElement(
    React.Fragment,
    null,
    React.createElement(
      "div",
      { style: { ...styles.card, minHeight: "300rem", maxHeight: "340rem", overflowY: "auto" } },
      messages.length === 0
        ? React.createElement("div", { style: styles.muted }, tr(ui, "no_chat", "No messages yet."))
        : messages.map((m, i) =>
            React.createElement(
              "div",
              { key: `chat-${i}`, style: { marginBottom: "6rem", fontSize: "11rem", color: m.isSystem ? "#ffe3a8" : "#e6f1ff" } },
              React.createElement("span", { style: { ...styles.muted, marginRight: "6rem" } }, m.time || ""),
              React.createElement("strong", { style: { marginRight: "6rem", color: m.isSystem ? "#ffcb6b" : "#8fd0ff" } }, `${m.sender || "?"}:`),
              React.createElement("span", null, m.text || "")
            )
          )
    ),
    React.createElement(
      "div",
      { style: { ...styles.card, display: "flex", gap: "8rem", alignItems: "center" } },
      React.createElement("input", {
        type: "text",
        value: draft,
        placeholder: tr(ui, "chat_placeholder", "Type a message..."),
        onChange: (e) => setDraft(e.target.value || ""),
        onKeyDown: (e) => {
          if (e.key === "Enter") send();
        },
        style: {
          flex: "1 1 auto",
          border: "1rem solid rgba(126,170,209,0.45)",
          borderRadius: "7rem",
          background: "rgba(18,30,44,0.85)",
          color: "#e6f1ff",
          padding: "5rem 8rem",
          fontSize: "12rem"
        }
      }),
      React.createElement("button", { type: "button", style: styles.actionBtn, onClick: send }, tr(ui, "send", "Send"))
    )
  );
}

function ModsTab({ data, ui }) {
  const modSync = data.modSync || {};
  const missing = Array.isArray(modSync.missing) ? modSync.missing : [];
  const mismatches = Array.isArray(modSync.mismatches) ? modSync.mismatches : [];
  const hostMods = Array.isArray(modSync.hostMods) ? modSync.hostMods : [];

  return React.createElement(
    React.Fragment,
    null,
    React.createElement(
      "div",
      { style: styles.infoCard },
      React.createElement(
        "div",
        { style: styles.row },
        React.createElement("strong", null, tr(ui, "mods_title", "Mod Synchronization")),
        React.createElement("span", { style: { ...styles.statusPill, ...(modSync.synced !== false ? styles.statusPillOk : { borderColor: "rgba(235,165,55,0.8)", color: "#ffe8b6" }) } }, `Host: ${Number(modSync.hostCount || 0)} | Local: ${Number(modSync.localCount || 0)} | Match: ${Number(modSync.matchedCount || 0)}`)
      ),
      React.createElement("div", { style: { fontSize: "10rem", color: "#cfe9fb", marginBottom: "6rem" } }, tr(ui, "mods_restart_hint", "After subscribing missing mods, restart CS2 once downloads complete.")),
      modSync.syncStatus ? React.createElement("div", { style: { fontSize: "10rem", color: "#ffe3a8", marginBottom: "6rem" } }, modSync.syncStatus) : null,
      React.createElement(
        "div",
        { style: styles.btnRow },
        React.createElement("button", { type: "button", style: styles.actionBtn, onClick: () => safeTrigger("syncHostMods"), disabled: missing.length === 0 }, `${tr(ui, "mods_sync_btn", "Sync Missing Mods")} (${missing.length})`),
        React.createElement("button", { type: "button", style: styles.actionBtn, onClick: () => safeTrigger("refreshMods") }, tr(ui, "mods_refresh", "Refresh")),
        React.createElement("button", { type: "button", style: styles.actionBtn, onClick: () => safeTrigger("copyModList") }, tr(ui, "mods_copy", "Copy List"))
      )
    ),
    missing.length > 0
      ? React.createElement(
          "div",
          { style: styles.warningCard },
          React.createElement("div", { style: styles.row }, React.createElement("strong", null, `Missing (${missing.length})`)),
          missing.map((m, i) =>
            React.createElement(
              "div",
              { key: `miss-${i}`, style: { ...styles.row, alignItems: "center" } },
              React.createElement("span", null, `${m.name || m.id} ${m.version ? `v${m.version}` : ""}`),
              !m.isLocal && /^\d+$/.test(String(m.id || ""))
                ? React.createElement("button", { type: "button", style: { ...styles.actionBtn, padding: "2rem 7rem", fontSize: "10rem" }, onClick: () => safeTrigger("openModDetail", String(m.id)) }, tr(ui, "mods_open_pdx", "Open PDX"))
                : React.createElement("span", { style: styles.muted }, "LOCAL")
            )
          )
        )
      : null,
    mismatches.length > 0
      ? React.createElement(
          "div",
          { style: styles.warningCard },
          React.createElement("div", { style: styles.row }, React.createElement("strong", null, `Version Mismatches (${mismatches.length})`)),
          mismatches.map((line, i) => React.createElement("div", { key: `mm-${i}`, style: { fontSize: "10rem" } }, line))
        )
      : null,
    React.createElement(
      "div",
      { style: styles.card },
      React.createElement("div", { style: styles.row }, React.createElement("strong", null, `Host Active Mods (${hostMods.length})`)),
      hostMods.length === 0
        ? React.createElement("div", { style: styles.muted }, tr(ui, "mods_none", "No mod list received yet."))
        : hostMods.map((m, i) =>
            React.createElement(
              "div",
              { key: `hm-${i}`, style: { ...styles.row, marginBottom: "3rem", fontSize: "11rem" } },
              React.createElement("span", null, m.name || m.id),
              React.createElement("span", { style: styles.muted }, `${m.isLocal ? "LOCAL" : `#${m.id}`} ${m.version ? `v${m.version}` : ""}`)
            )
          )
    )
  );
}

function MultiplayerPanel() {
  const visible = useValue(visible$);
  const payloadText = useValue(payload$);
  const [tab, setTab] = React.useState("overview");
  const data = React.useMemo(() => (visible ? safeParsePayload(payloadText) : EMPTY_DATA), [visible, payloadText]);
  const ui = data.ui || {};

  React.useEffect(() => {
    safeTrigger("uiReady");
    safeTrigger("uiPing", "native ui mounted");
  }, []);

  let content = React.createElement(OverviewTab, { data, ui });
  if (tab === "contracts") content = React.createElement(ContractsTab, { data, ui });
  if (tab === "mods") content = React.createElement(ModsTab, { data, ui });
  if (tab === "chat") content = React.createElement(ChatTab, { data, ui });
  if (tab === "debug") content = React.createElement(DebugTab, { data, ui });

  return React.createElement(
    Portal,
    null,
    React.createElement(
      "div",
      {
        style: {
          ...styles.shell,
          opacity: visible ? 1 : 0,
          visibility: visible ? "visible" : "hidden",
          pointerEvents: visible ? "auto" : "none"
        }
      },
      React.createElement(
        "div",
        { style: styles.header },
        React.createElement("div", null, React.createElement("div", { style: styles.title }, tr(ui, "title", "MultiSkyLines II")), React.createElement("div", { style: styles.meta }, `Version ${data.version || "?"}`)),
        React.createElement(
          "div",
          { style: { display: "flex", gap: "6rem", alignItems: "center" } },
          React.createElement("button", { type: "button", style: styles.actionBtn, onClick: () => resetLauncherPos() }, tr(ui, "reset_button_pos", "Reset Button")),
          React.createElement("button", { type: "button", style: styles.actionBtn, onClick: () => safeTrigger("toggleVisible") }, tr(ui, "close", "Close"))
        )
      ),
      React.createElement(
        "div",
        { style: styles.tabs },
        React.createElement(TabButton, { label: tr(ui, "tab_overview", "Players"), active: tab === "overview", onClick: () => setTab("overview") }),
        React.createElement(TabButton, { label: tr(ui, "tab_contracts", "Contracts"), active: tab === "contracts", onClick: () => setTab("contracts") }),
        React.createElement(TabButton, { label: tr(ui, "tab_mods", "Mods"), active: tab === "mods", onClick: () => setTab("mods") }),
        React.createElement(TabButton, { label: tr(ui, "tab_chat", "Chat"), active: tab === "chat", onClick: () => setTab("chat") }),
        React.createElement(TabButton, { label: tr(ui, "tab_debug", "Debug"), active: tab === "debug", onClick: () => setTab("debug") })
      ),
      React.createElement("div", { style: styles.content }, content)
    )
  );
}

const LAUNCHER_POS_KEY = "MultiSkyLinesII_launcher_pos_v1";
const launcherPosResetListeners = new Set();

function loadLauncherPos() {
  try {
    const raw = window.localStorage.getItem(LAUNCHER_POS_KEY);
    if (!raw) return null;
    const parsed = JSON.parse(raw);
    if (parsed && Number.isFinite(parsed.x) && Number.isFinite(parsed.y)) {
      return { x: parsed.x, y: parsed.y };
    }
    return null;
  } catch (e) {
    return null;
  }
}

function saveLauncherPos(pos) {
  try {
    if (pos) {
      window.localStorage.setItem(LAUNCHER_POS_KEY, JSON.stringify(pos));
    } else {
      window.localStorage.removeItem(LAUNCHER_POS_KEY);
    }
  } catch (e) {}
}

function clampLauncherPos(x, y, width, height) {
  const maxX = Math.max(8, (window.innerWidth || 1920) - (width || 64) - 8);
  const maxY = Math.max(8, (window.innerHeight || 1080) - (height || 32) - 8);
  return {
    x: Math.round(Math.min(Math.max(8, x), maxX)),
    y: Math.round(Math.min(Math.max(8, y), maxY))
  };
}

function resetLauncherPos() {
  saveLauncherPos(null);
  launcherPosResetListeners.forEach((cb) => {
    try {
      cb();
    } catch (e) {}
  });
}

function LauncherButton() {
  const visible = useValue(visible$);
  const [pos, setPos] = React.useState(() => loadLauncherPos());
  const [dragging, setDragging] = React.useState(false);
  const boxRef = React.useRef(null);
  const dragRef = React.useRef(null);
  const suppressClickRef = React.useRef(false);
  const cleanupDragRef = React.useRef(null);

  React.useEffect(() => {
    safeTrigger("uiReady");
    safeTrigger("uiPing", "launcher mounted");
  }, []);

  React.useEffect(() => {
    const onReset = () => setPos(null);
    launcherPosResetListeners.add(onReset);
    const onResize = () => {
      setPos((prev) => {
        if (!prev) return null;
        const rect = boxRef.current ? boxRef.current.getBoundingClientRect() : null;
        return clampLauncherPos(prev.x, prev.y, rect ? rect.width : 64, rect ? rect.height : 32);
      });
    };
    window.addEventListener("resize", onResize);
    return () => {
      launcherPosResetListeners.delete(onReset);
      window.removeEventListener("resize", onResize);
      if (cleanupDragRef.current) {
        cleanupDragRef.current();
        cleanupDragRef.current = null;
      }
    };
  }, []);

  const handleMouseDown = (ev) => {
    if (ev.button !== 0) return;
    ev.preventDefault();
    const rect = boxRef.current ? boxRef.current.getBoundingClientRect() : null;
    const startLeft = rect ? rect.left : pos ? pos.x : 16;
    const startTop = rect ? rect.top : pos ? pos.y : 16;
    const width = rect ? rect.width : 64;
    const height = rect ? rect.height : 32;
    dragRef.current = {
      startX: ev.clientX,
      startY: ev.clientY,
      startLeft,
      startTop,
      width,
      height,
      moved: false,
      lastPos: null
    };

    const onMouseMove = (mv) => {
      const drag = dragRef.current;
      if (!drag) return;
      const dx = mv.clientX - drag.startX;
      const dy = mv.clientY - drag.startY;
      if (!drag.moved && dx * dx + dy * dy > 25) {
        drag.moved = true;
        setDragging(true);
      }
      if (drag.moved) {
        const next = clampLauncherPos(drag.startLeft + dx, drag.startTop + dy, drag.width, drag.height);
        drag.lastPos = next;
        setPos(next);
      }
    };

    const onMouseUp = () => {
      window.removeEventListener("mousemove", onMouseMove);
      window.removeEventListener("mouseup", onMouseUp);
      cleanupDragRef.current = null;
      const drag = dragRef.current;
      dragRef.current = null;
      if (drag && drag.moved) {
        suppressClickRef.current = true;
        if (drag.lastPos) {
          saveLauncherPos(drag.lastPos);
        }
        setDragging(false);
        setTimeout(() => {
          suppressClickRef.current = false;
        }, 0);
      }
    };

    if (cleanupDragRef.current) {
      cleanupDragRef.current();
    }
    window.addEventListener("mousemove", onMouseMove);
    window.addEventListener("mouseup", onMouseUp);
    cleanupDragRef.current = () => {
      window.removeEventListener("mousemove", onMouseMove);
      window.removeEventListener("mouseup", onMouseUp);
    };
  };

  const handleClick = () => {
    if (suppressClickRef.current) {
      suppressClickRef.current = false;
      return;
    }
    safeTrigger("toggleVisible");
  };

  const containerStyle = pos
    ? {
        position: "absolute",
        left: `${pos.x}px`,
        top: `${pos.y}px`,
        pointerEvents: "auto",
        zIndex: 50
      }
    : {
        position: "absolute",
        top: "14rem",
        right: "240rem",
        pointerEvents: "auto",
        zIndex: 50
      };

  return React.createElement(
    Portal,
    null,
    React.createElement(
      "div",
      {
        ref: boxRef,
        style: containerStyle
      },
      React.createElement(
        "button",
        {
          type: "button",
          title: "MS2 (Click / Drag)",
          onMouseDown: handleMouseDown,
          onClick: handleClick,
          style: {
            border: dragging ? "1rem solid rgba(255,255,255,0.95)" : "1rem solid rgba(133,178,217,0.78)",
            borderRadius: "10rem",
            background: visible ? "rgba(76,129,181,0.95)" : "rgba(45,74,105,0.9)",
            color: "#eef7ff",
            padding: "7rem 13rem",
            fontSize: "12rem",
            fontWeight: 700,
            letterSpacing: "0.2rem",
            cursor: dragging ? "grabbing" : "grab",
            userSelect: "none",
            boxShadow: "0 6rem 16rem rgba(0,0,0,0.35)"
          }
        },
        "MS2"
      )
    )
  );
}

const register = (moduleRegistry) => {
  moduleRegistry.append("GameTopRight", LauncherButton);
  moduleRegistry.append("Game", MultiplayerPanel);
};

export const hasCSS = false;
export default register;
