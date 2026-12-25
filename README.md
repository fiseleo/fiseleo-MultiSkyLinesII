<p align="center">
  <img src="Properties/Thumbnail.png" alt="MultiSkyLines II logo" />
</p>

# MS2 - MultiSkyLines II Continued (v1.50 · CS2 1.7)

A real-time multiplayer resource trading, chat, and city-visiting mod for **Cities: Skylines II 1.7.0f1** (Unity 2022.3.62f2, Entities 1.3.10).

- **Paradox Mods**: [MultiSkyLines II Continued (ID: 174115)](https://mods.paradoxplaza.com/mods/174115/Windows)

> Maintained fork of [apavarino/MultiSkyLinesII](https://github.com/apavarino/MultiSkyLinesII) (original author: **E3GE**).

---

## What's New in v1.50

- **Paradox Mods Localization Fix**: Loads `en-US`, `fr-FR`, and `zh-HANT` directly from the active Paradox Mods install directory (`.cache/Mods/pdx_mods/174115_*/Localization/`), fixing missing Traditional Chinese / French translations.
- **Performance Fix**: Removed periodic assembly-scanning garbage reflection fallback that caused 150–230ms frame hitches.
- **Garbage / Waste Processing Contracts**: All 4 city utilities are now tradable (`Electricity`, `Fresh Water`, `Sewage`, and `Garbage`).
- **Room Password Protection (`AUTH`)**: Optional password setting required for clients to join a hosted room.
- **Host LAN IP & One-Click Copy**: Displays the host's active IPv4 address + port in the HUD with a **Copy IP** button.
- **In-Game Chat Tab**: Real-time player chat and trade/system event feed inside the HUD.
- **Live City Snapshots & 3D City Visits**:
  - **View City**: Requests a live JPEG camera snapshot from another connected player right inside the HUD.
  - **Visit 3D City**: Downloads a chunked `.cok` save snapshot of a friend's city and lets you load it with one click (save your own city first!). Controlled by the **Allow City Snapshots & Visits** option.
- **Store Screenshots**: Added real in-game HUD and settings screenshots to Paradox Mods.

### Earlier Highlights (v1.48)
- Fixed CS2 1.7 UI module banner (`Cities: Skylines II UI Module`) and `hasCSS` export so `MultiSkyLinesII.mjs` mounts cleanly.
- Added `MultiplayerUtilityTransferSystem` running before `ElectricityFlowSystem` with baseline reconciliation across buildings and connected flow edges.
- Configured `MS2 Exchange Hub` as a zero-upkeep `PowerPlant` (removing `Battery`) for imported electricity.
- Multi-client `HostClientSession` management (>2 players), reconnect settlement replay protection, seller proposal withdrawal, signed surplus validation, and host-to-client `NOTICE` feedback.

---

## Quick Start

1. Subscribe to **[MultiSkyLines II Continued (ID: 174115)](https://mods.paradoxplaza.com/mods/174115/Windows)** on Paradox Mods.
   > **Note:** Do **not** subscribe to the outdated `#135482` release or run a duplicate local copy in `Mods\MultiSkyLinesII` at the same time.
2. Launch Cities: Skylines II, open **Options → MS2 - Multiplayer**, enable networking, choose **Host** or **Client**, set your player name, and optionally configure a **Room Password**, **Allow City Snapshots & Visits**, and language (**English / Français / 繁體中文**).
3. Keep TCP port `25565` open for remote clients (Hosts can click **Copy IP** directly in the HUD).
4. Load a city and press **`F8`** or click the top-right **`MS2`** button.
5. **Tip:** Always save your own city before clicking **Load Visited City**.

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
- CS2 1.7 continuation and v1.48–v1.50 features: [fiseleo/fiseleo-MultiSkyLinesII](https://github.com/fiseleo/fiseleo-MultiSkyLinesII).
