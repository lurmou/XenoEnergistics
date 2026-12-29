using System;
using System.Linq;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Plugins;
using HarmonyLib;
using Microsoft.Xna.Framework;
using XenoEnergistics.Display;
using XenoEnergistics.Network;
#if CLIENT
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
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
        private static Func<Holdable, Character, bool, Vector2>? _holdableGetAttachPosDelegate;
#if CLIENT
        private static bool _quickUseEnumResolved;
        private static object? _quickUseNone;
        private static object? _quickUseEquip;
        private static object? _quickUseUnequip;
        private static object? _quickUsePutToContainer;
#endif

        private static bool TryPatch(Harmony h, MethodBase? original, HarmonyMethod? prefix = null, HarmonyMethod? postfix = null)
        {
            return XeHarmonyPatchRunner.TryPatch(h, original, prefix: prefix, postfix: postfix);
        }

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
            TryPatch(harmony, wireConnect, postfix: wireConnectPostfix);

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
            TryPatch(harmony, wireRemoveByItem, postfix: wireRemoveByItemPostfix);
            TryPatch(harmony, wireRemoveByConn, postfix: wireRemoveByConnPostfix);

            var itemRemove = AccessTools.Method(typeof(Item), nameof(Item.Remove), Type.EmptyTypes);
            var itemRemovePostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnItemRemovedPostfix));
            TryPatch(harmony, itemRemove, postfix: itemRemovePostfix);

            var aiHandlePotentialItems = AccessTools.Method(typeof(AIObjectiveGetItem), "HandlePotentialItems", new[] { typeof(float) });
            var aiHandlePotentialItemsPrefix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnAiGetItemHandlePotentialItemsPrefix));
            TryPatch(harmony, aiHandlePotentialItems, prefix: aiHandlePotentialItemsPrefix);

            var cleanupItemAct = AccessTools.Method(typeof(AIObjectiveCleanupItem), "Act", new[] { typeof(float) });
            var cleanupItemActPrefix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnCleanupItemActPrefix));
            TryPatch(harmony, cleanupItemAct, prefix: cleanupItemActPrefix);

            var cleanupDropTarget = AccessTools.Method(typeof(AIObjectiveCleanupItem), "DropTarget", Type.EmptyTypes);
            var cleanupDropTargetPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnCleanupItemDropTargetPostfix));
            TryPatch(harmony, cleanupDropTarget, postfix: cleanupDropTargetPostfix);

            var cleanupReset = AccessTools.Method(typeof(AIObjectiveCleanupItem), "Reset", Type.EmptyTypes);
            var cleanupResetPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnCleanupItemResetPostfix));
            TryPatch(harmony, cleanupReset, postfix: cleanupResetPostfix);

            var poweredUpdatePower = AccessTools.Method(typeof(Powered), nameof(Powered.UpdatePower), new[] { typeof(float) });
            var poweredUpdatePowerPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnPoweredUpdatePowerPostfix));
            TryPatch(harmony, poweredUpdatePower, postfix: poweredUpdatePowerPostfix);

            var validPowerConn = AccessTools.Method(typeof(Powered), nameof(Powered.ValidPowerConnection), new[] { typeof(Connection), typeof(Connection) });
            var validPowerConnPrefix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnValidPowerConnectionPrefix));
            TryPatch(harmony, validPowerConn, prefix: validPowerConnPrefix);

            var updateGrids = AccessTools.Method(typeof(Powered), nameof(Powered.UpdateGrids), new[] { typeof(bool) });
            var updateGridsPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnPoweredUpdateGridsPostfix));
            TryPatch(harmony, updateGrids, postfix: updateGridsPostfix);

            var switchSubs = AccessTools.Method(typeof(CampaignMode), nameof(CampaignMode.SwitchSubs), Type.EmptyTypes);
            var switchSubsPrefix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnCampaignSwitchSubsPrefix));
            TryPatch(harmony, switchSubs, prefix: switchSubsPrefix);

            var getAttachPos = AccessTools.Method(typeof(Holdable), "GetAttachPosition", new[] { typeof(Character), typeof(bool) });
            var getAttachPosPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnHoldableGetAttachPositionPostfix));
            if (getAttachPos != null)
            {
                try
                {
                    _holdableGetAttachPosDelegate = (Func<Holdable, Character, bool, Vector2>)Delegate.CreateDelegate(
                        typeof(Func<Holdable, Character, bool, Vector2>),
                        getAttachPos);
                }
                catch
                {
                    _holdableGetAttachPosDelegate = null;
                }
                TryPatch(harmony, getAttachPos, postfix: getAttachPosPostfix);
            }

            var canBeAttached = typeof(Holdable).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "CanBeAttached" && m.GetParameters().Length == 3);
            var canBeAttachedPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnHoldableCanBeAttachedPostfix));
            TryPatch(harmony, canBeAttached, postfix: canBeAttachedPostfix);

            var mineralMissionType = AccessTools.TypeByName("Barotrauma.MineralMission");
            if (mineralMissionType != null)
            {
                var mineralEnough = AccessTools.Method(mineralMissionType, "EnoughHaveBeenCollected", Type.EmptyTypes);
                TryPatch(
                    harmony,
                    mineralEnough,
                    postfix: new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnMineralEnoughCollectedPostfix)));

                var mineralAnyUncollected = AccessTools.Method(mineralMissionType, "AnyAreUncollected", new[] { typeof(System.Collections.Generic.IEnumerable<Item>) });
                TryPatch(
                    harmony,
                    mineralAnyUncollected,
                    postfix: new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnMineralAnyUncollectedPostfix)));

                var mineralEndSpecific = AccessTools.Method(mineralMissionType, "EndMissionSpecific", new[] { typeof(bool) });
                TryPatch(
                    harmony,
                    mineralEndSpecific,
                    prefix: new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnMineralEndSpecificPrefix)),
                    postfix: new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnMineralEndSpecificPostfix)));
            }

