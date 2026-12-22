using System;
using System.Collections.Generic;
using Rewired;
using UnityEngine;

namespace NOMADD.Autopilot
{
    public enum VerticalMode
    {
        None,
        BaroAltitude,
        TerrainFollow
    }

    public enum LateralMode
    {
        None,
        WingsLevel,
        HeadingHold,
        WaypointNav,
        OrbitHold
    }

    public enum OrbitPattern
    {
        Circle = 0,
        Racetrack = 1,
        Figure8 = 2
    }

    public class AutopilotController : MonoBehaviour
    {
        public const float MinBankLimitDeg = 10f;
        public const float MaxBankLimitDeg = 70f;
        public const float HardDisconnectBankDeg = 75f;
        public const float MaxAutopilotG = 3.0f;
        public const float MinAutopilotG = -1.0f;

        private CautionSystem _cautions;
        private Aircraft _boundAircraft;
        private LandingGear[] _cachedGears;
        private Rewired.Player _rewiredPlayer;

        public VerticalMode ActiveVerticalMode { get; private set; } = VerticalMode.None;
        public LateralMode ActiveLateralMode { get; private set; } = LateralMode.None;
        public bool SpeedHoldEnabled { get; private set; }

        public bool IsAnyModeActive =>
            ActiveVerticalMode != VerticalMode.None ||
            ActiveLateralMode != LateralMode.None ||
            SpeedHoldEnabled;

        public float TargetBaroAltMeters { get; private set; } = 1500f;
        public float TargetTfAltMeters { get; private set; } = 150f;
        public int TfRideCondition { get; private set; } = 2;
        public float TargetSpeedMps { get; private set; } = 150f;
        public float TargetHeadingDeg { get; private set; } = 0f;
        public float BankLimitDeg { get; private set; } = 45f;

        // Orbit geometry (SI internal meters & degrees)
        public OrbitPattern SelectedOrbitPattern { get; private set; } = OrbitPattern.Circle;
        public float OrbitRadiusMeters { get; private set; } = 2500f;
        public float OrbitWidthMeters { get; private set; } = 9000f;
        public float OrbitHeightMeters { get; private set; } = 3000f;
        public float OrbitOrientationDeg { get; private set; } = 0f;
        public bool OrbitTurnRight { get; private set; } = true;

        // Waypoint & route tracking
        public bool HasWaypoint { get; private set; }
        public GlobalPosition WaypointPosition { get; private set; }
        public GlobalPosition RouteOriginPosition { get; private set; }
        public bool HasRouteOrigin { get; private set; }
        public float WaypointArrivalRadius { get; set; } = 650f;
        public bool IsPickingMapPoint { get; set; }

        // Staged inputs
        public bool HasStagedBaroAlt { get; private set; }
        public float StagedBaroAltMeters { get; private set; }
        public bool HasStagedTfAlt { get; private set; }
        public float StagedTfAltMeters { get; private set; }
        public bool HasStagedSpeed { get; private set; }
        public float StagedSpeedMps { get; private set; }
        public bool HasStagedHeading { get; private set; }
        public float StagedHeadingDeg { get; private set; }

        // Telemetry
        public bool AoAGuardActive { get; private set; }
        public float CurrentAoADeg { get; private set; }
        public float CurrentBankRightDeg { get; private set; }
        public float CurrentFeltG { get; private set; } = 1f;

        private bool _wasAirborneSinceEngage;
        private float _lastModeEngageTime;
        private float _speedIntegral;
        private float _trackIntegral;
        private float _rollIntegral;
        private float _climbSpeedGammaCap = 18f;
        private float _smoothedRollCmd;
        private float _smoothedPitchCmd;
        private float _commandedThrottle = 0.65f;
        private float _lastPlayerControlThrottle = 0.65f;
        private bool _hasPlayerThrottleSample;
        private bool _pendingThrottleRestore;
        private float _prevSpeedMps;
        private float _lastTfScanTime;
        private float _smoothedTfGammaDeg;
        private float _rawTfTargetGammaDeg;
        private bool _orbitIntercepted;
        private int _orbitProgressIdx = -1;

        public event Action OnStateChanged;

        public void Initialize(CautionSystem cautions)
        {
            _cautions = cautions;
            if (Plugin.DefaultBankLimitDeg != null)
            {
                BankLimitDeg = Mathf.Clamp(Plugin.DefaultBankLimitDeg.Value, MinBankLimitDeg, MaxBankLimitDeg);
            }
        }

        private void Update()
        {
            if (IsPickingMapPoint && Input.GetKeyDown(KeyCode.Escape))
            {
                IsPickingMapPoint = false;
                OnStateChanged?.Invoke();
            }

            if (!IsAnyModeActive) return;

            if (!TryGetValidLocalAircraft(out Aircraft ac) || ac != _boundAircraft)
            {
                DisconnectAll("AIRCRAFT LOST", isWarning: true);
                return;
            }

            if (ac.cockpit != null && ac.cockpit.IsDetached())
            {
                DisconnectAll("COCKPIT DETACHED", isWarning: true);
                return;
            }
        }

        // --- Native Rewired Keybind Actions ---

        public void OnAltitudeHoldBindPressed()
        {
            if (!TryGetValidLocalAircraft(out Aircraft ac)) return;

            // If Baro ALT is already active -> turn Baro ALT + SPD OFF together while leaving lateral modes untouched
            if (ActiveVerticalMode == VerticalMode.BaroAltitude)
            {
                ActiveVerticalMode = VerticalMode.None;
                AoAGuardActive = false;
                _smoothedPitchCmd = 0f;
                if (SpeedHoldEnabled)
                {
                    SpeedHoldEnabled = false;
                    _speedIntegral = 0f;
                    _pendingThrottleRestore = true;
                    RestorePlayerThrottleImmediate();
                }

                if (!IsAnyModeActive)
                {
                    DisconnectAll("ALT + SPD OFF", isWarning: false, forceNotify: true);
                }
                else
                {
                    _cautions?.NotifyInfo("AP <b>ALT + SPD</b> Off");
                    OnStateChanged?.Invoke();
                }
                return;
            }

            if (!EnsureBoundAircraft(out ac)) return;

            bool wasTf = ActiveVerticalMode == VerticalMode.TerrainFollow;
            TargetBaroAltMeters = Mathf.Max(30f, ac.GlobalPosition().y);
            HasStagedBaroAlt = false;
            ActiveVerticalMode = VerticalMode.BaroAltitude;
            _climbSpeedGammaCap = 16f;
            _smoothedPitchCmd = 0f;
            CenterVirtualJoystickAxes(clearPitch: true, clearRoll: false);

            if (wasTf)
            {
                _cautions?.NotifyModeEngaged($"TF -> ALT ({FormatAltitudeNumberOnly(TargetBaroAltMeters)})");
            }
            else
            {
                bool autoSpd = false;
                if (!SpeedHoldEnabled)
                {
                    EnableSpeedHoldInternal(ac);
                    autoSpd = true;
                }
                _cautions?.NotifyModeEngaged(autoSpd
                    ? $"ALT ({FormatAltitudeNumberOnly(TargetBaroAltMeters)}) + SPD"
                    : $"ALT ({FormatAltitudeNumberOnly(TargetBaroAltMeters)})");
            }
            OnStateChanged?.Invoke();
        }

        public void OnDisconnectBindPressed()
        {
            if (IsAnyModeActive)
            {
                DisconnectAll("PILOT DISCONNECT", isWarning: false);
            }
        }

        public bool TryGetValidLocalAircraft(out Aircraft aircraft)
        {
            aircraft = null;
            try
            {
                if (GameManager.GetLocalAircraft(out Aircraft local) && local != null && !local.disabled)
                {
                    aircraft = local;
                    return true;
                }
            }
            catch { }
            return false;
        }

