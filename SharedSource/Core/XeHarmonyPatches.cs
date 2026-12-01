using System;
using System.Linq;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Plugins;
using HarmonyLib;
#if CLIENT
using Microsoft.Xna.Framework.Graphics;
#endif

namespace XenoEnergistics.Core
{
    /// <summary>
    /// Minimal Harmony sensor patches (Wire.Connect/RemoveConnection and Item.Remove) feeding topology & storage events.
    /// </summary>
    public static class XeHarmonyPatches
    {
        private static Harmony? harmony;
        private static bool patched;
#if CLIENT
        private static bool _quickUseEnumResolved;
        private static object? _quickUseNone;
        private static object? _quickUseEquip;
        private static object? _quickUseUnequip;
        private static object? _quickUsePutToContainer;
#endif

        public static void Apply(IHarmonyProvider provider)
        {
            if (patched) { return; }
            patched = true;

            harmony = provider.GetHarmony();

            var wireConnect = AccessTools.Method(
                typeof(Wire),
                nameof(Wire.Connect),
                new[] { typeof(Connection), typeof(int), typeof(bool), typeof(bool) });
            var wireConnectPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnWireConnectedPostfix));
            if (wireConnect != null)
            {
                harmony.Patch(wireConnect, postfix: wireConnectPostfix);
            }

            var wireRemoveByItem = AccessTools.Method(
                typeof(Wire),
                nameof(Wire.RemoveConnection),
                new[] { typeof(Item) });
            var wireRemoveByConn = AccessTools.Method(
                typeof(Wire),
                nameof(Wire.RemoveConnection),
                new[] { typeof(Connection) });
            var wireRemoveByItemPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnWireRemovedByItemPostfix));
            var wireRemoveByConnPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnWireRemovedByConnPostfix));
            if (wireRemoveByItem != null)
            {
                harmony.Patch(wireRemoveByItem, postfix: wireRemoveByItemPostfix);
            }
            if (wireRemoveByConn != null)
            {
                harmony.Patch(wireRemoveByConn, postfix: wireRemoveByConnPostfix);
            }

            var itemRemove = AccessTools.Method(typeof(Item), nameof(Item.Remove), Type.EmptyTypes);
            var itemRemovePostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnItemRemovedPostfix));
            if (itemRemove != null)
            {
                harmony.Patch(itemRemove, postfix: itemRemovePostfix);
            }

            var aiHandlePotentialItems = AccessTools.Method(typeof(AIObjectiveGetItem), "HandlePotentialItems", new[] { typeof(float) });
            var aiHandlePotentialItemsPrefix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnAiGetItemHandlePotentialItemsPrefix));
            if (aiHandlePotentialItems != null)
            {
                harmony.Patch(aiHandlePotentialItems, prefix: aiHandlePotentialItemsPrefix);
            }

            var poweredUpdatePower = AccessTools.Method(typeof(Powered), nameof(Powered.UpdatePower), new[] { typeof(float) });
            var poweredUpdatePowerPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnPoweredUpdatePowerPostfix));
            if (poweredUpdatePower != null)
            {
                harmony.Patch(poweredUpdatePower, postfix: poweredUpdatePowerPostfix);
            }

            var validPowerConn = AccessTools.Method(typeof(Powered), nameof(Powered.ValidPowerConnection), new[] { typeof(Connection), typeof(Connection) });
            var validPowerConnPrefix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnValidPowerConnectionPrefix));
            if (validPowerConn != null)
            {
                harmony.Patch(validPowerConn, prefix: validPowerConnPrefix);
            }

            var updateGrids = AccessTools.Method(typeof(Powered), nameof(Powered.UpdateGrids), new[] { typeof(bool) });
            var updateGridsPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnPoweredUpdateGridsPostfix));
            if (updateGrids != null)
            {
                harmony.Patch(updateGrids, postfix: updateGridsPostfix);
            }

