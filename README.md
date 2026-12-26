<p align="center">
  <img src="Properties/Thumbnail.png" alt="MultiSkyLines II logo" />
</p>

# MS2 - MultiSkyLines II Continued (v1.60 · CS2 1.7)

A real-time multiplayer resource trading, **cross-city road traffic**, chat, and **real-time 3D city visiting** mod for **Cities: Skylines II 1.7.0f1** (Unity 2022.3.62f2, Entities 1.3.10).

- **Paradox Mods**: [MultiSkyLines II Continued (ID: 174115)](https://mods.paradoxplaza.com/mods/174115/Windows)

> Maintained fork of [apavarino/MultiSkyLinesII](https://github.com/apavarino/MultiSkyLinesII) (original author: **E3GE**).

---

## What's New in v1.60

- **Cross-City Road Bridge (`CrossCityRoadBridgeSystem` & `CrossCityRoadOverlaySystem`)**:
  - Automatically detects highway outside connections in both cities and displays a **`Road (N)`** border indicator pill.
  - Bridges real outgoing passenger cars and cargo trucks across borders (`ROADFLOW`) so vehicles drive out of one city and arrive at the partner city's highway outside connection.
  - Labels connected highways (`MS2 Hwy <-> Partner`) and newly arrived cross-city vehicles (`MS2 <- City`).
  - Adds a **Cross-City Road Link** HUD card with live **Sent / Arrived** counts, **Road Bridge ON/OFF**, **Send Test Convoy**, and emerald 3D portal rings when the HUD is open.
  - Configurable via **Options → MS2 - Multiplayer → Cross-City Road Bridge**.
- **Real-Time 3D City Visit & Live Stream (`RealTimeCityVisitSystem` & `RealTimeVisitOverlaySystem`)**:
  - **Live Stream Mode** inside `View City` continuously streams a friend's live city viewport without leaving your own city (with reusable capture textures to avoid per-frame allocations).
  - **Enter Live 3D Visit** auto-backs up your city (`MS2_ReturnBackup`), loads your friend's city, freezes your own city's stats for contracts while visiting, and streams **new buildings/objects**, **new roads**, **bulldozed entities**, **simulation speed**, and a glowing **3D Host Camera Beacon** in real time.
  - Adds **Follow Host Camera**, **Jump to Host**, and one-click **Return to My City** controls.
- **Protocol & Test Coverage**: Added backward-compatible `STATE`/`LIST` road border fields plus `ROADFLOW`, `VISITJOIN`/`VISITLEAVE`, `CAMSYNC`, `WORLDOBJ`, `WORLDNET`, and `WORLDDEL` codec tests and UI regression checks.

### Earlier Highlights (v1.50)
- **Paradox Mods Localization Fix**: Loads `en-US`, `fr-FR`, and `zh-HANT` directly from the active Paradox Mods install directory (`.cache/Mods/pdx_mods/174115_*/Localization/`).
- **Performance Fix**: Removed periodic assembly-scanning garbage reflection fallback that caused 150–230ms frame hitches.
- **Garbage / Waste Processing Contracts**: All 4 city utilities are now tradable (`Electricity`, `Fresh Water`, `Sewage`, and `Garbage`).
- **Room Password Protection (`AUTH`)**, **Host LAN IP & One-Click Copy**, **In-Game Chat Tab**, **City Snapshots & 3D Visits**, and store screenshots.

### Earlier Highlights (v1.48)
- Fixed CS2 1.7 UI module banner (`Cities: Skylines II UI Module`) and `hasCSS` export so `MultiSkyLinesII.mjs` mounts cleanly.
- Added `MultiplayerUtilityTransferSystem` running before `ElectricityFlowSystem` with baseline reconciliation across buildings and connected flow edges.
- Configured `MS2 Exchange Hub` as a zero-upkeep `PowerPlant` (removing `Battery`) for imported electricity.
- Multi-client `HostClientSession` management (>2 players), reconnect settlement replay protection, seller proposal withdrawal, signed surplus validation, and host-to-client `NOTICE` feedback.

---

## Quick Start

1. Subscribe to **[MultiSkyLines II Continued (ID: 174115)](https://mods.paradoxplaza.com/mods/174115/Windows)** on Paradox Mods.
   > **Note:** Do **not** subscribe to the outdated `#135482` release or run a duplicate local copy in `Mods\MultiSkyLinesII` at the same time.
2. Launch Cities: Skylines II, open **Options → MS2 - Multiplayer**, enable networking, choose **Host** or **Client**, set your player name, and optionally configure a **Room Password**, **Cross-City Road Bridge**, **Allow City Snapshots & Visits**, and language (**English / Français / 繁體中文**).
3. Keep TCP port `25565` open for remote clients (Hosts can click **Copy IP** directly in the HUD).
4. Load a city and press **`F8`** or click the top-right **`MS2`** button.
5. For **Cross-City Road Bridge**, ensure both cities have at least one highway outside connection.
6. For **Real-Time 3D Visit**, click **Visit 3D City** on a connected player; once downloaded, click **Enter Live 3D Visit**. Your city is auto-backed up so you can click **Return to My City** anytime.

---

## Build

### Prerequisites
- .NET SDK installed and .NET 6.0 runtime (for `ModPostProcessor`)
- Cities: Skylines II modding toolchain configured (`CSII_*` User environment variables)
- Node.js >= 18 and npm (for building the UI module)

### Compile & Deploy (Release)
```powershell
dotnet build MultiSkyLinesII.csproj -c Release -nologo
```

### Publish a New Version to Paradox Mods
```powershell
dotnet publish MultiSkyLinesII.csproj -c Release -p:PublishProfile=PublishNewVersion -nologo
```

### Mock Client (for local testing)
```powershell
dotnet build Tools\MockClient\MockClient.csproj -c Release -nologo
dotnet Tools\MockClient\bin\Release\net8.0\MockClient.dll 127.0.0.1 25565 TestCity [roomPassword]
```

---

## Tests

```powershell
dotnet test tests\MultiSkyLineII.Tests\MultiSkyLineII.Tests.csproj -nologo
npm test --prefix UI
```

---

## Credits
- Original mod and repository: [apavarino/MultiSkyLinesII](https://github.com/apavarino/MultiSkyLinesII) by **E3GE**.
- CS2 1.7 continuation and v1.48–v1.60 features: [fiseleo/fiseleo-MultiSkyLinesII](https://github.com/fiseleo/fiseleo-MultiSkyLinesII).
