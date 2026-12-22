using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using NuclearOption.SceneLoading;
using NuclearOption.UIStyleSystem;
using Rewired;
using Rewired.Data;
using UnityEngine;

namespace NOMADD.Autopilot
{
    [HarmonyPatch]
    public static class AutopilotPatches
    {
        public const string AutopilotCategoryName = "Autopilot";
        public const string ActionAltHoldName = "Autopilot Altitude Hold";
        public const string ActionDisconnectName = "Autopilot Disconnect";

        private static readonly FieldInfo PilotField = AccessTools.Field(typeof(PilotPlayerState), "pilot");
        private static readonly FieldInfo GameManagerControlMapperField = AccessTools.Field(typeof(GameManager), "controlMapper");

        private static int _apActionCategoryId = -1;
        private static int _altHoldActionId = -1;
        private static int _disconnectActionId = -1;
        private static bool _rewiredInjected;
        private static int _lastPollFrame = -1;

        public static void ApplyManualRewiredPatches(Harmony harmony)
        {
            if (harmony == null) return;

            try
            {
                // 1. Real un-obfuscated Rewired lifecycle entry point: InputManager_Base.Awake()
                MethodInfo awakeMethod = AccessTools.Method(typeof(InputManager_Base), "Awake", Type.EmptyTypes);
                if (awakeMethod != null)
                {
                    harmony.Patch(awakeMethod,
                        prefix: new HarmonyMethod(typeof(AutopilotPatches), nameof(InputManagerBase_Awake_Prefix)));
                }
                else
                {
                    Plugin.Log?.LogWarning("[Bindings v0.6.6] Could not locate InputManager_Base.Awake.");
                }

                // 2. Resolve ControlMapper dynamically (assembly-independent) and patch unambiguous Initialize() & parameterless Open()
                Type cmType = ResolveControlMapperType();
                if (cmType != null)
                {
                    MethodInfo cmInit = AccessTools.Method(cmType, "Initialize", Type.EmptyTypes);
                    if (cmInit != null)
                    {
                        harmony.Patch(cmInit,
                            prefix: new HarmonyMethod(typeof(AutopilotPatches), nameof(ControlMapper_Initialize_Prefix)));
                    }

                    MethodInfo cmOpen = AccessTools.Method(cmType, "Open", Type.EmptyTypes);
                    if (cmOpen != null)
                    {
                        harmony.Patch(cmOpen,
                            prefix: new HarmonyMethod(typeof(AutopilotPatches), nameof(ControlMapper_Open_Prefix)));
                    }
                }
                else
                {
                    Plugin.Log?.LogWarning("[Bindings v0.6.6] Could not resolve Rewired.UI.ControlMapper.ControlMapper type.");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Bindings v0.6.6] Manual Rewired patch setup warning: {ex.Message}");
            }
        }

        private static Type ResolveControlMapperType()
        {
            return AccessTools.TypeByName("Rewired.UI.ControlMapper.ControlMapper")
                ?? GameManagerControlMapperField?.FieldType;
        }

        private static void InputManagerBase_Awake_Prefix(InputManager_Base __instance)
        {
            if (__instance != null && __instance.userData != null)
            {
                EnsureRewiredActionsRegistered(__instance.userData);
            }
        }

        private static void ControlMapper_Initialize_Prefix(object __instance)
        {
            EnsureControlMapperIncludesAutopilot(__instance, resetIfAlreadyInitialized: false);
        }

        private static void ControlMapper_Open_Prefix(object __instance)
        {
            EnsureControlMapperIncludesAutopilot(__instance, resetIfAlreadyInitialized: true);
        }

        private static void SetPropertyOrField(object target, string propName, string backingFieldName, object value)
        {
            if (target == null) return;
            Type t = target.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            if (!string.IsNullOrEmpty(propName))
            {
                PropertyInfo prop = t.GetProperty(propName, flags);
                if (prop != null && (value == null || prop.PropertyType.IsInstanceOfType(value)))
                {
                    MethodInfo setter = prop.GetSetMethod(nonPublic: true);
                    if (setter != null)
                    {
                        setter.Invoke(target, new object[] { value });
                        return;
                    }
                }
            }

            if (!string.IsNullOrEmpty(backingFieldName))
            {
                FieldInfo field = t.GetField(backingFieldName, flags);
                if (field != null && (value == null || field.FieldType.IsInstanceOfType(value)))
                {
                    field.SetValue(target, value);
                }
            }
        }