        private bool EnsureBoundAircraft(out Aircraft ac)
        {
            if (!TryGetValidLocalAircraft(out ac))
            {
                _cautions?.TriggerDisconnected("NO ACTIVE AIRCRAFT", isWarning: true);
                return false;
            }

            if (AnyWheelOnGround(ac) || (ac.IsLanded() && ac.radarAlt < 1.5f))
            {
                _cautions?.TriggerDisconnected("INHIBITED ON GROUND", isWarning: true);
                return false;
            }

            if (_boundAircraft != ac)
            {
                _boundAircraft = ac;
                _cachedGears = ac.GetComponentsInChildren<LandingGear>(true);
                _speedIntegral = 0f;
                _trackIntegral = 0f;
                _rollIntegral = 0f;
                _climbSpeedGammaCap = 18f;
                _smoothedRollCmd = 0f;
                _smoothedPitchCmd = 0f;
                _smoothedTfGammaDeg = 0f;
                _prevSpeedMps = ac.speed;
                _commandedThrottle = Mathf.Clamp01(ac.GetInputs().throttle);
            }

            _wasAirborneSinceEngage = true;
            _lastModeEngageTime = Time.unscaledTime;
            return true;
        }

        private static void CenterVirtualJoystickAxes(bool clearPitch, bool clearRoll)
        {
            try
            {
                if (!PlayerSettings.virtualJoystickEnabled) return;
                FlightHud hud = SceneSingleton<FlightHud>.i;
                if (hud != null && hud.virtualJoystickPos != null)
                {
                    Vector3 pos = hud.virtualJoystickPos.transform.localPosition;
                    if (clearRoll) pos.x = 0f;
                    if (clearPitch) pos.y = 0f;
                    hud.SetVirtualJoystick(pos);
                }
            }
            catch { }
        }

        private bool AnyWheelOnGround(Aircraft ac)
        {
            if (ac == null) return false;
            if (_cachedGears == null || _boundAircraft != ac)
            {
                _cachedGears = ac.GetComponentsInChildren<LandingGear>(true);
            }
            if (_cachedGears != null)
            {
                for (int i = 0; i < _cachedGears.Length; i++)
                {
                    LandingGear g = _cachedGears[i];
                    if (g != null && g.enabled && g.WeightOnWheel(0.04f))
                        return true;
                }
            }
            return false;
        }

        public void ResetUnengagedStagedValuesOnMapClose()
        {
            IsPickingMapPoint = false;
            if (ActiveVerticalMode != VerticalMode.BaroAltitude) HasStagedBaroAlt = false;
            if (ActiveVerticalMode != VerticalMode.TerrainFollow) HasStagedTfAlt = false;
            if (!SpeedHoldEnabled) HasStagedSpeed = false;
            if (ActiveLateralMode != LateralMode.HeadingHold) HasStagedHeading = false;
            OnStateChanged?.Invoke();
        }

        public void CommitBaroAltitudeInput(float meters)
        {
            float clamped = Mathf.Clamp(meters, 30f, 20000f);
            if (ActiveVerticalMode == VerticalMode.BaroAltitude)
            {
                TargetBaroAltMeters = clamped;
                HasStagedBaroAlt = false;
                _cautions?.NotifyInfo($"AP ALT Target <b>{FormatAltitudeWithUnit(TargetBaroAltMeters)}</b>");
            }
            else
            {
                StagedBaroAltMeters = clamped;
                HasStagedBaroAlt = true;
            }
            OnStateChanged?.Invoke();
        }

        public void CommitTfAltitudeInput(float meters)
        {
            float clamped = Mathf.Clamp(meters, 15f, 3000f);
            if (ActiveVerticalMode == VerticalMode.TerrainFollow)
            {
                TargetTfAltMeters = clamped;
                HasStagedTfAlt = false;
                _lastTfScanTime = -10f;
                _cautions?.NotifyInfo($"AP TF{TfRideCondition} Floor <b>{FormatAltitudeWithUnit(TargetTfAltMeters)}</b>");
            }
            else
            {
                StagedTfAltMeters = clamped;
                HasStagedTfAlt = true;
            }
            OnStateChanged?.Invoke();
        }

        public void CommitSpeedInput(float mps)
        {
            float clamped = Mathf.Clamp(mps, 30f, 750f);
            if (SpeedHoldEnabled)
            {
                TargetSpeedMps = clamped;
                HasStagedSpeed = false;
                _cautions?.NotifyInfo($"AP SPD Target <b>{FormatSpeedWithUnit(TargetSpeedMps)}</b>");
            }
            else
            {
                StagedSpeedMps = clamped;
                HasStagedSpeed = true;
            }
            OnStateChanged?.Invoke();
        }

        public void CommitHeadingInput(float headingDeg)
        {
            float norm = NormalizeHeading(headingDeg);
            if (ActiveLateralMode == LateralMode.HeadingHold)
            {
                TargetHeadingDeg = norm;
                HasStagedHeading = false;
                _trackIntegral = 0f;
                _cautions?.NotifyInfo($"AP HDG Target <b>{TargetHeadingDeg:000}°</b>");
            }
            else
            {
                StagedHeadingDeg = norm;
                HasStagedHeading = true;
            }
            OnStateChanged?.Invoke();
        }

        public void SetOrbitPattern(OrbitPattern pattern)
        {
            SelectedOrbitPattern = pattern;
            _orbitIntercepted = false;
            _orbitProgressIdx = -1;
            _trackIntegral = 0f;
            OnStateChanged?.Invoke();
        }

        public void SetOrbitRadiusMeters(float meters)
        {
            OrbitRadiusMeters = Mathf.Clamp(meters, 350f, 40000f);
            OnStateChanged?.Invoke();
        }

        public void SetOrbitWidthMeters(float meters)
        {
            OrbitWidthMeters = Mathf.Clamp(meters, 1200f, 80000f);
            OnStateChanged?.Invoke();
        }

        public void SetOrbitHeightMeters(float meters)
        {
            OrbitHeightMeters = Mathf.Clamp(meters, 800f, 40000f);
            OnStateChanged?.Invoke();
        }

        public void SetOrbitOrientationDeg(float deg)
        {
            OrbitOrientationDeg = NormalizeHeading(deg);
            OnStateChanged?.Invoke();
        }

        public void ToggleOrbitTurnDirection()
        {
            OrbitTurnRight = !OrbitTurnRight;
            _orbitProgressIdx = -1;
            OnStateChanged?.Invoke();
        }

        public void SetBankLimit(float deg)
        {
            BankLimitDeg = Mathf.Clamp(Mathf.Round(deg), MinBankLimitDeg, MaxBankLimitDeg);
            OnStateChanged?.Invoke();
        }

        public void SetTfRideCondition(int condition)
        {
            TfRideCondition = Mathf.Clamp(condition, 1, 3);
            _lastTfScanTime = -10f;
            if (ActiveVerticalMode == VerticalMode.TerrainFollow)
            {
                _cautions?.NotifyInfo($"AP Terrain Follow <b>TF{TfRideCondition}</b>");
            }
            OnStateChanged?.Invoke();
        }

        public void ToggleBaroAltitudeHold()
        {
            if (ActiveVerticalMode == VerticalMode.BaroAltitude)
            {
                ActiveVerticalMode = VerticalMode.None;
                AoAGuardActive = false;
                _smoothedPitchCmd = 0f;
                if (!IsAnyModeActive)
                    DisconnectAll("ALL MODES OFF", isWarning: false, forceNotify: true);
                else
                    _cautions?.NotifyInfo("AP <b>ALT</b> Off");
                OnStateChanged?.Invoke();
                return;
            }

            if (!EnsureBoundAircraft(out Aircraft ac)) return;

            TargetBaroAltMeters = HasStagedBaroAlt
                ? StagedBaroAltMeters
                : Mathf.Max(30f, ac.GlobalPosition().y);
            HasStagedBaroAlt = false;
            ActiveVerticalMode = VerticalMode.BaroAltitude;
            _climbSpeedGammaCap = 16f;
            _smoothedPitchCmd = 0f;
            CenterVirtualJoystickAxes(clearPitch: true, clearRoll: false);

            bool autoSpd = false;
            if (!SpeedHoldEnabled)
            {
                EnableSpeedHoldInternal(ac);
                autoSpd = true;
            }

            _cautions?.NotifyModeEngaged(autoSpd
                ? $"ALT ({FormatAltitudeNumberOnly(TargetBaroAltMeters)}) + SPD"
                : $"ALT ({FormatAltitudeNumberOnly(TargetBaroAltMeters)})");
            OnStateChanged?.Invoke();
        }

