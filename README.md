<p align="center">
  <img src="Properties/Thumbnail.png" alt="MultiSkyLines II logo" />
</p>

# MS2 - MultiSkyLines II Continued (v1.70 · CS2 1.7)

A real-time multiplayer resource trading, **multi-modal cross-city transit**, **UPnP auto port-forwarding**, **mod synchronization**, chat, and **real-time 3D co-op city visiting** mod for **Cities: Skylines II 1.7.0f1** (Unity 2022.3.62f2, Entities 1.3.10).

- **Paradox Mods**: [MultiSkyLines II Continued (ID: 174115)](https://mods.paradoxplaza.com/mods/174115/Windows)

> Maintained fork of [apavarino/MultiSkyLinesII](https://github.com/apavarino/MultiSkyLinesII) (original author: **E3GE**).

---

## What's New in v1.70

- **Mod Synchronization (`Mods` Tab)**:
  - Exchanges active Paradox Mods playset (`PdxSdkPlatform.GetModsInActivePlaysetAsync`) and loaded local code mods (`MODLIST`).
  - Compares host vs. local mods with `ModSyncComparer`, displaying `Mods OK` or missing count right in the HUD header.
  - One-click **Sync Missing Mods** calls `SubscribeAll` + `EnableModInActivePlayset`, plus per-mod **Open PDX** and **Copy List** buttons.
- **Multi-Modal Cross-City Transit & Trade Revenue**:
  - Extends cross-city bridging from **Road** (cars & trucks) to **Train**, **Ship**, and **Air** outside connections (`ROADFLOW` modes `0–3`).
  - Credits balanced cross-city trade revenue (`$15/car`, `$45/truck`, `$180/train`, `$260/ship`, `$320/plane`, capped at `$5,000/min`) directly to your city treasury.
- **Real-Time 3D Visit Collaboration**:
  - **Zoning Sync (`WORLDZONE`)** with compact palette + RLE encoding.
  - **3D Map Ping (`MAPPIN`)** pulsing magenta-gold beacon with one-click **Go to Ping**.
  - **Optional Co-op Build (`COOPSTATE`)** allowing visitors to build roads, buildings, and zones in the host's city with 2.5s echo suppression to prevent feedback loops.
- **Auto UPnP Port Forwarding (`UpnpPortMapper`)**:
  - Automatically discovers UPnP routers via SSDP, maps TCP `25565`, retrieves the public WAN IP, shows a **Copy WAN** button in the HUD, and unmaps cleanly on stop.
- **Upgraded `MockClient`**:
  - Supports multi-modal border states, automatic `MODLIST`, and interactive commands: `convoy [cars] [trucks] [mode:0..3]`, `visitjoin`, `visitleave`, `pingmap`, and `mods`.

### Earlier Highlights (v1.48 – v1.60)
- **v1.60**: Cross-City Road Bridge (`CrossCityRoadBridgeSystem`, 3D portal rings, custom labels) & Real-Time 3D City Visit (auto-backup, camera beacon, Follow Host, Live Stream).
- **v1.50**: Paradox Mods localization fix (`en-US`, `fr-FR`, `zh-HANT`), Garbage/Waste contracts, Room Password (`AUTH`), Copy LAN IP, Chat tab, and store screenshots.
- **v1.48**: CS2 1.7 UI module banner & `hasCSS` fix, baseline-reconciled `MultiplayerUtilityTransferSystem`, zero-upkeep `MS2 Exchange Hub`, and multi-client `HostClientSession`.

---

## Quick Start

1. Subscribe to **[MultiSkyLines II Continued (ID: 174115)](https://mods.paradoxplaza.com/mods/174115/Windows)** on Paradox Mods.
   > **Note:** Do **not** subscribe to the outdated `#135482` release or run a duplicate local copy in `Mods\MultiSkyLinesII` at the same time.
2. Launch Cities: Skylines II, open **Options → MS2 - Multiplayer**, enable networking, choose **Host** or **Client**, set your player name, and optionally configure **Room Password**, **Auto UPnP**, **Allow Co-op Build**, **Cross-City Road Bridge**, **Flag Mod Mismatches**, and language (**English / Français / 繁體中文**).
3. Load a city and press **`F8`** or click the top-right **`MS2`** button.
4. Open the **Mods** tab to verify or sync your active playset with the host.

---

## Build & Tests

```powershell
dotnet test tests\MultiSkyLineII.Tests\MultiSkyLineII.Tests.csproj -nologo
npm test --prefix UI
dotnet build Tools\MockClient\MockClient.csproj -c Release -nologo
dotnet build MultiSkyLinesII.csproj -c Release -nologo
dotnet publish MultiSkyLinesII.csproj -c Release -p:PublishProfile=PublishNewVersion -nologo
```

---

## Credits
- Original mod and repository: [apavarino/MultiSkyLinesII](https://github.com/apavarino/MultiSkyLinesII) by **E3GE**.
- CS2 1.7 continuation and v1.48–v1.70 features: [fiseleo/fiseleo-MultiSkyLinesII](https://github.com/fiseleo/fiseleo-MultiSkyLinesII).