        private static void EnsureRewiredActionsRegistered(UserData userData)
        {
            if (userData == null) return;

            try
            {
                // 1. Find or create 'Autopilot' Action Category via UserData's public builder
                //    (increments actionCategoryIdCounter AND registers inside actionCategoryMap)
                int existingCatId = userData.GetActionCategoryId(AutopilotCategoryName);
                if (existingCatId >= 0)
                {
                    _apActionCategoryId = existingCatId;
                    InputCategory existingCat = userData.GetActionCategoryById(existingCatId);
                    if (existingCat != null)
                    {
                        SetPropertyOrField(existingCat, "descriptiveName", "_descriptiveName", AutopilotCategoryName);
                        SetPropertyOrField(existingCat, "userAssignable", "_userAssignable", true);
                    }
                }
                else
                {
                    userData.AddActionCategory();
                    int count = userData.GetActionCategoryCount();
                    InputCategory createdCat = count > 0 ? userData.GetActionCategory(count - 1) : null;
                    if (createdCat == null) return;

                    SetPropertyOrField(createdCat, "name", "_name", AutopilotCategoryName);
                    SetPropertyOrField(createdCat, "descriptiveName", "_descriptiveName", AutopilotCategoryName);
                    SetPropertyOrField(createdCat, "userAssignable", "_userAssignable", true);
                    _apActionCategoryId = createdCat.id;
                }

                // 2. Find or create the two unbound button actions via UserData.AddAction(_apActionCategoryId)
                //    (sets Button type, userAssignable=true, behaviorId=0, AND registers in actionCategoryMap)
                _altHoldActionId = EnsureActionInUserData(userData, ActionAltHoldName, _apActionCategoryId);
                _disconnectActionId = EnsureActionInUserData(userData, ActionDisconnectName, _apActionCategoryId);

                _rewiredInjected = _apActionCategoryId >= 0 && (_altHoldActionId >= 0 || _disconnectActionId >= 0);
                Plugin.Log?.LogInfo($"[Bindings v0.6.6] Registered in UserData: ActionCat '{AutopilotCategoryName}'={_apActionCategoryId}, ALT={_altHoldActionId}, DISC={_disconnectActionId}.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Bindings v0.6.6] UserData registration warning: {ex.Message}");
            }
        }

        private static int EnsureActionInUserData(UserData userData, string actionName, int categoryId)
        {
            int existingId = userData.GetActionId(actionName);
            if (existingId >= 0)
            {
                InputAction existing = userData.GetActionById(existingId);
                if (existing != null)
                {
                    SetPropertyOrField(existing, "descriptiveName", "_descriptiveName", actionName);
                    SetPropertyOrField(existing, "userAssignable", "_userAssignable", true);
                }
                return existingId;
            }

            userData.AddAction(categoryId);
            int[] allIds = userData.GetActionIds();
            if (allIds == null || allIds.Length == 0) return -1;

            int newId = allIds[allIds.Length - 1];
            InputAction act = userData.GetActionById(newId);
            if (act == null) return -1;

            SetPropertyOrField(act, "name", "_name", actionName);
            SetPropertyOrField(act, "descriptiveName", "_descriptiveName", actionName);
            SetPropertyOrField(act, "type", "_type", InputActionType.Button);
            SetPropertyOrField(act, "behaviorId", "_behaviorId", 0);
            SetPropertyOrField(act, "userAssignable", "_userAssignable", true);
            return act.id;
        }