        public void ToggleTerrainFollowHold()
        {
            if (ActiveVerticalMode == VerticalMode.TerrainFollow)
            {
                ActiveVerticalMode = VerticalMode.None;
                AoAGuardActive = false;
                _smoothedPitchCmd = 0f;
                if (!IsAnyModeActive)
                    DisconnectAll("ALL MODES OFF", isWarning: false, forceNotify: true);
                else
                    _cautions?.NotifyInfo("AP <b>TF</b> Off");
                OnStateChanged?.Invoke();
                return;
            }

            if (!EnsureBoundAircraft(out Aircraft ac)) return;

            TargetTfAltMeters = HasStagedTfAlt
                ? StagedTfAltMeters
                : Mathf.Clamp(ac.radarAlt, 30f, 2500f);
            HasStagedTfAlt = false;
            ActiveVerticalMode = VerticalMode.TerrainFollow;
            _climbSpeedGammaCap = 20f;
            _smoothedPitchCmd = 0f;
            _smoothedTfGammaDeg = 0f;
            _lastTfScanTime = -10f;
            CenterVirtualJoystickAxes(clearPitch: true, clearRoll: false);

            bool autoSpd = false;
            if (!SpeedHoldEnabled)
            {
                EnableSpeedHoldInternal(ac);
                autoSpd = true;
            }

            _cautions?.NotifyModeEngaged(autoSpd
                ? $"TF{TfRideCondition} ({FormatAltitudeNumberOnly(TargetTfAltMeters)}) + SPD"
                : $"TF{TfRideCondition} ({FormatAltitudeNumberOnly(TargetTfAltMeters)})");
            OnStateChanged?.Invoke();
        }

        public void ToggleSpeedHold()
        {
            if (SpeedHoldEnabled)
            {
                SpeedHoldEnabled = false;
                _speedIntegral = 0f;
                _pendingThrottleRestore = true;
                RestorePlayerThrottleImmediate();

                if (!IsAnyModeActive)
                    DisconnectAll("ALL MODES OFF", isWarning: false, forceNotify: true);
                else
                    _cautions?.NotifyInfo("AP <b>SPD</b> Off");
                OnStateChanged?.Invoke();
                return;
            }

            if (!EnsureBoundAircraft(out Aircraft ac)) return;

            EnableSpeedHoldInternal(ac);
            _cautions?.NotifyModeEngaged($"SPD ({FormatSpeedNumberOnly(TargetSpeedMps)})");
            OnStateChanged?.Invoke();
        }

        private void EnableSpeedHoldInternal(Aircraft ac)
        {
            TargetSpeedMps = HasStagedSpeed
                ? StagedSpeedMps
                : Mathf.Max(35f, ac.speed);
            HasStagedSpeed = false;
            _speedIntegral = 0f;
            _commandedThrottle = Mathf.Clamp01(ac.GetInputs().throttle);
            _pendingThrottleRestore = false;
            SpeedHoldEnabled = true;
        }

        public void ToggleWingsLevelHold()
        {
            if (ActiveLateralMode == LateralMode.WingsLevel)
            {
                DisableLateralMode("LVL");
                return;
            }

            if (!EnsureBoundAircraft(out _)) return;
            ActiveLateralMode = LateralMode.WingsLevel;
            _trackIntegral = 0f;
            _rollIntegral = 0f;
            CenterVirtualJoystickAxes(clearPitch: false, clearRoll: true);
            _cautions?.NotifyModeEngaged("LVL");
            OnStateChanged?.Invoke();
        }

        public void ToggleHeadingHold()
        {
            if (ActiveLateralMode == LateralMode.HeadingHold)
            {
                DisableLateralMode("HLD");
                return;
            }

            if (!EnsureBoundAircraft(out Aircraft ac)) return;
            TargetHeadingDeg = HasStagedHeading
                ? StagedHeadingDeg
                : Mathf.Round(NormalizeHeading(ac.transform.eulerAngles.y));
            HasStagedHeading = false;
            ActiveLateralMode = LateralMode.HeadingHold;
            _trackIntegral = 0f;
            _rollIntegral = 0f;
            CenterVirtualJoystickAxes(clearPitch: false, clearRoll: true);
            _cautions?.NotifyModeEngaged($"HLD ({TargetHeadingDeg:000}°)");
            OnStateChanged?.Invoke();
        }

        public void ToggleWaypointNav()
        {
            if (ActiveLateralMode == LateralMode.WaypointNav)
            {
                DisableLateralMode("WPT");
                return;
            }

            if (!EnsureBoundAircraft(out Aircraft ac)) return;
            if (!HasWaypoint)
            {
                IsPickingMapPoint = true;
                _cautions?.NotifyInfo("Click Map to set <b>AP Waypoint</b>");
                OnStateChanged?.Invoke();
                return;
            }

            RouteOriginPosition = ac.GlobalPosition();
            HasRouteOrigin = true;
            _trackIntegral = 0f;
            _rollIntegral = 0f;
            ActiveLateralMode = LateralMode.WaypointNav;
            CenterVirtualJoystickAxes(clearPitch: false, clearRoll: true);
            _cautions?.NotifyModeEngaged("WPT");
            OnStateChanged?.Invoke();
        }

        public void ToggleOrbitHold()
        {
            if (ActiveLateralMode == LateralMode.OrbitHold)
            {
                DisableLateralMode("ORB");
                return;
            }

            if (!EnsureBoundAircraft(out Aircraft ac)) return;
            if (!HasWaypoint)
            {
                PlaceTangentOrbitAtAircraft(ac);
            }
            else
            {
                _orbitIntercepted = false;
                _orbitProgressIdx = -1;
            }

            _trackIntegral = 0f;
            _rollIntegral = 0f;
            ActiveLateralMode = LateralMode.OrbitHold;
            CenterVirtualJoystickAxes(clearPitch: false, clearRoll: true);
            _cautions?.NotifyModeEngaged($"ORB {GetOrbitShortLabel()}");
            OnStateChanged?.Invoke();
        }

        private void DisableLateralMode(string label)
        {
            ActiveLateralMode = LateralMode.None;
            _smoothedRollCmd = 0f;
            _trackIntegral = 0f;
            _rollIntegral = 0f;
            _orbitProgressIdx = -1;
            if (!IsAnyModeActive)
                DisconnectAll("ALL MODES OFF", isWarning: false, forceNotify: true);
            else
                _cautions?.NotifyInfo($"AP <b>{label}</b> Off");
            OnStateChanged?.Invoke();
        }

        public void SetWaypointFromMapClick(GlobalPosition mapWorldPos, bool autoEngageIfWaiting = true)
        {
            WaypointPosition = new GlobalPosition(mapWorldPos.x, TargetBaroAltMeters, mapWorldPos.z);
            HasWaypoint = true;
            IsPickingMapPoint = false;
            _orbitIntercepted = false;
            _orbitProgressIdx = -1;

            if (TryGetValidLocalAircraft(out Aircraft ac))
            {
                RouteOriginPosition = ac.GlobalPosition();
                HasRouteOrigin = true;
                Vector3 d = new Vector3(mapWorldPos.x - RouteOriginPosition.x, 0f, mapWorldPos.z - RouteOriginPosition.z);
                if (d.sqrMagnitude > 25f)
                {
                    OrbitOrientationDeg = Mathf.Round(NormalizeHeading(Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg));
                }
            }

            if (autoEngageIfWaiting && ActiveLateralMode == LateralMode.None &&
                TryGetValidLocalAircraft(out Aircraft ac2) && !AnyWheelOnGround(ac2))
            {
                if (EnsureBoundAircraft(out _))
                {
                    _trackIntegral = 0f;
                    _rollIntegral = 0f;
                    ActiveLateralMode = LateralMode.WaypointNav;
                    CenterVirtualJoystickAxes(clearPitch: false, clearRoll: true);
                    _cautions?.NotifyModeEngaged("WPT");
                }
            }
            else
            {
                _cautions?.NotifyInfo("AP Map Point Updated");
            }
            OnStateChanged?.Invoke();
        }