#if CLIENT
            var updateDragging = AccessTools.Method(typeof(Inventory), nameof(Inventory.UpdateDragging), Type.EmptyTypes);
            var updateDraggingPrefix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnUpdateDraggingPrefix));
            if (updateDragging != null)
            {
                harmony.Patch(updateDragging, prefix: updateDraggingPrefix);
            }

            var hudDraw = AccessTools.Method(typeof(CharacterHUD), nameof(CharacterHUD.Draw), new[] { typeof(SpriteBatch), typeof(Character), typeof(Camera) });
            var hudDrawPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnCharacterHudDrawPostfix));
            if (hudDraw != null)
            {
                harmony.Patch(hudDraw, postfix: hudDrawPostfix);
            }

            var hudUpdate = AccessTools.Method(typeof(CharacterHUD), nameof(CharacterHUD.Update), new[] { typeof(float), typeof(Character), typeof(Camera) });
            var hudUpdatePostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnCharacterHudUpdatePostfix));
            if (hudUpdate != null)
            {
                harmony.Patch(hudUpdate, postfix: hudUpdatePostfix);
            }

            var hudAddGui = AccessTools.Method(typeof(CharacterHUD), nameof(CharacterHUD.AddToGUIUpdateList), new[] { typeof(Character) });
            var hudAddGuiPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnCharacterHudAddToGUIUpdateListPostfix));
            if (hudAddGui != null)
            {
                harmony.Patch(hudAddGui, postfix: hudAddGuiPostfix);
            }

            var fabCreateGui = AccessTools.Method(typeof(Fabricator), "CreateGUI", Type.EmptyTypes);
            var fabCreateGuiPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnFabricatorCreateGuiPostfix));
            if (fabCreateGui != null)
            {
                harmony.Patch(fabCreateGui, postfix: fabCreateGuiPostfix);
            }

            var fabUpdateHud = AccessTools.Method(typeof(Fabricator), nameof(Fabricator.UpdateHUDComponentSpecific), new[] { typeof(Character), typeof(float), typeof(Camera) });
            var fabUpdateHudPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnFabricatorUpdateHudPostfix));
            if (fabUpdateHud != null)
            {
                harmony.Patch(fabUpdateHud, postfix: fabUpdateHudPostfix);
            }

            var miniMapCreateGui = AccessTools.Method(typeof(MiniMap), "CreateGUI", Type.EmptyTypes);
            var miniMapCreateGuiPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnMiniMapCreateGuiPostfix));
            if (miniMapCreateGui != null)
            {
                harmony.Patch(miniMapCreateGui, postfix: miniMapCreateGuiPostfix);
            }

            var miniMapSearch = AccessTools.Method(typeof(MiniMap), "SearchItems", new[] { typeof(string) });
            var miniMapSearchPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnMiniMapSearchItemsPostfix));
            if (miniMapSearch != null)
            {
                harmony.Patch(miniMapSearch, postfix: miniMapSearchPostfix);
            }

            var getQuickUseAction = AccessTools.Method(
                typeof(CharacterInventory),
                "GetQuickUseAction",
                new[] { typeof(Item), typeof(bool), typeof(bool), typeof(bool) });
            var getQuickUseActionPrefix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnGetQuickUseActionPrefix));
            var getQuickUseActionPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnGetQuickUseActionPostfix));
            if (getQuickUseAction != null)
            {
                harmony.Patch(getQuickUseAction, prefix: getQuickUseActionPrefix, postfix: getQuickUseActionPostfix);
            }

            var itemTryInteract = AccessTools.Method(
                typeof(Item),
                nameof(Item.TryInteract),
                new[] { typeof(Character), typeof(bool), typeof(bool), typeof(bool) });
            var itemTryInteractPrefix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnItemTryInteractPrefix));
            if (itemTryInteract != null)
            {
                harmony.Patch(itemTryInteract, prefix: itemTryInteractPrefix);
            }

            var moveCamera = AccessTools.Method(
                typeof(Camera),
                nameof(Camera.MoveCamera),
                new[] { typeof(float), typeof(bool), typeof(bool), typeof(bool), typeof(bool?) });
            var moveCameraPrefix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnCameraMovePrefix));
            if (moveCamera != null)
            {
                harmony.Patch(moveCamera, prefix: moveCameraPrefix);
            }
