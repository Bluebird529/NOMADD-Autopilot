using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using NuclearOption.PhysicalHUD;
using TMPro;
using UnityEngine;

namespace NOMADD.Autopilot
{
    [DefaultExecutionOrder(25)]
    public class HudApReadout : MonoBehaviour
    {
        private class HudTextSet
        {
            public MonoBehaviour SpeedOwner;
            public MonoBehaviour AltOwner;
            public MonoBehaviour ClimbOwner;

            public TMP_Text SourceSpeed;
            public TMP_Text SourceAbsAlt;
            public TMP_Text SourceRadarAlt;
            public TMP_Text SourceClimb;

            public TMP_Text SpdBracket;
            public TMP_Text AltBracket;
            public TMP_Text ApStatus;

            public string LastStatusText = string.Empty;
            public string LastSpdText = string.Empty;
            public string LastAltText = string.Empty;

            public bool IsValid =>
                SpeedOwner != null && AltOwner != null &&
                SourceSpeed != null && SourceAbsAlt != null && SourceRadarAlt != null &&
                SpdBracket != null && AltBracket != null && ApStatus != null;

            public void SetVisible(bool showStatus, bool showSpd, bool showAlt)
            {
                if (ApStatus != null && ApStatus.gameObject.activeSelf != showStatus)
                    ApStatus.gameObject.SetActive(showStatus);
                if (SpdBracket != null && SpdBracket.gameObject.activeSelf != showSpd)
                    SpdBracket.gameObject.SetActive(showSpd);
                if (AltBracket != null && AltBracket.gameObject.activeSelf != showAlt)
                    AltBracket.gameObject.SetActive(showAlt);
            }

            public void DestroyClones()
            {
                if (SpdBracket != null) Destroy(SpdBracket.gameObject);
                if (AltBracket != null) Destroy(AltBracket.gameObject);
                if (ApStatus != null) Destroy(ApStatus.gameObject);
            }
        }

        private static readonly FieldInfo PhysSpdField = AccessTools.Field(typeof(PhysicalSpeedGauge), "airspeedDisplay");
        private static readonly FieldInfo PhysAbsAltField = AccessTools.Field(typeof(PhysicalAltitudeGauge), "absAltDisplay");
        private static readonly FieldInfo PhysRadAltField = AccessTools.Field(typeof(PhysicalAltitudeGauge), "radarAltDisplay");
        private static readonly FieldInfo PhysClimbField = AccessTools.Field(typeof(PhysicalClimbrateGauge), "climbRateDisplay");

        private static readonly FieldInfo LegSpdField = AccessTools.Field(typeof(SpeedGauge), "airspeedDisplay");
        private static readonly FieldInfo LegAbsAltField = AccessTools.Field(typeof(Altitude), "absAlt");
        private static readonly FieldInfo LegRadAltField = AccessTools.Field(typeof(Altitude), "radarAlt");
        private static readonly FieldInfo LegClimbField = AccessTools.Field(typeof(Climbrate), "climbRate");

        private AutopilotController _ap;
        private HudTextSet _physicalSet;
        private HudTextSet _legacySet;
        private float _cycleTimer;
        private int _cycleIndex;

        public void Initialize(AutopilotController controller)
        {
            _ap = controller;
        }

