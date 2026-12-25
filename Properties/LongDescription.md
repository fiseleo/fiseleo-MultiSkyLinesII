# MS2 - MultiSkyLines II Continued

> Continued CS2 1.7 fork of **MS2 - MultiSkyLines II** (original author: **E3GE**, https://github.com/apavarino/MultiSkyLinesII).

Bring your cities together with a real-time multiplayer resource trading, chat, and city-visiting experience for **Cities: Skylines II 1.7**.

### Main features (v1.50)
- **Multi-client Host / Client mode** (TCP, default port `25565`) with optional **Room Password** and one-click **Copy LAN IP**
- **Live Multiplayer HUD** (`F8` or top-right `MS2` button) showing connection status, simulation date/speed, population, treasury, utilities, waste stats, and border connection indicators
- **All 4 Utility Contracts** applied every simulation tick via `MultiplayerUtilityTransferSystem` (Electricity, Fresh Water, Sewage, and **Garbage / Waste Processing**)
- **`MS2 Exchange Hub`** prefab configured as a zero-upkeep power injection hub for imported electricity
- **Public and Targeted Offers** with seller withdrawal, live delivery status, and host-to-client feedback notices
- **In-Game Chat Tab** for player messages and synchronized trade notifications
- **City Snapshots and 3D City Visits**: preview another player's live camera view right inside the HUD, or download a copy of their city save to visit in 3D (toggleable via **Allow City Snapshots and Visits**)
- **Full Localization** in English (`en-US`), French (`fr-FR`), and Traditional Chinese (`zh-HANT`)

### Quick start
1. Open **Options -> MS2 - Multiplayer**, enable networking, choose Host or Client, set your player name, and optionally configure a Room Password and language.
2. Keep port `25565` open and reachable for remote clients (Hosts can click **Copy IP** in the HUD).
3. Load a city session and press `F8` or click **MS2** in the top-right corner.
4. For Electricity imports, optionally place an **MS2 Exchange Hub** (otherwise existing power plants or outside trade edges are used as fallback).
5. **Tip:** Always save your own city before clicking **Load Visited City**.