#if CLIENT
            var updateDragging = AccessTools.Method(typeof(Inventory), nameof(Inventory.UpdateDragging), Type.EmptyTypes);
            var updateDraggingPrefix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnUpdateDraggingPrefix));
            TryPatch(harmony, updateDragging, prefix: updateDraggingPrefix);

            var hudDraw = AccessTools.Method(typeof(CharacterHUD), nameof(CharacterHUD.Draw), new[] { typeof(SpriteBatch), typeof(Character), typeof(Camera) });
            var hudDrawPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnCharacterHudDrawPostfix));
            TryPatch(harmony, hudDraw, postfix: hudDrawPostfix);

            var hudUpdate = AccessTools.Method(typeof(CharacterHUD), nameof(CharacterHUD.Update), new[] { typeof(float), typeof(Character), typeof(Camera) });
            var hudUpdatePostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnCharacterHudUpdatePostfix));
            TryPatch(harmony, hudUpdate, postfix: hudUpdatePostfix);

            var hudAddGui = AccessTools.Method(typeof(CharacterHUD), nameof(CharacterHUD.AddToGUIUpdateList), new[] { typeof(Character) });
            var hudAddGuiPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnCharacterHudAddToGUIUpdateListPostfix));
            TryPatch(harmony, hudAddGui, postfix: hudAddGuiPostfix);

            var fabSelect = AccessTools.Method(typeof(Fabricator), nameof(Fabricator.Select), new[] { typeof(Character) });
            var fabSelectPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnFabricatorSelectPostfix));
            TryPatch(harmony, fabSelect, postfix: fabSelectPostfix);

            var fabUpdateHud = AccessTools.Method(typeof(Fabricator), nameof(Fabricator.UpdateHUDComponentSpecific), new[] { typeof(Character), typeof(float), typeof(Camera) });
            var fabUpdateHudPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnFabricatorUpdateHudPostfix));
            TryPatch(harmony, fabUpdateHud, postfix: fabUpdateHudPostfix);

            var deconSelect = AccessTools.Method(typeof(Deconstructor), nameof(Deconstructor.Select), new[] { typeof(Character) });
            var deconSelectPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnDeconstructorSelectPostfix));
            TryPatch(harmony, deconSelect, postfix: deconSelectPostfix);

            var deconUpdateHud = AccessTools.Method(typeof(Deconstructor), nameof(Deconstructor.UpdateHUDComponentSpecific), new[] { typeof(Character), typeof(float), typeof(Camera) });
            var deconUpdateHudPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnDeconstructorUpdateHudPostfix));
            TryPatch(harmony, deconUpdateHud, postfix: deconUpdateHudPostfix);

            var itemContSelect = AccessTools.Method(typeof(ItemContainer), nameof(ItemContainer.Select), new[] { typeof(Character) });
            var itemContSelectPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnItemContainerSelectPostfix));
            TryPatch(harmony, itemContSelect, postfix: itemContSelectPostfix);

            var itemContUpdateHud = AccessTools.Method(typeof(ItemContainer), nameof(ItemContainer.UpdateHUDComponentSpecific), new[] { typeof(Character), typeof(float), typeof(Camera) });
            var itemContUpdateHudPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnItemContainerUpdateHudPostfix));
            TryPatch(harmony, itemContUpdateHud, postfix: itemContUpdateHudPostfix);

            var miniMapCreateGui = AccessTools.Method(typeof(MiniMap), "CreateGUI", Type.EmptyTypes);
            var miniMapCreateGuiPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnMiniMapCreateGuiPostfix));
            TryPatch(harmony, miniMapCreateGui, postfix: miniMapCreateGuiPostfix);

            var miniMapSearch = AccessTools.Method(typeof(MiniMap), "SearchItems", new[] { typeof(string) });
            var miniMapSearchPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnMiniMapSearchItemsPostfix));
            TryPatch(harmony, miniMapSearch, postfix: miniMapSearchPostfix);

            var getQuickUseAction = AccessTools.Method(
                typeof(CharacterInventory),
                "GetQuickUseAction",
                new[] { typeof(Item), typeof(bool), typeof(bool), typeof(bool) });
            var getQuickUseActionPrefix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnGetQuickUseActionPrefix));
            var getQuickUseActionPostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnGetQuickUseActionPostfix));
            TryPatch(harmony, getQuickUseAction, prefix: getQuickUseActionPrefix, postfix: getQuickUseActionPostfix);

            var itemTryInteract = AccessTools.Method(
                typeof(Item),
                nameof(Item.TryInteract),
                new[] { typeof(Character), typeof(bool), typeof(bool), typeof(bool) });
            var itemTryInteractPrefix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnItemTryInteractPrefix));
            TryPatch(harmony, itemTryInteract, prefix: itemTryInteractPrefix);

            var moveCamera = AccessTools.Method(
                typeof(Camera),
                nameof(Camera.MoveCamera),
                new[] { typeof(float), typeof(bool), typeof(bool), typeof(bool), typeof(bool?) });
            var moveCameraPrefix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnCameraMovePrefix));
            TryPatch(harmony, moveCamera, prefix: moveCameraPrefix);

            var guiUpdate = AccessTools.Method(typeof(GUI), nameof(GUI.Update), new[] { typeof(float) });
            var guiUpdatePostfix = new HarmonyMethod(typeof(XeHarmonyPatches), nameof(OnGuiUpdatePostfix));
            TryPatch(harmony, guiUpdate, postfix: guiUpdatePostfix);
