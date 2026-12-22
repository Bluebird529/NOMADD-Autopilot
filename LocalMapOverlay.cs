using System.Collections.Generic;
using NuclearOption.UIStyleSystem;
using UnityEngine;
using UnityEngine.UI;

namespace NOMADD.Autopilot
{
    [DefaultExecutionOrder(20)]
    public class LocalMapOverlay : MonoBehaviour
    {
        private class MapVectorGraphic : MaskableGraphic
        {
            public struct Segment
            {
                public Vector2 A;
                public Vector2 B;
                public float HalfWidth;
                public Color32 Color;
            }

            public readonly List<Segment> Segments = new List<Segment>(360);

            protected override void OnPopulateMesh(VertexHelper vh)
            {
                vh.Clear();
                int count = Segments.Count;
                for (int i = 0; i < count; i++)
                {
                    Segment seg = Segments[i];
                    Vector2 d = seg.B - seg.A;
                    float len = d.magnitude;
                    if (len < 0.0001f) continue;

                    Vector2 n = new Vector2(-d.y / len, d.x / len) * seg.HalfWidth;
                    int idx = vh.currentVertCount;

                    vh.AddVert(new Vector3(seg.A.x - n.x, seg.A.y - n.y, 0f), seg.Color, Vector2.zero);
                    vh.AddVert(new Vector3(seg.A.x + n.x, seg.A.y + n.y, 0f), seg.Color, Vector2.zero);
                    vh.AddVert(new Vector3(seg.B.x + n.x, seg.B.y + n.y, 0f), seg.Color, Vector2.zero);
                    vh.AddVert(new Vector3(seg.B.x - n.x, seg.B.y - n.y, 0f), seg.Color, Vector2.zero);

                    vh.AddTriangle(idx, idx + 1, idx + 2);
                    vh.AddTriangle(idx, idx + 2, idx + 3);
                }
            }
        }

        private AutopilotController _ap;
        private MapVectorGraphic _vectorGraphic;
        private readonly List<Vector2> _patternPoints = new List<Vector2>(112);

        public void Initialize(AutopilotController controller)
        {
            _ap = controller;
        }

        private void LateUpdate()
        {
            DynamicMap map = SceneSingleton<DynamicMap>.i;
            if (_ap == null || map == null || map.iconLayer == null || map.mapImage == null)
            {
                return;
            }

            EnsureMapGraphicAttached(map);

            if (Plugin.DrawLocalMapOverlay != null && !Plugin.DrawLocalMapOverlay.Value)
            {
                ClearGraphic();
                return;
            }

            if (!_ap.HasWaypoint || !_ap.TryGetValidLocalAircraft(out Aircraft ac))
            {
                ClearGraphic();
                return;
            }

            Build2DMapGeometry(map, ac);
        }

        private void EnsureMapGraphicAttached(DynamicMap map)
        {
            if (_vectorGraphic != null && _vectorGraphic.transform.parent == map.iconLayer.transform)
                return;

            if (_vectorGraphic != null)
            {
                Destroy(_vectorGraphic.gameObject);
            }

            GameObject go = new GameObject("NOMADD_MapVectorOverlay", typeof(RectTransform), typeof(MapVectorGraphic));
            go.transform.SetParent(map.iconLayer.transform, false);
            go.transform.SetAsFirstSibling();

            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            rt.localPosition = Vector3.zero;
            rt.localRotation = Quaternion.identity;
            rt.localScale = Vector3.one;
            rt.sizeDelta = new Vector2(10000f, 10000f);

            _vectorGraphic = go.GetComponent<MapVectorGraphic>();
            _vectorGraphic.raycastTarget = false;
            _vectorGraphic.maskable = true;
        }

