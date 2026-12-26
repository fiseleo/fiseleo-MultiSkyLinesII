# MS2 - MultiSkyLines II Continued

Continued CS2 1.7 fork of **MS2 - MultiSkyLines II** (original author: **E3GE**, https://github.com/apavarino/MultiSkyLinesII).

Bring your cities together with real-time multiplayer resource trading, **multi-modal cross-city transit**, **UPnP auto port forwarding**, **mod synchronization**, chat, and **real-time 3D co-op city visiting** for **Cities: Skylines II 1.7**.

### Main features (v1.71)
- **Draggable MS2 HUD Launcher Button**: drag the **MS2** button anywhere on screen with automatic persistent position saving (`localStorage`), viewport clamping, a clean default position (`top: 14rem, right: 240rem`) clear of top-right panels like Traffic Manager, and a one-click **Reset Button** control in the header
- **Multi-Modal Cross-City Transit and Trade Economy**: bridges **Road** (cars and trucks), **Train**, **Ship**, and **Air** outside connections between cities (`ROADFLOW` modes 0 to 3), earning balanced cross-city trade revenue credited directly to your treasury
- **Real-Time 3D Visit Collaboration**:
  - **Zoning Sync** (`WORLDZONE`) with compact palette and RLE encoding
  - **3D Map Ping** (`MAPPIN`) beacon visible to both host and visitors with one-click jump
  - **Optional Co-op Build** (`COOPSTATE`) with echo suppression so host and visitors can build together safely
  - **Auto-Backup and Return**, **Follow Host**, **Jump to Host**, and **Live Stream** continuous viewport mode
- **Auto UPnP Port Forwarding**: automatically requests TCP port mapping on UPnP routers when hosting and displays a **Copy WAN** button with your public IP
- **Mod Synchronization Tab**: exchanges active Paradox Mods playset and local code mods (`MODLIST`), highlights missing mods and version mismatches, and offers one-click **Sync Missing Mods** (`SubscribeAll` and enable)
- **All 4 Utility Contracts**: Electricity (with `MS2 Exchange Hub`), Fresh Water, Sewage, and Garbage Processing
- **Multi-client Host / Client mode** with optional Room Password, Copy LAN IP, Chat tab, and full `en-US` / `fr-FR` / `zh-HANT` localization

### Quick start
1. Open **Options - MS2 - Multiplayer**, enable networking, choose Host or Client, set your player name, and optionally configure Room Password, UPnP, Co-op Build, Road Bridge, and language.
2. In-game, press `F8` or click **MS2** in the top-right corner.
3. Open the **Mods** tab to compare your active mods with the host and sync any missing Paradox Mods.