        private void LateUpdate()
        {
            if (_ap == null) return;

            List<string> codes = _ap.GetActiveHudModeCodes();
            if (codes.Count > 1)
            {
                _cycleTimer += Time.unscaledDeltaTime;
                if (_cycleTimer >= 2.0f)
                {
                    _cycleTimer = 0f;
                    _cycleIndex = (_cycleIndex + 1) % codes.Count;
                }
            }
            else
            {
                _cycleIndex = 0;
                _cycleTimer = 0f;
            }

            bool allowHud = Plugin.ShowHudReadouts != null && Plugin.ShowHudReadouts.Value &&
                            !DynamicMap.mapMaximized && _ap.TryGetValidLocalAircraft(out _);

            if (!allowHud)
            {
                _physicalSet?.SetVisible(false, false, false);
                _legacySet?.SetVisible(false, false, false);
                return;
            }

            string statusCode = codes[_cycleIndex % codes.Count];
            if (_ap.AoAGuardActive) statusCode += " AOA";

            bool isPhysical3D = SceneSingleton<HUDModeManager>.i == null || SceneSingleton<HUDModeManager>.i.IsPhysical3D;
            if (isPhysical3D)
            {
                _legacySet?.SetVisible(false, false, false);
                EnsurePhysicalBinding();
                if (_physicalSet != null && _physicalSet.IsValid)
                {
                    UpdateHudSet(_physicalSet, statusCode);
                }
            }
            else
            {
                _physicalSet?.SetVisible(false, false, false);
                EnsureLegacyBinding();
                if (_legacySet != null && _legacySet.IsValid)
                {
                    UpdateHudSet(_legacySet, statusCode);
                }
            }
        }

        private void UpdateHudSet(HudTextSet set, string statusCode)
        {
            bool showSpd = _ap.SpeedHoldEnabled;
            bool showAlt = _ap.ActiveVerticalMode != VerticalMode.None;
            bool isTf = _ap.ActiveVerticalMode == VerticalMode.TerrainFollow;

            Color hudColor = set.SourceAbsAlt.color;
            if (hudColor.a < 0.1f) hudColor.a = 1f;

            set.ApStatus.gameObject.SetActive(true);
            set.ApStatus.enabled = true;
            set.ApStatus.fontSize = set.SourceAbsAlt.fontSize;
            set.ApStatus.color = hudColor;
            if (set.LastStatusText != statusCode)
            {
                set.LastStatusText = statusCode;
                set.ApStatus.text = statusCode;
                set.ApStatus.ForceMeshUpdate();
            }
            PositionStatusAboveRightStack(set);

            if (showSpd)
            {
                string spdStr = $"({AutopilotController.FormatSpeedNumberOnly(_ap.TargetSpeedMps)})";
                set.SpdBracket.gameObject.SetActive(true);
                set.SpdBracket.enabled = true;
                set.SpdBracket.fontSize = set.SourceSpeed.fontSize;
                set.SpdBracket.color = hudColor;
                if (set.LastSpdText != spdStr)
                {
                    set.LastSpdText = spdStr;
                    set.SpdBracket.text = spdStr;
                    set.SpdBracket.ForceMeshUpdate();
                }
                PositionBracketBeside(set.SourceSpeed, set.SpdBracket, placeOnLeft: true, gapFactor: 0.40f);
            }
            else if (set.SpdBracket.gameObject.activeSelf)
            {
                set.SpdBracket.gameObject.SetActive(false);
            }

            if (showAlt)
            {
                float targetMeters = isTf ? _ap.TargetTfAltMeters : _ap.TargetBaroAltMeters;
                string altStr = $"({AutopilotController.FormatAltitudeNumberOnly(targetMeters)})";
                TMP_Text anchor = isTf ? set.SourceRadarAlt : set.SourceAbsAlt;

                set.AltBracket.gameObject.SetActive(true);
                set.AltBracket.enabled = true;
                set.AltBracket.fontSize = anchor.fontSize;
                set.AltBracket.color = hudColor;
                if (set.LastAltText != altStr)
                {
                    set.LastAltText = altStr;
                    set.AltBracket.text = altStr;
                    set.AltBracket.ForceMeshUpdate();
                }
                PositionBracketBeside(anchor, set.AltBracket, placeOnLeft: false, gapFactor: isTf ? 0.11f : 0.25f);
            }
            else if (set.AltBracket.gameObject.activeSelf)
            {
                set.AltBracket.gameObject.SetActive(false);
            }
        }