#endif
        }

        public static void Unpatch()
        {
            if (!patched) { return; }
            patched = false;

            harmony?.UnpatchSelf();
            harmony = null;
        }

        private static bool IsXeDataConnection(Connection? connection)
        {
            return connection?.Name != null &&
                   connection.Name.StartsWith("xe_data", StringComparison.OrdinalIgnoreCase);
        }

        private static void OnWireConnectedPostfix(Connection newConnection, bool __result)
        {
            if (!__result || !Authority.IsServerAuthority) { return; }
            if (IsXeDataConnection(newConnection))
            {
                XeServices.Network?.MarkTopologyDirty(newConnection.Item?.ID ?? 0);
            }
        }

        private static void OnWireRemovedByItemPostfix(Item item)
        {
            if (!Authority.IsServerAuthority || item == null) { return; }
            XeServices.Network?.MarkTopologyDirty(item.ID);
        }

        private static void OnWireRemovedByConnPostfix(Connection connection)
        {
            if (!Authority.IsServerAuthority) { return; }
            if (IsXeDataConnection(connection))
            {
                XeServices.Network?.MarkTopologyDirty(connection.Item?.ID ?? 0);
            }
        }

        private static void OnItemRemovedPostfix(Item __instance)
        {
            if (__instance == null) { return; }
            XenoEnergistics.Network.XeNodeRegistry.Unregister(__instance.ID);
            XenoEnergistics.Display.XeVanillaDisplayService.OnItemRemoved(__instance);
            XenoEnergistics.Power.XeWirelessPowerGridService.OnItemRemoved(__instance);
            if (__instance.GetComponent<XeDisplayPanelComponent>() != null)
            {
                XenoEnergistics.Display.XeDisplayClusterManager.MarkDirty();
            }
            XeServices.Automation?.OnItemRemoved(__instance);
            XeServices.Storage?.OnItemRemoved(__instance);
            if (Authority.IsServerAuthority)
            {
                XeServices.Network?.MarkTopologyDirty(__instance.ID);
            }
        }

        private static void OnPoweredUpdatePowerPostfix(float deltaTime)
        {
            XenoEnergistics.Power.XeWirelessPowerGridService.ApplyPostUpdatePower(deltaTime);
        }

        private static bool OnValidPowerConnectionPrefix(Connection conn1, Connection conn2, ref bool __result)
        {
            if (XenoEnergistics.Power.XeWirelessPowerGridService.ShouldIsolatePowerIn(conn1) ||
                XenoEnergistics.Power.XeWirelessPowerGridService.ShouldIsolatePowerIn(conn2))
            {
                __result = false;
                return false;
            }
            return true;
        }

        private static void OnPoweredUpdateGridsPostfix()
        {
            XenoEnergistics.Power.XeWirelessPowerGridService.StripIsolatedOrphanGrids();
        }

        private static bool OnAiGetItemHandlePotentialItemsPrefix(AIObjectiveGetItem __instance, float deltaTime)
        {
            return XenoEnergistics.AI.XeAiRequisitionBridge.OnHandlePotentialItemsPrefix(__instance, deltaTime);
        }