        private void Build2DMapGeometry(DynamicMap map, Aircraft ac)
        {
            if (_vectorGraphic == null) return;
            _vectorGraphic.Segments.Clear();

            float factor = map.mapDisplayFactor;
            float invScale = 1f / Mathf.Max(map.mapImage.transform.localScale.x, 0.01f);
            float lineHalfW = 1.40f * invScale;

            Color baseColor = ThemeManager.Active != null
                ? ThemeManager.Active.ColorTheme.AllClear
                : new Color(0.25f, 1f, 0.55f, 1f);

            bool isWptTransit = _ap.ActiveLateralMode == LateralMode.WaypointNav;
            bool isOrbitHold = _ap.ActiveLateralMode == LateralMode.OrbitHold;
            bool showOrbit = isOrbitHold || (!isWptTransit && _ap.ActiveLateralMode == LateralMode.None && DynamicMap.mapMaximized);

            Color32 activeCol = baseColor.WithAlpha((isWptTransit || isOrbitHold) ? 0.90f : 0.55f);
            Color32 ringCol = baseColor.WithAlpha(isOrbitHold ? 0.92f : 0.55f);

            GlobalPosition acGp = ac.GlobalPosition();
            GlobalPosition wpGp = _ap.WaypointPosition;

            Vector2 acPos = new Vector2(acGp.x * factor, acGp.z * factor);
            Vector2 wpPos = new Vector2(wpGp.x * factor, wpGp.z * factor);

            // 1. Route line from aircraft to waypoint (during WPT transit or idle preview)
            if (!isOrbitHold && (wpPos - acPos).sqrMagnitude > 0.25f)
            {
                _vectorGraphic.Segments.Add(new MapVectorGraphic.Segment
                {
                    A = acPos,
                    B = wpPos,
                    HalfWidth = lineHalfW,
                    Color = activeCol
                });
            }

            // 2. Waypoint / orbit center marker: distinct open diamond when Figure 8 crosses through center
            if (showOrbit && _ap.SelectedOrbitPattern == OrbitPattern.Figure8)
            {
                float dArm = 7.0f * invScale;
                Vector2 top = wpPos + new Vector2(0f, dArm);
                Vector2 right = wpPos + new Vector2(dArm, 0f);
                Vector2 bot = wpPos + new Vector2(0f, -dArm);
                Vector2 left = wpPos + new Vector2(-dArm, 0f);
                _vectorGraphic.Segments.Add(new MapVectorGraphic.Segment { A = top, B = right, HalfWidth = lineHalfW, Color = activeCol });
                _vectorGraphic.Segments.Add(new MapVectorGraphic.Segment { A = right, B = bot, HalfWidth = lineHalfW, Color = activeCol });
                _vectorGraphic.Segments.Add(new MapVectorGraphic.Segment { A = bot, B = left, HalfWidth = lineHalfW, Color = activeCol });
                _vectorGraphic.Segments.Add(new MapVectorGraphic.Segment { A = left, B = top, HalfWidth = lineHalfW, Color = activeCol });
            }
            else
            {
                float crossArm = 5.8f * invScale;
                _vectorGraphic.Segments.Add(new MapVectorGraphic.Segment
                {
                    A = wpPos + new Vector2(-crossArm, 0f),
                    B = wpPos + new Vector2(crossArm, 0f),
                    HalfWidth = lineHalfW,
                    Color = activeCol
                });
                _vectorGraphic.Segments.Add(new MapVectorGraphic.Segment
                {
                    A = wpPos + new Vector2(0f, -crossArm),
                    B = wpPos + new Vector2(0f, crossArm),
                    HalfWidth = lineHalfW,
                    Color = activeCol
                });
            }

            // 3. Hide orbit ring while flying straight to a waypoint (WPT); show in ORB mode (and idle map preview)
            if (showOrbit)
            {
                AutopilotController.SampleOrbitPatternLocal(
                    _ap.SelectedOrbitPattern,
                    _ap.OrbitTurnRight,
                    _ap.OrbitRadiusMeters,
                    _ap.OrbitWidthMeters,
                    _ap.OrbitHeightMeters,
                    _ap.OrbitOrientationDeg,
                    96,
                    _patternPoints);

                int n = _patternPoints.Count;
                for (int i = 0; i < n; i++)
                {
                    Vector2 p0 = wpPos + _patternPoints[i] * factor;
                    Vector2 p1 = wpPos + _patternPoints[(i + 1) % n] * factor;
                    _vectorGraphic.Segments.Add(new MapVectorGraphic.Segment
                    {
                        A = p0,
                        B = p1,
                        HalfWidth = lineHalfW * 0.94f,
                        Color = ringCol
                    });
                }

                // Crisp directional chevrons placed on straightaways for Racetrack, quarter-arcs for Circle, and outer lobes for Figure 8
                if (n >= 16)
                {
                    float chevSize = 7.2f * invScale;
                    int[] indices;
                    if (_ap.SelectedOrbitPattern == OrbitPattern.Racetrack)
                    {
                        int straightPts = Mathf.Max(4, 96 / 6);
                        int arcPts = Mathf.Max(12, (96 - straightPts * 2) / 2);
                        indices = new[]
                        {
                            (straightPts / 2) % n,
                            (straightPts + arcPts + straightPts / 2) % n
                        };
                    }
                    else if (_ap.SelectedOrbitPattern == OrbitPattern.Figure8)
                    {
                        indices = new[] { n / 8, (n * 5) / 8 };
                    }
                    else
                    {
                        indices = new[] { n / 4, (n * 3) / 4 };
                    }

                    for (int k = 0; k < indices.Length; k++)
                    {
                        int idx = indices[k];
                        Vector2 tip = wpPos + _patternPoints[idx] * factor;
                        Vector2 prev = wpPos + _patternPoints[(idx - 2 + n) % n] * factor;
                        Vector2 next = wpPos + _patternPoints[(idx + 2) % n] * factor;
                        Vector2 d = next - prev;
                        if (d.sqrMagnitude < 0.0001f) continue;
                        Vector2 dir = d.normalized;
                        Vector2 perp = new Vector2(-dir.y, dir.x);
                        Vector2 arrowTip = tip + dir * (chevSize * 0.35f);
                        Vector2 wingA = arrowTip - dir * chevSize + perp * (chevSize * 0.68f);
                        Vector2 wingB = arrowTip - dir * chevSize - perp * (chevSize * 0.68f);
                        _vectorGraphic.Segments.Add(new MapVectorGraphic.Segment { A = wingA, B = arrowTip, HalfWidth = lineHalfW * 1.05f, Color = ringCol });
                        _vectorGraphic.Segments.Add(new MapVectorGraphic.Segment { A = wingB, B = arrowTip, HalfWidth = lineHalfW * 1.05f, Color = ringCol });
                    }
                }
            }

            _vectorGraphic.SetVerticesDirty();
        }

        private void ClearGraphic()
        {
            if (_vectorGraphic == null || _vectorGraphic.Segments.Count == 0) return;
            _vectorGraphic.Segments.Clear();
            _vectorGraphic.SetVerticesDirty();
        }
    }
}