        public static void EnsureControlMapperIncludesAutopilot(object controlMapper, bool resetIfAlreadyInitialized)
        {
            if (controlMapper == null || _apActionCategoryId < 0) return;

            try
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                Type cmType = controlMapper.GetType();
                FieldInfo setsField = cmType.GetField("_mappingSets", flags);
                Array sets = setsField?.GetValue(controlMapper) as Array;
                if (sets == null || sets.Length == 0) return;

                Type setType = sets.GetType().GetElementType();
                if (setType == null) return;

                FieldInfo mapCatField = setType.GetField("_mapCategoryId", flags);

                // Option B: Target the 'Game' MappingSet (mapCategoryId == 0, fallback sets[0])
                object gameSet = null;
                for (int i = 0; i < sets.Length; i++)
                {
                    object item = sets.GetValue(i);
                    if (item == null) continue;
                    int mcid = mapCatField != null ? (int)mapCatField.GetValue(item) : -1;
                    if (mcid == 0)
                    {
                        gameSet = item;
                        break;
                    }
                }
                if (gameSet == null) gameSet = sets.GetValue(0);
                if (gameSet == null) return;

                FieldInfo modeField = setType.GetField("_actionListMode", flags);
                int actionListMode = modeField != null ? Convert.ToInt32(modeField.GetValue(gameSet)) : 0;
                bool modified = false;

                if (actionListMode == 0)
                {
                    // ActionListMode.ActionCategory: append _apActionCategoryId to _actionCategoryIds
                    FieldInfo catIdsField = setType.GetField("_actionCategoryIds", flags);
                    int[] oldCats = catIdsField?.GetValue(gameSet) as int[] ?? Array.Empty<int>();
                    if (catIdsField != null && Array.IndexOf(oldCats, _apActionCategoryId) < 0)
                    {
                        int[] newCats = new int[oldCats.Length + 1];
                        Array.Copy(oldCats, newCats, oldCats.Length);
                        newCats[oldCats.Length] = _apActionCategoryId;
                        catIdsField.SetValue(gameSet, newCats);
                        setType.GetField("_actionCategoryIdsReadOnly", flags)?.SetValue(gameSet, null);
                        modified = true;
                    }
                }
                else
                {
                    // ActionListMode.Action: append our two individual action IDs at the bottom of Game
                    FieldInfo actIdsField = setType.GetField("_actionIds", flags);
                    int[] oldActs = actIdsField?.GetValue(gameSet) as int[] ?? Array.Empty<int>();
                    var list = new List<int>(oldActs);
                    if (_altHoldActionId >= 0 && !list.Contains(_altHoldActionId)) { list.Add(_altHoldActionId); modified = true; }
                    if (_disconnectActionId >= 0 && !list.Contains(_disconnectActionId)) { list.Add(_disconnectActionId); modified = true; }
                    if (modified && actIdsField != null)
                    {
                        actIdsField.SetValue(gameSet, list.ToArray());
                        setType.GetField("_actionIdsReadOnly", flags)?.SetValue(gameSet, null);
                    }
                }

                if (modified)
                {
                    bool isInit = (cmType.GetField("initialized", flags)?.GetValue(controlMapper) as bool?) ?? false;
                    if (isInit && resetIfAlreadyInitialized)
                    {
                        MethodInfo resetMethod = cmType.GetMethod("Reset", flags, null, Type.EmptyTypes, null);
                        resetMethod?.Invoke(controlMapper, null);
                    }
                    Plugin.Log?.LogInfo($"[Bindings v0.6.6] Appended Autopilot to Game MappingSet (mode={actionListMode}, wasInit={isInit}).");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Bindings v0.6.6] ControlMapper sync warning: {ex.Message}");
            }
        }

        public static void PollNativeKeybinds()
        {
            if (_lastPollFrame == Time.frameCount) return;
            _lastPollFrame = Time.frameCount;

            if (!_rewiredInjected || !ReInput.isReady) return;
            AutopilotController ap = Plugin.Instance?.Controller;
            if (ap == null || MapAutopilotUI.IsTypingInInputField) return;

            try
            {
                Player p = ReInput.players.GetPlayer(0);
                if (p == null) return;

                if (_altHoldActionId >= 0 && p.GetButtonDown(_altHoldActionId))
                {
                    ap.OnAltitudeHoldBindPressed();
                }
                if (_disconnectActionId >= 0 && p.GetButtonDown(_disconnectActionId))
                {
                    ap.OnDisconnectBindPressed();
                }
            }
            catch { }
        }

