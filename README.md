Full transparency this was made with the use of several different AI

NOMADD Autopilot is a BepInEx plugin for Nuclear Option that hooks into the game at launch using Harmony to add an in-flight autopilot and tactical UI without replacing the game's core flight system. It stays inside the player's control loop, reads aircraft telemetry and map coordinates, draws client-side route and orbit overlays on the map, and adds altitude/speed brackets and status cycling to the HUD. It also registers autopilot actions into Rewired and exposes them at the bottom of the Game bindings menu so you can assign your own controls.

Companion mod: [NOMADD WSO](https://github.com/Bluebird529/NOMADD-WSO/releases/tag/WSO)

How to use:
Start a solo flight and maximize the map. Open the AP bezel on the left MFD. Type a baro altitude, terrain floor, speed, or heading if you want a specific value, then press Enter to stage it. Turn on ALT HLD or TERRAIN for vertical hold, SPD HLD for speed, and LVL, HDG, WPT, or ORB for lateral control. For waypoint or orbit, use MAP PT or ORB HERE to pick a point on the map. Stick inputs will disconnect the autopilot. Press AP DISCONNECT on the MFD, or bind Autopilot Altitude Hold and Autopilot Disconnect under Settings → Controls → Edit Bindings → Game, at the bottom of the list. F8 toggles the AP MFD while the map is maximized.

BepInEx Installation:
Download BepInEx 5 for Windows x64 from https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.5. Use BepInEx_win_x64_5.4.23.5.zip.

Extract the zip into your Nuclear Option installation folder, the same folder that contains NuclearOption.exe. After extracting, winhttp.dll, doorstop_config.ini, and the BepInEx folder should sit next to NuclearOption.exe.

Launch Nuclear Option once, then quit. Confirm that BepInEx\plugins exists in the game folder.

Manual Installation:
Make sure BepInEx 5 is already set up in your Nuclear Option installation folder.

Download NOMADD.Autopilot.dll (do not copy game or Unity system DLLs into the plugins folder).

Create a subfolder at BepInEx\plugins\NOMADD.Autopilot\ and place NOMADD.Autopilot.dll inside it.

Launch Nuclear Option and confirm in the BepInEx console or BepInEx\LogOutput.log that the plugin loads with no Harmony errors.

Open Settings → Controls → Edit Bindings under Game, scroll to the bottom to bind the autopilot actions if desired, and test the AP MFD screen in a solo flight.

Roadmap:
Already released: NOMADD Autopilot and NOMADD WSO.

Planned standalone mods: NOMADD WSO Commands, NOMADD.Callsigns, NOMADD.CommanderBridge, and NOMADD.VoiceCmd.