        private void PlaceTangentOrbitAtAircraft(Aircraft ac)
        {
            GlobalPosition pos = ac.GlobalPosition();
            float trackDeg = GetGroundTrackOrHeadingDeg(ac);
            float rad = trackDeg * Mathf.Deg2Rad;
            Vector2 fwdXZ = new Vector2(Mathf.Sin(rad), Mathf.Cos(rad));
            Vector2 rightXZ = new Vector2(fwdXZ.y, -fwdXZ.x);
            float turnSign = OrbitTurnRight ? 1f : -1f;

            Vector2 centerOffset = Vector2.zero;
            if (SelectedOrbitPattern == OrbitPattern.Circle)
            {
                float r = Mathf.Max(OrbitRadiusMeters, 100f);
                centerOffset = rightXZ * (turnSign * r);
                OrbitOrientationDeg = Mathf.Round(trackDeg);
            }
            else if (SelectedOrbitPattern == OrbitPattern.Racetrack)
            {
                float halfW = Mathf.Max(OrbitWidthMeters * 0.5f, 400f);
                float halfH = Mathf.Max(OrbitHeightMeters * 0.5f, 300f);
                float turnR = Mathf.Min(halfH, halfW * 0.85f);
                centerOffset = rightXZ * (turnSign * turnR);
                OrbitOrientationDeg = Mathf.Round(trackDeg);
            }
            else
            {
                float halfW = Mathf.Max(OrbitWidthMeters * 0.5f, 400f);
                float halfH = Mathf.Max(OrbitHeightMeters * 0.5f, 300f);
                float crossAngleDeg = Mathf.Atan2(2f * halfH, halfW) * Mathf.Rad2Deg;
                OrbitOrientationDeg = Mathf.Round(NormalizeHeading(trackDeg - crossAngleDeg));
            }

            WaypointPosition = new GlobalPosition(pos.x + centerOffset.x, TargetBaroAltMeters, pos.z + centerOffset.y);
            HasWaypoint = true;
            IsPickingMapPoint = false;
            _orbitIntercepted = true;
            _orbitProgressIdx = -1;
        }

        public void SetOrbitHere()
        {
            if (!TryGetValidLocalAircraft(out Aircraft ac)) return;
            PlaceTangentOrbitAtAircraft(ac);

            if (!AnyWheelOnGround(ac) && EnsureBoundAircraft(out _))
            {
                _trackIntegral = 0f;
                _rollIntegral = 0f;
                ActiveLateralMode = LateralMode.OrbitHold;
                CenterVirtualJoystickAxes(clearPitch: false, clearRoll: true);
                _cautions?.NotifyModeEngaged($"ORB {GetOrbitShortLabel()}");
            }
            OnStateChanged?.Invoke();
        }

        public void ClearWaypoint()
        {
            HasWaypoint = false;
            HasRouteOrigin = false;
            IsPickingMapPoint = false;
            _orbitIntercepted = false;
            _orbitProgressIdx = -1;
            if (ActiveLateralMode == LateralMode.WaypointNav || ActiveLateralMode == LateralMode.OrbitHold)
            {
                ActiveLateralMode = LateralMode.None;
                if (!IsAnyModeActive)
                    DisconnectAll("WAYPOINT CLEARED", isWarning: false);
                else
                    _cautions?.NotifyInfo("AP Waypoint Cleared");
            }
            OnStateChanged?.Invoke();
        }

        public void DisconnectAll(string reason, bool isWarning = true, bool forceNotify = false)
        {
            bool wasActive = IsAnyModeActive;
            bool wasSpd = SpeedHoldEnabled;

            ActiveVerticalMode = VerticalMode.None;
            ActiveLateralMode = LateralMode.None;
            SpeedHoldEnabled = false;
            AoAGuardActive = false;
            IsPickingMapPoint = false;
            _wasAirborneSinceEngage = false;
            _speedIntegral = 0f;
            _trackIntegral = 0f;
            _rollIntegral = 0f;
            _smoothedRollCmd = 0f;
            _smoothedPitchCmd = 0f;
            _orbitProgressIdx = -1;

            if (wasSpd)
            {
                _pendingThrottleRestore = true;
                RestorePlayerThrottleImmediate();
            }

            _boundAircraft = null;
            _cachedGears = null;

            if (wasActive || forceNotify)
            {
                _cautions?.TriggerDisconnected(reason, isWarning);
            }

            OnStateChanged?.Invoke();
        }

        private void RestorePlayerThrottleImmediate()
        {
            if (_boundAircraft != null && _hasPlayerThrottleSample)
            {
                ControlInputs ci = _boundAircraft.GetInputs();
                if (ci != null)
                {
                    ci.throttle = _lastPlayerControlThrottle;
                }
            }
        }

        public string GetOrbitShortLabel()
        {
            return SelectedOrbitPattern switch
            {
                OrbitPattern.Racetrack => $"RACE {(OrbitTurnRight ? "R" : "L")}",
                OrbitPattern.Figure8 => "FIG8",
                _ => $"CIR {(OrbitTurnRight ? "R" : "L")}"
            };
        }

        public List<string> GetActiveHudModeCodes()
        {
            var codes = new List<string>(4);
            if (!IsAnyModeActive)
            {
                codes.Add("AP: OFF");
                return codes;
            }

            if (ActiveVerticalMode == VerticalMode.BaroAltitude)
                codes.Add("AP: ALT");
            else if (ActiveVerticalMode == VerticalMode.TerrainFollow)
                codes.Add($"AP: TF{TfRideCondition}");

            switch (ActiveLateralMode)
            {
                case LateralMode.WingsLevel:
                    codes.Add("AP: LVL");
                    break;
                case LateralMode.HeadingHold:
                    codes.Add("AP: HLD");
                    break;
                case LateralMode.WaypointNav:
                    codes.Add("AP: WPT");
                    break;
                case LateralMode.OrbitHold:
                    codes.Add("AP: ORB");
                    break;
            }

            if (SpeedHoldEnabled)
                codes.Add("AP: SPD");

            if (codes.Count == 0)
                codes.Add("AP: OFF");

            return codes;
        }

