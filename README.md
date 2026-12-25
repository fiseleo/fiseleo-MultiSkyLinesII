<p align="center">
  <img src="Properties/Thumbnail.png" alt="MultiSkyLines II logo" />
</p>

# MS2 - MultiSkyLines II Continued (v1.48 · CS2 1.7 Fork)

A real-time multiplayer resource trading mod for **Cities: Skylines II 1.7.0f1** (Unity 2022.3.62f2, Entities 1.3.10).

- **Paradox Mods**: [MultiSkyLines II Continued (ID: 174115)](https://mods.paradoxplaza.com/mods/174115/Windows)

> Maintained fork of [apavarino/MultiSkyLinesII](https://github.com/apavarino/MultiSkyLinesII) (original author: **E3GE**), updated for CS2 1.7 compatibility and with completed resource transfer contracts, multi-client networking, upgraded HUD, and Traditional Chinese localization.

---

## What's New in v1.48 (CS2 1.7 Fork)

- **CS2 1.7.0f1 Compatibility & UI Mounting Fix**
  - Fixed `UI/webpack.config.js` to emit the required `Cities: Skylines II UI Module` banner (`TerserPlugin` with `extractComments: false`) and exported `hasCSS` from `UI/src/index.js` so CS2 1.7 properly mounts `MultiSkyLinesII.mjs`.
  - Fixed MSBuild target ordering (`RunModPostProcessor` → `DeployWIP` → `BuildUiModule`) and passed `CSII_USERDATAPATH` into the UI build automatically.
  - Updated `PublishConfiguration.xml` to `GameVersion="1.7.*"` / `ModVersion="1.48"` and `UI/mod.json` to `1.48.0`.
  - Fixed ECS query handle leaks (`using` / cached `EntityQuery`), `HasActiveCity()` main-menu false positives, `TimeSystem.GetCurrentDateTime()`, and `SimulationSystem.selectedSpeed` detection.
  - Wrapped legacy `Input.GetKeyDown(KeyCode.F8)` safely so input errors never interrupt UI updates.
- **Real Per-Tick ECS Resource Transfers**
  - Added `MultiplayerUtilityTransferSystem` registered before `ElectricityFlowSystem` in `GameSimulation`.
  - Reconciles building capacities and connected flow edges (`ElectricityFlowEdge.m_Capacity`, `WaterPipeEdge.m_FreshCapacity`, `WaterPipeEdge.m_SewageCapacity`) against tracked baselines every simulation tick so vanilla AI systems do not overwrite contract transfers, and cleanly restores baselines when contracts end or the session stops.
  - Configured the `MS2 Exchange Hub` prefab as a zero-upkeep `PowerPlant` (removing `Battery`) to inject imported electricity directly into the power grid, with automatic fallback to existing power plants, water pumps, sewage outlets, or outside trade edges.
- **Multi-Client Networking & Contract Rules Fixes**
  - Replaced single-client overwrite (`ReplaceClient`) with per-client `HostClientSession` management, supporting **>2 simultaneous players**.
  - Added per-session `MinSettlementId` tracking to prevent historical settlement replay on reconnect, and guarded disconnect cleanup when multiple sessions share a name.
  - Triggered contract settlements on the host main thread even when the HUD is closed.
  - Fixed public proposal `BuyerPlayer` parsing (preserving empty buyer strings instead of coercing to `"Unknown Player"`).
  - Added seller proposal withdrawal, signed surplus validation (`GetSellerSignedSurplus`) so deficit cities cannot falsely fulfill contracts, and host-to-client `NOTICE` feedback messages.
- **Upgraded HUD & Full Localization**
  - Connection status banner (Hosting / Connected / Connecting / Disabled + peer count), simulation date & speed/pause pill, and border connection indicators (`Electricity`, `Water`, `Sewage`).
  - Replaced the obsolete "not functional yet" warning with a **Live ECS Transfers** status card showing applied deltas and placed Exchange Hub count.
  - Target buyer selector (**Public** or specific connected player), active contract delivery status (`effectiveUnitsPerTick`), and non-double-counted max sellable calculation.
  - Removed hardcoded French strings and added complete **Traditional Chinese (`zh-HANT`)** alongside English (`en-US`) and French (`fr-FR`).

---

## Quick Start

1. Subscribe to **[MultiSkyLines II Continued (ID: 174115)](https://mods.paradoxplaza.com/mods/174115/Windows)** on Paradox Mods — or build & deploy locally (see [Build](#build) below) into:
   ```text
   %USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Mods\MultiSkyLinesII
   ```
   > **Note:** Do **not** subscribe to the outdated Paradox Mods `#135482` release (or run a duplicate local copy) at the same time to avoid conflicts.
2. Launch Cities: Skylines II (ensure local mods are enabled if using Skyve).
3. Open **Options → MS2 - Multiplayer**, enable networking, choose **Host** or **Client**, set IP/Port (`25565`) and player name, and optionally switch language to **English / Français / 繁體中文**.
4. Keep TCP port `25565` open and reachable for remote clients (use the host's LAN/public IP, not `127.0.0.1`).
5. Load a city and press **`F8`** or click the top-right **`MS2`** button to toggle the multiplayer HUD.
6. For **Electricity imports**, optionally place an **MS2 Exchange Hub** (otherwise existing power plants or outside connections are used as fallback).

---

## Build

### Prerequisites
- .NET SDK installed (`dotnet` command available) and .NET 6.0 runtime (for `ModPostProcessor`)
- Cities: Skylines II modding toolchain configured (`CSII_*` User environment variables)
- Node.js >= 18 and npm (for building the UI module)

### Compile & Deploy the Mod (Release)
```powershell
dotnet build MultiSkyLinesII.csproj -c Release -nologo
```
This runs C# compilation, `ModPostProcessor` (with Burst compilation), `DeployWIP` to `CSII_LOCALMODSPATH`, and `BuildUiModule` (webpack + `mod.json`).

### Build the Full Solution
```powershell
dotnet build MultiSkyLinesII.sln -nologo
```

### Build the Mock Client (for local testing)
```powershell
dotnet build Tools\MockClient\MockClient.csproj -c Release -nologo
```
Run against a local host:
```powershell
dotnet Tools\MockClient\bin\Release\net8.0\MockClient.dll 127.0.0.1 25565 TestCity
```

---

## Tests

### Run C# Unit Tests
```powershell
dotnet test tests\MultiSkyLineII.Tests\MultiSkyLineII.Tests.csproj -nologo
```

### Run UI Regression Tests
```powershell
npm test --prefix UI
```

---

## Credits
- Original mod and repository: [apavarino/MultiSkyLinesII](https://github.com/apavarino/MultiSkyLinesII) by **E3GE**.
- CS2 1.7 updates & completed features: [fiseleo/fiseleo-MultiSkyLinesII](https://github.com/fiseleo/fiseleo-MultiSkyLinesII).