        private static void PositionBracketBeside(TMP_Text source, TMP_Text bracket, bool placeOnLeft, float gapFactor)
        {
            if (source == null || bracket == null) return;

            Bounds sb = source.textBounds;
            if (sb.size.x < 0.001f && !string.IsNullOrEmpty(source.text))
            {
                source.ForceMeshUpdate();
                sb = source.textBounds;
            }

            Bounds bb = bracket.textBounds;
            if (bb.size.x < 0.001f && !string.IsNullOrEmpty(bracket.text))
            {
                bracket.ForceMeshUpdate();
                bb = bracket.textBounds;
            }

            Vector3 srcPos = source.transform.localPosition;
            float sx = Mathf.Max(Mathf.Abs(source.transform.localScale.x), 0.0001f);
            float lineH = sb.size.y > 0.001f ? sb.size.y : (bb.size.y > 0.001f ? bb.size.y : 1.8f);
            float gap = lineH * gapFactor;

            float targetX;
            if (placeOnLeft)
            {
                targetX = srcPos.x + (sb.min.x - gap - bb.max.x) * sx;
            }
            else
            {
                targetX = srcPos.x + (sb.max.x + gap - bb.min.x) * sx;
            }

            bracket.transform.localPosition = new Vector3(targetX, srcPos.y, srcPos.z);
            bracket.transform.localRotation = source.transform.localRotation;
            bracket.transform.localScale = source.transform.localScale;
        }

        private static void PositionStatusAboveRightStack(HudTextSet set)
        {
            TMP_Text topAnchor = set.SourceClimb != null ? set.SourceClimb : set.SourceAbsAlt;
            Transform parent = set.ApStatus.transform.parent;
            if (topAnchor == null || parent == null) return;

            Bounds absB = set.SourceAbsAlt.textBounds;
            if (absB.size.x < 0.001f && !string.IsNullOrEmpty(set.SourceAbsAlt.text))
            {
                set.SourceAbsAlt.ForceMeshUpdate();
                absB = set.SourceAbsAlt.textBounds;
            }

            Bounds stB = set.ApStatus.textBounds;
            if (stB.size.x < 0.001f && !string.IsNullOrEmpty(set.ApStatus.text))
            {
                set.ApStatus.ForceMeshUpdate();
                stB = set.ApStatus.textBounds;
            }

            Vector3 absInParent = parent.InverseTransformPoint(set.SourceAbsAlt.transform.position);
            Vector3 radInParent = parent.InverseTransformPoint(set.SourceRadarAlt.transform.position);
            float lineStepY = Mathf.Abs(absInParent.y - radInParent.y);
            if (lineStepY < 0.001f)
            {
                lineStepY = Mathf.Max(absB.size.y * 1.35f, 2.0f);
            }

            Vector3 absLeftWorld = set.SourceAbsAlt.transform.TransformPoint(new Vector3(absB.min.x, 0f, 0f));
            Vector3 absLeftInParent = parent.InverseTransformPoint(absLeftWorld);

            Vector3 topInParent = parent.InverseTransformPoint(topAnchor.transform.position);
            float sx = Mathf.Max(Mathf.Abs(topAnchor.transform.localScale.x), 0.0001f);

            float posX = absLeftInParent.x - stB.min.x * sx;
            float posY = topInParent.y + lineStepY * 1.05f;

            set.ApStatus.transform.localPosition = new Vector3(posX, posY, topInParent.z);
            set.ApStatus.transform.localRotation = topAnchor.transform.localRotation;
            set.ApStatus.transform.localScale = topAnchor.transform.localScale;
        }