        public void RunFixedUpdate(PilotPlayerState playerState, Pilot pilot)
        {
            if (!IsAnyModeActive || pilot == null || pilot.aircraft == null) return;

            Aircraft ac = pilot.aircraft;
            if (_boundAircraft == null) _boundAircraft = ac;
            if (ac != _boundAircraft || ac.disabled)
            {
                DisconnectAll("AIRCRAFT CHANGED", isWarning: true);
                return;
            }

            if (_wasAirborneSinceEngage && (Time.unscaledTime - _lastModeEngageTime) > 0.30f)
            {
                if (AnyWheelOnGround(ac) || (ac.IsLanded() && ac.radarAlt < 1.5f))
                {
                    DisconnectAll("TOUCHDOWN", isWarning: true);
                    return;
                }
            }

            CurrentBankRightDeg = GetExactBankAngleRightDeg(ac);
            CurrentAoADeg = MeasureCockpitAoADeg(ac);
            float gravUpDot = Vector3.Dot(Vector3.up, ac.transform.up);
            CurrentFeltG = pilot.gForce + gravUpDot;

            if (Mathf.Abs(CurrentBankRightDeg) > HardDisconnectBankDeg)
            {
                DisconnectAll($"BANK ANGLE > 75° ({Mathf.Abs(CurrentBankRightDeg):F0}°)", isWarning: true);
                return;
            }

            ControlInputs inputs = ac.GetInputs();

            if (Plugin.StickOverrideEnabled != null && Plugin.StickOverrideEnabled.Value &&
                (Time.unscaledTime - _lastModeEngageTime) > 0.45f)
            {
                float thresh = Plugin.StickOverrideThreshold != null ? Plugin.StickOverrideThreshold.Value : 0.42f;
                float checkPitch = DynamicMap.mapMaximized ? GetPhysicalAxis("Pitch") : inputs.pitch;
                float checkRoll = DynamicMap.mapMaximized ? GetPhysicalAxis("Roll") : inputs.roll;

                if (ActiveVerticalMode != VerticalMode.None && Mathf.Abs(checkPitch) > thresh)
                {
                    DisconnectAll("MANUAL PITCH OVERRIDE", isWarning: true);
                    return;
                }
                if (ActiveLateralMode != LateralMode.None && Mathf.Abs(checkRoll) > thresh)
                {
                    DisconnectAll("MANUAL ROLL OVERRIDE", isWarning: true);
                    return;
                }
            }

            if (SpeedHoldEnabled)
            {
                UpdateAutoThrottle(ac, inputs);
            }

            Vector3 localAngVel = ac.rb != null
                ? ac.rb.transform.InverseTransformDirection(ac.rb.angularVelocity)
                : Vector3.zero;

            if (ActiveLateralMode != LateralMode.None)
            {
                if (playerState != null && DynamicMap.mapMaximized) playerState.rollInput = 0f;
                float desiredBankRightDeg = ComputeDesiredBankRightDeg(ac);
                inputs.roll = ComputeSmoothRollInput(desiredBankRightDeg, localAngVel);
                if (ac.radarAlt > 2f && Mathf.Abs(inputs.yaw) < 0.08f)
                {
                    inputs.yaw = 0f;
                }
            }

            if (ActiveVerticalMode != VerticalMode.None)
            {
                if (playerState != null && DynamicMap.mapMaximized) playerState.pitchInput = 0f;
                inputs.pitch = ComputeSmoothPitchInput(ac, localAngVel);
            }
            else
            {
                AoAGuardActive = false;
            }

            _prevSpeedMps = ac.speed;
        }

        private float GetPhysicalAxis(string axisName)
        {
            try
            {
                if (_rewiredPlayer == null) _rewiredPlayer = ReInput.players.GetPlayer(0);
                return _rewiredPlayer != null ? _rewiredPlayer.GetAxis(axisName) : 0f;
            }
            catch
            {
                return 0f;
            }
        }

        public void HandleThrottlePostfix(Aircraft ac)
        {
            if (ac == null) return;
            ControlInputs ci = ac.GetInputs();
            if (ci == null) return;

            _lastPlayerControlThrottle = ci.throttle;
            _hasPlayerThrottleSample = true;

            if (_pendingThrottleRestore)
            {
                _pendingThrottleRestore = false;
                ci.throttle = _lastPlayerControlThrottle;
                return;
            }

            if (SpeedHoldEnabled && ac == _boundAircraft)
            {
                ci.throttle = _commandedThrottle;
            }
        }

        // --- Orbit Pattern Sampling (World-Meter Offsets; Shared by Guidance & 2D Map Overlay) ---

        public static void SampleOrbitPatternLocal(
            OrbitPattern pattern,
            bool turnRight,
            float radiusMeters,
            float widthMeters,
            float heightMeters,
            float orientationDeg,
            int count,
            List<Vector2> outPoints)
        {
            outPoints.Clear();
            int n = Mathf.Max(count, 16);
            float rad = orientationDeg * Mathf.Deg2Rad;
            Vector2 axisDir = new Vector2(Mathf.Sin(rad), Mathf.Cos(rad));
            Vector2 perpDir = new Vector2(axisDir.y, -axisDir.x);

            if (pattern == OrbitPattern.Circle)
            {
                float r = Mathf.Max(radiusMeters, 100f);
                float sign = turnRight ? 1f : -1f;
                for (int i = 0; i < n; i++)
                {
                    float a = sign * (i / (float)n) * Mathf.PI * 2f;
                    Vector2 p = axisDir * (Mathf.Cos(a) * r) + perpDir * (Mathf.Sin(a) * r);
                    outPoints.Add(p);
                }
                return;
            }

            float halfW = Mathf.Max(widthMeters * 0.5f, 400f);
            float halfH = Mathf.Max(heightMeters * 0.5f, 300f);

            if (pattern == OrbitPattern.Racetrack)
            {
                float turnR = Mathf.Min(halfH, halfW * 0.85f);
                float straightHalf = Mathf.Max(0f, halfW - turnR);
                float s = turnRight ? 1f : -1f;

                int straightPts = Mathf.Max(4, n / 6);
                int arcPts = Mathf.Max(12, (n - straightPts * 2) / 2);

                // Leg 1: -straightHalf -> +straightHalf on -s*turnR side (half-open interval avoids duplicate corners)
                for (int i = 0; i < straightPts; i++)
                {
                    float u = Mathf.Lerp(-straightHalf, straightHalf, i / (float)straightPts);
                    outPoints.Add(axisDir * u + perpDir * (-s * turnR));
                }
                // Arc 1: outward semicircle around +straightHalf end
                for (int i = 0; i < arcPts; i++)
                {
                    float t = i / (float)arcPts;
                    float ang = Mathf.Lerp(-s * Mathf.PI * 0.5f, s * Mathf.PI * 0.5f, t);
                    Vector2 c = axisDir * straightHalf;
                    outPoints.Add(c + axisDir * (Mathf.Cos(ang) * turnR) + perpDir * (Mathf.Sin(ang) * turnR));
                }
                // Leg 2: +straightHalf -> -straightHalf on +s*turnR side
                for (int i = 0; i < straightPts; i++)
                {
                    float u = Mathf.Lerp(straightHalf, -straightHalf, i / (float)straightPts);
                    outPoints.Add(axisDir * u + perpDir * (s * turnR));
                }
                // Arc 2: outward semicircle around -straightHalf end
                for (int i = 0; i < arcPts; i++)
                {
                    float t = i / (float)arcPts;
                    float ang = Mathf.Lerp(s * Mathf.PI * 0.5f, s * Mathf.PI * 1.5f, t);
                    Vector2 c = axisDir * (-straightHalf);
                    outPoints.Add(c + axisDir * (Mathf.Cos(ang) * turnR) + perpDir * (Mathf.Sin(ang) * turnR));
                }
                return;
            }

            // Figure 8 (full-height Bernoulli-style rounded lobes so outer turns match full HEIGHT without pinching tight)
            float aLobe = halfW;
            float bLobe = halfH;
            for (int i = 0; i < n; i++)
            {
                float t = (i / (float)n) * Mathf.PI * 2f;
                float sinT = Mathf.Sin(t);
                float cosT = Mathf.Cos(t);
                float denom = 1f + cosT * cosT;
                float x = (sinT / denom) * aLobe;
                float y = (sinT * cosT / denom) * (bLobe * 2.828427f);
                outPoints.Add(axisDir * x + perpDir * y);
            }
        }

        private readonly List<Vector2> _orbitSamples = new List<Vector2>(112);

