using System;
using System.Reflection;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Plugins;
using HarmonyLib;
#if CLIENT
using Microsoft.Xna.Framework.Graphics;
#endif

namespace ELN.Core
{
    /// <summary>
    /// Minimal Harmony sensor patches (Wire.Connect/RemoveConnection and Item.Remove) feeding topology & storage events.
    /// </summary>
    public static class ElnHarmonyPatches
    {
        private static Harmony? harmony;
        private static bool patched;

        public static void Apply(IHarmonyProvider provider)
        {
            if (patched) { return; }
            patched = true;

            harmony = provider.GetHarmony();

            var wireConnect = AccessTools.Method(
                typeof(Wire),
                nameof(Wire.Connect),
                new[] { typeof(Connection), typeof(int), typeof(bool), typeof(bool) });
            var wireConnectPostfix = new HarmonyMethod(typeof(ElnHarmonyPatches), nameof(OnWireConnectedPostfix));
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
            var wireRemoveByItemPostfix = new HarmonyMethod(typeof(ElnHarmonyPatches), nameof(OnWireRemovedByItemPostfix));
            var wireRemoveByConnPostfix = new HarmonyMethod(typeof(ElnHarmonyPatches), nameof(OnWireRemovedByConnPostfix));
            if (wireRemoveByItem != null)
            {
                harmony.Patch(wireRemoveByItem, postfix: wireRemoveByItemPostfix);
            }
            if (wireRemoveByConn != null)
            {
                harmony.Patch(wireRemoveByConn, postfix: wireRemoveByConnPostfix);
            }

            var itemRemove = AccessTools.Method(typeof(Item), nameof(Item.Remove), Type.EmptyTypes);
            var itemRemovePostfix = new HarmonyMethod(typeof(ElnHarmonyPatches), nameof(OnItemRemovedPostfix));
            if (itemRemove != null)
            {
                harmony.Patch(itemRemove, postfix: itemRemovePostfix);
            }

            var aiHandlePotentialItems = AccessTools.Method(typeof(AIObjectiveGetItem), "HandlePotentialItems", new[] { typeof(float) });
            var aiHandlePotentialItemsPrefix = new HarmonyMethod(typeof(ElnHarmonyPatches), nameof(OnAiGetItemHandlePotentialItemsPrefix));
            if (aiHandlePotentialItems != null)
            {
                harmony.Patch(aiHandlePotentialItems, prefix: aiHandlePotentialItemsPrefix);
            }

            var poweredUpdatePower = AccessTools.Method(typeof(Powered), nameof(Powered.UpdatePower), new[] { typeof(float) });
            var poweredUpdatePowerPostfix = new HarmonyMethod(typeof(ElnHarmonyPatches), nameof(OnPoweredUpdatePowerPostfix));
            if (poweredUpdatePower != null)
            {
                harmony.Patch(poweredUpdatePower, postfix: poweredUpdatePowerPostfix);
            }

#if CLIENT
            var updateDragging = AccessTools.Method(typeof(Inventory), nameof(Inventory.UpdateDragging), Type.EmptyTypes);
            var updateDraggingPrefix = new HarmonyMethod(typeof(ElnHarmonyPatches), nameof(OnUpdateDraggingPrefix));
            if (updateDragging != null)
            {
                harmony.Patch(updateDragging, prefix: updateDraggingPrefix);
            }

            var hudDraw = AccessTools.Method(typeof(CharacterHUD), nameof(CharacterHUD.Draw), new[] { typeof(SpriteBatch), typeof(Character), typeof(Camera) });
            var hudDrawPostfix = new HarmonyMethod(typeof(ElnHarmonyPatches), nameof(OnCharacterHudDrawPostfix));
            if (hudDraw != null)
            {
                harmony.Patch(hudDraw, postfix: hudDrawPostfix);
            }

            var hudUpdate = AccessTools.Method(typeof(CharacterHUD), nameof(CharacterHUD.Update), new[] { typeof(float), typeof(Character), typeof(Camera) });
            var hudUpdatePostfix = new HarmonyMethod(typeof(ElnHarmonyPatches), nameof(OnCharacterHudUpdatePostfix));
            if (hudUpdate != null)
            {
                harmony.Patch(hudUpdate, postfix: hudUpdatePostfix);
            }

            var hudAddGui = AccessTools.Method(typeof(CharacterHUD), nameof(CharacterHUD.AddToGUIUpdateList), new[] { typeof(Character) });
            var hudAddGuiPostfix = new HarmonyMethod(typeof(ElnHarmonyPatches), nameof(OnCharacterHudAddToGUIUpdateListPostfix));
            if (hudAddGui != null)
            {
                harmony.Patch(hudAddGui, postfix: hudAddGuiPostfix);
            }

            var fabCreateGui = AccessTools.Method(typeof(Fabricator), "CreateGUI", Type.EmptyTypes);
            var fabCreateGuiPostfix = new HarmonyMethod(typeof(ElnHarmonyPatches), nameof(OnFabricatorCreateGuiPostfix));
            if (fabCreateGui != null)
            {
                harmony.Patch(fabCreateGui, postfix: fabCreateGuiPostfix);
            }

            var fabUpdateHud = AccessTools.Method(typeof(Fabricator), nameof(Fabricator.UpdateHUDComponentSpecific), new[] { typeof(Character), typeof(float), typeof(Camera) });
            var fabUpdateHudPostfix = new HarmonyMethod(typeof(ElnHarmonyPatches), nameof(OnFabricatorUpdateHudPostfix));
            if (fabUpdateHud != null)
            {
                harmony.Patch(fabUpdateHud, postfix: fabUpdateHudPostfix);
            }

            var miniMapCreateGui = AccessTools.Method(typeof(MiniMap), "CreateGUI", Type.EmptyTypes);
            var miniMapCreateGuiPostfix = new HarmonyMethod(typeof(ElnHarmonyPatches), nameof(OnMiniMapCreateGuiPostfix));
            if (miniMapCreateGui != null)
            {
                harmony.Patch(miniMapCreateGui, postfix: miniMapCreateGuiPostfix);
            }

            var miniMapSearch = AccessTools.Method(typeof(MiniMap), "SearchItems", new[] { typeof(string) });
            var miniMapSearchPostfix = new HarmonyMethod(typeof(ElnHarmonyPatches), nameof(OnMiniMapSearchItemsPostfix));
            if (miniMapSearch != null)
            {
                harmony.Patch(miniMapSearch, postfix: miniMapSearchPostfix);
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

        private static bool IsElnDataConnection(Connection? connection)
        {
            return connection?.Name != null &&
                   connection.Name.StartsWith("eln_data", StringComparison.OrdinalIgnoreCase);
        }

        private static void OnWireConnectedPostfix(Connection newConnection, bool __result)
        {
            if (!__result || !Authority.IsServerAuthority) { return; }
            if (IsElnDataConnection(newConnection))
            {
                ElnServices.Network?.MarkTopologyDirty(newConnection.Item?.ID ?? 0);
            }
        }

        private static void OnWireRemovedByItemPostfix(Item item)
        {
            if (!Authority.IsServerAuthority || item == null) { return; }
            ElnServices.Network?.MarkTopologyDirty(item.ID);
        }

        private static void OnWireRemovedByConnPostfix(Connection connection)
        {
            if (!Authority.IsServerAuthority) { return; }
            if (IsElnDataConnection(connection))
            {
                ElnServices.Network?.MarkTopologyDirty(connection.Item?.ID ?? 0);
            }
        }

        private static void OnItemRemovedPostfix(Item __instance)
        {
            if (__instance == null) { return; }
            ELN.Network.ElnNodeRegistry.Unregister(__instance.ID);
            ELN.Display.ElnVanillaDisplayService.OnItemRemoved(__instance);
            ELN.Power.ElnWirelessPowerGridService.OnItemRemoved(__instance);
            if (__instance.GetComponent<ElnDisplayPanelComponent>() != null)
            {
                ELN.Display.ElnDisplayClusterManager.MarkDirty();
            }
            ElnServices.Automation?.OnItemRemoved(__instance);
            ElnServices.Storage?.OnItemRemoved(__instance);
            if (Authority.IsServerAuthority)
            {
                ElnServices.Network?.MarkTopologyDirty(__instance.ID);
            }
        }

        private static void OnPoweredUpdatePowerPostfix(float deltaTime)
        {
            ELN.Power.ElnWirelessPowerGridService.ApplyPostUpdatePower(deltaTime);
        }

        private static bool OnAiGetItemHandlePotentialItemsPrefix(AIObjectiveGetItem __instance, float deltaTime)
        {
            return ELN.AI.ElnAiRequisitionBridge.OnHandlePotentialItemsPrefix(__instance, deltaTime);
        }

#if CLIENT
        private static bool OnUpdateDraggingPrefix()
        {
            return !ELN.UI.ElnDragDropBridge.TryConsumeInventoryDrop();
        }

        private static void OnCharacterHudUpdatePostfix(float deltaTime, Character character, Camera cam)
        {
            ELN.UI.ElnWirelessHotkeyController.HandleUpdate(deltaTime, character, cam);
            ELN.UI.ElnVanillaDisplayUiBuilder.HandleUpdate(deltaTime, character);
            ELN.Rendering.ElnDisplayWorldRenderer.HandleWorldClick(character, cam);
        }

        private static void OnCharacterHudAddToGUIUpdateListPostfix(Character character)
        {
            ELN.UI.ElnWirelessHotkeyController.HandleAddToGUIUpdateList(character);
            ELN.UI.ElnVanillaDisplayUiBuilder.HandleAddToGUIUpdateList(character);
        }

        private static void OnCharacterHudDrawPostfix(SpriteBatch spriteBatch, Character character, Camera cam)
        {
            ELN.Rendering.ElnCabinetLocatorOverlay.Draw(spriteBatch, character, cam);
            ELN.UI.ElnWirelessHotkeyController.HandleDraw(spriteBatch, character, cam);
            ELN.UI.ElnVanillaDisplayUiBuilder.HandleDraw(spriteBatch);
        }

        private static void OnFabricatorCreateGuiPostfix(Fabricator __instance)
        {
            ELN.UI.ElnFabricatorBridge.OnCreateGuiPostfix(__instance);
        }

        private static void OnFabricatorUpdateHudPostfix(Fabricator __instance, Character character, float deltaTime, Camera cam)
        {
            ELN.UI.ElnFabricatorBridge.OnUpdateHudPostfix(__instance, character, deltaTime, cam);
        }

        private static void OnMiniMapCreateGuiPostfix(MiniMap __instance)
        {
            ELN.UI.ElnStatusMonitorBridge.OnCreateGuiPostfix(__instance);
        }

        private static void OnMiniMapSearchItemsPostfix(MiniMap __instance)
        {
            ELN.UI.ElnStatusMonitorBridge.OnSearchItemsPostfix(__instance);
        }
#endif
    }
}