        [HarmonyPatch(typeof(MainMenuResourceLoader), "CreateRewiredInstance")]
        [HarmonyPrefix]
        private static void CreateRewiredInstance_Prefix(UnityEngine.Object prefabObj)
        {
            GameObject prefab = prefabObj as GameObject;
            if (prefab == null) return;

            InputManager_Base mgr = prefab.GetComponentInChildren<InputManager_Base>(true);
            if (mgr != null && mgr.userData != null)
            {
                EnsureRewiredActionsRegistered(mgr.userData);
            }

            Type cmType = ResolveControlMapperType();
            if (cmType != null)
            {
                Component cm = prefab.GetComponentInChildren(cmType, true);
                if (cm != null)
                {
                    EnsureControlMapperIncludesAutopilot(cm, resetIfAlreadyInitialized: false);
                }
            }
        }

        [HarmonyPatch(typeof(ControlsMenu), "EditBindings")]
        [HarmonyPrefix]
        private static void ControlsMenu_EditBindings_Prefix()
        {
            object cm = GameManagerControlMapperField?.GetValue(null);
            if (cm != null)
            {
                EnsureControlMapperIncludesAutopilot(cm, resetIfAlreadyInitialized: true);
            }
        }

        // Accessibility Simple-mode tooltip tie-ins (preserving exact 5-picker count and JSON schema)
        [HarmonyPatch(typeof(AccessibilityMenu), "UpdateOrAddColorPickers")]
        [HarmonyPrefix]
        private static void AccessibilityMenu_UpdateOrAddColorPickers_Prefix(List<Tuple<string, Color, string>> currentTuples)
        {
            if (currentTuples == null) return;
            for (int i = 0; i < currentTuples.Count; i++)
            {
                var t = currentTuples[i];
                if (t == null || string.IsNullOrEmpty(t.Item1) || (t.Item3 != null && t.Item3.Contains("Autopilot:")))
                    continue;

                string key = t.Item1.Trim();
                if (key == "Primary")
                {
                    currentTuples[i] = Tuple.Create(t.Item1, t.Item2,
                        t.Item3 + "\n\n<i>(Autopilot: active MFD mode borders, HUD readouts & 2D map route/orbit lines)</i>");
                }
                else if (key == "Warning")
                {
                    currentTuples[i] = Tuple.Create(t.Item1, t.Item2,
                        t.Item3 + "\n\n<i>(Autopilot: staged input fields & map pick prompt)</i>");
                }
                else if (key == "Danger")
                {
                    currentTuples[i] = Tuple.Create(t.Item1, t.Item2,
                        t.Item3 + "\n\n<i>(Autopilot: active AP DISCONNECT button highlight)</i>");
                }
            }
        }

        [HarmonyPatch(typeof(ColorTheme), "GetColors")]
        [HarmonyPostfix]
        private static void ColorTheme_GetColors_Postfix(ref List<Tuple<string, Color, string>> __result)
        {
            if (__result == null) return;
            for (int i = 0; i < __result.Count; i++)
            {
                var t = __result[i];
                if (t == null || (t.Item3 != null && t.Item3.Contains("Autopilot:"))) continue;
                if (t.Item1 == "All Clear")
                {
                    __result[i] = Tuple.Create(t.Item1, t.Item2,
                        t.Item3 + "\n\n<i>(Autopilot: active MFD mode borders & 2D map route/orbit lines)</i>");
                }
                else if (t.Item1 == "Warning")
                {
                    __result[i] = Tuple.Create(t.Item1, t.Item2,
                        t.Item3 + "\n\n<i>(Autopilot: staged input fields & map pick prompt)</i>");
                }
                else if (t.Item1 == "Danger")
                {
                    __result[i] = Tuple.Create(t.Item1, t.Item2,
                        t.Item3 + "\n\n<i>(Autopilot: active AP DISCONNECT button highlight)</i>");
                }
            }
        }

