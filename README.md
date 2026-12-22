Full transparency this was made with the use of Google Gemini

NOMADD Autopilot is a BepInEx plugin for Nuclear Option that hooks into the game at launch using Harmony to add an in-flight autopilot and tactical UI without replacing the game's core flight system. It stays inside the player's control loop, reads aircraft telemetry and map coordinates, draws client-side route and orbit overlays on the map, and adds altitude/speed brackets and status cycling to the HUD. It also registers autopilot actions into Rewired and exposes them at the bottom of the Game bindings menu so you can assign your own controls.
Manual Installation:
Make sure BepInEx 5 is already set up in your Nuclear Option installation folder (the same directory as NuclearOption.exe).

Download and extract the mod archive to a temporary folder so you have NOMADD.Autopilot.dll (do not copy game or Unity system DLLs into the plugins folder).

Create a subfolder at BepInEx\plugins\NOMADD.Autopilot\ and place NOMADD.Autopilot.dll inside it.

Launch Nuclear Option and confirm in the BepInEx console or BepInEx\LogOutput.log that the plugin loads with no Harmony errors.

Open Settings → Controls → Edit Bindings under Game, scroll to the bottom to bind the autopilot actions if desired, and test the AP MFD screen in a solo flight.