        private float ComputeDesiredBankRightDeg(Aircraft ac)
        {
            float dt = Mathf.Max(Time.fixedDeltaTime, 0.001f);
            float maxBank = Mathf.Clamp(BankLimitDeg, MinBankLimitDeg, MaxBankLimitDeg);

            if (ActiveLateralMode == LateralMode.WingsLevel)
            {
                _trackIntegral = 0f;
                return 0f;
            }

            GlobalPosition cur = ac.GlobalPosition();
            Vector2 curXZ = new Vector2(cur.x, cur.z);
            float trackDeg = GetGroundTrackOrHeadingDeg(ac);

            if (ActiveLateralMode == LateralMode.HeadingHold)
            {
                float hdgErr = Mathf.DeltaAngle(NormalizeHeading(ac.transform.eulerAngles.y), TargetHeadingDeg);
                _trackIntegral = Mathf.Clamp(_trackIntegral + hdgErr * dt * 0.04f, -8f, 8f);
                return Mathf.Clamp(hdgErr * 1.25f + _trackIntegral, -maxBank, maxBank);
            }

            if (ActiveLateralMode == LateralMode.WaypointNav && HasWaypoint)
            {
                Vector2 wpXZ = new Vector2(WaypointPosition.x, WaypointPosition.z);
                Vector2 toWp = wpXZ - curXZ;
                float dist = toWp.magnitude;

                if (dist <= WaypointArrivalRadius)
                {
                    ActiveLateralMode = LateralMode.OrbitHold;
                    _orbitIntercepted = false;
                    _orbitProgressIdx = -1;
                    _trackIntegral = 0f;
                    _cautions?.NotifyInfo($"AP Waypoint Reached -> <b>ORB {GetOrbitShortLabel()}</b>");
                    OnStateChanged?.Invoke();
                }
                else
                {
                    float desiredTrack = NormalizeHeading(Mathf.Atan2(toWp.x, toWp.y) * Mathf.Rad2Deg);

                    float crossTrackCorrection = 0f;
                    if (HasRouteOrigin)
                    {
                        Vector2 origXZ = new Vector2(RouteOriginPosition.x, RouteOriginPosition.z);
                        Vector2 leg = wpXZ - origXZ;
                        float legLen = leg.magnitude;
                        if (legLen > 50f)
                        {
                            Vector2 legDir = leg / legLen;
                            Vector2 rightN = new Vector2(legDir.y, -legDir.x);
                            float crossTrackErr = Vector2.Dot(curXZ - origXZ, rightN);
                            crossTrackCorrection = Mathf.Clamp(-crossTrackErr * 0.008f, -14f, 14f);
                        }
                    }

                    float trackErr = Mathf.DeltaAngle(trackDeg, desiredTrack + crossTrackCorrection);
                    _trackIntegral = Mathf.Clamp(_trackIntegral + trackErr * dt * 0.035f, -7f, 7f);
                    return Mathf.Clamp(trackErr * 1.20f + _trackIntegral, -maxBank, maxBank);
                }
            }

            if (ActiveLateralMode == LateralMode.OrbitHold && HasWaypoint)
            {
                return ComputeOrbitBankRightDeg(ac, curXZ, trackDeg, maxBank, dt);
            }

            return 0f;
        }

