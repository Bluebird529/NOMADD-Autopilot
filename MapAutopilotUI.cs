using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using NuclearOption.UIStyleSystem;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace NOMADD.Autopilot
{
    public class MapAutopilotUI : MonoBehaviour
    {
        private class PanelVisibilityHook : MonoBehaviour
        {
            public Action OnShown;
            public Action OnHidden;

            private void OnEnable() => OnShown?.Invoke();
            private void OnDisable() => OnHidden?.Invoke();
        }

        private class HollowBorderBox : MonoBehaviour
        {
            public Image Top;
            public Image Bottom;
            public Image Left;
            public Image Right;

            public void SetColor(Color col)
            {
                if (Top != null) Top.color = col;
                if (Bottom != null) Bottom.color = col;
                if (Left != null) Left.color = col;
                if (Right != null) Right.color = col;
            }
        }

        private static readonly FieldInfo LeftButtonsField = AccessTools.Field(typeof(VirtualMFD), "leftButtons");
        private static readonly FieldInfo LeftScreensField = AccessTools.Field(typeof(VirtualMFD), "leftScreens");

        public static bool IsPointerOverPanel { get; private set; }
        public static bool IsTypingInInputField { get; private set; }

        private AutopilotController _ap;
        private CautionSystem _cautions;

        private VirtualMFD _boundMfd;
        private Button _apBezelButton;
        private MFDScreen _apMfdScreen;
        private RectTransform _panelRect;
        private bool _wasMapMaximized;

        private TMP_InputField _altField;
        private TMP_InputField _tfField;
        private TMP_InputField _spdField;
        private TMP_InputField _hdgField;
        private TMP_InputField _radiusField;
        private TMP_InputField _widthField;
        private TMP_InputField _heightField;
        private TMP_InputField _axisField;

        private GameObject _radiusRow;
        private GameObject _widthRow;
        private GameObject _heightRow;
        private GameObject _axisRow;

        private TMP_Dropdown _orbitDropdown;
        private HollowBorderBox _orbitDropdownBorder;
        private TextMeshProUGUI _titleText;
        private HollowBorderBox _outerBorderBox;
        private Image _dividerLine;
        private TextMeshProUGUI _bankValueText;
        private TextMeshProUGUI _statusFooterText;

        private Button _btnAlt, _btnTf, _btnSpd;
        private Button _btnLvl, _btnHdg, _btnWpt, _btnOrb;
        private Button _btnTf1, _btnTf2, _btnTf3;
        private Button _btnTurnDir, _btnSetPt, _btnOrbHere, _btnClrPt, _btnDisc;
        private Button _btnBankMinus, _btnBankPlus;

        private readonly List<TMP_InputField> _allInputs = new List<TMP_InputField>(8);
        private bool _suppressEndEditRestore;

        private const float LabelColWidth = 116f;
        private const float BorderThickness = 1.5f;

        public void Initialize(AutopilotController controller, CautionSystem cautions)
        {
            _ap = controller;
            _cautions = cautions;
            _ap.OnStateChanged += RefreshVisualState;
            ThemeManager.ThemeGroupChanged.AddListener(this, RefreshVisualState);
        }

        private void OnDestroy()
        {
            if (_ap != null) _ap.OnStateChanged -= RefreshVisualState;
            ThemeManager.ThemeGroupChanged.RemoveListener(this);
            IsPointerOverPanel = false;
            IsTypingInInputField = false;
        }

        private void Update()
        {
            bool mapOpen = DynamicMap.mapMaximized;

            if (_wasMapMaximized && !mapOpen)
            {
                IsPointerOverPanel = false;
                IsTypingInInputField = false;
                _ap?.ResetUnengagedStagedValuesOnMapClose();
            }
            _wasMapMaximized = mapOpen;

            if (!mapOpen)
            {
                IsPointerOverPanel = false;
                IsTypingInInputField = false;
                return;
            }

            if (_boundMfd == null || _apMfdScreen == null)
            {
                DynamicMap map = SceneSingleton<DynamicMap>.i;
                VirtualMFD mfd = map != null && map.maximizedMapCanvas != null
                    ? map.maximizedMapCanvas.GetComponentInChildren<VirtualMFD>(true)
                    : null;
                if (mfd == null)
                {
                    mfd = FindFirstObjectByType<VirtualMFD>(FindObjectsInactive.Include);
                }
                if (mfd != null)
                {
                    RegisterWithVirtualMfd(mfd);
                }
            }

            bool anyFocused = false;
            for (int i = 0; i < _allInputs.Count; i++)
            {
                if (_allInputs[i] != null && _allInputs[i].isFocused)
                {
                    anyFocused = true;
                    break;
                }
            }
            IsTypingInInputField = anyFocused;

            if (_apMfdScreen != null && _apMfdScreen.isActive && _panelRect != null && _panelRect.gameObject.activeInHierarchy)
            {
                IsPointerOverPanel = RectTransformUtility.RectangleContainsScreenPoint(_panelRect, Input.mousePosition, null);
                UpdateLiveTelemetryFooter();
            }
            else
            {
                IsPointerOverPanel = false;
            }

            if (!IsTypingInInputField &&
                Plugin.ToggleMenuKey != null &&
                Plugin.ToggleMenuKey.Value != KeyCode.None &&
                Input.GetKeyDown(Plugin.ToggleMenuKey.Value) &&
                _boundMfd != null && _apBezelButton != null)
            {
                _boundMfd.PressLeftButton(_apBezelButton);
            }
        }

        public void RegisterWithVirtualMfd(VirtualMFD mfd)
        {
            if (mfd == null) return;
            if (_boundMfd == mfd && _apMfdScreen != null) return;

            var leftButtons = LeftButtonsField?.GetValue(mfd) as List<Button>;
            var leftScreens = LeftScreensField?.GetValue(mfd) as List<MFDScreen>;
            if (leftButtons == null || leftScreens == null || leftButtons.Count < 4) return;

            MFDScreen templateScreen = null;
            int templateIdx = -1;
            if (leftScreens.Count > 1 && leftScreens[1] != null)
            {
                templateScreen = leftScreens[1];
                templateIdx = 1;
            }
            else
            {
                for (int i = 0; i < leftScreens.Count; i++)
                {
                    if (leftScreens[i] != null)
                    {
                        templateScreen = leftScreens[i];
                        templateIdx = i;
                        break;
                    }
                }
            }
            if (templateScreen == null || templateScreen.displayPanel == null) return;

            Button slot4Btn = leftButtons[3];
            if (slot4Btn == null) return;

            ResolveBezelButtonParts(slot4Btn, templateIdx >= 0 ? leftButtons[templateIdx] : null, templateScreen,
                out TextMeshProUGUI slotLabel, out Image slotHighlight);

            MFDScreen apScreen = BuildNativeApMfdScreen(templateScreen, slotLabel, slotHighlight);

            while (leftScreens.Count <= 3) leftScreens.Add(null);
            leftScreens[3] = apScreen;

            apScreen.Setup(mfd, "AP");
            slot4Btn.enabled = true;
            slot4Btn.interactable = true;

            slot4Btn.onClick.RemoveAllListeners();
            if (slot4Btn.onClick.GetPersistentEventCount() == 0)
            {
                slot4Btn.onClick.AddListener(() => mfd.PressLeftButton(slot4Btn));
            }

            Vector3 hidePos = Screen.width * Vector3.right;
            apScreen.CloseScreen(-hidePos);

            _boundMfd = mfd;
            _apBezelButton = slot4Btn;
            _apMfdScreen = apScreen;

            Plugin.Log?.LogInfo("[UI] Registered native 'AP' MFDScreen in VirtualMFD left slot 4.");
        }

        private static void ResolveBezelButtonParts(
            Button slotBtn,
            Button templateBtn,
            MFDScreen templateScreen,
            out TextMeshProUGUI outLabel,
            out Image outHighlight)
        {
            outLabel = slotBtn.GetComponentInChildren<TextMeshProUGUI>(true);
            outHighlight = null;

            if (templateBtn != null && templateScreen.highlight != null)
            {
                if (templateScreen.highlight.transform == templateBtn.transform)
                {
                    outHighlight = slotBtn.GetComponent<Image>();
                }
                else
                {
                    Transform tChild = templateScreen.highlight.transform;
                    int siblingIdx = tChild.GetSiblingIndex();
                    if (tChild.parent == templateBtn.transform && siblingIdx < slotBtn.transform.childCount)
                    {
                        outHighlight = slotBtn.transform.GetChild(siblingIdx).GetComponent<Image>();
                    }
                }
            }

            if (outHighlight == null)
            {
                Image btnRootImg = slotBtn.GetComponent<Image>();
                Image[] imgs = slotBtn.GetComponentsInChildren<Image>(true);
                for (int i = 0; i < imgs.Length; i++)
                {
                    if (imgs[i] != btnRootImg)
                    {
                        outHighlight = imgs[i];
                        break;
                    }
                }
            }

            if (outHighlight == null)
            {
                GameObject hlGo = new GameObject("AP_HighlightBorder", typeof(RectTransform));
                hlGo.transform.SetParent(slotBtn.transform, false);
                RectTransform rt = hlGo.GetComponent<RectTransform>();
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                outHighlight = CreateHollowBorderEdge(hlGo.transform, "Top", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -1.5f), Vector2.zero, GetThemeAllClear());
                outHighlight.enabled = false;
            }
        }

        private static Image CreateHollowBorderEdge(Transform parent, string name, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax, Color col)
        {
            GameObject edgeGo = new GameObject(name, typeof(RectTransform), typeof(Image));
            edgeGo.transform.SetParent(parent, false);
            RectTransform rt = edgeGo.GetComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;
            Image img = edgeGo.GetComponent<Image>();
            img.color = col;
            img.raycastTarget = false;
            return img;
        }

        private static HollowBorderBox AttachHollowBorder(GameObject target, float bw, Color col)
        {
            Outline[] outlines = target.GetComponents<Outline>();
            for (int i = 0; i < outlines.Length; i++)
            {
                if (outlines[i] != null) DestroyImmediate(outlines[i]);
            }

            GameObject frameGo = new GameObject("HollowBorder", typeof(RectTransform), typeof(HollowBorderBox), typeof(LayoutElement));
            frameGo.transform.SetParent(target.transform, false);
            LayoutElement le = frameGo.GetComponent<LayoutElement>();
            le.ignoreLayout = true;

            RectTransform rt = frameGo.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            HollowBorderBox box = frameGo.GetComponent<HollowBorderBox>();
            box.Top = CreateHollowBorderEdge(frameGo.transform, "Top", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -bw), Vector2.zero, col);
            box.Bottom = CreateHollowBorderEdge(frameGo.transform, "Bottom", new Vector2(0f, 0f), new Vector2(1f, 0f), Vector2.zero, new Vector2(0f, bw), col);
            box.Left = CreateHollowBorderEdge(frameGo.transform, "Left", new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, bw), new Vector2(bw, -bw), col);
            box.Right = CreateHollowBorderEdge(frameGo.transform, "Right", new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(-bw, bw), new Vector2(0f, -bw), col);
            return box;
        }

        private MFDScreen BuildNativeApMfdScreen(MFDScreen templateScreen, TextMeshProUGUI bezelLabel, Image bezelHighlight)
        {
            _allInputs.Clear();

            GameObject screenRoot = new GameObject("NOMADD_MFDScreen_AP", typeof(RectTransform));
            screenRoot.transform.SetParent(templateScreen.transform.parent, false);
            CopyRectTransform(templateScreen.GetComponent<RectTransform>(), screenRoot.GetComponent<RectTransform>());

            GameObject displayPanel = new GameObject("DisplayPanel", typeof(RectTransform));
            displayPanel.transform.SetParent(screenRoot.transform, false);
            RectTransform dpRect = displayPanel.GetComponent<RectTransform>();
            CopyRectTransform(templateScreen.displayPanel.GetComponent<RectTransform>(), dpRect);

            if (dpRect.anchorMin.x == dpRect.anchorMax.x && dpRect.sizeDelta.x < 380f)
                dpRect.sizeDelta = new Vector2(384f, dpRect.sizeDelta.y);
            if (dpRect.anchorMin.y == dpRect.anchorMax.y && dpRect.sizeDelta.y < 515f)
                dpRect.sizeDelta = new Vector2(dpRect.sizeDelta.x, 520f);

            // Dark translucent charcoal interior (matches TARGET SELECTION on the right)
            GameObject innerBg = new GameObject("InnerBackdrop", typeof(RectTransform), typeof(Image));
            innerBg.transform.SetParent(displayPanel.transform, false);
            RectTransform irt = innerBg.GetComponent<RectTransform>();
            irt.anchorMin = Vector2.zero;
            irt.anchorMax = Vector2.one;
            irt.offsetMin = new Vector2(BorderThickness, BorderThickness);
            irt.offsetMax = new Vector2(-BorderThickness, -BorderThickness);
            Image dpImg = innerBg.GetComponent<Image>();
            dpImg.color = new Color(0.042f, 0.047f, 0.052f, 0.72f);
            dpImg.raycastTarget = true;

            Color borderCol = GetTacScreenBorderColor();
            _outerBorderBox = AttachHollowBorder(displayPanel, BorderThickness, borderCol);

            // Header bar with full-width bottom divider flush to the outer left/right border
            const float headerHeight = 30f;
            GameObject headerBar = new GameObject("HeaderBar", typeof(RectTransform));
            headerBar.transform.SetParent(innerBg.transform, false);
            RectTransform hbrt = headerBar.GetComponent<RectTransform>();
            hbrt.anchorMin = new Vector2(0f, 1f);
            hbrt.anchorMax = new Vector2(1f, 1f);
            hbrt.pivot = new Vector2(0.5f, 1f);
            hbrt.anchoredPosition = Vector2.zero;
            hbrt.sizeDelta = new Vector2(0f, headerHeight);

            TextMeshProUGUI sampleTmp = SceneSingleton<TargetListSelector>.i?.screen?.displayPanel?.GetComponentInChildren<TextMeshProUGUI>(true)
                                     ?? templateScreen.displayPanel.GetComponentInChildren<TextMeshProUGUI>(true)
                                     ?? templateScreen.label;
            TMP_FontAsset font = sampleTmp != null ? sampleTmp.font : null;
            Material fontMat = sampleTmp != null ? sampleTmp.fontSharedMaterial : null;
            Color accent = GetThemeAllClear();

            _titleText = CreateText(headerBar.transform, "AUTOPILOT", font, fontMat, 19f, Color.white, TextAlignmentOptions.Center);
            RectTransform titleRt = _titleText.rectTransform;
            titleRt.anchorMin = Vector2.zero;
            titleRt.anchorMax = Vector2.one;
            titleRt.offsetMin = Vector2.zero;
            titleRt.offsetMax = Vector2.zero;

            GameObject divGo = new GameObject("HeaderDivider", typeof(RectTransform), typeof(Image));
            divGo.transform.SetParent(innerBg.transform, false);
            RectTransform divRt = divGo.GetComponent<RectTransform>();
            divRt.anchorMin = new Vector2(0f, 1f);
            divRt.anchorMax = new Vector2(1f, 1f);
            divRt.pivot = new Vector2(0.5f, 1f);
            divRt.anchoredPosition = new Vector2(0f, -headerHeight);
            divRt.sizeDelta = new Vector2(0f, BorderThickness);
            _dividerLine = divGo.GetComponent<Image>();
            _dividerLine.color = borderCol;
            _dividerLine.raycastTarget = false;

            _panelRect = dpRect;

            PanelVisibilityHook hook = displayPanel.AddComponent<PanelVisibilityHook>();
            hook.OnShown = OnApPanelShown;
            hook.OnHidden = OnApPanelHidden;

            GameObject content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup));
            content.transform.SetParent(innerBg.transform, false);
            RectTransform crt = content.GetComponent<RectTransform>();
            crt.anchorMin = Vector2.zero;
            crt.anchorMax = Vector2.one;
            crt.offsetMin = new Vector2(8f, 6f);
            crt.offsetMax = new Vector2(-8f, -(headerHeight + 7f));

            VerticalLayoutGroup vlg = content.GetComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(0, 0, 0, 0);
            vlg.spacing = 4f;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            Color rowLabelCol = new Color(0.84f, 0.87f, 0.89f, 1f);

            // Vertical & Speed toggles (+4 bold text = 15.5f)
            var rowVert = CreateRow(content.transform, 27f, 4f);
            _btnAlt = CreateMfdButton(rowVert, "ALT HLD", font, fontMat, () => _ap.ToggleBaroAltitudeHold());
            _btnTf = CreateMfdButton(rowVert, "TERRAIN", font, fontMat, () => _ap.ToggleTerrainFollowHold());
            _btnSpd = CreateMfdButton(rowVert, "SPD HLD", font, fontMat, () => _ap.ToggleSpeedHold());

            // Lateral toggles
            var rowLat = CreateRow(content.transform, 27f, 4f);
            _btnLvl = CreateMfdButton(rowLat, "LVL", font, fontMat, () => _ap.ToggleWingsLevelHold());
            _btnHdg = CreateMfdButton(rowLat, "HDG", font, fontMat, () => _ap.ToggleHeadingHold());
            _btnWpt = CreateMfdButton(rowLat, "WPT", font, fontMat, () => _ap.ToggleWaypointNav());
            _btnOrb = CreateMfdButton(rowLat, "ORB", font, fontMat, () => _ap.ToggleOrbitHold());

            // TF 1 / 2 / 3
            var rowTfMode = CreateRow(content.transform, 25f, 4f);
            var tfLbl = CreateText(rowTfMode, "TF RIDE", font, fontMat, 15.0f, rowLabelCol, TextAlignmentOptions.MidlineLeft);
            SetFixedWidth(tfLbl.gameObject, LabelColWidth);
            _btnTf1 = CreateMfdButton(rowTfMode, "1 SOFT", font, fontMat, () => _ap.SetTfRideCondition(1));
            _btnTf2 = CreateMfdButton(rowTfMode, "2 MED", font, fontMat, () => _ap.SetTfRideCondition(2));
            _btnTf3 = CreateMfdButton(rowTfMode, "3 HARD", font, fontMat, () => _ap.SetTfRideCondition(3));

            // Strictly Enter-to-stage flight target fields (+4 bold text = 16f)
            _altField = CreateInputRow(content.transform, "BARO ALT", font, fontMat, rowLabelCol,
                val => { if (TryParseFloat(val, out float v)) _ap.CommitBaroAltitudeInput(AutopilotController.DisplayAltitudeToMeters(v)); },
                GetDisplayedBaroAltString, commitOnBlur: false, out _);

            _tfField = CreateInputRow(content.transform, "TF FLOOR", font, fontMat, rowLabelCol,
                val => { if (TryParseFloat(val, out float v)) _ap.CommitTfAltitudeInput(AutopilotController.DisplayAltitudeToMeters(v)); },
                GetDisplayedTfAltString, commitOnBlur: false, out _);

            _spdField = CreateInputRow(content.transform, "AIRSPEED", font, fontMat, rowLabelCol,
                val => { if (TryParseFloat(val, out float v)) _ap.CommitSpeedInput(AutopilotController.DisplaySpeedToMps(v)); },
                GetDisplayedSpeedString, commitOnBlur: false, out _);

            _hdgField = CreateInputRow(content.transform, "HEADING", font, fontMat, rowLabelCol,
                val => { if (TryParseFloat(val, out float v)) _ap.CommitHeadingInput(v); },
                GetDisplayedHeadingString, commitOnBlur: false, out _);

            // PALA-style Orbit Pattern Dropdown + Turn Direction (hidden on Figure 8)
            var rowOrbType = CreateRow(content.transform, 27f, 4f);
            var orbTypeLbl = CreateText(rowOrbType, "ORBIT", font, fontMat, 15.0f, rowLabelCol, TextAlignmentOptions.MidlineLeft);
            SetFixedWidth(orbTypeLbl.gameObject, LabelColWidth);
            _orbitDropdown = CreateStockStyleDropdown(rowOrbType, font, fontMat);
            _btnTurnDir = CreateMfdButton(rowOrbType, "RIGHT", font, fontMat, () => _ap.ToggleOrbitTurnDirection());
            SetFixedWidth(_btnTurnDir.gameObject, 78f);

            // Dynamic orbit dimension rows (commit on Enter OR blur)
            string dstUnit = AutopilotController.DistanceUnitLabel();

            _radiusField = CreateInputRow(content.transform, $"RADIUS ({dstUnit})", font, fontMat, rowLabelCol,
                val => { if (TryParseFloat(val, out float v)) _ap.SetOrbitRadiusMeters(AutopilotController.DisplayDistanceToMeters(v)); },
                GetDisplayedRadiusString, commitOnBlur: true, out _radiusRow);

            _widthField = CreateInputRow(content.transform, $"WIDTH ({dstUnit})", font, fontMat, rowLabelCol,
                val => { if (TryParseFloat(val, out float v)) _ap.SetOrbitWidthMeters(AutopilotController.DisplayDistanceToMeters(v)); },
                GetDisplayedWidthString, commitOnBlur: true, out _widthRow);

            _heightField = CreateInputRow(content.transform, $"HEIGHT ({dstUnit})", font, fontMat, rowLabelCol,
                val => { if (TryParseFloat(val, out float v)) _ap.SetOrbitHeightMeters(AutopilotController.DisplayDistanceToMeters(v)); },
                GetDisplayedHeightString, commitOnBlur: true, out _heightRow);

            _axisField = CreateInputRow(content.transform, "AXIS (°)", font, fontMat, rowLabelCol,
                val => { if (TryParseFloat(val, out float v)) _ap.SetOrbitOrientationDeg(v); },
                GetDisplayedAxisString, commitOnBlur: true, out _axisRow);

            // Bank angle limit
            var rowBank = CreateRow(content.transform, 26f, 4f);
            var bnkLbl = CreateText(rowBank, "MAX BANK", font, fontMat, 15.0f, rowLabelCol, TextAlignmentOptions.MidlineLeft);
            SetFixedWidth(bnkLbl.gameObject, LabelColWidth);
            _btnBankMinus = CreateMfdButton(rowBank, "-5°", font, fontMat, () => _ap.SetBankLimit(_ap.BankLimitDeg - 5f));
            _bankValueText = CreateText(rowBank, "45°", font, fontMat, 16.5f, accent, TextAlignmentOptions.Center);
            _btnBankPlus = CreateMfdButton(rowBank, "+5°", font, fontMat, () => _ap.SetBankLimit(_ap.BankLimitDeg + 5f));

            // Map point actions
            var rowMap = CreateRow(content.transform, 27f, 4f);
            _btnSetPt = CreateMfdButton(rowMap, "MAP PT", font, fontMat, () =>
            {
                _ap.IsPickingMapPoint = !_ap.IsPickingMapPoint;
                if (_ap.IsPickingMapPoint) _cautions?.NotifyInfo("Click Map to place <b>AP Point</b>");
                RefreshVisualState();
            });
            _btnOrbHere = CreateMfdButton(rowMap, "ORB HERE", font, fontMat, () => _ap.SetOrbitHere());
            _btnClrPt = CreateMfdButton(rowMap, "CLR PT", font, fontMat, () => _ap.ClearWaypoint());

            // Master disconnect
            var rowDisc = CreateRow(content.transform, 30f, 0f);
            _btnDisc = CreateMfdButton(rowDisc, "AP DISCONNECT", font, fontMat, () => _ap.DisconnectAll("PILOT DISCONNECT", isWarning: false), fontSize: 16f);

            // Footer
            var rowFoot = CreateRow(content.transform, 20f, 0f);
            _statusFooterText = CreateText(rowFoot, "AP: OFF", font, fontMat, 13.5f, Color.grey, TextAlignmentOptions.Center);

            MFDScreen mfdScreen = screenRoot.AddComponent<MFDScreen>();
            mfdScreen.label = bezelLabel;
            mfdScreen.highlight = bezelHighlight;
            mfdScreen.shortName = "AP";
            mfdScreen.displayPanel = displayPanel;
            mfdScreen.aircraftOnly = false;
            mfdScreen.isActive = false;

            RefreshVisualState();
            return mfdScreen;
        }

        private TMP_Dropdown CreateStockStyleDropdown(Transform parent, TMP_FontAsset font, Material fontMat)
        {
            TMP_Dropdown templateDd = FindFirstObjectByType<InfoPanel_Faction>(FindObjectsInactive.Include)?.GetComponentInChildren<TMP_Dropdown>(true);
            GameObject go;
            TMP_Dropdown dd;

            if (templateDd != null)
            {
                go = Instantiate(templateDd.gameObject, parent, false);
                go.name = "OrbitPatternDropdown";
                dd = go.GetComponent<TMP_Dropdown>();
                dd.onValueChanged.RemoveAllListeners();

                // Strip any Outline components from cloned dropdown and children so no green tint bleeds through
                Outline[] ddOutlines = go.GetComponentsInChildren<Outline>(true);
                for (int i = 0; i < ddOutlines.Length; i++)
                {
                    if (ddOutlines[i] != null) DestroyImmediate(ddOutlines[i]);
                }

                Image rootImg = go.GetComponent<Image>();
                if (rootImg != null)
                {
                    rootImg.sprite = null;
                    rootImg.color = new Color(0.05f, 0.06f, 0.07f, 0.82f);
                }

                TMP_Text[] allDdTexts = go.GetComponentsInChildren<TMP_Text>(true);
                for (int i = 0; i < allDdTexts.Length; i++)
                {
                    if (font != null) allDdTexts[i].font = font;
                    if (fontMat != null) allDdTexts[i].fontSharedMaterial = fontMat;
                    allDdTexts[i].fontStyle = FontStyles.Bold;
                    allDdTexts[i].fontSize = 15.0f;
                }
            }
            else
            {
                go = new GameObject("OrbitPatternDropdown", typeof(RectTransform), typeof(Image), typeof(TMP_Dropdown));
                go.transform.SetParent(parent, false);
                Image rootImg = go.GetComponent<Image>();
                rootImg.color = new Color(0.05f, 0.06f, 0.07f, 0.82f);
                dd = go.GetComponent<TMP_Dropdown>();

                var capTmp = CreateText(go.transform, "CIRCLE", font, fontMat, 15.0f, Color.white, TextAlignmentOptions.Center);
                RectTransform cRt = capTmp.rectTransform;
                cRt.anchorMin = Vector2.zero;
                cRt.anchorMax = Vector2.one;
                cRt.offsetMin = new Vector2(6f, 0f);
                cRt.offsetMax = new Vector2(-6f, 0f);
                dd.captionText = capTmp;

                GameObject tmpl = new GameObject("Template", typeof(RectTransform), typeof(Image), typeof(ScrollRect));
                tmpl.transform.SetParent(go.transform, false);
                tmpl.GetComponent<Image>().color = new Color(0.05f, 0.06f, 0.07f, 0.96f);
                tmpl.SetActive(false);
                dd.template = tmpl.GetComponent<RectTransform>();

                GameObject item = new GameObject("Item", typeof(RectTransform), typeof(Toggle));
                item.transform.SetParent(tmpl.transform, false);
                var itemTmp = CreateText(item.transform, "CIRCLE", font, fontMat, 15.0f, Color.white, TextAlignmentOptions.MidlineLeft);
                dd.itemText = itemTmp;
            }

            _orbitDropdownBorder = AttachHollowBorder(go, BorderThickness, new Color(0.36f, 0.39f, 0.42f, 0.78f));

            LayoutElement le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            le.flexibleWidth = 1f;
            le.minWidth = 96f;

            dd.ClearOptions();
            dd.AddOptions(new List<string> { "CIRCLE", "RACETRACK", "FIGURE 8" });
            dd.SetValueWithoutNotify((int)_ap.SelectedOrbitPattern);
            dd.onValueChanged.AddListener(idx => _ap.SetOrbitPattern((OrbitPattern)idx));

            return dd;
        }

        private void OnApPanelShown()
        {
            RefreshInputFieldLabelsAndValues();
            RefreshVisualState();
        }

        private void OnApPanelHidden()
        {
            IsPointerOverPanel = false;
            IsTypingInInputField = false;
            if (_ap != null) _ap.IsPickingMapPoint = false;
            if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject != null)
            {
                for (int i = 0; i < _allInputs.Count; i++)
                {
                    if (_allInputs[i] != null && EventSystem.current.currentSelectedGameObject == _allInputs[i].gameObject)
                    {
                        EventSystem.current.SetSelectedGameObject(null);
                        break;
                    }
                }
            }
        }

        private void RefreshVisualState()
        {
            if (_ap == null || _panelRect == null) return;

            Color onCol = GetThemeAllClear();
            Color warnCol = ThemeManager.Active != null ? ThemeManager.Active.ColorTheme.Warning : new Color(1f, 0.75f, 0.2f, 1f);
            Color alertCol = ThemeManager.Active != null ? ThemeManager.Active.ColorTheme.Alert : new Color(1f, 0.28f, 0.25f, 1f);
            Color offText = new Color(0.62f, 0.65f, 0.68f, 1f);
            Color offBorder = new Color(0.36f, 0.39f, 0.42f, 0.75f);
            Color offBg = new Color(0.055f, 0.062f, 0.070f, 0.72f);

            Color borderCol = GetTacScreenBorderColor();
            if (_titleText != null) _titleText.color = Color.white;
            _outerBorderBox?.SetColor(borderCol);
            if (_dividerLine != null) _dividerLine.color = borderCol;

            StyleToggle(_btnAlt, _ap.ActiveVerticalMode == VerticalMode.BaroAltitude, onCol, offText, offBorder, offBg);
            StyleToggle(_btnTf, _ap.ActiveVerticalMode == VerticalMode.TerrainFollow, onCol, offText, offBorder, offBg);
            StyleToggle(_btnSpd, _ap.SpeedHoldEnabled, onCol, offText, offBorder, offBg);

            StyleToggle(_btnLvl, _ap.ActiveLateralMode == LateralMode.WingsLevel, onCol, offText, offBorder, offBg);
            StyleToggle(_btnHdg, _ap.ActiveLateralMode == LateralMode.HeadingHold, onCol, offText, offBorder, offBg);
            StyleToggle(_btnWpt, _ap.ActiveLateralMode == LateralMode.WaypointNav, onCol, offText, offBorder, offBg);
            StyleToggle(_btnOrb, _ap.ActiveLateralMode == LateralMode.OrbitHold, onCol, offText, offBorder, offBg);

            StyleToggle(_btnTf1, _ap.TfRideCondition == 1, onCol, offText, offBorder, offBg);
            StyleToggle(_btnTf2, _ap.TfRideCondition == 2, onCol, offText, offBorder, offBg);
            StyleToggle(_btnTf3, _ap.TfRideCondition == 3, onCol, offText, offBorder, offBg);

            OrbitPattern pat = _ap.SelectedOrbitPattern;
            if (_orbitDropdown != null)
            {
                if (_orbitDropdown.value != (int)pat)
                    _orbitDropdown.SetValueWithoutNotify((int)pat);
                bool orbActive = _ap.ActiveLateralMode == LateralMode.OrbitHold;
                _orbitDropdownBorder?.SetColor(orbActive ? onCol.WithAlpha(0.95f) : offBorder);
                if (_orbitDropdown.captionText != null)
                    _orbitDropdown.captionText.color = orbActive ? onCol : Color.white;
            }

            bool isCircle = pat == OrbitPattern.Circle;
            bool isFig8 = pat == OrbitPattern.Figure8;

            if (_radiusRow != null) _radiusRow.SetActive(isCircle);
            if (_widthRow != null) _widthRow.SetActive(!isCircle);
            if (_heightRow != null) _heightRow.SetActive(!isCircle);
            if (_axisRow != null) _axisRow.SetActive(!isCircle);

            if (_btnTurnDir != null)
            {
                _btnTurnDir.gameObject.SetActive(!isFig8);
                TMP_Text dirTxt = _btnTurnDir.GetComponentInChildren<TMP_Text>();
                if (dirTxt != null) dirTxt.text = _ap.OrbitTurnRight ? "RIGHT" : "LEFT";
                StyleToggle(_btnTurnDir, true, onCol, offText, offBorder, offBg);
            }

            StyleToggle(_btnSetPt, _ap.IsPickingMapPoint, warnCol, offText, offBorder, offBg);
            StyleToggle(_btnOrbHere, false, onCol, offText, offBorder, offBg);
            StyleToggle(_btnClrPt, _ap.HasWaypoint, onCol, offText, offBorder, offBg);
            StyleToggle(_btnBankMinus, false, onCol, offText, offBorder, offBg);
            StyleToggle(_btnBankPlus, false, onCol, offText, offBorder, offBg);

            if (_bankValueText != null)
            {
                _bankValueText.text = $"{_ap.BankLimitDeg:F0}°";
                _bankValueText.color = onCol;
            }

            if (_btnDisc != null)
            {
                bool active = _ap.IsAnyModeActive;
                Image img = _btnDisc.GetComponent<Image>();
                if (img != null) img.color = offBg;
                HollowBorderBox hb = _btnDisc.GetComponentInChildren<HollowBorderBox>();
                hb?.SetColor(active ? alertCol.WithAlpha(0.95f) : offBorder);
                TMP_Text txt = _btnDisc.GetComponentInChildren<TMP_Text>();
                if (txt != null) txt.color = active ? alertCol : offText;
            }

            RefreshInputFieldLabelsAndValues();
            UpdateLiveTelemetryFooter();
        }

        private void RefreshInputFieldLabelsAndValues()
        {
            if (_ap == null) return;
            _suppressEndEditRestore = true;
            try
            {
                if (_altField != null && !_altField.isFocused) _altField.SetTextWithoutNotify(GetDisplayedBaroAltString());
                if (_tfField != null && !_tfField.isFocused) _tfField.SetTextWithoutNotify(GetDisplayedTfAltString());
                if (_spdField != null && !_spdField.isFocused) _spdField.SetTextWithoutNotify(GetDisplayedSpeedString());
                if (_hdgField != null && !_hdgField.isFocused) _hdgField.SetTextWithoutNotify(GetDisplayedHeadingString());
                if (_radiusField != null && !_radiusField.isFocused) _radiusField.SetTextWithoutNotify(GetDisplayedRadiusString());
                if (_widthField != null && !_widthField.isFocused) _widthField.SetTextWithoutNotify(GetDisplayedWidthString());
                if (_heightField != null && !_heightField.isFocused) _heightField.SetTextWithoutNotify(GetDisplayedHeightString());
                if (_axisField != null && !_axisField.isFocused) _axisField.SetTextWithoutNotify(GetDisplayedAxisString());

                Color onCol = GetThemeAllClear();
                Color stagedCol = ThemeManager.Active != null ? ThemeManager.Active.ColorTheme.Warning : Color.yellow;
                Color idleCol = Color.white;
                Color offBorder = new Color(0.36f, 0.39f, 0.42f, 0.75f);

                TintInputField(_altField, _ap.ActiveVerticalMode == VerticalMode.BaroAltitude, _ap.HasStagedBaroAlt, onCol, stagedCol, idleCol, offBorder);
                TintInputField(_tfField, _ap.ActiveVerticalMode == VerticalMode.TerrainFollow, _ap.HasStagedTfAlt, onCol, stagedCol, idleCol, offBorder);
                TintInputField(_spdField, _ap.SpeedHoldEnabled, _ap.HasStagedSpeed, onCol, stagedCol, idleCol, offBorder);
                TintInputField(_hdgField, _ap.ActiveLateralMode == LateralMode.HeadingHold, _ap.HasStagedHeading, onCol, stagedCol, idleCol, offBorder);
                TintInputField(_radiusField, _ap.ActiveLateralMode == LateralMode.OrbitHold, false, onCol, stagedCol, idleCol, offBorder);
                TintInputField(_widthField, _ap.ActiveLateralMode == LateralMode.OrbitHold, false, onCol, stagedCol, idleCol, offBorder);
                TintInputField(_heightField, _ap.ActiveLateralMode == LateralMode.OrbitHold, false, onCol, stagedCol, idleCol, offBorder);
                TintInputField(_axisField, _ap.ActiveLateralMode == LateralMode.OrbitHold, false, onCol, stagedCol, idleCol, offBorder);
            }
            finally
            {
                _suppressEndEditRestore = false;
            }
        }

        private static void TintInputField(TMP_InputField field, bool active, bool staged, Color onCol, Color stagedCol, Color idleCol, Color offBorder)
        {
            if (field == null) return;
            Color target = active ? onCol : (staged ? stagedCol : idleCol);
            if (field.textComponent != null) field.textComponent.color = target;
            HollowBorderBox hb = field.GetComponentInChildren<HollowBorderBox>();
            hb?.SetColor(active ? onCol.WithAlpha(0.95f) : (staged ? stagedCol.WithAlpha(0.95f) : offBorder));
        }

        private void UpdateLiveTelemetryFooter()
        {
            if (_statusFooterText == null || _ap == null) return;
            Color accent = GetThemeAllClear();

            if (_ap.IsPickingMapPoint)
            {
                _statusFooterText.text = "CLICK MAP TO SET POINT (ESC CANCEL)";
                _statusFooterText.color = ThemeManager.Active != null ? ThemeManager.Active.ColorTheme.Warning : Color.yellow;
                return;
            }

            if (!_ap.IsAnyModeActive)
            {
                _statusFooterText.text = "ENTER TO STAGE | BINDINGS: GAME (BOTTOM)";
                _statusFooterText.color = new Color(0.60f, 0.63f, 0.66f, 1f);
                return;
            }

            string modes = string.Join(" ", _ap.GetActiveHudModeCodes()).Replace("AP: ", "");
            _statusFooterText.text = $"ON: {modes} | {_ap.CurrentFeltG:F1}G | BNK {_ap.BankLimitDeg:F0}°";
            _statusFooterText.color = accent;
        }

        private string GetDisplayedBaroAltString()
        {
            float m = _ap.ActiveVerticalMode == VerticalMode.BaroAltitude
                ? _ap.TargetBaroAltMeters
                : (_ap.HasStagedBaroAlt ? _ap.StagedBaroAltMeters
                : (_ap.TryGetValidLocalAircraft(out Aircraft ac) ? Mathf.Max(30f, ac.GlobalPosition().y) : _ap.TargetBaroAltMeters));
            return AutopilotController.MetersToDisplayAltitude(m).ToString("F0", CultureInfo.InvariantCulture);
        }

        private string GetDisplayedTfAltString()
        {
            float m = _ap.ActiveVerticalMode == VerticalMode.TerrainFollow
                ? _ap.TargetTfAltMeters
                : (_ap.HasStagedTfAlt ? _ap.StagedTfAltMeters
                : (_ap.TryGetValidLocalAircraft(out Aircraft ac) ? Mathf.Clamp(ac.radarAlt, 30f, 2500f) : _ap.TargetTfAltMeters));
            return AutopilotController.MetersToDisplayAltitude(m).ToString("F0", CultureInfo.InvariantCulture);
        }

        private string GetDisplayedSpeedString()
        {
            float mps = _ap.SpeedHoldEnabled
                ? _ap.TargetSpeedMps
                : (_ap.HasStagedSpeed ? _ap.StagedSpeedMps
                : (_ap.TryGetValidLocalAircraft(out Aircraft ac) ? Mathf.Max(35f, ac.speed) : _ap.TargetSpeedMps));
            return AutopilotController.MpsToDisplaySpeed(mps).ToString("F0", CultureInfo.InvariantCulture);
        }

        private string GetDisplayedHeadingString()
        {
            float hdg = _ap.ActiveLateralMode == LateralMode.HeadingHold
                ? _ap.TargetHeadingDeg
                : (_ap.HasStagedHeading ? _ap.StagedHeadingDeg
                : (_ap.TryGetValidLocalAircraft(out Aircraft ac) ? AutopilotController.NormalizeHeading(ac.transform.eulerAngles.y) : _ap.TargetHeadingDeg));
            return Mathf.RoundToInt(hdg).ToString("000", CultureInfo.InvariantCulture);
        }

        private string GetDisplayedRadiusString() =>
            AutopilotController.MetersToDisplayDistance(_ap.OrbitRadiusMeters).ToString("F1", CultureInfo.InvariantCulture);

        private string GetDisplayedWidthString() =>
            AutopilotController.MetersToDisplayDistance(_ap.OrbitWidthMeters).ToString("F1", CultureInfo.InvariantCulture);

        private string GetDisplayedHeightString() =>
            AutopilotController.MetersToDisplayDistance(_ap.OrbitHeightMeters).ToString("F1", CultureInfo.InvariantCulture);

        private string GetDisplayedAxisString() =>
            Mathf.RoundToInt(_ap.OrbitOrientationDeg).ToString("000", CultureInfo.InvariantCulture);

        private static bool TryParseFloat(string text, out float value)
        {
            value = 0f;
            if (string.IsNullOrWhiteSpace(text)) return false;
            return float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static Color GetThemeAllClear() =>
            ThemeManager.Active != null ? ThemeManager.Active.ColorTheme.AllClear : new Color(0.25f, 1f, 0.55f, 1f);

        private static Color GetTacScreenBorderColor()
        {
            if (ThemeManager.Active != null && ThemeManager.Active.TacScreenTheme != null &&
                ThemeManager.Active.TacScreenTheme.ImageStyles != null &&
                ThemeManager.Active.TacScreenTheme.ImageStyles.Count > 0)
            {
                Color c = ThemeManager.Active.TacScreenTheme.ImageStyles[0].Style.Color;
                if (c.r > 0.01f || c.g > 0.01f || c.b > 0.01f)
                    return c.WithAlpha(0.88f);
            }
            return GetThemeAllClear().WithAlpha(0.88f);
        }

        private static void StyleToggle(Button btn, bool isOn, Color onCol, Color offText, Color offBorder, Color offBg)
        {
            if (btn == null) return;
            Image img = btn.GetComponent<Image>();
            if (img != null) img.color = offBg;
            HollowBorderBox hb = btn.GetComponentInChildren<HollowBorderBox>();
            hb?.SetColor(isOn ? onCol.WithAlpha(0.95f) : offBorder);
            TMP_Text txt = btn.GetComponentInChildren<TMP_Text>();
            if (txt != null) txt.color = isOn ? onCol : offText;
        }

        private static RectTransform CreateRow(Transform parent, float height, float spacing)
        {
            GameObject go = new GameObject("Row", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            LayoutElement le = go.GetComponent<LayoutElement>();
            le.preferredHeight = height;
            le.minHeight = height;

            HorizontalLayoutGroup hlg = go.GetComponent<HorizontalLayoutGroup>();
            hlg.spacing = spacing;
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = true;
            hlg.childForceExpandHeight = true;
            return go.GetComponent<RectTransform>();
        }

        private static void SetFixedWidth(GameObject go, float width)
        {
            LayoutElement le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            le.preferredWidth = width;
            le.minWidth = width;
            le.flexibleWidth = 0f;
        }

        private static TextMeshProUGUI CreateText(
            Transform parent, string text, TMP_FontAsset font, Material fontMat,
            float size, Color color, TextAlignmentOptions align)
        {
            GameObject go = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);
            TextMeshProUGUI tmp = go.GetComponent<TextMeshProUGUI>();
            if (font != null) tmp.font = font;
            if (fontMat != null) tmp.fontSharedMaterial = fontMat;
            tmp.text = text;
            tmp.fontSize = size;
            tmp.fontStyle = FontStyles.Bold;
            tmp.color = color;
            tmp.alignment = align;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.raycastTarget = false;
            return tmp;
        }

        private static Button CreateMfdButton(Transform parent, string label, TMP_FontAsset font, Material fontMat, Action onClick, float fontSize = 15.5f)
        {
            GameObject go = new GameObject($"Btn_{label}", typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);

            Image img = go.GetComponent<Image>();
            img.color = new Color(0.055f, 0.062f, 0.070f, 0.72f);

            AttachHollowBorder(go, BorderThickness, new Color(0.36f, 0.39f, 0.42f, 0.75f));

            Button btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(() => onClick?.Invoke());

            TextMeshProUGUI tmp = CreateText(go.transform, label, font, fontMat, fontSize, Color.grey, TextAlignmentOptions.Center);
            RectTransform trt = tmp.rectTransform;
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(2f, 0f);
            trt.offsetMax = new Vector2(-2f, 0f);
            return btn;
        }

        private TMP_InputField CreateInputRow(
            Transform parent, string labelText, TMP_FontAsset font, Material fontMat, Color labelColor,
            Action<string> onCommit, Func<string> fallbackProvider, bool commitOnBlur, out GameObject rowObj)
        {
            var row = CreateRow(parent, 26f, 4f);
            rowObj = row.gameObject;
            var lbl = CreateText(row, labelText, font, fontMat, 15.0f, labelColor, TextAlignmentOptions.MidlineLeft);
            SetFixedWidth(lbl.gameObject, LabelColWidth);
            return CreateBareInputField(row, font, fontMat, onCommit, fallbackProvider, commitOnBlur);
        }

        private TMP_InputField CreateBareInputField(
            Transform row, TMP_FontAsset font, Material fontMat,
            Action<string> onCommit, Func<string> fallbackProvider, bool commitOnBlur)
        {
            GameObject go = new GameObject("InputField", typeof(RectTransform), typeof(Image), typeof(TMP_InputField));
            go.transform.SetParent(row, false);

            LayoutElement le = go.AddComponent<LayoutElement>();
            le.flexibleWidth = 1f;
            le.minWidth = 75f;

            Image bg = go.GetComponent<Image>();
            bg.color = new Color(0.048f, 0.054f, 0.062f, 0.82f);

            AttachHollowBorder(go, BorderThickness, new Color(0.36f, 0.39f, 0.42f, 0.75f));

            GameObject vp = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D));
            vp.transform.SetParent(go.transform, false);
            RectTransform vpRt = vp.GetComponent<RectTransform>();
            vpRt.anchorMin = Vector2.zero;
            vpRt.anchorMax = Vector2.one;
            vpRt.offsetMin = new Vector2(8f, 2f);
            vpRt.offsetMax = new Vector2(-8f, -2f);

            TextMeshProUGUI txt = CreateText(vp.transform, "", font, fontMat, 16.0f, Color.white, TextAlignmentOptions.MidlineLeft);
            RectTransform txtRt = txt.rectTransform;
            txtRt.anchorMin = Vector2.zero;
            txtRt.anchorMax = Vector2.one;
            txtRt.offsetMin = Vector2.zero;
            txtRt.offsetMax = Vector2.zero;
            txt.raycastTarget = true;

            TMP_InputField field = go.GetComponent<TMP_InputField>();
            field.targetGraphic = bg;
            field.textViewport = vpRt;
            field.textComponent = txt;
            field.contentType = TMP_InputField.ContentType.DecimalNumber;
            field.lineType = TMP_InputField.LineType.SingleLine;
            field.caretWidth = 2;
            field.customCaretColor = true;
            field.caretColor = GetThemeAllClear();
            field.selectionColor = GetThemeAllClear().WithAlpha(0.28f);

            bool committedWithEnter = false;

            field.onSubmit.AddListener(val =>
            {
                committedWithEnter = true;
                onCommit?.Invoke(val);
                RefreshVisualState();
                if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject == field.gameObject)
                {
                    EventSystem.current.SetSelectedGameObject(null);
                }
            });

            field.onEndEdit.AddListener(val =>
            {
                if (_suppressEndEditRestore) return;
                if (!committedWithEnter)
                {
                    if (commitOnBlur && !field.wasCanceled)
                    {
                        onCommit?.Invoke(val);
                    }
                    else if (fallbackProvider != null)
                    {
                        field.SetTextWithoutNotify(fallbackProvider());
                    }
                }
                committedWithEnter = false;
                RefreshVisualState();
            });

            _allInputs.Add(field);
            return field;
        }

        private static void CopyRectTransform(RectTransform src, RectTransform dst)
        {
            if (src == null || dst == null) return;
            dst.anchorMin = src.anchorMin;
            dst.anchorMax = src.anchorMax;
            dst.pivot = src.pivot;
            dst.anchoredPosition = src.anchoredPosition;
            dst.sizeDelta = src.sizeDelta;
            dst.localRotation = src.localRotation;
            dst.localScale = src.localScale;
        }
    }
}
