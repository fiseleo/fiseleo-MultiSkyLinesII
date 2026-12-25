# MS2 - MultiSkyLines II Continued

> Continued CS2 1.7 fork of **MS2 - MultiSkyLines II** (original author: **E3GE**, https://github.com/apavarino/MultiSkyLinesII).

Bring your cities together with a real-time multiplayer resource trading experience for Cities: Skylines II 1.7.

### Main features
- Multi-client Host / Client multiplayer mode (TCP, default port `25565`)
- Live multiplayer HUD (`F8` or top-right `MS2` button) with connection status, simulation date/speed, population, treasury, utilities, waste stats, and border connection indicators
- Real-time ECS resource contracts for Electricity, Fresh Water, and Sewage applied before each flow simulation tick (`MultiplayerUtilityTransferSystem`)
- `MS2 Exchange Hub` building prefab configured as a zero-upkeep power injection hub for imported electricity
- Public and targeted player-to-player contract offers with seller withdrawal, live delivery status, and host-to-client feedback notices
- Per-tick money settlements with reconnect replay protection and signed surplus validation
- Full localization in English (`en-US`), French (`fr-FR`), and Traditional Chinese (`zh-HANT`)

### Quick start
1. Open Options -> **MS2 - Multiplayer**, enable networking, and configure Host or Client mode.
2. Keep port `25565` open and reachable for remote clients.
3. Load a city session and press `F8` or click **MS2** in the top-right corner.
4. For Electricity imports, optionally place an **MS2 Exchange Hub** (otherwise existing power plants or outside trade edges are used as fallback).