        private float ComputeOrbitBankRightDeg(Aircraft ac, Vector2 curXZ, float trackDeg, float maxBank, float dt)
        {
            Vector2 centerXZ = new Vector2(WaypointPosition.x, WaypointPosition.z);
            SampleOrbitPatternLocal(
                SelectedOrbitPattern,
                OrbitTurnRight,
                OrbitRadiusMeters,
                OrbitWidthMeters,
                OrbitHeightMeters,
                OrbitOrientationDeg,
                96,
                _orbitSamples);

            int n = _orbitSamples.Count;
            if (n < 8) return 0f;

            float trackRad = trackDeg * Mathf.Deg2Rad;
            Vector2 trackVec = new Vector2(Mathf.Sin(trackRad), Mathf.Cos(trackRad));

            float patternPerimeter = 0f;
            for (int i = 0; i < n; i++)
            {
                patternPerimeter += Vector2.Distance(_orbitSamples[i], _orbitSamples[(i + 1) % n]);
            }

            bool useWindow = _orbitProgressIdx >= 0 && _orbitProgressIdx < n &&
                             Vector2.Distance(curXZ, centerXZ + _orbitSamples[_orbitProgressIdx]) < Mathf.Max(2200f, patternPerimeter * 0.25f);

            int bestIdx = 0;
            float bestScore = float.MaxValue;
            float alignWeightSq = SelectedOrbitPattern == OrbitPattern.Figure8 ? 650f * 650f : 260f * 260f;

            if (useWindow)
            {
                int backSteps = 5;
                int fwdSteps = n / 3;
                for (int offset = -backSteps; offset <= fwdSteps; offset++)
                {
                    int i = (_orbitProgressIdx + offset + n) % n;
                    Vector2 p = centerXZ + _orbitSamples[i];
                    float dSq = (p - curXZ).sqrMagnitude;
                    Vector2 segTan = (_orbitSamples[(i + 1) % n] - _orbitSamples[(i - 1 + n) % n]).normalized;
                    float alignPenalty = (1f - Vector2.Dot(trackVec, segTan)) * alignWeightSq;
                    float score = dSq + alignPenalty;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestIdx = i;
                    }
                }
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    Vector2 p = centerXZ + _orbitSamples[i];
                    float dSq = (p - curXZ).sqrMagnitude;
                    Vector2 segTan = (_orbitSamples[(i + 1) % n] - _orbitSamples[(i - 1 + n) % n]).normalized;
                    float alignPenalty = (1f - Vector2.Dot(trackVec, segTan)) * (alignWeightSq * 0.45f);
                    float score = dSq + alignPenalty;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestIdx = i;
                    }
                }
            }

            _orbitProgressIdx = bestIdx;
            Vector2 pCur = centerXZ + _orbitSamples[bestIdx];
            float bestDist = Vector2.Distance(curXZ, pCur);
            if (bestDist < 380f) _orbitIntercepted = true;

            float lookAheadMeters = Mathf.Clamp(ac.speed * 2.3f, 220f, Mathf.Clamp(patternPerimeter * 0.20f, 300f, 2600f));
            int targetIdx = bestIdx;
            float walked = 0f;
            int maxWalkSteps = n / 3;
            for (int s = 0; s < maxWalkSteps; s++)
            {
                int nxt = (targetIdx + 1) % n;
                walked += Vector2.Distance(_orbitSamples[targetIdx], _orbitSamples[nxt]);
                targetIdx = nxt;
                if (walked >= lookAheadMeters) break;
            }

            Vector2 pNext = centerXZ + _orbitSamples[targetIdx];
            Vector2 localTan = (_orbitSamples[(bestIdx + 1) % n] - _orbitSamples[(bestIdx - 1 + n) % n]);
            if (localTan.sqrMagnitude < 0.01f) localTan = pNext - pCur;
            if (localTan.sqrMagnitude < 0.01f) localTan = new Vector2(0f, 1f);
            localTan.Normalize();

            float interceptScale = Mathf.Clamp(patternPerimeter * 0.08f, 600f, 1800f);
            float interceptBlend = _orbitIntercepted
                ? Mathf.Clamp(bestDist / interceptScale, 0.28f, 0.85f)
                : Mathf.Clamp(bestDist / interceptScale, 0.40f, 1.0f);

            Vector2 toTarget = (pNext - curXZ);
            if (toTarget.sqrMagnitude < 0.01f) toTarget = localTan;
            toTarget.Normalize();

            Vector2 aimDir = Vector2.Lerp(localTan, toTarget, interceptBlend).normalized;
            float desiredTrack = NormalizeHeading(Mathf.Atan2(aimDir.x, aimDir.y) * Mathf.Rad2Deg);
            float trackErr = Mathf.DeltaAngle(trackDeg, desiredTrack);

            int prevIdx = (bestIdx - 2 + n) % n;
            int nextIdx = (bestIdx + 2) % n;
            Vector2 d1 = _orbitSamples[bestIdx] - _orbitSamples[prevIdx];
            Vector2 d2 = _orbitSamples[nextIdx] - _orbitSamples[bestIdx];
            float ds = Mathf.Max(d1.magnitude + d2.magnitude, 25f) * 0.5f;
            Vector2 v1 = d1.normalized;
            Vector2 v2 = d2.normalized;
            float cross = v1.x * v2.y - v1.y * v2.x;
            float turnSign = Mathf.Sign(cross);
            float deltaThetaRad = Vector2.Angle(v1, v2) * Mathf.Deg2Rad;
            float kappa = deltaThetaRad / ds;
            float distanceAtten = Mathf.Clamp01(1.25f - bestDist / Mathf.Max(interceptScale * 1.4f, 900f));
            float feedforwardBank = -turnSign * Mathf.Atan2(ac.speed * ac.speed * kappa, 9.81f) * Mathf.Rad2Deg * 0.88f * distanceAtten;

            _trackIntegral = Mathf.Clamp(_trackIntegral + trackErr * dt * 0.03f, -6f, 6f);
            return Mathf.Clamp(trackErr * 1.15f + _trackIntegral + feedforwardBank, -maxBank, maxBank);
        }

        private float ComputeSmoothRollInput(float desiredBankRightDeg, Vector3 localAngVel)
        {
            float dt = Mathf.Max(Time.fixedDeltaTime, 0.001f);
            float bankErrDeg = desiredBankRightDeg - CurrentBankRightDeg;
            _rollIntegral = Mathf.Clamp(_rollIntegral + bankErrDeg * dt * 0.0012f, -0.14f, 0.14f);
            float rightRollRateDeg = -localAngVel.z * Mathf.Rad2Deg;
            float cmd = Mathf.Clamp(bankErrDeg * 0.024f + _rollIntegral - rightRollRateDeg * 0.0035f, -0.70f, 0.70f);
            _smoothedRollCmd = Mathf.MoveTowards(_smoothedRollCmd, cmd, dt * 2.8f);
            return _smoothedRollCmd;
        }

        private float ComputeSmoothPitchInput(Aircraft ac, Vector3 localAngVel)
        {
            float dt = Mathf.Max(Time.fixedDeltaTime, 0.001f);
            float currentAlt = ac.GlobalPosition().y;
            float speed = Mathf.Max(ac.speed, 20f);
            float maxAoA = Plugin.MaxSafeAoADeg != null ? Plugin.MaxSafeAoADeg.Value : 13.5f;
            AircraftParameters apParams = ac.GetAircraftParameters();
            float stallRef = apParams != null ? Mathf.Max(apParams.landingSpeed, 30f) : 42f;

            Vector3 vel = ac.rb != null ? ac.rb.linearVelocity : ac.transform.forward * speed;
            float horizSpeed = Mathf.Max(new Vector2(vel.x, vel.z).magnitude, 15f);
            float currentGammaDeg = Mathf.Atan2(vel.y, horizSpeed) * Mathf.Rad2Deg;

            float desiredGammaDeg;
            if (ActiveVerticalMode == VerticalMode.TerrainFollow)
            {
                float scanInterval = TfRideCondition == 3 ? 0.07f : (TfRideCondition == 2 ? 0.10f : 0.14f);
                if (Time.unscaledTime - _lastTfScanTime >= scanInterval)
                {
                    _lastTfScanTime = Time.unscaledTime;
                    _rawTfTargetGammaDeg = ScanTerrainFollowGammaDeg(ac, vel, currentAlt);
                }

                bool pullingUp = _rawTfTargetGammaDeg > _smoothedTfGammaDeg;
                float smoothSpeed = TfRideCondition == 1
                    ? (pullingUp ? 5.5f : 1.5f)
                    : (TfRideCondition == 2 ? (pullingUp ? 8.0f : 3.2f) : (pullingUp ? 12.0f : 6.0f));
                _smoothedTfGammaDeg = Mathf.Lerp(_smoothedTfGammaDeg, _rawTfTargetGammaDeg, dt * smoothSpeed);
                desiredGammaDeg = _smoothedTfGammaDeg;
            }
            else
            {
                float altErr = TargetBaroAltMeters - currentAlt;
                float desiredVSpd = Mathf.Clamp(altErr * 0.13f, -20f, 24f);
                float sinGamma = Mathf.Clamp(desiredVSpd / speed, -0.32f, 0.35f);
                desiredGammaDeg = Mathf.Clamp(Mathf.Asin(sinGamma) * Mathf.Rad2Deg, -14f, 16f);
            }

            if (SpeedHoldEnabled && desiredGammaDeg > 0.5f)
            {
                float speedDeficit = TargetSpeedMps - ac.speed;
                float accel = (ac.speed - _prevSpeedMps) / dt;
                if (speedDeficit > 1.5f && (_commandedThrottle > 0.88f || speedDeficit > 6f))
                {
                    float targetCap = Mathf.Clamp(16f - speedDeficit * 0.9f + accel * 1.5f, 0.5f, 18f);
                    _climbSpeedGammaCap = Mathf.MoveTowards(_climbSpeedGammaCap, targetCap, dt * 8f);
                }
                else
                {
                    _climbSpeedGammaCap = Mathf.MoveTowards(_climbSpeedGammaCap, 20f, dt * 5f);
                }
                desiredGammaDeg = Mathf.Min(desiredGammaDeg, _climbSpeedGammaCap);
            }
            else
            {
                _climbSpeedGammaCap = 20f;
            }

            float cosBank = Mathf.Cos(CurrentBankRightDeg * Mathf.Deg2Rad);
            float safeCosBank = Mathf.Clamp(cosBank, 0.34f, 1f);
            float gMaxGammaRate = ((MaxAutopilotG - safeCosBank) * 9.81f / speed) * Mathf.Rad2Deg;
            float gMinGammaRate = ((MinAutopilotG - safeCosBank) * 9.81f / speed) * Mathf.Rad2Deg;
            float deltaGamma = Mathf.Clamp(desiredGammaDeg - currentGammaDeg, gMinGammaRate * 0.55f, gMaxGammaRate * 0.55f);
            desiredGammaDeg = currentGammaDeg + deltaGamma;

            bool lowSpeed = ac.speed < stallRef + 10f;
            bool highAoA = CurrentAoADeg > maxAoA;
            AoAGuardActive = (lowSpeed || highAoA) && desiredGammaDeg > -2f;
            if (AoAGuardActive)
            {
                float excessAoA = Mathf.Max(0f, CurrentAoADeg - maxAoA);
                float stallCap = Mathf.Clamp(-2.5f - excessAoA * 0.9f, -10f, -1.5f);
                desiredGammaDeg = Mathf.Min(desiredGammaDeg, stallCap);
            }

            float bankAuthorityBoost = 1f / Mathf.Clamp(cosBank, 0.45f, 1f);
            float gammaErrDeg = desiredGammaDeg - currentGammaDeg;
            float noseUpRateDeg = -localAngVel.x * Mathf.Rad2Deg;

            float absBankRad = Mathf.Abs(CurrentBankRightDeg) * Mathf.Deg2Rad;
            float turnPitchUpBias = Mathf.Clamp((1f / safeCosBank - 1f) * (9.81f / speed) * 0.22f * Mathf.Sin(absBankRad), 0f, 0.32f);

            float pitchUpDemand = (gammaErrDeg * 0.048f * bankAuthorityBoost) - (noseUpRateDeg * 0.009f) + turnPitchUpBias;
            float rawPitchInput = -pitchUpDemand;

            if (CurrentFeltG > MaxAutopilotG)
            {
                float excessG = CurrentFeltG - MaxAutopilotG;
                rawPitchInput = Mathf.Max(rawPitchInput, excessG * 0.22f);
            }
            else if (CurrentFeltG < MinAutopilotG)
            {
                float deficitG = MinAutopilotG - CurrentFeltG;
                rawPitchInput = Mathf.Min(rawPitchInput, -deficitG * 0.22f);
            }

            rawPitchInput = Mathf.Clamp(rawPitchInput, -0.75f, 0.75f);
            _smoothedPitchCmd = Mathf.MoveTowards(_smoothedPitchCmd, rawPitchInput, dt * 2.6f);
            return _smoothedPitchCmd;
        }

        private float ScanTerrainFollowGammaDeg(Aircraft ac, Vector3 vel, float currentAlt)
        {
            float minLookSec, maxLookSec, maxClimbDeg, maxDescentDeg, directGain, sphereRadius;
            int samples;
            switch (TfRideCondition)
            {
                case 1:
                    minLookSec = 0.4f; maxLookSec = 10.5f; samples = 10; sphereRadius = 35f;
                    maxClimbDeg = 14f; maxDescentDeg = -7.0f; directGain = 0.07f;
                    break;
                case 3:
                    minLookSec = 0.3f; maxLookSec = 3.6f; samples = 8; sphereRadius = 28f;
                    maxClimbDeg = 20f; maxDescentDeg = -13f; directGain = 0.15f;
                    break;
                default:
                    minLookSec = 0.35f; maxLookSec = 6.5f; samples = 9; sphereRadius = 32f;
                    maxClimbDeg = 17f; maxDescentDeg = -10f; directGain = 0.11f;
                    break;
            }

            Vector3 flatTrack = new Vector3(vel.x, 0f, vel.z);
            if (flatTrack.sqrMagnitude < 25f)
            {
                flatTrack = new Vector3(ac.transform.forward.x, 0f, ac.transform.forward.z);
            }
            flatTrack.Normalize();

            float groundSpeed = Mathf.Max(ac.speed, 45f);
            Vector3 acLocalPos = ac.transform.position;
            float seaLocalY = Datum.LocalSeaY;
            int mask = PhysicsLayers.OnlySolid.value | PhysicsLayers.WaterMask.value;

            float immediateErr = TargetTfAltMeters - ac.radarAlt;
            float immediateVSpd = Mathf.Clamp(immediateErr * directGain, -16f, 20f);
            float envelopeGamma = Mathf.Clamp(Mathf.Atan2(immediateVSpd, groundSpeed) * Mathf.Rad2Deg, maxDescentDeg, maxClimbDeg);

            for (int i = 0; i < samples; i++)
            {
                float t = samples > 1 ? (float)i / (samples - 1) : 1f;
                float secAhead = Mathf.Lerp(minLookSec, maxLookSec, t);
                float distAhead = Mathf.Clamp(groundSpeed * secAhead, 60f, 14500f);

                Vector3 probeXZ = acLocalPos + flatTrack * distAhead;
                Vector3 castOrigin = new Vector3(probeXZ.x, Mathf.Max(acLocalPos.y, seaLocalY) + 4500f, probeXZ.z);
                float surfaceLocalY = seaLocalY;

                if (Physics.SphereCast(castOrigin, sphereRadius, Vector3.down, out RaycastHit hit, 9500f, mask, QueryTriggerInteraction.Ignore))
                {
                    surfaceLocalY = Mathf.Max(hit.point.y, seaLocalY);
                }

                float surfaceGlobalY = surfaceLocalY - seaLocalY;
                float requiredAlt = surfaceGlobalY + TargetTfAltMeters;
                float reqGamma = Mathf.Atan2(requiredAlt - currentAlt, distAhead) * Mathf.Rad2Deg;

                if (reqGamma > envelopeGamma)
                {
                    envelopeGamma = reqGamma;
                }
            }

            float sweepDist = Mathf.Clamp(groundSpeed * (TfRideCondition == 1 ? 7.5f : 4.5f), 250f, 9000f);
            if (Physics.SphereCast(acLocalPos, sphereRadius * 0.9f, flatTrack, out RaycastHit fwdHit, sweepDist, mask, QueryTriggerInteraction.Ignore))
            {
                float obstacleGlobalY = fwdHit.point.y - seaLocalY;
                float pullUpAlt = obstacleGlobalY + Mathf.Max(TargetTfAltMeters, 90f);
                float d = Mathf.Max(fwdHit.distance, 60f);
                float fwdGamma = Mathf.Atan2(pullUpAlt - currentAlt, d) * Mathf.Rad2Deg;
                if (fwdGamma > envelopeGamma)
                {
                    envelopeGamma = fwdGamma;
                }
            }

            return Mathf.Clamp(envelopeGamma, maxDescentDeg, maxClimbDeg);
        }

        private void UpdateAutoThrottle(Aircraft ac, ControlInputs inputs)
        {
            float dt = Mathf.Max(Time.fixedDeltaTime, 0.001f);
            float speedErr = TargetSpeedMps - ac.speed;
            float accel = (ac.speed - _prevSpeedMps) / dt;
            _speedIntegral = Mathf.Clamp(_speedIntegral + speedErr * dt * 0.008f, -0.40f, 0.40f);

            float vSpd = ac.rb != null ? ac.rb.linearVelocity.y : 0f;
            float climbFeedforward = Mathf.Clamp(vSpd * 0.014f, -0.15f, 0.28f);

            _commandedThrottle = Mathf.Clamp(0.52f + climbFeedforward + speedErr * 0.024f - accel * 0.030f + _speedIntegral, 0.02f, 1.0f);
            inputs.throttle = _commandedThrottle;
        }

        private static float GetGroundTrackOrHeadingDeg(Aircraft ac)
        {
            if (ac.rb != null)
            {
                Vector3 v = ac.rb.linearVelocity;
                if (v.x * v.x + v.z * v.z > 400f)
                {
                    return NormalizeHeading(Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg);
                }
            }
            return NormalizeHeading(ac.transform.eulerAngles.y);
        }

        private static float GetExactBankAngleRightDeg(Aircraft ac)
        {
            float upDotRight = Vector3.Dot(Vector3.up, ac.transform.right);
            float upDotUp = Vector3.Dot(Vector3.up, ac.transform.up);
            return Mathf.Atan2(-upDotRight, upDotUp) * Mathf.Rad2Deg;
        }

        private static float MeasureCockpitAoADeg(Aircraft ac)
        {
            if (ac.cockpit != null && ac.cockpit.rb != null)
            {
                if (ac.speed < 10f) return 0f;
                Vector3 localVel = ac.cockpit.transform.InverseTransformDirection(ac.cockpit.rb.linearVelocity);
                return Mathf.Atan2(localVel.y, Mathf.Max(0.1f, localVel.z)) * -57.29578f;
            }

            Vector3 vel = ac.rb != null ? ac.rb.linearVelocity : Vector3.zero;
            if (vel.sqrMagnitude < 100f) return 0f;
            Vector3 lv = ac.transform.InverseTransformDirection(vel);
            return Mathf.Atan2(lv.y, Mathf.Max(0.1f, lv.z)) * -57.29578f;
        }

        public static float NormalizeHeading(float deg)
        {
            deg %= 360f;
            return deg < 0f ? deg + 360f : deg;
        }

        public static float MetersToDisplayAltitude(float meters) =>
            PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Metric ? meters : meters * 3.28084f;

        public static float DisplayAltitudeToMeters(float displayVal) =>
            PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Metric ? displayVal : displayVal / 3.28084f;

        public static float MpsToDisplaySpeed(float mps) =>
            PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Metric ? mps * 3.6f : mps * 1.94384f;

        public static float DisplaySpeedToMps(float displayVal) =>
            PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Metric ? displayVal / 3.6f : displayVal / 1.94384f;

        public static float MetersToDisplayDistance(float meters) =>
            PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Metric ? meters / 1000f : meters * 0.000539957f;

        public static float DisplayDistanceToMeters(float displayVal) =>
            PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Metric ? displayVal * 1000f : displayVal / 0.000539957f;

        public static string DistanceUnitLabel() =>
            PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Metric ? "km" : "nm";

        public static string FormatAltitudeNumberOnly(float meters) =>
            $"{MetersToDisplayAltitude(meters):F0}";

        public static string FormatSpeedNumberOnly(float mps) =>
            $"{MpsToDisplaySpeed(mps):F0}";

        public static string FormatAltitudeWithUnit(float meters) =>
            PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Metric ? $"{meters:F0}m" : $"{meters * 3.28084f:F0}ft";

        public static string FormatSpeedWithUnit(float mps) =>
            PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Metric ? $"{mps * 3.6f:F0}km/h" : $"{mps * 1.94384f:F0}kt";
    }
}
