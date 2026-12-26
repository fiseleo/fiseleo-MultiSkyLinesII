# MS2 - MultiSkyLines II Continued

> Continued CS2 1.7 fork of **MS2 - MultiSkyLines II** (original author: **E3GE**, https://github.com/apavarino/MultiSkyLinesII).

Bring your cities together with real-time multiplayer resource trading, **cross-city road traffic**, chat, and **real-time 3D city visiting** for **Cities: Skylines II 1.7**.

### Main features (v1.60)
- **Cross-City Road Bridge**: detects highway outside connections on both cities and bridges real passenger cars and cargo trucks across borders (`ROADFLOW`), with live Sent / Arrived counters, **Send Test Convoy**, custom highway labels (`MS2 Hwy`), incoming vehicle tags (`MS2 from City`), and 3D emerald border rings when the HUD is open
- **Real-Time 3D City Visit and Live Stream**:
  - **Live Stream Mode** inside `View City` continuously streams a friend's live city view without leaving your own city
  - **Enter Live 3D Visit** auto-backs up your city (`MS2_ReturnBackup`), loads your friend's city, and syncs live **new buildings**, **new roads**, **bulldozed entities**, **simulation speed**, and **host camera beacon** in real time, with **Follow Host**, **Jump to Host**, and one-click **Return to My City**
- **Multi-client Host / Client mode** (TCP, default port `25565`) with optional **Room Password** and one-click **Copy LAN IP**
- **Live Multiplayer HUD** (`F8` or top-right `MS2` button) showing connection status, simulation date/speed, population, treasury, utilities, waste stats, and Electricity / Water / Sewage / Road border indicators
- **All 4 Utility Contracts** applied every simulation tick via `MultiplayerUtilityTransferSystem` (Electricity, Fresh Water, Sewage, and **Garbage / Waste Processing**)
- **`MS2 Exchange Hub`** prefab configured as a zero-upkeep power injection hub for imported electricity
- **Public and Targeted Offers** with seller withdrawal, live delivery status, and host-to-client feedback notices
- **In-Game Chat Tab** for player messages and synchronized trade notifications
- **Full Localization** in English (`en-US`), French (`fr-FR`), and Traditional Chinese (`zh-HANT`)

### Quick start
1. Open **Options -> MS2 - Multiplayer**, enable networking, choose Host or Client, set your player name, and optionally configure a Room Password, Road Bridge, and language.
2. Keep port `25565` open and reachable for remote clients (Hosts can click **Copy IP** in the HUD).
3. Load a city session and press `F8` or click **MS2** in the top-right corner.
4. For **Cross-City Road Bridge**, ensure both cities have at least one highway outside connection.
5. For **Real-Time 3D Visit**, click **Visit 3D City** on a connected player; once downloaded, click **Enter Live 3D Visit** (your own city is auto-backed up so you can click **Return to My City** anytime).