#if CLIENT
        private static bool OnUpdateDraggingPrefix()
        {
            return !XenoEnergistics.UI.XeDragDropBridge.TryConsumeInventoryDrop();
        }

        private static void OnCharacterHudUpdatePostfix(float deltaTime, Character character, Camera cam)
        {
            XenoEnergistics.UI.XeWirelessHotkeyController.HandleUpdate(deltaTime, character, cam);
            XenoEnergistics.UI.XeVanillaDisplayUiBuilder.HandleUpdate(deltaTime, character);
            XenoEnergistics.Rendering.XeDisplayWorldRenderer.HandleWorldClick(character, cam);
        }

        private static void OnCharacterHudAddToGUIUpdateListPostfix(Character character)
        {
            XenoEnergistics.UI.XeWirelessHotkeyController.HandleAddToGUIUpdateList(character);
            XenoEnergistics.UI.XeVanillaDisplayUiBuilder.HandleAddToGUIUpdateList(character);
        }

        private static void OnCharacterHudDrawPostfix(SpriteBatch spriteBatch, Character character, Camera cam)
        {
            XenoEnergistics.Rendering.XeCabinetLocatorOverlay.Draw(spriteBatch, character, cam);
            XenoEnergistics.UI.XeWirelessHotkeyController.HandleDraw(spriteBatch, character, cam);
            XenoEnergistics.UI.XeVanillaDisplayUiBuilder.HandleDraw(spriteBatch);
        }

        private static void OnFabricatorCreateGuiPostfix(Fabricator __instance)
        {
            XenoEnergistics.UI.XeFabricatorBridge.OnCreateGuiPostfix(__instance);
        }

        private static void OnFabricatorUpdateHudPostfix(Fabricator __instance, Character character, float deltaTime, Camera cam)
        {
            XenoEnergistics.UI.XeFabricatorBridge.OnUpdateHudPostfix(__instance, character, deltaTime, cam);
        }

        private static void OnMiniMapCreateGuiPostfix(MiniMap __instance)
        {
            XenoEnergistics.UI.XeStatusMonitorBridge.OnCreateGuiPostfix(__instance);
        }

        private static void OnMiniMapSearchItemsPostfix(MiniMap __instance)
        {
            XenoEnergistics.UI.XeStatusMonitorBridge.OnSearchItemsPostfix(__instance);
        }

        private static bool OnGetQuickUseActionPrefix(CharacterInventory __instance, Item item)
        {
            if (XenoEnergistics.UI.XeDragDropBridge.TryConsumeInventoryDoubleClick(__instance, item))
            {
                return false;
            }
            return true;
        }

        private static void EnsureQuickUseEnumResolved()
        {
            if (_quickUseEnumResolved) { return; }
            _quickUseEnumResolved = true;
            try
            {
                var enumType = typeof(CharacterInventory).GetNestedType("QuickUseAction", BindingFlags.NonPublic);
                if (enumType != null && enumType.IsEnum)
                {
                    _quickUseNone = Enum.Parse(enumType, "None");
                    _quickUseEquip = Enum.Parse(enumType, "Equip");
                    _quickUseUnequip = Enum.Parse(enumType, "Unequip");
                    _quickUsePutToContainer = Enum.Parse(enumType, "PutToContainer");
                }
            }
            catch
            {
                _quickUseNone = null;
                _quickUseEquip = null;
                _quickUseUnequip = null;
                _quickUsePutToContainer = null;
            }
        }

        private static void OnGetQuickUseActionPostfix(CharacterInventory __instance, Item item, bool allowEquip, ref object __result)
        {
            if (item == null || __result == null) { return; }
            EnsureQuickUseEnumResolved();
            if (_quickUsePutToContainer == null || !Equals(__result, _quickUsePutToContainer))
            {
                return;
            }

            if (Character.Controlled is not { } actor || __instance != actor.Inventory || item.ParentInventory != __instance)
            {
                return;
            }

            if (actor.SelectedItem is not { } selectedItem ||
                selectedItem.GetComponent<ItemContainer>() is not { } selCont ||
                selCont.CanBeContained(item))
            {
                return;
            }

            bool isWireOrPanelContext =
                item.GetComponent<Wire>() != null ||
                selectedItem.GetComponent<ConnectionPanel>()?.User == actor ||
                XenoEnergistics.Network.XeNodeRegistry.IsXeNodeItem(selectedItem);
            if (!isWireOrPanelContext)
            {
                return;
            }

            const InvSlotType specialSlots =
                InvSlotType.HealthInterface |
                InvSlotType.RightHandProsthetic |
                InvSlotType.LeftHandProsthetic |
                InvSlotType.RightLegProsthetic |
                InvSlotType.LeftLegProsthetic;

            bool hasEquippableSlot = item.AllowedSlots.Any(static slot =>
                slot != InvSlotType.Any && (slot & specialSlots) == InvSlotType.None);

            if (allowEquip && hasEquippableSlot)
            {
                if (!actor.HasEquippedItem(item))
                {
                    if (_quickUseEquip != null) { __result = _quickUseEquip; }
                }
                else if (item.AllowedSlots.Contains(InvSlotType.Any))
                {
                    if (_quickUseUnequip != null) { __result = _quickUseUnequip; }
                }
                else if (_quickUseNone != null)
                {
                    __result = _quickUseNone;
                }
            }
            else if (_quickUseNone != null)
            {
                __result = _quickUseNone;
            }
        }

        private static bool OnItemTryInteractPrefix(Item __instance, Character user, bool forceSelectKey, ref bool __result)
        {
            if (user == null || user != Character.Controlled || forceSelectKey || __instance == null || __instance.Removed)
            {
                return true;
            }
            if (__instance.GetComponent<Door>() != null)
            {
                return true;
            }

            bool mouseClickOrUse = PlayerInput.PrimaryMouseButtonClicked() ||
                                   PlayerInput.PrimaryMouseButtonHeld() ||
                                   user.IsKeyHit(InputType.Use);
            if (!mouseClickOrUse || user.Inventory == null)
            {
                return true;
            }

            Item? rightHand = user.Inventory.GetItemInLimbSlot(InvSlotType.RightHand);
            Item? leftHand = user.Inventory.GetItemInLimbSlot(InvSlotType.LeftHand);

            Item? heldLinker = (rightHand?.GetComponent<XeLinkerComponent>() != null)
                ? rightHand
                : ((leftHand?.GetComponent<XeLinkerComponent>() != null) ? leftHand : null);
            if (heldLinker != null && heldLinker != __instance)
            {
                bool isLinkerTarget =
                    XeLinkerComponent.IsLinkSource(__instance) ||
                    XeLinkerComponent.IsDisplayTarget(__instance) ||
                    XeLinkerComponent.IsPowerContainer(__instance) ||
                    XeLinkerComponent.IsLinkableContainer(__instance) ||
                    XenoEnergistics.Power.XeWirelessPowerGridService.IsEligibleConsumer(__instance);
                if (isLinkerTarget)
                {
                    __result = false;
                    return false;
                }
            }

            Item? heldRelocator = (rightHand?.GetComponent<XeRelocatorComponent>() != null)
                ? rightHand
                : ((leftHand?.GetComponent<XeRelocatorComponent>() != null) ? leftHand : null);
            if (heldRelocator != null && heldRelocator != __instance &&
                XeFixtureRelocatorService.EvaluatePackTarget(user, __instance, out _, allowVacuumToMe: true))
            {
                __result = false;
                return false;
            }

            return true;
        }

        private static void OnCameraMovePrefix(Camera __instance, ref bool allowInput)
        {
            if (__instance == null) { return; }
            if (XenoEnergistics.Rendering.XeCabinetLocatorOverlay.TryGetHoldPanTarget(out Microsoft.Xna.Framework.Vector2 worldTarget))
            {
                __instance.TargetPos = worldTarget;
                __instance.OffsetAmount = 0f;
                allowInput = false;
            }
        }
#endif
    }
}