        private void EnsurePhysicalBinding()
        {
            if (_physicalSet != null && _physicalSet.IsValid) return;

            PhysicalHUDAppManager mgr = SceneSingleton<PhysicalHUDAppManager>.i;
            if (mgr == null) return;

            PhysicalSpeedGauge spdApp = mgr.GetComponentInChildren<PhysicalSpeedGauge>(true);
            PhysicalAltitudeGauge altApp = mgr.GetComponentInChildren<PhysicalAltitudeGauge>(true);
            PhysicalClimbrateGauge clmApp = mgr.GetComponentInChildren<PhysicalClimbrateGauge>(true);
            if (spdApp == null || altApp == null) return;

            TMP_Text srcSpd = PhysSpdField?.GetValue(spdApp) as TMP_Text;
            TMP_Text srcAbs = PhysAbsAltField?.GetValue(altApp) as TMP_Text;
            TMP_Text srcRad = PhysRadAltField?.GetValue(altApp) as TMP_Text;
            TMP_Text srcClm = clmApp != null ? PhysClimbField?.GetValue(clmApp) as TMP_Text : null;
            if (srcSpd == null || srcAbs == null || srcRad == null) return;

            _physicalSet?.DestroyClones();
            _physicalSet = BuildTextSet(spdApp, altApp, clmApp, srcSpd, srcAbs, srcRad, srcClm);
            Plugin.Log?.LogInfo("[HUD] Bound native 3D PhysicalHUD autopilot readouts.");
        }

        private void EnsureLegacyBinding()
        {
            if (_legacySet != null && _legacySet.IsValid) return;

            HUDAppManager mgr = SceneSingleton<HUDAppManager>.i;
            if (mgr == null) return;

            SpeedGauge spdApp = mgr.GetComponentInChildren<SpeedGauge>(true);
            Altitude altApp = mgr.GetComponentInChildren<Altitude>(true);
            Climbrate clmApp = mgr.GetComponentInChildren<Climbrate>(true);
            if (spdApp == null || altApp == null) return;

            TMP_Text srcSpd = LegSpdField?.GetValue(spdApp) as TMP_Text;
            TMP_Text srcAbs = LegAbsAltField?.GetValue(altApp) as TMP_Text;
            TMP_Text srcRad = LegRadAltField?.GetValue(altApp) as TMP_Text;
            TMP_Text srcClm = clmApp != null ? LegClimbField?.GetValue(clmApp) as TMP_Text : null;
            if (srcSpd == null || srcAbs == null || srcRad == null) return;

            _legacySet?.DestroyClones();
            _legacySet = BuildTextSet(spdApp, altApp, clmApp, srcSpd, srcAbs, srcRad, srcClm);
            Plugin.Log?.LogInfo("[HUD] Bound Legacy 2D Canvas autopilot readouts.");
        }

        private static HudTextSet BuildTextSet(
            MonoBehaviour spdOwner,
            MonoBehaviour altOwner,
            MonoBehaviour clmOwner,
            TMP_Text srcSpd,
            TMP_Text srcAbs,
            TMP_Text srcRad,
            TMP_Text srcClm)
        {
            var set = new HudTextSet
            {
                SpeedOwner = spdOwner,
                AltOwner = altOwner,
                ClimbOwner = clmOwner,
                SourceSpeed = srcSpd,
                SourceAbsAlt = srcAbs,
                SourceRadarAlt = srcRad,
                SourceClimb = srcClm
            };

            set.SpdBracket = CloneHudText(srcAbs, srcSpd.transform.parent, "NOMADD_HUD_SpdBracket");
            set.AltBracket = CloneHudText(srcAbs, srcAbs.transform.parent, "NOMADD_HUD_AltBracket");

            Transform statusParent = srcClm != null ? srcClm.transform.parent : srcAbs.transform.parent;
            set.ApStatus = CloneHudText(srcAbs, statusParent, "NOMADD_HUD_ApStatus");

            return set;
        }

        private static TMP_Text CloneHudText(TMP_Text template, Transform targetParent, string name)
        {
            GameObject go = Instantiate(template.gameObject, targetParent, false);
            go.name = name;
            go.layer = template.gameObject.layer;

            TMP_Text tmp = go.GetComponent<TMP_Text>();
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.richText = false;
            tmp.raycastTarget = false;
            tmp.text = string.Empty;
            go.SetActive(false);
            return tmp;
        }
    }
}