        [HarmonyPatch(typeof(Theme), "GetColors")]
        [HarmonyPostfix]
        private static void Theme_GetColors_Postfix(Theme __instance, ref List<Tuple<string, Color, string>> __result)
        {
            if (__result == null || ThemeManager.Active == null) return;
            if (__instance == ThemeManager.Active.HudTheme)
            {
                for (int i = 0; i < __result.Count; i++)
                {
                    var t = __result[i];
                    if (t != null && t.Item1 != null &&
                        (t.Item1.IndexOf("Primary", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         t.Item1.IndexOf("Text", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        if (t.Item3 == null || !t.Item3.Contains("Autopilot HUD:"))
                        {
                            __result[i] = Tuple.Create(t.Item1, t.Item2,
                                t.Item3 + "\n\n<i>(Autopilot HUD: AP status flush-left above VSI, speed bracket left of SPD, altitude bracket right of ALT/RAD)</i>");
                        }
                        break;
                    }
                }
            }
            else if (__instance == ThemeManager.Active.TacScreenTheme)
            {
                for (int i = 0; i < __result.Count; i++)
                {
                    var t = __result[i];
                    if (t != null && (t.Item3 == null || !t.Item3.Contains("Autopilot MFD:")))
                    {
                        __result[i] = Tuple.Create(t.Item1, t.Item2,
                            t.Item3 + "\n\n<i>(Autopilot MFD: docked left AP screen border & dividers)</i>");
                    }
                }
            }
        }

        [HarmonyPatch(typeof(PilotPlayerState), "PlayerAxisControls")]
        [HarmonyPostfix]
        private static void PlayerAxisControls_Postfix(PilotPlayerState __instance)
        {
            AutopilotController ap = Plugin.Instance?.Controller;
            if (ap == null || !ap.IsAnyModeActive) return;

            Pilot pilot = PilotField?.GetValue(__instance) as Pilot;
            if (pilot != null)
            {
                ap.RunFixedUpdate(__instance, pilot);
            }
        }

        [HarmonyPatch(typeof(PilotPlayerState), "PlayerThrottleAxis1Controls")]
        [HarmonyPostfix]
        private static void PlayerThrottleAxis1Controls_Postfix(PilotPlayerState __instance)
        {
            AutopilotController ap = Plugin.Instance?.Controller;
            if (ap == null) return;

            Pilot pilot = PilotField?.GetValue(__instance) as Pilot;
            if (pilot?.aircraft != null)
            {
                ap.HandleThrottlePostfix(pilot.aircraft);
            }
        }

        [HarmonyPatch(typeof(VirtualMFD), "SetupButtons")]
        [HarmonyPostfix]
        private static void VirtualMFD_SetupButtons_Postfix(VirtualMFD __instance)
        {
            Plugin.Instance?.MapUI?.RegisterWithVirtualMfd(__instance);
        }

        [HarmonyPatch(typeof(DynamicMap), "SelectFromMap")]
        [HarmonyPrefix]
        private static bool SelectFromMap_Prefix()
        {
            if (!DynamicMap.mapMaximized) return true;
            if (MapAutopilotUI.IsPointerOverPanel || MapAutopilotUI.IsTypingInInputField)
                return false;

            AutopilotController ap = Plugin.Instance?.Controller;
            if (ap != null && ap.IsPickingMapPoint)
                return false;

            return true;
        }

        [HarmonyPatch(typeof(DynamicMap), "MapControls")]
        [HarmonyPrefix]
        private static bool MapControls_Prefix(DynamicMap __instance)
        {
            if (!DynamicMap.mapMaximized) return true;

            if (MapAutopilotUI.IsTypingInInputField)
                return false;

            if (MapAutopilotUI.IsPointerOverPanel &&
                (Mathf.Abs(Input.mouseScrollDelta.y) > 0.001f ||
                 Input.GetMouseButton(0) || Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1)))
            {
                return false;
            }

            AutopilotController ap = Plugin.Instance?.Controller;
            if (ap != null && ap.IsPickingMapPoint && !MapAutopilotUI.IsPointerOverPanel)
            {
                if (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1))
                {
                    if (__instance.TryGetCursorCoordinates(out GlobalPosition worldPos))
                    {
                        ap.SetWaypointFromMapClick(worldPos);
                        return false;
                    }
                }
            }

            return true;
        }
    }
}