#endif

            try
            {
                XeVanillaIntegrationBridge.ApplyPatches(harmony);
                XenoEnergistics.Compat.HomeAndHarborCompat.TryInstall(harmony);
            }
            catch (Exception ex)
            {
                XeLog.Error("XeVanillaIntegrationBridge.ApplyPatches failed", ex);
            }
        }

        /// <summary>
        /// Re-probes optional DLC/mod compatibility patches after initial Init, because Barotrauma
        /// invokes Init() and OnContentLoaded() per ContentPackage rather than globally after all packages load.
        /// </summary>
        public static void RetryOptionalCompatPatches()
        {
            if (!patched || harmony == null) { return; }
            try
            {
                XenoEnergistics.Compat.HomeAndHarborCompat.TryInstall(harmony);
            }
            catch (Exception ex)
            {
                XeLog.Error("Optional compat patch retry failed", ex);
            }
        }

        public static void Unpatch()
        {
            if (!patched) { return; }
            patched = false;

            _holdableGetAttachPosDelegate = null;
            XenoEnergistics.Compat.HomeAndHarborCompat.Reset();
            harmony?.UnpatchSelf();
            harmony = null;
        }

        private static bool IsXeDataConnection(Connection? connection) =>
            XenoEnergistics.Network.XeNetworkService.IsXeDataConnectionName(connection?.Name);

        private static void OnCampaignSwitchSubsPrefix()
        {
            XeSessionLifecycle.FlushAllPersistentItemState();
        }

        private static void NotifyControllerPowerWireChanged(Connection? connection)
        {
            if (connection == null || !connection.IsPower || connection.Item == null || connection.Item.Removed)
            {
                return;
            }
            if (connection.Item.Submarine != null &&
                connection.Item.GetComponent<XeControllerComponent>() != null)
            {
                XenoEnergistics.Power.XeWirelessPowerGridService.MarkSubmarineEnrolledConnectionsDirty(connection.Item.Submarine.ID);
            }
        }

        private static void OnWireConnectedPostfix(Connection newConnection, bool __result)
        {
            if (!__result || !XeSessionLifecycle.CanTouchWorldEntities) { return; }
            NotifyControllerPowerWireChanged(newConnection);
            if (!Authority.IsServerAuthority) { return; }
            if (IsXeDataConnection(newConnection))
            {
                XeServices.Network?.MarkTopologyDirty(newConnection.Item?.ID ?? 0);
            }
        }

        private static void OnWireRemovedByItemPostfix(Item item)
        {
            if (item == null || !XeSessionLifecycle.CanTouchWorldEntities) { return; }
            if (item.Submarine != null && item.GetComponent<XeControllerComponent>() != null)
            {
                XenoEnergistics.Power.XeWirelessPowerGridService.MarkSubmarineEnrolledConnectionsDirty(item.Submarine.ID);
            }
            if (!Authority.IsServerAuthority) { return; }
            XeServices.Network?.MarkTopologyDirty(item.ID);
        }

        private static void OnWireRemovedByConnPostfix(Connection connection)
        {
            if (!XeSessionLifecycle.CanTouchWorldEntities) { return; }
            NotifyControllerPowerWireChanged(connection);
            if (!Authority.IsServerAuthority) { return; }
            if (IsXeDataConnection(connection))
            {
                XeServices.Network?.MarkTopologyDirty(connection.Item?.ID ?? 0);
            }
        }

        private static void OnItemRemovedPostfix(Item __instance)
        {
            XeSessionLifecycle.NotifyItemRemovedFromWorld(__instance);
        }

        private static void OnPoweredUpdatePowerPostfix(float deltaTime)
        {
            if (!XeSessionLifecycle.CanTouchWorldEntities) { return; }
            XenoEnergistics.Power.XeWirelessPowerGridService.ApplyPostUpdatePower(deltaTime);
        }

        private static bool OnValidPowerConnectionPrefix(Connection conn1, Connection conn2, ref bool __result)
        {
            if (!XeSessionLifecycle.CanTouchWorldEntities) { return true; }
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
            if (!XeSessionLifecycle.CanTouchWorldEntities) { return; }
            XenoEnergistics.Power.XeVirtualPowerGridService.SyncVirtualControllerGrids();
            XenoEnergistics.Power.XeWirelessPowerGridService.StripIsolatedOrphanGrids();
        }

        private static void OnHoldableGetAttachPositionPostfix(Holdable __instance, Character user, bool useWorldCoordinates, ref Vector2 __result)
        {
            Item? item = __instance?.Item;
            if (item == null || item.Removed || !XeNodeRegistry.IsDisplayPanel(item.ID))
            {
                return;
            }

            if (user?.Submarine == null)
            {
                return;
            }

            var comp = XeNodeRegistry.GetCachedDisplayPanel(item);
            if (comp == null || comp.Standalone)
            {
                return;
            }

#if CLIENT
            // Allow holding Shift to bypass automatic magnetic alignment when deliberately placing a gap
            if (user == Character.Controlled &&
                (PlayerInput.KeyDown(Keys.LeftShift) || PlayerInput.KeyDown(Keys.RightShift)))
            {
                return;
            }
#endif

            Submarine sub = user.Submarine;
            Vector2 localCandidate = useWorldCoordinates ? (__result - sub.Position) : __result;
            float tileW = item.RectWidth > 4 ? item.RectWidth : XeDisplaySnapSolver.DefaultTileSizePx;
            float tileH = item.RectHeight > 4 ? item.RectHeight : XeDisplaySnapSolver.DefaultTileSizePx;

            var existing = XeDisplayClusterManager.GetMountedTileInputs(sub.ID, item.ID);
            var eval = XeDisplaySnapSolver.EvaluatePlacementSnap(
                existing,
                sub.ID,
                localCandidate,
                tileW,
                tileH,
                comp.MergeGroup,
                comp.Standalone);

            if (eval.Status == XeDisplaySnapStatus.WillMerge || eval.Status == XeDisplaySnapStatus.NeedsRectCompletion)
            {
                __result = useWorldCoordinates ? (eval.SnappedLocalPos + sub.Position) : eval.SnappedLocalPos;
            }
        }

        private static void OnHoldableCanBeAttachedPostfix(Holdable __instance, Character user, ref bool __result)
        {
            if (!__result || __instance?.Item == null || __instance.Item.Removed || user?.Submarine == null)
            {
                return;
            }

            Item item = __instance.Item;
            if (!XeNodeRegistry.IsDisplayPanel(item.ID) || _holdableGetAttachPosDelegate == null)
            {
                return;
            }

            Vector2 localPos = _holdableGetAttachPosDelegate(__instance, user, false);
            float tileW = item.RectWidth > 4 ? item.RectWidth : XeDisplaySnapSolver.DefaultTileSizePx;
            float tileH = item.RectHeight > 4 ? item.RectHeight : XeDisplaySnapSolver.DefaultTileSizePx;
            var existing = XeDisplayClusterManager.GetMountedTileInputs(user.Submarine.ID, item.ID);
            if (XeDisplaySnapSolver.HasInteriorOverlap(existing, user.Submarine.ID, localPos, tileW, tileH))
            {
                __result = false;
            }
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
            XenoEnergistics.UI.XeCabinetQuickRuleOverlay.HandleUpdate(deltaTime, character);
            XenoEnergistics.UI.XeFabricatorBridge.HandleUpdate(deltaTime, character);
            XenoEnergistics.UI.XeFloorCollectorOverlay.HandleUpdate(character);
            XenoEnergistics.UI.XeDockTransferOverlay.HandleUpdate(character);
            XenoEnergistics.UI.XeToastOverlay.HandleUpdate(deltaTime);
            XenoEnergistics.HudOverlay.XeHudOverlayController.HandleUpdate(deltaTime, character);
            XenoEnergistics.Rendering.XeDisplayWorldRenderer.HandleWorldClick(character, cam);
        }

        private static void OnCharacterHudAddToGUIUpdateListPostfix(Character character)
        {
            XenoEnergistics.UI.XeWirelessHotkeyController.HandleAddToGUIUpdateList(character);
            XenoEnergistics.UI.XeVanillaDisplayUiBuilder.HandleAddToGUIUpdateList(character);
            XenoEnergistics.UI.XeCabinetQuickRuleOverlay.HandleAddToGUIUpdateList(character);
            XenoEnergistics.UI.XeFabricatorBridge.HandleAddToGUIUpdateList(character);
            XenoEnergistics.UI.XeFloorCollectorOverlay.HandleAddToGUIUpdateList(character);
            XenoEnergistics.UI.XeDockTransferOverlay.HandleAddToGUIUpdateList(character);
            XenoEnergistics.UI.XeToastOverlay.HandleAddToGUIUpdateList();
            XenoEnergistics.HudOverlay.XeHudOverlayController.HandleAddToGUIUpdateList(character);
        }

        private static void OnCharacterHudDrawPostfix(SpriteBatch spriteBatch, Character character, Camera cam)
        {
            XenoEnergistics.HudOverlay.XeHudOverlayController.HandleDraw(spriteBatch, character);
            XenoEnergistics.Rendering.XeDisplayPlacementOverlay.DrawForHeldDisplay(spriteBatch, character);
            XenoEnergistics.Rendering.XeCabinetLocatorOverlay.Draw(spriteBatch, character, cam);
            XenoEnergistics.UI.XeWirelessHotkeyController.HandleDraw(spriteBatch, character, cam);
            XenoEnergistics.UI.XeVanillaDisplayUiBuilder.HandleDraw(spriteBatch);
            XenoEnergistics.UI.XeCabinetQuickRuleOverlay.HandleDraw(spriteBatch);
            XenoEnergistics.UI.XeFabricatorBridge.HandleDraw(spriteBatch);
            XenoEnergistics.UI.XeFloorCollectorOverlay.HandleDraw(spriteBatch);
            XenoEnergistics.UI.XeDockTransferOverlay.HandleDraw(spriteBatch);
            XenoEnergistics.UI.XeToastOverlay.HandleDraw(spriteBatch);
        }

        private static void OnFabricatorSelectPostfix(Fabricator __instance, Character character)
        {
            XenoEnergistics.UI.XeFabricatorBridge.OnSelectPostfix(__instance, character);
        }

        private static void OnFabricatorUpdateHudPostfix(Fabricator __instance, Character character, float deltaTime, Camera cam)
        {
            XenoEnergistics.UI.XeFabricatorBridge.OnUpdateHudPostfix(__instance, character, deltaTime, cam);
        }

        private static void OnDeconstructorSelectPostfix(Deconstructor __instance, Character character)
        {
            XenoEnergistics.UI.XeDeconstructorBridge.OnSelectPostfix(__instance, character);
        }

        private static void OnDeconstructorUpdateHudPostfix(Deconstructor __instance, Character character, float deltaTime, Camera cam)
        {
            XenoEnergistics.UI.XeDeconstructorBridge.OnUpdateHudPostfix(__instance, character, deltaTime, cam);
        }

        private static void OnItemContainerSelectPostfix(ItemContainer __instance, Character character)
        {
            XenoEnergistics.UI.XeCabinetQuickRuleOverlay.OnSelectPostfix(__instance, character);
        }

        private static void OnItemContainerUpdateHudPostfix(ItemContainer __instance, Character character, float deltaTime, Camera cam)
        {
            XenoEnergistics.UI.XeCabinetQuickRuleOverlay.OnUpdateHudPostfix(__instance, character, deltaTime, cam);
        }

        private static void OnMiniMapCreateGuiPostfix(MiniMap __instance)
        {
            XenoEnergistics.UI.XeStatusMonitorBridge.OnCreateGuiPostfix(__instance);
        }

        private static void OnMiniMapSearchItemsPostfix(MiniMap __instance)
        {
            XenoEnergistics.UI.XeStatusMonitorBridge.OnSearchItemsPostfix(__instance);
        }

        private static bool OnGetQuickUseActionPrefix(CharacterInventory __instance, Item item, ref object? __result)
        {
            if (XenoEnergistics.UI.XeDragDropBridge.TryConsumeInventoryDoubleClick(__instance, item))
            {
                EnsureQuickUseEnumResolved();
                if (_quickUseNone != null)
                {
                    __result = _quickUseNone;
                }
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

        private static void OnGuiUpdatePostfix()
        {
            if (PlayerInput.ScrollWheelSpeed != 0)
            {
                XenoEnergistics.UI.XeUiKit.NotifyScrollWheelActive();
                GUI.UpdateMouseOn();
            }
            XenoEnergistics.UI.XeUiKit.FlushPendingUpdateList();
        }
#endif

        private static void OnMineralEnoughCollectedPostfix(Mission __instance, ref bool __result)
        {
            XeMissionBridge.OnEnoughHaveBeenCollectedPostfix(__instance, ref __result);
        }

        private static void OnMineralAnyUncollectedPostfix(Mission __instance, System.Collections.Generic.IEnumerable<Item> items, ref bool __result)
        {
            XeMissionBridge.OnAnyAreUncollectedPostfix(__instance, items, ref __result);
        }

        private static void OnMineralEndSpecificPrefix(
            Mission __instance,
            bool completed,
            out System.Collections.Generic.Dictionary<Identifier, int>? __state)
        {
            XeMissionBridge.OnEndMissionSpecificPrefix(__instance, completed, out __state);
        }

        private static void OnMineralEndSpecificPostfix(
            Mission __instance,
            bool completed,
            System.Collections.Generic.Dictionary<Identifier, int>? __state)
        {
            XeMissionBridge.OnEndMissionSpecificPostfix(__instance, completed, __state);
        }

        private static bool OnCleanupItemActPrefix(AIObjectiveCleanupItem __instance)
        {
            return XenoEnergistics.AI.XeCleanupBridge.TryHandleCleanupItemAct(__instance);
        }

        private static void OnCleanupItemDropTargetPostfix(AIObjectiveCleanupItem __instance)
        {
            XenoEnergistics.AI.XeCleanupBridge.DropExtraBatchItems(__instance);
        }

        private static void OnCleanupItemResetPostfix(AIObjectiveCleanupItem __instance)
        {
            XenoEnergistics.AI.XeCleanupBridge.ClearExtraBatchItems(__instance);
        }
    }
}
