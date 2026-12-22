using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace NOMADD.Autopilot
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.nomadd.autopilot";
        public const string PluginName = "NOMADD Autopilot";
        public const string PluginVersion = "0.6.6";

        public static Plugin Instance { get; private set; }
        public static ManualLogSource Log { get; private set; }

        public static ConfigEntry<KeyCode> ToggleMenuKey;
        public static ConfigEntry<KeyCode> QuickEngageKey;
        public static ConfigEntry<bool> StickOverrideEnabled;
        public static ConfigEntry<float> StickOverrideThreshold;
        public static ConfigEntry<bool> PlayCautionAudio;
        public static ConfigEntry<float> CautionDisplaySeconds;
        public static ConfigEntry<bool> ShowHudReadouts;
        public static ConfigEntry<bool> PreferNativeOsbClone;
        public static ConfigEntry<bool> DrawLocalMapOverlay;
        public static ConfigEntry<float> MaxSafeAoADeg;
        public static ConfigEntry<float> StallMarginMps;
        public static ConfigEntry<float> DefaultBankLimitDeg;

        private Harmony _harmony;
        public AutopilotController Controller { get; private set; }
        public CautionSystem Cautions { get; private set; }
        public MapAutopilotUI MapUI { get; private set; }
        public HudApReadout HUDReadout { get; private set; }
        public LocalMapOverlay MapOverlay { get; private set; }

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            BindConfig();

            GameObject host = new GameObject("NOMADD_Autopilot_Host");
            DontDestroyOnLoad(host);
            host.hideFlags = HideFlags.HideAndDontSave;

            Cautions = host.AddComponent<CautionSystem>();
            Controller = host.AddComponent<AutopilotController>();
            MapOverlay = host.AddComponent<LocalMapOverlay>();
            HUDReadout = host.AddComponent<HudApReadout>();
            MapUI = host.AddComponent<MapAutopilotUI>();

            Controller.Initialize(Cautions);
            MapOverlay.Initialize(Controller);
            HUDReadout.Initialize(Controller);
            MapUI.Initialize(Controller, Cautions);

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll(typeof(AutopilotPatches));
            AutopilotPatches.ApplyManualRewiredPatches(_harmony);

            int patchedCount = 0;
            foreach (var _ in _harmony.GetPatchedMethods())
            {
                patchedCount++;
            }

            Log.LogInfo($"{PluginName} v{PluginVersion} initialized ({patchedCount} Harmony patches active).");
        }

        private void BindConfig()
        {
            ToggleMenuKey = Config.Bind("Debug", "ToggleMenuKey", KeyCode.F8,
                "Debug hotkey to toggle the AP MFD screen.");
            QuickEngageKey = Config.Bind("Controls", "QuickEngageKey", KeyCode.None,
                "Optional legacy hotkey to toggle AP engage/disconnect.");
            StickOverrideEnabled = Config.Bind("Safety", "StickOverrideDisconnect", true,
                "Disconnect AP with a caution when manual pitch/roll exceeds threshold.");
            StickOverrideThreshold = Config.Bind("Safety", "StickOverrideThreshold", 0.35f,
                new ConfigDescription("Stick deflection threshold (0.1 to 0.9).", new AcceptableValueRange<float>(0.1f, 0.9f)));
            MaxSafeAoADeg = Config.Bind("Safety", "MaxSafeAoADeg", 14.0f,
                "AoA guard ceiling (degrees) during AP climbs before easing pitch.");
            StallMarginMps = Config.Bind("Safety", "StallMarginMps", 18.0f,
                "Speed buffer (m/s) above stall speed before AP reduces climb rate.");
            DefaultBankLimitDeg = Config.Bind("FlightDirector", "DefaultBankLimitDeg", 45f,
                new ConfigDescription("Default AP bank angle limit in degrees (10 to 70).", new AcceptableValueRange<float>(10f, 70f)));
            PlayCautionAudio = Config.Bind("Cautions", "PlayCautionAudio", true,
                "Play cockpit caution chimes on AP connect/disconnect.");
            CautionDisplaySeconds = Config.Bind("Cautions", "CautionDisplaySeconds", 4.0f,
                "Seconds the AP caution report stays active.");
            ShowHudReadouts = Config.Bind("UI", "ShowHudReadouts", true,
                "Show AP mode cycling and (xxx) target brackets on the HUD.");
            PreferNativeOsbClone = Config.Bind("UI", "PreferNativeMapBezelButton", true,
                "Clone an existing map bezel OBS toggle button when available.");
            DrawLocalMapOverlay = Config.Bind("UI", "DrawLocalMapOverlay", true,
                "Draw local-only waypoint lines and orbit circles on the map.");
        }

        private void Update()
        {
            AutopilotPatches.PollNativeKeybinds();
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
        }
    }
}
